using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Visits;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.Patients.Services;

/// <summary>
/// The journey of an out-patient visit (SRS 2.3.D, OPW-): appointment or walk-in check-in, vital signs, the consultation's
/// outcome, the pharmacy, and the consultation and pharmacy bills, in that order. Patients reports the check-in; Clinical,
/// Pharmacy and Billing report the steps whose facts they own (<see cref="IOutpatientJourneySource"/>), and the overrides
/// recorded on the visit let pending steps go (<see cref="VisitJourneyOverride"/>). While the facility's setting is on
/// (<see cref="OutpatientJourneyRules.Setting"/>, on by default) each step's service asks <see cref="RefusalAsync"/> at its
/// gate and refuses with every step still outstanding: the doctor's start, the doctor's finish, the visit's completion.
/// Out-patient and teleconsultation visits have the journey; admissions, the ER and health checkups keep their own.
/// </summary>
public sealed class OutpatientJourneyService(
    HospitalDbContext db,
    IEnumerable<IOutpatientJourneySource> sources,
    ISettingsService settings,
    ICurrentUser currentUser,
    IAuditLogger audit,
    TimeProvider time)
{
    /// <summary>Whether the visit has the out-patient journey: an out-patient visit or a teleconsultation.</summary>
    public static bool Covers(VisitType type) => type is VisitType.OutPatient or VisitType.Telehealth;

    /// <summary>Whether the facility enforces the steps (the setting, on unless set to false).</summary>
    public async Task<bool> MandatoryAsync(Guid facilityId, CancellationToken ct) =>
        await settings.GetAsync<bool?>(OutpatientJourneyRules.Setting, facilityId, ct) ?? true;

    /// <summary>
    /// The refusal of <paramref name="gate"/> for the visit while a step it needs is pending, listing every such step; null
    /// when none is, when the facility does not enforce the steps, or for a visit the journey does not cover.
    /// </summary>
    public async Task<Error?> RefusalAsync(Visit visit, OutpatientGate gate, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(visit);
        if (!Covers(visit.Type) || !await MandatoryAsync(visit.FacilityId, ct))
        {
            return null;
        }

        return Refusal(visit, await StepsAsync(visit, ct), gate);
    }

    /// <summary>The visit's steps in order, the overrides applied (a step without a report is not applicable).</summary>
    public async Task<IReadOnlyList<JourneyStep>> StepsAsync(Visit visit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(visit);
        var token = await db.Set<QueueToken>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(t => t.VisitId == visit.Id)
            .Select(t => (TokenPriority?)t.Priority)
            .FirstOrDefaultAsync(ct);
        var facts = new OutpatientVisitFacts(
            visit.Id,
            visit.PatientId,
            visit.FacilityId,
            visit.VisitNumber,
            Urgent: token is TokenPriority.Emergency or TokenPriority.Priority,
            Teleconsultation: visit.Type == VisitType.Telehealth,
            FreeFollowUp: visit.IsFreeFollowUp,
            PayerCovers: PayerChoice.IsThirdParty(visit.PayerType) && visit.PayerId is not null);

        var reports = new List<OutpatientStepReport> { CheckIn(visit) };
        foreach (var source in sources)
        {
            reports.AddRange(await source.StepsAsync(facts, ct));
        }

        var overrides = await db.Set<VisitJourneyOverride>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(o => o.VisitId == visit.Id)
            .ToListAsync(ct);
        return Assemble(reports, overrides);
    }

    /// <summary>The journey as the visit page and each desk's screen show it, with the names of who did each step.</summary>
    public async Task<VisitJourneyDto> JourneyAsync(Visit visit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(visit);
        var covered = Covers(visit.Type);
        var mandatory = covered && await MandatoryAsync(visit.FacilityId, ct);
        var steps = covered ? await StepsAsync(visit, ct) : [];
        var userIds = steps.Select(s => s.Report.ByUserId).Concat(steps.Select(s => (Guid?)s.Override?.OverriddenByUserId)).OfType<Guid>().Distinct().ToList();
        var names = userIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Set<User>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        string? Name(Guid? id) => id is { } known ? names.GetValueOrDefault(known) : null;

        return new VisitJourneyDto(
            visit.Id,
            visit.VisitNumber,
            visit.PatientId,
            visit.Type,
            visit.Status,
            covered,
            mandatory,
            steps.FirstOrDefault(s => s.Status == OutpatientStepStatus.Pending)?.Step,
            [
                .. steps.Select(s => new VisitJourneyStepDto(
                    s.Step, s.Status, s.Report.Summary, s.Report.HoldCode, s.Report.ByUserId, Name(s.Report.ByUserId), s.Report.At,
                    s.Override is { } o ? new VisitJourneyOverrideDto(o.HoldCode, o.Pending, o.Reason, o.OverriddenByUserId, Name(o.OverriddenByUserId), o.OverriddenAt) : null)),
            ],
            [.. Outstanding(steps, OutpatientGate.CompleteVisit)]);
    }

    /// <summary>
    /// Lets a pending step of the visit go, with a reason: recorded on the visit, audited as critical, and raised as
    /// <see cref="VisitJourneyHoldOverridden"/>. Taken under the visit's lock, as the visit's completion is, so the two never
    /// cross. Refused for a step that is not pending, already overridden, or at a facility that does not enforce the steps.
    /// </summary>
    public async Task<Result<VisitJourneyDto>> OverrideAsync(Guid visitId, OutpatientStep step, string reason, CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId)
        {
            return Error.Forbidden("auth.required", "Sign in to override a step.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await EncounterLocks.LockAsync(db, [visitId], ct);
        var visit = await db.Set<Visit>().FirstOrDefaultAsync(v => v.Id == visitId, ct);
        if (visit is null)
        {
            return Error.NotFound(nameof(Visit), visitId);
        }

        if (!Covers(visit.Type))
        {
            return Error.Rule("opd.not_outpatient", "Only an out-patient visit or a teleconsultation has these steps.");
        }

        if (visit.Status is VisitStatus.Completed or VisitStatus.Cancelled)
        {
            return Error.Rule("visit.closed", "This visit is already closed.");
        }

        if (!await MandatoryAsync(visit.FacilityId, ct))
        {
            return Error.Rule("opd.journey_not_mandatory", "The out-patient steps are not mandatory at this facility: there is nothing to override.");
        }

        var target = (await StepsAsync(visit, ct)).First(s => s.Step == step);
        if (target.Status == OutpatientStepStatus.Overridden)
        {
            return Error.Conflict("opd.already_overridden", $"{StepName(step)} was already overridden.");
        }

        if (target.Status != OutpatientStepStatus.Pending)
        {
            return Error.Rule("opd.nothing_to_override", $"{StepName(step)} is {StatusWords(target.Status)}: there is nothing to override.");
        }

        var now = time.GetUtcNow();
        var record = VisitJourneyOverride.Record(visit, target.Report, reason, userId, now);
        db.Add(record);
        audit.Add(new AuditEntry(AuditCategories.Data, "visit.journey_overridden",
            Fit($"{StepName(step)} of visit {visit.VisitNumber} overridden: {record.Reason} (pending: {record.Pending})", 1000))
        {
            EntityType = nameof(Visit),
            EntityId = visit.Id.ToString(),
            PatientId = visit.PatientId,
            Severity = AuditSeverity.Critical,
            Details = new { step, holdCode = record.HoldCode, pending = record.Pending, reason = record.Reason },
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return await JourneyAsync(visit, ct);
    }

    /// <summary>Patients' own step: the visit is checked in, from an appointment or as a walk-in the front desk registered.</summary>
    internal static OutpatientStepReport CheckIn(Visit visit) =>
        OutpatientStepReport.Done(OutpatientStep.CheckIn, (visit.Origin ?? (visit.AppointmentId is null ? null : VisitOrigin.Appointment)) switch
        {
            VisitOrigin.Appointment => "Checked in from the appointment",
            VisitOrigin.WalkIn => "Registered as a walk-in",
            _ => "Checked in (whether booked or a walk-in was not recorded)",
        }, visit.CreatedBy, visit.VisitedAt);

    /// <summary>
    /// The steps in order: each module's report, and for a pending step with an override recorded, the step overridden. A step
    /// no module reported (a host without the module) is not applicable.
    /// </summary>
    internal static IReadOnlyList<JourneyStep> Assemble(IEnumerable<OutpatientStepReport> reports, IEnumerable<VisitJourneyOverride> overrides)
    {
        var byStep = reports.GroupBy(r => r.Step).ToDictionary(g => g.Key, g => g.First());
        var overridden = overrides.GroupBy(o => o.Step).ToDictionary(g => g.Key, g => g.First());
        return
        [
            .. Enum.GetValues<OutpatientStep>().Select(step =>
            {
                var report = byStep.GetValueOrDefault(step) ?? OutpatientStepReport.NotApplicable(step, "Not recorded at this hospital.");
                var o = overridden.GetValueOrDefault(step);
                var status = report.Status == OutpatientStepStatus.Pending && o is not null ? OutpatientStepStatus.Overridden : report.Status;
                return new JourneyStep(step, status, report, o);
            }),
        ];
    }

    /// <summary>The steps <paramref name="gate"/> needs that are still pending, as a refusal lists them.</summary>
    internal static IEnumerable<VisitJourneyHoldDto> Outstanding(IReadOnlyList<JourneyStep> steps, OutpatientGate gate)
    {
        var needed = OutpatientJourneyRules.Needs(gate);
        return steps.Where(s => s.Status == OutpatientStepStatus.Pending && needed.Contains(s.Step))
            .Select(s => new VisitJourneyHoldDto(s.Step, s.Report.HoldCode ?? "opd.step_pending", s.Report.Summary));
    }

    /// <summary>
    /// The refusal of <paramref name="gate"/> while a step it needs is pending (422), every such step listed in the message and
    /// in its data (<c>outstanding</c>: step, code, message); null when nothing it needs is pending.
    /// </summary>
    internal static Error? Refusal(Visit visit, IReadOnlyList<JourneyStep> steps, OutpatientGate gate)
    {
        var outstanding = Outstanding(steps, gate).ToList();
        if (outstanding.Count == 0)
        {
            return null;
        }

        var (code, lead) = gate switch
        {
            OutpatientGate.StartConsultation => ("opd.vitals_required", "The consultation cannot start yet."),
            OutpatientGate.ConcludeConsultation => ("opd.consultation_outcome_required", "The consultation cannot be finished yet."),
            _ => ("opd.journey_incomplete", $"Visit {visit.VisitNumber} cannot be completed yet."),
        };
        return Error.Rule(code, $"{lead} {string.Join(" ", outstanding.Select(o => $"{StepName(o.Step)}: {o.Message}"))}") with
        {
            Data = new { visitId = visit.Id, gate, outstanding },
        };
    }

    internal static string StepName(OutpatientStep step) => step switch
    {
        OutpatientStep.CheckIn => "Check-in",
        OutpatientStep.Vitals => "Vitals",
        OutpatientStep.Consultation => "Consultation",
        OutpatientStep.Pharmacy => "Pharmacy",
        OutpatientStep.ConsultationBill => "Consultation bill",
        _ => "Pharmacy bill",
    };

    private static string StatusWords(OutpatientStepStatus status) => status switch
    {
        OutpatientStepStatus.Done => "done",
        OutpatientStepStatus.NotApplicable => "not needed for this visit",
        OutpatientStepStatus.Overridden => "overridden",
        _ => "pending",
    };

    private static string Fit(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";
}

/// <summary>A step of the journey as it stands: the module's report, and the override that let it go, if any.</summary>
public sealed record JourneyStep(OutpatientStep Step, OutpatientStepStatus Status, OutpatientStepReport Report, VisitJourneyOverride? Override);
