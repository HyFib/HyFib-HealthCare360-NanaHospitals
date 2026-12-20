using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Integrations;

namespace HyFib.HealthCare360.Modules.Billing.Tests;

/// <summary>
/// The pharmacy under its own GSTIN in the Tally day book: its invoices, in-patient issues, credit notes and receipts on its
/// own voucher types and output GST ledgers (and in its own Tally company when it keeps one), and the IP bill's medicines
/// owed to the pharmacy in the hospital's books rather than counted as the hospital's income. Each side books the same
/// amount against the other, so nothing is counted twice.
/// </summary>
public sealed class PharmacyGstinTallyTests
{
    private const string Pharmacy = "33AABCP5678G1ZB";
    private static readonly DateOnly Day = new(2027, 1, 4);
    private static readonly DateTimeOffset Noon = new(2027, 1, 4, 6, 30, 0, TimeSpan.Zero);
    private static readonly Guid Patient = Guid.CreateVersion7();

    private static TallyDayBook Book(CounterInvoicesDay invoices, params TallySale[] sales) => new TallyDayBook(Day, sales, [], [], [], [], [], []) with
    {
        FacilityCode = "NH",
        CounterInvoices = [invoices],
    };

    private static CounterInvoicesDay Invoices(
        IReadOnlyList<CounterInvoice>? invoices = null, IReadOnlyList<CounterReturn>? returns = null, IReadOnlyList<CounterCollection>? collections = null) =>
        new(TallyCounters.Pharmacy, Day, invoices ?? [], returns ?? [], collections ?? []);

    private static AccountingEntry Entry(AccountingVoucher voucher, string ledger) => voucher.Entries.Single(e => e.LedgerName == ledger);

    private static void ShouldBalance(AccountingVoucher voucher) =>
        voucher.Entries.Where(e => e.IsDebit).Sum(e => e.Amount).ShouldBe(voucher.Entries.Where(e => !e.IsDebit).Sum(e => e.Amount), voucher.Number);

    [Fact]
    public void An_invoice_of_the_pharmacys_own_gstin_goes_on_its_voucher_type_and_its_own_output_gst()
    {
        var day = Invoices(
        [
            new CounterInvoice("NHPH270000001", Noon, Patient, null, null, [new CounterTaxLine(12m, 100m, 6m, 6m)], 0m, [new CounterPayment(CounterPaymentMode.Cash, 112m)])
            {
                SellerGstin = Pharmacy,
            },
            new CounterInvoice("NHPH260000999", Noon, Patient, null, null, [new CounterTaxLine(12m, 100m, 6m, 6m)], 0m, [new CounterPayment(CounterPaymentMode.Cash, 112m)]),
        ]);
        var vouchers = TallyVoucherBuilder.Build(Book(day), new TallyLedgerMap());

        var own = vouchers.Single(v => v.Number == "NHPH270000001");
        own.VoucherType.ShouldBe("Pharmacy GSTIN Sales");
        Entry(own, "Pharmacy Output CGST @ 6%").Amount.ShouldBe(6m);
        Entry(own, "Pharmacy Output SGST @ 6%").Amount.ShouldBe(6m);
        own.Entries.ShouldNotContain(e => e.LedgerName.StartsWith("Output", StringComparison.Ordinal));
        own.Company.ShouldBeNull();
        ShouldBalance(own);

        // An invoice issued under the hospital's GSTIN before the day keeps its voucher type and the hospital's GST.
        var before = vouchers.Single(v => v.Number == "NHPH260000999");
        before.VoucherType.ShouldBe("Pharmacy Sales");
        Entry(before, "Output CGST @ 6%").Amount.ShouldBe(6m);
    }

