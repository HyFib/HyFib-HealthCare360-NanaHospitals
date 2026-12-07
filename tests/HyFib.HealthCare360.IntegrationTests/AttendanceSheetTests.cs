using System.Globalization;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Attendance;
using HyFib.HealthCare360.Modules.HR.Features.Employees;
using HyFib.HealthCare360.Modules.HR.Features.Rostering;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static HyFib.HealthCare360.IntegrationTests.HrReviewSteps;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The attendance sheet HR check before payroll (6 December 2026): each day shows the minutes marked with the terminal's OT-In
/// and OT-Out keys beside the overtime beyond the schedule, and how far it fell short of its schedule, which staff paid by the
/// hour lose. The month's summary adds them up and counts apart the days whose shortfall is not known, those worked out before
/// short hours were recorded.
/// </summary>
public sealed class AttendanceSheetTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_sheet_shows_the_overtime_marked_on_the_reader_and_the_hours_short_and_the_month_adds_them_up()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var general = (await admin.GetAsync<List<ShiftDto>>("/api/v1/hr/shifts")).Single(s => s.Code == "GEN").Id;
        var pin = Pin();
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/",
            Employee("Sheet", exempt: false) with { DefaultShiftId = general, WeeklyOff = null, BiometricPin = pin });
        var day = await RecentWorkingDayAsync(admin, daysAgo: 4);
        var other = day.Day > 1 ? day.AddDays(-1) : day.AddDays(1);

        // On the General shift (9:00 to 17:30 less a 30-minute break: 480 minutes), in at 9:00, out of the hospital from 10:00
        // to 12:00 on an overtime job marked with OT-In and OT-Out, and gone at 15:00. The window is inside the duty, so it adds
        // nothing beyond the schedule: no overtime, and the day, 360 minutes less the break, is 150 minutes short.
        await PunchAsync(server, employee.Id, pin, day.ToDateTime(new TimeOnly(9, 0)));
        await PunchAsync(server, employee.Id, pin, day.ToDateTime(new TimeOnly(10, 0)), statusCode: 4);
        await PunchAsync(server, employee.Id, pin, day.ToDateTime(new TimeOnly(12, 0)), statusCode: 5);
        await PunchAsync(server, employee.Id, pin, day.ToDateTime(new TimeOnly(15, 0)));
        var (from, to) = day < other ? (day, other) : (other, day);
        (await admin.PostAsync<ComputeAttendanceResult>($"{Attendance}/compute", new ComputeAttendanceRequest(from, to, employee.Id)))
            .SkippedMonths.ShouldBeEmpty();
        await ForgetShortfallAsync(employee.Id, other);

        (await DayAsync(admin, employee.Id, day)).ShouldSatisfyAllConditions(
            d => d.WorkedMinutes.ShouldBe(330),
            d => d.OvertimeMinutes.ShouldBe(0),
            d => d.OvertimeWindowMinutes.ShouldBe(120),
            d => d.ShortfallMinutes.ShouldBe(150),
            d => d.Flags.HasFlag(AttendanceFlags.OvertimeWindow).ShouldBeTrue());
        (await DayAsync(admin, employee.Id, other)).ShortfallMinutes.ShouldBeNull();

        // The month's summary adds up the days the sheet lists: the short minutes where they are known, and apart from them the
        // days where they are not.
        var first = new DateOnly(day.Year, day.Month, 1);
        var month = (await admin.GetAsync<PagedResult<AttendanceDayDto>>(string.Create(CultureInfo.InvariantCulture,
            $"{Attendance}?from={first:yyyy-MM-dd}&to={first.AddMonths(1).AddDays(-1):yyyy-MM-dd}&employeeId={employee.Id}&pageSize=31"))).Items;
        var summary = (await admin.GetAsync<List<AttendanceSummaryRow>>(string.Create(CultureInfo.InvariantCulture,
            $"{Attendance}/summary?year={day.Year}&month={day.Month}"))).Single(r => r.EmployeeId == employee.Id);
        summary.ShouldSatisfyAllConditions(
            r => r.OvertimeWindowMinutes.ShouldBe(month.Sum(d => d.OvertimeWindowMinutes)),
            r => r.ShortfallMinutes.ShouldBe(month.Sum(d => d.ShortfallMinutes ?? 0)),
            r => r.ShortfallUnknownDays.ShouldBe(month.Count(d => d.ShortfallMinutes is null)));
    }

    /// <summary>
    /// Leaves the day as the days worked out before short hours were recorded (6 December 2026) are: with no shortfall, not
    /// known rather than none.
    /// </summary>
    private async Task ForgetShortfallAsync(Guid employeeId, DateOnly day)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AttendanceDay>().IgnoreQueryFilters()
            .Where(a => a.EmployeeId == employeeId && a.Date == day)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.ShortfallMinutes, (int?)null), Ct);
    }
}
