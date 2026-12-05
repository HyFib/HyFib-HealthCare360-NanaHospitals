using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Rostering;
using HyFib.HealthCare360.Modules.HR.Services;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// The roster rules HR sets per facility and staff category (ROS-03): the minimum rest between duties, the most hours a day
/// and a week, the most nights in a row, leave and lapsed registrations, each a warning or a block.
/// </summary>
public sealed class RosterRulesTests
{
    private static readonly Guid Nurse = Guid.NewGuid();
    private static readonly Guid Doctor = Guid.NewGuid();
    private static readonly DateOnly Monday = new(2026, 10, 5);
    private static readonly Guid EarlyId = Guid.NewGuid();
    private static readonly Guid LateId = Guid.NewGuid();
    private static readonly Guid DayId = Guid.NewGuid();
    private static readonly Guid LongId = Guid.NewGuid();
    private static readonly Guid NightId = Guid.NewGuid();
    private static readonly ShiftTimes Early = new(new TimeOnly(7, 0), new TimeOnly(14, 0), 0, 10, 180, 360, 30);
    private static readonly ShiftTimes Late = new(new TimeOnly(14, 0), new TimeOnly(21, 0), 0, 10, 180, 360, 30);
    private static readonly ShiftTimes Day8 = new(new TimeOnly(8, 0), new TimeOnly(16, 0), 0, 10, 240, 420, 30);
    private static readonly ShiftTimes Long = new(new TimeOnly(8, 0), new TimeOnly(20, 0), 0, 10, 360, 660, 30);
    private static readonly ShiftTimes Night = new(new TimeOnly(21, 0), new TimeOnly(7, 0), 30, 10, 240, 510, 30);

    private static readonly RosterRules NoLimits = RosterRules.Default with { MaxHoursPerDay = null, MaxHoursPerWeek = null, MaxConsecutiveNights = null };

    private static readonly Dictionary<Guid, EmploymentWindow> Employed = new()
    {
        [Nurse] = new(new DateOnly(2025, 1, 1), null, true),
        [Doctor] = new(new DateOnly(2025, 1, 1), null, true),
    };

    private static RosterAssignment Cell(int dayOffset, Guid shiftId, ShiftTimes shift, Guid? employee = null) =>
        new(employee ?? Nurse, Monday.AddDays(dayOffset), shiftId, shift, false, shiftId == NightId);

    private static RosterAssignment[] Days(int from, int count, Guid shiftId, ShiftTimes shift) =>
        [.. Enumerable.Range(from, count).Select(d => Cell(d, shiftId, shift))];

    private static IReadOnlyList<RosterConflict> Detect(
        IReadOnlyList<RosterAssignment> proposed,
        RosterRules? rules,
        IReadOnlyList<RosterAssignment>? existing = null,
        IReadOnlySet<(Guid, DateOnly)>? leave = null,
        IReadOnlyDictionary<Guid, IReadOnlyList<Credential>>? registrations = null) =>
        RosterConflictDetector.Detect(proposed, existing ?? [], Employed, leave ?? new HashSet<(Guid, DateOnly)>(), registrations: registrations,
            rules: rules is null ? null : _ => rules);

    [Fact]
    public void With_no_rules_set_the_defaults_are_the_Shops_and_Establishments_Act_limits_as_warnings()
    {
        var rules = RosterRules.Default;

        (rules.MinimumRestHours, rules.MaxHoursPerDay, rules.MaxHoursPerWeek, rules.MaxConsecutiveNights).ShouldBe((8, (int?)8, (int?)48, (int?)4));
        new[] { rules.RestSeverity, rules.DailySeverity, rules.WeeklySeverity, rules.NightsSeverity, rules.LeaveSeverity, rules.RegistrationSeverity }
            .ShouldAllBe(s => s == RuleSeverity.Warn);
    }

    [Fact]
    public void Without_rules_only_the_checks_from_before_rules_could_be_set_apply()
    {
        Detect(Days(0, 7, LongId, Long), rules: null).ShouldBeEmpty();
    }

    [Fact]
    public void A_twelve_hour_day_is_a_warning_under_the_default_rules()
    {
        var conflict = Detect([Cell(0, LongId, Long)], RosterRules.Default).ShouldHaveSingleItem();

        (conflict.Kind, conflict.Severity, conflict.Date).ShouldBe((RosterConflictKind.ExcessDailyHours, ConflictSeverity.Warning, Monday));
        conflict.Message.ShouldBe("12 hours of duty on this day (limit 8).");
    }

