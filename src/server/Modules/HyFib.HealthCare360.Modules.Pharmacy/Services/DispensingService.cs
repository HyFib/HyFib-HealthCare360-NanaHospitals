using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Downtime;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Queue;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Sales;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Services;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.Pharmacy.Services;

/// <summary>Patient details printed on invoices and registers.</summary>
internal sealed record PatientSnapshot(Guid Id, string Name, string Uhid, string? Phone, Address Address);

/// <summary>Look-ups shared by the pharmacy services.</summary>
internal static class PharmacyLookups
{
    /// <summary>Dispensing happens only from active pharmacy stores of the signed-in facility.</summary>
    public static async Task<Result<Store>> PharmacyStoreAsync(HospitalDbContext db, Guid storeId, CancellationToken ct)
    {
        var store = await db.Set<Store>().AsNoTracking().FirstOrDefaultAsync(s => s.Id == storeId, ct);
        if (store is null || !store.IsActive)
        {
            return Error.Field("storeId", "Choose an active pharmacy store of this facility.");
        }

        return store.Type == StoreType.Pharmacy ? store : Error.Rule("pharmacy.not_pharmacy_store", $"{store.Name} is not a pharmacy store.");
    }

    public static Task<PatientSnapshot?> PatientAsync(HospitalDbContext db, Guid patientId, CancellationToken ct) =>
        db.Set<Patient>().AsNoTracking()
            .Where(p => p.Id == patientId)
            .Select(p => new PatientSnapshot(p.Id, p.FullName, p.Uhid, p.Phone, p.Address))
            .FirstOrDefaultAsync(ct);

    public static RegisterParty Party(PatientSnapshot? patient, string? customerName, string? prescriber, string? registration, string? prescriptionNumber) =>
        new(patient?.Id, patient?.Name ?? customerName, patient?.Uhid, patient?.Address.ToString(), prescriber, registration, prescriptionNumber);

    public static PharmacySaleItem SaleItem(Guid saleId, ItemSummary item, StockMovement moved, decimal discountPercent, bool interState = false)
    {
        var line = new PharmacySaleItem
        {
            PharmacySaleId = saleId,
            ItemId = item.Id,
            ItemName = item.Name,
            GenericName = item.GenericName,
            HsnCode = item.HsnCode,
            Schedule = item.Schedule,
            IsControlled = item.IsControlled,
            BatchId = moved.BatchId,
            BatchNumber = moved.BatchNumber,
            ExpiryDate = moved.ExpiryDate,
            Quantity = moved.Quantity,
            UnitMrp = moved.Mrp,
            UnitCost = moved.UnitCost,

            // GST in force on the day of sale (the item master), not the rate on the purchase invoice.
            GstRate = item.GstRate,
        };
        line.Price(discountPercent, interState);
        return line;
    }

    public static Error Prefixed(Error error, string subject) => error with { Message = $"{subject}: {error.Message}" };

    /// <summary>
    /// The dosage form and release a prescription line asks for: the line's (its form, name, generic name and strength, such
    /// as "500 mg SR"), and its item's of the drug master.
    /// </summary>
    public static MedicinePresentation Prescribed(PharmacyQueueLine line, ItemSummary? item) =>
        MedicinePresentation.Of(line.DosageForm ?? item?.DosageForm, line.DrugName, line.GenericName, line.Strength, item?.DosageForm, item?.Name, item?.BrandName,
            item?.GenericName, item?.Strength);

    /// <summary>The dosage form and release of an item of the drug master handed over: its form, names, generic name and strength.</summary>
    public static MedicinePresentation HandedOver(ItemSummary item) =>
        MedicinePresentation.Of(item.DosageForm, item.Name, item.BrandName, item.GenericName, item.Strength);

    /// <summary>
    /// The hand-over's audit entry for what the allergy and interaction check found, or null when it found nothing. Over a
    /// blocking finding, with the pharmacist's clinical reason: audited at Critical as a prescriber's override is
    /// (<c>pharmacy.safety_override</c>), with the reason, what was overridden and the warnings shown. With warnings only, which
    /// need no reason: that they were shown (<c>pharmacy.safety_warnings_shown</c>, Warning), with each of them.
    /// </summary>
    public static AuditEntry? SafetyAudit(Guid? patientId, string entityType, Guid entityId, string subject, SafetyClearance clearance)
    {
        var warnings = clearance.Warnings;
        if (clearance.IsOverride)
        {
            return new AuditEntry(AuditCategories.Clinical, "pharmacy.safety_override", Fit($"{subject}, over the allergy and interaction check: {clearance.OverrideReason}"))
            {
                PatientId = patientId,
                EntityType = entityType,
                EntityId = entityId.ToString(),
                Severity = AuditSeverity.Critical,
                Details = new
                {
                    OverrideReason = clearance.OverrideReason,
                    Overridden = clearance.Safety.Alerts.Where(a => a.IsBlocking).ToList(),
                    WarningsShown = warnings,
                    Alerts = clearance.Safety.Alerts,
                },
            };
        }

        return warnings.Count == 0
            ? null
            : new AuditEntry(AuditCategories.Clinical, "pharmacy.safety_warnings_shown",
                Fit($"{subject}, with the allergy and interaction check's warnings shown: {string.Join(" ", warnings.Select(w => w.Message))}"))
            {
                PatientId = patientId,
                EntityType = entityType,
                EntityId = entityId.ToString(),
                Severity = AuditSeverity.Warning,
                Details = new { WarningsShown = warnings },
            };
    }

