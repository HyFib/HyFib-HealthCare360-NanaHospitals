using System.Globalization;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Inpatient;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.Pharmacy.Services;

/// <summary>
/// IP pharmacy (PH-03): nurses raise ward indents per patient; the IP pharmacist issues against the indent, the
/// in-patient prescription or directly. An indent raised for an in-patient e-prescription supplies that prescription's
/// lines of the drugs it carries: the issue is linked to them (so the MAR charts the prescription's own line), held as they
/// are, and counted on the prescription's queue, which then never issues and charges the same quantity again. Each issued
/// line is charged to the admission through
/// <see cref="IChargePoster"/> at MRP (SourceModule "pharmacy.ip", SourceReference = issue line id, so retries
/// never double-charge), feeds the MAR through <see cref="MedicationDispensed"/>, and returns from the ward
/// restock the batch and reverse the charge (cancel the untouched line, otherwise a negative credit line). A return with
/// a line not restocked is a write-off, made only when a second pharmacist approves it (<see cref="WardReturnKind"/>).
/// An indent and an issue go only on the patient's own stay, in this facility, while it goes on (<see cref="InpatientStays"/>,
/// read from Inpatient's <see cref="IAdmissionDirectory"/>): however the stay is named (by the ward, by the indent, by the
/// prescription), a wrong one is refused before anything is stored or charged, and once more under the stay's lock
/// (<see cref="EncounterLocks"/>), which its discharge or cancellation takes as well.
/// A medicine issued with no prescription line behind it (an indent with no prescription, a direct issue) that is not already
/// on the patient's ward chart has had no prescribing check: it gets the allergy and interaction check of a counter sale
/// (<see cref="IDispensingSafetyCheck"/>), and a blocking finding stops the issue unless the pharmacist gives the clinical
/// reason, audited at Critical (review finding medication-safety-4).
/// </summary>
public sealed class InpatientPharmacyService(
    HospitalDbContext db,
    INumberSeries numbers,
    StockService stock,
    IChargePoster charges,
    ControlledDrugRegisterService register,
    PharmacyRealtime realtime,
    PatientAccessGuard guard,
    IAntimicrobialStewardship stewardship,
    IAdmissionDirectory admissions,
    IApprovals approvals,
    IAuditLogger audit,
    ICurrentUser currentUser,
    TimeProvider time,
    IDispensingSafetyCheck safetyCheck,
    IWardMedicines wardMedicines,
    ISettingsService settings)
{
    /// <summary>A ward return with a line not restocked (a write-off): one pharmacist asks, another approves.</summary>
    public const string WardReturnKind = "pharmacy.ward_return";

    public const string ChargeModule = "pharmacy.ip";
    public const string ChargeReturnModule = "pharmacy.ip.return";
    public const string MedicinesServiceCode = "PHARM-MED";
    public const string ConsumablesServiceCode = "PHARM-CONS";
    public const string ImplantsServiceCode = "PHARM-IMPL";

    /// <summary>The fewest days an issue to the ward asks a batch to last: to the end of tomorrow, for the doses the MAR charts.</summary>
    public const int WardMinShelfLifeDays = 1;

    /// <summary>The most days an issue to the ward asks a batch to last: a ward is supplied for a few days at a time.</summary>
    public const int WardMaxShelfLifeDays = 7;

    /// <summary>
    /// How many days a batch issued for an in-patient prescription's line must last (review finding PH-3): the days the
    /// quantity issued now covers of the line's course (<paramref name="issuedQuantity"/> of the
    /// <paramref name="courseQuantity"/> prescribed for <paramref name="courseDays"/> days), so the whole course when it
    /// supplies the whole course, at least to the end of tomorrow and at most a week. An issue against a ward indent (daily
    /// or STAT) and a direct issue supply the doses due now: they last to the end of tomorrow
    /// (<see cref="WardMinShelfLifeDays"/>). FEFO passes over a batch that does not last; when nothing in the store lasts
    /// that long, a batch in date today goes out only with the pharmacist's reason (<see cref="IpIssueRequest.ShortExpiryReason"/>),
    /// audited and shown on the ward slip.
    /// </summary>
    public static int WardShelfLifeDays(int courseDays, decimal courseQuantity, decimal issuedQuantity)
    {
        if (courseDays <= 0 || courseQuantity <= 0 || issuedQuantity <= 0)
        {
            return WardMinShelfLifeDays;
        }

        var covered = Math.Ceiling(issuedQuantity * courseDays / courseQuantity);
        return (int)Math.Clamp(covered, WardMinShelfLifeDays, Math.Min(courseDays, WardMaxShelfLifeDays));
    }

    /// <summary>
    /// How much of a course short-dated stock may supply (review finding PH-3): the doses due through the day it expires, at
    /// the course's daily quantity (<paramref name="courseQuantity"/> over <paramref name="courseDays"/> days); null when the
    /// line has no course to work it out from.
    /// </summary>
    public static decimal? ShortDatedAllowance(int courseDays, decimal courseQuantity, DateOnly today, DateOnly lastsThrough)
    {
        if (courseDays <= 0 || courseQuantity <= 0 || lastsThrough < today)
        {
            return null;
        }

        var days = Math.Min(lastsThrough.DayNumber - today.DayNumber + 1, courseDays);
        return Math.Ceiling(courseQuantity * days / courseDays);
    }

    /// <param name="FormOverride">
    /// A substitute of another dosage form or release issued for the prescription line, with the pharmacist's clinical reason
    /// and both presentations (audited at Critical); null otherwise.
    /// </param>
    private sealed record PlannedLine(
        Guid Key, IpIssueLineInput Input, ItemSummary Item, WardIndentLine? IndentLine, PharmacyQueueLine? QueueLine,
        (SubstitutionOutcome Outcome, MedicinePresentation Prescribed, MedicinePresentation HandedOver)? FormOverride = null);

    /// <summary>Which catalogue service an item is billed under on the IP bill.</summary>
    public static string ServiceCodeFor(ItemType type) => type switch
    {
        ItemType.Drug => MedicinesServiceCode,
        ItemType.Implant => ImplantsServiceCode,
        _ => ConsumablesServiceCode,
    };

    /// <summary>
    /// What a unit is charged: its MRP, or a price-controlled implant's NPPA ceiling price when that is lower, as for a pack
    /// printed before the ceiling was cut (DPCO 2013).
    /// </summary>
    internal static decimal PriceOf(ItemSummary item, decimal mrp) =>
        item.Type == ItemType.Implant && item.CeilingPrice is { } ceiling && ceiling > 0 && ceiling < mrp ? ceiling : mrp;

    /// <summary>What the bill says of a device issued (NPPA): its brand, maker, specification, batch and MRP; none for a medicine.</summary>
    internal static DeviceDetails? DeviceOf(ItemSummary item, IpIssueLine line) => item.Type == ItemType.Drug
        ? null
        : DeviceDetails.Of(item.BrandName, item.Manufacturer, item.Specification, line.BatchNumber, null, line.UnitMrp,
            item.Type == ItemType.Implant ? item.CeilingPrice : null);

    /// <summary>
    /// What the IP bill says of a medicine issued (or returned): its name with the batch and expiry of the pack, as the counter
    /// invoice prints them ("Inj. Cefuroxime 1.5 g (batch CFX2609B, exp Mar 2027)"). A name too long for a bill line with the
    /// expiry keeps only the batch.
    /// </summary>
    internal static string MedicineBillText(string itemName, string batchNumber, DateOnly? expiryDate, string prefix = "")
    {
        var withExpiry = expiryDate is { } expiry
            ? $"{prefix}{itemName} (batch {batchNumber}, exp {expiry.ToString("MMM yyyy", CultureInfo.InvariantCulture)})"
            : null;
        return withExpiry is { Length: <= MaxBillLineText } ? withExpiry : $"{prefix}{itemName} (batch {batchNumber})";
    }

    /// <summary>The most a bill line's description holds (billing refuses longer).</summary>
    private const int MaxBillLineText = 300;

    /// <summary>
    /// A device returned, on its credit line: as it was issued. Its ceiling is the one it was charged at, when that was below
    /// the pack's MRP; a ceiling revised since is not what was charged.
    /// </summary>
    internal static DeviceDetails? ReturnedDeviceOf(ItemSummary item, IpIssueLine line) =>
        DeviceOf(item, line) is { } device ? device with { CeilingPrice = line.UnitPrice < line.UnitMrp ? line.UnitPrice : null } : null;

    // ------------------------------------------------------------------ ward indents

    public async Task<Result<PharmacyDocumentCreated>> RaiseIndentAsync(RaiseWardIndentRequest request, CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facilityId)
        {
            return Error.Rule("facility.required", "Select a facility first.");
        }

        var access = await guard.EnsureCanOpenAsync(request.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        // The stay the medicines and their charges go on: the patient's own, here, still going on.
        var openStay = await StayAsync(request.PatientId, request.AdmissionId, facilityId, locked: false, ct);
        if (openStay.IsFailure)
        {
            return openStay.Error!;
        }

        // The visit is the stay's own: one the client names that is not it is refused, and none is the stay's.
        var indentVisit = InpatientStays.VisitFor(openStay.Value, request.VisitId);
        if (indentVisit.IsFailure)
        {
            return indentVisit.Error!;
        }

        var items = await InventoryQueries.ItemSummariesAsync(db, request.Lines.Select(l => l.ItemId), ct);
        if (request.Lines.Any(l => !items.TryGetValue(l.ItemId, out var item) || !item.IsActive))
        {
            return Error.Field("lines", "One of the items is unknown or inactive.");
        }

        // An indent for an e-prescription names one of this stay's in-patient prescriptions, the patient's own.
        if (request.PrescriptionId is { } prescriptionId
            && !await db.Set<PharmacyQueueEntry>().AnyAsync(
                e => e.PrescriptionId == prescriptionId && e.IsInpatient && e.AdmissionId == request.AdmissionId && e.PatientId == request.PatientId, ct))
        {
            return Error.Field("prescriptionId", "This is not one of the admission's in-patient prescriptions.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // Asked again under the stay's lock: a discharge or a cancellation saved meanwhile is read here, and one that follows
        // finds this indent and cancels it with the stay's other pending indents.
        if (await StayAsync(request.PatientId, request.AdmissionId, facilityId, locked: true, ct) is { IsFailure: true } endedStay)
        {
            return endedStay.Error!;
        }

        var indent = new WardIndent
        {
            FacilityId = facilityId,
            Number = await numbers.NextAsync(PharmacyNumberSeries.WardIndent, facilityId, ct),
            PatientId = request.PatientId,
            AdmissionId = request.AdmissionId,
            VisitId = indentVisit.Value,
            WardName = request.WardName?.Trim(),
            BedLabel = request.BedLabel?.Trim(),
            Urgency = request.Urgency,
            RaisedByUserId = currentUser.UserId,
            RaisedAt = time.GetUtcNow(),
            PrescriptionId = request.PrescriptionId,
            Remarks = request.Remarks?.Trim(),
        };
        indent.Lines.AddRange(request.Lines.Select(l => new WardIndentLine
        {
            WardIndentId = indent.Id,
            ItemId = l.ItemId,
            ItemName = items[l.ItemId].Name,
            RequestedQuantity = l.Quantity,
            Remarks = l.Remarks?.Trim(),
        }));
        db.Add(indent);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await realtime.WardIndentChangedAsync(facilityId, indent.Id, indent.Status, ct);
        return new PharmacyDocumentCreated(indent.Id, indent.Number);
    }

    /// <summary>
    /// The allergy and interaction check of the medicines on an issue that no prescription line carries and that are not on the
    /// patient's ward chart (an active ward order, or a medicine issued before, matched by item or by generic name): those
    /// were checked when they went on it. Null when there is none to check; otherwise the clearance, with the warnings it
    /// found. A blocking finding refuses the issue (<see cref="UnorderedMedicine"/>): no doctor ordered the medicine, so no
    /// reason of the pharmacist's lets it go; the doctor writes the order over the alert, and it is issued against that.
    /// </summary>
    private async Task<Result<SafetyClearance?>> UnprescribedSafetyAsync(Guid patientId, IReadOnlyList<PlannedLine> planned, CancellationToken ct)
    {
        var unprescribed = planned.Where(p => p.QueueLine is null && p.Item.Type == ItemType.Drug).Select(p => p.Item).ToList();
        if (unprescribed.Count == 0)
        {
            return Result<SafetyClearance?>.Ok(null);
        }

        var charted = await wardMedicines.ActiveAsync(patientId, ct);
        var chartedItems = charted.Where(m => m.DrugItemId is not null).Select(m => m.DrugItemId!.Value).ToHashSet();
        var chartedGenerics = charted.Select(m => GenericKey(m.GenericName)).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var toCheck = unprescribed.Where(i => !chartedItems.Contains(i.Id) && (GenericKey(i.GenericName) is not { } key || !chartedGenerics.Contains(key))).ToList();
        if (toCheck.Count == 0)
        {
            return Result<SafetyClearance?>.Ok(null);
        }

        var dispensed = await PharmacyLookups.DispensedLatelyAsync(db, patientId, exceptPrescriptionId: null, time.GetUtcNow(), ct);
        var found = await safetyCheck.CheckAsync(new DispensingSafetyRequest(patientId, DispensingSafety.HandedOver(toCheck), Dispensed: dispensed), ct);
        return found.IsBlocked ? UnorderedMedicine.Refusal(found) : Result<SafetyClearance?>.Ok(new SafetyClearance(found, null));
    }

    private static string? GenericKey(string? generic) => string.IsNullOrWhiteSpace(generic) ? null : generic.Trim().ToUpperInvariant();

    public async Task<Result> CancelIndentAsync(Guid indentId, string reason, CancellationToken ct)
    {
        var indent = await db.Set<WardIndent>().Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == indentId, ct);
        if (indent is null)
        {
            return Error.NotFound(nameof(WardIndent), indentId);
        }

        // Cancelling an indent changes the patient's record, as raising one does (EHR-07).
        var access = await guard.EnsureCanOpenAsync(indent.PatientId, ct);
        if (access.IsFailure)
        {
            return access;
        }

        var cancelled = indent.Cancel(reason.Trim());
        if (cancelled.IsFailure)
        {
            return cancelled;
        }

        await db.SaveChangesAsync(ct);
        await realtime.WardIndentChangedAsync(indent.FacilityId, indent.Id, indent.Status, ct);
        return Result.Success();
    }

    // ------------------------------------------------------------------ issues

    public async Task<Result<IpIssueCreated>> IssueAsync(IpIssueRequest request, CancellationToken ct)
    {
        var store = await PharmacyLookups.PharmacyStoreAsync(db, request.StoreId, ct);
        if (store.IsFailure)
        {
            return store.Error!;
        }

        WardIndent? indent = null;
        PharmacyQueueEntry? entry = null;

        // The in-patient prescription an indent was raised for, whose lines it supplies.
        PharmacyQueueEntry? prescribed = null;
        Guid patientId;
        Guid admissionId;
        Guid? visitId;
        Guid? prescriptionId = null;
        if (request.WardIndentId is { } indentId)
        {
            indent = await db.Set<WardIndent>().Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == indentId, ct);
            if (indent is null)
            {
                return Error.NotFound(nameof(WardIndent), indentId);
            }

            if (!indent.IsOpen)
            {
                return Error.Rule("ward_indent.closed", $"Ward indent {indent.Number} is {indent.Status}.");
            }

            (patientId, admissionId, visitId, prescriptionId) = (indent.PatientId, indent.AdmissionId, indent.VisitId, indent.PrescriptionId);
            if (indent.PrescriptionId is { } indented)
            {
                prescribed = await db.Set<PharmacyQueueEntry>().Include(e => e.Lines)
                    .FirstOrDefaultAsync(e => e.PrescriptionId == indented && e.RefillOfEntryId == null && e.IsInpatient && e.AdmissionId == indent.AdmissionId, ct);
            }
        }
        else if (request.QueueEntryId is { } entryId)
        {
            entry = await db.Set<PharmacyQueueEntry>().Include(e => e.Lines).FirstOrDefaultAsync(e => e.Id == entryId, ct);
            if (entry is null)
            {
                return Error.NotFound(nameof(PharmacyQueueEntry), entryId);
            }

            if (!entry.IsInpatient || entry.AdmissionId is null)
            {
                return Error.Rule("pharmacy.outpatient_prescription", "Out-patient prescriptions are dispensed at the OP counter.");
            }

            if (!entry.IsOpen)
            {
                return Error.Rule("queue.closed", $"Prescription {entry.PrescriptionNumber} is {entry.Status}.");
            }

            (patientId, admissionId, visitId, prescriptionId) = (entry.PatientId, entry.AdmissionId.Value, entry.VisitId, entry.PrescriptionId);
        }
        else if (request.PatientId is { } directPatient && request.AdmissionId is { } directAdmission)
        {
            (patientId, admissionId, visitId) = (directPatient, directAdmission, request.VisitId);
        }
        else
        {
            return Error.Field("admissionId", "Choose the admitted patient.");
        }

        var access = await guard.EnsureCanOpenAsync(patientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        // The stay the issue is charged to, however it was named (by the ward on a direct issue, by the indent, by the
        // prescription): the patient's own, in this store's facility, still going on.
        var stay = await StayAsync(patientId, admissionId, store.Value.FacilityId, locked: false, ct);
        if (stay.IsFailure)
        {
            return stay.Error!;
        }

        // Charged to the stay's own visit: a direct issue naming another visit is refused, and none is the stay's; an indent
        // or a queue entry is charged to the visit it carries only when that is the stay's own, otherwise to the stay's visit,
        // so a prescription naming another of the patient's visits never moves the charge to that encounter.
        if (request.WardIndentId is null && request.QueueEntryId is null)
        {
            var named = InpatientStays.VisitFor(stay.Value, visitId);
            if (named.IsFailure)
            {
                return named.Error!;
            }

            visitId = named.Value;
        }
        else
        {
            visitId = InpatientStays.ChargedVisit(stay.Value, visitId);
        }

        var itemIds = request.Lines.Select(l => l.ItemId)
            .Concat(entry?.Lines.Where(l => l.DrugItemId != null).Select(l => l.DrugItemId!.Value) ?? []);
        var items = await InventoryQueries.ItemSummariesAsync(db, itemIds, ct);
        var planned = new List<PlannedLine>();
        foreach (var input in request.Lines)
        {
            if (!items.TryGetValue(input.ItemId, out var item))
            {
                return Error.Field("lines", "One of the items is unknown.");
            }

            WardIndentLine? indentLine = null;
            if (indent is not null)
            {
                indentLine = indent.Lines.FirstOrDefault(l => l.Id == input.WardIndentLineId && l.ItemId == item.Id);
                if (indentLine is null)
                {
                    return Error.Rule("ward_indent.line_mismatch", $"{item.Name} is not on ward indent {indent.Number}.");
                }
            }

            PharmacyQueueLine? queueLine = null;
            (SubstitutionOutcome, MedicinePresentation, MedicinePresentation)? formOverride = null;
            if (entry is not null)
            {
                queueLine = entry.Lines.FirstOrDefault(l => l.Id == input.QueueLineId);
                if (queueLine is null)
                {
                    return Error.Rule("queue.line_mismatch", $"Choose which prescription line {item.Name} is issued for.");
                }

                // A line signed over a blocking safety alert goes to the ward only once a pharmacist has acknowledged it.
                if (queueLine.NeedsOverrideAcknowledgement)
                {
                    return queueLine.OverrideRefusal();
                }

                var prescribedItem = queueLine.DrugItemId is { } prescribedId ? items.GetValueOrDefault(prescribedId) : null;
                var asPrescribed = PharmacyLookups.Prescribed(queueLine, prescribedItem);
                var handedOver = PharmacyLookups.HandedOver(item);
                var substitution = SubstitutionPolicy.Evaluate(new SubstitutionCheck(
                    queueLine.DrugItemId, queueLine.GenericName ?? prescribedItem?.GenericName, queueLine.Strength ?? prescribedItem?.Strength, asPrescribed,
                    item.Id, item.GenericName, item.Strength, handedOver, input.SubstitutionReason, input.PrescriberConsent, input.FormOverrideReason,
                    queueLine.Id));
                if (substitution.IsFailure)
                {
                    return PharmacyLookups.Prefixed(substitution.Error!, queueLine.DrugName);
                }

                if (substitution.Value.FormOverrideReason is not null)
                {
                    formOverride = (substitution.Value, asPrescribed, handedOver);
                }
            }
            else if (indentLine is not null && prescribed?.LineSuppliedBy(item.Id) is { } supplied)
            {
                // The indent supplies its prescription's line of this drug, held as that line is.
                if (supplied.NeedsOverrideAcknowledgement)
                {
                    return supplied.OverrideRefusal();
                }

                queueLine = supplied;
            }

            planned.Add(new PlannedLine(Guid.CreateVersion7(), input, item, indentLine, queueLine, formOverride));
        }

        // A medicine with no prescription line behind it, not already on the ward chart, gets the allergy and interaction check.
        var safety = await UnprescribedSafetyAsync(patientId, planned, ct);
        if (safety.IsFailure)
        {
            return safety.Error!;
        }

        // How long each line's stock must last, and what goes out short-dated with the pharmacist's reason (review finding PH-3).
        var shelfLife = await ShelfLifeAsync(store.Value.Id, planned, entry is not null, request.ShortExpiryReason, ct);
        if (shelfLife.IsFailure)
        {
            return shelfLife.Error!;
        }

        // The stewardship checks and the issue are one transaction, and the checks read the requests they rely on FOR SHARE: a
        // rejection, a review that stops a course, or a withdrawal (a stopped order, a cancelled prescription, the end of the
        // stay) recorded as the vial is issued is either read here, and the issue refused, or recorded after it.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // Asked again under the stay's lock, before anything is moved or charged: a discharge or a cancellation saved
        // meanwhile is read here, and one that follows waits for this issue.
        if (await StayAsync(patientId, admissionId, store.Value.FacilityId, locked: true, ct) is { IsFailure: true } endedStay)
        {
            return endedStay.Error!;
        }

        // A restricted antibiotic goes out for its first doses only while it waits for stewardship approval.
        var prescriptionLines = planned.Where(p => p.QueueLine is not null).Select(p => p.QueueLine!.PrescriptionLineId).ToList();
        if (await stewardship.IssueRefusalAsync(prescriptionLines, ct) is { } refusal)
        {
            return Error.Rule("ams.approval_required", refusal);
        }

        // And on the patient, the stay and the antibiotic, whatever the issue is against (an indent with no order, a direct issue): a
        // restricted antibiotic goes to the ward only with an approved request for it, or a pending one inside its first 24 hours,
        // from a prescription line or a ward order of this admission; never once rejected.
        if (await stewardship.WardIssueRefusalAsync(
                store.Value.FacilityId, patientId, admissionId, [.. planned.Select(p => new WardIssueItem(p.Item.Id, p.Item.Name, p.Item.GenericName))], ct) is { } wardRefusal)
        {
            return Error.Rule("ams.approval_required", wardRefusal);
        }

        var confirmed = SchedulePolicy.CheckControlledConfirmation(
            planned.Select(p => new SaleCandidate(p.Item.Name, p.Item.Schedule, p.Item.IsControlled || p.QueueLine?.IsControlledDrug == true)).ToList(),
            request.ConfirmControlledDrugs);
        if (confirmed.IsFailure)
        {
            return confirmed.Error!;
        }

        var services = await ServiceItemsAsync(ct);
        if (services.IsFailure)
        {
            return services.Error!;
        }

        var patient = await PharmacyLookups.PatientAsync(db, patientId, ct);
        if (patient is null)
        {
            return Error.NotFound(nameof(Patient), patientId);
        }

        var now = time.GetUtcNow();

        // From the day the pharmacy sells under its own GSTIN, the issue is its tax invoice to the patient, which the IP bill
        // collects for it, numbered with its other tax invoices; before then it is part of the hospital's care, as it always was.
        var seller = await PharmacyGstRegistrations.SellerOnAsync(settings, store.Value.FacilityId, HospitalClock.ToLocalDate(now), ct);
        var issue = new IpIssue
        {
            FacilityId = store.Value.FacilityId,
            Number = await numbers.NextAsync(PharmacyNumberSeries.WardIssueOf(seller), store.Value.FacilityId, ct),
            StoreId = store.Value.Id,
            PatientId = patientId,
            AdmissionId = admissionId,
            VisitId = visitId,
            WardIndentId = indent?.Id,
            QueueEntryId = entry?.Id,
            PrescriptionId = prescriptionId,
            IssuedAt = now,
            IssuedByUserId = currentUser.UserId,
        };
        var reference = new StockReference(PharmacyStockReferences.IpIssue, issue.Id, issue.Number);
        var issued = await stock.IssueAsync(
            new StockIssueRequest(store.Value.Id, StockMovementType.Dispense, reference, shelfLife.Value.Demands, KeepExpiryOrder: true), ct);
        if (issued.IsFailure)
        {
            return issued.Error!;
        }

        foreach (var p in planned)
        {
            foreach (var moved in issued.Value.Movements.Where(m => m.LineId == p.Key))
            {
                // A scheduled medicine is charged to the stay no more than its NPPA ceiling allows, as at the counter.
                if (p.Item.CeilingRefusal(moved.BatchNumber, moved.Mrp) is { } aboveCeiling)
                {
                    return aboveCeiling;
                }

                var unitPrice = PriceOf(p.Item, moved.Mrp);
                issue.Lines.Add(new IpIssueLine
                {
                    IpIssueId = issue.Id,
                    ItemId = p.Item.Id,
                    ItemName = p.Item.Name,
                    ItemType = p.Item.Type,
                    Schedule = p.Item.Schedule,
                    IsControlled = p.Item.IsControlled,
                    BatchId = moved.BatchId,
                    BatchNumber = moved.BatchNumber,
                    ExpiryDate = moved.ExpiryDate,
                    Quantity = moved.Quantity,
                    UnitMrp = moved.Mrp,
                    UnitPrice = unitPrice,
                    Amount = Money.Round(moved.Quantity * unitPrice),
                    HsnCode = p.Item.HsnCode,

                    // GST in force on the day of issue (the item master), as at the counter.
                    GstRate = p.Item.GstRate,
                    WardIndentLineId = p.IndentLine?.Id,
                    QueueLineId = p.QueueLine?.Id,
                    PrescriptionLineId = p.QueueLine?.PrescriptionLineId,
                    ShortExpiryReason = shelfLife.Value.ShortDated(p.Key, moved.ExpiryDate),
                });
            }

            var recorded = p.IndentLine is not null ? indent!.RecordIssued(p.IndentLine.Id, p.Input.Quantity, now)
                : p.QueueLine is not null ? entry!.RecordDispensed(p.QueueLine.Id, p.Input.Quantity, now)
                : Result.Success();
            if (recorded.IsFailure)
            {
                return recorded.Error!;
            }

            // What the indent brought for its prescription's line is counted there: the IP queue does not offer it again.
            if (p.IndentLine is not null && p.QueueLine is not null)
            {
                var counted = prescribed!.RecordSupplied(p.QueueLine.Id, p.Input.Quantity, now);
                if (counted.IsFailure)
                {
                    return counted.Error!;
                }
            }
        }

        issue.TotalAmount = issue.Lines.Sum(l => l.Amount);
        issue.IssueUnder(seller);
        issue.MarkIssued();
        db.Add(issue);
        if (issue.Lines.Where(l => l.ShortExpiryReason is not null).ToList() is { Count: > 0 } shortDated)
        {
            var sent = string.Join("; ", shortDated.Select(l =>
                $"{l.ItemName} × {StockErrors.Format(l.Quantity)}, batch {l.BatchNumber} expiring {DocumentFormat.Date(l.ExpiryDate)}"));
            var summary = $"Issue {issue.Number} sent to the ward short-dated: {sent}. Nothing in stock lasted the days it supplies. Reason: {shelfLife.Value.Reason}";
            audit.Add(new AuditEntry(AuditCategories.Data, "pharmacy.ip_issue_short_dated", summary.Length <= 1000 ? summary : summary[..999] + "…")
            {
                PatientId = patientId,
                EntityType = nameof(IpIssue),
                EntityId = issue.Id.ToString(),
                Severity = AuditSeverity.Warning,
                Details = new { issue.Number, reason = shelfLife.Value.Reason, lines = shortDated.Select(l => new { l.ItemName, l.BatchNumber, l.ExpiryDate, l.Quantity }) },
            });
        }
        if (safety.Value is { } clearance && PharmacyLookups.SafetyAudit(patientId, nameof(IpIssue), issue.Id, $"Issue {issue.Number}", clearance) is { } safetyAudit)
        {
            audit.Add(safetyAudit);
        }

        foreach (var p in planned.Where(p => p.FormOverride is not null && p.QueueLine is not null))
        {
            var (outcome, asPrescribed, handedOver) = p.FormOverride!.Value;
            audit.Add(PharmacyLookups.FormOverrideAudit(patientId, nameof(IpIssue), issue.Id, issue.Number, p.QueueLine!, p.Item, asPrescribed, handedOver, outcome,
                p.Input.SubstitutionReason?.Trim(), p.Input.PrescriberConsent));
        }

        foreach (var line in issue.Lines)
        {
            // A device's brand, maker, batch and MRP print beneath its line (NPPA); a medicine's batch and expiry stay in its name.
            var device = DeviceOf(items[line.ItemId], line);
            var charge = await charges.PostAsync(new ChargeRequest
            {
                PatientId = patientId,
                VisitId = visitId,
                AdmissionId = admissionId,
                ServiceItemId = services.Value[ServiceCodeFor(line.ItemType)],
                Quantity = line.Quantity,
                UnitPriceOverride = line.UnitPrice,
                Description = device is null ? MedicineBillText(line.ItemName, line.BatchNumber, line.ExpiryDate) : line.ItemName,
                SourceModule = ChargeModule,
                SourceReference = line.Id.ToString(),
                ServiceDate = now,
                Device = device,
                SupplierGstin = issue.SellerGstin,
            }, ct);
            if (charge.IsFailure)
            {
                return PharmacyLookups.Prefixed(charge.Error!, $"Charging {line.ItemName} to the IP account failed");
            }

            line.ChargeId = charge.Value;
        }

        var supplying = planned.Any(p => p.IndentLine is not null && p.QueueLine is not null);
        var prescription = entry ?? (supplying ? prescribed : null);
        var prescriber = prescription is null
            ? null
            : await db.Set<Practitioner>().AsNoTracking().Where(p => p.Id == prescription.PractitionerId).Select(p => new { p.DisplayName, p.RegistrationNumber }).FirstOrDefaultAsync(ct);
        register.Record(issue.FacilityId, issued.Value.Movements, StockMovementType.Dispense, inward: false, reference,
            PharmacyLookups.Party(patient, null, prescriber?.DisplayName, prescriber?.RegistrationNumber, prescription?.PrescriptionNumber), items, now);

        var saved = await stock.SaveAsync(ct);
        if (saved.IsFailure)
        {
            return saved.Error!;
        }

        await transaction.CommitAsync(ct);
        if (indent is not null)
        {
            await realtime.WardIndentChangedAsync(indent.FacilityId, indent.Id, indent.Status, ct);
        }

        if (entry is not null)
        {
            await realtime.QueueChangedAsync(entry.FacilityId, entry.Id, entry.Status, ct);
        }

        if (supplying)
        {
            await realtime.QueueChangedAsync(prescribed!.FacilityId, prescribed.Id, prescribed.Status, ct);
        }

        return new IpIssueCreated(issue.Id, issue.Number, issue.TotalAmount);
    }

    /// <summary>
    /// What an issue asks of the stock, line by line, and the lines that may go out short-dated:
    /// <see cref="ShortDated"/> gives the reason for a batch that does not last to the date its line must last to.
    /// </summary>
    private sealed record ShelfLifePlan(IReadOnlyList<StockDemand> Demands, IReadOnlyDictionary<Guid, DateOnly> MustLastTo, string? Reason)
    {
        public string? ShortDated(Guid line, DateOnly? expiry) =>
            Reason is not null && expiry is { } date && MustLastTo.TryGetValue(line, out var lastTo) && date < lastTo ? Reason : null;
    }

    /// <summary>
    /// How long each line's stock must last (<see cref="WardShelfLifeDays"/>) and what the issue asks of the stock. When what
    /// lasts covers a drug, a batch named that does not last is refused, naming the date it must last to. When it does not,
    /// and batches in date today make up the rest, the issue is refused naming them and that date unless the pharmacist gives
    /// a reason: then what lasts goes first, and the rest comes from those batches, earliest expiry first.
    /// </summary>
    private async Task<Result<ShelfLifePlan>> ShelfLifeAsync(
        Guid storeId, IReadOnlyList<PlannedLine> planned, bool fromQueue, string? shortExpiryReason, CancellationToken ct)
    {
        var today = time.Today();
        var reason = string.IsNullOrWhiteSpace(shortExpiryReason) ? null : shortExpiryReason.Trim();
        var issuedFor = planned.Where(p => p.QueueLine is not null).GroupBy(p => p.QueueLine!.Id).ToDictionary(g => g.Key, g => g.Sum(p => p.Input.Quantity));
        int DaysFor(PlannedLine p) => fromQueue && p.QueueLine is { } line
            ? WardShelfLifeDays(line.DurationDays, line.RequestedQuantity, issuedFor[line.Id])
            : WardMinShelfLifeDays;

        var demands = new List<StockDemand>();
        var mustLastTo = new Dictionary<Guid, DateOnly>();
        var refusals = new List<string>();
        var tooMuch = new List<string>();
        foreach (var group in planned.GroupBy(p => (p.Item.Id, Days: DaysFor(p))))
        {
            var (itemId, days) = group.Key;
            var name = group.First().Item.Name;
            var lastTo = today.AddDays(days);
            var requested = group.Sum(p => p.Input.Quantity);
            var plan = await stock.PlanAsync(storeId, itemId, requested, new AllocationOptions(AllowPartial: true, MinimumShelfLifeDays: days), ct);
            var lasting = plan.IsSuccess ? plan.Value.Allocated : 0m;
            var batches = await stock.GetBatchesAsync(storeId, itemId, includeEmpty: false, ct);
            if (lasting >= requested)
            {
                foreach (var p in group.Where(p => p.Input.BatchId is not null))
                {
                    if (batches.FirstOrDefault(b => b.BatchId == p.Input.BatchId) is { ExpiryDate: { } expiry } named && expiry < lastTo)
                    {
                        return Error.Rule("stock.batch_short_expiry",
                            $"{name}: batch {named.BatchNumber} expires on {DocumentFormat.Date(expiry)}, and this issue must last to {DocumentFormat.Date(lastTo)}. Pick a batch that lasts.");
                    }
                }

                demands.AddRange(group.Select(p => new StockDemand(itemId, p.Input.Quantity, p.Input.BatchId, p.Key, days, p.Input.LaterBatchReason)));
                continue;
            }

            var shortDated = batches
                .Where(b => !b.IsExpired && !b.IsBlocked && !b.IsRecalled && b.ColdChainHold is null && b.Available > 0 && b.ExpiryDate is { } expiry && expiry < lastTo)
                .ToList();
            if (shortDated.Count == 0)
            {
                // Simply not enough: the stock refuses it, as any shortage.
                demands.AddRange(group.Select(p => new StockDemand(itemId, p.Input.Quantity, p.Input.BatchId, p.Key, days, p.Input.LaterBatchReason)));
                continue;
            }

            if (reason is null)
            {
                refusals.Add(ShortDatedWords(name, days, lastTo, lasting, shortDated));
                continue;
            }

            // Short-dated stock goes out only for the doses due before it expires. An issue against the prescription in the
            // queue supplies days of its course, so more than those doses is refused, saying how much may go now. An indent,
            // daily or STAT, and a direct issue supply the doses due now, a first or loading dose too, which a daily average
            // would cut short: they go out with the reason, and the pharmacist is asked for those doses only.
            var course = fromQueue ? group.Select(p => p.QueueLine).FirstOrDefault(q => q is { DurationDays: > 0, RequestedQuantity: > 0 }) : null;
            var lastsThrough = shortDated.Max(b => b.ExpiryDate!.Value);
            var fromLasting = Math.Min(lasting, requested);
            if (course is not null
                && ShortDatedAllowance(course.DurationDays, course.RequestedQuantity, today, lastsThrough) is { } allowance
                && requested - fromLasting > allowance)
            {
                tooMuch.Add($"{name}: what is in date today lasts to {DocumentFormat.Date(lastsThrough)}, enough for {StockErrors.Format(allowance)} of the course's doses. Send at most {StockErrors.Format(fromLasting + allowance)} now, and the rest when stock that lasts comes in.");
                continue;
            }

            // Batches named first, and what they take of the lasting stock is not shared out again: the lines left to FEFO
            // get what lasts after them, then what is in date today.
            var lastingLeft = lasting;
            foreach (var p in group)
            {
                mustLastTo[p.Key] = lastTo;
                if (p.Input.BatchId is { } batchId)
                {
                    var expiry = batches.FirstOrDefault(b => b.BatchId == batchId)?.ExpiryDate;
                    var lasts = expiry is null || expiry >= lastTo;
                    if (lasts)
                    {
                        lastingLeft = Math.Max(lastingLeft - p.Input.Quantity, 0m);
                    }

                    demands.Add(new StockDemand(itemId, p.Input.Quantity, batchId, p.Key, lasts ? days : 0, p.Input.LaterBatchReason));
                }
            }

            foreach (var p in group.Where(p => p.Input.BatchId is null))
            {
                var lastingPart = Math.Min(lastingLeft, p.Input.Quantity);
                lastingLeft -= lastingPart;
                if (lastingPart > 0)
                {
                    demands.Add(new StockDemand(itemId, lastingPart, null, p.Key, days));
                }

                if (p.Input.Quantity > lastingPart)
                {
                    demands.Add(new StockDemand(itemId, p.Input.Quantity - lastingPart, null, p.Key, 0));
                }
            }
        }

        if (refusals.Count > 0)
        {
            return Error.Rule("ip_issue.short_expiry",
                $"{string.Join(" ", refusals)} Issue only the doses due before it expires, and give the reason: the ward slip shows its expiry.");
        }

        if (tooMuch.Count > 0)
        {
            return Error.Rule("ip_issue.short_expiry_exceeds", string.Join(" ", tooMuch));
        }

        return new ShelfLifePlan(demands, mustLastTo, reason);
    }

    /// <summary>"Ceftriaxone 1 g: nothing in stock lasts to 04 Dec 2026, the 1 day this issue supplies. In date today: batch C12, expiring 03 Dec 2026 (10 left)."</summary>
    private static string ShortDatedWords(string name, int days, DateOnly lastTo, decimal lasting, IReadOnlyList<BatchStock> shortDated)
    {
        var what = lasting > 0 ? $"only {StockErrors.Format(lasting)} in stock lasts" : "nothing in stock lasts";
        var batches = string.Join(", ", shortDated.OrderBy(b => b.ExpiryDate).Select(b =>
            $"batch {b.BatchNumber}, expiring {DocumentFormat.Date(b.ExpiryDate)} ({StockErrors.Format(b.Available)} left)"));
        return $"{name}: {what} to {DocumentFormat.Date(lastTo)}, the {days} day{(days == 1 ? string.Empty : "s")} this issue supplies. In date today: {batches}.";
    }

    // ------------------------------------------------------------------ ward returns

    /// <summary>A ward return of the issue waiting for a second pharmacist, for every reader of the issue.</summary>
    public Task<IReadOnlyList<PendingApproval>> PendingReturnsAsync(Guid issueId, CancellationToken ct) =>
        PendingApprovals.ForAsync(db, nameof(IpIssue), issueId, [WardReturnKind], currentUser.UserId, time.GetUtcNow(), ct);

    /// <summary>
    /// A ward return. Restocked, it is made at once, as before; a line not restocked (opened, damaged or expired) is a
    /// write-off, and the return waits for a second pharmacist (<see cref="WardReturnApprovedAsync"/>): nothing is credited
    /// or written off until then.
    /// </summary>
    public async Task<Result<WardReturnOutcome>> ReturnAsync(Guid issueId, WardReturnRequest request, CancellationToken ct)
    {
        var issue = await db.Set<IpIssue>().Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == issueId, ct);
        if (issue is null)
        {
            return Error.NotFound(nameof(IpIssue), issueId);
        }

        var access = await guard.EnsureCanOpenAsync(issue.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        // Asked before anything is counted, and again under the stay's lock before anything moves.
        if (await ReturnRefusalAsync(issue, locked: false, ct) is { } left)
        {
            return left;
        }

        var services = await ServiceItemsAsync(ct);
        if (services.IsFailure)
        {
            return services.Error!;
        }

        var plan = issue.PlanReturn(request.Lines.Select(l => new ReturnInput(l.IpIssueLineId, l.Quantity, l.Restock)).ToList(), time.Today());
        if (plan.IsFailure)
        {
            return plan.Error!;
        }

        var reason = request.Reason.Trim();
        if (plan.Value.WritesOff)
        {
            var asked = await AskWardReturnAsync(issue, plan.Value, reason, ct);
            return asked.IsFailure ? asked.Error! : new WardReturnOutcome(null, asked.Value);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await ReturnRefusalAsync(issue, locked: true, ct) is { } gone)
        {
            return gone;
        }

        var made = await MakeWardReturnAsync(issue, plan.Value, reason, services.Value, null, ct);
        if (made.IsFailure)
        {
            return made.Error!;
        }

        var saved = await stock.SaveAsync(ct);
        if (saved.IsFailure)
        {
            return saved.Error!;
        }

        await transaction.CommitAsync(ct);
        return new WardReturnOutcome(made.Value, null);
    }

    /// <summary>
    /// Makes a ward return a second pharmacist approved, in the approval's transaction (the approval saves): only over the
    /// issue as it was asked for, only if it would still be credited and written off exactly as approved, and never once the
    /// patient has left, also when they died, left against advice or absconded while it waited.
    /// </summary>
    internal async Task<Result<string>> WardReturnApprovedAsync(ApprovalRequest approval, CancellationToken ct)
    {
        var asked = ApprovalPayload.Read<WardReturnPayload>(approval.Payload);
        var issue = await db.Set<IpIssue>().Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == asked.IpIssueId, ct);
        if (issue is null)
        {
            return Error.NotFound(nameof(IpIssue), asked.IpIssueId);
        }

        // The approving pharmacist opens the patient's record to decide: one who may not is refused, and the request waits.
        var access = await guard.EnsureCanOpenAsync(issue.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        if (await ReturnRefusalAsync(issue, locked: true, ct) is { } gone)
        {
            return gone;
        }

        if (issue.Version != approval.SubjectVersion)
        {
            return IssueChanged(issue);
        }

        var services = await ServiceItemsAsync(ct);
        if (services.IsFailure)
        {
            return services.Error!;
        }

        var plan = issue.PlanReturn(asked.Lines, time.Today());
        if (plan.IsFailure)
        {
            return Error.Rule("approval.stale", $"The return from the ward of issue {issue.Number} can no longer be made, so nothing was changed: {plan.Error!.Message}");
        }

        if (plan.Value.Credit != asked.Credit || !plan.Value.Lines.Select(l => new ReturnInput(l.Line.Id, l.Quantity, l.Restock)).SequenceEqual(asked.Lines))
        {
            return IssueChanged(issue);
        }

        var made = await MakeWardReturnAsync(issue, plan.Value, asked.Reason, services.Value, approval, ct);
        if (made.IsFailure)
        {
            return made.Error!;
        }

        var writtenOff = plan.Value.Lines.Where(l => !l.Restock).Select(l => $"{l.Line.ItemName} × {StockErrors.Format(l.Quantity)}");
        var outcome = $"Ward return {made.Value.Number}: ₹{Money.FormatInr(made.Value.CreditAmount)} credited to the IP account; written off: {string.Join(", ", writtenOff)}";
        audit.Add(new AuditEntry(AuditCategories.Data, "pharmacy.ward_return_written_off",
            Fit($"{outcome}. Asked for by {approval.RequestedByName}, approved by {CheckerName()}: {asked.Reason}", 1000))
        {
            PatientId = issue.PatientId,
            EntityType = nameof(IpIssue),
            EntityId = issue.Id.ToString(),
            Severity = AuditSeverity.Warning,
            Details = new { issue.Number, wardReturn = made.Value.Number, approval = approval.Id, requestedBy = approval.RequestedBy, approvedBy = currentUser.UserId },
        });
        return outcome;
    }

    /// <summary>
    /// Asks a second pharmacist to approve a ward return with lines not restocked, telling them what is written off, whether a
    /// controlled or high-alert drug is among them, and what the patient is credited.
    /// </summary>
    private async Task<Result<ApprovalRequestDto>> AskWardReturnAsync(IpIssue issue, WardReturnPlan plan, string reason, CancellationToken ct)
    {
        var patient = await PharmacyLookups.PatientAsync(db, issue.PatientId, ct);
        var itemIds = plan.Lines.Select(l => l.Line.ItemId).ToList();
        var highAlert = await db.Set<Item>().AsNoTracking().Where(i => itemIds.Contains(i.Id) && i.IsHighAlert).Select(i => i.Id).ToListAsync(ct);
        var flagged = plan.Lines.Where(l => !l.Restock && (Item.NeedsRegister(l.Line.Schedule, l.Line.IsControlled) || highAlert.Contains(l.Line.ItemId))).ToList();

        // Kept and read by whoever decides it: a restricted patient is named by the initials.
        var party = patient is null ? "Unknown patient" : await PharmacyPrivacy.PartyAsync(guard, patient, ct);
        List<ApprovalDetail> details =
        [
            new("Issue", $"{issue.Number}, issued {DocumentFormat.DateTime(issue.IssuedAt)}"),
            new("Patient", party),
            new("Items returned", string.Join("; ", plan.Lines.Select(l =>
                $"{l.Line.ItemName} × {StockErrors.Format(l.Quantity)} (batch {l.Line.BatchNumber}), {(l.Restock ? "back on the shelf" : l.Expired ? "not restocked (expired): written off" : "not restocked: written off")}"))),
            new("Credited to the IP account", DocumentFormat.Money(plan.Credit)),
        ];
        if (flagged.Count > 0)
        {
            details.Add(new("Controlled or high-alert", string.Join("; ", flagged.Select(l =>
                Item.NeedsRegister(l.Line.Schedule, l.Line.IsControlled)
                    ? $"{l.Line.ItemName}: entered in the controlled-drug register as returned from the ward and written off, naming you"
                    : $"{l.Line.ItemName} (high-alert): written off in the stock ledger, naming you"))));
        }

        var notRestocked = plan.Lines.Count(l => !l.Restock);
        var summary = $"Ward return on issue {issue.Number} ({party}): {notRestocked} line{(notRestocked == 1 ? string.Empty : "s")} not restocked (written off), ₹{Money.FormatInr(plan.Credit)} credited";
        var payload = new WardReturnPayload(issue.Id, plan.Lines.Select(l => new ReturnInput(l.Line.Id, l.Quantity, l.Restock)).ToList(), reason, plan.Credit);
        return await approvals.RequestAsync(WardReturnKind, new ApprovalSubject(nameof(IpIssue), issue.Id, issue.Version, issue.FacilityId, issue.PatientId), payload,
            Fit(summary, 300), details, reason, ct);
    }

    /// <summary>
    /// Makes the ward return worked out in <paramref name="plan"/>, in the caller's transaction: restocked lines go back into
    /// their batch; a line not restocked comes back and goes out again as a write-off, so the ledger and, for a controlled
    /// drug, the register show what came back from the ward and what was destroyed; and the patient is credited.
    /// </summary>
    private async Task<Result<WardReturnCreated>> MakeWardReturnAsync(
        IpIssue issue, WardReturnPlan plan, string reason, Dictionary<string, Guid> services, ApprovalRequest? approval, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var wardReturn = new WardReturn
        {
            FacilityId = issue.FacilityId,
            Number = await numbers.NextAsync(PharmacyNumberSeries.WardReturn, issue.FacilityId, ct),
            IpIssueId = issue.Id,
            PatientId = issue.PatientId,
            AdmissionId = issue.AdmissionId,
            ReturnedAt = now,
            Reason = reason,
        };
        var approved = approval is null ? string.Empty : $"; asked for by {approval.RequestedByName}, approved by {CheckerName()}";
        var reference = new StockReference(PharmacyStockReferences.WardReturn, wardReturn.Id, wardReturn.Number, Fit($"Ward return against {issue.Number}{approved}", 300));
        var writeOff = reference with { Remarks = Fit($"Returned from the ward against {issue.Number}, not restocked: {reason}{approved}", 300) };
        var restocked = new List<StockMovement>();
        var cameBack = new List<StockMovement>();
        var writtenOff = new List<(StockMovement Movement, StockMovementType Type)>();
        var returnedItems = await InventoryQueries.ItemSummariesAsync(db, issue.Lines.Select(l => l.ItemId), ct);
        foreach (var planned in plan.Lines)
        {
            var line = planned.Line;
            var wholeLine = line.ReturnedQuantity == 0 && planned.Quantity == line.Quantity;
            var credit = issue.ReturnLine(line.Id, planned.Quantity, now);
            if (credit.IsFailure)
            {
                return credit.Error!;
            }

            var moved = await stock.ReturnToBatchAsync(line.BatchId, planned.Quantity, StockMovementType.Return, planned.Restock ? reference : writeOff, null, ct);
            if (moved.IsFailure)
            {
                return moved.Error!;
            }

            if (planned.Restock)
            {
                restocked.Add(moved.Value);
            }
            else
            {
                cameBack.Add(moved.Value);
                var type = planned.Expired ? StockMovementType.ExpiryWriteOff : StockMovementType.Adjustment;
                var destroyed = await stock.AdjustBatchAsync(line.BatchId, -planned.Quantity, type, writeOff, ct);
                if (destroyed.IsFailure)
                {
                    return destroyed.Error!;
                }

                writtenOff.Add((destroyed.Value, type));
            }

            var returnLine = new WardReturnLine
            {
                WardReturnId = wardReturn.Id,
                IpIssueLineId = line.Id,
                ItemId = line.ItemId,
                ItemName = line.ItemName,
                BatchId = line.BatchId,
                BatchNumber = line.BatchNumber,
                Quantity = planned.Quantity,
                CreditAmount = credit.Value,
                Restocked = planned.Restock,
                ChargeReversal = ChargeReversal.Credited,
            };

            // An untouched line is simply cancelled on the bill; if billing refuses (already billed) or only part
            // comes back, a negative-quantity credit line keeps the IP account right.
            if (wholeLine && (await charges.CancelAsync(ChargeModule, line.Id.ToString(), wardReturn.Reason, ct)).IsSuccess)
            {
                returnLine.ChargeReversal = ChargeReversal.Cancelled;
            }
            else
            {
                // A device's credit line carries its details, as its charge did; a medicine's names its batch and expiry.
                var device = returnedItems.TryGetValue(line.ItemId, out var item) ? ReturnedDeviceOf(item, line) : null;
                var credited = await charges.PostAsync(new ChargeRequest
                {
                    PatientId = issue.PatientId,
                    VisitId = issue.VisitId,
                    AdmissionId = issue.AdmissionId,
                    ServiceItemId = services[ServiceCodeFor(line.ItemType)],
                    Quantity = -planned.Quantity,
                    UnitPriceOverride = line.UnitPrice,
                    Description = device is null ? MedicineBillText(line.ItemName, line.BatchNumber, line.ExpiryDate, "Returned: ") : $"Returned: {line.ItemName}",
                    SourceModule = ChargeReturnModule,
                    SourceReference = returnLine.Id.ToString(),
                    ReturnOf = new ChargeSource(ChargeModule, line.Id.ToString()),
                    ServiceDate = now,
                    Device = device,
                    SupplierGstin = issue.SellerGstin,
                }, ct);
                if (credited.IsFailure)
                {
                    return PharmacyLookups.Prefixed(credited.Error!, $"Crediting {line.ItemName} to the IP account failed");
                }
            }

            wardReturn.Lines.Add(returnLine);
            wardReturn.CreditAmount += credit.Value;
        }

        // A return of the pharmacy's own invoice is its credit note, under the same GSTIN.
        wardReturn.CreditUnder(issue, HospitalClock.ToLocalDate(now));
        db.Add(wardReturn);
        if (restocked.Concat(cameBack).Concat(writtenOff.Select(w => w.Movement)).Any(m => m.RequiresRegister))
        {
            var items = await InventoryQueries.ItemSummariesAsync(db, issue.Lines.Select(l => l.ItemId), ct);
            var party = PharmacyLookups.Party(await PharmacyLookups.PatientAsync(db, issue.PatientId, ct), null, null, null, null);
            register.Record(issue.FacilityId, restocked, StockMovementType.Return, inward: true, reference, party, items, now);
            register.Record(issue.FacilityId, cameBack, StockMovementType.Return, inward: true, writeOff, party, items, now);
            foreach (var group in writtenOff.GroupBy(w => w.Type))
            {
                register.Record(issue.FacilityId, group.Select(w => w.Movement), group.Key, inward: false, writeOff, party, items, now);
            }
        }

        return new WardReturnCreated(wardReturn.Id, wardReturn.Number, wardReturn.CreditAmount);
    }

    /// <summary>
    /// The stay <paramref name="admissionId"/> as Inpatient's directory has it, or why it takes no indent or issue for
    /// <paramref name="patientId"/> in <paramref name="facilityId"/> (<see cref="InpatientStays.Refusal"/>).
    /// <paramref name="locked"/> asks it under the stay's lock, in the caller's transaction, held to its commit.
    /// </summary>
    private async Task<Result<StaySummary>> StayAsync(Guid patientId, Guid admissionId, Guid facilityId, bool locked, CancellationToken ct)
    {
        if (locked)
        {
            await EncounterLocks.LockAsync(db, [admissionId], ct);
        }

        var stay = await admissions.FindAsync(admissionId, ct);
        return InpatientStays.Refusal(stay, patientId, facilityId) is { } refusal ? refusal : stay!;
    }

    /// <summary>
    /// Why the ward can return nothing of <paramref name="issue"/>: the patient has left. The hospital takes no returns after
    /// the discharge (Nana Hospitals, 22 Dec 2026), and a planned discharge waits for the returns under way
    /// (<see cref="MedicineReturnDischargeHolds"/>). Asked when the return is asked for, and again when it is approved.
    /// </summary>
    private async Task<Error?> ReturnRefusalAsync(IpIssue issue, bool locked, CancellationToken ct)
    {
        if (locked)
        {
            await EncounterLocks.LockAsync(db, [issue.AdmissionId], ct);
        }

        return InpatientStays.ReturnRefusal(await admissions.FindAsync(issue.AdmissionId, ct));
    }

    private static Error IssueChanged(IpIssue issue) => Error.Rule("approval.stale",
        $"Issue {issue.Number} changed after this was asked for (another return was taken), so nothing was changed. Ask again, against the issue as it is now.");

    private string CheckerName() => currentUser.DisplayName ?? currentUser.UserName ?? "Unknown user";

    private static string Fit(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";

    /// <summary>The catalogue services pharmacy lines are billed under (seeded by <c>PharmacySeeder</c>).</summary>
    private async Task<Result<Dictionary<string, Guid>>> ServiceItemsAsync(CancellationToken ct)
    {
        string[] codes = [MedicinesServiceCode, ConsumablesServiceCode, ImplantsServiceCode];
        var services = await db.Set<ServiceItem>().AsNoTracking()
            .Where(s => codes.Contains(s.Code) && s.IsActive)
            .ToDictionaryAsync(s => s.Code, s => s.Id, ct);
        return services.Count == codes.Length
            ? services
            : Error.Rule("pharmacy.service_items_missing", "The pharmacy billing services (PHARM-MED, PHARM-CONS, PHARM-IMPL) are missing or inactive.");
    }
}

/// <summary>The ward return asked for, exactly as it will be made: its lines (each restocked or written off), why, and the credit.</summary>
public sealed record WardReturnPayload(Guid IpIssueId, IReadOnlyList<ReturnInput> Lines, string Reason, decimal Credit);

/// <summary>A ward return made at once (<see cref="Created"/>: everything restocked), or asked for (<see cref="Asked"/>).</summary>
public sealed record WardReturnOutcome(WardReturnCreated? Created, ApprovalRequestDto? Asked);

/// <summary>
/// A ward return with a line not restocked: a write-off, and for a controlled drug an entry in the register. One
/// pharmacist asks and another who issues to the wards approves (the framework refuses the one who asked), as a second
/// pharmacist witnesses what is destroyed.
/// </summary>
internal sealed class WardReturnApproval(InpatientPharmacyService ip) : IApprovalAction
{
    public string Kind => InpatientPharmacyService.WardReturnKind;

    public string Title => "Ward return not restocked";

    public string ApprovePermission => PharmacyPermissions.IpIssue;

    public Task<Result<string>> ApplyAsync(ApprovalRequest request, CancellationToken ct) => ip.WardReturnApprovedAsync(request, ct);
}
