using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Services;

namespace HyFib.HealthCare360.Modules.Pharmacy.Domain;

/// <summary>
/// What the pharmacist decided over the dispensing safety check: nothing blocked it, or going ahead over a blocking finding
/// with the clinical reason. The warnings it found go ahead without a reason: they are shown before and after the hand-over,
/// carried in its response, and recorded as shown in its audit entry.
/// </summary>
public sealed record SafetyClearance(MedicationSafetyResult Safety, string? OverrideReason)
{
    /// <summary>Handed over over a blocking finding: audited at Critical, with the reason and what the check found.</summary>
    public bool IsOverride => OverrideReason is not null;

    /// <summary>
    /// The findings that did not stop the hand-over (a moderate interaction, duplicate therapy, a possible cross-sensitivity,
    /// a finding the prescriber overrode at signing): shown to the pharmacist, no reason asked.
    /// </summary>
    public IReadOnlyList<MedicationSafetyAlert> Warnings => [.. Safety.Alerts.Where(a => !a.IsBlocking)];
}

/// <summary>
/// The allergy and interaction check when the pharmacy hands over medicines, pure and unit-tested: a refill of an earlier
/// prescription, when it is queued and again when it is dispensed; an e-prescription dispensed more than a day
/// (<see cref="RecheckAfter"/>) after it was signed, the findings its prescriber overrode at signing for a line counting as
/// acknowledged; and a counter sale to a registered patient, or line against line to a walk-in customer
/// (<see cref="IDispensingSafetyCheck"/>, kept by Clinical). A registered patient's current medicines include what the pharmacy
/// dispensed to them in the last <see cref="RecentDays"/> days. A blocking finding (an allergy to the drug or its class, a major
/// interaction) refuses the hand-over unless the pharmacist gives the clinical reason for going ahead, at least
/// <see cref="SubstitutionPolicy.MinimumOverrideReason"/> characters, which is audited at Critical; warnings (a moderate
/// interaction, duplicate therapy, a possible cross-sensitivity) do not stop it, and are shown and recorded as shown.
/// </summary>
public static class DispensingSafety
{
    public const string BlockCode = "pharmacy.safety_block";

    /// <summary>How far back what the pharmacy dispensed to a patient counts as what they are taking (OP dispensings, refills, counter sales).</summary>
    public const int RecentDays = 30;

    /// <summary>An e-prescription dispensed later than this after it was signed is checked again at dispensing.</summary>
    public static readonly TimeSpan RecheckAfter = TimeSpan.FromHours(24);

    /// <summary>
    /// Whether dispensing <paramref name="entry"/> at <paramref name="at"/> (the hand-over: now, or the time on a paper sale)
    /// gets the check: a refill always; an out-patient e-prescription more than <see cref="RecheckAfter"/> after it was signed.
    /// </summary>
    public static bool ChecksAtDispensing(PharmacyQueueEntry entry, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return !entry.IsInpatient && (entry.RefillOfEntryId is not null || at - entry.SignedAt > RecheckAfter);
    }

    /// <summary>
    /// Whether the findings the prescriber overrode at signing count as acknowledged at dispensing: for an e-prescription
    /// dispensed late, yes; for a refill, checked as it would be signed today, no.
    /// </summary>
    public static bool SigningOverridesAcknowledged(PharmacyQueueEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.RefillOfEntryId is null;
    }

    /// <summary>
    /// Clears the hand-over: at once when nothing blocks it (a reason given is not needed, and not kept), over a blocking finding
    /// only with a reason of at least <see cref="SubstitutionPolicy.MinimumOverrideReason"/> characters.
    /// </summary>
    public static Result<SafetyClearance> Clear(MedicationSafetyResult safety, string? overrideReason)
    {
        ArgumentNullException.ThrowIfNull(safety);
        if (!safety.IsBlocked)
        {
            return new SafetyClearance(safety, null);
        }

        var reason = overrideReason?.Trim();
        if (string.IsNullOrEmpty(reason))
        {
            return Block(safety);
        }

        return reason.Length < SubstitutionPolicy.MinimumOverrideReason
            ? Error.Field("safetyOverrideReason", $"Give the clinical reason for going ahead (at least {SubstitutionPolicy.MinimumOverrideReason} characters).")
            : new SafetyClearance(safety, reason);
    }

