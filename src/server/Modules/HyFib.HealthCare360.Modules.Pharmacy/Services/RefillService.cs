using System.Globalization;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Queue;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Refills;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Numbering;

namespace HyFib.HealthCare360.Modules.Pharmacy.Services;

/// <summary>
/// Prescription refills for chronic patients (PH-05, ERX-05, PP-05). A pharmacist records the prescriber's
/// refill authorisation on the original prescription; patients (portal, family-scoped) or staff request a refill;
/// approval uses one refill, queues a new entry to dispense and tells the patient it is being prepared. Before it is queued,
/// the refill gets the allergy and interaction check of an e-prescription (<see cref="DispensingSafety"/>), and again when it
/// is dispensed: an allergy recorded or a medicine started since the prescription was signed (what the pharmacy dispensed to
/// the patient in the last 30 days among them) stops it unless the pharmacist gives the clinical reason for going ahead,
/// audited at Critical. Warnings go ahead without a reason: they are shown before and after, and recorded as shown.
/// </summary>
public sealed class RefillService(
    HospitalDbContext db,
    INumberSeries numbers,
    PortalPatientScope portal,
    PatientAccessGuard guard,
    INotificationService notifications,
    PharmacyRealtime realtime,
    ICurrentUser currentUser,
    IRegistrationStanding registrations,
    IDispensingSafetyCheck safetyCheck,
    IAuditLogger audit,
    TimeProvider time)
{
    /// <summary>
    /// The refusal of a refill, or of recording refills, in the name of a doctor whose medical council registration has lapsed
    /// as HR records it (<see cref="IRegistrationStanding"/>), without a clinical reason for going ahead.
    /// </summary>
    public const string RegistrationLapsedCode = "refill.prescriber_registration_lapsed";

    /// <summary>The fewest characters the clinical reason for going ahead may have, once trimmed.</summary>
    public const int MinimumOverrideReason = 10;

    public const string ReadyTemplate = "pharmacy.refill_ready";
    public const string ReminderTemplate = "pharmacy.refill_reminder";

    /// <summary>
    /// Records the prescriber's refill authorisation. A refill is issued in the name of the doctor who wrote the prescription,
    /// so a doctor whose medical council registration has lapsed is stopped here, as at signing (Clinical): it goes ahead only
    /// with <paramref name="overrideReason"/>, a clinical reason of at least <see cref="MinimumOverrideReason"/> characters,
    /// audited at Critical. Only an authorisation that grants more (more refills, or a later end date) is stopped: one that
    /// lowers or ends them goes through without a reason.
    /// </summary>
    public async Task<Result> AuthorizeAsync(Guid entryId, int refills, DateOnly validUntil, string note, string? overrideReason, CancellationToken ct)
    {
        var entry = await db.Set<PharmacyQueueEntry>().FirstOrDefaultAsync(e => e.Id == entryId, ct);
        if (entry is null)
        {
            return Error.NotFound(nameof(PharmacyQueueEntry), entryId);
        }

        // The authorisation is written on the patient's prescription: only by someone who may open the record (EHR-07).
        var access = await guard.EnsureCanOpenAsync(entry.PatientId, ct);
        if (access.IsFailure)
        {
            return access;
        }

        // Read before the authorisation is applied: lowering or ending refills is what a pharmacist does on hearing of a lapse,
        // so only an authorisation that grants more is held to the registration.
        var grantsMore = entry.GrantsMoreRefills(refills, validUntil);
        var authorised = entry.AuthorizeRefills(refills, validUntil, note.Trim(), time.Today());
        if (authorised.IsFailure)
        {
            return authorised;
        }

        var lapsed = grantsMore ? await LapsedPrescriberAsync(entry, ct) : null;
        if (RegistrationRefusal(lapsed, entry.PrescriptionNumber, await PrescriberNameAsync(entry, lapsed, ct), overrideReason) is { } refused)
        {
            // Nothing is saved: the entry is read for this request only.
            return refused;
        }

        if (lapsed is not null)
        {
            audit.Add(OverrideAudit(entry, lapsed, overrideReason!, "pharmacy.refill_authorised_lapsed_registration", "Refills recorded"));
        }

        await db.SaveChangesAsync(ct);
        return authorised;
    }

    /// <summary>Raises a refill request; portal users may only request for patients linked to their mobile number.</summary>
    public async Task<Result<RefillRequestCreated>> RequestAsync(CreateRefillRequest request, RefillChannel channel, CancellationToken ct)
    {
        var entry = await db.Set<PharmacyQueueEntry>().AsNoTracking().FirstOrDefaultAsync(e => e.Id == request.QueueEntryId, ct);
        if (entry is null)
        {
            return Error.NotFound("Prescription", request.QueueEntryId);
        }

        var access = channel == RefillChannel.Portal
            ? await portal.EnsureAccessAsync(entry.PatientId, ct)
            : await guard.EnsureCanOpenAsync(entry.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        var refillable = entry.EnsureRefillable(time.Today());
        if (refillable.IsFailure)
        {
            return refillable.Error!;
        }

        if (await db.Set<RefillRequest>().AnyAsync(r => r.QueueEntryId == entry.Id && r.Status == RefillStatus.Requested, ct))
        {
            return Error.Conflict("refill.already_requested", "A refill for this prescription is already waiting for the pharmacy.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var refill = new RefillRequest
        {
            FacilityId = entry.FacilityId,
            Number = await numbers.NextAsync(PharmacyNumberSeries.RefillRequest, entry.FacilityId, ct),
            QueueEntryId = entry.Id,
            PatientId = entry.PatientId,
            Channel = channel,
            RequestedByUserId = currentUser.UserId,
            RequestedAt = time.GetUtcNow(),
            PreferredPickupDate = request.PreferredPickupDate,
            Notes = request.Notes?.Trim(),
        };
        db.Add(refill);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        await notifications.NotifyPermissionHoldersAsync(
            PharmacyPermissions.Refills, entry.FacilityId, $"Refill requested: {entry.PrescriptionNumber}",
            channel == RefillChannel.Portal ? "Requested by the patient on the portal." : "Requested at the hospital.",
            "/pharmacy/refills", "pharmacy", "info", ct);
        await realtime.RefillChangedAsync(entry.FacilityId, refill.Id, refill.Status, ct);
        return new RefillRequestCreated(refill.Id, refill.Number);
    }

    /// <summary>
    /// Approves a refill request: one authorised refill is used and a new entry is queued in the name of the doctor who wrote
    /// the prescription. As when the refills were recorded (<see cref="AuthorizeAsync"/>), a doctor whose medical council
    /// registration has lapsed is stopped, and the refill goes ahead only with <paramref name="overrideReason"/>. It is queued
    /// once the allergy and interaction check clears it too, or <paramref name="safetyOverrideReason"/> gives the clinical
    /// reason for going ahead over what it found (audited at Critical). The result carries what the check found; warnings are
    /// recorded as shown.
    /// </summary>
    public async Task<Result<RefillApproved>> ApproveAsync(Guid requestId, string? overrideReason, string? safetyOverrideReason, CancellationToken ct)
    {
        var request = await db.Set<RefillRequest>().FirstOrDefaultAsync(r => r.Id == requestId, ct);
        if (request is null)
        {
            return Error.NotFound(nameof(RefillRequest), requestId);
        }

        var entry = await db.Set<PharmacyQueueEntry>().Include(e => e.Lines).FirstOrDefaultAsync(e => e.Id == request.QueueEntryId, ct);
        if (entry is null)
        {
            return Error.NotFound(nameof(PharmacyQueueEntry), request.QueueEntryId);
        }

        // The 200 and the 422 carry the patient's clinical findings: only for someone who may open the record.
        var access = await guard.EnsureCanOpenAsync(entry.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        var now = time.GetUtcNow();
        var refill = entry.CreateRefill(time.Today(), now);
        if (refill.IsFailure)
        {
            return refill.Error!;
        }

        var lapsed = await LapsedPrescriberAsync(entry, ct);
        if (RegistrationRefusal(lapsed, entry.PrescriptionNumber, await PrescriberNameAsync(entry, lapsed, ct), overrideReason) is { } refused)
        {
            // Nothing is saved: the refill used above is on this request's copy of the entry only.
            return refused;
        }

        if (lapsed is not null)
        {
            audit.Add(OverrideAudit(entry, lapsed, overrideReason!, "pharmacy.refill_approved_lapsed_registration", "Refill approved"));

            // The pharmacist who dispenses the refill sees it on every line, and acknowledges it before dispensing, as for any
            // prescription signed over a blocking alert.
            refill.Value.MarkPrescriberRegistrationLapsed(lapsed.Describe(), overrideReason!.Trim());
        }

        var approved = request.Approve(currentUser.UserId, refill.Value.Id, now);
        if (approved.IsFailure)
        {
            return approved.Error!;
        }

        // The prescription is checked as it would be signed today: against the patient's allergies and current medicines (but
        // the prescription it repeats; what the pharmacy dispensed to them lately among them) and its own lines. A blocking
        // finding stops it, and nothing above is saved, unless the pharmacist gives the clinical reason for going ahead.
        var safety = await CheckAsync(entry, ct);
        var clearance = DispensingSafety.Clear(safety, safetyOverrideReason);
        if (clearance.IsFailure)
        {
            return clearance.Error!;
        }

        db.Add(refill.Value);
        if (PharmacyLookups.SafetyAudit(entry.PatientId, nameof(RefillRequest), request.Id,
                $"Refill {refill.Value.PrescriptionNumber} of request {request.Number} queued", clearance.Value) is { } checkedAudit)
        {
            audit.Add(checkedAudit);
        }

        var patient = await db.Set<Patient>().AsNoTracking()
            .Where(p => p.Id == entry.PatientId)
            .Select(p => new { p.Id, p.FullName, p.Phone, p.Email, p.PreferredLanguage })
            .FirstOrDefaultAsync(ct);
        if (patient?.Phone is not null)
        {
            notifications.Queue(ReadyTemplate,
                NotificationRecipient.Patient(patient.Phone, patient.Email, patient.Id, patient.FullName, patient.PreferredLanguage),
                new Dictionary<string, string>
                {
                    ["reference"] = entry.PrescriptionNumber,
                    ["date"] = (request.PreferredPickupDate ?? time.Today()).ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture),
                },
                [NotificationChannel.Sms, NotificationChannel.WhatsApp],
                TimeSpan.FromDays(2));
        }

        await db.SaveChangesAsync(ct);
        await realtime.RefillChangedAsync(request.FacilityId, request.Id, request.Status, ct);
        await realtime.QueueChangedAsync(refill.Value.FacilityId, refill.Value.Id, refill.Value.Status, ct);
        return new RefillApproved(refill.Value.Id, clearance.Value.Safety.Alerts);
    }

    /// <summary>
    /// What the allergy and interaction check finds for a refill request before it is approved, so the approval shows it first.
    /// Nothing is saved; the approval checks again.
    /// </summary>
    public async Task<Result<DispensingSafetyCheckResponse>> CheckSafetyAsync(Guid requestId, CancellationToken ct)
    {
        var request = await db.Set<RefillRequest>().AsNoTracking().FirstOrDefaultAsync(r => r.Id == requestId, ct);
        if (request is null)
        {
            return Error.NotFound(nameof(RefillRequest), requestId);
        }

        var entry = await db.Set<PharmacyQueueEntry>().AsNoTracking().Include(e => e.Lines).FirstOrDefaultAsync(e => e.Id == request.QueueEntryId, ct);
        if (entry is null)
        {
            return Error.NotFound(nameof(PharmacyQueueEntry), request.QueueEntryId);
        }

        var access = await guard.EnsureCanOpenAsync(entry.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        return DispensingSafetyCheckResponse.Of(await CheckAsync(entry, ct));
    }

    /// <summary>
    /// A refill's prescription checked as it would be signed today: its lines as prescribed, against the patient's allergies and
    /// current medicines (what the pharmacy dispensed to them in the last 30 days among them), but the prescription it repeats.
    /// </summary>
    private async Task<MedicationSafetyResult> CheckAsync(PharmacyQueueEntry entry, CancellationToken ct)
    {
        var dispensed = await PharmacyLookups.DispensedLatelyAsync(db, entry.PatientId, entry.PrescriptionId, time.GetUtcNow(), ct);
        return await safetyCheck.CheckAsync(new DispensingSafetyRequest(entry.PatientId, DispensingSafety.AsPrescribed(entry.Lines), entry.PrescriptionId, dispensed), ct);
    }

    /// <summary>The prescriber's medical council registration that has lapsed today (in India), as HR records it; null when none has.</summary>
    private Task<LapsedRegistration?> LapsedPrescriberAsync(PharmacyQueueEntry entry, CancellationToken ct) =>
        registrations.LapsedOnAsync(entry.PractitionerId, ProfessionalCouncil.Medical, time.Today(), ct);

    private async Task<string> PrescriberNameAsync(PharmacyQueueEntry entry, LapsedRegistration? lapsed, CancellationToken ct) =>
        lapsed is null
            ? string.Empty
            : await db.Set<Practitioner>().AsNoTracking().Where(p => p.Id == entry.PractitionerId).Select(p => p.DisplayName).FirstOrDefaultAsync(ct) ?? string.Empty;

    /// <summary>
    /// Why a refill in the name of a doctor whose registration has lapsed (<paramref name="lapsed"/>) is refused: no clinical
    /// reason of at least <see cref="MinimumOverrideReason"/> characters, once trimmed, was given. Null when none has lapsed,
    /// and when the reason is given.
    /// </summary>
    internal static Error? RegistrationRefusal(LapsedRegistration? lapsed, string prescriptionNumber, string prescriber, string? overrideReason)
    {
        if (lapsed is null || (overrideReason?.Trim().Length ?? 0) >= MinimumOverrideReason)
        {
            return null;
        }

        var doctor = string.IsNullOrWhiteSpace(prescriber) ? "The prescriber" : prescriber.Trim();
        return Error.Rule(RegistrationLapsedCode,
            $"{doctor}'s {lapsed.Describe()}, and no renewal is on record, so {prescriptionNumber} cannot be refilled in their name. "
            + "Ask a registered doctor to repeat the prescription. To go ahead anyway, give the clinical reason (at least 10 characters): it is recorded and reviewed.");
    }

    /// <summary>The Critical audit entry of a refill let through over a lapsed registration, with the reason given.</summary>
    internal static AuditEntry OverrideAudit(PharmacyQueueEntry entry, LapsedRegistration lapsed, string overrideReason, string action, string what)
    {
        var reason = overrideReason.Trim();
        return new AuditEntry(AuditCategories.Clinical, action,
            $"{what} on {entry.PrescriptionNumber} in the name of a doctor whose {lapsed.Describe()}: {reason}")
        {
            PatientId = entry.PatientId,
            EntityType = nameof(PharmacyQueueEntry),
            EntityId = entry.Id.ToString(),
            Severity = AuditSeverity.Critical,
            Details = new { entry.PrescriptionNumber, entry.PractitionerId, lapsed.Name, lapsed.Number, lapsed.ExpiredOn, OverrideReason = reason },
        };
    }

    public async Task<Result> RejectAsync(Guid requestId, string reason, CancellationToken ct)
    {
        var request = await db.Set<RefillRequest>().FirstOrDefaultAsync(r => r.Id == requestId, ct);
        if (request is null)
        {
            return Error.NotFound(nameof(RefillRequest), requestId);
        }

        // Deciding a refill opens the patient's record, as approving it does (EHR-07).
        var access = await guard.EnsureCanOpenAsync(request.PatientId, ct);
        if (access.IsFailure)
        {
            return access;
        }

        var rejected = request.Reject(currentUser.UserId, reason.Trim(), time.GetUtcNow());
        if (rejected.IsFailure)
        {
            return rejected;
        }

        await db.SaveChangesAsync(ct);
        await realtime.RefillChangedAsync(request.FacilityId, request.Id, request.Status, ct);
        return Result.Success();
    }

    /// <summary>Portal view: refillable prescriptions and recent requests of every patient linked to the signed-in mobile number.</summary>
    public async Task<PortalRefillView> PortalViewAsync(CancellationToken ct)
    {
        var patientIds = await portal.AccessiblePatientIdsAsync(ct);
        if (patientIds.Count == 0)
        {
            return new PortalRefillView([], []);
        }

        var ids = patientIds.ToList();
        var today = time.Today();
        var entries = await db.Set<PharmacyQueueEntry>().AsNoTracking().Include(e => e.Lines)
            .Where(e => ids.Contains(e.PatientId) && e.RefillOfEntryId == null && !e.IsInpatient && !e.HasControlledDrugs
                        && e.Status == QueueEntryStatus.Dispensed && e.RefillsAuthorized > e.RefillsUsed
                        && (e.RefillValidUntil == null || e.RefillValidUntil >= today))
            .OrderByDescending(e => e.SignedAt)
            .Take(50)
            .ToListAsync(ct);
        var requests = await Requests(db.Set<RefillRequest>().AsNoTracking().Where(r => ids.Contains(r.PatientId)))
            .Take(50)
            .ToListAsync(ct);
        var names = await db.Set<Patient>().AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.FullName, ct);
        var practitionerIds = entries.Select(e => e.PractitionerId).Distinct().ToList();
        var prescribers = await db.Set<Practitioner>().AsNoTracking().Where(p => practitionerIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct);
        var open = requests.Where(r => r.Status == RefillStatus.Requested).Select(r => r.QueueEntryId).ToHashSet();

        return new PortalRefillView(
            entries.Select(e => new RefillablePrescription(
                e.Id, e.PrescriptionNumber, e.PatientId, names.GetValueOrDefault(e.PatientId) ?? string.Empty, e.SignedAt,
                prescribers.GetValueOrDefault(e.PractitionerId), e.RefillsRemaining, e.RefillValidUntil,
                e.Lines.Select(l => l.DrugName).ToList(), open.Contains(e.Id))).ToList(),
            requests);
    }

    internal IQueryable<RefillRequestDto> Requests(IQueryable<RefillRequest> requests) =>
        from r in requests
        join e in db.Set<PharmacyQueueEntry>() on r.QueueEntryId equals e.Id
        join p in db.Set<Patient>() on r.PatientId equals p.Id
        orderby r.RequestedAt descending
        select new RefillRequestDto(
            r.Id, r.Number, r.QueueEntryId, e.PrescriptionNumber, r.PatientId, p.FullName, p.Uhid, r.Channel, r.Status, r.RequestedAt,
            r.PreferredPickupDate, r.Notes, r.RejectReason, r.RefillEntryId);
}