    [Fact]
    public void An_in_patient_issue_under_the_pharmacys_gstin_is_owed_by_the_hospital_and_a_ward_return_comes_off_it()
    {
        var day = Invoices(
            [new CounterInvoice("NHIPI270000001", Noon, Patient, null, null, [new CounterTaxLine(12m, 500m, 30m, 30m)], 0m, []) { SellerGstin = Pharmacy, ChargedToHospital = true }],
            [new CounterReturn("NHWR270000001", Noon, "NHIPI270000001", Patient, null, null, [new CounterTaxLine(12m, 100m, 6m, 6m)], []) { SellerGstin = Pharmacy, ChargedToHospital = true }]);
        var vouchers = TallyVoucherBuilder.Build(Book(day), new TallyLedgerMap());

        var issue = vouchers.Single(v => v.Number == "NHIPI270000001");
        issue.VoucherType.ShouldBe("Pharmacy GSTIN Sales");
        var owed = Entry(issue, "Hospital In-patient Account");
        (owed.IsDebit, owed.Amount).ShouldBe((true, 560m));
        issue.Entries.Where(e => e.IsDebit).ShouldAllBe(e => e.LedgerName == "Hospital In-patient Account");
        Entry(issue, "Pharmacy Sales @ 12%").Amount.ShouldBe(500m);
        ShouldBalance(issue);

        var credit = vouchers.Single(v => v.Number == "NHWR270000001");
        credit.VoucherType.ShouldBe("Pharmacy Credit Note");
        var back = Entry(credit, "Hospital In-patient Account");
        (back.IsDebit, back.Amount).ShouldBe((false, 112m));
        Entry(credit, "Pharmacy Output CGST @ 6%").IsDebit.ShouldBeTrue();
        ShouldBalance(credit);
    }

    [Fact]
    public void The_pharmacys_vouchers_go_to_its_own_company_when_it_keeps_one()
    {
        var day = Invoices(
            [new CounterInvoice("NHPH270000001", Noon, Patient, null, null, [new CounterTaxLine(5m, 100m, 2.5m, 2.5m)], 0m, []) { SellerGstin = Pharmacy }],
            collections: [new CounterCollection("NHPH270000001", Patient, null, [new CounterPayment(CounterPaymentMode.Upi, 105m, "UTR1")]) { SellerGstin = Pharmacy }]);
        var map = new TallyLedgerMap { PharmacyGst = new TallyPharmacyGst { Company = "Nana Pharmacy" } };
        var vouchers = TallyVoucherBuilder.Build(Book(day), map);

        vouchers.ShouldAllBe(v => v.Company == "Nana Pharmacy");
        vouchers.Single(v => v.Number == "NHPH270000001/20270104").VoucherType.ShouldBe("Pharmacy Receipt");
    }

    [Fact]
    public void A_day_with_the_pharmacys_own_documents_goes_invoice_by_invoice_even_when_summaries_are_chosen()
    {
        var own = Invoices([new CounterInvoice("NHPH270000001", Noon, Patient, null, null, [new CounterTaxLine(5m, 100m, 2.5m, 2.5m)], 0m, []) { SellerGstin = Pharmacy }]);
        var summaries = new TallyLedgerMap { PharmacyPerInvoice = false };
        TallyCounterInvoices.PerInvoice(Book(own), summaries, TallyCounters.Pharmacy).ShouldBeTrue();

        var hospitals = Invoices([new CounterInvoice("NHPH260000999", Noon, Patient, null, null, [new CounterTaxLine(5m, 100m, 2.5m, 2.5m)], 0m, [])]);
        TallyCounterInvoices.PerInvoice(Book(hospitals), summaries, TallyCounters.Pharmacy).ShouldBeFalse();
    }

    [Fact]
    public void A_bill_owes_the_pharmacy_its_medicines_at_their_price_instead_of_counting_them_as_income()
    {
        // A bill of ₹1,000 of the hospital's room and ₹560 of the pharmacy's medicines, ₹60 of them covered by a package and
        // ₹50 taken off by the hospital: the patient owes ₹1,450.
        var sale = new TallySale("NHIB270000001", Day, null, 1_450m, 0m, 0m,
        [
            new TallySaleLine("WARD", "Ward", 1_000m, 0m, 0m, 0m),
            new TallySaleLine("PHARM", "Pharmacy", 500m, 50m, 0m, 0m) { ForPharmacy = true, PackageCovered = 60m },
        ], IsCancellation: false)
        { Kind = TallySaleKind.InPatient };
        var vouchers = TallyVoucherBuilder.Build(Book(Invoices(), sale), new TallyLedgerMap());

        var bill = vouchers.Single(v => v.Number == "NHIB270000001");
        var owed = Entry(bill, "Pharmacy Account");
        (owed.IsDebit, owed.Amount).ShouldBe((false, 560m));
        var package = Entry(bill, "Medicines Used in Packages");
        (package.IsDebit, package.Amount).ShouldBe((true, 60m));
        Entry(bill, "Discount Allowed").Amount.ShouldBe(50m);
        bill.Entries.Where(e => !e.IsDebit && e.LedgerName != "Pharmacy Account").Sum(e => e.Amount).ShouldBe(1_000m);
        ShouldBalance(bill);

        // Its cancellation turns all of it round.
        var cancelled = TallyVoucherBuilder.Build(Book(Invoices(), sale with { IsCancellation = true }), new TallyLedgerMap()).Single();
        Entry(cancelled, "Pharmacy Account").IsDebit.ShouldBeTrue();
        ShouldBalance(cancelled);
    }

