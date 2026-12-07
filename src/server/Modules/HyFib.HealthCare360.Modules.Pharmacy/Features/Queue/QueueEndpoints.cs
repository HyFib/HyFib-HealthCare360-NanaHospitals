using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Services;
using HyFib.HealthCare360.Modules.SupplyChain.Services;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.Pharmacy.Features.Queue;

/// <summary>
/// /api/v1/pharmacy/queue — the e-prescription queue (PH-01, ERX-03): list, open, check for allergies and interactions,
/// dispense, close, refills.
/// </summary>
internal static class QueueEndpoints
{
    private static readonly string[] Readers = [PharmacyPermissions.QueueRead, PharmacyPermissions.Dispense, PharmacyPermissions.IpIssue];

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/pharmacy/queue").WithTags("Pharmacy");

        group.MapGet("/", List).RequireAnyPermission(Readers);
        group.MapGet("/{id:guid}", Get).RequireAnyPermission(Readers);
        group.MapPost("/{id:guid}/dispense", async (Guid id, DispenseRequest r, DispensingService dispensing, CancellationToken ct) =>
                (await dispensing.DispenseAsync(id, r, ct)).ToCreated(s => $"/api/v1/pharmacy/sales/{s.Id}"))
            .RequirePermission(PharmacyPermissions.Dispense).WithValidation<DispenseRequest>();

