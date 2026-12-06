using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Platform.Integrations;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>
/// The people enrolled on an attendance terminal set against the employees (INT-BIO): each person with the employee
/// whose terminal PIN they carry, and the staff expected to punch there who are not enrolled on it.
/// </summary>
internal static class TerminalRoll
{
    /// <summary>What the roll needs of an employee.</summary>
    public sealed record Staff(
        Guid Id,
        string Code,
        string Name,
        string? Pin,
        EmployeeStatus Status,
        DateOnly? LeavingDate,
        Guid? DepartmentId,
        bool IsAttendanceExempt);

    /// <summary>A person on the terminal, the employee with their PIN (null when none has it) and punches waiting for one.</summary>
    public sealed record Entry(TerminalUser User, Staff? Employee, int UnmatchedPunches);

    /// <summary>The people on the terminal by PIN, shorter PINs first so 9 comes before 10, each with their employee.</summary>
    public static IReadOnlyList<Entry> Match(
        IEnumerable<TerminalUser> users, IEnumerable<Staff> employees, IReadOnlyDictionary<string, int> unmatchedPunches)
    {
        var byPin = employees
            .Where(e => e.Pin is not null)
            .DistinctBy(e => e.Pin, StringComparer.Ordinal)
            .ToDictionary(e => e.Pin!, StringComparer.Ordinal);
        return users
            .DistinctBy(u => u.Pin, StringComparer.Ordinal)
            .OrderBy(u => u.Pin.Length)
            .ThenBy(u => u.Pin, StringComparer.Ordinal)
            .Select(u => new Entry(u, byPin.GetValueOrDefault(u.Pin), unmatchedPunches.GetValueOrDefault(u.Pin)))
            .ToList();
    }

    /// <summary>
    /// Whether an employee is expected to punch on a terminal: working here (not separated or suspended), attendance
    /// tracked, and in the terminal's department when it has one.
    /// </summary>
    public static bool ExpectedToPunch(Staff employee, Guid? departmentId) =>
        employee.Status is not (EmployeeStatus.Separated or EmployeeStatus.Suspended)
        && !employee.IsAttendanceExempt
        && (departmentId is null || employee.DepartmentId == departmentId);

    /// <summary>The staff expected to punch on the terminal who are not enrolled on it, by name.</summary>
    public static IReadOnlyList<Staff> NotEnrolled(IEnumerable<TerminalUser> users, IEnumerable<Staff> employees, Guid? departmentId)
    {
        var enrolled = users.Select(u => u.Pin).ToHashSet(StringComparer.Ordinal);
        return employees
            .Where(e => ExpectedToPunch(e, departmentId) && (e.Pin is null || !enrolled.Contains(e.Pin)))
            .DistinctBy(e => e.Id)
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Code, StringComparer.Ordinal)
            .ToList();
    }
}
