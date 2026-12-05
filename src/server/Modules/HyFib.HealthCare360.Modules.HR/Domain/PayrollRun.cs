using HyFib.HealthCare360.Modules.HR.Domain.Statutory;

namespace HyFib.HealthCare360.Modules.HR.Domain;

public enum PayrollRunStatus
{
    /// <summary>Created; inputs (arrears, canteen recoveries…) are being collected.</summary>
    Draft = 0,

    /// <summary>Payslips computed; can be re-processed after corrections.</summary>
    Processed,

    /// <summary>Checked and approved by someone other than the processor; payslips visible to employees.</summary>
    Approved,

    /// <summary>Bank transfer done.</summary>
    Paid,

    /// <summary>Closed for good; the month's attendance is locked too.</summary>
    Locked,
}

/// <summary>
/// A month's payroll for one facility. The status machine enforces maker-checker (the approver must differ from the
/// processor) and prevents edits once money has moved.
/// </summary>
public sealed class PayrollRun : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public int Year { get; set; }
    public int Month { get; set; }
    public PayrollRunStatus Status { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }

    /// <summary>Who processed the payroll last.</summary>
    public Guid? ProcessedByUserId { get; set; }

    /// <summary>
    /// Everyone who has processed the payroll, each once: a month processed by one person, sent back and processed again by
    /// another was made by both, and neither approves it (<see cref="Approve"/>). Empty for a month last processed before
    /// they were kept (<see cref="ProcessedByUserId"/> still holds who processed it).
    /// </summary>
    public List<Guid> ProcessedByUserIds { get; set; } = [];

    public DateTimeOffset? ApprovedAt { get; set; }
    public Guid? ApprovedByUserId { get; set; }
    public DateOnly? PaidOn { get; set; }
    public string? PaymentReference { get; set; }
    public DateTimeOffset? LockedAt { get; set; }
    public int EmployeeCount { get; set; }
    public decimal TotalGross { get; set; }
    public decimal TotalDeductions { get; set; }
    public decimal TotalNet { get; set; }
    public string? Notes { get; set; }
    public string? ReopenReason { get; set; }

    /// <summary>
    /// When its bank file was first exported, since it was last approved: from then on the bank may be paying it, so it is not
    /// reopened unless the reopening says the file was recalled (<see cref="Reopen"/>; finance-02, review of 4 December 2026).
    /// </summary>
    public DateTimeOffset? BankFileExportedAt { get; set; }

    /// <summary>
    /// When the payslips' payment details (mode, account, IFSC) were fixed from the employees' details in force: at approval.
    /// The bank file pays these, never the employees' details as they are at export (maker-checker slice 11). Null before
    /// approval, after a reopening, and for a payroll approved before payment details were fixed (its bank file is refused
    /// until it is reopened and approved again).
    /// </summary>
    public DateTimeOffset? BankDetailsFixedAt { get; set; }

    /// <summary>
    /// The PF, ESI, EPS and EDLI rates and ceilings the payslips were worked out with, as JSON (<see cref="StatutoryRateSet"/>):
    /// fixed each time the month is processed, so its returns (the ECR's EPS and EDLI split) are worked out with the same
    /// values after the month is approved, whatever change to the rates is saved later. Null for a month processed before
    /// the rates were kept (its returns read the rates in force for it).
    /// </summary>
    public string? StatutoryRates { get; set; }

    /// <summary>The rates the payslips were worked out with (<see cref="StatutoryRates"/>), or null when none were kept.</summary>
    public StatutoryRateSet? RatesUsed() =>
        StatutoryRates is { Length: > 0 } json ? System.Text.Json.JsonSerializer.Deserialize<StatutoryRateSet>(json) : null;

    /// <summary>Keeps the rates the payslips are being worked out with (<see cref="StatutoryRates"/>).</summary>
    public void KeepRates(StatutoryRateSet rates) => StatutoryRates = System.Text.Json.JsonSerializer.Serialize(rates);

    public DateOnly PeriodStart => new(Year, Month, 1);

    public DateOnly PeriodEnd => new(Year, Month, DateTime.DaysInMonth(Year, Month));

    /// <summary>Inputs and payslips may change only before approval.</summary>
    public bool IsEditable => Status is PayrollRunStatus.Draft or PayrollRunStatus.Processed;

    public Result MarkProcessed(Guid? userId, DateTimeOffset now, int employeeCount, decimal gross, decimal deductions, decimal net)
    {
        if (!IsEditable)
        {
            return Error.Rule("payroll.not_editable", "An approved or paid payroll cannot be processed again. Reopen it first.");
        }

        Status = PayrollRunStatus.Processed;
        ProcessedByUserId = userId;
        if (userId is { } processor && !ProcessedByUserIds.Contains(processor))
        {
            ProcessedByUserIds = [.. ProcessedByUserIds, processor];
        }

        ProcessedAt = now;
        EmployeeCount = employeeCount;
        TotalGross = gross;
        TotalDeductions = deductions;
        TotalNet = net;
        return Result.Success();
    }

    /// <summary>
    /// A change its payslips were worked out against (an input added or taken off, attendance or leave that changes loss of pay,
    /// a salary structure, a minimum wage, the PF and ESI rates, an employee's designation, its staff category or their
    /// employment type for the minimum wage, their attendance exemption, or their disability for the ESI ceiling) is saved after
    /// the month was processed, or the month was processed before HC360 checked minimum wages: the month goes back to draft, to
    /// be processed again before it can be approved. A month not processed, or already approved, is left.
    /// </summary>
    public bool NeedsReprocessing()
    {
        if (Status != PayrollRunStatus.Processed)
        {
            return false;
        }

        Status = PayrollRunStatus.Draft;
        return true;
    }

    public Result Approve(Guid approverUserId, DateTimeOffset now)
    {
        if (Status != PayrollRunStatus.Processed)
        {
            return Error.Rule("payroll.not_processed", "Only a processed payroll can be approved.");
        }

        if (ProcessedByUserId == approverUserId || ProcessedByUserIds.Contains(approverUserId))
        {
            return Error.Forbidden("payroll.maker_checker", "The person who processed the payroll cannot approve it.");
        }

        Status = PayrollRunStatus.Approved;
        ApprovedByUserId = approverUserId;
        ApprovedAt = now;
        BankDetailsFixedAt = now;
        return Result.Success();
    }

    /// <summary>
    /// Sends an approved payroll back for corrections, before any money moves: once its bank file is exported, only when
    /// <paramref name="bankFileRecalled"/> says the bank was told not to process it, else the corrected payroll would be paid
    /// again on top of the file already with the bank.
    /// </summary>
    /// <summary>Code of the refusal to reopen a payroll whose bank file was exported and not said to be recalled.</summary>
    public const string BankFileExportedCode = "payroll.bank_file_exported";

    public Result Reopen(string reason, bool bankFileRecalled = false)
    {
        if (Status != PayrollRunStatus.Approved)
        {
            return Error.Rule("payroll.not_reopenable", "Only an approved payroll that has not been paid can be reopened.");
        }

        if (BankFileExportedAt is { } exported && !bankFileRecalled)
        {
            return Error.Rule(BankFileExportedCode,
                $"The bank file of this payroll was exported on {exported.ToOffset(TimeSpan.FromHours(5.5)).ToString("dd MMM yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture)}: "
                + "the bank may already be paying it. Reopen it only once the bank has confirmed it will not process that file, and say so.");
        }

        Status = PayrollRunStatus.Processed;
        ApprovedByUserId = null;
        ApprovedAt = null;
        BankDetailsFixedAt = null;
        BankFileExportedAt = null;
        ReopenReason = reason.Trim();
        return Result.Success();
    }

    public Result MarkPaid(DateOnly paidOn, string reference)
    {
        if (Status != PayrollRunStatus.Approved)
        {
            return Error.Rule("payroll.not_approved", "Only an approved payroll can be marked as paid.");
        }

        if (paidOn < PeriodStart)
        {
            return Error.Field("paidOn", "The payment date cannot be before the payroll month.");
        }

        Status = PayrollRunStatus.Paid;
        PaidOn = paidOn;
        PaymentReference = reference.Trim();
        return Result.Success();
    }

    public Result Lock(DateTimeOffset now)
    {
        if (Status != PayrollRunStatus.Paid)
        {
            return Error.Rule("payroll.not_paid", "Only a paid payroll can be locked.");
        }

        Status = PayrollRunStatus.Locked;
        LockedAt = now;
        return Result.Success();
    }
}

