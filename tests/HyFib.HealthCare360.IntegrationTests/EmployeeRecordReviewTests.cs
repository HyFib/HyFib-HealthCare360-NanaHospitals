using System.Globalization;
using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Domain.Statutory;
using HyFib.HealthCare360.Modules.HR.Features.Attendance;
using HyFib.HealthCare360.Modules.HR.Features.Credentials;
using HyFib.HealthCare360.Modules.HR.Features.Employees;
using HyFib.HealthCare360.Modules.HR.Features.Leave;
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
/// a change to a year's leave balance reaches the next year's opening balance (SQH-9); an exemption from attendance waits for
/// a second person, and nobody edits their own record (SQH-7); an employee's own tax declaration and computation are theirs
/// whichever facility they are signed in at (SQH-24).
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
    public async Task Separation_ends_approved_leave_at_the_last_working_day_and_gives_the_days_after_it_back()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var manager = await server.SignInAsync(Users.HrManager);
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Leaving"));
        var earned = await LeaveTypeAsync(admin, "EL");
        await CreditAsync(admin, employee.Id, earned, 2099, 10);

        // Five days from Monday 2 March 2099 and three from Monday 16 March, both approved: 2 of the 10 days left.
        var running = await ApplyAsync(admin, employee.Id, earned, new DateOnly(2099, 3, 2), new DateOnly(2099, 3, 6));
        var later = await ApplyAsync(admin, employee.Id, earned, new DateOnly(2099, 3, 16), new DateOnly(2099, 3, 18));
        foreach (var leave in new[] { running, later })
        {
            await manager.PostAsync($"{Leave}/requests/{leave}/approve", new DecisionRequest("Approved"));
        }

        (await ClosingAsync(admin, employee.Id, 2099)).ShouldBe(2m);

        // The last working day is Wednesday 4 March: the first leave ends with it (three days), the second is cancelled, and the five
        // days after the last working day go back to the balance the full and final settlement pays out.
        var version = (await admin.GetAsync<EmployeeDetail>($"{Employees}/{employee.Id}")).Version;
        await admin.PostAsync($"{Employees}/{employee.Id}/separate", new SeparateEmployeeRequest(new DateOnly(2099, 3, 4), SeparationReason.Resignation, null, version));
        var requests = (await admin.GetAsync<PagedResult<LeaveRequestDto>>($"{Leave}/requests?employeeId={employee.Id}")).Items;
        requests.Single(r => r.Id == running).ShouldSatisfyAllConditions(
            r => r.Status.ShouldBe(Modules.HR.Domain.ApprovalStatus.Approved),
            r => r.ToDate.ShouldBe(new DateOnly(2099, 3, 4)),
            r => r.Days.ShouldBe(3m));
        requests.Single(r => r.Id == later).Status.ShouldBe(Modules.HR.Domain.ApprovalStatus.Cancelled);
        (await ClosingAsync(admin, employee.Id, 2099)).ShouldBe(7m);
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

    private static async Task<decimal> OpeningAsync(ApiClient hr, Guid employeeId, int year) =>
        (await hr.GetAsync<List<LeaveBalanceDto>>($"{Leave}/balances?employeeId={employeeId}&year={year}")).Single(b => b.LeaveTypeCode == "EL").Opening;

    private async Task<AuditEvent> AuditAsync(string action, Guid entityId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(a => a.Action == action && a.EntityId == entityId.ToString()).OrderByDescending(a => a.OccurredAt).FirstAsync(Ct);
    }

    private sealed record Created(Guid Id);
}
