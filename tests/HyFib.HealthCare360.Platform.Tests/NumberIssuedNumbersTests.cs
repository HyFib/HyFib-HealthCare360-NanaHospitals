using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// A series never issues a number twice (review of 2 December 2026). A changed format must not be able to make the numbers
/// the series has issued already in the format it has now (PF-4): bills counted every year, changed to start again every
/// month in a format that reads alike, repeat the year's numbers. And a number counted in a period is dated in it (PF-3):
/// an allocation that read the clock before midnight but took the series after one that read it after counts on in the new
/// period, and its number carries the new period's date.
/// </summary>
public sealed class NumberIssuedNumbersTests
{
    private static readonly NumberSeriesDefinition OpBill =
        new("billing.bill.op", "OP bill", "Billing", "{FAC}OB{YY}{SEQ:6}", NumberResetPolicy.Yearly, MaxLength: 24);

    private static readonly NumberSeriesDefinition Uhid =
        new("uhid", "UHID (patient number)", "Patients", "{FAC}{YY}{SEQ:6}", NumberResetPolicy.Never, MaxLength: 20)
        {
            PerFacility = false,
            FacilityCodeReason = "UHIDs of two facilities must never be the same.",
        };

    private static readonly DateTimeOffset LastSecondOf2026 = new(2026, 12, 31, 23, 59, 59, TimeSpan.FromHours(5.5));

