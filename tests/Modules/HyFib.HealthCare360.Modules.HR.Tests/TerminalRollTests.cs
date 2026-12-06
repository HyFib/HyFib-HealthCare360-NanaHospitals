using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Services;
using HyFib.HealthCare360.Platform.Integrations;

namespace HyFib.HealthCare360.Modules.HR.Tests;

public sealed class TerminalRollTests
{
    private static readonly Guid Wards = Guid.NewGuid();
    private static readonly Guid Pharmacy = Guid.NewGuid();
    private static readonly Dictionary<string, int> NoUnmatched = [];

    private static TerminalUser Person(string pin, string? name = null) => new(pin, name, IsAdministrator: false, IsDisabled: false);

    private static TerminalRoll.Staff Employee(
        string name, string? pin, EmployeeStatus status = EmployeeStatus.Active, Guid? department = null, bool exempt = false,
        DateOnly? leaving = null) =>
        new(Guid.NewGuid(), $"E-{name}", name, pin, status, leaving, department ?? Wards, exempt);

    [Fact]
    public void Each_person_on_the_terminal_comes_with_the_employee_whose_PIN_they_carry_in_PIN_order()
    {
        var anitha = Employee("Anitha", "9");
        var bala = Employee("Bala", "10", EmployeeStatus.Separated, leaving: new DateOnly(2026, 11, 30));
        var roll = TerminalRoll.Match(
            [Person("10", "BALA"), Person("101"), Person("9", "ANITHA"), Person("9", "ANITHA AGAIN")],
            [anitha, bala, Employee("Chitra", null)],
            new Dictionary<string, int> { ["101"] = 3 });

        roll.Select(e => e.User.Pin).ShouldBe(["9", "10", "101"]);
        roll[0].ShouldSatisfyAllConditions(e => e.Employee.ShouldBe(anitha), e => e.User.Name.ShouldBe("ANITHA"), e => e.UnmatchedPunches.ShouldBe(0));
        roll[1].Employee.ShouldBe(bala);
        roll[2].ShouldSatisfyAllConditions(e => e.Employee.ShouldBeNull(), e => e.UnmatchedPunches.ShouldBe(3));
    }

    [Fact]
    public void PINs_match_exactly()
    {
        var roll = TerminalRoll.Match([Person("0012"), Person("e17")], [Employee("Dinesh", "12"), Employee("Ezhil", "E17")], NoUnmatched);

        roll.ShouldAllBe(e => e.Employee == null);
    }

    [Fact]
    public void Staff_working_here_with_attendance_tracked_and_not_on_the_terminal_cannot_punch_there()
    {
        var onTerminal = Employee("Anitha", "9");
        var noPin = Employee("Chitra", null);
        var notEnrolled = Employee("Bala", "10", EmployeeStatus.Probation);
        var onNotice = Employee("Dinesh", "11", EmployeeStatus.OnNotice);

        var missing = TerminalRoll.NotEnrolled(
            [Person("9")],
            [
                onTerminal, noPin, notEnrolled, onNotice,
                Employee("Ezhil", null, EmployeeStatus.Separated),
                Employee("Farida", null, EmployeeStatus.Suspended),
                Employee("Gopal", null, exempt: true),
            ],
            departmentId: null);

        missing.ShouldBe([notEnrolled, noPin, onNotice]);
    }

    [Fact]
    public void A_department_terminal_expects_only_that_departments_staff()
    {
        var ward = Employee("Anitha", null, department: Wards);
        var pharmacist = Employee("Bala", null, department: Pharmacy);
        var unassigned = new TerminalRoll.Staff(Guid.NewGuid(), "E-C", "Chitra", null, EmployeeStatus.Active, null, null, false);

        TerminalRoll.NotEnrolled([], [ward, pharmacist, unassigned], Wards).ShouldBe([ward]);
        TerminalRoll.NotEnrolled([], [ward, pharmacist, unassigned], departmentId: null).ShouldBe([ward, pharmacist, unassigned]);
    }
}