    [Fact]
    public void An_eight_hour_day_is_within_the_default_rules()
    {
        Detect([Cell(0, DayId, Day8)], RosterRules.Default).ShouldBeEmpty();
    }

    [Fact]
    public void A_double_duty_counts_both_shifts_toward_the_day()
    {
        var conflict = Detect([Cell(0, EarlyId, Early), Cell(0, LateId, Late)], RosterRules.Default).ShouldHaveSingleItem();

        conflict.Kind.ShouldBe(RosterConflictKind.ExcessDailyHours);
        conflict.Message.ShouldStartWith("14 hours");
    }

    [Fact]
    public void Hours_are_net_of_the_shifts_break()
    {
        // 21:00 to 07:00 is 10 hours, 9.5 of them on duty.
        Detect([Cell(0, NightId, Night)], RosterRules.Default with { MaxHoursPerDay = 9 }).ShouldHaveSingleItem().Message.ShouldStartWith("9.5 hours");
        Detect([Cell(0, NightId, Night)], RosterRules.Default with { MaxHoursPerDay = 10 }).ShouldBeEmpty();
    }

    [Fact]
    public void Forty_eight_hours_in_a_week_is_allowed_and_more_is_a_warning_on_the_last_day_changed()
    {
        Detect(Days(0, 6, DayId, Day8), RosterRules.Default).ShouldBeEmpty();

        var conflict = Detect(Days(0, 7, DayId, Day8), RosterRules.Default).ShouldHaveSingleItem();

        (conflict.Kind, conflict.Severity, conflict.Date).ShouldBe((RosterConflictKind.ExcessWeeklyHours, ConflictSeverity.Warning, Monday.AddDays(6)));
        conflict.Message.ShouldBe("56 hours of duty in the week from 05 Oct (limit 48).");
    }

    [Fact]
    public void A_week_runs_from_Monday_to_Sunday()
    {
        // Ten days in a row, Tuesday to the next Thursday: 48 hours in the first week and 32 in the second.
        Detect(Days(1, 10, DayId, Day8), RosterRules.Default).ShouldBeEmpty();
        RosterConflictDetector.WeekStart(new DateOnly(2026, 10, 11)).ShouldBe(Monday);
        RosterConflictDetector.WeekStart(Monday).ShouldBe(Monday);
    }

    [Fact]
    public void Existing_duties_count_toward_the_week_but_an_old_breach_alone_is_not_reported()
    {
        var conflict = Detect([Cell(6, DayId, Day8)], RosterRules.Default, existing: Days(0, 6, DayId, Day8)).ShouldHaveSingleItem();
        (conflict.Kind, conflict.Date).ShouldBe((RosterConflictKind.ExcessWeeklyHours, Monday.AddDays(6)));

        Detect([Cell(7, DayId, Day8)], RosterRules.Default, existing: Days(0, 7, DayId, Day8)).ShouldBeEmpty();
    }

    [Fact]
    public void More_nights_in_a_row_than_the_limit_is_reported_on_the_first_night_past_it()
    {
        Detect(Days(0, 4, NightId, Night), NoLimits with { MaxConsecutiveNights = 4 }).ShouldBeEmpty();

        var conflict = Detect(Days(0, 5, NightId, Night), NoLimits with { MaxConsecutiveNights = 4 }).ShouldHaveSingleItem();

        (conflict.Kind, conflict.Severity, conflict.Date).ShouldBe((RosterConflictKind.ConsecutiveNights, ConflictSeverity.Warning, Monday.AddDays(4)));
        conflict.Message.ShouldBe("5 nights in a row from 05 Oct (limit 4).");
    }

    [Fact]
    public void A_night_off_ends_the_run()
    {
        Detect([.. Days(0, 4, NightId, Night), .. Days(5, 4, NightId, Night)], NoLimits with { MaxConsecutiveNights = 4 }).ShouldBeEmpty();
    }

