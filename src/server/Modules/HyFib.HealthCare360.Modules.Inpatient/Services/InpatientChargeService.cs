using System.Globalization;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Settings;
using Microsoft.Extensions.Logging;

namespace HyFib.HealthCare360.Modules.Inpatient.Services;

/// <summary>
/// Automatic in-patient charges (IPB-01 "auto bed/nursing/doctor-visit charges"): bed-class and NURS-DAY charges per
/// chargeable day, and a VISIT-DR / VISIT-DR-ICU charge per consultant visit. Everything goes through
/// <see cref="IChargePoster"/> with stable source keys, so retries, restarts and the hourly job never double-charge.
/// </summary>
public sealed class InpatientChargeService(
    HospitalDbContext db,
    IChargePoster chargePoster,
    IBillingStatusProvider billing,
    ISettingsService settings,
    ICurrentUser currentUser,
    PatientAccessGuard guard,
    TimeProvider time,
    ILogger<InpatientChargeService> logger)
{
    /// <summary>Facility setting: "MidnightCensus" (default) or "CalendarDay".</summary>
    public const string BedDayPolicySetting = "inpatient.bedDayPolicy";

    public const string NursingServiceCode = "NURS-DAY";

    /// <summary>Discharged stays are revisited for a few days in case Billing was unreachable at discharge.</summary>
    public static readonly TimeSpan RecentDischargeWindow = TimeSpan.FromDays(3);

    /// <summary>The charges this module posts by itself and posts again until billing takes them (<see cref="ChargeRequest.Automatic"/>).</summary>
    private static readonly string[] AutomaticSources = [DailyChargeKeys.BedSource, DailyChargeKeys.NursingSource, DailyChargeKeys.ConsultantVisitSource];

    /// <summary>
    /// The stays whose days the hourly job posts: those in progress, those discharged in the last few days, and any with a
    /// day or visit billing refused, however long ago it ended (a stay ended by absconding or death has its days posted
    /// after it ended): posted again until it is charged, as its final bill waits for it.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> StaysDueAsync(CancellationToken ct)
    {
        var since = time.GetUtcNow() - RecentDischargeWindow;
        var refused = await billing.GetStaysWithRefusedChargesAsync(AutomaticSources, ct);
        return await db.Set<Admission>().AsNoTracking()
            .Where(a => a.Status == AdmissionStatus.Admitted || a.Status == AdmissionStatus.DischargeInitiated
                        || (a.DischargedAt != null && a.DischargedAt >= since) || refused.Contains(a.Id))
            .Select(a => a.Id)
            .ToListAsync(ct);
    }

    /// <summary>
    /// Posts bed and nursing charges for every due day not yet in the ledger. <paramref name="closingAt"/> treats the stay
    /// as ending at that instant (discharge being processed) so the final bill includes the last day. Safe to call any
    /// number of times; returns the number of charges posted by this call.
    /// </summary>
    public async Task<int> PostDueBedDaysAsync(Guid admissionId, DateTimeOffset? closingAt, CancellationToken ct)
    {
        var count = await StageDueBedDaysAsync(admissionId, closingAt, ct);

        // A day billing refused is kept on record by billing, to warn of it and hold the stay's final bill: saved too.
        if (count > 0 || db.ChangeTracker.HasChanges())
        {
            await db.SaveChangesAsync(ct);
        }

        return count;
    }

    /// <summary>
    /// Like <see cref="PostDueBedDaysAsync"/>, but only stages the charges and their ledger rows: the caller's save commits
    /// them with its own change. Discharge initiation relies on this so that Billing's DischargeInitiated handler, which
    /// runs inside that save, drafts the final bill with the days.
    /// </summary>
    internal async Task<int> StageDueBedDaysAsync(Guid admissionId, DateTimeOffset? closingAt, CancellationToken ct)
    {
        var admission = await db.Set<Admission>().FirstOrDefaultAsync(a => a.Id == admissionId, ct);
        if (admission is null || admission.Status == AdmissionStatus.Cancelled)
        {
            return 0;
        }

        var now = time.GetUtcNow();
        var endedAt = admission.DischargedAt
                      ?? closingAt
                      ?? (admission.Status == AdmissionStatus.DischargeInitiated ? now : null);
        var stays = await db.Set<BedAssignment>().AsNoTracking()
            .Where(a => a.AdmissionId == admissionId)
            .OrderBy(a => a.FromAt)
            .Select(a => new BedStay(a.FromAt, a.ToAt, a.BedServiceItemId, a.WardId, a.IsCriticalCare))
            .ToListAsync(ct);
        var due = BedDayCalculator.DueDays(admission.AdmittedAt, endedAt, stays, now, await PolicyAsync(admission.FacilityId, ct));

        // The ledger is brought to the days due (BedDayLedger): a discharge or transfer recorded later with an earlier time
        // changes which days are due, and at which bed class.
        var ledger = await db.Set<BedDayCharge>().Where(c => c.AdmissionId == admissionId).ToListAsync(ct);
        var nursingItemId = await ServiceItemIdAsync(NursingServiceCode, ct);
        var plan = BedDayLedger.Plan(due, [.. ledger.Select(c => new LedgerDay(c.ChargeDate, c.Kind, c.ServiceItemId, c.CancelledAt is not null))],
            stayEnded: endedAt is not null, nursingItemId);

        // Before a day is reversed, billing says whether its desk took the day off the bill already: such a day is waived,
        // and is neither reversed nor charged again at another bed class (review IP-3).
        if (plan.Any(s => s.Step == DayChargeStep.Reverse) && await WaivedAsync(ledger, ct) is { Count: > 0 } waived)
        {
            plan = BedDayLedger.Plan(due,
                [.. ledger.Select(c => new LedgerDay(c.ChargeDate, c.Kind, c.ServiceItemId, c.CancelledAt is not null, waived.Contains(c.Id)))],
                stayEnded: endedAt is not null, nursingItemId);
        }

        if (plan.Count == 0)
        {
            return 0;
        }

        // Reversals first. A day billing will not reverse, being on a finalized bill already, is credited there (a return of
        // the day's charge, as billing credits a return after a bill). A day neither reversed nor credited is left as it is,
        // and not charged again: the next run tries again.
        var unchanged = new HashSet<(DateOnly, DailyChargeKind)>();
        foreach (var step in plan.Where(s => s.Step == DayChargeStep.Reverse))
        {
            var row = ledger.Single(c => c.ChargeDate == step.Date && c.Kind == step.Kind);
            var reversed = await chargePoster.CancelAsync(DailyChargeKeys.SourceFor(row.Kind), row.SourceReference, step.Reason!, ct);
            if (reversed.IsFailure && reversed.Error!.Code == ChargeBilledCode)
            {
                reversed = await CreditDayAsync(admission, row, step.Reason!, ct);
            }

            if (reversed.IsFailure)
            {
                logger.LogWarning("Day charge {Reference} ({Kind}) could not be reversed: {Code}", row.SourceReference, row.Kind, reversed.Error!.Code);
                unchanged.Add((row.ChargeDate, row.Kind));
                continue;
            }

            row.CancelledAt = now;
        }

        var count = 0;
        foreach (var step in plan.Where(s => s.Step != DayChargeStep.Reverse && !unchanged.Contains((s.Date, s.Kind))))
        {
            var day = step.Day!;
            var serviceItemId = step.Kind == DailyChargeKind.Bed ? day.BedServiceItemId!.Value : nursingItemId!.Value;

            // A bed's day tells Billing whether it is in critical care, which decides its GST: as the bed assignment
            // recorded it when the stay began there, as for the consultant's visit (a CCU or an ICCU is kept as an ICU ward).
            RoomCharge? room = step.Kind == DailyChargeKind.Bed ? day.IsCriticalCare ? RoomCharge.IntensiveCare : RoomCharge.Room : null;
            var row = ledger.FirstOrDefault(c => c.ChargeDate == day.Date && c.Kind == step.Kind);
            var reference = row is null
                ? DailyChargeKeys.For(admission.Id, day.Date)
                : DailyChargeKeys.For(admission.Id, day.Date, DailyChargeKeys.RevisionOf(row.SourceReference) + 1);
            if (await PostDayAsync(admission, day.Date, step.Kind, serviceItemId, room, reference, ct) is not { } chargeId)
            {
                continue;
            }

            if (row is null)
            {
                db.Add(new BedDayCharge
                {
                    FacilityId = admission.FacilityId,
                    AdmissionId = admission.Id,
                    ChargeDate = day.Date,
                    Kind = step.Kind,
                    ServiceItemId = serviceItemId,
                    ChargeId = chargeId,
                    SourceReference = reference,
                    PostedAt = time.GetUtcNow(),
                });
            }
            else
            {
                (row.ServiceItemId, row.ChargeId, row.SourceReference, row.PostedAt, row.CancelledAt) = (serviceItemId, chargeId, reference, time.GetUtcNow(), null);
            }

            count++;
        }

        return count;
    }

    /// <summary>Billing's refusal to cancel a charge that is on a finalized bill (<see cref="IChargePoster.CancelAsync"/>).</summary>
    private const string ChargeBilledCode = "billing.charge_billed";

    /// <summary>
    /// The ledger's day charges the billing desk took off the bill (cancelled there, with approval) while this module still
    /// counts them as charged: waived days (<see cref="LedgerDay.Waived"/>), by ledger row.
    /// </summary>
    private async Task<HashSet<Guid>> WaivedAsync(IReadOnlyList<BedDayCharge> ledger, CancellationToken ct)
    {
        var waived = new HashSet<Guid>();
        foreach (var kind in ledger.Where(c => c.CancelledAt is null).GroupBy(c => c.Kind))
        {
            var states = await billing.GetStatesAsync(DailyChargeKeys.SourceFor(kind.Key), [.. kind.Select(c => c.SourceReference)], ct);
            waived.UnionWith(kind.Where(c => states.GetValueOrDefault(c.SourceReference) == ChargeBillingState.Cancelled).Select(c => c.Id));
        }

        return waived;
    }

    /// <summary>
    /// Credits a day charge billing will not reverse, being on a finalized bill: one day back (a negative quantity) of the
    /// charge it names (<see cref="ChargeRequest.ReturnOf"/>), as the same kind of room, on the stay's next bill. Billing
    /// prices the credit from the charge it names (its concession and GST; its unit price is billing's to keep to the
    /// charge's too). Under its own key, so another run finds it posted already.
    /// </summary>
    private async Task<Result> CreditDayAsync(Admission admission, BedDayCharge row, string reason, CancellationToken ct)
    {
        var source = DailyChargeKeys.SourceFor(row.Kind);
        var label = row.Kind == DailyChargeKind.Bed ? "Bed charges" : "Nursing charges";
        var credited = await chargePoster.PostAsync(new ChargeRequest
        {
            PatientId = admission.PatientId,
            VisitId = admission.VisitId,
            AdmissionId = admission.Id,
            ServiceItemId = row.ServiceItemId,
            Quantity = -1,
            Description = $"{label} for {row.ChargeDate.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture)} credited: {reason}",
            SourceModule = source,
            SourceReference = DailyChargeKeys.CreditOf(row.SourceReference),
            ReturnOf = new ChargeSource(source, row.SourceReference),
            DepartmentId = admission.DepartmentId,
            ServiceDate = IndiaClock.StartOfDayUtc(row.ChargeDate),
            Room = await RoomOfAsync(row, ct),
        }, ct);
        if (credited.IsFailure)
        {
            return credited.Error!;
        }

        logger.LogInformation("Day charge {Reference} ({Kind}) is on a finalized bill: credited ({Reason})", row.SourceReference, row.Kind, reason);
        return Result.Success();
    }

    /// <summary>
    /// The kind of room a bed's day was charged as (<see cref="ChargeRequest.Room"/>), for its credit: as the stay's bed
    /// assignment at that bed class recorded it, the one in place that day first. Null for a nursing day, which is no room.
    /// </summary>
    private async Task<RoomCharge?> RoomOfAsync(BedDayCharge row, CancellationToken ct)
    {
        if (row.Kind != DailyChargeKind.Bed)
        {
            return null;
        }

        var (from, to) = (IndiaClock.StartOfDayUtc(row.ChargeDate), IndiaClock.StartOfDayUtc(row.ChargeDate.AddDays(1)));
        var criticalCare = await db.Set<BedAssignment>().AsNoTracking()
            .Where(a => a.AdmissionId == row.AdmissionId && a.BedServiceItemId == row.ServiceItemId)
            .OrderByDescending(a => a.FromAt < to && (a.ToAt == null || a.ToAt > from))
            .ThenByDescending(a => a.FromAt)
            .Select(a => a.IsCriticalCare)
            .FirstOrDefaultAsync(ct);
        return criticalCare ? RoomCharge.IntensiveCare : RoomCharge.Room;
    }

    public async Task<Result<ConsultantVisitDto>> RecordVisitAsync(Guid admissionId, RecordConsultantVisitRequest request, CancellationToken ct)
    {
        var admission = await db.Set<Admission>().FirstOrDefaultAsync(a => a.Id == admissionId, ct);
        if (admission is null)
        {
            return Error.NotFound(nameof(Admission), admissionId);
        }

        // A consultant's visit is recorded on the patient's record: only by someone who may open it, as the visits are listed (EHR-07).
        var access = await guard.EnsureCanOpenAsync(admission.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        var now = time.GetUtcNow();
        if (!admission.AcceptsCharting(now))
        {
            return Error.Rule("admission.chart_closed", "This admission is closed; consultant visits can no longer be recorded.");
        }

        if ((request.PractitionerId ?? currentUser.PractitionerId) is not { } practitionerId)
        {
            return Error.Field("practitionerId", "Choose the consultant who visited.");
        }

        var practitioner = await db.Set<Practitioner>().AsNoTracking()
            .Where(p => p.Id == practitionerId && p.IsActive)
            .Select(p => new { p.Id, p.DisplayName })
            .FirstOrDefaultAsync(ct);
        if (practitioner is null)
        {
            return Error.Field("practitionerId", "Choose an active consultant.");
        }

        var visitedAt = request.VisitedAt ?? now;
        if (visitedAt < admission.AdmittedAt || (admission.DischargedAt is { } dischargedAt && visitedAt > dischargedAt))
        {
            return Error.Rule("visit.outside_stay", "The visit time must fall within the patient's stay.");
        }

        var from = visitedAt - ConsultantVisit.DuplicateWindow;
        var to = visitedAt + ConsultantVisit.DuplicateWindow;
        if (await db.Set<ConsultantVisit>().AnyAsync(v => v.AdmissionId == admissionId && v.PractitionerId == practitioner.Id && v.VisitedAt >= from && v.VisitedAt <= to, ct))
        {
            return Error.Conflict("visit.duplicate", $"A visit by {practitioner.DisplayName} is already recorded within 30 minutes of this time.");
        }

        var bed = await db.Set<BedAssignment>().AsNoTracking()
            .Where(a => a.AdmissionId == admissionId && a.FromAt <= visitedAt)
            .OrderByDescending(a => a.FromAt)
            .Select(a => new { a.WardId, a.IsCriticalCare })
            .FirstOrDefaultAsync(ct);

        var visit = new ConsultantVisit
        {
            FacilityId = admission.FacilityId,
            AdmissionId = admission.Id,
            PatientId = admission.PatientId,
            PractitionerId = practitioner.Id,
            VisitedAt = visitedAt,
            WardId = bed?.WardId ?? admission.WardId,
            IsCriticalCare = bed?.IsCriticalCare ?? false,
            Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
        };
        visit.ServiceItemId = await ServiceItemIdAsync(visit.ServiceCode, ct);
        db.Add(visit);
        await db.SaveChangesAsync(ct);

        await PostVisitChargeAsync(visit, admission.VisitId, ct);
        return ToDto(visit, practitioner.DisplayName);
    }

    /// <summary>Removes a visit recorded in error and reverses its charge (fails if Billing has already billed it).</summary>
    public async Task<Result> CancelVisitAsync(Guid visitId, string reason, CancellationToken ct)
    {
        var visit = await db.Set<ConsultantVisit>().FirstOrDefaultAsync(v => v.Id == visitId, ct);
        if (visit is null)
        {
            return Error.NotFound("Consultant visit", visitId);
        }

        // Removing a visit changes the patient's record: only by someone who may open it, as the visits are listed (EHR-07).
        var access = await guard.EnsureCanOpenAsync(visit.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        // Billing is told even when the visit was never charged: a charge it refused is then no longer owed, and no
        // longer holds the stay's final bill.
        var reversed = await chargePoster.CancelAsync(DailyChargeKeys.ConsultantVisitSource, visit.Id.ToString(), reason.Trim(), ct);
        if (reversed.IsFailure)
        {
            return reversed;
        }

        visit.ChargeError = Truncate($"Cancelled: {reason.Trim()}", 300);
        db.Remove(visit);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    /// <summary>How many consultant visits the last <see cref="RetryVisitChargesAsync"/> tried to charge.</summary>
    public int LastVisitRetryAttempted { get; private set; }

    /// <summary>
    /// Retries consultant-visit charges Billing did not accept earlier (while it was unreachable, or refused one): those of
    /// the last 7 days, every one of a stay in progress, and every one of a stay with a visit billing refused, whose final
    /// bill waits for them.
    /// </summary>
    public async Task<int> RetryVisitChargesAsync(CancellationToken ct)
    {
        LastVisitRetryAttempted = 0;
        var since = time.GetUtcNow().AddDays(-7);
        var refused = await billing.GetStaysWithRefusedChargesAsync([DailyChargeKeys.ConsultantVisitSource], ct);
        var inProgress = db.Set<Admission>().Where(a => a.Status == AdmissionStatus.Admitted || a.Status == AdmissionStatus.DischargeInitiated).Select(a => a.Id);
        var pending = await db.Set<ConsultantVisit>()
            .Where(v => v.ChargeId == null && (v.VisitedAt >= since || inProgress.Contains(v.AdmissionId) || refused.Contains(v.AdmissionId)))
            .OrderBy(v => v.VisitedAt)
            .Take(200)
            .ToListAsync(ct);
        if (pending.Count == 0)
        {
            return 0;
        }

        var admissionIds = pending.Select(v => v.AdmissionId).Distinct().ToList();
        var admissions = await db.Set<Admission>().AsNoTracking()
            .Where(a => admissionIds.Contains(a.Id))
            .Select(a => new { a.Id, a.VisitId, a.Status })
            .ToDictionaryAsync(a => a.Id, ct);

        var charged = 0;
        foreach (var visit in pending)
        {
            if (admissions.TryGetValue(visit.AdmissionId, out var admission) && admission.Status != AdmissionStatus.Cancelled)
            {
                visit.ServiceItemId ??= await ServiceItemIdAsync(visit.ServiceCode, ct);
                LastVisitRetryAttempted++;
                if (await PostVisitChargeAsync(visit, admission.VisitId, ct))
                {
                    charged++;
                }
            }
        }

        return charged;
    }

    /// <summary>
    /// Reverses every charge this module posted for an admission (cancelled admission). Runs inside the caller's
    /// transaction, so if Billing refuses one reversal (already billed) nothing is reversed and the cancellation fails.
    /// </summary>
    public async Task<Result> ReverseAllAsync(Guid admissionId, string reason, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var dayCharges = await db.Set<BedDayCharge>().Where(c => c.AdmissionId == admissionId && c.CancelledAt == null).ToListAsync(ct);
        foreach (var charge in dayCharges)
        {
            var reversed = await chargePoster.CancelAsync(DailyChargeKeys.SourceFor(charge.Kind), charge.SourceReference, reason, ct);
            if (reversed.IsFailure)
            {
                return reversed;
            }

            charge.CancelledAt = now;
        }

        var visits = await db.Set<ConsultantVisit>().Where(v => v.AdmissionId == admissionId && v.ChargeId != null).ToListAsync(ct);
        foreach (var visit in visits)
        {
            var reversed = await chargePoster.CancelAsync(DailyChargeKeys.ConsultantVisitSource, visit.Id.ToString(), reason, ct);
            if (reversed.IsFailure)
            {
                return reversed;
            }

            visit.ChargeError = "Charge reversed: admission cancelled.";
        }

        return Result.Success();
    }

    internal async Task<Guid?> ServiceItemIdAsync(string code, CancellationToken ct) =>
        await db.Set<ServiceItem>().AsNoTracking().Where(s => s.Code == code && s.IsActive).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct);

    internal static ConsultantVisitDto ToDto(ConsultantVisit v, string? practitionerName) => new(
        v.Id, v.PractitionerId, practitionerName, v.VisitedAt, v.IsCriticalCare, v.ServiceCode, v.Notes, v.ChargeId is not null, v.ChargeError);

    private Task<BedDayPolicy> PolicyAsync(Guid facilityId, CancellationToken ct) => PolicyAsync(settings, facilityId, ct);

    /// <summary>The facility's bed-day policy (<see cref="BedDayPolicySetting"/>), midnight census unless it says otherwise.</summary>
    internal static async Task<BedDayPolicy> PolicyAsync(ISettingsService settings, Guid facilityId, CancellationToken ct)
    {
        var configured = await settings.GetAsync<string>(BedDayPolicySetting, facilityId, ct);
        return Enum.TryParse<BedDayPolicy>(configured, ignoreCase: true, out var policy) && Enum.IsDefined(policy)
            ? policy
            : BedDayPolicy.MidnightCensus;
    }

    /// <param name="room">For a bed's day, the kind of room (GST on room rent); null for a nursing day.</param>
    /// <param name="reference">The day's key (<see cref="DailyChargeKeys"/>): its first, or a key of its own when charged again.</param>
    /// <returns>Billing's charge, or null when billing did not accept it (it keeps the refusal on record, and the next run tries again).</returns>
    private async Task<Guid?> PostDayAsync(Admission admission, DateOnly date, DailyChargeKind kind, Guid serviceItemId, RoomCharge? room, string reference,
        CancellationToken ct)
    {
        var label = kind == DailyChargeKind.Bed ? "Bed charges" : "Nursing charges";
        var result = await chargePoster.PostAsync(new ChargeRequest
        {
            PatientId = admission.PatientId,
            VisitId = admission.VisitId,
            AdmissionId = admission.Id,
            ServiceItemId = serviceItemId,
            Quantity = 1,
            Description = $"{label} for {date.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture)}",
            SourceModule = DailyChargeKeys.SourceFor(kind),
            SourceReference = reference,
            DepartmentId = admission.DepartmentId,
            ServiceDate = IndiaClock.StartOfDayUtc(date),
            Room = room,
            Automatic = true,
        }, ct);

        if (result.IsFailure)
        {
            logger.LogWarning("Day charge {Reference} ({Kind}) was not accepted by billing: {Code}", reference, kind, result.Error!.Code);
            return null;
        }

        return result.Value;
    }

    private async Task<bool> PostVisitChargeAsync(ConsultantVisit visit, Guid admissionVisitId, CancellationToken ct)
    {
        if (visit.ServiceItemId is not { } serviceItemId)
        {
            visit.ChargeError = $"Service {visit.ServiceCode} is not in the service catalogue.";
            await db.SaveChangesAsync(ct);
            return false;
        }

        var result = await chargePoster.PostAsync(new ChargeRequest
        {
            PatientId = visit.PatientId,
            VisitId = admissionVisitId,
            AdmissionId = visit.AdmissionId,
            ServiceItemId = serviceItemId,
            Quantity = 1,
            Description = visit.IsCriticalCare ? "Consultant visit (ICU)" : "Consultant visit",
            SourceModule = DailyChargeKeys.ConsultantVisitSource,
            SourceReference = visit.Id.ToString(),
            PractitionerId = visit.PractitionerId,
            ServiceDate = visit.VisitedAt,
            Automatic = true,
        }, ct);

        if (result.IsSuccess)
        {
            visit.ChargeId = result.Value;
            visit.ChargeError = null;
        }
        else
        {
            visit.ChargeError = Truncate(result.Error!.Message, 300);
            logger.LogWarning("Consultant visit {VisitId} was not charged: {Code}", visit.Id, result.Error.Code);
        }

        await db.SaveChangesAsync(ct);
        return result.IsSuccess;
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
