using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Services;

namespace HyFib.HealthCare360.Modules.HR.Features.Employees;

public sealed record DesignationDto(Guid Id, string Code, string Name, StaffCategory Category, int Grade, bool IsActive, uint Version);

public sealed record SaveDesignationRequest(string Code, string Name, StaffCategory Category, int Grade, bool IsActive, uint? Version);

public sealed record EmployeeListItem(
    Guid Id,
    string EmployeeCode,
    string FullName,
    Gender Gender,
    Guid? DepartmentId,
    string? DepartmentName,
    Guid? DesignationId,
    string? DesignationName,
    EmploymentType EmploymentType,
    EmployeeStatus Status,
    DateOnly JoiningDate,
    string? PhoneMasked,
    bool HasUserAccount,
    string? BiometricPin);

public sealed record EmployeeDetail(
    Guid Id,
    string EmployeeCode,
    string? Title,
    string FirstName,
    string? MiddleName,
    string? LastName,
    string FullName,
    Gender Gender,
    DateOnly? DateOfBirth,
    string? Phone,
    string? Email,
    Address Address,
    string? EmergencyContactName,
    string? EmergencyContactPhone,
    Guid? DepartmentId,
    string? DepartmentName,
    Guid? DesignationId,
    string? DesignationName,
    EmploymentType EmploymentType,
    EmployeeStatus Status,
    DateOnly JoiningDate,
    DateOnly? ConfirmationDate,
    DateOnly? LeavingDate,
    SeparationReason? SeparationReason,
    string? SeparationNote,
    Guid? ReportingManagerId,
    string? ReportingManagerName,
    Guid? UserId,
    Guid? PractitionerId,
    string? BiometricPin,
    Guid? DefaultShiftId,
    Weekday? WeeklyOff,
    bool IsAttendanceExempt,
    SalaryPaymentMode PaymentMode,
    string? BankName,
    string? BankAccountMasked,
    string? BankIfscMasked,
    string? PanMasked,
    string? Uan,
    string? PfNumber,
    string? EsiNumber,
    Guid? PhotoFileId,
    string? Notes,
    uint Version,
    PendingPaymentDetails? PendingPaymentDetails = null,
    bool HasDisability = false,
    string? DisabilityCertificateNumber = null,
    string? DisabilityIssuedBy = null,
    DateOnly? DisabilityValidUntil = null,
    Guid? DisabilityCertificateFileId = null,
    IReadOnlyList<Guid>? AutoShiftIds = null);

public sealed record BankDetailsInput(string? BankName, string AccountNumber, string Ifsc);

/// <summary>
/// Create/update payload. <see cref="Pan"/>: null keeps the stored value, "" removes it. Bank details are accepted at
/// creation only, and wait there for a second person as every later change does (the bank-details endpoint). A payment
/// mode different from the one in force is asked for, not saved (maker-checker slice 11); a new employee's is saved.
/// <see cref="HasDisability"/> raises the ESI wage ceiling for the employee and needs the certificate number as its evidence;
/// the issuer, the date it is valid until (a temporary certificate: the higher ceiling stops after it) and the scanned
/// certificate (a file in the encrypted store, as a credential keeps one) complete it. <see cref="AutoShiftIds"/> are the other
/// shifts the employee works: a day without a roster entry is planned on the one read from its punches, among them and
/// <see cref="DefaultShiftId"/> (auto shift); none (or null) plans such days on the usual shift alone.
/// </summary>
public sealed record SaveEmployeeRequest(
    string? Title,
    string FirstName,
    string? MiddleName,
    string? LastName,
    Gender Gender,
    DateOnly? DateOfBirth,
    string? Phone,
    string? Email,
    Address? Address,
    string? EmergencyContactName,
    string? EmergencyContactPhone,
    Guid? DepartmentId,
    Guid? DesignationId,
    EmploymentType EmploymentType,
    EmployeeStatus Status,
    DateOnly JoiningDate,
    DateOnly? ConfirmationDate,
    Guid? ReportingManagerId,
    Guid? UserId,
    Guid? PractitionerId,
    string? BiometricPin,
    Guid? DefaultShiftId,
    Weekday? WeeklyOff,
    bool IsAttendanceExempt,
    SalaryPaymentMode PaymentMode,
    string? Pan,
    string? Uan,
    string? PfNumber,
    string? EsiNumber,
    Guid? PhotoFileId,
    string? Notes,
    BankDetailsInput? Bank,
    uint? Version,
    bool HasDisability = false,
    string? DisabilityCertificateNumber = null,
    string? DisabilityIssuedBy = null,
    DateOnly? DisabilityValidUntil = null,
    Guid? DisabilityCertificateFileId = null,
    IReadOnlyList<Guid>? AutoShiftIds = null);

