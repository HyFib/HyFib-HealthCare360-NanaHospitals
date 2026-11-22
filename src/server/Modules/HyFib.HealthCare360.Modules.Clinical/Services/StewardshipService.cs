using HyFib.HealthCare360.Modules.Clinical.Domain.Stewardship;
using HyFib.HealthCare360.Modules.Clinical.Features.Stewardship;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.Clinical.Services;

/// <summary>
/// Antimicrobial stewardship: the restricted antibiotics on signed prescriptions, the team's approval, and the review of
/// each course at 72 hours or when the culture comes back. The list is the WHO AWaRe classification with the hospital's
/// policy (<see cref="Aware"/>); <c>ams.restricted.extra</c> adds antibiotics to it.
/// </summary>
internal sealed class StewardshipService(HospitalDbContext db, PatientAccessGuard guard, ICurrentUser currentUser, TimeProvider time)
{
    public const string ExtraRestrictedSetting = "ams.restricted.extra";
    public const string AlertType = "clinical.ams-alert";
    private const string Restricted = "Restricted";

    public Task<AntimicrobialApproval?> FindAsync(Guid id, CancellationToken ct) =>
        db.Set<AntimicrobialApproval>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);

    /// <summary>The queue: waiting for a decision, due for review, or all of the last 30 days; <paramref name="mine"/> keeps the user's own prescriptions.</summary>
    public async Task<IReadOnlyList<AntimicrobialApprovalDto>> ListAsync(ApprovalQueue queue, bool mine, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var query = db.Set<AntimicrobialApproval>().AsNoTracking();
        if (mine)
        {
            var me = currentUser.UserId;
            var practitioner = currentUser.PractitionerId;
            query = query.Where(a => a.PrescribedByUserId == me || (practitioner != null && a.PrescribedByPractitionerId == practitioner));
        }

        query = queue switch
        {
            ApprovalQueue.Pending => query.Where(a => a.Status == ApprovalStatus.Pending),
            ApprovalQueue.ReviewDue => query.Where(a => a.Status != ApprovalStatus.Rejected && a.Status != ApprovalStatus.Withdrawn && a.ReviewDecision == null
                                                        && (a.CultureReleasedAt != null || a.PrescribedAt <= now - AntimicrobialApproval.ReviewAt)),
            _ => query.Where(a => a.PrescribedAt >= now.AddDays(-30)),
        };
        var approvals = await query.OrderBy(a => a.PrescribedAt).Take(500).ToListAsync(ct);
        return await DtosAsync(approvals, ct);
    }

    public async Task<AntimicrobialApprovalDto> DtoAsync(AntimicrobialApproval approval, CancellationToken ct) => (await DtosAsync([approval], ct))[0];

    public async Task<Result<AntimicrobialApprovalDto>> JustifyAsync(Guid id, JustifyRequest request, CancellationToken ct)
    {
        var approval = await db.Set<AntimicrobialApproval>().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (approval is null)
        {
            return Error.NotFound("Antibiotic approval", id);
        }

        if (!approval.IsPrescriber(currentUser.UserId, currentUser.PractitionerId))
        {
            return Error.Forbidden("ams.not_prescriber", "The prescribing doctor gives the justification.");
        }

        db.SetExpectedVersion(approval, request.Version);
        var justified = approval.Justify(request.Site, request.Indication, request.Empirical, request.CultureSent);
        return justified.IsFailure ? justified.Error! : await SaveAsync(approval, ct);
    }

    /// <summary>
    /// The team's decision. Its save waits for a pharmacy issue that read the request FOR SHARE (<see cref="LockedAsync"/>), so a
    /// rejection recorded as a vial is issued is read by the issue, or recorded after it.
    /// </summary>
    public async Task<Result<AntimicrobialApprovalDto>> DecideAsync(Guid id, DecideRequest request, CancellationToken ct)
    {
        var approval = await db.Set<AntimicrobialApproval>().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (approval is null)
        {
            return Error.NotFound("Antibiotic approval", id);
        }

        db.SetExpectedVersion(approval, request.Version);
        var decided = approval.Decide(request.Approve, request.Days, request.Notes, currentUser.UserId, Me, time.GetUtcNow(), currentUser.PractitionerId);
        return decided.IsFailure ? decided.Error! : await SaveAsync(approval, ct);
    }

    /// <summary>The review of a course: by the stewardship team, or by the prescriber. Its save waits for an issue, as a decision's does.</summary>
    public async Task<Result<AntimicrobialApprovalDto>> ReviewAsync(Guid id, ReviewRequest request, bool steward, CancellationToken ct)
    {
        var approval = await db.Set<AntimicrobialApproval>().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (approval is null)
        {
            return Error.NotFound("Antibiotic approval", id);
        }

        if (!steward && !approval.IsPrescriber(currentUser.UserId, currentUser.PractitionerId))
        {
            return Error.Forbidden("ams.not_prescriber", "The prescribing doctor or the stewardship team reviews the course.");
        }

        db.SetExpectedVersion(approval, request.Version);
        var reviewed = approval.Review(request.Decision, request.Notes, Me, time.GetUtcNow());
        return reviewed.IsFailure ? reviewed.Error! : await SaveAsync(approval, ct);
    }

    public async Task<StewardshipReport> ReportAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(5.5));
        var end = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(5.5));
        var approvals = await db.Set<AntimicrobialApproval>().AsNoTracking().Where(a => a.PrescribedAt >= start && a.PrescribedAt < end).ToListAsync(ct);
        var now = time.GetUtcNow();
        var hours = approvals.Where(a => a.DecidedAt is not null).Select(a => (a.DecidedAt!.Value - a.PrescribedAt).TotalHours).Order().ToList();
        var justified = approvals.Where(a => a.CultureSent is not null).ToList();
        return new StewardshipReport(
            from, to,
            [.. Enum.GetValues<AwareGroup>().Select(g => approvals.Where(a => a.Group == g).ToList())
                .Select((list, i) => new StewardshipGroupCount((AwareGroup)i, list.Count, list.Count(a => a.Status == ApprovalStatus.Approved),
                    list.Count(a => a.Status == ApprovalStatus.Rejected), list.Count(a => a.Status == ApprovalStatus.Pending),
                    list.Count(a => a.Status == ApprovalStatus.Withdrawn)))],
            hours.Count == 0 ? null : Math.Round(hours.Count % 2 == 1 ? hours[hours.Count / 2] : (hours[(hours.Count / 2) - 1] + hours[hours.Count / 2]) / 2, 1),
            // Late from the request's own time: a window carried over from another request makes no request late.
            approvals.Count(a => a.DecidedLate(now)),
            justified.Count == 0 ? null : (int)Math.Round(100.0 * justified.Count(a => a.CultureSent == true) / justified.Count),
            approvals.Count(a => a.ReviewDecision is not null),
            Enum.GetValues<StewardshipDecision>().ToDictionary(d => d, d => approvals.Count(a => a.ReviewDecision == d)));
    }

    private string Me => currentUser.DisplayName ?? currentUser.UserName ?? "Staff";

    private async Task<Result<AntimicrobialApprovalDto>> SaveAsync(AntimicrobialApproval approval, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        return await DtoAsync(approval, ct);
    }

    /// <summary>The approvals with their patients; a restricted patient the user may not open shows initials.</summary>
    private async Task<List<AntimicrobialApprovalDto>> DtosAsync(IReadOnlyCollection<AntimicrobialApproval> approvals, CancellationToken ct)
    {
        var ids = approvals.Select(a => a.PatientId).Distinct().ToList();
        var patients = await db.Set<Patient>().AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var vip = patients.Values.Where(p => p.IsVip).Select(p => p.Id).ToList();
        var openable = vip.Count == 0 ? new HashSet<Guid>() : (await guard.OpenableAsync(vip, ct)).ToHashSet();
        var now = time.GetUtcNow();
        return approvals.Select(a =>
        {
            var p = patients.GetValueOrDefault(a.PatientId);
            var hidden = p is { IsVip: true } && !openable.Contains(p.Id);
            return new AntimicrobialApprovalDto(
                a.Id, a.PatientId, hidden ? PatientNames.Restricted(p!.FullName) : p?.FullName ?? string.Empty, hidden ? Restricted : p?.Uhid ?? string.Empty,
                a.PrescriptionNumber, a.AdmissionId is not null, a.IsWardOrder, a.DrugName, a.Antimicrobial, a.Group, a.Dose, a.Route, a.DurationDays, a.PrescribedByName,
                a.PrescribedAt, a.Site, a.Indication, a.Empirical, a.CultureSent, a.Status, a.ApprovalDueBy, a.ApprovalOverdue(now), a.DecidedByName,
                a.DecidedAt, a.ApprovedDays, a.DecisionNotes, a.Organism, a.Susceptibility, a.CultureReleasedAt, a.ReviewDue(now), a.ReviewDecision,
                a.ReviewedByName, a.ReviewedAt, a.ReviewNotes, a.IsPrescriber(currentUser.UserId, currentUser.PractitionerId), a.Version,
                a.WithdrawnAt, a.WithdrawnReason);
        }).ToList();
    }
}

