using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Persistence;
using HyFib.HealthCare360.Platform.Modules;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// Each approved overtime request is paid once, by the first payroll approved after it was approved: a request settled by
/// another payroll is not selected again, the payroll's own settlements are (it is worked out again when it is approved), and a
/// reopened payroll's settlements, removed, free their requests. The rule is one query, read here in memory and translated to
/// PostgreSQL as payroll runs it (with the Npgsql provider, without a connection); the one settlement per request is a unique
/// index, which refuses a second payroll approved at the same moment.
/// </summary>
public sealed class OvertimeSettlementTests : IDisposable
{
    private static readonly Guid Facility = Guid.CreateVersion7();
    private static readonly (Guid Run, DateOnly End) November = (Guid.CreateVersion7(), new DateOnly(2026, 11, 30));
    private static readonly (Guid Run, DateOnly End) December = (Guid.CreateVersion7(), new DateOnly(2026, 12, 31));
    private static readonly (Guid Run, DateOnly End) January = (Guid.CreateVersion7(), new DateOnly(2027, 1, 31));

    private readonly Employee _employee = new() { FacilityId = Facility, EmployeeCode = "E01", JoiningDate = new DateOnly(2026, 11, 10) };
    private readonly List<OvertimeSettlement> _settlements = [];
    private readonly HospitalDbContext _db = new(
        new DbContextOptionsBuilder<HospitalDbContext>().UseNpgsql("Host=localhost;Database=hc360_model_check").UseSnakeCaseNamingConvention().Options,
        new ModuleCatalog([new HRModule()]));

    public void Dispose() => _db.Dispose();

    private OvertimeRequest Overtime(DateOnly workDate, OvertimeStatus status = OvertimeStatus.Approved, Guid? employeeId = null) => new()
    {
        FacilityId = Facility,
        EmployeeId = employeeId ?? _employee.Id,
        WorkDate = workDate,
        StartTime = new TimeOnly(18, 0),
        EndTime = new TimeOnly(20, 0),
        Minutes = 120,
        Status = status,
    };

    private List<OvertimeRequest> Selected((Guid Run, DateOnly End) payroll, params OvertimeRequest[] requests) =>
        [.. OvertimeSelection.ForPayroll(requests.AsQueryable(), _settlements.AsQueryable(), new[] { _employee }.AsQueryable(), payroll.Run, payroll.End)];

    private OvertimeSettlement Settle(OvertimeRequest request, (Guid Run, DateOnly End) payroll)
    {
        var settlement = new OvertimeSettlement
        {
            FacilityId = Facility,
            OvertimeRequestId = request.Id,
            PayrollRunId = payroll.Run,
            EmployeeId = request.EmployeeId,
            Year = payroll.End.Year,
            Month = payroll.End.Month,
            PaidMinutes = request.Minutes,
            Amount = 400m,
        };
        _settlements.Add(settlement);
        return settlement;
    }

    [Fact]
    public void Overtime_approved_after_its_months_payroll_is_paid_by_the_next_payroll_and_by_no_other()
    {
        // Worked on 28 November and approved on 3 December, after November's payroll was approved without it.
        var late = Overtime(new DateOnly(2026, 11, 28));

        Selected(December, late).ShouldBe([late]);

        // December's approval settles it: December, worked out again when it is approved, still pays it; no other payroll does,
        // not January's, nor November's if it were reopened and processed again.
        Settle(late, December);
        Selected(December, late).ShouldBe([late]);
        Selected(January, late).ShouldBeEmpty();
        Selected(November, late).ShouldBeEmpty();
    }

    [Fact]
    public void A_reopened_payroll_frees_the_overtime_it_paid()
    {
        var overtime = Overtime(new DateOnly(2026, 11, 20));
        var settlement = Settle(overtime, November);
        Selected(December, overtime).ShouldBeEmpty();

        // Reopening removes the payroll's settlements (soft-deleted, kept as history): the request is free for whichever payroll
        // pays it next, November processed and approved again or December.
        settlement.IsDeleted = true;

        Selected(November, overtime).ShouldBe([overtime]);
        Selected(December, overtime).ShouldBe([overtime]);
    }

