using System.Text;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Domain.Statutory;
using HyFib.HealthCare360.Modules.HR.Features.Payroll;
using HyFib.HealthCare360.Platform.Notifications;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>
/// Monthly payroll (HR-06/07): creates the month's run, computes every payslip from the salary structure in force,
/// attendance-based loss of pay, one-off inputs and statutory deductions, and drives the maker-checker workflow
/// (process → approve → paid → locked). Locking also freezes the month's attendance.
/// </summary>
public sealed class PayrollService(
    HospitalDbContext db,
    ICurrentUser currentUser,
    IFieldProtector protector,
    IAuditLogger audit,
    INotificationService notifications,
    TimeProvider time)
{
    /// <summary>The bank file of a payroll approved before payment details were fixed at approval is refused.</summary>
    public const string BankDetailsNotFixedCode = "payroll.bank_details_not_fixed";

    /// <summary>
    /// The payroll is not approved while a payslip pays below the minimum wage, or cannot be compared with one (no designation,
    /// no state, no minimum set), without an approved exception.
    /// </summary>
    public const string MinimumWageHeldCode = "payroll.below_minimum_wage";

    public async Task<Result<Guid>> CreateRunAsync(CreatePayrollRunRequest request, CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facilityId)
        {
            return Error.Rule("facility.required", "Select a facility first.");
        }

        var today = time.LocalToday();
        if (new DateOnly(request.Year, request.Month, 1) > new DateOnly(today.Year, today.Month, 1))
        {
            return Error.Rule("payroll.future_month", "Payroll cannot be created for a future month.");
        }

        if (await db.Set<PayrollRun>().AnyAsync(r => r.Year == request.Year && r.Month == request.Month, ct))
        {
            return Error.Conflict("payroll.exists", "A payroll for this month already exists.");
        }

        var run = new PayrollRun
        {
            FacilityId = facilityId,
            Year = request.Year,
            Month = request.Month,
            Status = PayrollRunStatus.Draft,
            Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
        };
        db.Add(run);
        await db.SaveChangesAsync(ct);
        return run.Id;
    }

    public async Task<Result<PayrollProcessResult>> ProcessAsync(Guid runId, CancellationToken ct)
    {
        var run = await db.Set<PayrollRun>().FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null)
        {
            return Error.NotFound(nameof(PayrollRun), runId);
        }

        if (!run.IsEditable)
        {
            return Error.Rule("payroll.not_editable", "An approved or paid payroll cannot be processed again. Reopen it first.");
        }

        var context = await LoadContextAsync(run, ct);
        var messages = new List<string>();
        var processed = new List<Payslip>();
        var skipped = 0;
        var outcomes = new List<(Employee Employee, PayslipOutcome Outcome)>();

        foreach (var employee in context.Employees)
        {
            var structure = context.Structures.GetValueOrDefault(employee.Id);
            if (structure is null)
            {
                messages.Add($"{employee.EmployeeCode} {employee.FullName}: no salary structure in force this month — not paid.");
                skipped++;
                continue;
            }

            var payslip = context.Existing.GetValueOrDefault(employee.Id);
            if (payslip is null)
            {
                payslip = new Payslip { FacilityId = run.FacilityId, PayrollRunId = run.Id, EmployeeId = employee.Id, Year = run.Year, Month = run.Month };
                db.Add(payslip);
            }

            outcomes.Add((employee, Compute(run, employee, structure, context, payslip)));
            processed.Add(payslip);
        }

        messages.AddRange(MinimumWageMessages(run, outcomes.Select(o => o.Outcome).ToList()));
        messages.AddRange(DisabilityMessages(run, outcomes, context));

        foreach (var stale in context.Existing.Values.Where(p => !processed.Contains(p)))
        {
            db.Remove(stale);
        }

        var withErrors = processed.Count(p => p.HasErrors);
        run.KeepRates(StatutoryRateSet.InForce(context.Rates, run.Year, run.Month));
        var result = run.MarkProcessed(currentUser.UserId, time.GetUtcNow(), processed.Count, processed.Sum(p => p.GrossEarnings),
            processed.Sum(p => p.TotalDeductions), processed.Sum(p => p.NetPay));
        if (result.IsFailure)
        {
            return result.Error!;
        }

        await db.SaveChangesAsync(ct);
        return new PayrollProcessResult(processed.Count, skipped, withErrors, messages);
    }

    public async Task<Result> ApproveAsync(Guid runId, CancellationToken ct)
    {
        var run = await db.Set<PayrollRun>().FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null)
        {
            return Error.NotFound(nameof(PayrollRun), runId);
        }

        if (currentUser.UserId is not { } userId)
        {
            return Error.Forbidden("auth.required", "Sign in first.");
        }

        // Checked before the payslips: a month sent back to draft (a minimum wage changed after it was processed) is judged on
        // payslips worked out again, never on the holds of its last processing.
        if (run.Status == PayrollRunStatus.Draft)
        {
            return Error.Rule("payroll.not_processed",
                "Process the payroll first: it is in draft, or was sent back to draft because something it was worked out with changed (a minimum wage, the PF and ESI rates, or an employee's disability).");
        }

        var errors = await db.Set<Payslip>().CountAsync(p => p.PayrollRunId == runId && p.HasErrors, ct);
        if (errors > 0)
        {
            return Error.Rule("payroll.has_errors", $"{errors} payslip(s) have errors. Correct the inputs and process again before approving.");
        }

        // Wages below the state's minimum wage are held until a second person approves an exception, with a reason.
        var held = await db.Set<Payslip>().AsNoTracking().Where(p => p.PayrollRunId == runId && p.MinimumWageHeld)
            .OrderBy(p => p.EmployeeCode).Select(p => new { p.EmployeeCode, p.EmployeeName, p.MinimumWageShortfall, p.MinimumWageUnchecked }).ToListAsync(ct);
        if (held.Count > 0)
        {
            var named = string.Join("; ", held.Take(5).Select(h => h.MinimumWageUnchecked
                    ? $"{h.EmployeeCode} {h.EmployeeName} has no minimum wage to be compared with"
                    : $"{h.EmployeeCode} {h.EmployeeName} ₹{Money.FormatInr(h.MinimumWageShortfall)} short"))
                        + (held.Count > 5 ? $"; and {held.Count - 5} more" : string.Empty);
            return Error.Rule(MinimumWageHeldCode,
                $"{held.Count} payslip(s) pay below the minimum wage, or cannot be compared with one, and are held: {named}. Raise the pay, set the missing designation, state or minimum wage (HR → Payroll → Minimum wages), or add a minimum-wage exception with a reason for a second person to approve, then process again.");
        }

        var result = run.Approve(userId, time.GetUtcNow());
        if (result.IsFailure)
        {
            return result;
        }

        // The payment details in force now are the ones this payroll pays (maker-checker slice 11): a change approved after
        // this does not reach its bank file. A change still waiting is not in force, so the details it replaces are fixed.
        var payslips = await db.Set<Payslip>().Where(p => p.PayrollRunId == runId).ToListAsync(ct);
        var employeeIds = payslips.Select(p => p.EmployeeId).ToList();
        var details = await db.Set<Employee>().AsNoTracking().Where(e => employeeIds.Contains(e.Id))
            .Select(e => new { e.Id, e.PaymentMode, e.BankAccountMasked, e.BankAccountCipher, e.BankIfscCipher })
            .ToDictionaryAsync(e => e.Id, ct);
        foreach (var payslip in payslips)
        {
            var employee = details[payslip.EmployeeId];
            var byBank = employee.PaymentMode == SalaryPaymentMode.BankTransfer;
            payslip.PaymentMode = employee.PaymentMode;
            payslip.BankAccountMasked = byBank ? employee.BankAccountMasked : null;
            payslip.BankAccountCipher = byBank ? employee.BankAccountCipher : null;
            payslip.BankIfscCipher = byBank ? employee.BankIfscCipher : null;
        }

        await db.SaveChangesAsync(ct);
        return result;
    }

    public Task<Result> ReopenAsync(Guid runId, string reason, CancellationToken ct) =>
        ChangeAsync(runId, run => run.Reopen(reason), ct);

    public async Task<Result> MarkPaidAsync(Guid runId, MarkPayrollPaidRequest request, CancellationToken ct)
    {
        var result = await ChangeAsync(runId, run => run.MarkPaid(request.PaidOn, request.Reference), ct);
        if (result.IsFailure)
        {
            return result;
        }

        var run = await db.Set<PayrollRun>().AsNoTracking().FirstAsync(r => r.Id == runId, ct);
        var userIds = await (
                from p in db.Set<Payslip>()
                join e in db.Set<Employee>() on p.EmployeeId equals e.Id
                where p.PayrollRunId == runId && e.UserId != null
                select e.UserId!.Value)
            .ToListAsync(ct);
        var period = new DateOnly(run.Year, run.Month, 1).ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
        await notifications.NotifyUsersAsync(userIds, $"Salary for {period} credited", "Your payslip is available under My HR → Payslips.",
            "/hr/me/payslips", "hr", "info", ct);
        return Result.Success();
    }

    public async Task<Result> LockAsync(Guid runId, CancellationToken ct)
    {
        var run = await db.Set<PayrollRun>().FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null)
        {
            return Error.NotFound(nameof(PayrollRun), runId);
        }

        var result = run.Lock(time.GetUtcNow());
        if (result.IsFailure)
        {
            return result;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        var (start, end) = (run.PeriodStart, run.PeriodEnd);
        await db.Set<AttendanceDay>()
            .Where(a => a.FacilityId == run.FacilityId && a.Date >= start && a.Date <= end)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.IsLocked, true), ct);
        await transaction.CommitAsync(ct);
        return Result.Success();
    }

    public async Task<Result> DeleteAsync(Guid runId, CancellationToken ct)
    {
        var run = await db.Set<PayrollRun>().FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null)
        {
            return Error.NotFound(nameof(PayrollRun), runId);
        }

        if (!run.IsEditable)
        {
            return Error.Rule("payroll.not_editable", "Only draft or processed payrolls can be deleted.");
        }

        db.RemoveRange(await db.Set<Payslip>().Where(p => p.PayrollRunId == runId).ToListAsync(ct));
        db.RemoveRange(await db.Set<PayrollInput>().Where(i => i.PayrollRunId == runId).ToListAsync(ct));
        db.Remove(run);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    /// <summary>
    /// Builds the salary bulk-transfer CSV. It holds decrypted account numbers, so it is produced only for approved
    /// runs, never stored, and every export is written to the audit trail (PRV-04).
    /// </summary>
    public async Task<Result<(string FileName, byte[] Content)>> BankTransferFileAsync(Guid runId, CancellationToken ct)
    {
        var run = await db.Set<PayrollRun>().AsNoTracking().FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null)
        {
            return Error.NotFound(nameof(PayrollRun), runId);
        }

        if (run.Status is PayrollRunStatus.Draft or PayrollRunStatus.Processed)
        {
            return Error.Rule("payroll.not_approved", "The bank file can be generated only after the payroll is approved.");
        }

        // The accounts are the ones in force when the payroll was approved, fixed on its payslips then, never the employees'
        // accounts as they are now (maker-checker slice 11).
        if (run.BankDetailsFixedAt is null)
        {
            return Error.Rule(BankDetailsNotFixedCode,
                "This payroll was approved before the payment details were fixed at approval, so its bank file would read today's accounts. Reopen it and approve it again.");
        }

        var payees = await db.Set<Payslip>().AsNoTracking()
            .Where(p => p.PayrollRunId == runId && p.NetPay > 0 && p.PaymentMode == SalaryPaymentMode.BankTransfer && p.BankAccountCipher != null && p.BankIfscCipher != null)
            .OrderBy(p => p.EmployeeCode)
            .Select(p => new { p.EmployeeCode, p.EmployeeName, p.NetPay, p.BankAccountCipher, p.BankIfscCipher })
            .ToListAsync(ct);

        var narration = BankTransferFile.Narration(run.Year, run.Month);
        var rows = payees.Select(p => new BankTransferRow(p.EmployeeCode, p.EmployeeName, protector.Unprotect(p.BankAccountCipher) ?? string.Empty,
            protector.Unprotect(p.BankIfscCipher) ?? string.Empty, p.NetPay, narration)).ToList();
        var csv = BankTransferFile.BuildCsv(rows);

        await audit.WriteAsync(new AuditEntry(AuditCategories.Security, "payroll.bank_file_exported",
            $"Salary bank file for {run.Month:00}/{run.Year} exported: {rows.Count} payee(s), ₹{Money.FormatInr(rows.Sum(r => r.Amount))}")
        {
            EntityType = nameof(PayrollRun),
            EntityId = run.Id.ToString(),
            Severity = AuditSeverity.Warning,
        }, ct);

        return ($"salary-transfer-{run.Year}-{run.Month:00}.csv", Encoding.UTF8.GetBytes(csv));
    }

    private sealed record PayrollContext(
        IReadOnlyList<Employee> Employees,
        IReadOnlyDictionary<Guid, EmployeeSalaryStructure> Structures,
        IReadOnlyDictionary<Guid, SalaryComponent> Components,
        IReadOnlyDictionary<string, ProfessionalTaxSchedule> ProfessionalTax,
        ILookup<Guid, AttendanceLopDay> Attendance,
        ILookup<Guid, PayrollInput> Inputs,
        IReadOnlyDictionary<Guid, decimal> EarlierHalfYearGross,
        IReadOnlyDictionary<Guid, Payslip> Existing,
        IReadOnlyDictionary<Guid, string> Departments,
        IReadOnlyDictionary<Guid, string> Designations,
        PayrollTaxContext Tax,
        IReadOnlyList<StatutoryRateSet> Rates,
        IReadOnlyList<MinimumWageSetting> MinimumWageSettings,
        IReadOnlyDictionary<Guid, StaffCategory> DesignationCategories)
    {
        /// <summary>
        /// What the employee's payslip is compared with for the run's month: the minimum of the state on the salary structure
        /// (its professional-tax state, as the module keeps state rules) and the designation's category, or why there is none
        /// (a trainee on a stipend, no designation or a deleted one, no state, no minimum set).
        /// </summary>
        public MinimumWageCheck MinimumWageOf(PayrollRun run, Employee employee, EmployeeSalaryStructure structure)
        {
            StaffCategory? category = employee.DesignationId is { } designationId && DesignationCategories.TryGetValue(designationId, out var found) ? found : null;
            return Domain.Statutory.MinimumWages.Check(MinimumWageSettings, employee.EmploymentType, category, structure.ProfessionalTaxState, run.Year, run.Month);
        }
    }

    /// <summary>How a payslip was compared with the minimum wage, and what the disability certificate did to its ESI ceiling.</summary>
    private sealed record PayslipOutcome(MinimumWageCheck Check, bool Held, bool DisabilityLapsed);

    private async Task<PayrollContext> LoadContextAsync(PayrollRun run, CancellationToken ct)
    {
        var (start, end) = (run.PeriodStart, run.PeriodEnd);
        var employees = await db.Set<Employee>().AsNoTracking()
            .Where(e => e.FacilityId == run.FacilityId && e.JoiningDate <= end && (e.LeavingDate == null || e.LeavingDate >= start))
            .OrderBy(e => e.EmployeeCode)
            .ToListAsync(ct);
        var ids = employees.Select(e => e.Id).ToList();

        var structures = (await db.Set<EmployeeSalaryStructure>().AsNoTracking().Include(s => s.Lines)
                .Where(s => ids.Contains(s.EmployeeId) && s.EffectiveFrom <= end && (s.EffectiveTo == null || s.EffectiveTo >= start))
                .ToListAsync(ct))
            .GroupBy(s => s.EmployeeId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(s => s.EffectiveFrom).First());

        var components = await db.Set<SalaryComponent>().AsNoTracking().ToDictionaryAsync(c => c.Id, ct);
        var professionalTax = (await db.Set<ProfessionalTaxSlab>().AsNoTracking().ToListAsync(ct))
            .GroupBy(s => s.StateCode)
            .ToDictionary(g => g.Key, g => ProfessionalTaxSchedule.From(g.ToList())!, StringComparer.OrdinalIgnoreCase);

        var attendance = await db.Set<AttendanceDay>().AsNoTracking()
            .Where(a => ids.Contains(a.EmployeeId) && a.Date >= start && a.Date <= end)
            .Select(a => new { a.EmployeeId, Day = new AttendanceLopDay(a.Date, a.AbsentDays, a.UnpaidLeaveDays) })
            .ToListAsync(ct);

        // Attendance-exempt staff are not computed daily, so their unpaid (LOP) leave comes straight from approved requests.
        var exemptIds = employees.Where(e => e.IsAttendanceExempt).Select(e => e.Id).ToList();
        var unpaidTypes = await db.Set<LeaveType>().AsNoTracking().Where(t => !t.IsPaid).Select(t => t.Id).ToListAsync(ct);
        var exemptLeave = await db.Set<LeaveRequest>().AsNoTracking()
            .Where(l => exemptIds.Contains(l.EmployeeId) && unpaidTypes.Contains(l.LeaveTypeId) && l.Status == ApprovalStatus.Approved
                        && l.FromDate <= end && l.ToDate >= start)
            .ToListAsync(ct);
        var exemptDays = exemptLeave.SelectMany(l => Enumerable.Range(0, l.ToDate.DayNumber - l.FromDate.DayNumber + 1)
                .Select(offset => l.FromDate.AddDays(offset))
                .Where(date => date >= start && date <= end)
                .Select(date => new { l.EmployeeId, Day = new AttendanceLopDay(date, 0, l.PortionOn(date)) }));

        var inputs = await db.Set<PayrollInput>().AsNoTracking().Where(i => i.PayrollRunId == run.Id).OrderBy(i => i.CreatedAt).ToListAsync(ct);

        var halfYear = ProfessionalTaxCalculator.HalfYearMonths(run.Year, run.Month);
        var firstKey = (halfYear[0].Year * 100) + halfYear[0].Month;
        var currentKey = (run.Year * 100) + run.Month;
        var earlier = await db.Set<Payslip>().AsNoTracking()
            .Where(p => ids.Contains(p.EmployeeId) && (p.Year * 100) + p.Month >= firstKey && (p.Year * 100) + p.Month < currentKey)
            .GroupBy(p => p.EmployeeId)
            .Select(g => new { EmployeeId = g.Key, Gross = g.Sum(p => p.GrossEarnings) })
            .ToDictionaryAsync(g => g.EmployeeId, g => g.Gross, ct);

        var existing = await db.Set<Payslip>().Include(p => p.Lines).Where(p => p.PayrollRunId == run.Id).ToDictionaryAsync(p => p.EmployeeId, ct);
        var departments = await db.Set<Department>().AsNoTracking().ToDictionaryAsync(d => d.Id, d => d.Name, ct);
        var designations = await db.Set<Designation>().AsNoTracking().ToDictionaryAsync(d => d.Id, d => d.Name, ct);
        var tax = await PayrollTaxContext.LoadAsync(db, run, ids, ct);
        var rates = (await db.Set<StatutoryRateSetting>().AsNoTracking().ToListAsync(ct)).Select(r => r.ToSet()).ToList();
        var minimumWageSettings = await db.Set<MinimumWageSetting>().AsNoTracking().ToListAsync(ct);
        var categories = await db.Set<Designation>().AsNoTracking().ToDictionaryAsync(d => d.Id, d => d.Category, ct);

        return new PayrollContext(
            employees,
            structures,
            components,
            professionalTax,
            attendance.Concat(exemptDays).ToLookup(a => a.EmployeeId, a => a.Day),
            inputs.ToLookup(i => i.EmployeeId),
            earlier,
            existing,
            departments,
            designations,
            tax,
            rates,
            minimumWageSettings,
            categories);
    }

    private static PayslipOutcome Compute(PayrollRun run, Employee employee, EmployeeSalaryStructure structure, PayrollContext context, Payslip payslip)
    {
        var inputs = context.Inputs[employee.Id].ToList();
        var lopOverride = inputs.LastOrDefault(i => i.Kind == PayrollInputKind.LopDaysOverride)?.Amount;
        var tdsOverride = inputs.LastOrDefault(i => i.Kind == PayrollInputKind.TdsOverride)?.Amount;
        var lop = LopCalculator.Compute(run.Year, run.Month, employee.JoiningDate, employee.LeavingDate, employee.IsAttendanceExempt,
            context.Attendance[employee.Id].ToList(), lopOverride);

        var lines = structure.Lines
            .Where(l => context.Components.ContainsKey(l.SalaryComponentId))
            .Select(l =>
            {
                var component = context.Components[l.SalaryComponentId];
                return new SalaryLineInput(component.Code, component.Name, component.Kind, component.CalculationType, l.Value, component.SortOrder, component.WageTreatment);
            })
            .ToList();
        var adjustments = inputs
            .Where(i => i.Kind is PayrollInputKind.Earning or PayrollInputKind.Deduction)
            .Select(i => new PayrollAdjustmentInput(i.ComponentCode, i.Description, i.Kind == PayrollInputKind.Earning ? SalaryComponentKind.Earning : SalaryComponentKind.Deduction, i.Amount,
                context.Components.Values.FirstOrDefault(c => c.Code == i.ComponentCode)?.WageTreatment ?? WageTreatment.Wages))
            .ToList();

        var schedule = structure.ProfessionalTaxState is { } state ? context.ProfessionalTax.GetValueOrDefault(state) : null;
        decimal? earlierHalfYear = schedule?.Frequency == ProfessionalTaxFrequency.HalfYearly && context.EarlierHalfYearGross.TryGetValue(employee.Id, out var earlier)
            ? earlier
            : null;

        var minimum = context.MinimumWageOf(run, employee, structure);
        var disability = DisabilityEvidence.AppliesTo(employee.HasDisability, employee.DisabilityValidUntil, run.Year, run.Month);
        var calculation = new PayrollCalculationInput(
            run.Year, run.Month, lop.DaysInMonth, lop.PayableDays, lines, adjustments,
            new StatutoryProfile(structure.PfApplicable, structure.PfOnActualBasic, structure.EsiApplicable, schedule,
                context.Tax.EsiCoveredInPeriod.Contains(employee.Id), disability),
            structure.MonthlyTds, tdsOverride, earlierHalfYear, StatutoryRateSet.InForce(context.Rates, run.Year, run.Month), minimum.Wage);
        var result = PayrollCalculator.Calculate(calculation);
        var warnings = new List<string>();

        // TDS is computed from the year's salary and the employee's declaration (s.192), unless typed in for this month.
        if (tdsOverride is null)
        {
            var monthlyTds = context.Tax.MonthlyTds(run, employee, structure, schedule, result, warnings);
            result = PayrollCalculator.Calculate(calculation with { MonthlyTds = monthlyTds });
        }

        warnings.InsertRange(0, result.Warnings);

        // Wages below the minimum wage are held, unless a second person approved an exception that covers the shortfall. So is a
        // payslip that cannot be compared with a minimum at all (no designation, no state, no minimum set): an exception, with
        // its reason, releases it.
        var exceptions = inputs.Where(i => i.Kind == PayrollInputKind.MinimumWageException).Select(i => i.Amount).ToList();
        var held = MinimumWages.Hold(minimum, result.MinimumWageShortfall, exceptions);
        if (minimum.CannotBeChecked)
        {
            warnings.Add(held
                ? $"Cannot be compared with a minimum wage ({Why(minimum, run)}): held until it is set or a second person approves an exception, with a reason."
                : $"Cannot be compared with a minimum wage ({Why(minimum, run)}): an exception was approved.");
        }
        else if (minimum.Standing == MinimumWageStanding.Stipend)
        {
            warnings.Add("Trainee paid a stipend, not wages (Apprentices Act 1961): not compared with a minimum wage.");
        }

        if (result.MinimumWageShortfall > 0m)
        {
            var accepted = exceptions.DefaultIfEmpty(0m).Max();
            var words = $"Wages ₹{Money.FormatInr(result.WagesForMinimum)} are ₹{Money.FormatInr(result.MinimumWageShortfall)} below the minimum wage of ₹{Money.FormatInr(minimum.Wage ?? 0m)} for {minimum.Category} staff in {minimum.StateCode}"
                        + (lop.PayableDays < lop.DaysInMonth ? $" (pro-rated for {lop.PayableDays:0.##} payable days)" : string.Empty);
            warnings.Add(held
                ? $"{words}: held until a second person approves an exception, with a reason."
                : $"{words}: an exception of up to ₹{Money.FormatInr(accepted)} was approved.");
        }

        if (lop.MissingAttendanceDays > 0)
        {
            warnings.Add($"{lop.MissingAttendanceDays} day(s) without computed attendance were treated as absent.");
        }

        if (employee.PaymentMode == SalaryPaymentMode.BankTransfer && employee.BankAccountCipher is null)
        {
            warnings.Add("Paid by bank transfer but no bank account is on record.");
        }

        var lapsed = DisabilityEvidence.Lapsed(employee.HasDisability, employee.DisabilityValidUntil, run.Year, run.Month);
        if (lapsed)
        {
            warnings.Add($"The disability certificate was valid until {employee.DisabilityValidUntil:dd MMM yyyy}: the ordinary ESI ceiling applies from {new DateOnly(run.Year, run.Month, 1):MMM yyyy}. Add the renewed certificate to the employee record.");
        }

        payslip.EmployeeCode = employee.EmployeeCode;
        payslip.EmployeeName = employee.FullName;
        payslip.DesignationName = employee.DesignationId is { } designationId ? context.Designations.GetValueOrDefault(designationId) : null;
        payslip.DepartmentName = employee.DepartmentId is { } departmentId ? context.Departments.GetValueOrDefault(departmentId) : null;
        payslip.DaysInMonth = lop.DaysInMonth;
        payslip.PayableDays = lop.PayableDays;
        payslip.LopDays = lop.LopDays;
        payslip.MissingAttendanceDays = lop.MissingAttendanceDays;
        payslip.StandardGross = result.StandardGross;
        payslip.GrossEarnings = result.GrossEarnings;
        payslip.TotalDeductions = result.TotalDeductions;
        payslip.NetPay = result.NetPay;
        payslip.PfWage = result.PfWage;
        payslip.EmployeePf = result.EmployeePf;
        payslip.EmployerPf = result.EmployerPf;
        payslip.EsiWage = result.EsiWage;
        payslip.EmployeeEsi = result.EmployeeEsi;
        payslip.EmployerEsi = result.EmployerEsi;
        payslip.ProfessionalTax = result.ProfessionalTax;
        payslip.Tds = result.Tds;
        payslip.PaymentMode = employee.PaymentMode;
        payslip.BankAccountMasked = employee.BankAccountMasked;
        payslip.Warnings = warnings;
        payslip.HasErrors = result.HasErrors;
        payslip.MinimumWageShortfall = result.MinimumWageShortfall;
        payslip.MinimumWage = minimum.Wage;
        payslip.MinimumWageHeld = held;
        payslip.MinimumWageUnchecked = minimum.CannotBeChecked;
        payslip.Lines.Clear();
        payslip.Lines.AddRange(result.Lines.Select(l => new PayslipLine
        {
            PayslipId = payslip.Id,
            Code = l.Code,
            Name = l.Name,
            Kind = l.Kind,
            FullAmount = l.FullAmount,
            Amount = l.Amount,
            IsStatutory = l.IsStatutory,
            SortOrder = l.SortOrder,
        }));
        return new PayslipOutcome(minimum, held, lapsed);
    }

    /// <summary>Why a payslip cannot be compared with a minimum wage, for its warning and the processing messages.</summary>
    private static string Why(MinimumWageCheck check, PayrollRun run) => check.Standing switch
    {
        MinimumWageStanding.NoCategory => "the employee has no designation, or it was deleted, so there is no minimum-wage category",
        MinimumWageStanding.NoState => "the salary structure has no state (its professional-tax state), so there is no state minimum",
        _ => $"no minimum wage is set for {check.StateCode} {check.Category} staff from {new DateOnly(run.Year, run.Month, 1):MMM yyyy}",
    };

    /// <summary>The processing messages about the minimum wage: who is held and why, and who is not compared at all.</summary>
    private static IEnumerable<string> MinimumWageMessages(PayrollRun run, IReadOnlyList<PayslipOutcome> outcomes)
    {
        const string where = "HR → Payroll → Minimum wages";
        var month = new DateOnly(run.Year, run.Month, 1).ToString("MMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
        var noCategory = outcomes.Count(o => o.Check.Standing == MinimumWageStanding.NoCategory && o.Held);
        if (noCategory > 0)
        {
            yield return $"{noCategory} employee(s) have no minimum-wage category: their payslips are held until one is set or an exception is approved. Give them a designation in HR → Employees.";
        }

        var noState = outcomes.Count(o => o.Check.Standing == MinimumWageStanding.NoState && o.Held);
        if (noState > 0)
        {
            yield return $"{noState} employee(s) have no state on their salary structure: their payslips are held until one is set or an exception is approved. Choose the professional-tax state in the structure.";
        }

        foreach (var group in outcomes.Where(o => o.Check.Standing == MinimumWageStanding.NoMinimum && o.Held)
                     .GroupBy(o => (o.Check.StateCode, o.Check.Category)).OrderBy(g => g.Key.StateCode).ThenBy(g => g.Key.Category))
        {
            yield return $"No minimum wage is set for {group.Key.StateCode} {group.Key.Category} staff from {month}: {group.Count()} employee(s)' payslips are held until one is set ({where}) or an exception is approved.";
        }

        var shortBy = outcomes.Count(o => o.Check.Standing == MinimumWageStanding.Compared && o.Held);
        if (shortBy > 0)
        {
            yield return $"{shortBy} payslip(s) pay below the minimum wage and are held until the pay is raised or an exception is approved.";
        }

        var stipend = outcomes.Count(o => o.Check.Standing == MinimumWageStanding.Stipend);
        if (stipend > 0)
        {
            yield return $"{stipend} trainee(s) are paid a stipend, not wages (Apprentices Act 1961): they are not compared with a minimum wage.";
        }
    }

    private static IEnumerable<string> DisabilityMessages(PayrollRun run, IReadOnlyList<(Employee Employee, PayslipOutcome Outcome)> outcomes, PayrollContext context)
    {
        var lapsed = outcomes.Count(o => o.Outcome.DisabilityLapsed);
        if (lapsed > 0)
        {
            var ordinary = StatutoryRateSet.InForce(context.Rates, run.Year, run.Month).EsiWageCeiling;
            yield return $"{lapsed} employee(s) have a disability certificate that was valid until before {new DateOnly(run.Year, run.Month, 1):MMM yyyy}: the ordinary ESI ceiling of ₹{Money.FormatInr(ordinary)} applies to them. Add the renewed certificate.";
        }
    }

    private async Task<Result> ChangeAsync(Guid runId, Func<PayrollRun, Result> change, CancellationToken ct)
    {
        var run = await db.Set<PayrollRun>().FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null)
        {
            return Error.NotFound(nameof(PayrollRun), runId);
        }

        var result = change(run);
        if (result.IsSuccess)
        {
            await db.SaveChangesAsync(ct);
        }

        return result;
    }
}