/// <summary>
/// A signed prescription with a restricted antibiotic asks the stewardship team for approval, in the prescriber's own
/// transaction, and alerts the team.
/// </summary>
internal sealed class AntimicrobialApprovalOpener(
    HospitalDbContext db, ISettingsService settings, IOutbox outbox, ICurrentUser currentUser) : IDomainEventHandler<PrescriptionSigned>
{
    /// <summary>The antibiotics the hospital added to the restricted list (<c>ams.restricted.extra</c>).</summary>
    internal static async Task<string[]> ExtraRestrictedAsync(ISettingsService settings, Guid facilityId, CancellationToken cancellationToken) =>
        (await settings.GetAsync<string?>(StewardshipService.ExtraRestrictedSetting, facilityId, cancellationToken) ?? string.Empty)
            .Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public async Task HandleAsync(PrescriptionSigned signed, CancellationToken cancellationToken)
    {
        var extra = await ExtraRestrictedAsync(settings, signed.FacilityId, cancellationToken);
        var lineIds = signed.Lines.Select(l => l.LineId).ToList();
        var known = await db.Set<AntimicrobialApproval>().Where(a => lineIds.Contains(a.PrescriptionLineId)).Select(a => a.PrescriptionLineId)
            .ToListAsync(cancellationToken);
        var opened = new List<string>();
        foreach (var line in signed.Lines.Where(l => !known.Contains(l.LineId)))
        {
            if ((Aware.Find(line.GenericName) ?? Aware.Find(line.DrugName)) is not { } antimicrobial || !Aware.IsRestricted(antimicrobial, extra))
            {
                continue;
            }

            var carry = await FirstDoseWindow.CarriedAsync(db, signed.PatientId, signed.AdmissionId, signed.VisitId, antimicrobial.Name, signed.SignedAt, cancellationToken);
            db.Add(new AntimicrobialApproval
            {
                FacilityId = signed.FacilityId,
                PatientId = signed.PatientId,
                PrescriptionId = signed.PrescriptionId,
                PrescriptionNumber = signed.PrescriptionNumber,
                PrescriptionLineId = line.LineId,
                AdmissionId = signed.AdmissionId,
                VisitId = signed.VisitId,
                DrugName = line.DrugName,
                Antimicrobial = antimicrobial.Name,
                Group = antimicrobial.Group,
                Dose = line.Dose,
                Route = line.Route,
                DurationDays = line.DurationDays,
                PrescribedByUserId = currentUser.UserId,
                PrescribedByName = currentUser.DisplayName ?? currentUser.UserName ?? "Doctor",
                PrescribedAt = signed.SignedAt,
                FirstDoseDueBy = carry?.DueBy,
                FollowsRejection = carry?.AfterRejection ?? false,
            });
            opened.Add($"{line.DrugName} ({antimicrobial.Group})");
        }

        if (opened.Count > 0)
        {
            outbox.Enqueue(StewardshipService.AlertType, new StewardshipAlert(
                signed.FacilityId, "Restricted antibiotic waiting for approval",
                $"{string.Join(", ", opened)} on prescription {signed.PrescriptionNumber}: approve or reject within 24 hours.", "/ams"),
                signed.FacilityId, expiresIn: TimeSpan.FromDays(1));
        }
    }
}