    [Fact]
    public void Only_approved_overtime_worked_by_the_months_end_and_after_joining_is_selected()
    {
        var paid = Overtime(new DateOnly(2026, 11, 20));
        var waiting = Overtime(new DateOnly(2026, 11, 21), OvertimeStatus.PendingHr);
        var rejected = Overtime(new DateOnly(2026, 11, 22), OvertimeStatus.Rejected);
        var cancelled = Overtime(new DateOnly(2026, 11, 23), OvertimeStatus.Cancelled);
        var nextMonth = Overtime(new DateOnly(2026, 12, 1));
        var beforeJoining = Overtime(new DateOnly(2026, 11, 9));
        var notOnTheRolls = Overtime(new DateOnly(2026, 11, 24), employeeId: Guid.CreateVersion7());

        Selected(November, paid, waiting, rejected, cancelled, nextMonth, beforeJoining, notOnTheRolls).ShouldBe([paid]);
        Selected(December, nextMonth).ShouldBe([nextMonth]);
    }

    [Fact]
    public void The_selection_is_one_postgresql_query()
    {
        var sql = OvertimeSelection.ForPayroll(_db.Set<OvertimeRequest>(), _db.Set<OvertimeSettlement>(), _db.Set<Employee>(), Guid.CreateVersion7(), November.End)
            .ToQueryString();

        sql.ShouldContain("FROM hr.overtime_requests");
        sql.ShouldContain("FROM hr.employees");
        sql.ShouldContain("FROM hr.overtime_settlements");
        sql.ShouldContain("'Approved'", Case.Sensitive, "Statuses are compared as their stored text.");
        sql.ShouldContain("work_date <= @periodEnd", Case.Sensitive);
        sql.ShouldContain("work_date >= e.joining_date", Case.Sensitive, "Not overtime from before the employee joined.");
        sql.ShouldContain("NOT EXISTS (", Case.Sensitive, "Settled requests are left out in the database, not after reading them.");
        sql.ShouldContain("payroll_run_id <> @payrollRunId", Case.Sensitive, "Only another payroll's settlement keeps a request out.");
    }

    [Fact]
    public void A_request_has_one_settlement_in_force_and_settlements_keep_what_they_point_to()
    {
        var model = _db.GetService<IDesignTimeModel>().Model;
        var settlement = model.FindEntityType(typeof(OvertimeSettlement))!;

        settlement.GetTableName().ShouldBe("overtime_settlements");
        settlement.GetSchema().ShouldBe("hr");
        var unique = settlement.GetIndexes().Single(i => i.IsUnique);
        unique.Properties.Select(p => p.Name).ShouldBe([nameof(OvertimeSettlement.OvertimeRequestId)]);
        unique.GetDatabaseName().ShouldBe(OvertimeSettlementConfiguration.OnePerRequestIndex);
        unique.GetFilter().ShouldBe("is_deleted = false", "A reopened payroll's settlements are soft-deleted and free the request.");
        settlement.GetForeignKeys().Select(f => f.PrincipalEntityType.ClrType).ShouldBe(
            [typeof(Employee), typeof(OvertimeRequest), typeof(PayrollRun), typeof(Payslip)], ignoreOrder: true);
        settlement.GetForeignKeys().ShouldAllBe(f => f.DeleteBehavior == DeleteBehavior.Restrict);
        settlement.FindProperty(nameof(OvertimeSettlement.Amount))!.GetScale().ShouldBe(2);

        // The payslip keeps the requests it pays with it, and the basis and hours it paid on.
        var payslip = model.FindEntityType(typeof(Payslip))!;
        payslip.FindProperty(nameof(Payslip.OvertimeItems))!.GetColumnType().ShouldBe("jsonb");
        payslip.FindProperty(nameof(Payslip.PayBasis))!.GetColumnName().ShouldBe("pay_basis");
        model.FindEntityType(typeof(EmployeeSalaryStructure))!.FindProperty(nameof(EmployeeSalaryStructure.PayBasis))!.GetColumnName().ShouldBe("pay_basis");
    }
}
