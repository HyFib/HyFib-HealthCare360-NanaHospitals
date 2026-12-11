using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Persistence;
using HyFib.HealthCare360.Modules.HR.Services;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// Approved overtime as payroll pays it (the Code on Wages, 2019, s.14): the hourly wage of the structure, the smaller of the
/// minutes approved and the minutes the reader proves in whole blocks, shared out among a day's requests in the order they start,
/// at the terms' multiple, on the structure and terms of the day worked; and what payroll is told about overtime it cannot pay as
/// it was approved. The default terms: 208 hours a month, twice the hourly wage, blocks of 30 minutes.
/// </summary>
public sealed class OvertimePayTests
{
    private static readonly DateOnly November5 = new(2026, 11, 5);
    private static readonly OvertimeTerms Terms = OvertimeTerms.Default;

    private static SalaryLineInput Basic(decimal amount) =>
        new("BASIC", "Basic Salary", SalaryComponentKind.Earning, SalaryCalculationType.Fixed, amount, 10);

    private static SalaryLineInput Head(
        string code, decimal value, WageTreatment treatment, SalaryCalculationType type = SalaryCalculationType.Fixed, SalaryComponentKind kind = SalaryComponentKind.Earning) =>
        new(code, code, kind, type, value, 20, treatment);

    private static ApprovedOvertime Request(int minutes, TimeOnly? start = null, DateOnly? on = null) =>
        new(Guid.CreateVersion7(), on ?? November5, start ?? new TimeOnly(18, 0), minutes);

    private static OvertimeDayFacts Facts(
        int proved, AttendanceFlags flags = AttendanceFlags.Overtime, bool computed = true, bool closed = false, int paidBefore = 0, decimal wage = 100m,
        OvertimeTerms? terms = null) =>
        new(computed, proved, flags, closed, paidBefore, wage, terms ?? Terms);

    // ---- The hourly wage ------------------------------------------------------------------------------------------------

    [Fact]
    public void Wages_of_20_800_a_month_are_100_rupees_an_hour_at_208_hours()
    {
        OvertimePay.HourlyWage([Basic(20_800)], 208m).ShouldBe(100m);
        OvertimePay.HourlyWage([Basic(20_800)], 260m).ShouldBe(80m);
    }

    [Fact]
    public void Pay_left_out_of_wages_counts_only_above_half_of_all_the_pay()
    {
        // ₹8,320 basic, house rent of 50 % of it (₹4,160) and ₹8,320 conveyance: ₹12,480 of the ₹20,800 is left out of wages,
        // ₹2,080 more than half, which counts as wages (s.2(y), first proviso): ₹10,400, ₹50 an hour.
        OvertimePay.HourlyWage(
            [Basic(8_320), Head("HRA", 50, WageTreatment.Excluded, SalaryCalculationType.PercentOfBasic), Head("CONV", 8_320, WageTreatment.Excluded)], 208m)
            .ShouldBe(50m);

        // Within half, what is left out adds nothing: ₹15,600 basic, ₹6,240 house rent and ₹1,600 conveyance pay ₹75 an hour.
        OvertimePay.HourlyWage(
            [Basic(15_600), Head("HRA", 40, WageTreatment.Excluded, SalaryCalculationType.PercentOfBasic), Head("CONV", 1_600, WageTreatment.Excluded)], 208m)
            .ShouldBe(75m);
    }

    [Fact]
    public void A_percentage_head_counts_as_its_share_of_the_basic()
    {
        // ₹16,000 basic and a dearness allowance of 30 % of it, in wages: ₹20,800, ₹100 an hour.
        OvertimePay.HourlyWage([Basic(16_000), Head("DA", 30, WageTreatment.Wages, SalaryCalculationType.PercentOfBasic)], 208m).ShouldBe(100m);
    }

    [Fact]
    public void The_overtime_head_pay_on_leaving_and_deductions_are_not_in_the_hourly_wage()
    {
        OvertimePay.HourlyWage(
        [
            Basic(20_800),
            Head(SalaryComponent.OvertimeCode, 5_000, WageTreatment.Wages),
            Head(SalaryComponent.LeaveEncashmentCode, 10_000, WageTreatment.PaidOnLeaving),
            Head("CANTEEN", 500, WageTreatment.Wages, kind: SalaryComponentKind.Deduction),
        ], 208m).ShouldBe(100m);
    }