    [Fact]
    public void Existing_nights_count_toward_the_run_it_extends_but_not_a_run_the_change_does_not_touch()
    {
        var rules = NoLimits with { MaxConsecutiveNights = 4 };

        Detect([Cell(4, NightId, Night)], rules, existing: Days(0, 4, NightId, Night)).ShouldHaveSingleItem().Date.ShouldBe(Monday.AddDays(4));
        Detect([Cell(14, DayId, Day8)], rules, existing: Days(0, 6, NightId, Night)).ShouldBeEmpty();
    }

    [Fact]
    public void A_day_shift_does_not_count_as_a_night()
    {
        // Two nights, a day duty the morning after, then two more nights: two runs of two, not one of five.
        Detect([.. Days(0, 2, NightId, Night), Cell(2, DayId, Day8), .. Days(3, 2, NightId, Night)], NoLimits with { MaxConsecutiveNights = 2, MinimumRestHours = 0 })
            .ShouldBeEmpty();
    }

    [Fact]
    public void An_empty_limit_is_not_checked()
    {
        Detect(Days(0, 7, LongId, Long), NoLimits).ShouldBeEmpty();
        Detect(Days(0, 10, NightId, Night), NoLimits).ShouldBeEmpty();
    }

    [Fact]
    public void The_minimum_rest_is_the_one_the_rules_set()
    {
        // A late duty ending at 21:00, then an early one at 07:00: ten hours' rest.
        RosterAssignment[] lateThenEarly = [Cell(0, LateId, Late), Cell(1, EarlyId, Early)];

        Detect(lateThenEarly, RosterRules.Default).ShouldBeEmpty();

        var conflict = Detect(lateThenEarly, RosterRules.Default with { MinimumRestHours = 11 }).ShouldHaveSingleItem();
        (conflict.Kind, conflict.Severity, conflict.Date).ShouldBe((RosterConflictKind.InsufficientRest, ConflictSeverity.Warning, Monday.AddDays(1)));
        conflict.Message.ShouldBe("Only 10 hours of rest after the previous duty (minimum 11).");
    }

    [Fact]
    public void A_rule_set_to_block_is_an_error()
    {
        Detect([Cell(0, LongId, Long)], RosterRules.Default with { DailySeverity = RuleSeverity.Block })
            .ShouldHaveSingleItem().Severity.ShouldBe(ConflictSeverity.Error);
        Detect(Days(0, 7, DayId, Day8), RosterRules.Default with { WeeklySeverity = RuleSeverity.Block })
            .ShouldHaveSingleItem().Severity.ShouldBe(ConflictSeverity.Error);
        Detect(Days(0, 3, NightId, Night), NoLimits with { MaxConsecutiveNights = 2, NightsSeverity = RuleSeverity.Block })
            .ShouldHaveSingleItem().Severity.ShouldBe(ConflictSeverity.Error);
        Detect([Cell(0, LateId, Late), Cell(1, EarlyId, Early)], RosterRules.Default with { MinimumRestHours = 12, RestSeverity = RuleSeverity.Block })
            .ShouldHaveSingleItem().Severity.ShouldBe(ConflictSeverity.Error);
    }

    [Fact]
    public void A_block_is_not_structural_so_a_draft_can_hold_it_until_publishing()
    {
        var conflict = Detect([Cell(0, LongId, Long)], RosterRules.Default with { DailySeverity = RuleSeverity.Block }).ShouldHaveSingleItem();

        conflict.Kind.IsStructural().ShouldBeFalse();
        RosterConflictKind.OverlappingShifts.IsStructural().ShouldBeTrue();
    }

    [Fact]
    public void Leave_can_be_set_to_block()
    {
        var leave = new HashSet<(Guid, DateOnly)> { (Nurse, Monday) };

        Detect([Cell(0, DayId, Day8)], RosterRules.Default, leave: leave).ShouldHaveSingleItem().Severity.ShouldBe(ConflictSeverity.Warning);
        var blocked = Detect([Cell(0, DayId, Day8)], RosterRules.Default with { LeaveSeverity = RuleSeverity.Block }, leave: leave).ShouldHaveSingleItem();
        (blocked.Kind, blocked.Severity).ShouldBe((RosterConflictKind.OnLeave, ConflictSeverity.Error));
    }