    [Fact]
    public void A_credit_note_of_a_ward_return_after_the_bill_comes_off_what_the_hospital_owes_the_pharmacy()
    {
        var note = new TallyCreditNote("NHCN270000001", Day, CreditNoteKind.CreditNote, 112m) { ForPharmacy = 112m };
        var book = new TallyDayBook(Day, [], [], [], [], [note], [], []) with { FacilityCode = "NH" };
        var voucher = TallyVoucherBuilder.Build(book, new TallyLedgerMap()).Single();

        var owed = Entry(voucher, "Pharmacy Account");
        (owed.IsDebit, owed.Amount).ShouldBe((true, 112m));
        voucher.Entries.ShouldNotContain(e => e.LedgerName == "Sales Returns & Allowances" && e.Amount > 0);
        ShouldBalance(voucher);
    }
    [Fact]
    public void A_purchase_into_a_pharmacy_store_under_its_own_gstin_takes_its_own_input_credit_in_its_own_books()
    {
        var purchase = new PurchaseEntry(
            "NHGRN270000001", Day, "Sri Balaji Pharma", "33AABCS1234K1Z5", "33", "SB/2291", Day, PharmacyStore: true,
            [new SupplierTaxLine(12m, 1_000m, 60m, 60m)], 0m)
        { BuyerGstin = Pharmacy };
        var hospitals = purchase with { Number = "NHGRN260000999", BuyerGstin = null };
        var map = new TallyLedgerMap { PharmacyGst = new TallyPharmacyGst { Company = "Nana Pharmacy" } };
        var vouchers = TallyVoucherBuilder.Build(new TallyDayBook(Day, [], [], [], [], [], [], []) with { Purchases = [purchase, hospitals], FacilityStateCode = "33" }, map);

        var own = vouchers.Single(v => v.Number == "NHGRN270000001");
        own.VoucherType.ShouldBe("Pharmacy Purchase");
        own.Company.ShouldBe("Nana Pharmacy");
        Entry(own, "Pharmacy Input CGST @ 6%").ShouldSatisfyAllConditions(e => e.Amount.ShouldBe(60m), e => e.IsDebit.ShouldBeTrue());
        own.Entries.ShouldNotContain(e => e.LedgerName.StartsWith("Input", StringComparison.Ordinal));
        ShouldBalance(own);

        var before = vouchers.Single(v => v.Number == "NHGRN260000999");
        before.VoucherType.ShouldBe("Purchase");
        before.Company.ShouldBeNull();
        Entry(before, "Input CGST @ 6%").Amount.ShouldBe(60m);
    }

    [Fact]
    public void A_purchase_return_of_the_pharmacys_goods_takes_its_own_input_credit_back_in_its_own_books()
    {
        var note = new VendorDebitNoteEntry("NHDN270000001", "Sri Balaji Pharma", null, 100m, 6m, 6m, 0m, "SB/2291", [new SupplierTaxLine(12m, 100m, 6m, 6m)])
        {
            BuyerGstin = Pharmacy,
        };
        var map = new TallyLedgerMap { PharmacyGst = new TallyPharmacyGst { Company = "Nana Pharmacy" } };
        var voucher = TallyVoucherBuilder.Build(new TallyDayBook(Day, [], [], [], [], [], [], []) with { Vendors = new VendorAccountsDay([note], []) }, map).Single();

        voucher.VoucherType.ShouldBe("Pharmacy Debit Note");
        voucher.Company.ShouldBe("Nana Pharmacy");
        Entry(voucher, "Pharmacy Input SGST @ 6%").ShouldSatisfyAllConditions(e => e.Amount.ShouldBe(6m), e => e.IsDebit.ShouldBeFalse());
        ShouldBalance(voucher);
    }
}