    [Fact]
    public void Amounts_are_rounded_to_the_paisa_half_away_from_zero()
    {
        // ₹25,000 a month is ₹120.19 an hour (120.1923…), the rate the payslip shows and pays at: 1.5 h twice over is ₹360.57.
        var wage = OvertimePay.HourlyWage([Basic(25_000)], 208m);
        wage.ShouldBe(120.19m);
        OvertimePay.Amount(90, wage, 2.0m).ShouldBe(360.57m);

        // Half a paisa rounds up: 30 minutes at ₹100.01 is ₹50.005.
        OvertimePay.Amount(30, 100.01m, 1.0m).ShouldBe(50.01m);
    }

    // ---- One employee-day ------------------------------------------------------------------------------------------------

    [Fact]
    public void Two_requests_of_one_day_share_what_it_proves_in_the_order_they_start()
    {
        // 2 h from 18:00 and 1.5 h from 14:00, 2.5 h proved: the afternoon's 1.5 h first, then an hour of the evening's.
        var evening = Request(120, new TimeOnly(18, 0));
        var afternoon = Request(90, new TimeOnly(14, 0));

        var items = OvertimePay.PayDay([evening, afternoon], 150, 100m, Terms);

        items.Select(i => (i.RequestId, i.ApprovedMinutes, i.EvidencedMinutes, i.PaidMinutes, i.Amount)).ShouldBe(
        [
            (afternoon.RequestId, 90, 150, 90, 300m),
            (evening.RequestId, 120, 150, 60, 200m),
        ]);
    }

    [Fact]
    public void Less_proved_than_approved_is_paid_what_is_proved_in_whole_blocks()
    {
        // 3 h approved, 1 h 40 min proved: 1.5 h paid at twice ₹100, ₹300.
        var item = OvertimePay.PayDay([Request(180)], 100, 100m, Terms).ShouldHaveSingleItem();

        (item.ApprovedMinutes, item.EvidencedMinutes, item.PaidMinutes, item.HourlyWage, item.Multiplier, item.Amount).ShouldBe((180, 100, 90, 100m, 2.0m, 300m));
    }

    [Fact]
    public void More_proved_than_approved_is_paid_what_was_approved()
    {
        // Stayed on 5 h; 2 h approved.
        OvertimePay.PayDay([Request(120)], 300, 100m, Terms).ShouldHaveSingleItem().PaidMinutes.ShouldBe(120);
    }

    [Fact]
    public void A_part_block_is_not_paid()
    {
        // 59 minutes proved of an hour approved is one block of 30.
        OvertimePay.PayDay([Request(60)], 59, 100m, Terms).ShouldHaveSingleItem().PaidMinutes.ShouldBe(30);

        // 29 minutes is none, and the request is still listed, unpaid.
        var none = OvertimePay.PayDay([Request(60)], 29, 100m, Terms).ShouldHaveSingleItem();
        (none.PaidMinutes, none.Amount).ShouldBe((0, 0m));

        // In blocks of an hour, 1 h 59 min proved of 2 h approved pays an hour.
        OvertimePay.PayDay([Request(120)], 119, 100m, Terms with { BlockMinutes = 60 }).ShouldHaveSingleItem().PaidMinutes.ShouldBe(60);
    }

    [Fact]
    public void The_blocks_are_counted_on_the_days_total_not_on_each_request()
    {
        // Two requests of 45 minutes, 90 proved: three whole blocks of 30, 45 minutes each, not a block each.
        var items = OvertimePay.PayDay([Request(45, new TimeOnly(7, 0)), Request(45, new TimeOnly(18, 0))], 90, 100m, Terms);

        items.Select(i => i.PaidMinutes).ShouldBe([45, 45]);
    }