    [Fact]
    public void A_format_that_can_make_the_numbers_issued_already_is_refused()
    {
        // Counted every year: bill 110001 of 2026 is NHOB26110001. Counted every month as {YY}{MM}{SEQ:4}, the first bill of
        // November 2026 would be NHOB26110001 again.
        var monthly = Change(OpBill, "{FAC}OB{YY}{MM}{SEQ:4}") with { ResetPolicy = NumberResetPolicy.Monthly, LastNumber = 120_000 };
        NumberFormat.Render("{FAC}OB{YY}{SEQ:6}", 110_001, "NH", new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.FromHours(5.5)))
            .ShouldBe(NumberFormat.Render("{FAC}OB{YY}{MM}{SEQ:4}", 1, "NH", new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.FromHours(5.5))));

        NumberFormatRules.Check(monthly)[NumberFormatRules.FormatField].ShouldBe([
            "This series has issued numbers in {FAC}OB{YY}{SEQ:6}, which can make the same numbers: the two differ only in digits, dates or the length of the running number. Change the letters, - or / so that new numbers can be told apart from those already issued.",
        ]);

        // Told apart by its letters, it can never make a number issued already.
        NumberFormatRules.Check(Change(OpBill, "{FAC}OB{YY}{MM}-{SEQ:4}") with { ResetPolicy = NumberResetPolicy.Monthly }).ShouldBeEmpty();
    }

    [Fact]
    public void Restoring_the_default_is_refused_when_it_can_make_the_numbers_issued_in_the_format_in_use()
    {
        // Counted every month since; back to every year as the default, bill 0001 of each month would come round again.
        var restore = Change(OpBill, OpBill.DefaultFormat) with
        {
            CurrentFormat = "{FAC}OB{YY}{MM}{SEQ:4}",
            CurrentResetPolicy = NumberResetPolicy.Monthly,
        };

        NumberFormatRules.Check(restore).Keys.ShouldContain(NumberFormatRules.FormatField);
    }

    [Fact]
    public void A_format_that_can_make_the_numbers_of_a_format_used_before_is_refused()
    {
        // Every year as {FAC}OB{YY}{SEQ:6}, then every month as {FAC}OB/{YY}{MM}/{SEQ:4}, which started counting again from 1:
        // back to the first format, the year's bills 000001 onwards would come round again. (Review of 2 December 2026.)
        var back = Change(OpBill, OpBill.DefaultFormat) with
        {
            CurrentFormat = "{FAC}OB/{YY}{MM}/{SEQ:4}",
            CurrentResetPolicy = NumberResetPolicy.Monthly,
            EarlierFormats = [OpBill.DefaultFormat],
            EarlierResetPolicies = [NumberResetPolicy.Yearly, NumberResetPolicy.Monthly],
        };

        NumberFormatRules.Check(back)[NumberFormatRules.FormatField].ShouldBe([
            "This series issued numbers in {FAC}OB{YY}{SEQ:6} before, which can make the same numbers: the two differ only in digits, dates or the length of the running number. Change the letters, - or / so that new numbers can be told apart from those already issued.",
        ]);

        // The padding alone changed is refused too: the count may have started again since.
        NumberFormatRules.Check(back with { Format = "{FAC}OB{YY}{SEQ:7}" }).Keys.ShouldContain(NumberFormatRules.FormatField);

        // A format none of them can make the numbers of is allowed.
        NumberFormatRules.Check(back with { Format = "{FAC}OB-{YY}-{SEQ:6}" }).ShouldBeEmpty();
    }

    [Fact]
    public void Going_back_to_an_earlier_format_is_allowed_while_the_count_never_started_again()
    {
        // Risks counted on and on as {FAC}RSK{SEQ:4}, then as {FAC}/RSK/{SEQ:4} from a higher number: the count only went up,
        // so back to the first format every number is above those it issued, and so is one padded more.
        var risk = new NumberSeriesDefinition("quality.risk", "Risk", "Quality", "{FAC}RSK{SEQ:4}", NumberResetPolicy.Never, MaxLength: 20);
        var undo = Change(risk, risk.DefaultFormat) with
        {
            CurrentFormat = "{FAC}/RSK/{SEQ:4}",
            EarlierFormats = [risk.DefaultFormat],
            EarlierResetPolicies = [NumberResetPolicy.Never],
        };

        NumberFormatRules.Check(undo).ShouldBeEmpty();
        NumberFormatRules.Check(undo with { Format = "{FAC}RSK{SEQ:5}" }).ShouldBeEmpty();

        // A different format that can make the earlier one's numbers from lower running numbers is still refused:
        // {YY}{SEQ:2} makes RSK2601, as {SEQ:4} did with risk 2601.
        NumberFormatRules.Check(undo with { Format = "{FAC}RSK{YY}{SEQ:2}" })[NumberFormatRules.FormatField].ShouldBe([
            "This series issued numbers in {FAC}RSK{SEQ:4} before, which can make the same numbers: the two differ only in digits, dates or the length of the running number. Change the letters, - or / so that new numbers can be told apart from those already issued.",
        ]);
    }

    [Theory]
    [InlineData("{FAC}OB{YY}{SEQ:7}")]
    [InlineData("{FAC}OB{YY}{SEQ:5}")]
    [InlineData("{FAC}OB{YY}{SEQ}")]
    public void Changing_only_the_running_numbers_padding_never_makes_a_number_again(string format) =>
        NumberFormatRules.Check(Change(OpBill, format)).ShouldBeEmpty();

    [Fact]
    public void Changing_the_padding_of_a_format_without_its_periods_date_is_checked_as_any_change()
    {
        // Saved before the reset rule existed: every year its numbers start again with no year in them.
        var legacy = Change(OpBill, "{FAC}OB{SEQ:7}") with { CurrentFormat = "{FAC}OB{SEQ:6}", ResetPolicy = NumberResetPolicy.Never };

        NumberFormatRules.Check(legacy).Keys.ShouldContain(NumberFormatRules.FormatField);
    }

    [Fact]
    public void A_format_stored_without_the_facility_code_is_compared_as_its_numbers_were_made()
    {
        // A series that must carry {FAC} has it put in front of a stored format without it when numbers are made.
        var uhid = Change(Uhid, "{FAC}{YY}{SEQ:7}") with { CurrentFormat = "{YY}{SEQ:6}", FacilityCode = "NH" };
        NumberFormatRules.Check(uhid).ShouldBeEmpty("NH260000001 then NH2600000001: the padding alone changed");

        NumberFormatRules.Check(uhid with { Format = "{FAC}{SEQ:8}" })[NumberFormatRules.FormatField]
            .ShouldContain(m => m.StartsWith("This series has issued numbers in {FAC}{YY}{SEQ:6}", StringComparison.Ordinal));
    }

    [Fact]
    public void A_number_counted_in_the_next_period_is_dated_in_it()
    {
        // Read the clock at 23:59:59 on 31 December, took the series after one that read it on 1 January: it counts on in 2027.
        var datedAt = NumberFormat.IssuedAt("2027", LastSecondOf2026);
        datedAt.ShouldBe(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.FromHours(5.5)));
        NumberFormat.Render("{FAC}OB{YY}{MM}{SEQ:6}", 2, "NH", datedAt).ShouldBe("NHOB2701000002");

        NumberFormat.IssuedAt("202701", LastSecondOf2026).ShouldBe(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.FromHours(5.5)));
        NumberFormat.IssuedAt("20270101", LastSecondOf2026).ShouldBe(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.FromHours(5.5)));
    }

    [Theory]
    [InlineData("2026")]
    [InlineData("202612")]
    [InlineData("20261231")]
    [InlineData("2025")]
    [InlineData(null)]
    public void A_number_counted_in_this_period_is_dated_now(string? period) =>
        NumberFormat.IssuedAt(period, LastSecondOf2026).ShouldBe(LastSecondOf2026);

    [Fact]
    public void Periods_are_the_hospitals()
    {
        // 00:30 IST on 1 January 2027 is still 2026 in UTC.
        var afterMidnight = NumberFormat.ToHospitalTime(new DateTimeOffset(2026, 12, 31, 19, 0, 0, TimeSpan.Zero));
        NumberFormat.PeriodFor(NumberResetPolicy.Yearly, afterMidnight).ShouldBe("2027");
        NumberFormat.IssuedAt("2027", afterMidnight).ShouldBe(afterMidnight);
        HospitalTimeZone.Zone.GetUtcOffset(afterMidnight).ShouldBe(TimeSpan.FromHours(5.5));
    }

    private static NumberFormatChange Change(NumberSeriesDefinition series, string format) => new()
    {
        Series = series,
        Format = format,
        ResetPolicy = series.DefaultReset,
        CurrentFormat = series.DefaultFormat,
        CurrentResetPolicy = series.DefaultReset,
        FacilityCount = 1,
        LongestFacilityCode = 6,
    };
}