    /// <summary>
    /// What the pharmacy dispensed to a registered patient in the last <see cref="DispensingSafety.RecentDays"/> days, at every
    /// facility (they take it all): OP dispensings, refills and counter sales, not cancelled, the lines not wholly returned,
    /// each item once; but what went out for <paramref name="exceptPrescriptionId"/>, the prescription being handed over again.
    /// </summary>
    public static async Task<IReadOnlyList<MedicineDispensed>> DispensedLatelyAsync(
        HospitalDbContext db, Guid patientId, Guid? exceptPrescriptionId, DateTimeOffset now, CancellationToken ct)
    {
        var since = now.AddDays(-DispensingSafety.RecentDays);
        var lines = await (
                from sale in db.Set<PharmacySale>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                where sale.PatientId == patientId && sale.Status != SaleStatus.Cancelled && sale.SoldAt >= since
                      && (exceptPrescriptionId == null || sale.PrescriptionId == null || sale.PrescriptionId != exceptPrescriptionId)
                from item in sale.Items
                select new RecentSaleLine(item.Id, item.ItemId, item.ItemName, item.GenericName, sale.InvoiceNumber, sale.SoldAt, item.Quantity, item.ReturnedQuantity,
                    sale.PrescriptionId))
            .ToListAsync(ct);

        // Only medicines are checked: a consumable bought twice is not duplicate therapy.
        var types = await InventoryQueries.ItemSummariesAsync(db, lines.Select(l => l.ItemId).Distinct().ToList(), ct);
        return DispensingSafety.Lately(lines.Where(l => types.TryGetValue(l.ItemId, out var item) && item.Type == ItemType.Drug));
    }

    /// <summary>
    /// A substitute of another dosage form or release than the one prescribed, handed over with the pharmacist's clinical
    /// reason: audited at Critical, with the prescription line, both medicines as they are presented, and the reason.
    /// </summary>
    public static AuditEntry FormOverrideAudit(
        Guid patientId, string entityType, Guid entityId, string documentNumber, PharmacyQueueLine line, ItemSummary item, MedicinePresentation prescribed,
        MedicinePresentation handedOver, SubstitutionOutcome outcome, string? substitutionReason, bool prescriberConsent) =>
        new(AuditCategories.Clinical, "pharmacy.form_override",
            Fit($"{documentNumber}: {item.Name} ({handedOver.Words}) given for {line.DrugName} ({prescribed.Words}): {outcome.FormOverrideReason}"))
        {
            PatientId = patientId,
            EntityType = entityType,
            EntityId = entityId.ToString(),
            Severity = AuditSeverity.Critical,
            Details = new
            {
                QueueLineId = line.Id,
                line.PrescriptionLineId,
                PrescribedItemId = line.DrugItemId,
                Prescribed = prescribed.Words,
                DispensedItemId = item.Id,
                Dispensed = handedOver.Words,
                OverrideReason = outcome.FormOverrideReason,
                SubstitutionReason = substitutionReason,
                PrescriberConsent = prescriberConsent,
            },
        };

    private static string Fit(string text) => text.Length <= 1000 ? text : text[..999] + "…";
}

