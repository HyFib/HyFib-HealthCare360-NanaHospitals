using System.Linq.Expressions;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory.Rules;
using HyFib.HealthCare360.Modules.Diagnostics.Services;
using HyFib.HealthCare360.Platform.Settings;
using NSubstitute;
using static HyFib.HealthCare360.Modules.Diagnostics.Tests.TestData;

namespace HyFib.HealthCare360.Modules.Diagnostics.Tests.Laboratory;

/// <summary>
/// The tubes numbered before the check digit (L1): the grace period after the switch (<see cref="TubeNumbers.LegacyGraceDaysSetting"/>),
/// the reverse slip (a number that checks, one slip from an old tube still in the lab), and the notice that keeps both
/// from being verified in bulk.
/// </summary>
public sealed class TubeLegacyGraceTests
{
    private static readonly DateTimeOffset Switched = Now.AddDays(-1);

    private static TubeNumbers Numbers(Func<Task<int?>> graceDays, DateTimeOffset? now = null)
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetAsync<int?>(TubeNumbers.LegacyGraceDaysSetting, Arg.Any<Guid?>(), Arg.Any<CancellationToken>()).Returns(_ => graceDays());
        settings.GetAsync<DateTimeOffset?>(TubeNumbers.CheckDigitSinceSetting, Arg.Any<Guid?>(), Arg.Any<CancellationToken>()).Returns(Switched);
        return new TubeNumbers(null!, settings, new FixedTime(now ?? Now));
    }

    [Theory]
    [InlineData(null, 3)]
    [InlineData(0, 0)]
    [InlineData(7, 7)]
    [InlineData(-5, 0)]
    [InlineData(30, 30)]
    [InlineData(31, 30)]
    [InlineData(int.MaxValue, 30)]
    public async Task The_grace_period_is_the_setting_within_0_and_30_days_and_3_when_not_set(int? stored, int days)
    {
        (await Numbers(() => Task.FromResult(stored)).LegacyGraceDaysAsync(CancellationToken.None)).ShouldBe(days);
        TubeNumbers.ClampGraceDays(stored).ShouldBe(days);
    }

    /// <summary>"3 days", 3.5 or true in the setting: reading it must not stop every look-up of a tube.</summary>
    [Fact]
    public async Task A_malformed_grace_period_reads_as_the_default_and_stops_no_look_up()
    {
        var numbers = Numbers(() => throw new JsonException("not a whole number"));

        (await numbers.LegacyGraceDaysAsync(CancellationToken.None)).ShouldBe(TubeNumbers.DefaultLegacyGraceDays);
        (await numbers.MatchingAsync("1000012342", CancellationToken.None)).ShouldNotBeNull("a number that checks reads neither setting");
        (await numbers.MatchingAsync("NH26000888", CancellationToken.None)).ShouldNotBeNull("a name or an accession number");
    }

    [Fact]
    public async Task A_huge_grace_period_does_not_stop_a_look_up_of_a_number_that_does_not_check()
    {
        var numbers = Numbers(() => Task.FromResult<int?>(int.MaxValue));

        var matching = await numbers.MatchingAsync("NH26000888", CancellationToken.None);

        matching.Compile()(Tube("NH26000888", Switched.AddDays(-5))).ShouldBeTrue("an old tube is found within the 30 days");
    }

    [Fact]
    public async Task The_instance_rule_follows_the_clock_and_the_setting()
    {
        // Not digits, so no new tube is one slip away and no tube is asked about (this rule is read with no database here).
        var old = Tube("OLD-TUBE-1", Switched.AddDays(-20));

        // Switched is one day ago: the default 3 days have not passed, 0 days have.
        (await Numbers(() => Task.FromResult<int?>(null)).MatchingAsync(old.Barcode, CancellationToken.None)).Compile()(old).ShouldBeTrue();
        (await Numbers(() => Task.FromResult<int?>(0)).MatchingAsync(old.Barcode, CancellationToken.None)).Compile()(old).ShouldBeFalse();
        (await Numbers(() => Task.FromResult<int?>(null), Switched.AddDays(3)).MatchingAsync(old.Barcode, CancellationToken.None)).Compile()(old).ShouldBeFalse();
        (await Numbers(() => Task.FromResult<int?>(null), Switched.AddDays(3).AddSeconds(-1)).MatchingAsync(old.Barcode, CancellationToken.None)).Compile()(old).ShouldBeTrue();
    }

    /// <summary>A time near the largest one in the setting must not make every look-up answer 500 (AddDays throws).</summary>
    [Fact]
    public async Task A_time_near_the_largest_one_is_compared_without_adding_to_it()
    {
        var far = DateTimeOffset.MaxValue.AddDays(-10);

        TubeNumbers.GracePassed(far, Now, 3).ShouldBeFalse("a switch in the far future has not happened yet");
        TubeNumbers.GraceOver("1000000123", far, Now, 3).ShouldBeFalse();
        (await NearAsync("1000012342", far, Now, [])).ShouldBeFalse();
        var matching = await TubeNumbers.MatchingAsync("OLD-TUBE-1", far, _ => Task.FromResult(false), Now);
        matching.Compile()(Tube("OLD-TUBE-1", far.AddDays(-1))).ShouldBeTrue("no exception, and the old tube is found");
    }

    [Fact]
    public async Task After_the_grace_period_the_number_of_an_old_tube_is_told_apart_from_a_mistyped_one()
    {
        TubeNumbers.GraceOver("1000000123", Switched, Switched.AddDays(3), 3).ShouldBeTrue();
        TubeNumbers.GraceOver("1000000123", Switched, Switched.AddDays(3).AddSeconds(-1), 3).ShouldBeFalse();
        TubeNumbers.GraceOver("1000012342", Switched, Switched.AddDays(30), 3).ShouldBeFalse("a number that checks");
        TubeNumbers.GraceOver("1000000123", null, Switched.AddDays(30), 3).ShouldBeFalse("no tube was numbered without a check digit");
        TubeNumbers.BeforeCheckDigitMessage("1000000123").ShouldContain("by its patient or its order");
        TubeNumbers.BeforeCheckDigitByAnalyser("H500", "1000000123").ShouldContain("by its patient or its order");
        await Task.CompletedTask;
    }

    [Fact]
    public void Slips_are_the_numbers_one_digit_or_one_swap_away_checking_or_not()
    {
        var slips = TubeNumbers.Slips("1000012342");

        slips.Count.ShouldBe(90 + 6, "nine other digits in each of ten places, and the swaps of neighbours that differ");
        slips.ShouldContain("1000012346");
        slips.ShouldContain("1000012432");
        slips.ShouldNotContain("1000012342");
        slips.ShouldAllBe(s => s.Length == 10);
        TubeNumbers.Slips("QC-1").ShouldBeEmpty();
    }

    /// <summary>
    /// A new tube's number that is an old tube's with one digit wrong: an old tube still in the
    /// lab makes the new number doubtful, so a result for it is not auto-validated.
    /// </summary>
    [Fact]
    public async Task A_number_that_checks_one_slip_from_an_old_tube_in_the_lab_is_doubtful_for_as_long_as_the_old_tube_is_there()
    {
        var oldInLab = Tube("1000012346", Switched.AddDays(-2));
        var number = "1000012342";
        LabSample[] tubes = [oldInLab];

        (await NearAsync(number, Switched, Now, tubes)).ShouldBeTrue();
        (await NearAsync(number, Switched, Switched.AddDays(3), tubes)).ShouldBeTrue("the old tube is still in the lab after the grace period: its number no longer finds it");
        (await NearAsync(number, Switched, Switched.AddDays(400), tubes)).ShouldBeTrue("for as long as the setting is set");
        (await NearAsync(number, null, Now, tubes)).ShouldBeFalse("no old tubes");
        (await NearAsync("1000012352", Switched, Now, tubes)).ShouldBeFalse("a number that does not check is a mistyped one, found by no tube");
        (await NearAsync(number, Switched, Now, [])).ShouldBeFalse("no old tube is one slip away");
        (await NearAsync(number, Switched, Now, [Tube("1000012346", Switched.AddMinutes(1))])).ShouldBeFalse("a tube made since is not an old tube");

        foreach (var status in new[] { SampleStatus.Cancelled, SampleStatus.Rejected, SampleStatus.Completed, SampleStatus.Pending })
        {
            var done = Tube("1000012346", Switched.AddDays(-2));
            done.Status = status;
            (await NearAsync(number, Switched, Now, [done])).ShouldBeFalse($"an old tube that is {status} is not in the lab");
        }

        foreach (var status in new[] { SampleStatus.Collected, SampleStatus.Received, SampleStatus.InProcess })
        {
            var inLab = Tube("1000012346", Switched.AddDays(-2));
            inLab.Status = status;
            (await NearAsync(number, Switched, Now, [inLab])).ShouldBeTrue($"an old tube that is {status} is in the lab");
        }

        // A neighbour swap is a slip too.
        (await NearAsync(number, Switched, Now, [Tube("1000012432", Switched.AddDays(-2))])).ShouldBeTrue();
    }

    [Fact]
    public void A_result_for_a_tube_near_an_old_one_is_held_with_a_notice_the_pathologist_sees()
    {
        var decision = AutoValidationPolicy.Evaluate(new AutoValidationInput(
            LabResultType.Numeric, ResultFlag.Normal, TestAllowsAutoValidation: true, InstrumentAllowsAutoValidation: true, QcAcceptedToday: true,
            new DeltaOutcome(4.0m, Now.AddDays(-1), 5.0m, false), InstrumentFlags: null)
        { TubeNearOldTube = true });

        decision.Approved.ShouldBeFalse();
        decision.Reasons.ShouldBe([TubeNumbers.NearOldTubeNotice]);
        AutoValidationPolicy.IsTubeNumberNotice(TubeNumbers.NearOldTubeNotice).ShouldBeTrue();
        AutoValidationPolicy.IsTubeNumberNotice(TubeNumbers.NoCheckDigitNotice).ShouldBeTrue();
        AutoValidationPolicy.IsTubeNumberNotice("Today's QC failed.").ShouldBeFalse();
    }

    [Fact]
    public void A_result_held_with_a_tube_number_notice_says_so_and_one_held_for_another_reason_does_not()
    {
        var result = Result(LabResultStatus.Entered);
        result.HoldForReview([TubeNumbers.NoCheckDigitNotice]);
        result.CarriesTubeNumberNotice.ShouldBeTrue();

        result.HoldForReview(["Auto-validation is switched off for this test.", TubeNumbers.NearOldTubeNotice]);
        result.CarriesTubeNumberNotice.ShouldBeTrue();

        result.HoldForReview(["Auto-validation is switched off for this test."]);
        result.CarriesTubeNumberNotice.ShouldBeFalse();
    }

    /// <summary>The doubt is about the tube, not the value: typing a value on the sheet does not settle it.</summary>
    [Fact]
    public void A_value_typed_in_again_keeps_the_tube_number_notice_and_drops_the_other_reasons()
    {
        var result = Result(LabResultStatus.Entered);
        result.HoldForReview(["Auto-validation is switched off for this test.", TubeNumbers.NearOldTubeNotice]);

        result.Record(Capture("4.1", 4.1m), UserId, Now).IsSuccess.ShouldBeTrue();

        result.HeldReasons.ShouldBe([TubeNumbers.NearOldTubeNotice]);
        result.CarriesTubeNumberNotice.ShouldBeTrue();

        result.HoldForReview(["Auto-validation is switched off for this test."]);
        result.Record(Capture("4.2", 4.2m), UserId, Now).IsSuccess.ShouldBeTrue();
        result.HeldReasons.ShouldBeEmpty();
    }

    /// <summary>
    /// The notice is per tube: a value HC360 calculates from an analyser's results on the tube carries only the formula's
    /// note, yet needs the same acknowledgement (every Entered result of a noticed tube does, no result of another tube).
    /// </summary>
    [Fact]
    public void Every_entered_result_on_a_tube_with_a_notice_needs_the_acknowledgement_a_calculated_one_too()
    {
        var tube = Guid.CreateVersion7();
        IReadOnlySet<Guid> noticedTubes = new HashSet<Guid> { tube };
        var calculated = Result(LabResultStatus.Entered);
        calculated.SampleId = tube;
        calculated.HoldForReview(["Calculated: Total protein - Albumin."]);

        calculated.CarriesTubeNumberNotice.ShouldBeFalse("its own reasons name only the formula");
        LabResultService.HasTubeNumberNotice(calculated, noticedTubes).ShouldBeTrue("its tube carries the notice");

        var typed = Result(LabResultStatus.Entered);
        typed.SampleId = tube;
        LabResultService.HasTubeNumberNotice(typed, noticedTubes).ShouldBeTrue();

        var elsewhere = Result(LabResultStatus.Entered);
        elsewhere.SampleId = Guid.CreateVersion7();
        LabResultService.HasTubeNumberNotice(elsewhere, noticedTubes).ShouldBeFalse("another tube");

        var verified = Result(LabResultStatus.Verified);
        verified.SampleId = tube;
        LabResultService.HasTubeNumberNotice(verified, noticedTubes).ShouldBeFalse("nothing is left to verify");

        var own = Result(LabResultStatus.Entered);
        own.HoldForReview([TubeNumbers.NoCheckDigitNotice]);
        LabResultService.HasTubeNumberNotice(own, new HashSet<Guid>()).ShouldBeTrue("its own notice");
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static Task<bool> NearAsync(string number, DateTimeOffset? since, DateTimeOffset now, LabSample[] tubes) =>
        TubeNumbers.NearOldTubeAsync(number, since,
            condition => Task.FromResult(tubes.AsQueryable().Any((Expression<Func<LabSample, bool>>)condition)));

    private static LabSample Tube(string number, DateTimeOffset createdAt)
    {
        var tube = Sample(SampleStatus.Collected, LabSection.Hematology);
        tube.Barcode = number;
        tube.CreatedAt = createdAt;
        return tube;
    }
}