/// <summary>
/// Salary payment details as they should be, asked for a second person's approval (maker-checker slice 11).
/// <see cref="AccountNumber"/> and <see cref="Ifsc"/> go together; none keeps the account on record (switching to cash, or
/// back to it from cash or cheque). <see cref="Version"/> is the employee's version as seen.
/// </summary>
public sealed record UpdateBankDetailsRequest(
    SalaryPaymentMode PaymentMode, string? BankName, string? AccountNumber, string? Ifsc, bool ConfirmSharedAccount, string Reason, uint Version);

public sealed record SeparateEmployeeRequest(DateOnly LastWorkingDay, SeparationReason Reason, string? Note, uint Version);

/// <summary>
/// A separation made, and what HR should know of its pay: a payroll already approved that paid days after the last working day
/// (salary, or approved leave whose days are back in the balance), which the full and final settlement recovers.
/// </summary>
public sealed record SeparationOutcome(IReadOnlyList<string> Warnings);

/// <param name="BankApprovalId">The request a new employee's bank account waits in, when one was given.</param>
public sealed record EmployeeCreated(Guid Id, string EmployeeCode, Guid? BankApprovalId = null);

internal static class EmployeeRules
{
    public static bool ValidName(string? value) => value is null || value.All(c => char.IsLetter(c) || c is ' ' or '.' or '\'' or '-');

    public static bool ValidCode(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Trim().All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    public static bool ValidPfNumber(string? value) =>
        string.IsNullOrWhiteSpace(value) || (value.Length <= 32 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '-'));
}

public sealed class SaveDesignationRequestValidator : AbstractValidator<SaveDesignationRequest>
{
    public SaveDesignationRequestValidator()
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(24).Must(EmployeeRules.ValidCode).WithMessage("Use letters, digits, '-' or '_'.");
        RuleFor(x => x.Name).NotEmpty().SafeText(100);
        RuleFor(x => x.Grade).InclusiveBetween(0, 99);
    }
}