/// <summary>
/// OP dispensing (PH-01) and counter sales (PH-02). Batches are allocated FEFO through the SupplyChain
/// <see cref="StockService"/> — never expired, and for prescriptions never expiring before the course (up to 30
/// days) ends — substitutions must be generic equivalents of the dosage form and release prescribed with the prescriber's
/// consent, Schedule H/H1/X rules are enforced, controlled medicines are confirmed and written to the register, and the
/// pharmacy's own GST invoice is raised with the payment split. A refill, an e-prescription dispensed more than a day after
/// it was signed, and a counter sale get the allergy and interaction check of an e-prescription (<see cref="DispensingSafety"/>),
/// with what the pharmacy dispensed to the patient lately among their current medicines; what it finds can be asked for
/// before the hand-over, and is carried in its response. Everything commits in one transaction.
/// </summary>
public sealed class DispensingService(
    HospitalDbContext db,
    INumberSeries numbers,
    StockService stock,
    ControlledDrugRegisterService register,
    PharmacyRealtime realtime,
    PatientAccessGuard guard,
    ISettingsService settings,
    IAntimicrobialStewardship stewardship,
    CashLimit cashLimit,
    IEInvoiceQueue einvoices,
    ICounterTerminal terminal,
    DowntimeNumberService downtimeNumbers,
    BackEntryService backEntry,
    IAuditLogger audit,
    ICurrentUser currentUser,
    TimeProvider time,
    IDispensingSafetyCheck safetyCheck)
{
    public const string MaxDiscountSetting = "pharmacy.discount.max_percent";
    public const decimal DefaultMaxDiscountPercent = 10m;

    /// <summary>The most days a batch of a dispensing entered from paper is asked to last: its course, up to a month.</summary>
    private const int PaperMaxShelfLifeDays = 30;

    private sealed record PlannedLine(
        Guid Key, PharmacyQueueLine Line, DispenseLineRequest Request, ItemSummary Item, SubstitutionOutcome Substitution, MedicinePresentation Prescribed,
        MedicinePresentation HandedOver)
    {
        public bool IsSubstitution => Substitution.IsSubstitution;
    }

    public async Task<Result<PharmacySaleCreated>> DispenseAsync(Guid entryId, DispenseRequest request, CancellationToken ct)
    {
        var entry = await db.Set<PharmacyQueueEntry>().Include(e => e.Lines).FirstOrDefaultAsync(e => e.Id == entryId, ct);
        if (entry is null)
        {
            return Error.NotFound(nameof(PharmacyQueueEntry), entryId);
        }

        if (entry.IsInpatient)
        {
            return Error.Rule("pharmacy.inpatient_prescription", "In-patient prescriptions are issued to the ward from the IP pharmacy.");
        }

        if (!entry.IsOpen)
        {
            return Error.Rule("queue.closed", $"Prescription {entry.PrescriptionNumber} is {entry.Status}.");
        }

        var access = await guard.EnsureCanOpenAsync(entry.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        var store = await PharmacyLookups.PharmacyStoreAsync(db, request.StoreId, ct);
        if (store.IsFailure)
        {
            return store.Error!;
        }

        // The victim of a sexual offence or an acid attack is treated free of cost (BNSS 2023, s.397): the medicines of a
        // visit the MLC register marks are given, at nothing, and no payment is taken.
        var free = await FreeTreatmentAsync(db, entry.VisitId, ct);
        if (free is not null && request.Payments.Count > 0)
        {
            return Error.Rule("pharmacy.free_treatment", $"These medicines are free of cost by law ({free}), so take no payment.");
        }

        var discount = free is null ? await CheckDiscountAsync(store.Value.FacilityId, request.DiscountPercent, ct) : Result.Success();
        if (discount.IsFailure)
        {
            return discount.Error!;
        }

        var discountPercent = free is null ? request.DiscountPercent : 100m;
        var itemIds = request.Lines.Select(l => l.ItemId).Concat(entry.Lines.Where(l => l.DrugItemId != null).Select(l => l.DrugItemId!.Value));
        var items = await InventoryQueries.ItemSummariesAsync(db, itemIds, ct);
        var planned = new List<PlannedLine>();
        foreach (var input in request.Lines)
        {
            var line = entry.Lines.FirstOrDefault(l => l.Id == input.QueueLineId);
            if (line is null)
            {
                return Error.NotFound(nameof(PharmacyQueueLine), input.QueueLineId);
            }

            // A line signed over a blocking safety alert is dispensed only once a pharmacist has acknowledged it.
            if (line.NeedsOverrideAcknowledgement)
            {
                return line.OverrideRefusal();
            }

            if (!items.TryGetValue(input.ItemId, out var item))
            {
                return Error.Field("lines", "One of the items is unknown.");
            }

            var prescribed = line.DrugItemId is { } prescribedId ? items.GetValueOrDefault(prescribedId) : null;
            var asPrescribed = PharmacyLookups.Prescribed(line, prescribed);
            var handedOver = PharmacyLookups.HandedOver(item);
            var substitution = SubstitutionPolicy.Evaluate(new SubstitutionCheck(
                line.DrugItemId, line.GenericName ?? prescribed?.GenericName, line.Strength ?? prescribed?.Strength, asPrescribed,
                item.Id, item.GenericName, item.Strength, handedOver, input.SubstitutionReason, input.PrescriberConsent, input.FormOverrideReason, line.Id));
            if (substitution.IsFailure)
            {
                return PharmacyLookups.Prefixed(substitution.Error!, line.DrugName);
            }

            planned.Add(new PlannedLine(Guid.CreateVersion7(), line, input, item, substitution.Value, asPrescribed, handedOver));
        }

        // A restricted antibiotic goes out for its first doses only while it waits for stewardship approval.
        if (await stewardship.IssueRefusalAsync(planned.Select(p => p.Line.PrescriptionLineId).ToList(), ct) is { } refusal)
        {
            return Error.Rule("ams.approval_required", refusal);
        }

        // The allergy and interaction check: a refill again (it got it when it was queued), and an e-prescription dispensed more
        // than a day after it was signed, whose prescriber's overrides at signing count as acknowledged. An allergy recorded or a
        // medicine started since stops it unless the pharmacist gives the clinical reason for going ahead; warnings go ahead,
        // carried in the response and recorded as shown.
        SafetyClearance? clearance = null;
        if (await CheckEntryAsync(entry, planned.Select(p => (p.Line, p.Item)), request.Paper?.At ?? time.GetUtcNow(), ct) is { } safety)
        {
            var cleared = DispensingSafety.Clear(safety, request.SafetyOverrideReason);
            if (cleared.IsFailure)
            {
                return cleared.Error!;
            }

            clearance = cleared.Value;
        }

        var candidates = planned.Select(p => new SaleCandidate(p.Item.Name, p.Item.Schedule, p.Item.IsControlled || p.Line.IsControlledDrug)).ToList();
        var confirmed = SchedulePolicy.CheckControlledConfirmation(candidates, request.ConfirmControlledDrugs);
        if (confirmed.IsFailure)
        {
            return confirmed.Error!;
        }

        var patient = await PharmacyLookups.PatientAsync(db, entry.PatientId, ct);
        if (patient is null)
        {
            return Error.NotFound(nameof(Patient), entry.PatientId);
        }

        var prescriber = await db.Set<Practitioner>().AsNoTracking()
            .Where(p => p.Id == entry.PractitionerId)
            .Select(p => new { p.DisplayName, p.RegistrationNumber })
            .FirstOrDefaultAsync(ct);

        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var cash = await cashLimit.CheckAsync(store.Value.FacilityId, entry.PatientId, PharmacyCashReceipts.CashIn(request.Payments), "invoice", _ => Task.FromResult(0m), ct);
        if (cash.IsFailure)
        {
            return cash.Error!;
        }

        var sale = new PharmacySale
        {
            FacilityId = store.Value.FacilityId,
            Type = SaleType.Prescription,
            StoreId = store.Value.Id,
            PatientId = entry.PatientId,
            CustomerName = patient.Name,
            CustomerPhone = patient.Phone,
            QueueEntryId = entry.Id,
            PrescriptionId = entry.PrescriptionId,

            // The visit's pharmacy bill (SRS OPW-05): a refill is dispensed outside the visit it came from.
            VisitId = entry.IsVisitPrescription ? entry.VisitId : null,
            PrescriptionNumber = entry.PrescriptionNumber,
            PractitionerId = entry.PractitionerId,
            PrescriberName = prescriber?.DisplayName,
            PrescriberRegistrationNumber = prescriber?.RegistrationNumber,
            SoldAt = now,
            SoldByUserId = currentUser.UserId,
            CounsellingNotes = request.CounsellingNotes?.Trim(),
            DiscountPercent = free is null ? request.DiscountPercent : 0m,
            FreeTreatmentReason = free,
        };
        var numbered = await NumberAsync(sale, request.Paper, entry.PatientId, now, ct);
        if (numbered.IsFailure)
        {
            return numbered.Error!;
        }

        // The prescription says how long the medicine is taken; the pharmacist does where it does not.
        var stockLines = planned.Select(p => (p.Item, Line: new CounterStockLine(
            p.Key, p.Request.Quantity, p.Request.BatchId, p.Line.DurationDays > 0 ? p.Line.DurationDays : p.Request.CourseDays, p.Request.ShortExpiryReason,
            Math.Min(p.Line.DurationDays, PaperMaxShelfLifeDays)))).ToList();
        var shelfLife = await CounterShelfLifeAsync(sale, stockLines, ct);
        if (shelfLife.IsFailure)
        {
            return shelfLife.Error!;
        }

        var reference = new StockReference(PharmacyStockReferences.Dispense, sale.Id, sale.InvoiceNumber, sale.RegisterRemark);
        var issued = await stock.IssueAsync(
            new StockIssueRequest(store.Value.Id, StockMovementType.Dispense, reference,
                planned.Select(p => new StockDemand(
                    p.Item.Id, p.Request.Quantity, p.Request.BatchId, p.Key, shelfLife.Value[p.Key], p.Request.LaterBatchReason)).ToList(),
                KeepExpiryOrder: true),
            ct);
        if (issued.IsFailure)
        {
            return issued.Error!;
        }

        foreach (var p in planned)
        {
            foreach (var moved in issued.Value.Movements.Where(m => m.LineId == p.Key))
            {
                // A scheduled medicine is never sold above its NPPA ceiling (DPCO 2013), whatever the batch says.
                if (p.Item.CeilingRefusal(moved.BatchNumber, moved.Mrp) is { } aboveCeiling)
                {
                    return aboveCeiling;
                }

                var saleItem = PharmacyLookups.SaleItem(sale.Id, p.Item, moved, discountPercent);
                saleItem.QueueLineId = p.Line.Id;
                saleItem.PrescriptionLineId = p.Line.PrescriptionLineId;
                saleItem.IsSubstitution = p.IsSubstitution;
                saleItem.PrescribedDrugName = p.IsSubstitution ? p.Line.DrugName : null;
                saleItem.SubstitutionReason = p.IsSubstitution ? p.Request.SubstitutionReason?.Trim() : null;
                saleItem.PrescriberConsent = p.IsSubstitution && p.Request.PrescriberConsent;
                sale.Items.Add(saleItem);
            }

            var recorded = entry.RecordDispensed(p.Line.Id, p.Request.Quantity, now);
            if (recorded.IsFailure)
            {
                return recorded.Error!;
            }
        }

        var completed = sale.Complete(request.Payments, creditAllowed: true, sale.SoldAt, currentUser.UserId);
        if (completed.IsFailure)
        {
            return completed.Error!;
        }

        var terminalPaid = await PharmacyTerminalPayments.UseAsync(terminal, sale, sale.Payments, ct);
        if (terminalPaid.IsFailure)
        {
            return terminalPaid.Error!;
        }

        // The visit's journey hears of its pharmacy bill settled and, once nothing of the visit waits here, of its pharmacy
        // step resolved (SRS OPW-05, OPW-06).
        sale.SettleForVisit(await PayerCoversAsync(sale.VisitId, ct), currentUser.UserId, now);
        await PharmacyJourneySource.ResolveVisitAsync(db, entry, currentUser.UserId, now, ct);
        sale.MarkDispensed(null);
        db.Add(sale);
        if (clearance is not null
            && PharmacyLookups.SafetyAudit(entry.PatientId, nameof(PharmacySale), sale.Id,
                $"{(entry.RefillOfEntryId is null ? "Prescription" : "Refill")} {entry.PrescriptionNumber} dispensed on {sale.InvoiceNumber}", clearance) is { } checkedAudit)
        {
            audit.Add(checkedAudit);
        }

        AuditShortDated(sale, issued.Value.Movements, stockLines);
        foreach (var p in planned.Where(p => p.Substitution.FormOverrideReason is not null))
        {
            audit.Add(PharmacyLookups.FormOverrideAudit(entry.PatientId, nameof(PharmacySale), sale.Id, sale.InvoiceNumber, p.Line, p.Item, p.Prescribed,
                p.HandedOver, p.Substitution, p.Request.SubstitutionReason?.Trim(), p.Request.PrescriberConsent));
        }

        // The register is dated as the stock moved, at the ledger row's time stamped under the item's lock, with the balance
        // after that movement: a sale entered from paper keeps the paper's time in its remark, not in the line's date, or the
        // running balance would be out of order.
        register.Record(sale.FacilityId, issued.Value.Movements, StockMovementType.Dispense, inward: false, reference,
            PharmacyLookups.Party(patient, null, sale.PrescriberName, sale.PrescriberRegistrationNumber, sale.PrescriptionNumber), items, now);

        var saved = await stock.SaveAsync(ct);
        if (saved.IsFailure)
        {
            return saved.Error!;
        }

        await transaction.CommitAsync(ct);
        await realtime.QueueChangedAsync(entry.FacilityId, entry.Id, entry.Status, ct);
        return Created(sale, clearance);
    }

    /// <summary>
    /// The allergy and interaction check a dispensing of the entry gets for the products chosen, before anything is handed
    /// over, so the screen shows what it finds (<see cref="DispensingSafetyCheckResponse"/>): not checked for an entry the
    /// dispensing does not check now (an e-prescription within a day of its signing, an in-patient prescription), the day measured
    /// to the time on the paper when it is entered from paper, as the dispensing measures it. Nothing is saved; the dispensing checks again.
    /// </summary>
    public async Task<Result<DispensingSafetyCheckResponse>> CheckDispensingAsync(Guid entryId, DispensingSafetyCheckRequest request, CancellationToken ct)
    {
        var entry = await db.Set<PharmacyQueueEntry>().AsNoTracking().Include(e => e.Lines).FirstOrDefaultAsync(e => e.Id == entryId, ct);
        if (entry is null)
        {
            return Error.NotFound(nameof(PharmacyQueueEntry), entryId);
        }

        var access = await guard.EnsureCanOpenAsync(entry.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        var items = await InventoryQueries.ItemSummariesAsync(db, request.Lines.Select(l => l.ItemId), ct);
        var handedOver = new List<(PharmacyQueueLine Line, ItemSummary Item)>();
        foreach (var chosen in request.Lines)
        {
            var line = entry.Lines.FirstOrDefault(l => l.Id == chosen.QueueLineId);
            if (line is null)
            {
                return Error.NotFound(nameof(PharmacyQueueLine), chosen.QueueLineId);
            }

            if (!items.TryGetValue(chosen.ItemId, out var item))
            {
                return Error.Field("lines", "One of the items is unknown.");
            }

            handedOver.Add((line, item));
        }

        return DispensingSafetyCheckResponse.Of(await CheckEntryAsync(entry, handedOver, request.PaperAt ?? time.GetUtcNow(), ct));
    }

    /// <summary>
    /// The check of a dispensing of <paramref name="entry"/> at <paramref name="at"/>, or null when it gets none
    /// (<see cref="DispensingSafety.ChecksAtDispensing"/>): the items handed over, by their prescription lines, against the
    /// patient's allergies, current medicines and what the pharmacy dispensed to them lately, but the prescription itself.
    /// </summary>
    private async Task<MedicationSafetyResult?> CheckEntryAsync(
        PharmacyQueueEntry entry, IEnumerable<(PharmacyQueueLine Line, ItemSummary Item)> handedOver, DateTimeOffset at, CancellationToken ct)
    {
        if (!DispensingSafety.ChecksAtDispensing(entry, at))
        {
            return null;
        }

        var dispensed = await PharmacyLookups.DispensedLatelyAsync(db, entry.PatientId, entry.PrescriptionId, time.GetUtcNow(), ct);
        return await safetyCheck.CheckAsync(
            new DispensingSafetyRequest(entry.PatientId, DispensingSafety.HandedOver(handedOver), entry.PrescriptionId, dispensed,
                DispensingSafety.SigningOverridesAcknowledged(entry)),
            ct);
    }

    /// <summary>
    /// Counter sale (PH-02): OTC medicines freely; Schedule H/H1/X only against an outside prescription (and H1/X
    /// only with the buyer's identity for the register). Credit is available to registered patients only.
    /// </summary>
    public async Task<Result<PharmacySaleCreated>> SellOverCounterAsync(CounterSaleRequest request, CancellationToken ct)
    {
        var store = await PharmacyLookups.PharmacyStoreAsync(db, request.StoreId, ct);
        if (store.IsFailure)
        {
            return store.Error!;
        }

        var discount = await CheckDiscountAsync(store.Value.FacilityId, request.DiscountPercent, ct);
        if (discount.IsFailure)
        {
            return discount.Error!;
        }

        // A prescription is presented after it is written: a date after today is a slip in the entry, not a prescription.
        if (request.Prescription?.PrescriptionDate is { } written && written > HospitalClock.Today(time))
        {
            return Error.Field("prescription.prescriptionDate", "The prescription's date can't be after today.");
        }

        PatientSnapshot? patient = null;
        if (request.PatientId is { } patientId)
        {
            var access = await guard.EnsureCanOpenAsync(patientId, ct);
            if (access.IsFailure)
            {
                return access.Error!;
            }

            patient = await PharmacyLookups.PatientAsync(db, patientId, ct);
            if (patient is null)
            {
                return Error.NotFound(nameof(Patient), patientId);
            }
        }

        var items = await InventoryQueries.ItemSummariesAsync(db, request.Lines.Select(l => l.ItemId), ct);
        if (request.Lines.Any(l => !items.ContainsKey(l.ItemId)))
        {
            return Error.Field("lines", "One of the items is unknown.");
        }

        var candidates = request.Lines.Select(l => items[l.ItemId]).Select(i => new SaleCandidate(i.Name, i.Schedule, i.IsControlled)).ToList();
        var customerName = patient?.Name ?? request.CustomerName?.Trim();
        var allowed = SchedulePolicy.CheckCounterSale(candidates, request.Prescription is not null, !string.IsNullOrWhiteSpace(customerName));
        if (allowed.IsFailure)
        {
            return allowed.Error!;
        }

        var confirmed = SchedulePolicy.CheckControlledConfirmation(candidates, request.ConfirmControlledDrugs);
        if (confirmed.IsFailure)
        {
            return confirmed.Error!;
        }

        // The allergy and interaction check of an e-prescription: for a registered patient against their allergies, their current
        // medicines (what the pharmacy dispensed to them lately among them) and the other lines of the sale; for a walk-in
        // customer, of whom nothing is on record, line against line. A blocking finding stops the sale unless the pharmacist gives
        // the clinical reason for going ahead; warnings go ahead, carried in the response and recorded as shown.
        var safety = await CheckCounterSaleAsync(patient?.Id, request.Lines.Select(l => items[l.ItemId]), ct);
        var clearance = DispensingSafety.Clear(safety, request.SafetyOverrideReason);
        if (clearance.IsFailure)
        {
            return clearance.Error!;
        }

        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var cash = await cashLimit.CheckAsync(store.Value.FacilityId, patient?.Id, PharmacyCashReceipts.CashIn(request.Payments), "invoice", _ => Task.FromResult(0m), ct);
        if (cash.IsFailure)
        {
            return cash.Error!;
        }

        var sale = new PharmacySale
        {
            FacilityId = store.Value.FacilityId,
            Type = SaleType.Counter,
            StoreId = store.Value.Id,
            PatientId = patient?.Id,
            CustomerName = customerName,
            CustomerPhone = patient?.Phone ?? Phone.Normalize(request.CustomerPhone),
            PrescriptionNumber = request.Prescription?.Reference?.Trim(),
            PrescriberName = request.Prescription?.PrescriberName.Trim(),
            PrescriberRegistrationNumber = request.Prescription?.PrescriberRegistrationNumber?.Trim(),
            PrescriptionDate = request.Prescription?.PrescriptionDate,
            SoldAt = now,
            SoldByUserId = currentUser.UserId,
            DiscountPercent = request.DiscountPercent,
        };
        var numbered = await NumberAsync(sale, request.Paper, patient?.Id, now, ct);
        if (numbered.IsFailure)
        {
            return numbered.Error!;
        }

        if (request.Buyer is { } buyer)
        {
            // The seller's state: the pharmacy's own GSTIN's once it sells under it, else the hospital's.
            var sellerGstin = sale.SellerGstin
                ?? await db.Set<Facility>().Where(f => f.Id == sale.FacilityId).Select(f => f.Gstin).FirstOrDefaultAsync(ct);
            if (Gstin.StateCode(sellerGstin) is not { } facilityState)
            {
                return Error.Rule("gst.facility_gstin", "Enter the hospital's GSTIN under Hospital setup before raising a B2B invoice.");
            }

            sale.SetSupply(Gstin.Normalize(buyer.Gstin), buyer.LegalName.Trim(), facilityState, buyer.DeliveryState,
                string.IsNullOrWhiteSpace(buyer.Address) ? null : buyer.Address.Trim());
        }

        var demands = request.Lines.Select(l => (Key: Guid.CreateVersion7(), Request: l)).ToList();
        var stockLines = demands.Select(d => (items[d.Request.ItemId], Line: new CounterStockLine(
            d.Key, d.Request.Quantity, d.Request.BatchId, d.Request.CourseDays, d.Request.ShortExpiryReason))).ToList();
        var shelfLife = await CounterShelfLifeAsync(sale, stockLines, ct);
        if (shelfLife.IsFailure)
        {
            return shelfLife.Error!;
        }

        var reference = new StockReference(PharmacyStockReferences.CounterSale, sale.Id, sale.InvoiceNumber, sale.RegisterRemark);
        var issued = await stock.IssueAsync(
            new StockIssueRequest(store.Value.Id, StockMovementType.Sale, reference,
                demands.Select(d => new StockDemand(
                    d.Request.ItemId, d.Request.Quantity, d.Request.BatchId, d.Key, shelfLife.Value[d.Key], d.Request.LaterBatchReason)).ToList(),
                KeepExpiryOrder: true),
            ct);
        if (issued.IsFailure)
        {
            return issued.Error!;
        }

        foreach (var moved in issued.Value.Movements)
        {
            if (items[moved.ItemId].CeilingRefusal(moved.BatchNumber, moved.Mrp) is { } aboveCeiling)
            {
                return aboveCeiling;
            }

            sale.Items.Add(PharmacyLookups.SaleItem(sale.Id, items[moved.ItemId], moved, request.DiscountPercent, sale.IsInterState));
        }

        var completed = sale.Complete(request.Payments, creditAllowed: patient is not null, sale.SoldAt, currentUser.UserId);
        if (completed.IsFailure)
        {
            return completed.Error!;
        }

        var terminalPaid = await PharmacyTerminalPayments.UseAsync(terminal, sale, sale.Payments, ct);
        if (terminalPaid.IsFailure)
        {
            return terminalPaid.Error!;
        }

        sale.MarkDispensed(null);
        db.Add(sale);
        if (PharmacyLookups.SafetyAudit(patient?.Id, nameof(PharmacySale), sale.Id, $"Counter sale {sale.InvoiceNumber}", clearance.Value) is { } checkedAudit)
        {
            audit.Add(checkedAudit);
        }

        AuditShortDated(sale, issued.Value.Movements, stockLines);
        if (sale.BuyerGstin is not null)
        {
            // A sale to a buyer registered for GST is a B2B invoice: its IRN is asked for once the sale is saved (GST rule 48(4)).
            await einvoices.QueueAsync(PharmacyEInvoiceSource.Key, sale.Id, sale.FacilityId, HospitalClock.ToLocalDate(sale.SoldAt), ct);
        }

        // The register is dated as the stock moved, at the ledger row's time stamped under the item's lock, with the balance
        // after that movement: a sale entered from paper keeps the paper's time in its remark, not in the line's date, or the
        // running balance would be out of order.
        register.Record(sale.FacilityId, issued.Value.Movements, StockMovementType.Sale, inward: false, reference,
            PharmacyLookups.Party(patient, customerName, sale.PrescriberName, sale.PrescriberRegistrationNumber, sale.PrescriptionNumber), items, now);

        // A paper sale against an e-prescription that is waiting in the queue is that prescription's dispensing: it is closed
        // here, so it is not offered, and dispensed, a second time.
        var closedOnPaper = request.Paper is null ? null : await CloseOnPaperAsync(sale, patient?.Id, now, ct);

        var saved = await stock.SaveAsync(ct);
        if (saved.IsFailure)
        {
            return saved.Error!;
        }

        await transaction.CommitAsync(ct);
        if (closedOnPaper is { } closed)
        {
            await realtime.QueueChangedAsync(closed.FacilityId, closed.Id, closed.Status, ct);
        }

        return Created(sale, clearance.Value);
    }

    /// <summary>
    /// The days each line's batches must last (<see cref="ShortDatedSales"/>), by line: a batch expiring within 90 days is not
    /// sold at the counter, but with a reason when the store has nothing longer-dated and it lasts the course. The refusal
    /// says every item it holds for. A sale entered from paper is judged on the day written on it.
    /// </summary>
    private async Task<Result<IReadOnlyDictionary<Guid, int>>> CounterShelfLifeAsync(
        PharmacySale sale, IReadOnlyList<(ItemSummary Item, CounterStockLine Line)> lines, CancellationToken ct)
    {
        var today = HospitalClock.Today(time);
        var saleDay = HospitalClock.ToLocalDate(sale.SoldAt);
        var days = new Dictionary<Guid, int>();
        var refusals = new List<(string Item, string Message)>();
        foreach (var group in lines.GroupBy(l => l.Item.Id))
        {
            var item = group.First().Item;
            var wanted = group.Select(l => l.Line).ToList();
            var batches = (await stock.GetBatchesAsync(sale.StoreId, item.Id, includeEmpty: false, ct))
                .Where(b => !b.IsExpired && !b.IsBlocked && !b.IsRecalled && b.ColdChainHold is null && b.Available > 0)
                .Select(b => new SellableBatch(b.BatchId, b.BatchNumber, b.ExpiryDate, b.Available))
                .ToList();
            var itemDays = sale.IsBackEntered
                ? ShortDatedSales.CheckFromPaper(item.Name, wanted, batches, saleDay, today)
                : ShortDatedSales.Check(item.Name, wanted, batches, today);
            if (itemDays.IsFailure)
            {
                refusals.Add((item.Name, itemDays.Error!.Message));
                continue;
            }

            foreach (var (key, count) in itemDays.Value)
            {
                days[key] = count;
            }
        }

        return refusals.Count == 0
            ? days
            : Error.Rule(ShortDatedSales.RefusalCode, string.Join(" ", refusals.Select(r => r.Message))) with { Data = new { items = refusals.Select(r => r.Item) } };
    }

    /// <summary>Records what a sale handed over short-dated, with the pharmacist's reason; nothing when it handed over none.</summary>
    private void AuditShortDated(PharmacySale sale, IEnumerable<StockMovement> movements, IReadOnlyList<(ItemSummary Item, CounterStockLine Line)> lines)
    {
        var saleDay = HospitalClock.ToLocalDate(sale.SoldAt);
        var sold = movements.Where(m => ShortDatedSales.IsShortDated(m.ExpiryDate, saleDay))
            .Select(m => (Moved: m, lines.First(l => l.Line.Key == m.LineId).Line))
            .ToList();
        if (sold.Count == 0)
        {
            return;
        }

        var what = string.Join("; ", sold.Select(s =>
            $"{s.Moved.ItemName} × {StockErrors.Format(s.Moved.Quantity)}, batch {s.Moved.BatchNumber} expiring {DocumentFormat.Date(s.Moved.ExpiryDate)}"
            + $"{(s.Line.CourseDays is { } course ? $", for {course} day{(course == 1 ? string.Empty : "s")}" : string.Empty)}. Reason: {s.Line.Reason?.Trim()}"));
        var summary = $"{sale.InvoiceNumber} sold short-dated stock (within {ShortDatedSales.ShortDatedDays} days of expiry): {what}";
        audit.Add(new AuditEntry(AuditCategories.Data, "pharmacy.short_dated_sold", summary.Length <= 1000 ? summary : summary[..999] + "…")
        {
            PatientId = sale.PatientId,
            EntityType = nameof(PharmacySale),
            EntityId = sale.Id.ToString(),
            Severity = AuditSeverity.Warning,
            Details = new
            {
                sale.InvoiceNumber,
                lines = sold.Select(s => new { s.Moved.ItemName, s.Moved.BatchNumber, s.Moved.ExpiryDate, s.Moved.Quantity, s.Line.CourseDays, reason = s.Line.Reason?.Trim() }),
            },
        });
    }

    /// <summary>
    /// The allergy and interaction check a counter sale gets, before it is made, so the screen shows what it finds: for a
    /// registered patient against their allergies, current medicines and the pharmacy's dispensings of the last 30 days, and
    /// the medicines against each other; for a walk-in customer, line against line. Nothing is saved; the sale checks again.
    /// </summary>
    public async Task<Result<DispensingSafetyCheckResponse>> CheckCounterSaleAsync(CounterSaleSafetyCheckRequest request, CancellationToken ct)
    {
        if (request.PatientId is { } patientId)
        {
            var access = await guard.EnsureCanOpenAsync(patientId, ct);
            if (access.IsFailure)
            {
                return access.Error!;
            }

            if (!await db.Set<Patient>().AnyAsync(p => p.Id == patientId, ct))
            {
                return Error.NotFound(nameof(Patient), patientId);
            }
        }

        var items = await InventoryQueries.ItemSummariesAsync(db, request.ItemIds, ct);
        if (request.ItemIds.Any(id => !items.ContainsKey(id)))
        {
            return Error.Field("itemIds", "One of the items is unknown.");
        }

        return DispensingSafetyCheckResponse.Of(await CheckCounterSaleAsync(request.PatientId, request.ItemIds.Select(id => items[id]), ct));
    }

    private async Task<MedicationSafetyResult> CheckCounterSaleAsync(Guid? patientId, IEnumerable<ItemSummary> items, CancellationToken ct)
    {
        var dispensed = patientId is { } patient
            ? await PharmacyLookups.DispensedLatelyAsync(db, patient, exceptPrescriptionId: null, time.GetUtcNow(), ct)
            : [];
        return await safetyCheck.CheckAsync(new DispensingSafetyRequest(patientId, DispensingSafety.HandedOver(items), Dispensed: dispensed), ct);
    }

    /// <summary>
    /// The invoice's number: the next in the series (the pharmacy's own once it sells under its own GSTIN), or, for a sale written on paper during a downtime, the downtime number
    /// on the paper (claimed from its block, which checks it is issued for pharmacy sales to this facility, unused, and that
    /// the time on the paper is not before the block, in the series' period, in order, within the back-entry window and not
    /// in the future), with the sale dated at the time on the paper and marked as entered from paper.
    /// </summary>
    private async Task<Result> NumberAsync(PharmacySale sale, PaperNumber? paper, Guid? patientId, DateTimeOffset now, CancellationToken ct)
    {
        if (paper is null)
        {
            var seller = await IssueUnderAsync(sale, ct);
            sale.InvoiceNumber = await numbers.NextAsync(PharmacyNumberSeries.InvoiceOf(seller), sale.FacilityId, ct);
            return Result.Success();
        }

        var claimed = await downtimeNumbers.ClaimAsync(DowntimeNumberKind.PharmacySale, paper, nameof(PharmacySale), sale.Id, patientId, ct);
        if (claimed.IsFailure)
        {
            return claimed.Error!;
        }

        sale.InvoiceNumber = claimed.Value.Number;
        sale.EnterFromPaper(paper.At, now);
        await IssueUnderAsync(sale, ct);
        return Result.Success();
    }

    /// <summary>
    /// The GSTIN the invoice is issued under, by the day it is dated (for a paper sale, the day on the paper): the
    /// pharmacy's own once its registration applies, else the hospital's, as before.
    /// </summary>
    private async Task<PharmacySeller?> IssueUnderAsync(PharmacySale sale, CancellationToken ct)
    {
        var seller = await PharmacyGstRegistrations.SellerOnAsync(settings, sale.FacilityId, HospitalClock.ToLocalDate(sale.SoldAt), ct);
        sale.IssueUnder(seller);
        return seller;
    }

    /// <summary>Closes the open queue entry the paper sale names as its prescription (same patient, when the sale has one), if there is one.</summary>
    private async Task<PharmacyQueueEntry?> CloseOnPaperAsync(PharmacySale sale, Guid? patientId, DateTimeOffset now, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sale.PrescriptionNumber))
        {
            return null;
        }

        var number = sale.PrescriptionNumber.Trim().ToUpperInvariant();
        var entry = await db.Set<PharmacyQueueEntry>().Include(e => e.Lines)
            .FirstOrDefaultAsync(e => e.PrescriptionNumber == number && !e.IsInpatient
                && (e.Status == QueueEntryStatus.Pending || e.Status == QueueEntryStatus.PartiallyDispensed)
                && (patientId == null || e.PatientId == patientId), ct);
        if (entry is null || entry.MarkDispensedOnPaper(sale.InvoiceNumber, sale.SoldAt, null, now).IsFailure)
        {
            return null;
        }

        AuditPaper(entry, sale.InvoiceNumber, sale.SoldAt);
        return entry;
    }

    /// <summary>
    /// The prescription was dispensed on paper during a downtime (its sale is in the paper sale book, entered under its
    /// number or not yet): closes the queue entry as dispensed so it is not offered, or dispensed, again. With the invoice
    /// number, that must be a pharmacy sale entered from paper, for the same patient. Audited.
    /// </summary>
    public async Task<Result> MarkDispensedOnPaperAsync(Guid entryId, DispensedOnPaperRequest request, CancellationToken ct)
    {
        var entry = await db.Set<PharmacyQueueEntry>().Include(e => e.Lines).FirstOrDefaultAsync(e => e.Id == entryId, ct);
        if (entry is null)
        {
            return Error.NotFound(nameof(PharmacyQueueEntry), entryId);
        }

        if (entry.IsInpatient)
        {
            return Error.Rule("pharmacy.inpatient_prescription", "In-patient prescriptions are issued to the ward from the IP pharmacy.");
        }

        if (!entry.IsOpen)
        {
            return Error.Rule("queue.closed", $"Prescription {entry.PrescriptionNumber} is {entry.Status}.");
        }

        var access = await guard.EnsureCanOpenAsync(entry.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        string? invoice = null;
        if (!string.IsNullOrWhiteSpace(request.InvoiceNumber))
        {
            invoice = request.InvoiceNumber.Trim().ToUpperInvariant();
            var sale = await db.Set<PharmacySale>().AsNoTracking()
                .Where(s => s.InvoiceNumber == invoice)
                .Select(s => new { s.PatientId, s.EnteredFromPaperAt })
                .FirstOrDefaultAsync(ct);
            if (sale is null || sale.EnteredFromPaperAt is null)
            {
                return Error.Field("invoiceNumber", $"{invoice} is not a pharmacy sale entered from paper. Enter the paper sale first, under its number, or leave the number out and say where the paper is.");
            }

            if (sale.PatientId is { } buyer && buyer != entry.PatientId)
            {
                return Error.Field("invoiceNumber", $"{invoice} was sold to another patient, not the one this prescription is for.");
            }
        }

        var allowed = await backEntry.CheckAsync(BackEntryRecord.PharmacySale, request.At, consume: true, ct);
        if (allowed.IsFailure)
        {
            return allowed.Error!;
        }

        var now = time.GetUtcNow();
        var marked = entry.MarkDispensedOnPaper(invoice, request.At, request.Note, now);
        if (marked.IsFailure)
        {
            return marked;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await PharmacyJourneySource.ResolveVisitAsync(db, entry, currentUser.UserId, now, ct);
        AuditPaper(entry, invoice, request.At);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await realtime.QueueChangedAsync(entry.FacilityId, entry.Id, entry.Status, ct);
        return Result.Success();
    }

    private void AuditPaper(PharmacyQueueEntry entry, string? invoice, DateTimeOffset at) =>
        audit.Add(new AuditEntry(AuditCategories.Data, "pharmacy.dispensed_on_paper",
            $"Prescription {entry.PrescriptionNumber} was dispensed on paper during a downtime, at {NumberFormat.ToHospitalTime(at):d MMM yyyy HH:mm}{(invoice is null ? string.Empty : $", sale {invoice}")}: closed in the queue")
        {
            PatientId = entry.PatientId,
            EntityType = nameof(PharmacyQueueEntry),
            EntityId = entry.Id.ToString(),
            Severity = AuditSeverity.Warning,
            Details = new { entry.PrescriptionNumber, invoice, paperAt = at },
        });

    /// <summary>Discounts above the facility's limit (setting <c>pharmacy.discount.max_percent</c>, default 10%) are refused.</summary>
    /// <summary>Why a visit's medicines are free of cost by law (BNSS 2023, s.397); <c>null</c> when they are sold as usual.</summary>
    internal static async Task<string?> FreeTreatmentAsync(HospitalDbContext db, Guid? visitId, CancellationToken ct) =>
        visitId is { } id ? await db.Set<Visit>().Where(v => v.Id == id).Select(v => v.FreeTreatmentReason).FirstOrDefaultAsync(ct) : null;

    /// <summary>Whether the visit is on a payer verified at check-in (an insurer, a corporate or a government scheme), who may carry its credit.</summary>
    private async Task<bool> PayerCoversAsync(Guid? visitId, CancellationToken ct)
    {
        if (visitId is not { } id)
        {
            return false;
        }

        var payer = await db.Set<Visit>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(v => v.Id == id)
            .Select(v => new { v.PayerType, v.PayerId })
            .FirstOrDefaultAsync(ct);
        return payer is not null && PayerChoice.IsThirdParty(payer.PayerType) && payer.PayerId is not null;
    }

    private async Task<Result> CheckDiscountAsync(Guid facilityId, decimal percent, CancellationToken ct)
    {
        if (percent <= 0)
        {
            return Result.Success();
        }

        var limit = await settings.GetAsync<decimal?>(MaxDiscountSetting, facilityId, ct) ?? DefaultMaxDiscountPercent;
        return percent <= limit
            ? Result.Success()
            : Error.Rule("pharmacy.discount_limit", $"The pharmacy discount limit is {StockErrors.Format(limit)}%.");
    }

    /// <summary>The sale made, with what the allergy and interaction check found (warnings, and blocking findings gone ahead over).</summary>
    private static PharmacySaleCreated Created(PharmacySale sale, SafetyClearance? clearance) =>
        new(sale.Id, sale.InvoiceNumber, sale.NetAmount, sale.PaidAmount, sale.DueAmount, sale.Status, clearance?.Safety.Alerts ?? []);
}