/// <summary>
/// A culture result released for a patient on a restricted antibiotic: the course's review falls due, with the isolate
/// and this antibiotic's result on its antibiogram. Called by the laboratory in the release's own transaction.
/// </summary>
public sealed class AntimicrobialCultureReview(HospitalDbContext db, IOutbox outbox)
{
    public async Task CultureReleasedAsync(
        Guid facilityId, Guid patientId, Guid resultId, string organism, IReadOnlyList<(string Antibiotic, string Interpretation)> antibiogram,
        DateTimeOffset releasedAt, CancellationToken ct)
    {
        var running = await db.Set<AntimicrobialApproval>()
            .Where(a => a.PatientId == patientId && a.Status != ApprovalStatus.Rejected && a.Status != ApprovalStatus.Withdrawn && a.ReviewDecision == null
                        && a.PrescribedAt >= releasedAt.AddDays(-30))
            .ToListAsync(ct);
        foreach (var approval in running)
        {
            var antimicrobial = Aware.All.FirstOrDefault(a => a.Name == approval.Antimicrobial);
            approval.CultureReleased(resultId, organism, antimicrobial is null ? null : Aware.Susceptibility(antimicrobial, antibiogram), releasedAt);
        }

        if (running.Count > 0)
        {
            outbox.Enqueue(StewardshipService.AlertType, new StewardshipAlert(
                facilityId, "Culture result for a patient on a restricted antibiotic",
                $"{organism} isolated. Review {string.Join(", ", running.Select(a => a.DrugName).Distinct())}: continue, narrow or stop.", "/ams"),
                facilityId, expiresIn: TimeSpan.FromDays(1));
        }
    }
}

