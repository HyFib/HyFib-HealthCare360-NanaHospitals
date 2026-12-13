using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Employees;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Files;
using ApprovalStatus = HyFib.HealthCare360.Modules.HR.Domain.ApprovalStatus;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Numbering;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>
/// Employee master (HR-01/02): code allocation, link validation (department, designation, manager without loops,
/// user account, practitioner, terminal PIN), encryption of bank/PAN details and separation. Salary payment details (the
/// bank account and the payment mode) are asked for and wait for a second person (<see cref="PaymentDetailsApprovals"/>), as
/// does an exemption from attendance on an existing record (<see cref="AttendanceExemptionApprovals"/>). Nobody edits their own
/// employee record or links their own sign-in to one (<see cref="OwnCode"/>): the link is how their own pay and leave are kept
/// from them (maker-checker slice 11).
/// </summary>
public sealed class EmployeeService(
    HospitalDbContext db,
    INumberSeries numbers,
    IFieldProtector protector,
    ICurrentUser currentUser,
    INotificationService notifications,
    PaymentDetailsApprovals paymentDetails,
    AttendanceExemptionApprovals exemptions,
    LeaveService leave,
    IAuditLogger audit,
    TimeProvider time)
{
    /// <summary>Refused: editing one's own employee record, or linking one's own sign-in to an employee record.</summary>
    public const string OwnCode = "hr.employee_own";

    public async Task<Result<EmployeeCreated>> CreateAsync(SaveEmployeeRequest request, CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facilityId)
        {
            return Error.Rule("facility.required", "Select a facility before adding employees.");
        }

        if (request.UserId is { } userId && userId == currentUser.UserId)
        {
            return OwnRecord();
        }

        var employee = new Employee { FacilityId = facilityId };
        var problem = await ValidateReferencesAsync(employee, request, ct)
                      ?? await CheckIdentifierConflictsAsync(null, request.Pan, request.Bank?.AccountNumber, confirmSharedAccount: false, ct);
        if (problem is not null)
        {
            return problem;
        }

        // A new employee starts with the payment mode asked for; a bank account given waits for a second person like any
        // later change, so the first salary is not sent anywhere on one person's word.
        Apply(employee, request);
        employee.PaymentMode = request.PaymentMode;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        employee.EmployeeCode = await numbers.NextAsync(HRNumberSeries.Employee, facilityId, ct);
        employee.MarkJoined();
        db.Add(employee);
        await db.SaveChangesAsync(ct);
        await LinkUnmatchedPunchesAsync(employee, ct);
        Guid? bankApproval = null;
        if (request.Bank is { } bank)
        {
            var asked = Asked(employee, request.PaymentMode, bank.BankName, bank.AccountNumber, bank.Ifsc);
            var requested = await paymentDetails.AskAsync(employee, asked.Details, asked.Index, confirmSharedAccount: false,
                "Bank account given when the employee was added.", ct);
            if (requested.IsFailure)
            {
                return requested.Error!;
            }

            bankApproval = requested.Value.Id;
        }

        await transaction.CommitAsync(ct);
        return new EmployeeCreated(employee.Id, employee.EmployeeCode, bankApproval);
    }

    /// <summary>
    /// Saves the employee at once, except a payment mode different from the one in force, which is asked for a second
    /// person's approval in the same save: then the request it waits in is returned (202), else none.
    /// </summary>
    public async Task<Result<ApprovalRequestDto?>> UpdateAsync(Guid id, SaveEmployeeRequest request, CancellationToken ct)
    {
        var employee = await db.Set<Employee>().FirstOrDefaultAsync(e => e.Id == id, ct);
        if (employee is null)
        {
            return Error.NotFound(nameof(Employee), id);
        }

        if (employee.IsSeparated)
        {
            return Error.Rule("employee.separated", "Separated employees are kept for records and cannot be edited.");
        }

        // One's own record (whose sign-in link keeps one's own pay and leave from one), or one's sign-in moved onto a record:
        // someone else in HR makes the change.
        if (currentUser.UserId is { } userId && (employee.UserId == userId || request.UserId == userId))
        {
            return OwnRecord();
        }

        if (request.Version is not { } version)
        {
            return Error.Field("version", "Reload the employee and try again.");
        }

        // An exemption from attendance waits for a second person, as a payment mode does: one asked for at a time.
        var exempting = request.IsAttendanceExempt && !employee.IsAttendanceExempt;
        if (exempting && request.PaymentMode != employee.PaymentMode)
        {
            return Error.Field("isAttendanceExempt",
                "The payment mode and the exemption from attendance are each approved by someone else: save one, then the other.");
        }

        var problem = await ValidateReferencesAsync(employee, request, ct)
                      ?? await CheckIdentifierConflictsAsync(id, request.Pan, null, confirmSharedAccount: false, ct);
        if (problem is not null)
        {
            return problem;
        }

        db.SetExpectedVersion(employee, version);
        var previousPin = employee.BiometricPin;
        var previousPractitionerId = employee.PractitionerId;
        var previousPayInputs = PayInputsOf(employee);
        Apply(employee, request);
        if (exempting)
        {
            // Paid by attendance until the exemption is approved.
            employee.IsAttendanceExempt = false;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (previousPractitionerId is not null && previousPractitionerId != employee.PractitionerId)
        {
            await AuditPractitionerLinkMovedAsync(employee, previousPractitionerId.Value, ct);
        }

        // The designation (its staff category) and the employment type decide the minimum wage a payslip is compared with, the
        // disability and its certificate the ESI ceiling, and the joining date the days paid: a payroll already processed with
        // the employee on it goes back to draft, to be processed again with them before it can be approved. (Approval works the
        // payslips out again as well, so one processed meanwhile is not approved on the old figures.)
        if (previousPayInputs != PayInputsOf(employee))
        {
            await PayrollReprocessing.SendBackRunsOfAsync(db, [employee.Id], ct);
        }

        await db.SaveChangesAsync(ct);
        if (employee.BiometricPin is not null && employee.BiometricPin != previousPin)
        {
            await LinkUnmatchedPunchesAsync(employee, ct);
        }

        ApprovalRequestDto? asked = null;
        if (exempting)
        {
            var requested = await exemptions.AskAsync(employee, ct);
            if (requested.IsFailure)
            {
                return requested.Error!;
            }

            asked = requested.Value;
        }

        if (request.PaymentMode != employee.PaymentMode)
        {
            var details = PaymentDetails.Of(employee) with { Mode = request.PaymentMode };
            if (details.Mode == SalaryPaymentMode.BankTransfer && details.AccountCipher is null)
            {
                return Error.Field("paymentMode", "No bank account is on record: give one through the bank details, which are approved with the payment mode.");
            }

            var requested = await paymentDetails.AskAsync(employee, details, null, confirmSharedAccount: false, "Payment mode changed on the employee's record.", ct);
            if (requested.IsFailure)
            {
                return requested.Error!;
            }

            asked = requested.Value;
        }

        await transaction.CommitAsync(ct);
        return asked;
    }

    /// <summary>
    /// Registrations are asked about by practitioner (<see cref="IRegistrationStanding"/>), through the employee record that
    /// links them: moving or clearing the link takes the registrations away from the practitioner, and so lifts a lapse. Audited
    /// at Warning when the practitioner it moves away from has a council registration that has lapsed today.
    /// </summary>
    private async Task AuditPractitionerLinkMovedAsync(Employee employee, Guid previousPractitionerId, CancellationToken ct)
    {
        var credentials = await db.Set<Credential>().AsNoTracking().Where(c => c.EmployeeId == employee.Id).ToListAsync(ct);
        foreach (var lapse in CouncilRegistrations.LapsesOn(credentials, time.LocalToday()))
        {
            audit.Add(new AuditEntry(AuditCategories.Data, "employee.practitioner_link_lapse_lifted",
                $"{employee.EmployeeCode}'s practitioner link was {(employee.PractitionerId is null ? "cleared" : "moved to another practitioner")}: " +
                $"{lapse.Registration.Describe()}, so the lapse no longer blocks that practitioner's prescribing")
            {
                EntityType = nameof(Employee),
                EntityId = employee.Id.ToString(),
                Severity = AuditSeverity.Warning,
                Details = new
                {
                    Action = "practitioner link changed",
                    PreviousPractitionerId = previousPractitionerId,
                    employee.PractitionerId,
                    LapsedType = lapse.Type,
                    LapsedRegistration = lapse.Registration.Number,
                    LapsedOn = lapse.Registration.ExpiredOn,
                },
            });
        }
    }

    /// <summary>
    /// Asks a second person to change the employee's salary payment details (maker-checker slice 11): nothing changes until
    /// someone else who approves payroll approves it, never the employee themself.
    /// </summary>
    public async Task<Result<ApprovalRequestDto>> RequestPaymentDetailsAsync(Guid id, UpdateBankDetailsRequest request, CancellationToken ct)
    {
        var employee = await db.Set<Employee>().AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, ct);
        if (employee is null)
        {
            return Error.NotFound(nameof(Employee), id);
        }

        if (employee.IsSeparated)
        {
            return Error.Rule("employee.separated", "Separated employees are kept for records and cannot be edited.");
        }

        if (employee.Version != request.Version)
        {
            return Error.ConcurrencyConflict;
        }

        var asked = string.IsNullOrWhiteSpace(request.AccountNumber)
            ? (Details: PaymentDetails.Of(employee) with { Mode = request.PaymentMode, BankName = Clean(request.BankName) ?? employee.BankName }, Index: (string?)null)
            : Asked(employee, request.PaymentMode, request.BankName, request.AccountNumber, request.Ifsc ?? string.Empty);
        if (asked.Details.Mode == SalaryPaymentMode.BankTransfer && asked.Details.AccountCipher is null)
        {
            return Error.Field("accountNumber", "Give the account number and IFSC the salary is to be paid into.");
        }

        if (PaymentDetailsChange.Same(PaymentDetails.Of(employee), asked.Details, protector.Unprotect))
        {
            return Error.Field("accountNumber", "Nothing changes: these are the payment details in force.");
        }

        if (asked.Index is not null)
        {
            var problem = await CheckIdentifierConflictsAsync(id, null, request.AccountNumber, request.ConfirmSharedAccount, ct);
            if (problem is not null)
            {
                return problem;
            }
        }

        return await paymentDetails.AskAsync(employee, asked.Details, asked.Index, request.ConfirmSharedAccount, request.Reason, ct);
    }

    /// <summary>
    /// Separates the employee as it happened, whatever was paid already: what a payroll already approved paid for days after the
    /// last working day (the month's salary, leave days given back to the balance) is returned for HR to recover in the full and
    /// final settlement.
    /// </summary>
    public async Task<Result<SeparationOutcome>> SeparateAsync(Guid id, SeparateEmployeeRequest request, CancellationToken ct)
    {
        var employee = await db.Set<Employee>().FirstOrDefaultAsync(e => e.Id == id, ct);
        if (employee is null)
        {
            return Error.NotFound(nameof(Employee), id);
        }

        // One's own separation (and so one's own full and final settlement) is someone else's in HR.
        if (currentUser.UserId is { } userId && employee.UserId == userId)
        {
            return OwnRecord();
        }

        db.SetExpectedVersion(employee, request.Version);
        var previousPractitionerId = employee.PractitionerId;
        var result = employee.Separate(request.LastWorkingDay, request.Reason, request.Note, time.LocalToday());
        if (result.IsFailure)
        {
            return result.Error!;
        }

        // Nothing may be rostered, pending or taken as leave beyond the last working day. The months of the days after it whose
        // payroll is approved already paid the employee for those days (their salary, leave given back to the balance): HR are
        // told, to recover it in the full and final settlement. A last working day on a month's last day leaves none in that month.
        var lastDay = request.LastWorkingDay;
        var dayAfter = lastDay.AddDays(1);
        var afterKey = (dayAfter.Year * 100) + dayAfter.Month;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var warnings = new List<string>();
        var paidMonths = await db.Set<PayrollRun>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(r => r.FacilityId == employee.FacilityId && r.Status != PayrollRunStatus.Draft && r.Status != PayrollRunStatus.Processed
                        && (r.Year * 100) + r.Month >= afterKey)
            .OrderBy(r => r.Year).ThenBy(r => r.Month)
            .Select(r => new { r.Year, r.Month })
            .ToListAsync(ct);
        if (paidMonths.Count > 0)
        {
            var months = string.Join(", ", paidMonths.Select(m => new DateOnly(m.Year, m.Month, 1).ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture)));
            warnings.Add($"The payroll of {months} is already approved: it paid {employee.FullName} the full month, past the last working day {lastDay:dd MMM yyyy}. Recover the days after it in the full and final settlement.");
        }

        warnings.AddRange(await leave.EndAtAsync(employee, lastDay, ct));
        foreach (var entry in await db.Set<RosterEntry>().Where(r => r.EmployeeId == id && r.Date > lastDay).ToListAsync(ct))
        {
            db.Remove(entry);
        }

        // The practitioner link is let go (Employee.Separate): a lapse it lifts is audited as for a link moved by hand.
        if (previousPractitionerId is { } practitionerId)
        {
            await AuditPractitionerLinkMovedAsync(employee, practitionerId, ct);
        }

        // The month of the last working day, and any after it, pay the employee only to it: a payroll already processed for them
        // goes back to draft, to be processed again before it can be approved.
        await PayrollReprocessing.SendBackFacilityRunsFromAsync(db, employee.FacilityId, new DateOnly(lastDay.Year, lastDay.Month, 1), ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        if (employee.UserId is not null)
        {
            await notifications.NotifyPermissionHoldersAsync(PlatformPermissions.UsersManage, employee.FacilityId,
                "Disable the user account of a separated employee",
                $"{employee.FullName} ({employee.EmployeeCode}) was separated with effect from {lastDay:dd MMM yyyy}. Deactivate their sign-in.",
                "/admin/users", "security", "warning", ct);
        }

        return new SeparationOutcome(warnings);
    }

    private async Task<Error?> ValidateReferencesAsync(Employee employee, SaveEmployeeRequest request, CancellationToken ct)
    {
        if (request.DepartmentId is { } departmentId && !await db.Set<Department>().AnyAsync(d => d.Id == departmentId && d.IsActive, ct))
        {
            return Error.Field("departmentId", "Choose an active department.");
        }

        if (request.DesignationId is { } designationId && !await db.Set<Designation>().AnyAsync(d => d.Id == designationId && d.IsActive, ct))
        {
            return Error.Field("designationId", "Choose an active designation.");
        }

        if (request.HasDisability && request.DisabilityCertificateFileId is { } certificateId && !await db.Set<StoredFile>().AnyAsync(f => f.Id == certificateId, ct))
        {
            return Error.Field("disabilityCertificateFileId", "The scanned certificate was not found: upload it again.");
        }

        if (request.DefaultShiftId is { } shiftId && !await db.Set<Shift>().AnyAsync(s => s.Id == shiftId && s.IsActive, ct))
        {
            return Error.Field("defaultShiftId", "Choose an active shift.");
        }

        if (request.AutoShiftIds is { Count: > 0 } autoShiftIds)
        {
            // The shifts already worked stay valid when one is retired; a newly added one must be active.
            var wanted = autoShiftIds.Distinct().Except(employee.AutoShiftIds).ToList();
            if (wanted.Count > 0 && await db.Set<Shift>().CountAsync(s => wanted.Contains(s.Id) && s.IsActive, ct) != wanted.Count)
            {
                return Error.Field("autoShiftIds", "Choose active shifts.");
            }
        }

        if (request.ReportingManagerId is { } managerId)
        {
            if (managerId == employee.Id)
            {
                return Error.Field("reportingManagerId", "An employee cannot report to themselves.");
            }

            var managers = await db.Set<Employee>().Where(e => e.Status != EmployeeStatus.Separated)
                .Select(e => new { e.Id, e.ReportingManagerId })
                .ToDictionaryAsync(e => e.Id, e => e.ReportingManagerId, ct);
            if (!managers.ContainsKey(managerId))
            {
                return Error.Field("reportingManagerId", "Choose a current employee of this facility as reporting manager.");
            }

            if (ReportingChain.CreatesCycle(employee.Id, managerId, id => managers.GetValueOrDefault(id)))
            {
                return Error.Field("reportingManagerId", "This manager (directly or indirectly) reports to this employee.");
            }
        }

        if (request.UserId is { } userId)
        {
            if (!await db.Set<User>().AnyAsync(u => u.Id == userId && u.Type == UserType.Staff, ct))
            {
                return Error.Field("userId", "Choose a staff user account.");
            }

            // One current record per sign-in. A separated record keeps its link, so the checks of one's own pay and record still
            // cover it (its full and final settlement), and a rejoiner's new record takes the same sign-in: their own pay and record
            // are kept from them there too.
            var holder = await db.Set<Employee>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .Where(e => e.UserId == userId && e.Id != employee.Id && e.Status != EmployeeStatus.Separated).Select(e => e.EmployeeCode).FirstOrDefaultAsync(ct);
            if (holder is not null)
            {
                return Error.Conflict("employee.user_linked", $"This user account is already linked to employee {holder}.");
            }
        }

        if (request.PractitionerId is { } practitionerId)
        {
            if (!await db.Set<Practitioner>().AnyAsync(p => p.Id == practitionerId, ct))
            {
                return Error.Field("practitionerId", "Choose a practitioner from the doctors' master.");
            }

            var holder = await db.Set<Employee>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .Where(e => e.PractitionerId == practitionerId && e.Id != employee.Id).Select(e => e.EmployeeCode).FirstOrDefaultAsync(ct);
            if (holder is not null)
            {
                return Error.Conflict("employee.practitioner_linked", $"This practitioner is already linked to employee {holder}.");
            }
        }

        if (!string.IsNullOrWhiteSpace(request.BiometricPin))
        {
            var pin = request.BiometricPin.Trim();
            var holder = await db.Set<Employee>()
                .Where(e => e.FacilityId == employee.FacilityId && e.BiometricPin == pin && e.Id != employee.Id)
                .Select(e => e.EmployeeCode).FirstOrDefaultAsync(ct);
            if (holder is not null)
            {
                return Error.Conflict("employee.pin_in_use", $"Terminal PIN {pin} is already assigned to {holder}.");
            }
        }

        return null;
    }

    private async Task<Error?> CheckIdentifierConflictsAsync(Guid? excludeId, string? pan, string? accountNumber, bool confirmSharedAccount, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(pan))
        {
            var indexes = protector.BlindIndexes(HrIdentifiers.Normalize(pan)).ToArray();
            var holder = await db.Set<Employee>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .Where(e => e.PanIndex != null && indexes.Contains(e.PanIndex) && e.Id != excludeId && e.Status != EmployeeStatus.Separated)
                .Select(e => e.EmployeeCode).FirstOrDefaultAsync(ct);
            if (holder is not null)
            {
                return Error.Conflict("employee.pan_in_use", $"This PAN is already recorded for current employee {holder}.");
            }
        }

        if (!string.IsNullOrWhiteSpace(accountNumber) && !confirmSharedAccount)
        {
            var indexes = protector.BlindIndexes(HrIdentifiers.Normalize(accountNumber)).ToArray();
            var holder = await db.Set<Employee>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .Where(e => e.BankAccountIndex != null && indexes.Contains(e.BankAccountIndex) && e.Id != excludeId && e.Status != EmployeeStatus.Separated)
                .Select(e => e.EmployeeCode).FirstOrDefaultAsync(ct);
            if (holder is not null)
            {
                return Error.Conflict("employee.bank_account_shared",
                    $"Salary for current employee {holder} is already paid into this account. Confirm only if the account is genuinely shared.",
                    new { requiresConfirmation = true });
            }
        }

        return null;
    }

    /// <summary>
    /// What of an employee a processed payroll's payslip was worked out with beyond the pay itself, the attendance exemption (loss
    /// of pay from attendance, or from unpaid leave only) and the joining date (the days on the rolls) included.
    /// </summary>
    private static (Guid? DesignationId, EmploymentType EmploymentType, bool HasDisability, DateOnly? DisabilityValidUntil, string? Certificate, bool AttendanceExempt,
        DateOnly JoiningDate) PayInputsOf(Employee e) =>
        (e.DesignationId, e.EmploymentType, e.HasDisability, e.DisabilityValidUntil, e.DisabilityCertificateNumber, e.IsAttendanceExempt, e.JoiningDate);

    private static Error OwnRecord() =>
        Error.Forbidden(OwnCode, "This is your own employee record: someone else in HR changes it, or links your sign-in to it.");

    private void Apply(Employee employee, SaveEmployeeRequest request)
    {
        employee.SetName(request.Title, request.FirstName, request.MiddleName, request.LastName);
        employee.Gender = request.Gender;
        employee.DateOfBirth = request.DateOfBirth;
        employee.Phone = Phone.Normalize(request.Phone);
        employee.Email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim().ToLowerInvariant();
        employee.Address = request.Address ?? new Address();
        employee.EmergencyContactName = Clean(request.EmergencyContactName);
        employee.EmergencyContactPhone = Phone.Normalize(request.EmergencyContactPhone);
        employee.DepartmentId = request.DepartmentId;
        employee.DesignationId = request.DesignationId;
        employee.EmploymentType = request.EmploymentType;
        employee.Status = request.Status;
        employee.JoiningDate = request.JoiningDate;
        employee.ConfirmationDate = request.ConfirmationDate;
        employee.ReportingManagerId = request.ReportingManagerId;
        employee.UserId = request.UserId;
        employee.PractitionerId = request.PractitionerId;
        employee.BiometricPin = Clean(request.BiometricPin);
        employee.DefaultShiftId = request.DefaultShiftId;
        employee.AutoShiftIds = request.AutoShiftIds is { Count: > 0 } autoShiftIds
            ? [.. autoShiftIds.Distinct().Where(id => id != request.DefaultShiftId)]
            : [];
        employee.WeeklyOff = request.WeeklyOff;
        employee.IsAttendanceExempt = request.IsAttendanceExempt;
        employee.HasDisability = request.HasDisability;
        employee.DisabilityCertificateNumber = request.HasDisability ? Clean(request.DisabilityCertificateNumber)?.ToUpperInvariant() : null;
        employee.DisabilityIssuedBy = request.HasDisability ? Clean(request.DisabilityIssuedBy) : null;
        employee.DisabilityValidUntil = request.HasDisability ? request.DisabilityValidUntil : null;
        employee.DisabilityCertificateFileId = request.HasDisability ? request.DisabilityCertificateFileId : null;
        employee.Uan = string.IsNullOrWhiteSpace(request.Uan) ? null : HrIdentifiers.Normalize(request.Uan);
        employee.PfNumber = Clean(request.PfNumber)?.ToUpperInvariant();
        employee.EsiNumber = string.IsNullOrWhiteSpace(request.EsiNumber) ? null : HrIdentifiers.Normalize(request.EsiNumber);
        employee.PhotoFileId = request.PhotoFileId;
        employee.Notes = Clean(request.Notes);

        // null = leave unchanged, "" = remove, value = replace.
        if (request.Pan is not null)
        {
            if (string.IsNullOrWhiteSpace(request.Pan))
            {
                employee.PanCipher = employee.PanIndex = employee.PanMasked = null;
            }
            else
            {
                var pan = HrIdentifiers.Normalize(request.Pan);
                employee.PanCipher = protector.Protect(pan);
                employee.PanIndex = protector.BlindIndex(pan);
                employee.PanMasked = HrIdentifiers.MaskPan(pan);
            }
        }
    }

    /// <summary>
    /// The payment details asked for, with <paramref name="accountNumber"/> encrypted, and its blind index when it is a new
    /// account; the account already on record keeps its encrypted value, so asking for it again is no change.
    /// </summary>
    private (PaymentDetails Details, string? Index) Asked(Employee employee, SalaryPaymentMode mode, string? bankName, string accountNumber, string ifsc)
    {
        var account = HrIdentifiers.Normalize(accountNumber);
        var code = HrIdentifiers.Normalize(ifsc);
        var sameAccount = string.Equals(protector.Unprotect(employee.BankAccountCipher), account, StringComparison.Ordinal);
        var sameIfsc = string.Equals(protector.Unprotect(employee.BankIfscCipher), code, StringComparison.Ordinal);
        return (new PaymentDetails(
                mode,
                Clean(bankName),
                sameAccount ? employee.BankAccountCipher : protector.Protect(account),
                HrIdentifiers.MaskAccount(account),
                sameIfsc ? employee.BankIfscCipher : protector.Protect(code),
                HrIdentifiers.MaskIfsc(code)),
            sameAccount ? null : protector.BlindIndex(account));
    }

    /// <summary>Punches received before HR assigned this PIN are attached to the employee now.</summary>
    private Task<int> LinkUnmatchedPunchesAsync(Employee employee, CancellationToken ct) =>
        employee.BiometricPin is not { } pin
            ? Task.FromResult(0)
            : db.Set<AttendancePunch>()
                .Where(p => p.FacilityId == employee.FacilityId && p.EmployeeId == null && p.Pin == pin)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.EmployeeId, employee.Id), ct);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
