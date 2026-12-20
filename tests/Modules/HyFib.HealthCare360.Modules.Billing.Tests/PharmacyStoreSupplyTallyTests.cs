using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Integrations;

namespace HyFib.HealthCare360.Modules.Billing.Tests;

/// <summary>
/// What a pharmacy store supplies to the hospital under the pharmacy's own GSTIN reaches both books: a sale in the
/// pharmacy's, owed by the hospital, and a purchase in the hospital's, owed to the pharmacy. Goods sent back turn both
/// round. A supplier adjustment for the pharmacy goes to its books.
/// </summary>
public sealed class PharmacyStoreSupplyTallyTests
{
    private const string Pharmacy = "33AABCP5678G1ZB";
    private static readonly DateOnly Day = new(2027, 1, 4);

    private static readonly PharmacyStoreSupplyEntry ToOt = new(
        "NHIS270000001", Day, "Operation theatre", Pharmacy, IsReturn: false, [new SupplierTaxLine(12m, 1_100m, 66m, 66m)]);

    private static AccountingEntry Entry(AccountingVoucher voucher, string ledger) => voucher.Entries.Single(e => e.LedgerName == ledger);

    private static void ShouldBalance(AccountingVoucher voucher) =>
        voucher.Entries.Where(e => e.IsDebit).Sum(e => e.Amount).ShouldBe(voucher.Entries.Where(e => !e.IsDebit).Sum(e => e.Amount), voucher.Number);

    private static IReadOnlyList<AccountingVoucher> Build(TallyLedgerMap map, params PharmacyStoreSupplyEntry[] supplies) =>
        TallyVoucherBuilder.Build(new TallyDayBook(Day, [], [], [], [], [], [], []) with { PharmacyStoreSupplies = supplies, FacilityStateCode = "33" }, map);

    [Fact]
    public void A_supply_to_a_department_is_a_sale_in_the_pharmacys_books_and_a_purchase_in_the_hospitals()
    {
        var map = new TallyLedgerMap { PharmacyGst = new TallyPharmacyGst { Company = "Nana Pharmacy" } };
        var vouchers = Build(map, ToOt);
        vouchers.Count.ShouldBe(2);

        var sale = vouchers.Single(v => v.Company == "Nana Pharmacy");
        sale.VoucherType.ShouldBe("Pharmacy GSTIN Sales");
        sale.Key.ShouldBe("NHIS270000001");
        Entry(sale, "Hospital In-patient Account").ShouldSatisfyAllConditions(e => e.IsDebit.ShouldBeTrue(), e => e.Amount.ShouldBe(1_232m));
        Entry(sale, "Pharmacy Sales @ 12%").Amount.ShouldBe(1_100m);
        Entry(sale, "Pharmacy Output CGST @ 6%").Amount.ShouldBe(66m);
        ShouldBalance(sale);

        var purchase = vouchers.Single(v => v.Company is null);
        purchase.VoucherType.ShouldBe("Purchase");
        purchase.Number.ShouldBe("NHIS270000001");
        purchase.Key.ShouldBe("NHIS270000001/H");
        Entry(purchase, "Pharmacy Account").ShouldSatisfyAllConditions(e => e.IsDebit.ShouldBeFalse(), e => e.Amount.ShouldBe(1_232m));
        Entry(purchase, "Purchase Accounts @ 12%").Amount.ShouldBe(1_100m);
        Entry(purchase, "Input CGST @ 6%").Amount.ShouldBe(66m);
        ShouldBalance(purchase);
    }

    [Fact]
    public void Goods_sent_back_to_the_pharmacy_are_its_credit_note_and_the_hospitals_purchase_return()
    {
        var vouchers = Build(new TallyLedgerMap(), ToOt with { Number = "NHST270000001", IsReturn = true });

        var credit = vouchers.Single(v => v.VoucherType == "Pharmacy Credit Note");
        Entry(credit, "Hospital In-patient Account").IsDebit.ShouldBeFalse();
        Entry(credit, "Pharmacy Output SGST @ 6%").IsDebit.ShouldBeTrue();
        ShouldBalance(credit);

        var back = vouchers.Single(v => v.VoucherType == "Debit Note");
        Entry(back, "Pharmacy Account").IsDebit.ShouldBeTrue();
        Entry(back, "Input SGST @ 6%").IsDebit.ShouldBeFalse();
        ShouldBalance(back);
    }

    [Fact]
    public void A_supplier_adjustment_for_the_pharmacy_goes_to_its_books()
    {
        var map = new TallyLedgerMap { PharmacyGst = new TallyPharmacyGst { Company = "Nana Pharmacy" } };
        var pharmacys = new VendorPayableAdjustmentEntry("NHPA270000001", "Sri Balaji Pharma", true, 250m, null) { BuyerGstin = Pharmacy };
        var hospitals = new VendorPayableAdjustmentEntry("NHPA270000002", "Sri Balaji Pharma", true, 100m, null);
        var vouchers = TallyVoucherBuilder.Build(new TallyDayBook(Day, [], [], [], [], [], [], []) with { Vendors = new VendorAccountsDay([], [pharmacys, hospitals]) }, map);

        vouchers.Single(v => v.Number == "NHPA270000001").Company.ShouldBe("Nana Pharmacy");
        vouchers.Single(v => v.Number == "NHPA270000002").Company.ShouldBeNull();
    }
}
