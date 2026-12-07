using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Overtime;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>The overtime terms by effective date, their ranges, and the validators of the overtime requests.</summary>
public sealed class OvertimePolicyTests
{
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    // 22:00 UTC on 24 November is already 25 November in India: the validators read the hospital's day.
    private static readonly TimeProvider Time = new FixedTime(new DateTimeOffset(2026, 11, 24, 22, 0, 0, TimeSpan.Zero));
    private static readonly DateOnly Today = new(2026, 11, 25);

    private static OvertimePolicy Policy(DateOnly from, decimal hours = 200m, decimal rate = 1.5m, int block = 15, int within = 3) => new()
    {
        EffectiveFrom = from,
        StandardMonthlyHours = hours,
        RateMultiplier = rate,
        BlockMinutes = block,
        ApplyWithinDays = within,
    };

    // ---- Terms in force --------------------------------------------------------------------------------------------------

    [Fact]
    public void The_defaults_are_twice_the_wage_over_208_hours_in_half_hours_within_a_week()
    {
        var terms = OvertimeTerms.Default;

        terms.StandardMonthlyHours.ShouldBe(208m);
        terms.RateMultiplier.ShouldBe(2.0m);
        terms.BlockMinutes.ShouldBe(30);
        terms.ApplyWithinDays.ShouldBe(7);
        terms.StandardDayMinutes.ShouldBe(480);
        terms.Problem().ShouldBeNull();
    }

    [Fact]
    public void The_standard_day_is_the_months_hours_over_26_days_rounded()
    {
        (OvertimeTerms.Default with { StandardMonthlyHours = 200m }).StandardDayMinutes.ShouldBe(462);
        (OvertimeTerms.Default with { StandardMonthlyHours = 191m }).StandardDayMinutes.ShouldBe(441);
    }

    [Fact]
    public void Without_a_policy_the_defaults_are_in_force()
    {
        OvertimeTerms.InForce([], new DateOnly(2026, 11, 1)).ShouldBe(OvertimeTerms.Default);
    }

    [Fact]
    public void The_latest_policy_on_or_before_the_date_is_in_force()
    {
        var policies = new[]
        {
            Policy(new DateOnly(2026, 12, 1), hours: 190m),
            Policy(new DateOnly(2026, 4, 1), hours: 200m),
            Policy(new DateOnly(2027, 4, 1), hours: 180m),
        };

        OvertimeTerms.InForce(policies, new DateOnly(2026, 3, 31)).ShouldBe(OvertimeTerms.Default);
        OvertimeTerms.InForce(policies, new DateOnly(2026, 4, 1)).StandardMonthlyHours.ShouldBe(200m);
        OvertimeTerms.InForce(policies, new DateOnly(2026, 11, 30)).StandardMonthlyHours.ShouldBe(200m);
        OvertimeTerms.InForce(policies, new DateOnly(2026, 12, 1)).StandardMonthlyHours.ShouldBe(190m);
        OvertimeTerms.InForce(policies, new DateOnly(2030, 1, 1)).StandardMonthlyHours.ShouldBe(180m);
    }

    [Fact]
    public void A_policy_carries_all_its_terms()
    {
        var terms = OvertimeTerms.InForce([Policy(new DateOnly(2026, 4, 1))], new DateOnly(2026, 5, 1));

        terms.ShouldBe(new OvertimeTerms(200m, 1.5m, 15, 3));
    }

    // ---- Ranges ----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(99.9, 2.0, 30, 7, false)]
    [InlineData(100, 2.0, 30, 7, true)]
    [InlineData(300, 2.0, 30, 7, true)]
    [InlineData(300.1, 2.0, 30, 7, false)]
    [InlineData(208, 0.9, 30, 7, false)]
    [InlineData(208, 1.0, 30, 7, true)]
    [InlineData(208, 4.0, 30, 7, true)]
    [InlineData(208, 4.1, 30, 7, false)]
    [InlineData(208, 2.0, 20, 7, false)]
    [InlineData(208, 2.0, 1, 7, true)]
    [InlineData(208, 2.0, 60, 7, true)]
    [InlineData(208, 2.0, 120, 7, false)]
    [InlineData(208, 2.0, 30, -1, false)]
    [InlineData(208, 2.0, 30, 0, true)]
    [InlineData(208, 2.0, 30, 31, true)]
    [InlineData(208, 2.0, 30, 32, false)]
    public void The_terms_have_ranges(double hours, double rate, int block, int within, bool valid)
    {
        var terms = new OvertimeTerms((decimal)hours, (decimal)rate, block, within);
        var request = new AddOvertimePolicyRequest(new DateOnly(2026, 12, 1), (decimal)hours, (decimal)rate, block, within, null);

        (terms.Problem() is null).ShouldBe(valid);
        new AddOvertimePolicyRequestValidator().Validate(request).IsValid.ShouldBe(valid);
    }