    [Fact]
    public void What_another_payroll_paid_for_the_day_is_taken_off_what_it_proves()
    {
        // The day proved 3 h, and a request of 2 h for it was paid last month: a second request of 2 h, approved late, is paid the
        // hour left, so the day is never paid more than it proves.
        var item = OvertimePay.PayDay([Request(120)], 180, 100m, Terms, paidBefore: 120).ShouldHaveSingleItem();

        (item.EvidencedMinutes, item.PaidMinutes, item.Amount).ShouldBe((60, 60, 200m));
        OvertimePay.PayDay([Request(120)], 100, 100m, Terms, paidBefore: 120).ShouldHaveSingleItem().PaidMinutes.ShouldBe(0);
    }

    [Fact]
    public void The_multiple_and_the_block_are_those_of_the_terms_given()
    {
        // 1.5 times in blocks of 15: 75 minutes of 80 proved, at ₹100 an hour, is ₹187.50.
        var item = OvertimePay.PayDay([Request(75)], 80, 100m, Terms with { RateMultiplier = 1.5m, BlockMinutes = 15 }).ShouldHaveSingleItem();

        (item.PaidMinutes, item.Multiplier, item.Amount).ShouldBe((75, 1.5m, 187.50m));
    }

    [Theory]
    [InlineData(60, 59, 30, 30)]
    [InlineData(180, 100, 30, 90)]
    [InlineData(120, 300, 30, 120)]
    [InlineData(120, 119, 60, 60)]
    [InlineData(90, 0, 30, 0)]
    public void The_reconciliation_shows_what_payroll_pays(int approved, int proved, int block, int payable)
    {
        OvertimeReconciliation.Payable(approved, proved, block).ShouldBe(payable);
        OvertimeReconciliation.Reconcile(true, proved, approved, 0, block).PayableMinutes.ShouldBe(payable);
        OvertimePay.PayDay([Request(approved)], proved, 100m, Terms with { BlockMinutes = block }).Sum(i => i.PaidMinutes).ShouldBe(payable);
    }

    // ---- A payslip's overtime ---------------------------------------------------------------------------------------------

    [Fact]
    public void Overtime_is_paid_on_the_structure_and_the_terms_in_force_on_the_day_worked()
    {
        // October's overtime approved late is paid with November's salary as October paid it: twice ₹100 an hour, where November's
        // is paid 1.5 times ₹120, under the terms and the raise from 1 November.
        OvertimePolicy[] policies =
        [
            new() { EffectiveFrom = new DateOnly(2026, 11, 1), StandardMonthlyHours = 208, RateMultiplier = 1.5m, BlockMinutes = 30, ApplyWithinDays = 7 },
        ];
        var raised = new DateOnly(2026, 11, 1);

        var slip = OvertimePay.ForPayslip([Request(120, on: November5), Request(120, on: new DateOnly(2026, 10, 30))], 2026, date => Facts(
            proved: 180,
            wage: OvertimePay.HourlyWage([Basic(date < raised ? 20_800 : 24_960)], 208m),
            terms: OvertimeTerms.InForce(policies, date)));

        slip.Items.Select(i => (i.WorkDate, i.HourlyWage, i.Multiplier, i.PaidMinutes, i.Amount)).ShouldBe(
        [
            (new DateOnly(2026, 10, 30), 100m, 2.0m, 120, 400m),
            (November5, 120m, 1.5m, 120, 360m),
        ]);
        (slip.PaidMinutes, slip.Amount).ShouldBe((240, 760m));
        slip.Warnings.ShouldBeEmpty();
    }

    [Fact]
    public void Approved_overtime_the_reader_shows_none_of_is_listed_unpaid_and_payroll_is_told()
    {
        var request = Request(120);

        var slip = OvertimePay.ForPayslip([request], 2026, _ => Facts(proved: 0, flags: AttendanceFlags.None));

        slip.Items.ShouldHaveSingleItem().ShouldBe(new OvertimePayItem(request.RequestId, November5, 120, 0, 0, 100m, 2.0m, 0m));
        slip.Warnings.ShouldBe(["Overtime approved 2 h on 05 Nov, the reader shows none: not paid."]);
    }