/// <summary>
/// Where the first doses' window of a new request ends. It is decided where requests are raised, for a prescription's line and
/// a ward order alike, from the patient's other requests for the same antibiotic in the same stay
/// (<see cref="AntimicrobialApproval.CarriedFirstDoses"/>): stopping an order and writing it again, or writing a second one
/// alongside it, does not start the 24 hours again; a request of another stay, one more than 7 days old, or one withdrawn
/// when its line ended, does not take them away.
/// </summary>
internal static class FirstDoseWindow
{
    public static async Task<FirstDoseCarry?> CarriedAsync(
        HospitalDbContext db, Guid patientId, Guid? admissionId, Guid? visitId, string antimicrobial, DateTimeOffset prescribedAt, CancellationToken ct)
    {
        var query = db.Set<AntimicrobialApproval>().AsNoTracking().Where(a => a.PatientId == patientId && a.Antimicrobial == antimicrobial);
        if (admissionId is { } admission)
        {
            query = query.Where(a => a.AdmissionId == admission);
        }
        else if (visitId is { } visit)
        {
            query = query.Where(a => a.AdmissionId == null && a.VisitId == visit);
        }
        else
        {
            return null;
        }

        var since = prescribedAt - AntimicrobialApproval.CarryOver;
        var saved = await query
            .Where(a => (a.Status == ApprovalStatus.Pending && a.PrescribedAt >= since)
                        || (a.Status == ApprovalStatus.Rejected && (a.DecidedAt ?? a.PrescribedAt) >= since))
            .ToListAsync(ct);

        // Requests raised earlier in the same save are not in the database yet, and one changed in it (withdrawn) is read as it
        // now stands, not as the database still has it.
        var tracked = db.Set<AntimicrobialApproval>().Local.Where(a => a.PatientId == patientId && a.Antimicrobial == antimicrobial).ToList();
        return AntimicrobialApproval.CarriedFirstDoses([.. saved.Where(a => tracked.All(t => t.Id != a.Id)), .. tracked], admissionId, visitId, prescribedAt);
    }
}

/// <summary>
/// Pending requests withdrawn because their line ended before the team decided: a ward order stopped, a prescription cancelled,
/// a stay ended. Each is audited (<c>ams.request_withdrawn</c>), in the caller's own save.
/// </summary>
internal static class StewardshipWithdrawals
{
    public const string AuditAction = "ams.request_withdrawn";

    /// <summary>Withdraws the requests still pending among <paramref name="requests"/>; how many it withdrew.</summary>
    public static int Withdraw(IEnumerable<AntimicrobialApproval> requests, string reason, DateTimeOffset now, IAuditLogger audit)
    {
        var withdrawn = 0;
        foreach (var approval in requests)
        {
            if (!approval.Withdraw(reason, now))
            {
                continue;
            }

            withdrawn++;
            audit.Add(new AuditEntry(AuditCategories.Clinical, AuditAction,
                $"{approval.DrugName} ({approval.Antimicrobial}, {approval.Group}): stewardship request withdrawn undecided: {approval.WithdrawnReason}")
            {
                PatientId = approval.PatientId,
                EntityType = nameof(AntimicrobialApproval),
                EntityId = approval.Id.ToString(),
                Details = new { approval.PrescriptionId, approval.PrescriptionLineId, approval.WardOrderId, approval.AdmissionId, approval.PrescribedAt },
            });
        }

        return withdrawn;
    }
}