        // What the allergy and interaction check finds for the products chosen, before the dispensing, so the screen shows it first.
        group.MapPost("/{id:guid}/safety-check", async (Guid id, DispensingSafetyCheckRequest r, DispensingService dispensing, CancellationToken ct) =>
                (await dispensing.CheckDispensingAsync(id, r, ct)).ToHttpResult(found => TypedResults.Ok(found)))
            .RequirePermission(PharmacyPermissions.Dispense).WithValidation<DispensingSafetyCheckRequest>();
        group.MapPost("/{id:guid}/lines/{lineId:guid}/acknowledge-override", AcknowledgeOverride)
            .RequirePermission(PharmacyPermissions.Dispense).WithValidation<AcknowledgeOverrideRequest>();
        group.MapPost("/{id:guid}/dispensed-on-paper", async (Guid id, DispensedOnPaperRequest r, DispensingService dispensing, CancellationToken ct) =>
                (await dispensing.MarkDispensedOnPaperAsync(id, r, ct)).ToNoContent())
            .RequirePermission(PharmacyPermissions.Dispense).WithValidation<DispensedOnPaperRequest>();
        group.MapPost("/{id:guid}/close", Close)
            .RequireAnyPermission(PharmacyPermissions.Dispense, PharmacyPermissions.IpIssue).WithValidation<CloseQueueEntryRequest>();
        group.MapPost("/{id:guid}/refills", async (Guid id, AuthorizeRefillsRequest r, RefillService refills, CancellationToken ct) =>
                (await refills.AuthorizeAsync(id, r.Refills, r.ValidUntil, r.Note, r.OverrideReason, ct)).ToNoContent())
            .RequirePermission(PharmacyPermissions.Refills).WithValidation<AuthorizeRefillsRequest>();
    }

    /// <summary>
    /// Open prescriptions first-in-first-out; search by UHID, mobile, name or prescription number. A restricted (VIP) patient
    /// the reader may not open is named by the initials (<see cref="PharmacyPrivacy"/>).
    /// </summary>
    private static async Task<IResult> List(
        [AsParameters] PageQuery query,
        QueueEntryStatus? status,
        bool? inpatient,
        bool? includeClosed,
        HospitalDbContext db,
        IFieldProtector protector,
        PatientAccessGuard guard,
        TimeProvider time,
        CancellationToken ct)
    {
        var page = query.ToRequest();
        var entries = db.Set<PharmacyQueueEntry>().AsNoTracking();
        if (status is not null)
        {
            entries = entries.Where(e => e.Status == status);
        }
        else if (includeClosed != true)
        {
            entries = entries.Where(e => e.Status == QueueEntryStatus.Pending || e.Status == QueueEntryStatus.PartiallyDispensed);
        }

        if (inpatient is not null)
        {
            entries = entries.Where(e => e.IsInpatient == inpatient);
        }

        if (page.SearchTerm is { } term)
        {
            var upper = term.ToUpperInvariant();
            var patients = db.Set<Patient>().Search(term, protector).Select(p => p.Id);
            entries = entries.Where(e => e.PrescriptionNumber == upper || patients.Contains(e.PatientId));
        }

        var result = await (
                from e in entries
                join p in db.Set<Patient>() on e.PatientId equals p.Id
                orderby e.ReceivedAt
                select new
                {
                    e.Id,
                    e.PrescriptionNumber,
                    e.PatientId,
                    p.FullName,
                    p.Uhid,
                    p.Gender,
                    p.DateOfBirth,
                    Prescriber = db.Set<Practitioner>().Where(x => x.Id == e.PractitionerId).Select(x => x.DisplayName).FirstOrDefault(),
                    e.IsInpatient,
                    e.Status,
                    LineCount = e.Lines.Count,
                    OpenLines = e.Lines.Count(l => l.Status == QueueLineStatus.Pending || l.Status == QueueLineStatus.PartiallyDispensed),
                    e.HasControlledDrugs,
                    IsRefill = e.RefillOfEntryId != null,
                    e.SignedAt,
                    e.ReceivedAt,
                    Unacknowledged = e.Lines.Any(l => l.SafetyOverride != null && l.OverrideAcknowledgedAt == null),
                })
            .ToPagedResultAsync(page, ct);

        var now = time.GetUtcNow();
        var today = time.Today();
        var hidden = await PharmacyPrivacy.HiddenAsync(guard, result.Items.Select(e => (Guid?)e.PatientId), ct);
        return TypedResults.Ok(result.Map(e => new QueueListItem(
            e.Id, e.PrescriptionNumber, e.PatientId, PharmacyPrivacy.Name(e.FullName, e.PatientId, hidden), e.Uhid, e.Gender,
            e.DateOfBirth is { } dob ? Age.Format(dob, today) : null,
            e.Prescriber, e.IsInpatient, e.Status, e.LineCount, e.OpenLines, e.HasControlledDrugs, e.IsRefill, e.SignedAt, e.ReceivedAt,
            (int)Math.Max((now - e.ReceivedAt).TotalMinutes, 0), e.Unacknowledged)));
    }

    /// <summary>Opens a prescription for dispensing, with the chosen store's stock per line (PHI read is audited).</summary>
    private static async Task<IResult> Get(
        Guid id,
        Guid? storeId,
        HospitalDbContext db,
        PatientAccessGuard guard,
        PatientContactAccess contacts,
        IAuditLogger audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var entry = await db.Set<PharmacyQueueEntry>().AsNoTracking().Include(e => e.Lines).FirstOrDefaultAsync(e => e.Id == id, ct);
        if (entry is null)
        {
            return Error.NotFound(nameof(PharmacyQueueEntry), id).ToProblem();
        }

        var access = await guard.EnsureCanOpenAsync(entry.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        await audit.PatientRecordAccessedAsync(entry.PatientId, $"Opened prescription {entry.PrescriptionNumber} in pharmacy", ct);
        var today = time.Today();
        var summaries = await PatientQueries.SummariesAsync(db, [entry.PatientId], today, await contacts.FullAsync(ct), ct);
        if (!summaries.TryGetValue(entry.PatientId, out var patient))
        {
            return Error.NotFound(nameof(Patient), entry.PatientId).ToProblem();
        }

        var prescriber = await db.Set<Practitioner>().AsNoTracking()
            .Where(p => p.Id == entry.PractitionerId)
            .Select(p => new { p.DisplayName, p.RegistrationNumber })
            .FirstOrDefaultAsync(ct);
        var itemIds = entry.Lines.Where(l => l.DrugItemId != null).Select(l => l.DrugItemId!.Value).ToList();
        var stock = storeId is { } store && itemIds.Count > 0
            ? await InventoryQueries.AvailabilityAsync(db, store, itemIds, today, ct)
            : new Dictionary<Guid, StockAvailability>();
        var masters = itemIds.Count > 0 ? await InventoryQueries.ItemSummariesAsync(db, itemIds, ct) : new Dictionary<Guid, ItemSummary>();

        return TypedResults.Ok(new QueueEntryDetail(
            entry.Id, entry.PrescriptionId, entry.PrescriptionNumber, patient, entry.VisitId, entry.AdmissionId, entry.PractitionerId,
            prescriber?.DisplayName, prescriber?.RegistrationNumber, entry.IsInpatient, entry.Status, entry.SignedAt, entry.ReceivedAt, entry.CloseReason,
            entry.RefillsAuthorized, entry.RefillsUsed, entry.RefillValidUntil, entry.RefillOfEntryId,
            entry.Lines.OrderBy(l => l.DrugName).Select(l =>
            {
                var available = l.DrugItemId is { } itemId ? stock.GetValueOrDefault(itemId) : null;
                var master = l.DrugItemId is { } drugId ? masters.GetValueOrDefault(drugId) : null;
                return new QueueLineDto(
                    l.Id, l.PrescriptionLineId, l.DrugItemId, l.DrugName, l.GenericName, l.Strength, l.DosageForm, l.Route, l.Dose, l.Frequency,
                    l.DurationDays, l.Instructions, l.IsControlledDrug, l.RequestedQuantity, l.DispensedQuantity, l.RemainingQuantity, l.Status,
                    available?.Available, available?.CurrentMrp, available?.NearestExpiry, master?.Schedule, master?.IsControlled ?? false,
                    l.SafetyOverride, l.OverrideAcknowledgedByName, l.OverrideAcknowledgedAt, l.OverrideAcknowledgementNote);
            }).ToList(),
            entry.Version,
            await DispensingService.FreeTreatmentAsync(db, entry.VisitId, ct),
            entry.SafetyOverrideReason,
            entry.DispensedOnPaperAt,
            entry.PaperSaleNumber,
            entry.Remainder));
    }

    /// <summary>
    /// A pharmacist acknowledges, from their own sign-in, that a line was signed over a blocking safety alert: the line is
    /// then dispensed or issued as any other. Audited (Warning) with the alert, the prescriber's reason and the pharmacist.
    /// </summary>
    private static async Task<IResult> AcknowledgeOverride(
        Guid id,
        Guid lineId,
        AcknowledgeOverrideRequest request,
        HospitalDbContext db,
        PatientAccessGuard guard,
        ICurrentUser current,
        IAuditLogger audit,
        PharmacyRealtime realtime,
        TimeProvider time,
        CancellationToken ct)
    {
        var entry = await db.Set<PharmacyQueueEntry>().Include(e => e.Lines).FirstOrDefaultAsync(e => e.Id == id, ct);
        if (entry is null)
        {
            return Error.NotFound(nameof(PharmacyQueueEntry), id).ToProblem();
        }

        var access = await guard.EnsureCanOpenAsync(entry.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        if (current.UserId is not { } userId)
        {
            return Error.Forbidden("auth.user_required", "Sign in as yourself to acknowledge a safety override.").ToProblem();
        }

        var name = current.DisplayName ?? current.UserName ?? userId.ToString();
        var acknowledged = entry.AcknowledgeOverride(lineId, userId, name, request.Note, time.GetUtcNow());
        if (acknowledged.IsFailure)
        {
            return acknowledged.Error!.ToProblem();
        }

        var line = entry.Lines.First(l => l.Id == lineId);
        audit.Add(new AuditEntry(AuditCategories.Clinical, "pharmacy.safety_override_acknowledged",
            Fit($"{entry.PrescriptionNumber}, {line.DrugName}: override acknowledged by {name}. Alert: {line.SafetyOverride} Prescriber's reason: {entry.SafetyOverrideReason}", 1000))
        {
            PatientId = entry.PatientId,
            EntityType = nameof(PharmacyQueueEntry),
            EntityId = entry.Id.ToString(),
            Severity = AuditSeverity.Warning,
            Details = new { queueLineId = line.Id, line.PrescriptionLineId, alert = line.SafetyOverride, reason = entry.SafetyOverrideReason, note = line.OverrideAcknowledgementNote },
        });
        await db.SaveChangesAsync(ct);
        await realtime.QueueChangedAsync(entry.FacilityId, entry.Id, entry.Status, ct);
        return TypedResults.NoContent();
    }

    private static string Fit(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";

    /// <summary>
    /// Closes a prescription in the queue: what is still outstanding will not be dispensed. An out-patient prescription of a
    /// visit says why (declined, bought outside, not in stock) where the facility enforces the out-patient steps (SRS OPW-05),
    /// and the close that leaves none of the visit's prescriptions waiting resolves the visit's pharmacy step.
    /// </summary>
    private static async Task<IResult> Close(Guid id, CloseQueueEntryRequest request, HospitalDbContext db, ISettingsService settings, ICurrentUser user,
        PatientAccessGuard guard, PharmacyRealtime realtime, TimeProvider time, CancellationToken ct)
    {
        var entry = await db.Set<PharmacyQueueEntry>().Include(e => e.Lines).FirstOrDefaultAsync(e => e.Id == id, ct);
        if (entry is null)
        {
            return Error.NotFound(nameof(PharmacyQueueEntry), id).ToProblem();
        }

        // Closing a prescription changes the patient's record, as opening it opens it (EHR-07).
        var access = await guard.EnsureCanOpenAsync(entry.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        if (request.Remainder is null && entry is { IsVisitPrescription: true, IsOpen: true }
            && await OutpatientJourneyRules.MandatoryAsync(settings, entry.FacilityId, ct))
        {
            return Error.Field("remainder",
                "Say why the rest was not dispensed: the patient declined it, bought it outside, or it is not in stock.").ToProblem();
        }

        var now = time.GetUtcNow();
        var closed = entry.Close(request.Reason.Trim(), request.Remainder, now);
        if (closed.IsFailure)
        {
            return closed.Error!.ToProblem();
        }

        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await PharmacyJourneySource.ResolveVisitAsync(db, entry, user.UserId, now, ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        await realtime.QueueChangedAsync(entry.FacilityId, entry.Id, entry.Status, ct);
        return TypedResults.NoContent();
    }
}
