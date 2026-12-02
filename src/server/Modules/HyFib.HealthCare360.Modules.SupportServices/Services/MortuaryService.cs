using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Mortuary;
using HyFib.HealthCare360.Modules.SupportServices.Features.Mortuary;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Numbering;

namespace HyFib.HealthCare360.Modules.SupportServices.Services;

/// <summary>
/// The mortuary: its cold-storage slots, the register of bodies received and released, and the checks on each. A patient
/// who died in the hospital comes in only once their death is on record (certified, or the stay discharged as expired),
/// and is medico-legal if their last visit was; a body leaves only to someone named, on the authority its case needs, to the
/// right body (its tag read), with the MCCD where one is asked for, and the bill shown: dues never hold a body, but dues with
/// no approval of management are audited and flagged to billing.
/// </summary>
internal sealed class MortuaryService(
    HospitalDbContext db, INumberSeries numbers, ICurrentUser currentUser, IWitnessConfirmations witnesses, IAuditLogger audit, TimeProvider time,
    IDeathCertificateStatusSource certificates, IBillingStatusProvider billing, IOutbox outbox)
{
    /// <summary>The billing staff who follow up an IP bill's dues (<c>billing.ip.manage</c>, the permission of Billing's IP accounts), told of a body released with dues outstanding.</summary>
    public const string BillingDuesPermission = "billing.ip.manage";

    /// <summary>
    /// A body released on the police's clearance (medico-legal to the relatives, unclaimed to the municipality): a second
    /// member of the mortuary staff witnesses the release at the screen of the one who releases it.
    /// </summary>
    public static readonly WitnessPurpose ReleaseWitness = new("mortuary.release", SupportServicesPermissions.MortuaryManage,
        "a body released from the mortuary on the police's clearance");

    public Task<BodyRecord?> FindAsync(Guid id, CancellationToken ct) => db.Set<BodyRecord>().AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, ct);

    public async Task<IReadOnlyList<MortuarySlotDto>> SlotsAsync(CancellationToken ct)
    {
        var slots = await db.Set<MortuarySlot>().AsNoTracking().OrderBy(s => s.Chamber).ThenBy(s => s.Code).ToListAsync(ct);
        var bodies = await db.Set<BodyRecord>().AsNoTracking().Where(b => b.Status == BodyStatus.InStorage && b.SlotId != null)
            .ToDictionaryAsync(b => b.SlotId!.Value, ct);
        var now = time.GetUtcNow();
        return slots.Select(s =>
        {
            var body = bodies.GetValueOrDefault(s.Id);
            return new MortuarySlotDto(s.Id, s.Code, s.Chamber, s.IsActive, body?.Id, body?.Number, body?.Name, body?.ReceivedAt, body?.Unclaimed(now) ?? false, s.Version);
        }).ToList();
    }

    public async Task<Result<IReadOnlyList<MortuarySlotDto>>> SaveSlotsAsync(SaveSlotsRequest request, CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facility)
        {
            return Error.Rule("facility.required", "Choose the facility first.");
        }

        var slots = await db.Set<MortuarySlot>().ToListAsync(ct);
        var occupied = await db.Set<BodyRecord>().Where(b => b.Status == BodyStatus.InStorage && b.SlotId != null).Select(b => b.SlotId!.Value)
            .ToListAsync(ct);
        foreach (var input in request.Slots)
        {
            var slot = input.Id is { } id ? slots.FirstOrDefault(s => s.Id == id) : null;
            if (input.Id is not null && slot is null)
            {
                return Error.NotFound("Mortuary slot", input.Id);
            }

            if (slot is null)
            {
                slot = new MortuarySlot { FacilityId = facility };
                db.Add(slot);
                slots.Add(slot);
            }
            else
            {
                db.SetExpectedVersion(slot, input.Version!.Value);
            }

            if (!input.IsActive && occupied.Contains(slot.Id))
            {
                return Error.Rule("mortuary.slot_occupied", $"Slot {slot.Code} holds a body; release or move it before taking the slot out of use.");
            }

            slot.Code = input.Code.Trim().ToUpperInvariant();
            slot.Chamber = string.IsNullOrWhiteSpace(input.Chamber) ? null : input.Chamber.Trim();
            slot.IsActive = input.IsActive;
        }

        if (slots.GroupBy(s => s.Code).Any(g => g.Count() > 1))
        {
            return Error.Field("slots", "Each slot needs its own label.");
        }

        await db.SaveChangesAsync(ct);
        return Result<IReadOnlyList<MortuarySlotDto>>.Ok(await SlotsAsync(ct));
    }

    public async Task<Result<BodyDto>> ReceiveAsync(ReceiveBodyRequest request, CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facility)
        {
            return Error.Rule("facility.required", "Choose the facility first.");
        }

        var slot = await db.Set<MortuarySlot>().FirstOrDefaultAsync(s => s.Id == request.SlotId, ct);
        if (slot is not { IsActive: true })
        {
            return Error.Field("slotId", "Choose a slot in use.");
        }

        if (await db.Set<BodyRecord>().AnyAsync(b => b.SlotId == slot.Id && b.Status == BodyStatus.InStorage, ct))
        {
            return Error.Conflict("mortuary.slot_occupied", $"Slot {slot.Code} already holds a body.");
        }

        var body = new BodyRecord
        {
            FacilityId = facility,
            Source = request.Source,
            ReceivedAt = time.GetUtcNow(),
            ReceivedByName = currentUser.DisplayName ?? currentUser.UserName ?? "Staff",
            BroughtBy = Trim(request.BroughtBy),
            IsMlc = request.IsMlc,
            MlcNumber = Trim(request.MlcNumber),
            PoliceStation = Trim(request.PoliceStation),
            IdentificationMarks = Trim(request.IdentificationMarks),
            Belongings = Trim(request.Belongings),
        };

        if (request.PatientId is { } patientId)
        {
            var patient = await db.Set<Patient>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == patientId, ct);
            if (patient is null)
            {
                return Error.NotFound(nameof(Patient), patientId);
            }

            if (request.Source == BodySource.InHospitalDeath && !patient.IsDeceased)
            {
                return Error.Rule("mortuary.death_not_recorded",
                    "The patient's death is not on record. Certify the cause of death, or discharge the stay as expired, first.");
            }

            // A body brought dead, or by the police, is the police's case: it is not that of a patient the hospital has in a bed or whose
            // death it recorded, whose body would otherwise skip the MCCD by being received under another source.
            if (request.Source != BodySource.InHospitalDeath
                && (await db.Set<Admission>().AsNoTracking().AnyAsync(
                        a => a.PatientId == patientId && (a.Status == AdmissionStatus.Admitted || a.Status == AdmissionStatus.DischargeInitiated
                                                          || a.Status == AdmissionStatus.Expired), ct)
                    || await certificates.ForPatientAsync(patientId, ct) is not null))
            {
                return Error.Rule("mortuary.died_in_hospital",
                    "This patient is in the hospital's care or died in it: receive the body as an in-hospital death, which is released on the MCCD.");
            }

            if (await db.Set<BodyRecord>().AnyAsync(b => b.PatientId == patientId && b.Status == BodyStatus.InStorage, ct))
            {
                return Error.Conflict("mortuary.already_in", "This patient's body is already in the mortuary.");
            }

            body.PatientId = patientId;
            body.Name = patient.FullName;
            body.Sex = patient.Gender.ToString();
            body.DiedAt = patient.DeceasedAt ?? request.DiedAt;
            body.AgeYears = patient.DateOfBirth is { } dob && body.DiedAt is { } died ? AgeAtDeath(dob, died) : request.AgeYears;

            // A death after a medico-legal visit or stay is a medico-legal death.
            var lastVisit = await db.Set<Visit>().AsNoTracking().Where(v => v.PatientId == patientId).OrderByDescending(v => v.VisitedAt)
                .Select(v => new { v.IsMlc, v.MlcNumber }).FirstOrDefaultAsync(ct);
            if (lastVisit is { IsMlc: true })
            {
                body.IsMlc = true;
                body.MlcNumber ??= lastVisit.MlcNumber;
            }
        }
        else
        {
            body.Name = request.Name!.Trim();
            body.Identified = request.Identified;
            body.Sex = Trim(request.Sex);
            body.AgeYears = request.AgeYears;
            body.DiedAt = request.DiedAt;
        }

        if (body.IsMlc && body.PoliceStation is null)
        {
            return Error.Field("policeStation", "Name the police station of a medico-legal body.");
        }

        // The number and the body's record are kept together or not at all: a save that fails (the slot taken meanwhile) leaves
        // no gap in the mortuary register.
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        body.Number = await numbers.NextAsync(SupportServicesNumberSeries.MortuaryBody, facility, ct);
        body.Store(slot);
        db.Add(body);
        await db.SaveChangesAsync(ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        return await DtoAsync(body, ct);
    }

    public async Task<Result<BodyDto>> ReleaseAsync(Guid id, ReleaseBodyRequest request, CancellationToken ct)
    {
        var body = await db.Set<BodyRecord>().FirstOrDefaultAsync(b => b.Id == id, ct);
        if (body is null)
        {
            return Error.NotFound("Body", id);
        }

        db.SetExpectedVersion(body, request.Version);
        var checks = await ChecksAsync(body, request.To, ct);
        BodyReleaseWitness? witness = null;
        if (request.WitnessConfirmationId is { } confirmation)
        {
            var confirmed = await witnesses.UseAsync(confirmation, ReleaseWitness.Key, body.PatientId, nameof(BodyRecord), body.Id, ct);
            if (confirmed.IsFailure)
            {
                return confirmed.Error!;
            }

            witness = new BodyReleaseWitness(confirmed.Value.UserId, confirmed.Value.Name);
        }

        var by = currentUser.DisplayName ?? currentUser.UserName ?? "Staff";
        var released = body.Release(
            new BodyRelease(request.To, request.ReceivedBy, request.Relationship, request.IdProof, request.Clearance, request.BelongingsHandedOver,
                request.Notes, request.Tag),
            currentUser.UserId, by, witness, checks, time.GetUtcNow());
        if (released.IsFailure)
        {
            return released.Error!;
        }

        var flagged = body.ReleaseBillStatus == BodyBillStatus.DuesOutstanding;
        audit.Add(new AuditEntry(AuditCategories.Clinical, "mortuary.body_released",
            Fit($"Body {body.Number} released to {request.To} ({body.ReceivedBy}) by {by}"
                + (body.PoliceClearance is { } clearance ? $" on the police's clearance {clearance}" : string.Empty)
                + (body.ReleaseMccdNumber is { } mccd ? $", MCCD {mccd}" : string.Empty)
                + $", tag {body.ReleaseTagNumber} matched"
                + (witness is null ? string.Empty : $", witnessed by {witness.Name}")
                + (flagged ? $"; dues Rs. {Money.FormatInr(body.ReleaseDuesAmount ?? 0m)} outstanding without management's approval, flagged to billing" : string.Empty)))
        {
            PatientId = body.PatientId,
            EntityType = nameof(BodyRecord),
            EntityId = body.Id.ToString(),
            Severity = flagged ? AuditSeverity.Warning : AuditSeverity.Info,
            Details = new
            {
                body.Number,
                request.To,
                medicoLegal = body.IsMedicoLegal(),
                body.PoliceClearance,
                mccd = body.ReleaseMccdNumber,
                tag = new { body.ReleaseTagNumber, body.ReleaseTagUhid, body.ReleaseTagName, body.ReleaseTagAgeYears },
                bill = new { status = body.ReleaseBillStatus, dues = body.ReleaseDuesAmount },
                releasedBy = currentUser.UserId,
                witness = witness?.UserId,
            },
        });
        if (flagged)
        {
            outbox.Enqueue(SupportAlertOutboxHandler.MessageType, DuesAlert(body), body.FacilityId);
        }

        await db.SaveChangesAsync(ct);
        return await DtoAsync(body, ct);
    }

    /// <summary>
    /// What the release stands on, read now: the patient's UHID, their MCCD (always read: a certificate that calls the death medico-legal
    /// decides what the release needs) and their bill, and today's date in the hospital.
    /// </summary>
    private async Task<BodyReleaseChecks> ChecksAsync(BodyRecord body, ReleaseTo to, CancellationToken ct)
    {
        var today = IndiaClock.LocalDate(time.GetUtcNow());
        if (body.PatientId is not { } patientId)
        {
            return new BodyReleaseChecks(null, null, null, today);
        }

        var uhid = await db.Set<Patient>().AsNoTracking().Where(p => p.Id == patientId).Select(p => p.Uhid).FirstOrDefaultAsync(ct);
        var mccd = await certificates.ForPatientAsync(patientId, ct);
        return new BodyReleaseChecks(uhid, mccd, await billing.GetBillStandingAsync(patientId, ct), today);
    }

    /// <summary>
    /// The release as the release dialog shows it before the body goes: whether the death is medico-legal (marked so, the police's case, or
    /// called so by the MCCD), the releases that ask for the MCCD or for the police's clearance, the patient's MCCD and their bill. The bill
    /// is shown and never a reason to hold the body.
    /// </summary>
    public async Task<ReleaseCheckDto> ReleaseCheckAsync(BodyRecord body, CancellationToken ct)
    {
        var mccd = body.PatientId is { } patientId ? await certificates.ForPatientAsync(patientId, ct) : null;
        var certified = mccd is { MedicoLegal: true };
        var mccdFor = Enum.GetValues<ReleaseTo>().Where(to => body.RequiresMccd(to, certified)).ToList();
        var clearanceFor = Enum.GetValues<ReleaseTo>().Where(to => body.NeedsPoliceClearance(to, certified)).ToList();
        var medicoLegal = body.IsMedicoLegal(certified);
        if (body.PatientId is not { } id)
        {
            return new ReleaseCheckDto(body.Id, mccdFor, null, null, null, MedicoLegal: medicoLegal, ClearanceRequiredFor: clearanceFor);
        }

        var bill = await billing.GetBillStandingAsync(id, ct);
        return new ReleaseCheckDto(
            body.Id, mccdFor, mccd is null ? null : new MccdDto(mccd.SerialNumber, mccd.Settled, mccd.Words), BodyRecord.BillStatusOf(bill),
            Math.Max(0m, bill.Outstanding), bill.DuesApproved, medicoLegal, clearanceFor);
    }

    /// <summary>
    /// The alert to billing of a body released with dues. It opens the bills with a balance due of the patient (by the UHID read
    /// on the tag at release, which matched the patient's): a screen whoever manages inpatient billing can open, as the mortuary
    /// is not.
    /// </summary>
    private static SupportAlert DuesAlert(BodyRecord body) => new(
        BillingDuesPermission, body.FacilityId, $"Body {body.Number} released with dues outstanding",
        $"{body.Name}'s body" + (body.ReleaseTagUhid is { } uhid ? $" (UHID {uhid})" : string.Empty)
        + $" was released from the mortuary with Rs. {Money.FormatInr(body.ReleaseDuesAmount ?? 0m)} due on the bill and no approval of management to "
        + "leave with the dues. The body is never held for dues: follow the dues up with the family and have management approve or waive them.",
        DuesLink(body.ReleaseTagUhid), "warning", "billing");

    /// <summary>The bills screen with a balance due, of the patient when the UHID is known.</summary>
    internal static string DuesLink(string? uhid) =>
        uhid is null ? "/billing/bills?due=true" : $"/billing/bills?q={Uri.EscapeDataString(uhid)}&due=true";

    /// <summary>The register: bodies in storage, or every body received from <paramref name="from"/> to <paramref name="to"/>.</summary>
    public async Task<IReadOnlyList<BodyDto>> RegisterAsync(BodyStatus? status, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var query = db.Set<BodyRecord>().AsNoTracking();
        if (status == BodyStatus.InStorage)
        {
            query = query.Where(b => b.Status == BodyStatus.InStorage);
        }
        else
        {
            var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(5.5));
            var end = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(5.5));
            query = query.Where(b => b.ReceivedAt >= start && b.ReceivedAt < end);
            if (status is not null)
            {
                query = query.Where(b => b.Status == status);
            }
        }

        var bodies = await query.OrderByDescending(b => b.ReceivedAt).Take(500).ToListAsync(ct);
        return await DtosAsync(bodies, ct);
    }

    public async Task<BodyDto> DtoAsync(BodyRecord body, CancellationToken ct) => (await DtosAsync([body], ct))[0];

    private async Task<List<BodyDto>> DtosAsync(IReadOnlyCollection<BodyRecord> bodies, CancellationToken ct)
    {
        var ids = bodies.Where(b => b.PatientId is not null).Select(b => b.PatientId!.Value).Distinct().ToList();
        var uhids = await db.Set<Patient>().AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Uhid, ct);

        // A body still here that is not marked medico-legal is shown as one when the patient's MCCD calls the death medico-legal,
        // as its release treats it; a released body carries what its release found (BodyRecord.Release).
        var certified = new HashSet<Guid>();
        foreach (var patientId in bodies.Where(b => b.Status != BodyStatus.Released && !b.IsMedicoLegal() && b.PatientId is not null)
                     .Select(b => b.PatientId!.Value).Distinct())
        {
            if (await certificates.ForPatientAsync(patientId, ct) is { MedicoLegal: true })
            {
                certified.Add(patientId);
            }
        }

        var now = time.GetUtcNow();
        return bodies.Select(b => new BodyDto(
            b.Id, b.Number, b.PatientId, b.PatientId is { } p ? uhids.GetValueOrDefault(p) : null, b.Source, b.Name, b.Identified, b.Sex, b.AgeYears, b.DiedAt,
            b.ReceivedAt, b.ReceivedByName, b.BroughtBy, b.IsMedicoLegal(b.PatientId is { } c && certified.Contains(c)), b.MlcNumber, b.PoliceStation, b.IdentificationMarks, b.Belongings, b.SlotCode, b.Status,
            b.Unclaimed(now), b.ReleasedAt, b.ReleasedTo, b.ReceivedBy, b.Relationship, b.IdProof, b.PoliceClearance, b.BelongingsHandedOver, b.ReleaseNotes,
            b.ReleasedByName, b.Version, b.ReleaseWitnessName)
        {
            Clearance = b.ClearanceCaseNumber is null
                ? null
                : new PoliceClearanceDetails(b.ClearanceStation, b.ClearanceCaseNumber, b.ClearanceOfficerName, b.ClearanceOfficerNumber, b.ClearanceDate),
            TagNumber = b.ReleaseTagNumber,
            TagUhid = b.ReleaseTagUhid,
            TagName = b.ReleaseTagName,
            TagAgeYears = b.ReleaseTagAgeYears,
            MccdNumber = b.ReleaseMccdNumber,
            BillStatus = b.ReleaseBillStatus,
            DuesAmount = b.ReleaseDuesAmount,
        }).ToList();
    }

    /// <summary>Completed years at death, on the date of death in India (a death at 01:30 IST is on that day, not the UTC day before).</summary>
    internal static int AgeAtDeath(DateOnly dob, DateTimeOffset died) => AgeAt(dob, IndiaClock.LocalDate(died));

    private static int AgeAt(DateOnly dob, DateOnly on) => on.Year - dob.Year - (on < dob.AddYears(on.Year - dob.Year) ? 1 : 0);

    private static string Fit(string text) => text.Length <= 1000 ? text : text[..1000];

    private static string? Trim(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
