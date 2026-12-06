using System.Globalization;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Attendance;
using HyFib.HealthCare360.Modules.HR.Features.Employees;
using HyFib.HealthCare360.Modules.HR.Features.Leave;
using HyFib.HealthCare360.Modules.HR.Features.Rostering;
using HyFib.HealthCare360.Modules.HR.Services;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static HyFib.HealthCare360.IntegrationTests.HrReviewSteps;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The live attendance board (HR-04) through a night, on a server whose clock the test turns (<see cref="MidnightInIndiaServer"/>):
/// a nurse who rotates through the shifts without a roster is on the night shift read from her in-punch, stays in on that
/// night's date after midnight, and has left once her out-punch comes; colleagues on the general shift are absent once their
/// shift is over, left once they punched out, and expected the next morning.
/// </summary>
[Collection(MidnightInIndiaCollection.Name)]
[OnTestClock]
public sealed class AttendanceBoardTests(MidnightInIndiaServer midnight)
{
    private const string Board = "/api/v1/hr/attendance/today";

    private HospitalServer Server => midnight.Server;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_rotating_nurse_is_on_the_night_shift_read_from_her_punch_until_she_leaves_the_next_morning()
    {
        var admin = await Server.SignInAsync(Users.HospitalAdmin);
        var year = DateOnly.FromDateTime(midnight.Clock.GetUtcNow().ToOffset(MidnightInIndiaServer.Ist).DateTime).Year;
        var holidays = (await admin.GetAsync<List<HolidayDto>>($"/api/v1/hr/holidays?year={year}"))
            .Concat(await admin.GetAsync<List<HolidayDto>>($"/api/v1/hr/holidays?year={year + 1}"))
            .Select(h => h.Date)
            .ToHashSet();

        // An evening and the day after it, neither a holiday nor New Year's Eve, which MidnightInIndiaTests keeps for the year's turn.
        var evening = midnight.NextEvening(day => !holidays.Contains(day) && !holidays.Contains(day.AddDays(1)) && day is not { Month: 12, Day: 31 });
        var morning = evening.AddDays(1);
        admin = await Server.SignInAsync(Users.HospitalAdmin);
        var shifts = (await admin.GetAsync<List<ShiftDto>>("/api/v1/hr/shifts")).ToDictionary(s => s.Code, s => s.Id);

        var (nursePin, absentPin, leftPin) = (Pin(), Pin(), Pin());
        var nurse = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Rotating", exempt: false) with
        {
            WeeklyOff = null,
            BiometricPin = nursePin,
            AutoShiftIds = [shifts["MOR"], shifts["EVE"], shifts["NGT"]],
        });
        var absent = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Missing", exempt: false) with
        {
            WeeklyOff = null,
            BiometricPin = absentPin,
            DefaultShiftId = shifts["GEN"],
        });
        var left = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Gone", exempt: false) with
        {
            WeeklyOff = null,
            BiometricPin = leftPin,
            DefaultShiftId = shifts["GEN"],
        });
        var serial = "BRD" + Random.Shared.NextInt64(1_000_000_000, 9_999_999_999).ToString(CultureInfo.InvariantCulture);
        var terminal = await admin.PostAsync<DeviceKeyIssued>("/api/v1/hr/biometric-devices",
            new SaveBiometricDeviceRequest(serial, $"Ward 4 terminal {serial}", "Ward 4", null, "SpeedFace V5L", "10.20.30.96", true, null));

        // 23:00: the nurse came in at 20:52, for the night shift; one colleague worked the general shift and left, the other never came.
        await PunchAsync(terminal.DeviceId,
            (leftPin, evening.ToDateTime(new TimeOnly(8, 58))), (leftPin, evening.ToDateTime(new TimeOnly(17, 41))), (nursePin, evening.ToDateTime(new TimeOnly(20, 52))));
        var night = await admin.GetAsync<AttendanceBoardDto>(Board);
        night.Date.ShouldBe(evening);
        Row(night, nurse.Id).ShouldSatisfyAllConditions(
            r => r.Status.ShouldBe(LiveStatus.In),
            r => r.Date.ShouldBe(evening),
            r => r.ShiftCode.ShouldBe("NGT"),
            r => r.IsShiftDetected.ShouldBeTrue(),
            r => r.FirstIn.ShouldBe(HrClock.ToUtc(evening.ToDateTime(new TimeOnly(20, 52)))),
            r => r.LastTerminal.ShouldBe($"Ward 4 terminal {serial}"),
            r => r.LateMinutes.ShouldBe(0));
        Row(night, absent.Id).ShouldSatisfyAllConditions(r => r.Status.ShouldBe(LiveStatus.Absent), r => r.ShiftCode.ShouldBe("GEN"));
        Row(night, left.Id).ShouldSatisfyAllConditions(r => r.Status.ShouldBe(LiveStatus.Left), r => r.PunchCount.ShouldBe(2), r => r.EarlyExitMinutes.ShouldBe(0));
        night.Terminals.ShouldContain(t => t.Id == terminal.DeviceId && t.Name == $"Ward 4 terminal {serial}");

        // 03:00: still on the night shift, on the evening's date; the general shift is expected at nine.
        midnight.At(morning, new TimeOnly(3, 0));
        Server.ForgetSignIns();
        admin = await Server.SignInAsync(Users.HospitalAdmin);
        var small = await admin.GetAsync<AttendanceBoardDto>(Board);
        small.Date.ShouldBe(morning);
        Row(small, nurse.Id).ShouldSatisfyAllConditions(r => r.Status.ShouldBe(LiveStatus.In), r => r.Date.ShouldBe(evening));
        Row(small, absent.Id).ShouldSatisfyAllConditions(r => r.Status.ShouldBe(LiveStatus.Expected), r => r.Date.ShouldBe(morning));

        // 07:30: relieved at 07:04, the nurse has left; the night is still the day shown.
        midnight.At(morning, new TimeOnly(7, 30));
        Server.ForgetSignIns();
        admin = await Server.SignInAsync(Users.HospitalAdmin);
        await PunchAsync(terminal.DeviceId, (nursePin, morning.ToDateTime(new TimeOnly(7, 4))));
        Row(await admin.GetAsync<AttendanceBoardDto>(Board), nurse.Id).ShouldSatisfyAllConditions(
            r => r.Status.ShouldBe(LiveStatus.Left),
            r => r.Date.ShouldBe(evening),
            r => r.LastPunch.ShouldBe(HrClock.ToUtc(morning.ToDateTime(new TimeOnly(7, 4)))));
    }

    private static AttendanceBoardRow Row(AttendanceBoardDto board, Guid employeeId) => board.Rows.Single(r => r.EmployeeId == employeeId);

    /// <summary>Punches the terminal sends now, as the intake receives them.</summary>
    private async Task PunchAsync(Guid deviceId, params (string Pin, DateTime Local)[] punches)
    {
        await using var scope = Server.Services.CreateAsyncScope();
        var device = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<BiometricDevice>().IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(d => d.Id == deviceId, Ct);
        var result = await scope.ServiceProvider.GetRequiredService<BiometricIngestionService>().IngestAsync(device,
            [.. punches.Select(p => new PunchCandidate(p.Pin, HrClock.ToUtc(p.Local), PunchDirection.Unknown, 0, 1, null))], PunchSource.Adms, Ct);
        result.Accepted.ShouldBe(punches.Length);
    }

    private static string Pin() => Random.Shared.Next(100_000, 999_999).ToString(CultureInfo.InvariantCulture);
}