public enum PayrollInputKind
{
    /// <summary>One-off earning (arrears, incentive, night allowance).</summary>
    Earning = 0,

    /// <summary>One-off recovery (canteen credit, salary advance, uniform).</summary>
    Deduction,

    /// <summary>Replaces attendance-based loss-of-pay days (Amount = days).</summary>
    LopDaysOverride,

    /// <summary>Replaces the projected monthly TDS for this month.</summary>
    TdsOverride,

    /// <summary>
    /// Accepts wages below the state's minimum wage for the month (Amount = the shortfall accepted up to, Description = the
    /// reason, at least <see cref="MinimumWageExceptionRules.MinimumReasonLength"/> characters). Added only once a second person approves it.
    /// </summary>
    MinimumWageException,
}

/// <summary>What an exception for wages below the minimum wage needs.</summary>
public static class MinimumWageExceptionRules
{
    public const int MinimumReasonLength = 10;
}

public enum PayrollInputSource
{
    Manual = 0,
    Import,

    /// <summary>Posted by another module (for example canteen staff credit).</summary>
    Integration,
}

/// <summary>A variable pay item for one employee in one payroll month.</summary>
public sealed class PayrollInput : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public Guid PayrollRunId { get; set; }
    public Guid EmployeeId { get; set; }
    public PayrollInputKind Kind { get; set; }

    /// <summary>Pay head shown on the payslip (for example CANTEEN); ignored for overrides.</summary>
    public string ComponentCode { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public PayrollInputSource Source { get; set; }

    /// <summary>Idempotency key for integrations (for example the canteen bill id).</summary>
    public string? SourceReference { get; set; }
}
