using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Rostering;
using HyFib.HealthCare360.Modules.HR.Services;

namespace HyFib.HealthCare360.Modules.HR.Tests;

public sealed class RosterPeriodTests
{
    private static readonly Guid Facility = Guid.NewGuid();
    private static readonly Guid Icu = Guid.NewGuid();
    private static readonly Guid Ward = Guid.NewGuid();
    private static readonly DateOnly December = new(2026, 12, 1);
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 10, 0, 0, TimeSpan.Zero);

    private static RosterPeriod Period(Guid? department, DateOnly from, DateOnly to, RosterPeriodStatus status = RosterPeriodStatus.Draft) =>
        new() { FacilityId = Facility, DepartmentId = department, FromDate = from, ToDate = to, Name = "ICU — December 2026", Status = status };

    [Fact]
    public void A_cell_belongs_to_its_departments_period_before_the_whole_facilitys()
    {
        var icu = Period(Icu, December, December.AddDays(30));
        var facility = Period(null, December.AddDays(31), December.AddDays(61));

        RosterPeriodRules.For([icu, facility], Facility, Icu, December.AddDays(3)).ShouldBe(icu);
        RosterPeriodRules.For([icu, facility], Facility, Ward, December.AddDays(3)).ShouldBeNull();
        RosterPeriodRules.For([icu, facility], Facility, Ward, December.AddDays(40)).ShouldBe(facility);
        RosterPeriodRules.For([icu, facility], Facility, null, December.AddDays(40)).ShouldBe(facility);
        RosterPeriodRules.For([icu, facility], Guid.NewGuid(), Icu, December.AddDays(3)).ShouldBeNull("another facility's period plans none of this one's staff");
        RosterPeriodRules.For([icu], Facility, Icu, December.AddDays(31)).ShouldBeNull("a day no period covers keeps the roster as it was before periods");
    }

    [Fact]
    public void Two_periods_clash_only_on_a_shared_day_of_the_same_department_or_the_whole_facility()
    {
        var icu = Period(Icu, December, December.AddDays(30));

        RosterPeriodRules.Clash(icu, Icu, December.AddDays(30), December.AddDays(40)).ShouldBeTrue();
        RosterPeriodRules.Clash(icu, Ward, December, December.AddDays(30)).ShouldBeFalse("each department plans its own month");
        RosterPeriodRules.Clash(icu, null, December.AddDays(10), December.AddDays(12)).ShouldBeTrue("a whole-facility period shares no day with a department's");
        RosterPeriodRules.Clash(icu, Icu, December.AddDays(31), December.AddDays(61)).ShouldBeFalse();
    }

    [Fact]
    public void A_period_is_published_from_draft_and_locked_once_published()
    {
        var period = Period(Icu, December, December.AddDays(30));
        var publisher = Guid.NewGuid();

        period.Lock(publisher, Now).Error!.Code.ShouldBe("roster.period_not_published");
        period.Publish(publisher, Now).IsSuccess.ShouldBeTrue();
        (period.Status, period.PublishedBy, period.PublishedAt, period.IsLive).ShouldBe((RosterPeriodStatus.Published, (Guid?)publisher, (DateTimeOffset?)Now, true));
        period.Publish(publisher, Now).Error!.Code.ShouldBe("roster.period_not_draft");

        period.Lock(publisher, Now.AddDays(40)).IsSuccess.ShouldBeTrue();
        (period.Status, period.LockedAt).ShouldBe((RosterPeriodStatus.Locked, (DateTimeOffset?)Now.AddDays(40)));
        period.Lock(publisher, Now.AddDays(41)).Error!.Code.ShouldBe("roster.period_not_published");
        period.LockedError().Code.ShouldBe(RosterPeriodRules.LockedCode);
    }

    [Fact]
    public void A_draft_period_is_not_live()
    {
        Period(Icu, December, December.AddDays(30)).IsLive.ShouldBeFalse();
        Period(Icu, December, December.AddDays(30), RosterPeriodStatus.Locked).IsLive.ShouldBeTrue();
    }

    [Fact]
    public void A_revision_describes_a_cell_by_its_shifts_in_order_of_start()
    {
        var morning = new Shift { Code = "MOR", StartTime = new TimeOnly(7, 0), EndTime = new TimeOnly(14, 0) };
        var night = new Shift { Code = "NGT", StartTime = new TimeOnly(21, 0), EndTime = new TimeOnly(7, 0) };
        var shifts = new Dictionary<Guid, Shift> { [morning.Id] = morning, [night.Id] = night };

        RosterService.Describe([(night.Id, false), (morning.Id, false)], shifts).ShouldBe("MOR + NGT");
        RosterService.Describe([(null, true)], shifts).ShouldBe("Week off");
        RosterService.Describe([], shifts).ShouldBeNull();
    }

    [Fact]
    public void Only_a_reason_of_ten_characters_answers_for_a_change_to_a_published_roster()
    {
        RosterService.HasReason("Sick call").ShouldBeFalse();
        RosterService.HasReason("  Covering Priya's sick leave ").ShouldBeTrue();
        RosterService.ReasonRequired([Period(Icu, December, December.AddDays(30), RosterPeriodStatus.Published)]).Code
            .ShouldBe(RosterPeriodRules.ReasonRequiredCode);
    }

    [Fact]
    public void A_period_is_named_by_its_month_or_its_dates()
    {
        RosterPeriodService.DefaultName("ICU", December, December.AddDays(30)).ShouldBe("ICU — December 2026");
        RosterPeriodService.DefaultName(null, December.AddDays(6), December.AddDays(19)).ShouldBe("All departments — 07 Dec – 20 Dec 2026");
    }

    [Fact]
    public void A_structural_conflict_is_never_saved_while_a_rule_waits_for_publishing()
    {
        RosterConflictKind.OverlappingShifts.IsStructural().ShouldBeTrue();
        RosterConflictKind.NotEmployed.IsStructural().ShouldBeTrue();
        RosterConflictKind.InsufficientRest.IsStructural().ShouldBeFalse();
        RosterConflictKind.RegistrationLapsed.IsStructural().ShouldBeFalse();
    }

    [Fact]
    public void A_period_request_covers_at_most_62_days_and_ends_after_it_starts()
    {
        var validator = new CreateRosterPeriodRequestValidator();

        validator.Validate(new CreateRosterPeriodRequest(Icu, December, December.AddDays(30), null)).IsValid.ShouldBeTrue();
        validator.Validate(new CreateRosterPeriodRequest(Icu, December, December.AddDays(-1), null)).IsValid.ShouldBeFalse();
        validator.Validate(new CreateRosterPeriodRequest(null, December, December.AddDays(62), null)).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void Publishing_with_a_reason_needs_ten_characters()
    {
        var validator = new PublishRosterPeriodRequestValidator();

        validator.Validate(new PublishRosterPeriodRequest(12, null)).IsValid.ShouldBeTrue();
        validator.Validate(new PublishRosterPeriodRequest(12, "ok")).IsValid.ShouldBeFalse();
        validator.Validate(new PublishRosterPeriodRequest(12, "Two nurses on leave, agency booked")).IsValid.ShouldBeTrue();
    }
}
