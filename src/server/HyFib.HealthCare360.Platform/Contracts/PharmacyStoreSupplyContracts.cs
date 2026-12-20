namespace HyFib.HealthCare360.Platform.Contracts;

/// <summary>
/// Goods a pharmacy store supplied to the hospital's own use under the pharmacy's own GSTIN, or took back, for the Tally
/// day book: an indent issued to a department or a non-pharmacy store, or a transfer out of the pharmacy (the pharmacy's
/// invoice to the hospital), or a transfer back into it (its credit note). Valued at 110% of cost, GST on top
/// (<c>PharmacyStoreSupplies</c> in Supply chain).
/// </summary>
/// <param name="Number">The issue slip's or transfer's number: the document's number in both books.</param>
/// <param name="Receiver">The department or store the goods went to (or came back from), for the narration.</param>
/// <param name="SellerGstin">The pharmacy's GSTIN the document was made under.</param>
/// <param name="IsReturn">Goods sent back into the pharmacy: its credit note, the hospital's purchase return.</param>
/// <param name="Tax">Taxable value and GST by rate.</param>
public sealed record PharmacyStoreSupplyEntry(string Number, DateOnly Date, string Receiver, string SellerGstin, bool IsReturn, IReadOnlyList<SupplierTaxLine> Tax)
{
    public decimal Total => Tax.Sum(t => t.Total);
}

/// <summary>
/// The pharmacy's supplies to the hospital of a day (<see cref="PharmacyStoreSupplyEntry"/>), by the day each was made: an
/// indent issue by when it was issued, a transfer by when it was received. Supply chain implements it and Billing reads it.
/// Read in the background, where no facility filter applies: implementations filter by the facility given.
/// </summary>
public interface IPharmacyStoreSupplySource
{
    Task<IReadOnlyList<PharmacyStoreSupplyEntry>> GetDayAsync(Guid facilityId, DateOnly date, CancellationToken cancellationToken);
}
