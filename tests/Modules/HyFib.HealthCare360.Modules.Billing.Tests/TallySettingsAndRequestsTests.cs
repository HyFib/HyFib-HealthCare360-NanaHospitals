using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Tally;
using HyFib.HealthCare360.Modules.Billing.Services;

namespace HyFib.HealthCare360.Modules.Billing.Tests;

public sealed class TallySettingsAndRequestsTests
{
    private static readonly TallyLedgerMapValidator Ledgers = new();

    [Fact]
    public void The_built_in_ledger_names_are_valid() => Ledgers.Validate(new TallyLedgerMap()).IsValid.ShouldBeTrue();

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Cash\nCounter")]
    public void A_ledger_name_must_be_one_line_of_text(string name)
    {
        var result = Ledgers.Validate(new TallyLedgerMap { Discount = name });

        result.Errors.ShouldHaveSingleItem().PropertyName.ShouldBe(nameof(TallyLedgerMap.Discount));
    }

    [Fact]
    public void The_pharmacys_own_company_and_names_are_checked_too()
    {
        TallyLedgerMap With(TallyPharmacyGst pharmacy) => new() { PharmacyGst = pharmacy };

        Ledgers.Validate(With(new TallyPharmacyGst { Company = "Test Pharmacy Books" })).IsValid.ShouldBeTrue();
        Ledgers.Validate(With(new TallyPharmacyGst { Company = " " })).IsValid.ShouldBeTrue("empty is the hospital's company");
        Ledgers.Validate(With(new TallyPharmacyGst { Company = "Test\nPharmacy" })).IsValid.ShouldBeFalse();
        Ledgers.Validate(With(new TallyPharmacyGst { Company = new string('x', 101) })).IsValid.ShouldBeFalse();
        Ledgers.Validate(With(new TallyPharmacyGst { OutputCgst = "" })).IsValid.ShouldBeFalse();
        Ledgers.Validate(With(new TallyPharmacyGst { SalesType = new string('x', 33) })).IsValid.ShouldBeFalse();
        Ledgers.Validate(With(null!)).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void The_settlement_journal_ledgers_are_checked_too()
    {
        Ledgers.Validate(new TallyLedgerMap { GatewaySettlementBank = " " }).Errors.ShouldHaveSingleItem()
            .PropertyName.ShouldBe(nameof(TallyLedgerMap.GatewaySettlementBank));
        Ledgers.Validate(new TallyLedgerMap { GatewayCharges = "Gateway\nCharges" }).IsValid.ShouldBeFalse();
        Ledgers.Validate(new TallyLedgerMap { GatewayInputGst = "" }).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void A_ledger_name_is_at_most_a_hundred_characters() =>
        Ledgers.Validate(new TallyLedgerMap { RoundOff = new string('R', 101) }).IsValid.ShouldBeFalse();

    [Fact]
    public void Mode_maps_take_only_known_payment_modes()
    {
        Ledgers.Validate(new TallyLedgerMap { ModeLedgers = new Dictionary<string, string> { ["card"] = "HDFC Card Settlement" } }).IsValid.ShouldBeTrue();
        Ledgers.Validate(new TallyLedgerMap { ModeLedgers = new Dictionary<string, string> { ["1"] = "Bank" } }).IsValid.ShouldBeFalse();
        Ledgers.Validate(new TallyLedgerMap { Pharmacy = new TallyCounterLedgers { ModeLedgers = new Dictionary<string, string> { ["Cheque"] = "Bank" } } })
            .IsValid.ShouldBeFalse();
    }

    [Fact]
    public void Department_codes_must_be_short_codes()
    {
        Ledgers.Validate(new TallyLedgerMap { IncomeByDepartment = new Dictionary<string, string> { ["LAB"] = "Laboratory Income" } }).IsValid.ShouldBeTrue();
        Ledgers.Validate(new TallyLedgerMap { IncomeByDepartment = new Dictionary<string, string> { ["LAB; DROP"] = "Laboratory Income" } }).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void Saving_tidies_names_and_drops_blank_entries()
    {
        var map = TallyLedgerMaps.Normalize(new TallyLedgerMap
        {
            Discount = "  Discount Allowed ",
            IncomeByDepartment = new Dictionary<string, string> { ["lab"] = " Laboratory Income ", ["RAD"] = " " },
            Pharmacy = new TallyCounterLedgers { Sales = " ", OnAccount = " Pharmacy Debtors " },
            VoucherTypes = new TallyVoucherTypes { InPatient = " IP Sales ", Laboratory = "Lab Sales  " },
        });

        map.Discount.ShouldBe("Discount Allowed");
        map.IncomeByDepartment.ShouldBe(new Dictionary<string, string> { ["LAB"] = "Laboratory Income" });
        map.Pharmacy.Sales.ShouldBeNull();
        map.Pharmacy.OnAccount.ShouldBe("Pharmacy Debtors");
        map.VoucherTypes.ShouldBe(new TallyVoucherTypes());
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("IP\nSales")]
    [InlineData("A voucher type name that is too long")]
    public void Each_sales_voucher_type_is_named_on_one_line_of_at_most_32_characters(string name)
    {
        var result = Ledgers.Validate(new TallyLedgerMap { VoucherTypes = new TallyVoucherTypes { Laboratory = name } });

        result.Errors.ShouldHaveSingleItem().PropertyName.ShouldBe("VoucherTypes.Laboratory");
        result.Errors[0].ErrorMessage.ShouldBe("Enter the voucher type as it is named in Tally, on one line and at most 32 characters.");
    }

    [Fact]
    public void Voucher_types_of_up_to_32_characters_are_valid_and_the_types_must_be_there()
    {
        var longest = new string('S', 32);

        Ledgers.Validate(new TallyLedgerMap { VoucherTypes = new TallyVoucherTypes { InPatient = longest, OutPatient = longest, Pharmacy = longest } })
            .IsValid.ShouldBeTrue();
        Ledgers.Validate(new TallyLedgerMap { VoucherTypes = null! }).Errors.ShouldHaveSingleItem().PropertyName.ShouldBe(nameof(TallyLedgerMap.VoucherTypes));
    }

    [Fact]
    public void Up_to_a_month_of_days_can_be_posted_at_once_but_never_future_ones()
    {
        var validator = new PostDayBookRequestValidator(new FixedTimeProvider(TestData.Now));
        var today = new DateOnly(2026, 9, 25);

        validator.Validate(new PostDayBookRequest(today.AddDays(-30), today)).IsValid.ShouldBeTrue();
        validator.Validate(new PostDayBookRequest(today.AddDays(-31), today)).IsValid.ShouldBeFalse();
        validator.Validate(new PostDayBookRequest(today, today.AddDays(-1))).IsValid.ShouldBeFalse();
        validator.Validate(new PostDayBookRequest(today.AddDays(3))).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void Tomorrow_in_India_is_a_future_day_until_Indian_midnight()
    {
        // 06:30 UTC on 25 September is 12:00 in India: 26 September has not begun there.
        var noon = new PostDayBookRequestValidator(new FixedTimeProvider(new DateTimeOffset(2026, 9, 25, 6, 30, 0, TimeSpan.Zero)));
        noon.Validate(new PostDayBookRequest(new DateOnly(2026, 9, 25))).IsValid.ShouldBeTrue();
        noon.Validate(new PostDayBookRequest(new DateOnly(2026, 9, 26))).IsValid.ShouldBeFalse();
        noon.Validate(new PostDayBookRequest(new DateOnly(2026, 9, 24), new DateOnly(2026, 9, 26))).IsValid.ShouldBeFalse();

        // 19:00 UTC on 25 September is 00:30 on 26 September in India.
        var pastMidnight = new PostDayBookRequestValidator(new FixedTimeProvider(new DateTimeOffset(2026, 9, 25, 19, 0, 0, TimeSpan.Zero)));
        pastMidnight.Validate(new PostDayBookRequest(new DateOnly(2026, 9, 26))).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void A_day_posted_before_it_ended_is_posted_again_the_next_night()
    {
        var dayEnded = BillingTime.StartOfDay(new DateOnly(2026, 9, 26));
        TallyExport Export(TallyExportStatus status, DateTimeOffset queuedAt) => new() { Status = status, QueuedAt = queuedAt, CreatedAt = queuedAt };

        TallyDayBookScheduler.PostedBeforeTheDayEnded(Export(TallyExportStatus.Posted, dayEnded.AddHours(-5)), dayEnded).ShouldBeTrue();
        TallyDayBookScheduler.PostedBeforeTheDayEnded(Export(TallyExportStatus.Posted, dayEnded.AddHours(1)), dayEnded).ShouldBeFalse();
        TallyDayBookScheduler.PostedBeforeTheDayEnded(Export(TallyExportStatus.Queued, dayEnded.AddHours(-5)), dayEnded).ShouldBeFalse();
        TallyDayBookScheduler.PostedBeforeTheDayEnded(Export(TallyExportStatus.Imported, dayEnded.AddHours(-5)), dayEnded).ShouldBeFalse();
    }

    [Fact]
    public void Starting_a_run_requeues_the_day()
    {
        var export = new TallyExport { Status = TallyExportStatus.Failed, Message = "Could not reach Tally.", Attempts = 4 };
        var run = Guid.CreateVersion7();

        export.StartRun(run, TestData.Now);

        export.ShouldSatisfyAllConditions(
            e => e.Status.ShouldBe(TallyExportStatus.Queued),
            e => e.RunId.ShouldBe(run),
            e => e.QueuedAt.ShouldBe(TestData.Now),
            e => e.Attempts.ShouldBe(0),
            e => e.Message.ShouldBeNull());
    }
}