/// <summary>
/// Stewardship as the other modules ask it (<see cref="IAntimicrobialStewardship"/>): the pharmacy before it issues, for a
/// prescription's lines or to a patient's ward; the ward when it raises the request of a ward order, withdraws it when the
/// line stops, shows the request that covers a chart line, and charts a dose. A ward order's request is the one a prescription
/// line's is: the same restricted list, the same <see cref="AntimicrobialApproval"/> and queue, marked as a ward order, with
/// the same 24 hours for the first doses. A line without a request of its own (one the pharmacy made on the chart, a dose
/// with no order, or a line whose request was withdrawn) is judged on the patient and the antibiotic: an approved request for
/// it in force, or a pending one inside its first 24 hours. An approved request is judged by the same rule everywhere: in
/// force, within the days approved and not stopped at its review.
/// </summary>
internal sealed class AntimicrobialStewardship(HospitalDbContext db, TimeProvider time, ISettingsService settings, IOutbox outbox, IAuditLogger audit)
    : IAntimicrobialStewardship
{
    public async Task<string?> IssueRefusalAsync(IReadOnlyCollection<Guid> prescriptionLineIds, CancellationToken cancellationToken)
    {
        if (prescriptionLineIds.Count == 0)
        {
            return null;
        }

        // Approved ones too: an approval goes on covering the line only while it is in force. Read FOR SHARE, so in the
        // pharmacy's issue they stay as read until it commits.
        var ids = await db.Set<AntimicrobialApproval>().AsNoTracking()
            .Where(a => prescriptionLineIds.Contains(a.PrescriptionLineId))
            .Select(a => a.Id)
            .ToListAsync(cancellationToken);
        var approvals = (await LockedAsync(ids, cancellationToken)).Where(a => prescriptionLineIds.Contains(a.PrescriptionLineId)).ToList();
        var now = time.GetUtcNow();
        return approvals.Select(a => a.IssueRefusal(now)).FirstOrDefault(r => r is not null);
    }

    public async Task<WardAntimicrobialRequest?> RequestForWardOrderAsync(WardAntimicrobialOrder order, CancellationToken cancellationToken)
    {
        var antimicrobial = await RestrictedAsync(order.FacilityId, order.DrugItemId, order.GenericName, order.DrugName, cancellationToken);
        if (antimicrobial is null)
        {
            return null;
        }

        var carry = await FirstDoseWindow.CarriedAsync(db, order.PatientId, order.AdmissionId, null, antimicrobial.Name, order.OrderedAt, cancellationToken);
        var approval = AntimicrobialApproval.ForWardOrder(order, antimicrobial, carry);
        db.Add(approval);
        outbox.Enqueue(StewardshipService.AlertType, new StewardshipAlert(
            order.FacilityId, "Restricted antibiotic waiting for approval",
            $"{order.DrugName} ({antimicrobial.Group}) ordered on the ward chart by {order.PrescribedByName}: approve or reject within 24 hours.", "/ams"),
            order.FacilityId, expiresIn: TimeSpan.FromDays(1));
        return ToRequest(approval, time.GetUtcNow());
    }

    public async Task<IReadOnlyDictionary<Guid, WardAntimicrobialRequest>> RequestsForMedicinesAsync(
        IReadOnlyCollection<WardMedicineRef> medicines, CancellationToken cancellationToken)
    {
        var lines = medicines.Where(m => m.OrderId is not null).ToList();
        if (lines.Count == 0)
        {
            return new Dictionary<Guid, WardAntimicrobialRequest>();
        }

        var patients = lines.Select(m => m.PatientId).Distinct().ToList();
        var approvals = await db.Set<AntimicrobialApproval>().AsNoTracking().Where(a => patients.Contains(a.PatientId)).ToListAsync(cancellationToken);
        var now = time.GetUtcNow();
        var found = new Dictionary<Guid, WardAntimicrobialRequest>();
        var unmatched = new List<WardMedicineRef>();
        foreach (var line in lines)
        {
            if (Own(approvals, line) is not { } own)
            {
                unmatched.Add(line);
            }
            else
            {
                // A withdrawn request covers nothing: the line is judged on the patient's requests for the antibiotic in its stay, as one with none.
                found[line.OrderId!.Value] = ToRequest(own, now, own.Status == ApprovalStatus.Withdrawn
                    ? PatientRefusal(approvals.Where(a => OfStay(a, line) && a.Antimicrobial == own.Antimicrobial).ToList(), own.Group, line.DrugName, now)
                    : own.ChartingRefusal(now));
            }
        }

        // A line with no request of its own is covered by the patient's best request for the same antibiotic in the line's stay.
        var masters = await MasterNamesAsync([.. unmatched.Where(m => m.DrugItemId is not null).Select(m => m.DrugItemId!.Value)], cancellationToken);
        foreach (var line in unmatched)
        {
            var antimicrobial = Aware.Find(line.DrugItemId is { } itemId ? masters.GetValueOrDefault(itemId) : null) ?? Aware.Find(line.GenericName) ?? Aware.Find(line.DrugName);
            if (antimicrobial is null)
            {
                continue;
            }

            var mine = approvals.Where(a => OfStay(a, line) && a.Antimicrobial == antimicrobial.Name).ToList();
            if (BestRequest(mine, now) is { } best)
            {
                found[line.OrderId!.Value] = ToRequest(best, now, PatientRefusal(mine, antimicrobial.Group, line.DrugName, now));
            }
        }

        return found;
    }

    public async Task<bool> CoversAsync(WardMedicineRef medicine, CancellationToken cancellationToken)
    {
        var keys = Keys(medicine);
        if (keys.Count > 0 && await db.Set<AntimicrobialApproval>().AsNoTracking()
                .AnyAsync(a => a.PatientId == medicine.PatientId && keys.Contains(a.PrescriptionLineId), cancellationToken))
        {
            return true;
        }

        return await RestrictedAsync(medicine.FacilityId, medicine.DrugItemId, medicine.GenericName, medicine.DrugName, cancellationToken) is not null;
    }

    public async Task<string?> DoseRefusalAsync(WardMedicineRef medicine, DateTimeOffset at, CancellationToken cancellationToken)
    {
        // A request of the order's own (a ward order's is keyed by the order, a prescription's by its line) decides, unless it
        // was withdrawn: then the line is judged on the patient and the antibiotic, as one with no request.
        // Read FOR SHARE, as the pharmacy's checks are: in the MAR's transaction, a decision, a review or a withdrawal recorded as
        // the dose is charted waits for it, or is waited for and read.
        var keys = Keys(medicine);
        var own = keys.Count == 0
            ? null
            : (await LockedAsync(
                    await db.Set<AntimicrobialApproval>().AsNoTracking()
                        .Where(a => a.PatientId == medicine.PatientId && keys.Contains(a.PrescriptionLineId))
                        .Select(a => a.Id)
                        .ToListAsync(cancellationToken),
                    cancellationToken))
                .FirstOrDefault(a => a.PatientId == medicine.PatientId && keys.Contains(a.PrescriptionLineId));
        if (own is not null && own.Status != ApprovalStatus.Withdrawn)
        {
            return own.ChartingRefusal(at);
        }

        string name;
        AwareGroup group;
        if (own is not null)
        {
            (name, group) = (own.Antimicrobial, own.Group);
        }
        else if (await RestrictedAsync(medicine.FacilityId, medicine.DrugItemId, medicine.GenericName, medicine.DrugName, cancellationToken) is { } antimicrobial)
        {
            (name, group) = (antimicrobial.Name, antimicrobial.Group);
        }
        else
        {
            return null;
        }

        // Only the requests of the stay whose chart it is: an approval of an earlier admission covers nothing in this one.
        var mine = (await LockedAsync(
                await db.Set<AntimicrobialApproval>().AsNoTracking()
                    .Where(a => a.PatientId == medicine.PatientId && a.AdmissionId == medicine.AdmissionId && a.Antimicrobial == name)
                    .Select(a => a.Id)
                    .ToListAsync(cancellationToken),
                cancellationToken))
            .Where(a => a.PatientId == medicine.PatientId && a.AdmissionId == medicine.AdmissionId && a.Antimicrobial == name)
            .ToList();
        return PatientRefusal(mine, group, medicine.DrugName, at);
    }

    public async Task WithdrawForStoppedLineAsync(Guid orderId, Guid? prescriptionLineId, string reason, CancellationToken cancellationToken)
    {
        // A ward order's request is keyed by the order (its PrescriptionLineId), a prescription's by its line.
        var keys = new[] { (Guid?)orderId, prescriptionLineId }.OfType<Guid>().ToList();
        var pending = await db.Set<AntimicrobialApproval>()
            .Where(a => keys.Contains(a.PrescriptionLineId) && a.Status == ApprovalStatus.Pending)
            .ToListAsync(cancellationToken);
        StewardshipWithdrawals.Withdraw(pending, reason, time.GetUtcNow(), audit);
    }

    public async Task<string?> WardIssueRefusalAsync(
        Guid facilityId, Guid patientId, Guid admissionId, IReadOnlyCollection<WardIssueItem> items, CancellationToken cancellationToken)
    {
        if (items.Count == 0)
        {
            return null;
        }

        var extra = await AntimicrobialApprovalOpener.ExtraRestrictedAsync(settings, facilityId, cancellationToken);
        var restricted = RestrictedItems(items, extra);
        if (restricted.Count == 0)
        {
            return null;
        }

        // Only the requests of the admission the issue goes to: an approval of an earlier stay covers nothing in this one. Read
        // FOR SHARE, so in the pharmacy's issue they stay as read until it commits.
        var names = restricted.Select(x => x.Antimicrobial.Name).Distinct().ToList();
        var ids = await db.Set<AntimicrobialApproval>().AsNoTracking()
            .Where(a => a.PatientId == patientId && a.AdmissionId == admissionId && names.Contains(a.Antimicrobial))
            .Select(a => a.Id)
            .ToListAsync(cancellationToken);
        var approvals = (await LockedAsync(ids, cancellationToken))
            .Where(a => a.PatientId == patientId && a.AdmissionId == admissionId && names.Contains(a.Antimicrobial))
            .ToList();
        var now = time.GetUtcNow();
        return restricted
            .Select(x => PatientRefusal(approvals.Where(a => a.Antimicrobial == x.Antimicrobial.Name).ToList(), x.Antimicrobial.Group, x.Item.Name, now))
            .FirstOrDefault(r => r is not null);
    }

    /// <summary>The items that are a restricted antibiotic, with the antibiotic: matched on the drug master's generic name, else the item's name.</summary>
    internal static List<(WardIssueItem Item, Antimicrobial Antimicrobial)> RestrictedItems(IEnumerable<WardIssueItem> items, IReadOnlyCollection<string> extra) =>
    [
        .. items
            .Select(i => (Item: i, Antimicrobial: Aware.Find(i.GenericName) ?? Aware.Find(i.Name)))
            .Where(x => x.Antimicrobial is not null && Aware.IsRestricted(x.Antimicrobial, extra))
            .Select(x => (x.Item, x.Antimicrobial!)),
    ];

    /// <summary>
    /// Why the patient's requests for an antibiotic in one stay do not cover giving it at <paramref name="at"/>; null when they
    /// do: one approved and in force, or one waiting for the team with its first 24 hours still running. A withdrawn one covers
    /// nothing. The reason given is the latest request's: rejected, waited too long, or an approval that has ended.
    /// </summary>
    internal static string? PatientRefusal(IReadOnlyCollection<AntimicrobialApproval> requests, AwareGroup group, string drugName, DateTimeOffset at)
    {
        if (requests.Any(a => a.InForce(at)) || requests.Any(a => a.FirstDosesOpen(at)))
        {
            return null;
        }

        return requests.Where(a => a.Status != ApprovalStatus.Withdrawn).OrderByDescending(a => a.PrescribedAt).FirstOrDefault() switch
        {
            { Status: ApprovalStatus.Rejected } rejected => rejected.RejectedRefusal(),
            { Status: ApprovalStatus.Approved } ended => ended.EndedRefusal(),
            { } waiting => waiting.OverdueRefusal(),
            null => $"{drugName} is a restricted antibiotic ({group}) and the patient has no stewardship approval for it in this admission. The doctor orders it on the chart, so that the stewardship team can approve it; only first doses go without.",
        };
    }

    /// <summary>
    /// The request to show for a patient's antibiotic: an approved one in force, else one waiting, else the latest decided
    /// (rejected, or an approval that has ended), else a withdrawn one.
    /// </summary>
    private static AntimicrobialApproval? BestRequest(IReadOnlyCollection<AntimicrobialApproval> requests, DateTimeOffset now) =>
        requests.FirstOrDefault(a => a.InForce(now))
        ?? requests.Where(a => a.Status == ApprovalStatus.Pending).OrderBy(a => a.PrescribedAt).FirstOrDefault()
        ?? requests.Where(a => a.Status != ApprovalStatus.Withdrawn).OrderByDescending(a => a.DecidedAt ?? a.PrescribedAt).FirstOrDefault()
        ?? requests.OrderByDescending(a => a.WithdrawnAt ?? a.PrescribedAt).FirstOrDefault();

    /// <summary>The line's own request: its ward order's, or its prescription line's.</summary>
    private static AntimicrobialApproval? Own(IEnumerable<AntimicrobialApproval> approvals, WardMedicineRef line) =>
        approvals.FirstOrDefault(a => a.PatientId == line.PatientId && (a.PrescriptionLineId == line.OrderId || (line.PrescriptionLineId is { } id && a.PrescriptionLineId == id)));

    /// <summary>
    /// The requests with these ids, read FOR SHARE as they stand now: in the transaction of the pharmacy's issue, or of a dose
    /// charted as given on the MAR, each stays as read until it commits. Whatever changes a request waits for the issue (the team's decision or review, a withdrawal
    /// when its order stops, its prescription is cancelled or the stay ends, a merge of records), and a change already under way
    /// is waited for and read as it ended; so a request is never ended under an issue that relies on it.
    /// </summary>
    private async Task<List<AntimicrobialApproval>> LockedAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        ids.Count == 0
            ? []
            : await db.Set<AntimicrobialApproval>().FromSqlRaw(ApprovalsForShareSql(), ids.ToArray()).AsNoTracking().ToListAsync(ct);

    /// <summary>
    /// The read of requests by id that locks their rows, on the table the model maps them to; {0} is the ids. xmin is named, as
    /// <c>*</c> leaves out the system column the concurrency token maps to.
    /// </summary>
    private string ApprovalsForShareSql() =>
        "SELECT *, xmin FROM " + db.Model.FindEntityType(typeof(AntimicrobialApproval))!.GetSchemaQualifiedTableName() + " WHERE id = ANY({0}) FOR SHARE";

    /// <summary>
    /// Whether a request is one of the patient's in the stay whose chart the line is on, and so may cover it: a request of an
    /// earlier admission covers nothing in the next one, even within the days it approved.
    /// </summary>
    private static bool OfStay(AntimicrobialApproval approval, WardMedicineRef line) =>
        approval.PatientId == line.PatientId && approval.AdmissionId == line.AdmissionId;

    /// <summary>What a request of the line's own is keyed by: the order (a ward order's), and the prescription line it came from.</summary>
    private static List<Guid> Keys(WardMedicineRef medicine) => [.. new[] { medicine.OrderId, medicine.PrescriptionLineId }.OfType<Guid>()];

    /// <summary>The antibiotic of a medicine when it is on the restricted list (the AWaRe list and <c>ams.restricted.extra</c>); null otherwise.</summary>
    private async Task<Antimicrobial?> RestrictedAsync(Guid facilityId, Guid? drugItemId, string? genericName, string drugName, CancellationToken ct)
    {
        var master = drugItemId is { } itemId ? (await MasterNamesAsync([itemId], ct)).GetValueOrDefault(itemId) : null;
        var antimicrobial = Aware.Find(master) ?? Aware.Find(genericName) ?? Aware.Find(drugName);
        return antimicrobial is not null && Aware.IsRestricted(antimicrobial, await AntimicrobialApprovalOpener.ExtraRestrictedAsync(settings, facilityId, ct))
            ? antimicrobial
            : null;
    }

    private async Task<Dictionary<Guid, string?>> MasterNamesAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken ct) =>
        itemIds.Count == 0
            ? []
            : await db.Set<Item>().AsNoTracking().Where(i => itemIds.Contains(i.Id)).Select(i => new { i.Id, i.GenericName }).ToDictionaryAsync(i => i.Id, i => i.GenericName, ct);

    private static WardAntimicrobialRequest ToRequest(AntimicrobialApproval a, DateTimeOffset now, string? doseRefusal = null) => new(
        a.Id, a.Antimicrobial, a.Group.ToString(), a.Status.ToString(), a.ApprovalDueBy, a.ApprovalOverdue(now), a.ReviewDue(now), a.Site is not null, a.DecisionNotes,
        doseRefusal);
}