public sealed class SaveEmployeeRequestValidator : AbstractValidator<SaveEmployeeRequest>
{
    public SaveEmployeeRequestValidator(TimeProvider time)
    {
        var today = time.LocalToday();

        RuleFor(x => x.FirstName).NotEmpty().WithMessage("First name is required.").MaximumLength(100)
            .Must(EmployeeRules.ValidName).WithMessage("Use letters, spaces, dots, apostrophes or hyphens.");
        RuleFor(x => x.MiddleName).MaximumLength(100).Must(EmployeeRules.ValidName).WithMessage("Use letters only.");
        RuleFor(x => x.LastName).MaximumLength(100).Must(EmployeeRules.ValidName).WithMessage("Use letters only.");
        RuleFor(x => x.Title).MaximumLength(16);
        RuleFor(x => x.DateOfBirth)
            .Must(d => d is null || (d <= today && d.Value.Year >= 1930)).WithMessage("Enter a valid date of birth.");
        RuleFor(x => x)
            .Must(x => x.DateOfBirth is null || x.DateOfBirth.Value.AddYears(18) <= x.JoiningDate)
            .WithName("dateOfBirth").WithMessage("Employees must be at least 18 years old on the joining date.");
        RuleFor(x => x.Phone).PhoneNumber();
        RuleFor(x => x.EmergencyContactPhone).PhoneNumber();
        RuleFor(x => x.Email).EmailAddress().MaximumLength(256).When(x => !string.IsNullOrWhiteSpace(x.Email));
        RuleFor(x => x.Address!.PinCode).PinCode().When(x => !string.IsNullOrWhiteSpace(x.Address?.PinCode));
        RuleFor(x => x.EmergencyContactName).SafeText(200);
        RuleFor(x => x.JoiningDate)
            .Must(d => d.Year >= 1960 && d <= today.AddYears(1)).WithMessage("Enter a valid joining date.");
        RuleFor(x => x.ConfirmationDate)
            .Must((x, d) => d is null || d >= x.JoiningDate).WithMessage("Confirmation cannot be before joining.");
        RuleFor(x => x.Status).NotEqual(EmployeeStatus.Separated).WithMessage("Use the separation action to separate an employee.");
        RuleFor(x => x.BiometricPin)
            .Must(p => string.IsNullOrWhiteSpace(p) || ZkTecoAttLogParser.IsValidPin(p.Trim()))
            .WithMessage($"Use up to {ZkTecoAttLogParser.MaxPinLength} letters or digits, exactly as enrolled on the terminal.");
        RuleFor(x => x.AutoShiftIds)
            .Must(ids => ids is null || ids.Distinct().Count() <= Employee.MaxAutoShifts)
            .WithMessage($"Choose at most {Employee.MaxAutoShifts} shifts.");
        RuleFor(x => x.Pan).Must(p => string.IsNullOrWhiteSpace(p) || HrIdentifiers.IsValidPan(p)).WithMessage("Enter a valid PAN (ABCDE1234F).");
        RuleFor(x => x.Uan).Must(u => string.IsNullOrWhiteSpace(u) || HrIdentifiers.IsValidUan(u)).WithMessage("UAN must have 12 digits.");
        RuleFor(x => x.EsiNumber).Must(e => string.IsNullOrWhiteSpace(e) || HrIdentifiers.IsValidEsiNumber(e)).WithMessage("Enter a valid ESI insurance number.");
        RuleFor(x => x.PfNumber).Must(EmployeeRules.ValidPfNumber).WithMessage("Enter a valid PF member number.");
        RuleFor(x => x.Notes).SafeText(1000);
        RuleFor(x => x.DisabilityCertificateNumber).NotEmpty().When(x => x.HasDisability)
            .WithMessage("Enter the disability certificate (UDID) number: it is the evidence for the higher ESI ceiling.");
        RuleFor(x => x.DisabilityIssuedBy).SafeText(200);
        RuleFor(x => x.DisabilityValidUntil).Must(d => d is null || d.Value.Year >= 2000).WithMessage("Enter the date the disability certificate is valid until.");
        RuleFor(x => x.DisabilityCertificateNumber).MaximumLength(40)
            .Must(c => string.IsNullOrWhiteSpace(c) || c.Trim().All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '/' or ' '))
            .WithMessage("Use letters, digits, '-' or '/'.");
        RuleFor(x => x.Bank!).SetValidator(new BankDetailsInputValidator()).When(x => x.Bank is not null);
    }
}

public sealed class BankDetailsInputValidator : AbstractValidator<BankDetailsInput>
{
    public BankDetailsInputValidator()
    {
        RuleFor(x => x.BankName).SafeText(100);
        RuleFor(x => x.AccountNumber).Must(HrIdentifiers.IsValidBankAccount).WithMessage("Account numbers have 9 to 18 digits.");
        RuleFor(x => x.Ifsc).Must(HrIdentifiers.IsValidIfsc).WithMessage("Enter a valid IFSC (for example SBIN0001234).");
    }
}

public sealed class UpdateBankDetailsRequestValidator : AbstractValidator<UpdateBankDetailsRequest>
{
    public UpdateBankDetailsRequestValidator()
    {
        RuleFor(x => x.PaymentMode).IsInEnum();
        RuleFor(x => x.BankName).SafeText(100);
        RuleFor(x => x.AccountNumber).Must(HrIdentifiers.IsValidBankAccount).When(x => !string.IsNullOrWhiteSpace(x.AccountNumber))
            .WithMessage("Account numbers have 9 to 18 digits.");
        RuleFor(x => x.Ifsc).Must(HrIdentifiers.IsValidIfsc).When(x => !string.IsNullOrWhiteSpace(x.Ifsc))
            .WithMessage("Enter a valid IFSC (for example SBIN0001234).");
        RuleFor(x => x.Ifsc).NotEmpty().When(x => !string.IsNullOrWhiteSpace(x.AccountNumber)).WithMessage("Enter the IFSC of the new account.");
        RuleFor(x => x.AccountNumber).NotEmpty().When(x => !string.IsNullOrWhiteSpace(x.Ifsc)).WithMessage("Enter the account number for this IFSC.");
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Say why the payment details change: the person who approves it reads it.").SafeText(500);
        RuleFor(x => x.Version).SeenVersion();
    }
}

public sealed class SeparateEmployeeRequestValidator : AbstractValidator<SeparateEmployeeRequest>
{
    public SeparateEmployeeRequestValidator() => RuleFor(x => x.Note).SafeText(500);
}
