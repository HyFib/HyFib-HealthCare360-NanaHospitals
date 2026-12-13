using System.Globalization;
using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Domain.Statutory;
using HyFib.HealthCare360.Modules.HR.Features.Attendance;
using HyFib.HealthCare360.Modules.HR.Features.Credentials;
using HyFib.HealthCare360.Modules.HR.Features.Employees;
using HyFib.HealthCare360.Modules.HR.Features.Leave;
using HyFib.HealthCare360.Modules.HR.Features.Payroll;
using HyFib.HealthCare360.Modules.HR.Features.Statutory;
using HyFib.HealthCare360.Modules.HR.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static HyFib.HealthCare360.IntegrationTests.HrReviewSteps;
using PlatformApprovalStatus = HyFib.HealthCare360.Platform.Approvals.ApprovalStatus;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The employee record and what hangs off it (code review of 2 December 2026): separation lets the practitioner link go, so a
/// rejoining doctor's renewed registration is the one read for prescribing (SQH-10), and ends leave at the last working day;
/// a change to a year's leave balance, an encashment and a full and final settlement included, reaches the next year's opening
/// balance (SQH-9); an exemption from attendance waits for a second person, or for a new employee is shown to whoever approves
/// their salary structure, and nobody edits or separates their own record (SQH-7); an employee's own tax declaration and
/// computation are theirs whichever facility they are signed in at (SQH-24). Separation is recorded as it happened even when a
/// payroll already approved paid days after the last working day: leave it paid goes back to the balance like the rest, and HR
/// are told what to recover (nothing of a month the last working day ends); a rejoiner's new record takes their sign-in, so
/// their own pay is kept from them there too.
/// </summary>
public sealed class EmployeeRecordReviewTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddMinutes(330));

    [Fact]
    public async Task Separation_lets_the_practitioner_link_go_so_a_rejoining_doctors_renewal_is_the_one_read()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var (practitionerId, _) = await DoctorFeeStatementTests.DoctorAsync(admin);
        var first = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Doctor") with { Title = "Dr.", PractitionerId = practitionerId });
        await CredentialAsync(admin, first.Id, Registration(Number(), new DateOnly(2025, 6, 30)));
        (await LapsedAsync(practitionerId)).ShouldNotBeNull("the only registration on record expired in June 2025");

        // Separated: the record no longer links the practitioner, and the lapse that lifts is in the audit trail at Warning.
        var version = (await admin.GetAsync<EmployeeDetail>($"{Employees}/{first.Id}")).Version;
        await admin.PostAsync($"{Employees}/{first.Id}/separate", new SeparateEmployeeRequest(new DateOnly(2026, 1, 31), SeparationReason.Resignation, "Moved away", version));
        (await admin.GetAsync<EmployeeDetail>($"{Employees}/{first.Id}")).PractitionerId.ShouldBeNull();
        (await AuditAsync("employee.practitioner_link_lapse_lifted", first.Id)).Severity.ShouldBe(AuditSeverity.Warning);

        // The doctor rejoins: the new record links the practitioner, and the renewal recorded on it is in force.
        var rejoined = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Doctor") with { Title = "Dr.", PractitionerId = practitionerId });
        await CredentialAsync(admin, rejoined.Id, Registration(Number(), new DateOnly(2031, 6, 30)));
        (await LapsedAsync(practitionerId)).ShouldBeNull();
    }

    [Fact]
    public async Task A_last_working_day_still_to_come_is_refused_and_today_or_an_earlier_day_is_recorded()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var coming = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Ahead"));
        var version = (await admin.GetAsync<EmployeeDetail>($"{Employees}/{coming.Id}")).Version;

        // Tomorrow, the hospital's tomorrow: a separation records an exit that has happened, so the employee is put on notice
        // until that day and nothing of theirs (duty, roster, sign-in link to the practitioner) changes meanwhile.
        (await TheatreCases.RefusalAsync(admin, HttpMethod.Post, $"{Employees}/{coming.Id}/separate",
                new SeparateEmployeeRequest(Today.AddDays(1), SeparationReason.Resignation, null, version)))
            .ShouldBe((HttpStatusCode.BadRequest, "validation"));
        var record = await admin.GetAsync<EmployeeDetail>($"{Employees}/{coming.Id}");
        record.Status.ShouldBe(EmployeeStatus.Active);
        record.LeavingDate.ShouldBeNull();

        // Today is recorded (the last day worked is the day the separation is made), and so is an earlier day after joining.
        await admin.PostAsync($"{Employees}/{coming.Id}/separate", new SeparateEmployeeRequest(Today, SeparationReason.Resignation, null, record.Version));
        (await admin.GetAsync<EmployeeDetail>($"{Employees}/{coming.Id}")).ShouldSatisfyAllConditions(
            e => e.Status.ShouldBe(EmployeeStatus.Separated),
            e => e.LeavingDate.ShouldBe(Today));

        var earlier = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Earlier"));
        version = (await admin.GetAsync<EmployeeDetail>($"{Employees}/{earlier.Id}")).Version;
        await admin.PostAsync($"{Employees}/{earlier.Id}/separate", new SeparateEmployeeRequest(new DateOnly(2026, 1, 15), SeparationReason.Resignation, null, version));
        (await admin.GetAsync<EmployeeDetail>($"{Employees}/{earlier.Id}")).LeavingDate.ShouldBe(new DateOnly(2026, 1, 15));
    }

    [Fact]
    public async Task Separation_ends_approved_leave_at_the_last_working_day_and_gives_the_days_after_it_back()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var manager = await server.SignInAsync(Users.HrManager);
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Leaving"));
        var earned = await LeaveTypeAsync(admin, "EL");
        await CreditAsync(admin, employee.Id, earned, 2026, 10);

        // Five days from Monday 2 March 2026 and three from Monday 16 March, both approved: 2 of the 10 days left.
        var running = await ApplyAsync(admin, employee.Id, earned, new DateOnly(2026, 3, 2), new DateOnly(2026, 3, 6));
        var later = await ApplyAsync(admin, employee.Id, earned, new DateOnly(2026, 3, 16), new DateOnly(2026, 3, 18));
        foreach (var leave in new[] { running, later })
        {
            await manager.PostAsync($"{Leave}/requests/{leave}/approve", new DecisionRequest("Approved"));
        }

        (await ClosingAsync(admin, employee.Id, 2026)).ShouldBe(2m);

        // The last working day is Wednesday 4 March: the first leave ends with it (three days), the second is cancelled, and the five
        // days after the last working day go back to the balance the full and final settlement pays out.
        var version = (await admin.GetAsync<EmployeeDetail>($"{Employees}/{employee.Id}")).Version;
        await admin.PostAsync($"{Employees}/{employee.Id}/separate", new SeparateEmployeeRequest(new DateOnly(2026, 3, 4), SeparationReason.Resignation, null, version));
        var requests = (await admin.GetAsync<PagedResult<LeaveRequestDto>>($"{Leave}/requests?employeeId={employee.Id}")).Items;
        requests.Single(r => r.Id == running).ShouldSatisfyAllConditions(
            r => r.Status.ShouldBe(Modules.HR.Domain.ApprovalStatus.Approved),
            r => r.ToDate.ShouldBe(new DateOnly(2026, 3, 4)),
            r => r.Days.ShouldBe(3m));
        requests.Single(r => r.Id == later).Status.ShouldBe(Modules.HR.Domain.ApprovalStatus.Cancelled);
        (await ClosingAsync(admin, employee.Id, 2026)).ShouldBe(7m);
    }

    [Fact]
    public async Task A_change_to_a_years_balance_after_the_next_year_was_opened_reaches_its_opening_balance()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var manager = await server.SignInAsync(Users.HrManager);
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Carry"));
        var earned = await LeaveTypeAsync(admin, "EL");
        await CreditAsync(admin, employee.Id, earned, 2097, 12);

        // 2098 opened: the 12 days left in 2097 are carried (under the cap of 45).
        await admin.PostAsync<CreditLeaveResult>($"{Leave}/balances/credit", new CreditLeaveRequest(2098));
        (await OpeningAsync(admin, employee.Id, 2098)).ShouldBe(12m);

        // Three days of December 2097 approved after that: 9 are left, and 9 are carried, not 12.
        var december = await ApplyAsync(admin, employee.Id, earned, new DateOnly(2097, 12, 28), new DateOnly(2097, 12, 30));
        await manager.PostAsync($"{Leave}/requests/{december}/approve", new DecisionRequest("Approved"));
        (await OpeningAsync(admin, employee.Id, 2098)).ShouldBe(9m);

        // Cancelled, they come back to both years; a debit of two days reaches the next year at once too.
        await admin.PostAsync($"{Leave}/requests/{december}/cancel", new CancelLeaveRequest("Worked through the holidays"));
        (await OpeningAsync(admin, employee.Id, 2098)).ShouldBe(12m);
        using (var debit = await admin.SendRawAsync(HttpMethod.Post, $"{Leave}/balances/adjust", new AdjustLeaveBalanceRequest(employee.Id, earned, 2097, -2, "Taken unrecorded")))
        {
            debit.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        (await OpeningAsync(admin, employee.Id, 2098)).ShouldBe(10m);
    }

    [Fact]
    public async Task An_exemption_from_attendance_waits_for_another_payroll_approver_and_nobody_edits_their_own_record()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var manager = await server.SignInAsync(Users.HrManager);
        var created = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Exempt", exempt: false));
        var record = await admin.GetAsync<EmployeeDetail>($"{Employees}/{created.Id}");
        var request = Employee("Exempt", exempt: true) with { FirstName = record.FirstName, LastName = record.LastName, Version = record.Version };

        // Asked for in a save of the record: the rest is saved, the exemption waits, and attendance decides the pay meanwhile.
        var asked = await TheatreCases.AcceptedAsync(admin, HttpMethod.Put, $"{Employees}/{created.Id}", request);
        asked.Kind.ShouldBe(AttendanceExemptionApprovals.Kind);
        (await admin.GetAsync<EmployeeDetail>($"{Employees}/{created.Id}")).IsAttendanceExempt.ShouldBeFalse();
        var waiting = await admin.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}");
        (await TheatreCases.RefusalAsync(admin, HttpMethod.Post, $"/api/v1/approvals/{asked.Id}/approve", new ApproveRequest(null, waiting.Version)))
            .ShouldBe((HttpStatusCode.Forbidden, "approval.self"));

        // Approved by the HR manager: exempt, and audited with both names.
        (await server.ApproveHrChangeAsync(asked.Id)).Status.ShouldBe(PlatformApprovalStatus.Approved);
        (await admin.GetAsync<EmployeeDetail>($"{Employees}/{created.Id}")).IsAttendanceExempt.ShouldBeTrue();
        (await AuditAsync("employee.attendance_exempted", created.Id)).Summary.ShouldNotBeNull().ShouldContain("approved by");

        // Taken away, it lowers pay, so it is made at once.
        record = await admin.GetAsync<EmployeeDetail>($"{Employees}/{created.Id}");
        using (var removed = await admin.SendRawAsync(HttpMethod.Put, $"{Employees}/{created.Id}", request with { IsAttendanceExempt = false, Version = record.Version }))
        {
            removed.StatusCode.ShouldBe(HttpStatusCode.NoContent, await removed.Content.ReadAsStringAsync(Ct));
        }

        // The HR manager neither edits their own record (its sign-in link is what keeps their own pay from them) nor links
        // their sign-in to another one.
        var own = await OwnEmployeeAsync(server, manager);
        var ownRecord = await admin.GetAsync<EmployeeDetail>($"{Employees}/{own.Id}");
        (await TheatreCases.RefusalAsync(manager, HttpMethod.Put, $"{Employees}/{own.Id}",
                Employee("Own") with { FirstName = ownRecord.FirstName, LastName = ownRecord.LastName, UserId = null, Version = ownRecord.Version }))
            .ShouldBe((HttpStatusCode.Forbidden, EmployeeService.OwnCode));
        record = await admin.GetAsync<EmployeeDetail>($"{Employees}/{created.Id}");
        (await TheatreCases.RefusalAsync(manager, HttpMethod.Put, $"{Employees}/{created.Id}",
                request with { IsAttendanceExempt = false, UserId = ownRecord.UserId, Version = record.Version }))
            .ShouldBe((HttpStatusCode.Forbidden, EmployeeService.OwnCode));
    }

    [Fact]
    public async Task An_employees_own_tax_declaration_and_computation_are_theirs_whichever_facility_they_are_signed_in_at()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var userName = "it-tax-" + Letters(8);
        await server.CreateStaffAccountAsync(userName, SystemRoles.Nurse);
        var staff = await server.SignInAsync(userName);
        var userId = (await staff.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("id").GetGuid();
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Tax") with { UserId = userId });

        // Their record moves to the annexe; they are signed in at the main hospital today.
        var annexe = (await admin.PostAsync<Created>("/api/v1/masters/facilities", new SaveFacilityRequest(
            Letters(6).ToUpperInvariant(), "Nana Hospitals Annexe " + Letters(4), null, new Address { City = "Chennai", PinCode = "600002" },
            null, null, null, null, null, null, null, null, null, null, IsActive: false, null))).Id;
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Employee>().Where(e => e.Id == employee.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.FacilityId, annexe), Ct);
        }

        var fy = Today.Month >= 4 ? Today.Year : Today.Year - 1;
        await staff.PutAsync($"/api/v1/hr/me/tax-declarations/{fy}", new SaveTaxDeclarationRequest(
            TaxRegime.Old, 120_000, true, 150_000, 0, 25_000, 0, false, 0, 0, 0, 0, 0, 0, 0, "Rent receipts with HR", null));
        var declared = await staff.GetAsync<TaxDeclarationDto>($"/api/v1/hr/me/tax-declarations/{fy}");
        (declared.EmployeeId, declared.Regime, declared.Section80C).ShouldBe((employee.Id, TaxRegime.Old, 150_000m));
        (await staff.GetAsync<TaxComputationDto>($"/api/v1/hr/me/tax-computation/{fy}")).ChosenRegime.ShouldBe(TaxRegime.Old);

        // Kept with the annexe, where the record is.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<TaxDeclaration>().IgnoreQueryFilters()
                .Where(d => d.EmployeeId == employee.Id).Select(d => d.FacilityId).SingleAsync(Ct)).ShouldBe(annexe);
        }
    }

    [Fact]
    public async Task Separation_gives_back_the_leave_a_payroll_already_approved_paid_and_says_to_recover_its_pay()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var manager = await server.SignInAsync(Users.HrManager);
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Paidleave"));
        var earned = await LeaveTypeAsync(admin, "EL");
        await CreditAsync(admin, employee.Id, earned, 2026, 10);
        // Tuesday 17 to Thursday 19 March 2026.
        var leave = await ApplyAsync(admin, employee.Id, earned, new DateOnly(2026, 3, 17), new DateOnly(2026, 3, 19));
        await manager.PostAsync($"{Leave}/requests/{leave}/approve", new DecisionRequest("Approved"));

        // March 2026's payroll is approved: it paid those three days as leave.
        var run = new PayrollRun { Year = 2026, Month = 3, Status = PayrollRunStatus.Approved };
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            run.FacilityId = await db.Set<Employee>().IgnoreQueryFilters().Where(e => e.Id == employee.Id).Select(e => e.FacilityId).SingleAsync(Ct);
            db.Add(run);
            await db.SaveChangesAsync(Ct);
        }

        try
        {
            // Leaving on Tuesday 10 March, before the leave: the separation is recorded as it happened. The leave is cancelled and its
            // three days go back to the balance, as the leave register now says, for the full and final settlement to pay out. The
            // payroll paid them with March, after the last working day: HR are told to recover their pay with the rest of March's.
            var version = (await admin.GetAsync<EmployeeDetail>($"{Employees}/{employee.Id}")).Version;
            var outcome = await admin.PostAsync<SeparationOutcome>($"{Employees}/{employee.Id}/separate",
                new SeparateEmployeeRequest(new DateOnly(2026, 3, 10), SeparationReason.Resignation, null, version));
            (await admin.GetAsync<EmployeeDetail>($"{Employees}/{employee.Id}")).Status.ShouldBe(EmployeeStatus.Separated);
            (await admin.GetAsync<PagedResult<LeaveRequestDto>>($"{Leave}/requests?employeeId={employee.Id}")).Items.Single(r => r.Id == leave)
                .Status.ShouldBe(Modules.HR.Domain.ApprovalStatus.Cancelled);
            (await ClosingAsync(admin, employee.Id, 2026)).ShouldBe(10m);
            outcome.Warnings.Count.ShouldBe(2);
            outcome.Warnings.ShouldContain(w => w.StartsWith("The payroll of March 2026 is already approved", StringComparison.Ordinal));
            outcome.Warnings.ShouldContain(w => w.StartsWith("3 day(s) of Earned Leave from 17 Mar to 19 Mar 2026", StringComparison.Ordinal)
                                                && w.Contains("They are back in the balance, which the full and final settlement pays out. Recover their pay", StringComparison.Ordinal));
            (await AuditAsync("leave.separation_paid_days", leave)).Severity.ShouldBe(AuditSeverity.Warning);
        }
        finally
        {
            await using var scope = server.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<PayrollRun>().IgnoreQueryFilters().Where(r => r.Id == run.Id)
                .ExecuteDeleteAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Separation_on_a_months_last_day_names_only_the_approved_months_after_it()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Monthend"));

        // March and April 2026's payrolls are approved.
        PayrollRun[] runs = [new() { Year = 2026, Month = 3, Status = PayrollRunStatus.Approved }, new() { Year = 2026, Month = 4, Status = PayrollRunStatus.Approved }];
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var facility = await db.Set<Employee>().IgnoreQueryFilters().Where(e => e.Id == employee.Id).Select(e => e.FacilityId).SingleAsync(Ct);
            foreach (var run in runs)
            {
                run.FacilityId = facility;
                db.Add(run);
            }

            await db.SaveChangesAsync(Ct);
        }

        try
        {
            // Leaving on 31 March: March paid no day after the last working day, so only April, paid in full, is left to recover.
            var version = (await admin.GetAsync<EmployeeDetail>($"{Employees}/{employee.Id}")).Version;
            var outcome = await admin.PostAsync<SeparationOutcome>($"{Employees}/{employee.Id}/separate",
                new SeparateEmployeeRequest(new DateOnly(2026, 3, 31), SeparationReason.Resignation, null, version));
            outcome.Warnings.ShouldHaveSingleItem().ShouldStartWith("The payroll of April 2026 is already approved");
        }
        finally
        {
            var ids = runs.Select(r => r.Id).ToList();
            await using var scope = server.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<PayrollRun>().IgnoreQueryFilters().Where(r => ids.Contains(r.Id))
                .ExecuteDeleteAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_rejoiners_new_record_takes_their_sign_in_and_their_own_pay_and_record_are_kept_from_them_there()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var userName = "it-rejoin-" + Letters(8);
        await server.CreateStaffAccountAsync(userName, SystemRoles.HrManager);
        var hr = await server.SignInAsync(userName);
        var userId = (await hr.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("id").GetGuid();
        var first = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Rejoin") with { UserId = userId });

        // Nobody separates their own record (it leads to their own full and final settlement).
        var version = (await admin.GetAsync<EmployeeDetail>($"{Employees}/{first.Id}")).Version;
        var separation = new SeparateEmployeeRequest(new DateOnly(2026, 1, 31), SeparationReason.Resignation, "Moved away", version);
        (await TheatreCases.RefusalAsync(hr, HttpMethod.Post, $"{Employees}/{first.Id}/separate", separation))
            .ShouldBe((HttpStatusCode.Forbidden, EmployeeService.OwnCode));
        await admin.PostAsync($"{Employees}/{first.Id}/separate", separation);

        // Rejoining, the new record takes the same sign-in; the separated one keeps it.
        var rejoined = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Rejoin") with { UserId = userId });
        (await admin.GetAsync<EmployeeDetail>($"{Employees}/{first.Id}")).UserId.ShouldBe(userId);
        (await admin.GetAsync<EmployeeDetail>($"{Employees}/{rejoined.Id}")).UserId.ShouldBe(userId);

        // Their own pay and record on the new one are someone else's, as on the old one.
        var components = (await hr.GetAsync<List<SalaryComponentDto>>($"{Payroll}/components")).ToDictionary(c => c.Code);
        (await TheatreCases.RefusalAsync(hr, HttpMethod.Post, $"{Employees}/{rejoined.Id}/salary-structures", new SaveSalaryStructureRequest(
                new DateOnly(2026, 2, 1), null, 0, PfApplicable: false, PfOnActualBasic: false, EsiApplicable: false, null, "Rejoined",
                [new SalaryStructureLineInput(components["BASIC"].Id, 90_000)])))
            .ShouldBe((HttpStatusCode.Forbidden, PayApprovals.OwnCode));
        var record = await admin.GetAsync<EmployeeDetail>($"{Employees}/{rejoined.Id}");
        (await TheatreCases.RefusalAsync(hr, HttpMethod.Put, $"{Employees}/{rejoined.Id}",
                Employee("Rejoin") with { FirstName = record.FirstName, LastName = record.LastName, UserId = userId, Version = record.Version }))
            .ShouldBe((HttpStatusCode.Forbidden, EmployeeService.OwnCode));
    }

    [Fact]
    public async Task A_new_employees_exemption_from_attendance_is_shown_to_whoever_approves_their_salary_structure()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Shown", exempt: true));
        var components = (await admin.GetAsync<List<SalaryComponentDto>>($"{Payroll}/components")).ToDictionary(c => c.Code);
        var asked = await admin.PostAsync<ApprovalRequestDto>($"{Employees}/{employee.Id}/salary-structures", new SaveSalaryStructureRequest(
            new DateOnly(2025, 12, 1), null, 0, PfApplicable: false, PfOnActualBasic: false, EsiApplicable: false, null, "Appointment letter",
            [new SalaryStructureLineInput(components["BASIC"].Id, 40_000)]));

        // Made with the record, the exemption reaches pay only through the structure: its approver sees it.
        asked.Details.ShouldContain(d => d.Label == "Attendance" && d.Value.StartsWith("Exempt from attendance", StringComparison.Ordinal));
        await server.ApproveHrChangeAsync(asked.Id);
    }

    [Fact]
    public async Task An_encashment_and_a_full_and_final_settlement_reach_the_next_years_opening_balance()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var manager = await server.SignInAsync(Users.HrManager);

        // In service: twelve days of an encashable leave of the test's own in 2095, all carried into 2096 (the cap is 30).
        var code = "EF" + Letters(6).ToUpperInvariant();
        await admin.PostAsync($"{Leave}/types", new SaveLeaveTypeRequest(code, "Encashable leave " + code, 0, 30, IsEncashable: true, IsPaid: true,
            AllowHalfDay: false, TracksBalance: true, CountsNonWorkingDays: false, null, null, null, IsActive: true, null, InServiceEncashmentDaysPerYear: 10,
            MinimumBalanceAfterEncashment: 0));
        var type = await LeaveTypeAsync(admin, code);
        var encashing = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Encashes") with { JoiningDate = new DateOnly(2025, 1, 1) });
        await StructureAsync(server, admin, encashing.Id, 30_000, new DateOnly(2025, 1, 1));
        await CreditAsync(admin, encashing.Id, type, 2095, 12);
        await admin.PostAsync<CreditLeaveResult>($"{Leave}/balances/credit", new CreditLeaveRequest(2096));
        (await OpeningAsync(admin, encashing.Id, 2096, code)).ShouldBe(12m);

        // Four of them encashed, paid in April 2025's payroll: eight are left in 2095, and eight are carried, not twelve.
        var asked = await TheatreCases.AcceptedAsync(admin, HttpMethod.Post, $"{Leave}/encashments",
            new EncashLeaveRequest(encashing.Id, type, 2095, 4, 2025, 4, "Four days encashed"));
        await server.ApproveHrChangeAsync(asked.Id);
        var run = await RunAsync(admin, 2025, 4);
        try
        {
            (await OpeningAsync(admin, encashing.Id, 2096, code)).ShouldBe(8m);
        }
        finally
        {
            await RemoveRunAsync(server, run);
        }

        // On leaving: ten days of earned leave in 2025, all carried into 2026; the full and final settlement pays them out, and
        // none is carried any more.
        var leaving = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Settles") with { JoiningDate = new DateOnly(2025, 1, 1) });
        await StructureAsync(server, admin, leaving.Id, 20_000, new DateOnly(2025, 1, 1));
        var earned = await LeaveTypeAsync(admin, "EL");
        await CreditAsync(admin, leaving.Id, earned, 2025, 10);
        await admin.PostAsync<CreditLeaveResult>($"{Leave}/balances/credit", new CreditLeaveRequest(2026));
        (await OpeningAsync(admin, leaving.Id, 2026)).ShouldBe(10m);
        var version = (await admin.GetAsync<EmployeeDetail>($"{Employees}/{leaving.Id}")).Version;
        await admin.PostAsync($"{Employees}/{leaving.Id}/separate", new SeparateEmployeeRequest(new DateOnly(2025, 6, 30), SeparationReason.Resignation, null, version));
        var settled = await manager.PostAsync<FullAndFinalDto>($"/api/v1/hr/statutory/employees/{leaving.Id}/full-and-final/settle",
            new FullAndFinalRequest(null, 0, 0, false, false, 0, null, 30, StatutoryBonus.MinimumRate, null, null));
        settled.LeaveEncashment.Days.ShouldBe(10m);
        (await OpeningAsync(admin, leaving.Id, 2026)).ShouldBe(0m);
    }

    private async Task<LapsedRegistration?> LapsedAsync(Guid practitionerId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IRegistrationStanding>().LapsedOnAsync(practitionerId, ProfessionalCouncil.Medical, Today, Ct);
    }

    private static Task<JsonElement> CredentialAsync(ApiClient hr, Guid employeeId, SaveCredentialRequest credential) =>
        hr.PostAsync<JsonElement>($"{Employees}/{employeeId}/credentials", credential);

    /// <summary>A medical council registration, issued five years before it expires.</summary>
    private static SaveCredentialRequest Registration(string number, DateOnly expiresOn) => new(
        CredentialType.MedicalCouncilRegistration, "Tamil Nadu Medical Council", number, IssuingAuthority: null, IssuedOn: expiresOn.AddYears(-5),
        ExpiresOn: expiresOn, FileId: null, Notes: null, Version: null);

    private static string Number() => "TNMC-" + Random.Shared.Next(100_000, 1_000_000).ToString(CultureInfo.InvariantCulture);

    /// <summary>A leave credit, asked for by the administrator and approved by the HR manager.</summary>
    private async Task CreditAsync(ApiClient admin, Guid employeeId, Guid type, int year, decimal days)
    {
        var credit = await TheatreCases.AcceptedAsync(admin, HttpMethod.Post, $"{Leave}/balances/adjust", new AdjustLeaveBalanceRequest(employeeId, type, year, days, "Opening balance for the test"));
        await server.ApproveHrChangeAsync(credit.Id);
    }

    private static async Task<decimal> ClosingAsync(ApiClient hr, Guid employeeId, int year) =>
        (await hr.GetAsync<List<LeaveBalanceDto>>($"{Leave}/balances?employeeId={employeeId}&year={year}")).Single(b => b.LeaveTypeCode == "EL").Closing;

    private static async Task<decimal> OpeningAsync(ApiClient hr, Guid employeeId, int year, string code = "EL") =>
        (await hr.GetAsync<List<LeaveBalanceDto>>($"{Leave}/balances?employeeId={employeeId}&year={year}")).Single(b => b.LeaveTypeCode == code).Opening;

    private async Task<AuditEvent> AuditAsync(string action, Guid entityId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(a => a.Action == action && a.EntityId == entityId.ToString()).OrderByDescending(a => a.OccurredAt).FirstAsync(Ct);
    }

    private sealed record Created(Guid Id);
}
