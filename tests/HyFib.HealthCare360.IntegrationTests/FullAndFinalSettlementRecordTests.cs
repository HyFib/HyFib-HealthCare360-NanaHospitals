using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Domain.Statutory;
using HyFib.HealthCare360.Modules.HR.Features.Employees;
using HyFib.HealthCare360.Modules.HR.Features.Leave;
using HyFib.HealthCare360.Modules.HR.Features.Overtime;
using HyFib.HealthCare360.Modules.HR.Features.Payroll;
using HyFib.HealthCare360.Modules.HR.Features.Statutory;
using HyFib.HealthCare360.Modules.HR.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// HR-12: the full and final settlement is settled once, whatever it paid out, over the real API and PostgreSQL. Settling it
/// records it (<c>hr.full_and_final_settlements</c>) with the statement as settled, so one that pays out neither leave nor
/// overtime, which the release before let settle again, is refused a second time too; its statement stays as it was settled,
/// whatever is asked later; and overtime is no longer asked for the employee. A second settlement at the same moment runs into
/// the record's unique index and is refused, saving nothing. One the upgrade recorded, with no statement kept, is worked out again
/// and says so, and is not settled again either. The statement a record keeps is shown only to the employee's own facility, as one
/// worked out is.
/// </summary>
/// <remarks>
/// Each test makes its own employee, attendance exempt, on ₹20,000 basic and 40% house rent from October 2026, a month no other
/// test approves (<see cref="LeaveEncashmentTests"/>). The first leaves three days before today, so overtime for its last day is
/// still within the days it may be asked for; the second leaves on 31 October 2026, with leave of 2026 to pay out.
/// </remarks>
public sealed class FullAndFinalSettlementRecordTests(HospitalServer server)
{
    private const string Employees = "/api/v1/hr/employees";
    private const string Leave = "/api/v1/hr/leave";
    private static readonly DateOnly October31 = new(2026, 10, 31);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_settlement_that_pays_out_neither_leave_nor_overtime_is_settled_once_and_its_statement_stays_as_settled()
    {
        var hr = await server.SignInAsync(Users.HospitalAdmin);
        var lastDay = server.Today.AddDays(-3);
        var employee = await LeavingEmployeeAsync(hr, lastDay);
        var statement = $"/api/v1/hr/statutory/employees/{employee.Id}/full-and-final";

        (await hr.PostAsync<FullAndFinalDto>(statement, Terms(lastDay))).Settled.ShouldBeNull();
        var settled = await hr.PostAsync<FullAndFinalDto>($"{statement}/settle", Terms(lastDay));
        (settled.LeaveEncashment.Days, settled.Overtime.Count).ShouldBe((0m, 0), "it pays out neither leave nor overtime");
        var marked = settled.Settled.ShouldNotBeNull();
        (marked.LastWorkingDay, marked.NetPayable, marked.AsSettled).ShouldBe((lastDay, settled.Statement.NetPayable, true));

        // It is recorded all the same, with the statement as settled.
        var record = (await RecordsAsync(employee.Id)).ShouldHaveSingleItem();
        (record.LastWorkingDay, record.NetPayable).ShouldBe((lastDay, settled.Statement.NetPayable));
        (record.SettledAt - marked.SettledAt).Duration().ShouldBeLessThan(TimeSpan.FromMilliseconds(1));
        record.Statement.ShouldNotBeNullOrWhiteSpace();

        // Once: settling it again is refused, though no leave encashment or overtime shows it was settled.
        (await TheatreCases.RefusalAsync(hr, HttpMethod.Post, $"{statement}/settle", Terms(lastDay)))
            .ShouldBe((HttpStatusCode.Conflict, StatutoryService.AlreadySettledCode));

        // Its statement is the one settled, whatever the terms asked now: not one worked out again.
        var later = await hr.PostAsync<FullAndFinalDto>(statement, Terms(lastDay, unpaidSalary: 12_345));
        later.Settled.ShouldNotBeNull().AsSettled.ShouldBeTrue();
        Json(later with { Settled = null }).ShouldBe(Json(settled with { Settled = null }));

        // Nor is overtime asked for the employee after it, of a day they worked: nothing would pay it.
        (await TheatreCases.RefusalAsync(hr, HttpMethod.Post, "/api/v1/hr/overtime", new RaiseOvertimeOnBehalfRequest(
                employee.Id, lastDay, new TimeOnly(18, 0), new TimeOnly(20, 0), OvertimeCategory.Emergency, OvertimeLocation.OnPremises, null,
                "Emergency theatre case ran late")))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, OvertimeService.SettledOnLeavingCode));
    }

    [Fact]
    public async Task A_second_settlement_at_the_same_moment_runs_into_the_first_and_is_refused_saving_nothing()
    {
        var hr = await server.SignInAsync(Users.HospitalAdmin);
        var (type, code) = await LeaveTypeAsync(hr);
        var employee = await LeavingEmployeeAsync(hr, October31, type, credit: 12);
        var terms = Terms(October31) with { LeaveDays = null };

        // Another settlement of the employee, saved and not yet committed when this one looks: this one cannot see it, works the
        // statement out, and its record waits for the other's in the unique index until the other commits.
        await using var other = new NpgsqlConnection(server.DatabaseConnectionString);
        await other.OpenAsync(Ct);
        await using var first = await other.BeginTransactionAsync(Ct);
        await InsertRecordAsync(other, first, employee.Id, October31, net: 1);
        var settling = TheatreCases.RefusalAsync(hr, HttpMethod.Post, $"/api/v1/hr/statutory/employees/{employee.Id}/full-and-final/settle", terms);
        await WaitUntilWaitingForTheRecordAsync();
        await first.CommitAsync(Ct);

        (await settling).ShouldBe((HttpStatusCode.Conflict, StatutoryService.AlreadySettledCode));
        (await RecordsAsync(employee.Id)).ShouldHaveSingleItem().NetPayable.ShouldBe(1m, "the first settlement stands");
        (await BalanceAsync(hr, employee.Id, code)).Closing.ShouldBe(12m, "the second debited no leave");
        (await hr.GetAsync<List<LeaveEncashmentDto>>($"{Leave}/encashments?employeeId={employee.Id}")).ShouldBeEmpty("and recorded no encashment");
    }

    [Fact]
    public async Task A_settlement_the_upgrade_recorded_without_its_statement_is_worked_out_again_saying_so_and_is_not_settled_again()
    {
        var hr = await server.SignInAsync(Users.HospitalAdmin);
        var employee = await LeavingEmployeeAsync(hr, October31);
        await using (var connection = new NpgsqlConnection(server.DatabaseConnectionString))
        {
            await connection.OpenAsync(Ct);
            await InsertRecordAsync(connection, null, employee.Id, October31, net: 41_234.50m);
        }

        var statement = $"/api/v1/hr/statutory/employees/{employee.Id}/full-and-final";
        var again = await hr.PostAsync<FullAndFinalDto>(statement, Terms(October31));
        again.Settled.ShouldNotBeNull().ShouldSatisfyAllConditions(
            s => (s.LastWorkingDay, s.NetPayable, s.AsSettled).ShouldBe((October31, 41_234.50m, false)),
            s => s.SettledBy.ShouldBeNull());
        again.Warnings[0].ShouldBe(
            "This settlement was settled to 31 Oct 2026 before statements were kept, so this one is worked out again and may differ from what was paid. It paid a net ₹41,234.50.");
        (await TheatreCases.RefusalAsync(hr, HttpMethod.Post, $"{statement}/settle", Terms(October31)))
            .ShouldBe((HttpStatusCode.Conflict, StatutoryService.AlreadySettledCode));
        (await RecordsAsync(employee.Id)).ShouldHaveSingleItem().Statement.ShouldBeNull("refused, it keeps no statement it did not pay");
    }

    [Fact]
    public async Task A_settled_statement_is_shown_only_to_the_employees_own_facility_as_one_worked_out_is()
    {
        var hr = await server.SignInAsync(Users.HospitalAdmin);
        var lastDay = server.Today.AddDays(-3);
        var employee = await LeavingEmployeeAsync(hr, lastDay);
        var statement = $"/api/v1/hr/statutory/employees/{employee.Id}/full-and-final";
        await hr.PostAsync<FullAndFinalDto>($"{statement}/settle", Terms(lastDay));

        // The employee is now another facility's of the group, and the administrator works at the main hospital. The record is read
        // from any facility, so that each employee is settled once; the statement it keeps (the employee's pay and what they were
        // paid) is not, as a statement worked out is not: the employee is not found here.
        var annexe = await AnnexeAsync(hr);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Employee>().IgnoreQueryFilters()
                .Where(e => e.Id == employee.Id).ExecuteUpdateAsync(s => s.SetProperty(e => e.FacilityId, annexe), Ct);
        }

        (await TheatreCases.RefusalAsync(hr, HttpMethod.Post, statement, Terms(lastDay)))
            .ShouldBe((HttpStatusCode.NotFound, "employee.not_found"));
        (await TheatreCases.RefusalAsync(hr, HttpMethod.Post, $"{statement}/settle", Terms(lastDay)))
            .ShouldBe((HttpStatusCode.NotFound, "employee.not_found"));
    }

    /// <summary>The terms of the statement; no leave paid out unless the test asks for the balance (<c>LeaveDays</c> none).</summary>
    private static FullAndFinalRequest Terms(DateOnly lastDay, decimal unpaidSalary = 0) =>
        new(lastDay, 30, 30, false, false, unpaidSalary, LeaveDays: 0, 30, 8.33m, 0, null);

    private static string Json(FullAndFinalDto statement) => JsonSerializer.Serialize(statement, ApiClient.Json);

    /// <summary>
    /// A settlement of the employee with no statement kept, as the upgrade records one (or, in <paramref name="transaction"/>, as
    /// another request saving its settlement holds it until it commits).
    /// </summary>
    private async Task InsertRecordAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid employeeId, DateOnly lastDay, decimal net)
    {
        Guid facilityId;
        await using (var scope = server.Services.CreateAsyncScope())
        {
            facilityId = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Employee>().IgnoreQueryFilters()
                .Where(e => e.Id == employeeId).Select(e => e.FacilityId).SingleAsync(Ct);
        }

        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO hr.full_and_final_settlements (id, facility_id, employee_id, last_working_day, settled_at, net_payable, created_at, is_deleted)
            VALUES (@id, @facility, @employee, @day, now(), @net, now(), false)
            """, connection, transaction);
        insert.Parameters.AddWithValue("id", Guid.NewGuid());
        insert.Parameters.AddWithValue("facility", facilityId);
        insert.Parameters.AddWithValue("employee", employeeId);
        insert.Parameters.AddWithValue("day", lastDay);
        insert.Parameters.AddWithValue("net", net);
        await insert.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>Until a statement saving a settlement waits for a lock another transaction holds.</summary>
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The test's own query.")]
    private async Task WaitUntilWaitingForTheRecordAsync()
    {
        await using var connection = new NpgsqlConnection(server.DatabaseConnectionString);
        await connection.OpenAsync(Ct);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            await using var command = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND query LIKE '%INSERT INTO hr.full_and_final_settlements%'", connection);
            if ((long)(await command.ExecuteScalarAsync(Ct) ?? 0L) > 0)
            {
                return;
            }

            DateTime.UtcNow.ShouldBeLessThan(deadline, "the second settlement's record waits for the first's");
            await Task.Delay(50, Ct);
        }
    }

    private async Task<List<FullAndFinalSettlementRecord>> RecordsAsync(Guid employeeId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<FullAndFinalSettlementRecord>().IgnoreQueryFilters()
            .AsNoTracking().Where(s => s.EmployeeId == employeeId).ToListAsync(Ct);
    }

    /// <summary>A leave type of this test's own, encashable.</summary>
    private static async Task<(Guid Id, string Code)> LeaveTypeAsync(ApiClient hr)
    {
        var code = "FF" + Letters(6).ToUpperInvariant();
        await hr.PostAsync($"{Leave}/types", new SaveLeaveTypeRequest(code, "Encashable leave " + code, 0, 0, IsEncashable: true, IsPaid: true, AllowHalfDay: false,
            TracksBalance: true, CountsNonWorkingDays: false, null, null, null, IsActive: true, null, InServiceEncashmentDaysPerYear: 10, MinimumBalanceAfterEncashment: 15));
        return ((await hr.GetAsync<List<LeaveTypeDto>>($"{Leave}/types")).Single(t => t.Code == code).Id, code);
    }

    /// <summary>
    /// An employee on ₹20,000 basic and 40% house rent, with <paramref name="credit"/> days of <paramref name="leaveType"/> for 2026
    /// when one is given, who leaves on <paramref name="lastDay"/>.
    /// </summary>
    private async Task<EmployeeCreated> LeavingEmployeeAsync(ApiClient hr, DateOnly lastDay, Guid? leaveType = null, decimal credit = 0)
    {
        var employee = await hr.PostAsync<EmployeeCreated>($"{Employees}/", new SaveEmployeeRequest(
            null, "Kavya", null, "Fnf" + Letters(6), Gender.Female, new DateOnly(1991, 3, 3), null, null, null, null, null, null, null,
            EmploymentType.Permanent, EmployeeStatus.Active, new DateOnly(2020, 6, 1), null, null, null, null, null, null, null,
            IsAttendanceExempt: true, SalaryPaymentMode.Cash, null, null, null, null, null, null, null, null));
        var components = (await hr.GetAsync<List<SalaryComponentDto>>("/api/v1/hr/payroll/components")).ToDictionary(c => c.Code);
        var structure = await hr.PostAsync<ApprovalRequestDto>($"{Employees}/{employee.Id}/salary-structures", new SaveSalaryStructureRequest(
            new DateOnly(2026, 10, 1), null, 0, PfApplicable: false, PfOnActualBasic: false, EsiApplicable: false, null, "Appointment letter",
            [new SalaryStructureLineInput(components["BASIC"].Id, 20_000), new SalaryStructureLineInput(components["HRA"].Id, 40)]));
        await server.ApproveHrChangeAsync(structure.Id);
        if (leaveType is { } type)
        {
            var credited = await TheatreCases.AcceptedAsync(hr, HttpMethod.Post, $"{Leave}/balances/adjust",
                new AdjustLeaveBalanceRequest(employee.Id, type, 2026, credit, "Opening balance for the test"));
            await server.ApproveHrChangeAsync(credited.Id);
        }

        var version = (await hr.GetAsync<EmployeeDetail>($"{Employees}/{employee.Id}")).Version;
        await hr.PostAsync($"{Employees}/{employee.Id}/separate", new SeparateEmployeeRequest(lastDay, SeparationReason.Resignation, "Moving cities", version));
        return employee;
    }

    private static async Task<LeaveBalanceDto> BalanceAsync(ApiClient hr, Guid employeeId, string code) =>
        (await hr.GetAsync<List<LeaveBalanceDto>>($"{Leave}/balances?employeeId={employeeId}&year=2026")).Single(b => b.LeaveTypeCode == code);

    /// <summary>Another facility of the group, added by the administrator.</summary>
    private static async Task<Guid> AnnexeAsync(ApiClient admin) =>
        (await admin.PostAsync<JsonElement>("/api/v1/masters/facilities", new SaveFacilityRequest(
            Letters(6).ToUpperInvariant(), "Nana Hospitals Annexe " + Letters(4), null, new Address { City = "Chennai", PinCode = "600002" },
            null, null, null, null, null, null, null, null, null, null, IsActive: false, null))).GetProperty("id").GetGuid();

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
