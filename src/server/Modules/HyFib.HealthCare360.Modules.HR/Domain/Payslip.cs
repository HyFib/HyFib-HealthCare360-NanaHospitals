namespace HyFib.HealthCare360.Modules.HR.Domain;

/// <summary>
/// One employee's pay for a payroll month. Names, designation and the masked account are snapshots, so a payslip
/// reprinted years later shows what was true when it was paid.
/// </summary>
public sealed class Payslip : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public Guid PayrollRunId { get; set; }
    public Guid EmployeeId { get; set; }
    public int Year { get; set; }
    public int Month { get; set; }
    public string EmployeeCode { get; set; } = string.Empty;
    public string EmployeeName { get; set; } = string.Empty;
    public string? DesignationName { get; set; }
    public string? DepartmentName { get; set; }
    public int DaysInMonth { get; set; }
    public decimal PayableDays { get; set; }
    public decimal LopDays { get; set; }
    public int MissingAttendanceDays { get; set; }
    public decimal StandardGross { get; set; }
    public decimal GrossEarnings { get; set; }
    public decimal TotalDeductions { get; set; }
    public decimal NetPay { get; set; }
    public decimal PfWage { get; set; }
    public decimal EmployeePf { get; set; }
    public decimal EmployerPf { get; set; }
    public decimal EsiWage { get; set; }
    public decimal EmployeeEsi { get; set; }
    public decimal EmployerEsi { get; set; }
    public decimal ProfessionalTax { get; set; }
    public decimal Tds { get; set; }
    public SalaryPaymentMode PaymentMode { get; set; }
    public string? BankAccountMasked { get; set; }

    /// <summary>
    /// The salary account the bank file pays, encrypted: the employee's account in force when the payroll was approved
    /// (<see cref="PayrollRun.BankDetailsFixedAt"/>), so a change approved afterwards does not reach a payroll already
    /// approved (maker-checker slice 11). Null before approval, and for a payslip not paid by bank transfer.
    /// </summary>
    [SensitiveData]
    public string? BankAccountCipher { get; set; }

    /// <summary>The IFSC of <see cref="BankAccountCipher"/>, encrypted, fixed with it.</summary>
    [SensitiveData]
    public string? BankIfscCipher { get; set; }

    public List<string> Warnings { get; set; } = [];

    /// <summary>Blocks approval (for example deductions exceed earnings).</summary>
    public bool HasErrors { get; set; }

    /// <summary>
    /// The minimum monthly wage the payslip was compared with when it was processed (the state's, for the employee's category, in
    /// force that month), or null when there was none. What the month's minimum was, whatever the designation or its category
    /// later: a register for the month (the statutory bonus) uses it.
    /// </summary>
    public decimal? MinimumWage { get; set; }

    /// <summary>What the month's wages fall short of the state's minimum wage for the employee's category by (pro-rated by the days paid); 0 when they reach it.</summary>
    public decimal MinimumWageShortfall { get; set; }

    /// <summary>
    /// Held: the wages are below the minimum wage and no second person has approved an exception for the shortfall
    /// (<see cref="PayrollInputKind.MinimumWageException"/>). Blocks approval of the payroll.
    /// </summary>
    public bool MinimumWageHeld { get; set; }

    /// <summary>
    /// The payslip could not be compared with a minimum wage (no designation, no state on the salary structure, or no minimum
    /// set for them), so it is held like one below the minimum until the gap is filled or an exception is approved.
    /// </summary>
    public bool MinimumWageUnchecked { get; set; }

    public List<PayslipLine> Lines { get; set; } = [];
}

/// <summary>An earning or deduction on a payslip.</summary>
public sealed class PayslipLine : Entity
{
    public Guid PayslipId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public SalaryComponentKind Kind { get; set; }

    /// <summary>Full-month contracted amount (before loss of pay).</summary>
    public decimal FullAmount { get; set; }

    public decimal Amount { get; set; }
    public bool IsStatutory { get; set; }
    public int SortOrder { get; set; }
}
