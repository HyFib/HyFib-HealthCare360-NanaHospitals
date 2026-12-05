using System.Globalization;
using System.Net;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Attendance;
using HyFib.HealthCare360.Modules.HR.Features.Employees;
using HyFib.HealthCare360.Modules.HR.Features.Leave;
using HyFib.HealthCare360.Modules.HR.Features.Payroll;
using HyFib.HealthCare360.Modules.HR.Features.Rostering;
using HyFib.HealthCare360.Modules.HR.Services;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Integrations;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static HyFib.HealthCare360.IntegrationTests.HrReviewSteps;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Leave and attendance against the payroll they feed (code review of 2 December 2026): a decision after the month was
/// processed sends it back to draft, and leave or a correction on days of a month whose payroll is approved is refused (SQH-5);
/// a night shift's missed out-punch corrected with the out-time only lands on the next morning (SQH-3); nobody decides a
/// correction of their own attendance (SQH-21); HR apply and cancel only for their own facility's employees, and an employee's
/// applications take turns; punches a terminal sends days late recompute their days. A correction waiting when its month's
/// payroll is approved is not approved after it, nor is that month's attendance computed again: punches sent late for it are
/// kept, and the attendance managers told; the nightly run catches up from the first day someone has no attendance on.
/// </summary>
public sealed class LeaveAndAttendanceReviewTests(HospitalServer server)
{
    private const string Attendance = "/api/v1/hr/attendance";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddMinutes(330));

    [Fact]
    public async Task Leave_decided_after_processing_reaches_pay_and_none_is_taken_on_a_month_whose_payroll_is_approved()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var manager = await server.SignInAsync(Users.HrManager);
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Lop"));
        await StructureAsync(server, admin, employee.Id, 31_000, new DateOnly(2025, 12, 1));
        var lop = await LeaveTypeAsync(admin, "LOP");
        var run = await RunAsync(admin, 2025, 12);
        Guid? first = null, second = null;
        try
        {
            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            (await PayslipAsync(admin, run, employee)).LopDays.ShouldBe(0m);

            // A day of unpaid leave approved after December was processed: the month goes back to draft, and processed again it
            // loses the day. December has 31 days: basic 31,000 × 30/31 = ₹30,000, house rent 12,400 × 30/31 = ₹12,000.
            first = await ApplyAsync(admin, employee.Id, lop, new DateOnly(2025, 12, 8));
            await manager.PostAsync($"{Leave}/requests/{first}/approve", new DecisionRequest("Approved"));
            (await StatusAsync(admin, run)).ShouldBe(PayrollRunStatus.Draft);
            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            var payslip = await PayslipAsync(admin, run, employee);
            (payslip.LopDays, payslip.GrossEarnings).ShouldBe((1m, 42_000m));

            // Once December is approved its pay is settled: leave on its days is not approved, cancelled or applied for.
            second = await ApplyAsync(admin, employee.Id, lop, new DateOnly(2025, 12, 9));
            await server.ReleaseMinimumWageHoldsAsync(run);
            await manager.PostAsync($"{Payroll}/runs/{run}/approve");
            (await TheatreCases.RefusalAsync(manager, HttpMethod.Post, $"{Leave}/requests/{second}/approve", new DecisionRequest("Approved")))
                .ShouldBe((HttpStatusCode.UnprocessableEntity, LeaveService.PayrollClosedCode));
            (await TheatreCases.RefusalAsync(admin, HttpMethod.Post, $"{Leave}/requests/{first}/cancel", new CancelLeaveRequest("Came to work after all")))
                .ShouldBe((HttpStatusCode.UnprocessableEntity, LeaveService.PayrollClosedCode));
            (await TheatreCases.RefusalAsync(admin, HttpMethod.Post, $"{Employees}/{employee.Id}/leave-requests",
                    new ApplyLeaveRequest(lop, new DateOnly(2025, 12, 15), LeaveSession.FirstHalf, new DateOnly(2025, 12, 15), LeaveSession.SecondHalf, "Late", null)))
                .ShouldBe((HttpStatusCode.UnprocessableEntity, LeaveService.PayrollClosedCode));
        }
        finally
        {
            if (await StatusAsync(admin, run) == PayrollRunStatus.Approved)
            {
                await manager.PostAsync($"{Payroll}/runs/{run}/reopen", new ReopenPayrollRequest("Test over"));
            }

            foreach (var leave in new[] { second, first }.OfType<Guid>())
            {
                using var cancelled = await admin.SendRawAsync(HttpMethod.Post, $"{Leave}/requests/{leave}/cancel", new CancelLeaveRequest("Test over"));
            }

            await RemoveRunAsync(server, run);
        }
    }

    [Fact]
    public async Task A_night_shifts_out_time_corrected_alone_lands_on_the_next_morning_and_a_processed_month_goes_back()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var manager = await server.SignInAsync(Users.HrManager);
        var night = (await admin.GetAsync<List<ShiftDto>>("/api/v1/hr/shifts")).Single(s => s.Code == "NGT").Id;
        var pin = Pin();
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/",
            Employee("Night", exempt: false) with { DefaultShiftId = night, WeeklyOff = null, BiometricPin = pin });
        var day = await RecentWorkingDayAsync(admin, daysAgo: 3);

        // The terminal has the 21:00 in-punch; the 07:00 out-punch the next morning is missing, so the night is absent.
        await PunchAsync(employee.Id, pin, day.ToDateTime(new TimeOnly(21, 0)));
        await admin.PostAsync<ComputeAttendanceResult>($"{Attendance}/compute", new ComputeAttendanceRequest(day, day, employee.Id));
        (await DayAsync(admin, employee.Id, day)).Status.ShouldBe(AttendanceStatus.Absent);

        var run = await RunAsync(admin, day.Year, day.Month);
        try
        {
            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");

            // Corrected with the out-time only and approved: 21:00 to 07:00 the next morning, less the 30-minute break, is 570
            // minutes, a full night (510). The loss of pay it was processed with changed, so the month goes back to draft.
            var asked = await admin.PostAsync<Guid>($"{Employees}/{employee.Id}/regularisations",
                new RequestRegularisationRequest(day, RegularisationKind.MissedPunch, null, new TimeOnly(7, 0), "Forgot to punch out after the night duty"));
            await manager.PostAsync($"{Attendance}/regularisations/{asked}/approve", new DecisionRequest("Ward sister confirms"));
            var corrected = await DayAsync(admin, employee.Id, day);
            (corrected.Status, corrected.WorkedMinutes, corrected.PresentDays).ShouldBe((AttendanceStatus.Present, 570, 1m));
            (await StatusAsync(admin, run)).ShouldBe(PayrollRunStatus.Draft);

            // Once the month's payroll is approved, its days are not corrected any more.
            await SetStatusAsync(run, PayrollRunStatus.Approved);
            (await TheatreCases.RefusalAsync(admin, HttpMethod.Post, $"{Employees}/{employee.Id}/regularisations",
                    new RequestRegularisationRequest(day, RegularisationKind.OnDuty, null, null, "Patient transfer to the district hospital")))
                .ShouldBe((HttpStatusCode.UnprocessableEntity, RegularisationService.PayrollClosedCode));
        }
        finally
        {
            await SetStatusAsync(run, PayrollRunStatus.Draft);
            await RemoveRunAsync(server, run);
        }
    }

    [Fact]
    public async Task Nobody_decides_a_correction_of_their_own_attendance_asked_for_by_a_colleague()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var manager = await server.SignInAsync(Users.HrManager);
        var own = await OwnEmployeeAsync(server, manager);
        var day = await RecentWorkingDayAsync(admin, daysAgo: 5);

        var asked = await admin.PostAsync<Guid>($"{Employees}/{own.Id}/regularisations",
            new RequestRegularisationRequest(day, RegularisationKind.OnDuty, null, null, "Camp at the primary health centre"));
        try
        {
            (await TheatreCases.RefusalAsync(manager, HttpMethod.Post, $"{Attendance}/regularisations/{asked}/approve", new DecisionRequest("Mine")))
                .ShouldBe((HttpStatusCode.Forbidden, RegularisationService.OwnCode));
            (await TheatreCases.RefusalAsync(manager, HttpMethod.Post, $"{Attendance}/regularisations/{asked}/reject", new DecisionRequest("Mine")))
                .ShouldBe((HttpStatusCode.Forbidden, RegularisationService.OwnCode));
        }
        finally
        {
            await using var scope = server.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AttendanceRegularisation>().IgnoreQueryFilters().Where(r => r.Id == asked)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.IsDeleted, true), CancellationToken.None);
        }
    }

    [Fact]
    public async Task HR_apply_cancel_and_ask_corrections_only_for_their_own_facilitys_employees()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var annexe = await AnnexeAsync(admin);
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Annexe"));
        var lop = await LeaveTypeAsync(admin, "LOP");
        var leave = new LeaveRequest
        {
            FacilityId = annexe,
            EmployeeId = employee.Id,
            LeaveTypeId = lop,
            FromDate = new DateOnly(2099, 2, 2),
            ToDate = new DateOnly(2099, 2, 2),
            ToSession = LeaveSession.SecondHalf,
            Days = 1,
            Reason = "Family function",
            Status = ApprovalStatus.Pending,
            AppliedAt = DateTimeOffset.UtcNow,
        };
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            await db.Set<Employee>().Where(e => e.Id == employee.Id).ExecuteUpdateAsync(s => s.SetProperty(e => e.FacilityId, annexe), Ct);
            db.Add(leave);
            await db.SaveChangesAsync(Ct);
        }

        // The administrator works at the main hospital: the annexe's employee is the annexe's HR's to apply and cancel for.
        (await TheatreCases.RefusalAsync(admin, HttpMethod.Post, $"{Employees}/{employee.Id}/leave-requests",
                new ApplyLeaveRequest(lop, new DateOnly(2099, 2, 9), LeaveSession.FirstHalf, new DateOnly(2099, 2, 9), LeaveSession.SecondHalf, "Family function", null)))
            .ShouldBe((HttpStatusCode.Forbidden, "hr.not_approver"));
        (await TheatreCases.RefusalAsync(admin, HttpMethod.Post, $"{Leave}/requests/{leave.Id}/cancel", new CancelLeaveRequest("Not needed")))
            .ShouldBe((HttpStatusCode.Forbidden, "hr.not_approver"));
        (await TheatreCases.RefusalAsync(admin, HttpMethod.Post, $"{Employees}/{employee.Id}/regularisations",
                new RequestRegularisationRequest(Today.AddDays(-2), RegularisationKind.OnDuty, null, null, "Camp")))
            .ShouldBe((HttpStatusCode.Forbidden, "hr.not_approver"));
    }

    [Fact]
    public async Task An_employees_leave_applications_take_turns_so_two_at_once_cannot_overlap()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Turns"));
        var lop = await LeaveTypeAsync(admin, "LOP");
        var day = new DateOnly(2099, 3, 2);

        // Another application of the employee's holds their turn, and saves leave for the same day while this one waits.
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        await using (var transaction = await db.Database.BeginTransactionAsync(Ct))
        {
            var key = LeaveService.ApplicationLockKey(employee.Id);
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({key})", Ct);
            var waiting = admin.SendRawAsync(HttpMethod.Post, $"{Employees}/{employee.Id}/leave-requests",
                new ApplyLeaveRequest(lop, day, LeaveSession.FirstHalf, day, LeaveSession.SecondHalf, "Second application", null));

            // Until the application is waiting on the employee's lock: PostgreSQL lists it there, not granted.
            var giveUp = DateTimeOffset.UtcNow.AddMinutes(1);
            while (await WaitersAsync(db, key) == 0)
            {
                waiting.IsCompleted.ShouldBeFalse("the application ended without waiting for the one holding the employee's turn");
                (DateTimeOffset.UtcNow < giveUp).ShouldBeTrue("the application never came to wait on the employee's lock");
                await Task.Delay(TimeSpan.FromMilliseconds(50), Ct);
            }

            waiting.IsCompleted.ShouldBeFalse("the application waits for the one holding the employee's turn");
            db.Add(new LeaveRequest
            {
                FacilityId = (await db.Set<Employee>().Where(e => e.Id == employee.Id).Select(e => e.FacilityId).SingleAsync(Ct)),
                EmployeeId = employee.Id,
                LeaveTypeId = lop,
                FromDate = day,
                ToDate = day,
                ToSession = LeaveSession.SecondHalf,
                Days = 1,
                Reason = "First application",
                Status = ApprovalStatus.Pending,
                AppliedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);

            // Its turn come, it finds the day taken.
            using var response = await waiting;
            (await TheatreCases.RefusalOfAsync(response)).ShouldBe((HttpStatusCode.Conflict, "leave.overlap"));
        }
    }

    [Fact]
    public async Task Punches_a_terminal_sends_days_late_compute_their_days()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var general = (await admin.GetAsync<List<ShiftDto>>("/api/v1/hr/shifts")).Single(s => s.Code == "GEN").Id;
        var pin = Pin();
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/",
            Employee("Late", exempt: false) with { DefaultShiftId = general, WeeklyOff = null, BiometricPin = pin });
        var serial = "REV" + Random.Shared.NextInt64(1_000_000_000, 9_999_999_999).ToString(CultureInfo.InvariantCulture);
        var registered = await admin.PostAsync<DeviceKeyIssued>("/api/v1/hr/biometric-devices",
            new SaveBiometricDeviceRequest(serial, $"Terminal {serial}", "Ward 3", null, "SpeedFace V5L", "10.20.30.98", true, null));
        var day = await RecentWorkingDayAsync(admin, daysAgo: 6);

        // The terminal was off line and sends the day's two punches five days late: the nightly run, which computes the two days
        // before its own date, would never reach that day again.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var device = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<BiometricDevice>().IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(d => d.Id == registered.DeviceId, Ct);
            var result = await scope.ServiceProvider.GetRequiredService<BiometricIngestionService>().IngestAsync(device,
            [
                new PunchCandidate(pin, HrClock.ToUtc(day.ToDateTime(new TimeOnly(8, 55))), PunchDirection.In, 0, 1, null),
                new PunchCandidate(pin, HrClock.ToUtc(day.ToDateTime(new TimeOnly(17, 40))), PunchDirection.Out, 1, 1, null),
            ], PunchSource.Adms, Ct);
            result.Accepted.ShouldBe(2);
        }

        (await DayAsync(admin, employee.Id, day)).Status.ShouldBe(AttendanceStatus.Present);
    }

    [Fact]
    public async Task A_correction_waiting_when_its_months_payroll_is_approved_is_not_approved_after()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var manager = await server.SignInAsync(Users.HrManager);
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Waited", exempt: false));
        var day = await RecentWorkingDayAsync(admin, daysAgo: 4);
        var asked = await admin.PostAsync<Guid>($"{Employees}/{employee.Id}/regularisations",
            new RequestRegularisationRequest(day, RegularisationKind.OnDuty, null, null, "Blood donation camp at the college"));
        var run = await RunAsync(admin, day.Year, day.Month);
        try
        {
            // Asked for while the month was open; its payroll approved meanwhile, the day's pay is settled, so it is not approved.
            await SetStatusAsync(run, PayrollRunStatus.Approved);
            (await TheatreCases.RefusalAsync(manager, HttpMethod.Post, $"{Attendance}/regularisations/{asked}/approve", new DecisionRequest("Camp confirmed")))
                .ShouldBe((HttpStatusCode.UnprocessableEntity, RegularisationService.PayrollClosedCode));
        }
        finally
        {
            await SetStatusAsync(run, PayrollRunStatus.Draft);
            await RemoveRunAsync(server, run);
            await using var scope = server.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AttendanceRegularisation>().IgnoreQueryFilters().Where(r => r.Id == asked)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.IsDeleted, true), CancellationToken.None);
        }
    }

    [Fact]
    public async Task Attendance_of_a_month_whose_payroll_is_approved_is_not_computed_again()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var general = (await admin.GetAsync<List<ShiftDto>>("/api/v1/hr/shifts")).Single(s => s.Code == "GEN").Id;
        var pin = Pin();
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/",
            Employee("Settled", exempt: false) with { DefaultShiftId = general, WeeklyOff = null, BiometricPin = pin });
        var day = await RecentWorkingDayAsync(admin, daysAgo: 8);
        await admin.PostAsync<ComputeAttendanceResult>($"{Attendance}/compute", new ComputeAttendanceRequest(day, day, employee.Id));
        (await DayAsync(admin, employee.Id, day)).Status.ShouldBe(AttendanceStatus.Absent);
        var run = await RunAsync(admin, day.Year, day.Month);
        try
        {
            // The month's payroll is approved, so its pay is settled: the day's punches, come late, do not change its attendance,
            // and the recompute says which month it left as it was.
            await SetStatusAsync(run, PayrollRunStatus.Approved);
            await PunchAsync(employee.Id, pin, day.ToDateTime(new TimeOnly(8, 55)));
            await PunchAsync(employee.Id, pin, day.ToDateTime(new TimeOnly(17, 40)));
            var skipped = await admin.PostAsync<ComputeAttendanceResult>($"{Attendance}/compute", new ComputeAttendanceRequest(day, day, employee.Id));
            skipped.EmployeeDays.ShouldBe(0);
            skipped.SkippedMonths.ShouldBe([day.ToString("MMMM yyyy", CultureInfo.InvariantCulture)]);
            (await DayAsync(admin, employee.Id, day)).Status.ShouldBe(AttendanceStatus.Absent);

            // Punches a terminal sends late for that month are kept, the integration log names the month left as it was, and the
            // attendance managers are told, so the arrears are not missed.
            var serial = "SET" + Random.Shared.NextInt64(1_000_000_000, 9_999_999_999).ToString(CultureInfo.InvariantCulture);
            var registered = await admin.PostAsync<DeviceKeyIssued>("/api/v1/hr/biometric-devices",
                new SaveBiometricDeviceRequest(serial, $"Terminal {serial}", "Ward 5", null, "SpeedFace V5L", "10.20.30.97", true, null));
            await using (var scope = server.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
                var device = await db.Set<BiometricDevice>().IgnoreQueryFilters().AsNoTracking().SingleAsync(d => d.Id == registered.DeviceId, Ct);
                var result = await scope.ServiceProvider.GetRequiredService<BiometricIngestionService>().IngestAsync(device,
                    [new PunchCandidate(pin, HrClock.ToUtc(day.ToDateTime(new TimeOnly(13, 5))), PunchDirection.In, 0, 1, null)], PunchSource.Adms, Ct);
                result.Accepted.ShouldBe(1);
                (await db.Set<IntegrationLog>().AsNoTracking().CountAsync(l => l.Operation == "punches.closed_month" && l.Reference == serial, Ct)).ShouldBe(1);
            }

            (await admin.GetAsync<PagedResult<UserNotificationDto>>("/api/v1/notifications?pageSize=200")).Items
                .Where(n => n.Title == $"Late punches from Terminal {serial} for a month already paid").ShouldHaveSingleItem()
                .ShouldSatisfyAllConditions(n => n.Link.ShouldBe("/hr/attendance"), n => n.Severity.ShouldBe("warning"),
                    n => n.Body!.ShouldContain($"The payroll of {day.ToString("MMMM yyyy", CultureInfo.InvariantCulture)} is approved"));

            (await DayAsync(admin, employee.Id, day)).Status.ShouldBe(AttendanceStatus.Absent);

            // Reopened, the month is computed again with them.
            await SetStatusAsync(run, PayrollRunStatus.Draft);
            await admin.PostAsync<ComputeAttendanceResult>($"{Attendance}/compute", new ComputeAttendanceRequest(day, day, employee.Id));
            (await DayAsync(admin, employee.Id, day)).Status.ShouldBe(AttendanceStatus.Present);
        }
        finally
        {
            await SetStatusAsync(run, PayrollRunStatus.Draft);
            await RemoveRunAsync(server, run);
        }
    }

    /// <summary>
    /// A recompute read which months were closed once, at the start, without the months' payroll locks: a payroll approved while
    /// it ran was paid on loss of pay the register then no longer showed (finance-01, review of 4 December 2026). Now it takes
    /// the locks and reads the months under them, so an approval being saved is waited for, and its month left alone.
    /// </summary>
    [Fact]
    public async Task A_recompute_waits_for_a_payroll_approval_being_saved_and_then_leaves_its_month_alone()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var general = (await admin.GetAsync<List<ShiftDto>>("/api/v1/hr/shifts")).Single(s => s.Code == "GEN").Id;
        var pin = Pin();
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/",
            Employee("Racing", exempt: false) with { DefaultShiftId = general, WeeklyOff = null, BiometricPin = pin });
        var day = await RecentWorkingDayAsync(admin, daysAgo: 9);
        await admin.PostAsync<ComputeAttendanceResult>($"{Attendance}/compute", new ComputeAttendanceRequest(day, day, employee.Id));
        (await DayAsync(admin, employee.Id, day)).Status.ShouldBe(AttendanceStatus.Absent);
        await PunchAsync(employee.Id, pin, day.ToDateTime(new TimeOnly(8, 55)));
        await PunchAsync(employee.Id, pin, day.ToDateTime(new TimeOnly(17, 40)));
        var run = await RunAsync(admin, day.Year, day.Month);
        try
        {
            Task<ComputeAttendanceResult> computing;
            await using (var scope = server.Services.CreateAsyncScope())
            {
                // The month's payroll is being approved: its transaction holds the month's lock and has saved the status, not yet committed.
                var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
                var facility = await db.Set<Employee>().IgnoreQueryFilters().Where(e => e.Id == employee.Id).Select(e => e.FacilityId).SingleAsync(Ct);
                await using var approving = await db.Database.BeginTransactionAsync(Ct);
                await PayrollRunLocks.LockMonthsAsync(db, facility, day, day, Ct);
                await db.Set<PayrollRun>().IgnoreQueryFilters().Where(r => r.Id == run)
                    .ExecuteUpdateAsync(u => u.SetProperty(r => r.Status, PayrollRunStatus.Approved), Ct);

                computing = admin.PostAsync<ComputeAttendanceResult>($"{Attendance}/compute", new ComputeAttendanceRequest(day, day, employee.Id));
                await HeldTransaction.WaitUntilWaitedForAsync(server, PayrollRunLocks.Key(facility, day.Year, day.Month), 1, "the payroll month's lock");
                await approving.CommitAsync(Ct);
            }

            (await computing.WaitAsync(TimeSpan.FromMinutes(1), Ct)).EmployeeDays.ShouldBe(0);
            (await DayAsync(admin, employee.Id, day)).Status.ShouldBe(AttendanceStatus.Absent, "the approved month's pay was worked out on this");
        }
        finally
        {
            await SetStatusAsync(run, PayrollRunStatus.Draft);
            await RemoveRunAsync(server, run);
        }
    }

    [Fact]
    public async Task The_nightly_run_starts_from_the_first_day_someone_has_no_attendance_on_not_the_last_day_anyone_has()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var annexe = await AnnexeAsync(admin);
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Gap", exempt: false) with { WeeklyOff = null });
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        await db.Set<Employee>().Where(e => e.Id == employee.Id).ExecuteUpdateAsync(s => s.SetProperty(e => e.FacilityId, annexe), Ct);
        var attendance = scope.ServiceProvider.GetRequiredService<AttendanceService>();

        // Computed to twelve days ago; the nights after went uncomputed until the last four days were computed by hand.
        await attendance.ComputeAsync(annexe, Today.AddDays(-20), Today.AddDays(-12), [employee.Id], Ct);
        await attendance.ComputeAsync(annexe, Today.AddDays(-6), Today.AddDays(-3), [employee.Id], Ct);

        // The run starts from the first day missing, eleven days ago, not from the day after the last day computed.
        var missing = await attendance.FirstUncomputedAsync(annexe, Today.AddDays(-20), Today.AddDays(-3), Ct);
        missing.ShouldBe(Today.AddDays(-11));
        AttendanceComputationJob.WindowStart(Today, missing).ShouldBe(Today.AddDays(-11));
    }

    /// <summary>How many sessions wait, not granted, on the transaction-scoped advisory lock <paramref name="key"/>.</summary>
    private static Task<int> WaitersAsync(HospitalDbContext db, long key)
    {
        // pg_locks shows a bigint advisory key as its high and low 32 bits (classid, objid), with objsubid 1.
        var (high, low) = ((long)((ulong)key >> 32), (long)((ulong)key & 0xFFFF_FFFF));
        return db.Database.SqlQuery<int>(
                $"SELECT count(*)::int AS \"Value\" FROM pg_locks WHERE locktype = 'advisory' AND NOT granted AND objsubid = 1 AND classid::bigint = {high} AND objid::bigint = {low}")
            .SingleAsync(Ct);
    }

    /// <summary>A weekday at least <paramref name="daysAgo"/> days back, neither it nor the next day a holiday, within the 45 days a correction may be asked for.</summary>
    private static async Task<DateOnly> RecentWorkingDayAsync(ApiClient hr, int daysAgo)
    {
        var holidays = (await hr.GetAsync<List<HolidayDto>>($"/api/v1/hr/holidays?year={Today.Year}"))
            .Concat(await hr.GetAsync<List<HolidayDto>>($"/api/v1/hr/holidays?year={Today.Year - 1}"))
            .Select(h => h.Date).ToHashSet();
        var day = Today.AddDays(-daysAgo);
        while (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || holidays.Contains(day) || holidays.Contains(day.AddDays(1)) || holidays.Contains(day.AddDays(-1)))
        {
            day = day.AddDays(-1);
        }

        return day;
    }

    private static async Task<AttendanceDayDto> DayAsync(ApiClient hr, Guid employeeId, DateOnly day) =>
        (await hr.GetAsync<PagedResult<AttendanceDayDto>>(string.Create(CultureInfo.InvariantCulture,
            $"{Attendance}?from={day:yyyy-MM-dd}&to={day:yyyy-MM-dd}&employeeId={employeeId}"))).Items.ShouldHaveSingleItem();

    /// <summary>A punch the terminal recorded at <paramref name="local"/> (India time), straight into the store.</summary>
    private async Task PunchAsync(Guid employeeId, string pin, DateTime local)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var facility = await db.Set<Employee>().IgnoreQueryFilters().Where(e => e.Id == employeeId).Select(e => e.FacilityId).SingleAsync(Ct);
        db.Add(new AttendancePunch
        {
            FacilityId = facility,
            EmployeeId = employeeId,
            Pin = pin,
            PunchedAt = HrClock.ToUtc(local),
            Direction = PunchDirection.In,
            Source = PunchSource.DeviceApi,
            ReceivedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>Sets a payroll's status directly, standing in for an approval that needs every other test's payslips in order.</summary>
    private async Task SetStatusAsync(Guid run, PayrollRunStatus status)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<PayrollRun>().IgnoreQueryFilters().Where(r => r.Id == run)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, status), CancellationToken.None);
    }

    /// <summary>Another facility of the group, added by the administrator.</summary>
    private static async Task<Guid> AnnexeAsync(ApiClient admin) =>
        (await admin.PostAsync<Created>("/api/v1/masters/facilities", new SaveFacilityRequest(
            Letters(6).ToUpperInvariant(), "Nana Hospitals Annexe " + Letters(4), null, new Address { City = "Chennai", PinCode = "600002" },
            null, null, null, null, null, null, null, null, null, null, IsActive: false, null))).Id;

    private static string Pin() => Random.Shared.Next(100_000, 999_999).ToString(CultureInfo.InvariantCulture);

    private sealed record Created(Guid Id);
}