    [Fact]
    public void More_approved_than_proved_is_paid_what_is_proved_and_payroll_is_told()
    {
        var slip = OvertimePay.ForPayslip([Request(180)], 2026, _ => Facts(proved: 100));

        slip.PaidMinutes.ShouldBe(90);
        slip.Warnings.ShouldBe(["Overtime approved 3 h on 05 Nov, the reader shows 1.67 h: 1.5 h paid."]);
    }

    [Fact]
    public void A_day_another_payroll_paid_part_of_is_paid_the_rest_and_payroll_is_told()
    {
        var slip = OvertimePay.ForPayslip([Request(120)], 2026, _ => Facts(proved: 180, paidBefore: 120));

        slip.PaidMinutes.ShouldBe(60);
        slip.Warnings.ShouldBe(["Overtime approved 2 h on 05 Nov, the reader shows 3 h, 2 h of it paid by an earlier payroll: 1 h paid."]);
    }

    [Fact]
    public void An_ot_in_never_closed_and_an_overtime_start_not_marked_are_told()
    {
        var slip = OvertimePay.ForPayslip([Request(60)], 2026,
            _ => Facts(proved: 60, flags: AttendanceFlags.Overtime | AttendanceFlags.OvertimeUnclosed | AttendanceFlags.OvertimeStartInferred));

        slip.PaidMinutes.ShouldBe(60);
        slip.Warnings.ShouldBe(
        [
            "An OT-In on 05 Nov was never closed: correct the return time to pay it.",
            "The start of the overtime on 05 Nov was not marked with OT-In.",
        ]);
    }

    [Fact]
    public void A_day_not_worked_out_yet_is_not_paid_now_and_payroll_is_told()
    {
        var slip = OvertimePay.ForPayslip([Request(120)], 2026, _ => Facts(proved: 0, computed: false));

        slip.Items.ShouldBeEmpty();
        slip.Warnings.ShouldBe(
            ["Overtime approved 2 h on 05 Nov is not paid this month: the day's attendance has not been worked out yet. The first payroll after it is worked out pays it."]);
    }

    [Fact]
    public void A_day_of_a_closed_month_that_still_pays_nothing_is_left_out_without_a_warning()
    {
        // Its month's payroll is approved, so its attendance is final: the warning would come back every month to no purpose.
        var proved = OvertimePay.ForPayslip([Request(120)], 2026, _ => Facts(proved: 0, flags: AttendanceFlags.None, closed: true));
        var notWorkedOut = OvertimePay.ForPayslip([Request(120)], 2026, _ => Facts(proved: 0, computed: false, closed: true));

        (proved.Items.Count, proved.Warnings.Count, notWorkedOut.Items.Count, notWorkedOut.Warnings.Count).ShouldBe((0, 0, 0, 0));

        // What such a day does prove is paid.
        OvertimePay.ForPayslip([Request(120)], 2026, _ => Facts(proved: 120, closed: true)).PaidMinutes.ShouldBe(120);
    }

    [Fact]
    public void A_day_of_another_year_is_named_with_its_year()
    {
        var slip = OvertimePay.ForPayslip([Request(120, on: new DateOnly(2026, 12, 30))], 2027, _ => Facts(proved: 60));

        slip.Warnings.ShouldBe(["Overtime approved 2 h on 30 Dec 2026, the reader shows 1 h: 1 h paid."]);
    }

    [Fact]
    public void Overtime_the_morning_after_a_night_shift_is_paid_on_the_nights_attendance_with_its_other_requests()
    {
        // The night of 26 November: an hour asked for from 20:00 before it, and 2 h asked for from 6:30 on the 27th after it. Both
        // are read on the 26th, which proves 2.5 h: the evening's hour first, then 1.5 h of the morning's. Each keeps its own date.
        var night = new DateOnly(2026, 11, 26);
        var evening = Request(60, new TimeOnly(20, 0), night);
        var morning = new ApprovedOvertime(Guid.CreateVersion7(), night.AddDays(1), new TimeOnly(6, 30), 120, night);
        var read = new List<DateOnly>();

        var slip = OvertimePay.ForPayslip([morning, evening], 2026, date =>
        {
            read.Add(date);
            return Facts(proved: 150);
        });

        read.ShouldBe([night]);
        slip.Items.Select(i => (i.RequestId, i.WorkDate, i.EvidencedMinutes, i.PaidMinutes)).ShouldBe(
        [
            (evening.RequestId, night, 150, 60),
            (morning.RequestId, night.AddDays(1), 150, 90),
        ]);
        slip.Warnings.ShouldBe(["Overtime approved 3 h on 26 Nov and 27 Nov (26 Nov's attendance), the reader shows 2.5 h: 2.5 h paid."]);
    }