    [Fact]
    public void A_lapsed_registration_needs_a_reason_unless_the_rules_block_it()
    {
        var registration = new Credential { Type = CredentialType.NursingCouncil, Name = "Tamil Nadu Nurses and Midwives Council", Number = "N-778" };
        registration.SetValidity(Monday.AddYears(-5), Monday.AddDays(-3));
        var registrations = new Dictionary<Guid, IReadOnlyList<Credential>> { [Nurse] = [registration] };

        Detect([Cell(0, DayId, Day8)], RosterRules.Default, registrations: registrations).ShouldHaveSingleItem().Severity.ShouldBe(ConflictSeverity.Override);
        Detect([Cell(0, DayId, Day8)], RosterRules.Default with { RegistrationSeverity = RuleSeverity.Block }, registrations: registrations)
            .ShouldHaveSingleItem().Severity.ShouldBe(ConflictSeverity.Error);
    }

    [Fact]
    public void Each_employee_is_judged_by_their_own_rules()
    {
        var conflicts = RosterConflictDetector.Detect(
            [Cell(0, LongId, Long), Cell(0, LongId, Long, Doctor)], [], Employed, new HashSet<(Guid, DateOnly)>(),
            rules: id => id == Doctor ? RosterRules.Default with { MaxHoursPerDay = 12 } : RosterRules.Default with { DailySeverity = RuleSeverity.Block });

        var conflict = conflicts.ShouldHaveSingleItem();
        (conflict.EmployeeId, conflict.Severity).ShouldBe((Nurse, ConflictSeverity.Error));
    }

    [Fact]
    public void A_categorys_own_rules_win_over_the_facilitys_rules_for_everyone()
    {
        var facility = Guid.NewGuid();
        var otherFacility = Guid.NewGuid();
        RosterRuleSet[] sets =
        [
            new() { FacilityId = facility, Category = null, MinimumRestHours = 10 },
            new() { FacilityId = facility, Category = StaffCategory.Nursing, MinimumRestHours = 12, DailySeverity = RuleSeverity.Block },
            new() { FacilityId = otherFacility, Category = StaffCategory.Medical, MinimumRestHours = 6 },
        ];

        RosterRuleBook.Resolve(sets, facility, StaffCategory.Nursing).ShouldBe(RosterRules.Default with { MinimumRestHours = 12, DailySeverity = RuleSeverity.Block });
        RosterRuleBook.Resolve(sets, facility, StaffCategory.Medical).MinimumRestHours.ShouldBe(10);
        RosterRuleBook.Resolve(sets, facility, category: null).MinimumRestHours.ShouldBe(10);
        RosterRuleBook.Resolve(sets, otherFacility, StaffCategory.Nursing).ShouldBe(RosterRules.Default);
        RosterRuleBook.Resolve([], facility, StaffCategory.Nursing).ShouldBe(RosterRules.Default);
    }

    [Fact]
    public void The_rules_look_far_enough_either_side_of_a_change_for_the_longest_run_of_nights()
    {
        RosterRules.Default.ContextDays.ShouldBe(7);
        (RosterRules.Default with { MaxConsecutiveNights = 10 }).ContextDays.ShouldBe(11);
    }

    [Theory]
    [InlineData(25, 12, 60, 4, false)]
    [InlineData(-1, 12, 60, 4, false)]
    [InlineData(11, 0, 60, 4, false)]
    [InlineData(11, 12, 169, 4, false)]
    [InlineData(11, 12, 60, 15, false)]
    [InlineData(11, 12, 60, 4, true)]
    [InlineData(0, 24, 168, 14, true)]
    public void Rules_are_kept_within_sensible_bounds(int rest, int day, int week, int nights, bool valid)
    {
        var request = new SaveRosterRulesRequest(rest, RuleSeverity.Warn, day, RuleSeverity.Warn, week, RuleSeverity.Block, nights, RuleSeverity.Warn,
            RuleSeverity.Warn, RuleSeverity.Block, Version: null);

        new SaveRosterRulesRequestValidator().Validate(request).IsValid.ShouldBe(valid);
    }

    [Fact]
    public void A_limit_can_be_left_empty()
    {
        var request = new SaveRosterRulesRequest(8, RuleSeverity.Warn, null, RuleSeverity.Warn, null, RuleSeverity.Warn, null, RuleSeverity.Warn,
            RuleSeverity.Warn, RuleSeverity.Warn, Version: 3);

        new SaveRosterRulesRequestValidator().Validate(request).IsValid.ShouldBeTrue();
    }
}