/// <summary>
/// A pending request ends with the prescription or the stay it was raised in: a cancelled prescription withdraws its lines'
/// pending requests, and a discharge (or an admission cancelled in error) the stay's, ward orders' and prescriptions' alike.
/// Runs in the raising module's transaction; audited. A ward order stopped on the chart withdraws its own
/// (<see cref="IAntimicrobialStewardship.WithdrawForStoppedLineAsync"/>).
/// </summary>
internal sealed class AntimicrobialApprovalCloser(HospitalDbContext db, IAuditLogger audit, TimeProvider time)
    : IDomainEventHandler<PrescriptionCancelled>, IDomainEventHandler<PatientDischarged>, IDomainEventHandler<AdmissionCancelled>
{
    public Task HandleAsync(PrescriptionCancelled cancelled, CancellationToken cancellationToken) =>
        WithdrawAsync(a => a.PrescriptionId == cancelled.PrescriptionId, $"Prescription cancelled: {cancelled.Reason}", cancellationToken);

    public Task HandleAsync(PatientDischarged discharged, CancellationToken cancellationToken) =>
        WithdrawAsync(a => a.AdmissionId == discharged.AdmissionId, "Patient discharged", cancellationToken);

    public Task HandleAsync(AdmissionCancelled cancelled, CancellationToken cancellationToken) =>
        WithdrawAsync(a => a.AdmissionId == cancelled.AdmissionId, $"Admission cancelled: {cancelled.Reason}", cancellationToken);

    private async Task WithdrawAsync(System.Linq.Expressions.Expression<Func<AntimicrobialApproval, bool>> which, string reason, CancellationToken ct)
    {
        var pending = await db.Set<AntimicrobialApproval>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(which)
            .Where(a => a.Status == ApprovalStatus.Pending)
            .ToListAsync(ct);
        StewardshipWithdrawals.Withdraw(pending, reason, time.GetUtcNow(), audit);
    }
}

internal sealed record StewardshipAlert(Guid FacilityId, string Title, string Body, string Link);

internal sealed class StewardshipAlertOutboxHandler(INotificationService notifications) : IOutboxHandler
{
    public string Type => StewardshipService.AlertType;

    public OutboxLane Lane => OutboxLane.Local;

    public Task HandleAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        var alert = message.Read<StewardshipAlert>();
        return notifications.NotifyPermissionHoldersAsync(
            ClinicalPermissions.AmsApprove, alert.FacilityId, alert.Title, alert.Body, alert.Link, "ams", "warning", cancellationToken);
    }
}