    [Fact]
    public void A_warning_names_the_day_asked_for_and_the_attendance_day_it_is_read_on()
    {
        var night = new DateOnly(2026, 11, 26);
        var morning = new ApprovedOvertime(Guid.CreateVersion7(), night.AddDays(1), new TimeOnly(6, 30), 120, night);

        var slip = OvertimePay.ForPayslip([morning], 2026, _ => Facts(proved: 0, flags: AttendanceFlags.OvertimeUnclosed));

        slip.Warnings.ShouldBe(
        [
            "Overtime approved 2 h on 27 Nov (26 Nov's attendance), the reader shows none: not paid.",
            "An OT-In on 27 Nov (26 Nov's attendance) was never closed: correct the return time to pay it.",
        ]);
    }

    [Fact]
    public void Without_approved_overtime_nothing_is_paid_and_no_day_is_read()
    {
        var slip = OvertimePay.ForPayslip([], 2026, _ => throw new InvalidOperationException("No day to read."));

        slip.Items.ShouldBeEmpty();
        slip.Warnings.ShouldBeEmpty();
        (slip.PaidMinutes, slip.Amount).ShouldBe((0, 0m));
    }

    [Fact]
    public void Overtime_also_entered_by_hand_or_kept_as_a_structure_line_is_pointed_out_once_requests_pay_it()
    {
        var byHand = new PayrollInput { Kind = PayrollInputKind.Earning, ComponentCode = "ot", Amount = 1_000m };
        IReadOnlyList<SalaryLineInput> regular = [Basic(20_800)];
        IReadOnlyList<SalaryLineInput> withOvertime = [Basic(20_800), Head("OT", 2_000, WageTreatment.Excluded)];

        // Requests that pay nothing change nothing: the month is worked out as it always was.
        PayrollService.PaidTwice(0m, [byHand], [withOvertime]).ShouldBeEmpty();
        PayrollService.PaidTwice(400m, [], [regular]).ShouldBeEmpty();

        PayrollService.PaidTwice(400m, [byHand], [regular]).ShouldBe(
            ["Overtime is paid from approved overtime requests (₹400.00), and overtime was also entered by hand for this month: the entered amount may pay the same overtime twice. Take it off if it does."]);

        // A structure saved before overtime was paid from requests, in force for part of the month.
        PayrollService.PaidTwice(400m, [], [withOvertime, regular]).ShouldBe(
            ["Overtime is paid from approved overtime requests (₹400.00), and the salary structure also pays overtime as a monthly line: the line may pay the same overtime twice. Revise the structure without it if it does."]);

        PayrollService.PaidTwice(400m, [byHand], [withOvertime]).Count.ShouldBe(2);

        // A deduction coded OT pays no overtime.
        PayrollService.PaidTwice(400m, [new PayrollInput { Kind = PayrollInputKind.Deduction, ComponentCode = "OT", Amount = 100m }], [regular]).ShouldBeEmpty();
    }

    [Fact]
    public void The_items_a_payslip_keeps_read_back_as_they_were_written()
    {
        // Kept as jsonb on the payslip: what its approval settles, and what the payslip shows, must come back exactly.
        List<OvertimePayItem> items =
        [
            new(Guid.CreateVersion7(), November5, 180, 100, 90, 120.19m, 1.5m, 270.43m),
            new(Guid.CreateVersion7(), November5, 60, 100, 0, 120.19m, 1.5m, 0m),
        ];

        JsonColumn.Deserialize<OvertimePayItem>(JsonColumn.Serialize(items)).ShouldBe(items);
        JsonColumn.Deserialize<OvertimePayItem>(JsonColumn.Serialize<OvertimePayItem>([])).ShouldBeEmpty();
    }
}