    /// <summary>The refusal of a hand-over a blocking finding stops, with every finding for the screen to show, blocking ones first.</summary>
    public static Error Block(MedicationSafetyResult safety)
    {
        ArgumentNullException.ThrowIfNull(safety);
        return new Error(BlockCode,
            $"The allergy and interaction check found what stops this: {string.Join(" ", safety.Alerts.Where(a => a.IsBlocking).Select(a => a.Message))} "
            + "Give the patient another medicine, or the clinical reason for giving it anyway: the reason is recorded and reviewed.")
        {
            Data = safety.Alerts,
        };
    }

    /// <summary>The lines of a refill's prescription as the check reads them: each medicine as it was prescribed.</summary>
    public static IReadOnlyList<MedicineHandedOver> AsPrescribed(IEnumerable<PharmacyQueueLine> lines) =>
        [.. lines.DistinctBy(l => (l.DrugItemId, l.DrugName)).Select(l => new MedicineHandedOver(l.Id, l.DrugItemId, l.DrugName, l.GenericName, l.Strength, l.DosageForm))];

    /// <summary>
    /// The items handed over for the lines of a prescription as the check reads them: each line once (a medicine given from
    /// two batches is one medicine), named as the drug master names the item, with the line's generic name when the master
    /// has none, and known by its prescription line, so a finding the prescriber overrode for that line is known again.
    /// </summary>
    public static IReadOnlyList<MedicineHandedOver> HandedOver(IEnumerable<(PharmacyQueueLine Line, ItemSummary Item)> lines) =>
        [.. lines.Where(l => l.Item.Type == ItemType.Drug).DistinctBy(l => (l.Line.Id, l.Item.Id)).Select(l => Medicine(l.Line.PrescriptionLineId, l.Item, l.Line.GenericName))];

    /// <summary>
    /// The medicines among the items of a counter sale as the check reads them, each once, named as the drug master names them:
    /// consumables and the like are not checked.
    /// </summary>
    public static IReadOnlyList<MedicineHandedOver> HandedOver(IEnumerable<ItemSummary> items) =>
        [.. items.Where(i => i.Type == ItemType.Drug).DistinctBy(i => i.Id).Select(i => Medicine(i.Id, i, null))];

    private static MedicineHandedOver Medicine(Guid id, ItemSummary item, string? prescribedGeneric) =>
        new(id, item.Id, item.Name, string.IsNullOrWhiteSpace(item.GenericName) ? prescribedGeneric : item.GenericName, item.Strength, item.DosageForm);

    /// <summary>
    /// What the pharmacy dispensed to a patient lately as the check counts it among what they take: the lines still not
    /// returned of their sales, newest first, each item once per prescription it went out for, named with the invoice it went out on.
    /// </summary>
    public static IReadOnlyList<MedicineDispensed> Lately(IEnumerable<RecentSaleLine> lines) =>
        [
            .. lines.Where(l => l.Quantity > l.ReturnedQuantity)
                .OrderByDescending(l => l.SoldAt)
                .DistinctBy(l => (l.ItemId, l.PrescriptionId))
                .Select(l => new MedicineDispensed(l.SaleItemId, l.ItemId, l.ItemName, l.GenericName, l.InvoiceNumber, l.PrescriptionId)),
        ];
}

/// <summary>A line of a sale to a patient, as <see cref="DispensingSafety.Lately"/> reads it.</summary>
public sealed record RecentSaleLine(
    Guid SaleItemId, Guid ItemId, string ItemName, string? GenericName, string InvoiceNumber, DateTimeOffset SoldAt, decimal Quantity, decimal ReturnedQuantity, Guid? PrescriptionId = null);
