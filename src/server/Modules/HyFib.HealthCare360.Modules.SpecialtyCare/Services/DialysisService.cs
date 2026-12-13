using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Common;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Dialysis;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.Dialysis;
using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.Platform.Realtime;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Services;

public static class DialysisServiceCodes
{
    public const string Session = "DIA-SESSION";

    /// <summary>Charged once, when a new dialyzer is first used.</summary>
    public const string Dialyzer = "DIA-DIALYZER";
}

/// <summary>The unit charges a new dialyzer by itself, at its first use (<see cref="DialysisService"/>): no doctor orders one.</summary>
internal sealed class DialysisChargeOnlyServices : IChargeOnlyServices
{
    public IReadOnlyDictionary<string, string> Codes { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [DialysisServiceCodes.Dialyzer] = "the dialysis unit charges a new dialyzer at its first use",
    };
}

/// <summary>
/// Keeps a doctor's dialysis order still while its sessions are counted. A booking for the order, the start or the completion
/// of one of its sessions, and the cancellation of its line in the EMR each lock the order's row (FOR UPDATE) before they read
/// the order, and hold the lock to their commit. So they are made one after the other, each seeing those before it: two
/// bookings cannot both take its last session, a session booked as the line is cancelled is either cancelled with it or
/// refused, and of two of its sessions completed at the same moment the second counts the first, so the order is completed.
/// </summary>
internal static class DialysisOrderLocks
{
    /// <summary>Locks the order <paramref name="orderId"/>. Call it in the transaction that reads or changes it: the lock lasts as long as that transaction.</summary>
    public static Task LockAsync(HospitalDbContext db, Guid orderId, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT 1 FROM specialtycare.dialysis_orders WHERE id = {orderId} FOR UPDATE", ct);

    /// <summary>Locks the order made for the EMR order line <paramref name="orderItemId"/>, if there is one, as <see cref="LockAsync"/> does.</summary>
    public static Task LockForLineAsync(HospitalDbContext db, Guid orderItemId, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT 1 FROM specialtycare.dialysis_orders WHERE order_item_id = {orderItemId} FOR UPDATE", ct);
}

/// <summary>
/// Dialysis enrolment, scheduling and sessions (DIA-01..05). Sero-segregation, machine disinfection and dialyzer
/// ownership are checked by the domain on the exact machine and dialyzer being connected; double booking of a
/// machine or patient per shift is additionally prevented by filtered unique indexes.
/// </summary>
public sealed class DialysisService(
    HospitalDbContext db,
    INumberSeries numbers,
    SpecialtyChargeService charges,
    IRealtimePublisher realtime,
    ICurrentUser currentUser,
    IAuditLogger audit,
    PatientAccessGuard guard,
    TimeProvider time)
{
    private static readonly DialysisSessionStatus[] ActiveStatuses =
        [DialysisSessionStatus.Scheduled, DialysisSessionStatus.InProgress, DialysisSessionStatus.Completed];

    public async Task<Result<Guid>> SaveProfileAsync(Guid patientId, SaveDialysisProfileRequest request, CancellationToken ct)
    {
        // Enrolling or changing the dialysis profile writes the patient's record: only someone who may open the chart (EHR-07), as GetProfile.
        var access = await guard.EnsureCanOpenChartAsync(patientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        var patient = await SpecialtyLookups.EnsurePatientAsync(db, patientId, ct);
        if (patient.IsFailure)
        {
            return patient.Error!;
        }

        var nephrologist = await SpecialtyLookups.EnsurePractitionersAsync(db, [("nephrologistId", request.NephrologistId)], ct);
        if (nephrologist.IsFailure)
        {
            return nephrologist.Error!;
        }

        var profile = await db.Set<DialysisPatientProfile>().FirstOrDefaultAsync(p => p.PatientId == patientId, ct);
        if (profile is null)
        {
            if (currentUser.FacilityId is not { } facilityId)
            {
                return Error.Rule("facility.required", "Select a facility first.");
            }


            // The infection status decides the machine, so it never comes with the form: a new patient is awaiting serology until
            // the lab result that supports a status is recorded (InfectionStatusService), and from then on it changes only there.
            profile = new DialysisPatientProfile
            {
                FacilityId = facilityId,
                PatientId = patientId,
                EnrolledOn = time.Today(),
                SeroStatus = SeroStatus.AwaitingSerology,
                SeroTestedOn = null,
            };
            db.Add(profile);
        }
        else
        {
            db.SetExpectedVersion(profile, request.Version);
        }

        profile.DryWeightKg = request.DryWeightKg;
        profile.VascularAccess = request.VascularAccess;
        profile.AccessSite = Clean(request.AccessSite);
        profile.AccessCreatedOn = request.AccessCreatedOn;
        profile.ScheduleDays = request.ScheduleDays.Distinct().Order().ToList();
        profile.Shift = request.Shift;
        profile.SessionMinutes = request.SessionMinutes;
        profile.ReusePolicy = request.ReusePolicy;
        profile.MaxDialyzerUses = request.MaxDialyzerUses;
        profile.NephrologistId = request.NephrologistId;
        profile.PrimaryDiagnosis = Clean(request.PrimaryDiagnosis);
        profile.AnticoagulationNotes = Clean(request.AnticoagulationNotes);
        profile.IsActive = request.IsActive;

        await db.SaveChangesAsync(ct);
        await PublishAsync(profile.FacilityId, null, ct);
        return profile.Id;
    }

    public async Task<Result<Dialyzer>> RegisterDialyzerAsync(Guid patientId, RegisterDialyzerRequest request, CancellationToken ct)
    {
        // A dialyzer is the patient's own, on their dialysis profile: only someone who may open the chart (EHR-07), as GetProfile.
        var access = await guard.EnsureCanOpenChartAsync(patientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        var profile = await ActiveProfileAsync(patientId, ct);
        if (profile.IsFailure)
        {
            return profile.Error!;
        }

        var dialyzer = NewDialyzer(profile.Value, request);
        db.Add(dialyzer);
        await db.SaveChangesAsync(ct);
        return dialyzer;
    }

    public async Task<Result> DiscardDialyzerAsync(Guid dialyzerId, string reason, CancellationToken ct)
    {
        var dialyzer = await db.Set<Dialyzer>().FirstOrDefaultAsync(d => d.Id == dialyzerId, ct);
        if (dialyzer is null)
        {
            return Error.NotFound(nameof(Dialyzer), dialyzerId);
        }

        dialyzer.Discard(reason, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    public async Task<Result> RecordDisinfectionAsync(Guid machineId, string method, CancellationToken ct)
    {
        var machine = await db.Set<DialysisMachine>().FirstOrDefaultAsync(m => m.Id == machineId, ct);
        if (machine is null)
        {
            return Error.NotFound(nameof(DialysisMachine), machineId);
        }

        var result = machine.RecordDisinfection(method, time.GetUtcNow());
        if (result.IsFailure)
        {
            return result;
        }

        await db.SaveChangesAsync(ct);
        await PublishAsync(machine.FacilityId, null, ct);
        return Result.Success();
    }

    public async Task<Result<Guid>> ScheduleAsync(ScheduleDialysisRequest request, CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facilityId)
        {
            return Error.Rule("facility.required", "Select a facility first.");
        }

        var patient = await SpecialtyLookups.EnsurePatientAsync(db, request.PatientId, ct);
        if (patient.IsFailure)
        {
            return patient.Error!;
        }

        if (await SpecialtyLookups.EnsureEncounterAsync(db, request.PatientId, request.AdmissionId, request.VisitId, ct) is { IsFailure: true } encounter)
        {
            return encounter.Error!;
        }

        var profile = await ActiveProfileAsync(request.PatientId, ct);
        if (profile.IsFailure)
        {
            return profile.Error!;
        }

        if (request.ScheduledDate < time.Today())
        {
            return Error.Field("scheduledDate", "Sessions cannot be scheduled in the past.");
        }

        if (await db.Set<DialysisSession>().AnyAsync(s => s.PatientId == request.PatientId && s.ScheduledDate == request.ScheduledDate
                                                          && s.Shift == request.Shift && ActiveStatuses.Contains(s.Status), ct))
        {
            return Error.Conflict("dialysis.patient_already_booked", "This patient already has a session in that shift.");
        }

        var (admissionId, visitId) = await SpecialtyLookups.EncounterAsync(db, request.PatientId, request.AdmissionId, request.VisitId, ct);
        // Judged on the day of the session, not the day it is booked: a result fresh today may be overdue by then.
        var sero = await SeroCheckAsync(profile.Value, request.RescreeningReason, request.ScheduledDate, ct);
        var session = new DialysisSession
        {
            FacilityId = facilityId,
            PatientId = request.PatientId,
            ProfileId = profile.Value.Id,
            AdmissionId = admissionId,
            VisitId = visitId,
            ScheduledDate = request.ScheduledDate,
            Shift = request.Shift,
            Status = DialysisSessionStatus.Scheduled,
        };

        var rescreened = session.CheckRescreening(sero);
        if (rescreened.IsFailure)
        {
            return rescreened.Error!;
        }

        if (request.MachineId is { } machineId)
        {
            var assigned = await AssignCoreAsync(session, machineId, profile.Value.SeroStatus, ct);
            if (assigned.IsFailure)
            {
                return assigned.Error!;
            }
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (request.OrderId is { } orderId && await BookForOrderAsync(session, orderId, ct) is { IsFailure: true } forOrder)
        {
            return forOrder.Error!;
        }

        session.SessionNumber = await numbers.NextAsync(SpecialtyCareNumberSeries.DialysisSession, facilityId, ct);
        db.Add(session);
        AuditRescreening(session, profile.Value, "scheduled");
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await PublishAsync(facilityId, session.ScheduledDate, ct);
        return session.Id;
    }

    public async Task<Result> AssignMachineAsync(Guid sessionId, Guid machineId, uint version, CancellationToken ct)
    {
        var session = await db.Set<DialysisSession>().FirstOrDefaultAsync(s => s.Id == sessionId, ct);
        if (session is null)
        {
            return Error.NotFound(nameof(DialysisSession), sessionId);
        }

        db.SetExpectedVersion(session, version);

        var profile = await ActiveProfileAsync(session.PatientId, ct);
        if (profile.IsFailure)
        {
            return profile;
        }

        var assigned = await AssignCoreAsync(session, machineId, profile.Value.SeroStatus, ct);
        return assigned.IsFailure ? assigned : await SaveAsync(session, ct);
    }

    public async Task<Result> RecordPreAssessmentAsync(Guid sessionId, PreDialysisRequest request, CancellationToken ct)
    {
        var session = await db.Set<DialysisSession>().FirstOrDefaultAsync(s => s.Id == sessionId, ct);
        if (session is null)
        {
            return Error.NotFound(nameof(DialysisSession), sessionId);
        }

        // Records the patient's vitals: only someone who may open the session's chart (EHR-07), as the session's Get.
        var access = await guard.EnsureCanOpenChartAsync(session.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        var result = session.RecordPreAssessment(
            new PreDialysisAssessment(request.WeightKg, request.Systolic, request.Diastolic, request.Pulse, request.TemperatureC, request.TargetUfMl),
            time.GetUtcNow());
        return result.IsFailure ? result : await SaveAsync(session, ct);
    }

    /// <summary>Connects the patient: sero-matched and disinfected machine, the patient's own usable dialyzer (or a new one).</summary>
    public async Task<Result> StartAsync(Guid sessionId, StartDialysisRequest request, CancellationToken ct)
    {
        var session = await db.Set<DialysisSession>().FirstOrDefaultAsync(s => s.Id == sessionId, ct);
        if (session is null)
        {
            return Error.NotFound(nameof(DialysisSession), sessionId);
        }

        // Connects the patient and records their dialysis: only someone who may open the session's chart (EHR-07), as the session's Get.
        var access = await guard.EnsureCanOpenChartAsync(session.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        var profile = await ActiveProfileAsync(session.PatientId, ct);
        if (profile.IsFailure)
        {
            return profile;
        }

        var machine = await db.Set<DialysisMachine>().FirstOrDefaultAsync(m => m.Id == request.MachineId, ct);
        if (machine is null)
        {
            return Error.Field("machineId", "Choose a dialysis machine.");
        }

        if (await MachineBookedAsync(machine.Id, session, ct))
        {
            return Error.Conflict("dialysis.machine_booked", $"Machine {machine.Code} is booked for another patient in this shift.");
        }

        Dialyzer dialyzer;
        if (request.DialyzerId is { } dialyzerId)
        {
            var existing = await db.Set<Dialyzer>().FirstOrDefaultAsync(d => d.Id == dialyzerId, ct);
            if (existing is null)
            {
                return Error.Field("dialyzerId", "Choose one of the patient's dialyzers.");
            }

            dialyzer = existing;
        }
        else
        {
            dialyzer = NewDialyzer(profile.Value, request.NewDialyzer!);
            db.Add(dialyzer);
        }

        var result = session.Start(machine, dialyzer, await SeroCheckAsync(profile.Value, request.RescreeningReason, time.Today(), ct), request.HeparinLoadingUnits,
            request.HeparinHourlyUnits, currentUser.Stamp(time.GetUtcNow()));
        if (result.IsFailure)
        {
            return result;
        }

        AuditRescreening(session, profile.Value, "started");
        return await SaveWithOrderAsync(session, order =>
        {
            order.SessionStarted(session.StartedAt ?? time.GetUtcNow());
            return Task.CompletedTask;
        }, ct);
    }

    public async Task<Result> AddReadingsAsync(Guid sessionId, AddDialysisReadingsRequest request, CancellationToken ct)
    {
        var session = await db.Set<DialysisSession>().FirstOrDefaultAsync(s => s.Id == sessionId, ct);
        if (session is null)
        {
            return Error.NotFound(nameof(DialysisSession), sessionId);
        }

        // Records the patient's readings: only someone who may open the session's chart (EHR-07), as the session's Get.
        var access = await guard.EnsureCanOpenChartAsync(session.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        var result = session.AddReadings(request.Readings);
        return result.IsFailure ? result : await SaveAsync(session, ct);
    }

    /// <summary>Ends the session, frees the machine (now due for disinfection) and posts the session charge.</summary>
    public async Task<Result> CompleteAsync(Guid sessionId, CompleteDialysisRequest request, CancellationToken ct)
    {
        var session = await db.Set<DialysisSession>().FirstOrDefaultAsync(s => s.Id == sessionId, ct);
        if (session is null)
        {
            return Error.NotFound(nameof(DialysisSession), sessionId);
        }

        // Records the patient's results and charges the session: only someone who may open the session's chart (EHR-07), as the session's Get.
        var access = await guard.EnsureCanOpenChartAsync(session.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        var machine = session.MachineId is { } machineId ? await db.Set<DialysisMachine>().FirstOrDefaultAsync(m => m.Id == machineId, ct) : null;
        if (machine is null)
        {
            return Error.Rule("dialysis.session_not_running", "Only a running session can be completed.");
        }

        var result = session.Complete(
            new PostDialysisAssessment(request.WeightKg, request.Systolic, request.Diastolic, request.Pulse, request.UfAchievedMl),
            request.Complications ?? [], request.ComplicationNotes, machine, time.GetUtcNow());
        if (result.IsFailure)
        {
            return result;
        }

        var outcome = await PostChargesAsync(session, ct);
        session.RecordCharges(outcome.Status, outcome.Error);
        return await SaveWithOrderAsync(session, async order =>
        {
            // This session is not saved as completed yet: it is counted with those that are.
            var done = await db.Set<DialysisSession>()
                .CountAsync(s => s.OrderId == order.Id && s.Id != session.Id && s.Status == DialysisSessionStatus.Completed, ct);
            order.SessionCompleted(done + 1, session.SessionNumber, session.EndedAt ?? time.GetUtcNow());
        }, ct);
    }

    public async Task<Result> CancelAsync(Guid sessionId, CancelDialysisRequest request, CancellationToken ct)
    {
        var session = await db.Set<DialysisSession>().FirstOrDefaultAsync(s => s.Id == sessionId, ct);
        if (session is null)
        {
            return Error.NotFound(nameof(DialysisSession), sessionId);
        }

        // Cancelling or marking the session missed changes the patient's record: only someone who may open the session's chart (EHR-07), as the session's Get.
        var access = await guard.EnsureCanOpenChartAsync(session.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        var result = session.Cancel(request.Reason, request.PatientDidNotCome);
        return result.IsFailure ? result : await SaveAsync(session, ct);
    }

    public async Task<Result<ChargeOutcome>> RetryChargesAsync(Guid sessionId, CancellationToken ct)
    {
        var session = await db.Set<DialysisSession>().FirstOrDefaultAsync(s => s.Id == sessionId, ct);
        if (session is null)
        {
            return Error.NotFound(nameof(DialysisSession), sessionId);
        }

        if (session.Status != DialysisSessionStatus.Completed)
        {
            return Error.Rule("dialysis.session_not_completed", "Charges are posted when the session is completed.");
        }

        var outcome = await PostChargesAsync(session, ct);
        session.RecordCharges(outcome.Status, outcome.Error);
        await db.SaveChangesAsync(ct);
        return outcome;
    }

    /// <summary>
    /// The patient's infection status and the date it rests on, with the doctor's reason when one is given to go ahead on an
    /// overdue re-screening. A reason counts only from the patient's nephrologist or a Consultant, signed in as themselves
    /// (their account is linked to the active practitioner); a resident or a visiting doctor is refused.
    /// </summary>
    /// <summary>
    /// The patient's serology as it stands on <paramref name="on"/>: the day the session is booked for when booking it, and
    /// today when it starts, so an overdue re-screening is caught when the session is booked, not only at the chair.
    /// </summary>
    private async Task<SeroCheck> SeroCheckAsync(DialysisPatientProfile profile, string? reason, DateOnly on, CancellationToken ct)
    {
        var doctor = false;
        if (currentUser.UserId is not null && currentUser.PractitionerId is { } practitionerId)
        {
            var practitioner = await db.Set<Practitioner>().AsNoTracking().Where(p => p.Id == practitionerId)
                .Select(p => new { p.IsActive, p.Kind }).FirstOrDefaultAsync(ct);
            doctor = practitioner is not null
                && SeroSegregation.MayOverride(practitionerId, practitioner.IsActive, practitioner.Kind == PractitionerKind.Consultant, profile.NephrologistId);
        }

        return new SeroCheck(profile.SeroStatus, profile.SeroTestedOn, on,
            string.IsNullOrWhiteSpace(reason) ? null : new RescreeningOverride(reason, currentUser.UserId, currentUser.DisplayName ?? currentUser.UserName ?? "Staff", doctor));
    }

    /// <summary>A session that goes ahead on an overdue re-screening is audited at Critical, with the doctor's reason.</summary>
    private void AuditRescreening(DialysisSession session, DialysisPatientProfile profile, string what)
    {
        if (!session.RescreeningOverdue)
        {
            return;
        }

        var tested = profile.SeroTestedOn is { } on ? on.ToString("dd MMM yyyy", System.Globalization.CultureInfo.InvariantCulture) : "never";
        audit.Add(new AuditEntry(AuditCategories.Clinical, "dialysis.rescreening_overridden",
            $"Dialysis session {what} for a sero-negative patient on an overdue re-screening (last tested {tested}) by {session.RescreeningOverrideByName}: "
            + session.RescreeningOverrideReason)
        {
            PatientId = session.PatientId,
            EntityType = nameof(DialysisSession),
            EntityId = session.Id.ToString(),
            Severity = AuditSeverity.Critical,
            Details = new { reason = session.RescreeningOverrideReason, by = session.RescreeningOverrideByUserId, profile.SeroStatus, profile.SeroTestedOn },
        });
    }

    private async Task<Result> AssignCoreAsync(DialysisSession session, Guid machineId, SeroStatus seroStatus, CancellationToken ct)
    {
        var machine = await db.Set<DialysisMachine>().AsNoTracking().FirstOrDefaultAsync(m => m.Id == machineId && m.IsActive, ct);
        if (machine is null)
        {
            return Error.Field("machineId", "Choose an active dialysis machine.");
        }

        if (await MachineBookedAsync(machineId, session, ct))
        {
            return Error.Conflict("dialysis.machine_booked", $"Machine {machine.Code} is already booked in this shift.");
        }

        if (seroStatus == SeroStatus.AwaitingSerology && machine.SeroDedication != SeroStatus.AwaitingSerology
            && !await db.Set<DialysisMachine>().AnyAsync(m => m.IsActive && m.SeroDedication == SeroStatus.AwaitingSerology, ct))
        {
            return Error.Rule("dialysis.no_awaiting_serology_machine",
                "This patient's infection status is not recorded yet (awaiting serology), and no machine in this facility is dedicated to patients awaiting serology. "
                + "A dialysis administrator sets one up (Dialysis machines, dedication: awaiting serology) before the patient is booked, or the patient's result is recorded first.");
        }

        return session.AssignMachine(machine, seroStatus);
    }

    /// <summary>
    /// Books the session for the doctor's order: the patient's, open, with a session still to book. The order is locked while
    /// its sessions are counted (<see cref="DialysisOrderLocks"/>), so two bookings at the same moment cannot both take its last
    /// session, and a booking made as the line is cancelled in the EMR waits for the cancellation, then is refused. Runs inside
    /// the booking's transaction.
    /// </summary>
    private async Task<Result> BookForOrderAsync(DialysisSession session, Guid orderId, CancellationToken ct)
    {
        await DialysisOrderLocks.LockAsync(db, orderId, ct);
        var order = await db.Set<DialysisOrder>().AsNoTracking().FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null || order.PatientId != session.PatientId)
        {
            return Error.Field("orderId", "Choose one of this patient's dialysis orders.");
        }

        var booked = await db.Set<DialysisSession>().CountAsync(s => s.OrderId == orderId && ActiveStatuses.Contains(s.Status), ct);
        var bookable = order.CanBook(booked);
        if (bookable.IsFailure)
        {
            return bookable;
        }

        session.OrderId = orderId;
        return Result.Success();
    }

    /// <summary>
    /// Saves a session's start or completion. For a session booked for a doctor's order, <paramref name="progress"/> tells the
    /// order how far its sessions have got, the order locked to the commit (<see cref="DialysisOrderLocks"/>): of two of its
    /// sessions completed at the same moment, the second counts the first.
    /// </summary>
    private async Task<Result> SaveWithOrderAsync(DialysisSession session, Func<DialysisOrder, Task> progress, CancellationToken ct)
    {
        if (session.OrderId is not { } orderId)
        {
            return await SaveAsync(session, ct);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await DialysisOrderLocks.LockAsync(db, orderId, ct);
        if (await db.Set<DialysisOrder>().FirstOrDefaultAsync(o => o.Id == orderId, ct) is { } order)
        {
            await progress(order);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await PublishAsync(session.FacilityId, session.ScheduledDate, ct);
        return Result.Success();
    }

    private Task<bool> MachineBookedAsync(Guid machineId, DialysisSession session, CancellationToken ct) =>
        db.Set<DialysisSession>().AnyAsync(s => s.Id != session.Id && s.MachineId == machineId && s.ScheduledDate == session.ScheduledDate
                                                && s.Shift == session.Shift && ActiveStatuses.Contains(s.Status), ct);

    private async Task<Result<DialysisPatientProfile>> ActiveProfileAsync(Guid patientId, CancellationToken ct)
    {
        var profile = await db.Set<DialysisPatientProfile>().AsNoTracking().FirstOrDefaultAsync(p => p.PatientId == patientId && p.IsActive, ct);
        return profile is null
            ? Error.Rule("dialysis.not_enrolled", "This patient is not enrolled in the dialysis unit, or the enrolment is inactive. Enrol or reactivate the patient's dialysis profile first; the infection status is recorded afterwards, on a lab result.")
            : profile;
    }

    private Dialyzer NewDialyzer(DialysisPatientProfile profile, RegisterDialyzerRequest request) => new()
    {
        FacilityId = profile.FacilityId,
        PatientId = profile.PatientId,
        SerialNumber = request.SerialNumber.Trim().ToUpperInvariant(),
        Brand = Clean(request.Brand),
        Model = Clean(request.Model),
        SurfaceAreaM2 = request.SurfaceAreaM2,
        MaxUses = profile.EffectiveMaxDialyzerUses,
    };

    private async Task<ChargeOutcome> PostChargesAsync(DialysisSession session, CancellationToken ct)
    {
        var lines = new List<ChargeLine>
        {
            new(ChargeSources.Dialysis, $"{session.Id}:session", session.PatientId, session.VisitId, session.AdmissionId, DialysisServiceCodes.Session,
                Description: $"Haemodialysis {session.SessionNumber}", ServiceDate: session.StartedAt),
        };

        if (session.DialyzerUseNumber == 1 && session.DialyzerId is { } dialyzerId)
        {
            lines.Add(new ChargeLine(ChargeSources.Dialysis, $"dialyzer:{dialyzerId}", session.PatientId, session.VisitId, session.AdmissionId,
                DialysisServiceCodes.Dialyzer, Description: "New dialyzer", ServiceDate: session.StartedAt));
        }

        return await charges.PostAsync(lines, ct);
    }

    private async Task<Result> SaveAsync(DialysisSession session, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        await PublishAsync(session.FacilityId, session.ScheduledDate, ct);
        return Result.Success();
    }

    private Task PublishAsync(Guid facilityId, DateOnly? date, CancellationToken ct) =>
        realtime.FacilityChangedAsync(facilityId, SpecialtyRealtime.DialysisChanged, new { date }, ct);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
