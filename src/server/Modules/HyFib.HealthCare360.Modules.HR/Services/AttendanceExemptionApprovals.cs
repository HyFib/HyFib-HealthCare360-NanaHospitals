using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Platform.Approvals;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>An employee to be exempted from attendance, as asked.</summary>
public sealed record AttendanceExemptionPayload(Guid EmployeeId);

/// <summary>
/// Exempting an employee from attendance is a change to their pay (maker-checker slice 11): an exempt employee loses pay only for
/// unpaid leave, never for days absent, as a loss-of-pay override would make it for one month. One HR user asks, saving the
/// employee's record; the exemption waits for someone else who approves payroll (<see cref="HRPermissions.PayrollApprove"/>),
/// never the one who asked (<c>approval.self</c>) and never the employee (<see cref="PayApprovals.OwnCode"/>); until then the
/// employee's pay follows their attendance. Taking an exemption away lowers pay and is made at once. Approved, a payroll already
/// processed with the employee on it goes back to draft, and the approval is audited with both names.
/// </summary>
public sealed class AttendanceExemptionApprovals(HospitalDbContext db, ICurrentUser current, IAuditLogger audit, IApprovals approvals)
{
    public const string Kind = "hr.attendance_exempt";

    /// <summary>Asks a second person to exempt <paramref name="employee"/> from attendance, in the caller's transaction.</summary>
    public Task<Result<ApprovalRequestDto>> AskAsync(Employee employee, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(employee);
        var name = $"{employee.FullName} ({employee.EmployeeCode})";
        return approvals.RequestAsync(
            Kind,
            new ApprovalSubject(nameof(Employee), employee.Id, null, employee.FacilityId, null),
            new AttendanceExemptionPayload(employee.Id),
            $"Exempt {name} from attendance",
            [
                new("Employee", name),
                new("What it reaches",
                    "Paid without attendance: loss of pay only for unpaid leave, never for days absent or not punched, from the next payroll processed. A payroll already processed goes back to draft. Until it is approved, attendance decides the pay."),
            ],
            "Exempted from attendance on the employee's record.",
            ct);
    }

    /// <summary>Makes an approved exemption, in the approval's transaction, if the employee is still on the rolls and not exempt.</summary>
    internal async Task<Result<string>> ApplyAsync(ApprovalRequest request, CancellationToken ct)
    {
        var payload = ApprovalPayload.Read<AttendanceExemptionPayload>(request.Payload);
        var employee = await db.Set<Employee>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).FirstOrDefaultAsync(e => e.Id == payload.EmployeeId, ct);
        if (employee is null)
        {
            return Error.Rule("employee.gone", "The employee no longer exists, so nothing was changed.");
        }

        if (employee.UserId is { } own && own == current.UserId)
        {
            return Error.Forbidden(PayApprovals.OwnCode, "This changes your own pay, so someone else who approves payroll decides it.");
        }

        if (employee.IsSeparated)
        {
            return Error.Rule("employee.separated", $"{employee.FullName} has been separated, so nothing was changed.");
        }

        if (employee.IsAttendanceExempt)
        {
            return Error.Rule("approval.stale", $"{employee.FullName} is already exempt from attendance, so nothing was changed.");
        }

        employee.IsAttendanceExempt = true;
        await PayrollReprocessing.SendBackRunsOfAsync(db, [employee.Id], ct);
        var words = $"{employee.EmployeeCode} exempted from attendance";
        var approver = current.DisplayName ?? current.UserName ?? "Unknown user";
        audit.Add(new AuditEntry(AuditCategories.Data, "employee.attendance_exempted",
            $"{words}: loss of pay only for unpaid leave (asked for by {request.RequestedByName}, approved by {approver})")
        {
            EntityType = nameof(Employee),
            EntityId = employee.Id.ToString(),
            Severity = AuditSeverity.Warning,
            Details = new { approval = request.Id, requestedBy = request.RequestedBy, approvedBy = current.UserId },
        });
        return words;
    }
}

/// <summary>An employee exempted from attendance: one HR user asks, another who approves payroll decides (maker-checker).</summary>
internal sealed class AttendanceExemptionApproval(AttendanceExemptionApprovals exemptions) : IApprovalAction
{
    public string Kind => AttendanceExemptionApprovals.Kind;

    public string Title => "Attendance exemption";

    public string ApprovePermission => HRPermissions.PayrollApprove;

    public Task<Result<string>> ApplyAsync(ApprovalRequest request, CancellationToken ct) => exemptions.ApplyAsync(request, ct);
}