    [Fact]
    public void A_policy_starts_on_the_first_of_a_month()
    {
        new AddOvertimePolicyRequestValidator().Validate(new AddOvertimePolicyRequest(new DateOnly(2026, 12, 1), 208m, 2m, 30, 7, null)).IsValid.ShouldBeTrue();
        new AddOvertimePolicyRequestValidator().Validate(new AddOvertimePolicyRequest(new DateOnly(2026, 12, 15), 208m, 2m, 30, 7, null)).IsValid.ShouldBeFalse();
    }

    // ---- Validators ------------------------------------------------------------------------------------------------------

    private static RaiseOvertimeRequest Application(
        DateOnly? workDate = null,
        TimeOnly? start = null,
        TimeOnly? end = null,
        OvertimeLocation location = OvertimeLocation.OnPremises,
        string? place = null,
        string reason = "Emergency theatre case ran long") =>
        new(workDate ?? Today, start ?? new TimeOnly(18, 0), end ?? new TimeOnly(21, 0), OvertimeCategory.Procedure, location, place, reason);

    [Fact]
    public void A_complete_application_is_valid()
    {
        new RaiseOvertimeRequestValidator(Time).Validate(Application()).IsValid.ShouldBeTrue();
        new RaiseOvertimeRequestValidator(Time).Validate(Application(location: OvertimeLocation.OffPremises, place: "Camp site")).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void The_application_day_is_read_from_the_hospitals_clock()
    {
        var validator = new RaiseOvertimeRequestValidator(Time);

        validator.Validate(Application(workDate: Today.AddDays(31))).IsValid.ShouldBeTrue();
        validator.Validate(Application(workDate: Today.AddDays(32))).IsValid.ShouldBeFalse();
        validator.Validate(Application(workDate: Today.AddDays(-31))).IsValid.ShouldBeTrue();
        validator.Validate(Application(workDate: Today.AddDays(-32))).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void An_application_needs_a_reason_a_place_when_away_and_different_times()
    {
        var validator = new RaiseOvertimeRequestValidator(Time);

        validator.Validate(Application(reason: "short")).Errors.ShouldContain(e => e.PropertyName == "Reason");
        validator.Validate(Application(reason: "")).IsValid.ShouldBeFalse();
        validator.Validate(Application(location: OvertimeLocation.OffPremises)).Errors.ShouldContain(e => e.PropertyName == "Place");
        validator.Validate(Application(start: new TimeOnly(9, 0), end: new TimeOnly(9, 0))).IsValid.ShouldBeFalse();
        validator.Validate(Application(place: new string('x', 201))).Errors.ShouldContain(e => e.PropertyName == "Place");
        validator.Validate(Application(reason: new string('x', 501))).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void An_application_on_behalf_names_the_employee()
    {
        var validator = new RaiseOvertimeOnBehalfRequestValidator(Time);
        var request = new RaiseOvertimeOnBehalfRequest(Guid.NewGuid(), Today, new TimeOnly(18, 0), new TimeOnly(21, 0), OvertimeCategory.Camp, OvertimeLocation.OnPremises, null, "Medical camp setup");

        validator.Validate(request).IsValid.ShouldBeTrue();
        validator.Validate(request with { EmployeeId = Guid.Empty }).Errors.ShouldContain(e => e.PropertyName == "EmployeeId");
    }

    [Fact]
    public void A_rejection_gives_a_reason_of_at_least_ten_characters_and_an_approval_may_have_a_note()
    {
        var reject = new OvertimeRejectRequestValidator();

        reject.Validate(new OvertimeRejectRequest("The case was in hours")).IsValid.ShouldBeTrue();
        reject.Validate(new OvertimeRejectRequest("no")).IsValid.ShouldBeFalse();
        reject.Validate(new OvertimeRejectRequest("")).IsValid.ShouldBeFalse();

        var approve = new OvertimeApproveRequestValidator();
        approve.Validate(new OvertimeApproveRequest(null)).IsValid.ShouldBeTrue();
        approve.Validate(new OvertimeApproveRequest("Approved")).IsValid.ShouldBeTrue();
        approve.Validate(new OvertimeApproveRequest(new string('x', 501))).IsValid.ShouldBeFalse();
    }
}
