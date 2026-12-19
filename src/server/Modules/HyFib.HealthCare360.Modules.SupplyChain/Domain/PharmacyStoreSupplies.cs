namespace HyFib.HealthCare360.Modules.SupplyChain.Domain;

/// <summary>
/// Goods that leave a pharmacy store for the hospital's own use once the pharmacy supplies under its own GSTIN
/// (<see cref="PharmacyGstRegistration"/>): an indent issued to a department or a non-pharmacy store, or a transfer to one.
/// The pharmacy and the hospital are then distinct persons under GST (CGST Act s.25(4)), so the supply is taxable though no
/// money changes hands (Schedule I, para 2): the pharmacy invoices the hospital, and goods sent back are its credit note.
/// With no price between them, the value is 110% of the goods' cost (CGST Rules, rule 30), GST on top at the item's rate,
/// within the state (CGST and SGST).
/// </summary>
public static class PharmacyStoreSupplies
{
    /// <summary>What the value adds to cost: rule 30's ten per cent.</summary>
    public const decimal Markup = 0.10m;

    /// <summary>Whether goods moving from <paramref name="fromPharmacy"/> to <paramref name="toPharmacy"/> cross from one registration to the other.</summary>
    public static bool Crosses(bool fromPharmacy, bool toPharmacy) => fromPharmacy != toPharmacy;

    /// <summary>The taxable value and GST of goods costing <paramref name="cost"/> in all, at <paramref name="gstRate"/>%.</summary>
    public static TaxBreakup Price(decimal cost, decimal gstRate) =>
        GstCalculator.OnExclusive(Money.Round(cost * (1m + Markup)), gstRate, interState: false);
}
