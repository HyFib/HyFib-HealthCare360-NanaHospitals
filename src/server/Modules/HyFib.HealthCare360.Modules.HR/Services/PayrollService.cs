using System.Text;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Domain.Statutory;
using HyFib.HealthCare360.Modules.HR.Features.Payroll;
using HyFib.HealthCare360.Platform.Notifications;
using Microsoft.EntityFrameworkCore.Storage;
using ApprovalPayload = HyFib.HealthCare360.Platform.Approvals.ApprovalPayload;
using ApprovalRequest = HyFib.HealthCare360.Platform.Approvals.ApprovalRequest;
using PlatformApprovalStatus = HyFib.HealthCare360.Platform.Approvals.ApprovalStatus;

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

    /// <summary>A payroll holding inputs another module posted (canteen credit, leave encashment) is not deleted: they are not posted again.</summary>
    public const string PostedInputsCode = "payroll.has_posted_inputs";

    /// <summary>The payroll is not approved while someone paid by bank transfer has no bank account in force: the bank file would leave them out.</summary>
    public const string NoBankAccountCode = "payroll.no_bank_account";

    /// <summary>
    /// Refused, and the month sent back to draft: its payslips, worked out again at approval from what is in force then, differ
    /// from the ones processed.
    /// </summary>
    public const string StaleCode = "payroll.stale";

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
        // The month's lock first: an input saved while the payslips are worked out would be missed (PayrollRunLocks).
        await using var transaction = await BeginAsync(ct);
        await PayrollRunLocks.LockAsync(db, runId, ct);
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
            var structures = context.Structures.GetValueOrDefault(employee.Id);
            if (structures is not { Count: > 0 })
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

            outcomes.Add((employee, Compute(run, employee, structures, context, payslip)));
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
        await CommitAsync(transaction, ct);
        return new PayrollProcessResult(processed.Count, skipped, withErrors, messages);
    }

    public async Task<Result> ApproveAsync(Guid runId, CancellationToken ct)
    {
        // The month's lock first: an input saved meanwhile either reaches the month before this reads it (and sends it back to
        // draft) or waits until it is approved (and is refused).
        await using var transaction = await BeginAsync(ct);
        await PayrollRunLocks.LockAsync(db, runId, ct);
        var run = await db.Set<PayrollRun>().FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null)
        {
            return Error.NotFound(nameof(PayrollRun), runId);
        }

        if (currentUser.UserId is not { } userId)
        {
            return Error.Forbidden("auth.required", "Sign in first.");
        }

        // Checked before the payslips: a month sent back to draft (an input added or taken off, or a minimum wage changed, after
        // it was processed) is judged on payslips worked out again, never on those of its last processing.
        if (run.Status == PayrollRunStatus.Draft)
        {
            return Error.Rule("payroll.not_processed",
                "Process the payroll first: it is in draft, or was sent back to draft because something it was worked out with changed (an input added or taken off, attendance or leave, a salary structure, a minimum wage, the PF and ESI rates, or an employee's disability).");
        }

        if (run.Status != PayrollRunStatus.Processed)
        {
            return Error.Rule("payroll.not_processed", "Only a processed payroll can be approved.");
        }

        // What is approved is what is paid: the payslips are worked out again, under the month's lock, from what is in force now.
        // A change that did not send the month back (one saved while it was being processed, or one nothing sends it back for: a
        // professional-tax slab, a pay head) would otherwise be paid on payslips worked out without it. The month goes back to
        // draft, so it is processed again with the change before it is approved.
        var changed = await ChangedSinceProcessingAsync(run, ct);
        if (changed.Count > 0)
        {
            run.NeedsReprocessing();
            await db.SaveChangesAsync(ct);
            await CommitAsync(transaction, ct);
            return Error.Rule(StaleCode,
                $"The payslips worked out again now differ from the ones processed, so the payroll has gone back to draft: {string.Join("; ", changed.Take(5))}"
                + (changed.Count > 5 ? $"; and {changed.Count - 5} more" : string.Empty)
                + ". Something they were worked out with changed after the payroll was processed. Process it again, then approve it.");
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

        // Maker-checker: nobody who made the month approves it, whoever processed it last.
        if (await MakerAsync(run, userId, ct) is { } made)
        {
            return Error.Forbidden("payroll.maker_checker", made);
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

        // Someone paid by bank transfer with no account in force would be left out of the bank file and never paid.
        var unpaid = payslips.Where(Unpayable).OrderBy(p => p.EmployeeCode).ToList();
        if (unpaid.Count > 0)
        {
            return Error.Rule(NoBankAccountCode,
                $"{unpaid.Count} payslip(s) are paid by bank transfer with no bank account in force: {Named(unpaid)}. Approve the account waiting for approval, or change how they are paid, then process again.");
        }

        await db.SaveChangesAsync(ct);
        await CommitAsync(transaction, ct);
        return result;
    }

    public Task<Result> ReopenAsync(Guid runId, string reason, bool bankFileRecalled, CancellationToken ct) =>
        ChangeAsync(runId, run => run.Reopen(reason, bankFileRecalled), ct);

    public async Task<Result> MarkPaidAsync(Guid runId, MarkPayrollPaidRequest request, CancellationToken ct)
    {
        var result = await ChangeAsync(runId, run => run.MarkPaid(request.PaidOn, request.Reference), ct);
        if (result.IsFailure)
        {
            return result;
        }

        // Told only who was paid: nothing is credited for a payslip with no net pay, nor for a bank transfer with no account
        // fixed at approval, which the bank file leaves out.
        var run = await db.Set<PayrollRun>().AsNoTracking().FirstAsync(r => r.Id == runId, ct);
        var userIds = await (
                from p in db.Set<Payslip>()
                join e in db.Set<Employee>() on p.EmployeeId equals e.Id
                where p.PayrollRunId == runId && e.UserId != null && p.NetPay > 0
                      && (p.PaymentMode != SalaryPaymentMode.BankTransfer || (p.BankAccountCipher != null && p.BankIfscCipher != null))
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
        await using var transaction = await BeginAsync(ct);
        await PayrollRunLocks.LockAsync(db, runId, ct);
        var run = await db.Set<PayrollRun>().FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null)
        {
            return Error.NotFound(nameof(PayrollRun), runId);
        }

        if (!run.IsEditable)
        {
            return Error.Rule("payroll.not_editable", "Only draft or processed payrolls can be deleted.");
        }

        // What another module posted (the canteen's staff credit, an approved leave encashment) is not posted again: the canteen
        // has marked it recovered, the leave balance is debited. Deleting the month would lose it for good.
        var posted = await db.Set<PayrollInput>().Where(i => i.PayrollRunId == runId && i.Source == PayrollInputSource.Integration)
            .Select(i => i.ComponentCode).ToListAsync(ct);
        if (posted.Count > 0)
        {
            return Error.Rule(PostedInputsCode,
                $"This payroll holds {posted.Count} item(s) another module posted ({string.Join(", ", posted.Distinct().Order(StringComparer.Ordinal))}): they would be lost with it and are not posted again, so it cannot be deleted. Process it again instead.");
        }

        db.RemoveRange(await db.Set<Payslip>().Where(p => p.PayrollRunId == runId).ToListAsync(ct));
        db.RemoveRange(await db.Set<PayrollInput>().Where(i => i.PayrollRunId == runId).ToListAsync(ct));
        db.Remove(run);
        await db.SaveChangesAsync(ct);
        await CommitAsync(transaction, ct);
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

        await PayrollBankFiles.RecordExportAsync(db, run.Id, time.GetUtcNow(), ct);
        await audit.WriteAsync(new AuditEntry(AuditCategories.Security, "payroll.bank_file_exported",
            $"Salary bank file for {run.Month:00}/{run.Year} exported: {rows.Count} payee(s), ₹{Money.FormatInr(rows.Sum(r => r.Amount))}")
        {
            EntityType = nameof(PayrollRun),
            EntityId = run.Id.ToString(),
            Severity = AuditSeverity.Warning,
        }, ct);

        return ($"salary-transfer-{run.Year}-{run.Month:00}.csv", Encoding.UTF8.GetBytes(csv));
    }

    /// <param name="Structures">Each employee's salary structures in force during the month, oldest first: the last is the one in
    /// force at the month's end.</param>
    private sealed record PayrollContext(
        IReadOnlyList<Employee> Employees,
        IReadOnlyDictionary<Guid, IReadOnlyList<EmployeeSalaryStructure>> Structures,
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
            .ToDictionary(g => g.Key, g => (IReadOnlyList<EmployeeSalaryStructure>)[.. g.OrderBy(s => s.EffectiveFrom)]);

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

    /// <param name="structures">The employee's salary structures in force during the month, oldest first; the last is the one in
    /// force at its end, whose statutory settings (PF, ESI, the professional-tax state) and deductions the payslip follows.</param>
    private static PayslipOutcome Compute(PayrollRun run, Employee employee, IReadOnlyList<EmployeeSalaryStructure> structures, PayrollContext context, Payslip payslip)
    {
        var structure = structures[^1];
        var inputs = context.Inputs[employee.Id].ToList();
        var lopOverride = inputs.LastOrDefault(i => i.Kind == PayrollInputKind.LopDaysOverride)?.Amount;
        var tdsOverride = inputs.LastOrDefault(i => i.Kind == PayrollInputKind.TdsOverride)?.Amount;
        var attendance = context.Attendance[employee.Id].ToList();
        var lop = LopCalculator.Compute(run.Year, run.Month, employee.JoiningDate, employee.LeavingDate, employee.IsAttendanceExempt, attendance, lopOverride);

        var lines = LinesOf(structure, context);

        // A revision during the month: each structure pays its own days, not the new one the whole month.
        var parts = structures.Count > 1 ? Parts(run, employee, structures, context, attendance, lopOverride, lop) : null;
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
            structure.MonthlyTds, tdsOverride, earlierHalfYear, StatutoryRateSet.InForce(context.Rates, run.Year, run.Month), minimum.Wage, parts,
            HalfYearService.Of(run.Year, run.Month, employee.JoiningDate, employee.LeavingDate));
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

        // The bank file pays only an account in force, so a bank transfer with none would leave the employee unpaid: an error, not a
        // warning, that holds the approval (nothing to pay, nothing to hold).
        var noAccount = employee.PaymentMode == SalaryPaymentMode.BankTransfer && (employee.BankAccountCipher is null || employee.BankIfscCipher is null)
                        && result.NetPay > 0;
        if (noAccount)
        {
            warnings.Add("Paid by bank transfer, but no bank account is in force, so the bank file would leave this payslip out. Approve the account waiting for approval, or change how the employee is paid, then process again.");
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
        payslip.HasErrors = result.HasErrors || noAccount;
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

    /// <summary>A salary structure's pay heads as the calculator reads them (heads since deleted are left out).</summary>
    private static List<SalaryLineInput> LinesOf(EmployeeSalaryStructure structure, PayrollContext context) =>
    [
        .. structure.Lines
            .Where(l => context.Components.ContainsKey(l.SalaryComponentId))
            .Select(l =>
            {
                var component = context.Components[l.SalaryComponentId];
                return new SalaryLineInput(component.Code, component.Name, component.Kind, component.CalculationType, l.Value, component.SortOrder, component.WageTreatment);
            }),
    ];

    /// <summary>
    /// The structures in force during the month, each with the days payable under it: from its start (the first one, from the
    /// month's start) to the day before the next one starts (the last one, to the month's end), on the rolls, less the loss of pay
    /// that fell in those days. A loss-of-pay override for the month is shared out by the days on the rolls each covers.
    /// </summary>
    private static List<StructurePart> Parts(PayrollRun run, Employee employee, IReadOnlyList<EmployeeSalaryStructure> structures, PayrollContext context,
        IReadOnlyList<AttendanceLopDay> attendance, decimal? lopOverride, LopResult month)
    {
        var parts = new List<StructurePart>(structures.Count);
        for (var i = 0; i < structures.Count; i++)
        {
            var from = i == 0 || structures[i].EffectiveFrom < run.PeriodStart ? run.PeriodStart : structures[i].EffectiveFrom;
            var to = i == structures.Count - 1 || structures[i + 1].EffectiveFrom > run.PeriodEnd ? run.PeriodEnd : structures[i + 1].EffectiveFrom.AddDays(-1);
            var joined = employee.JoiningDate > from ? employee.JoiningDate : from;
            var left = employee.LeavingDate is { } leaving && leaving < to ? leaving : to;
            var onRolls = Math.Max(0, left.DayNumber - joined.DayNumber + 1);
            decimal? share = lopOverride is { } total && month.EmployedDays > 0 ? total * onRolls / month.EmployedDays : null;
            var lop = LopCalculator.Compute(run.Year, run.Month, joined, left, employee.IsAttendanceExempt, attendance, share);
            parts.Add(new StructurePart(LinesOf(structures[i], context), lop.PayableDays));
        }

        return parts;
    }

    /// <summary>
    /// The month's payslips worked out again from what is in force now, as processing does, into payslips that are not saved, and
    /// how each differs from the one processed (<see cref="Differences"/>); an employee paid now and not then, or then and not now.
    /// Empty when they are the same, or differ only in TDS where the months left correct it (<see cref="TdsOnly"/>). Processing
    /// reads no clock, so the same data works out the same payslips. What the payslips are checked against at approval as it is
    /// (the holds, the payment details) is checked there, not here.
    /// </summary>
    private async Task<List<string>> ChangedSinceProcessingAsync(PayrollRun run, CancellationToken ct)
    {
        var context = await LoadContextAsync(run, ct);
        var changes = new List<string>();
        var paid = new HashSet<Guid>();
        foreach (var employee in context.Employees)
        {
            var structures = context.Structures.GetValueOrDefault(employee.Id);
            if (structures is not { Count: > 0 })
            {
                continue;
            }

            paid.Add(employee.Id);
            var now = new Payslip { FacilityId = run.FacilityId, PayrollRunId = run.Id, EmployeeId = employee.Id, Year = run.Year, Month = run.Month };
            Compute(run, employee, structures, context, now);
            if (!context.Existing.TryGetValue(employee.Id, out var processed))
            {
                changes.Add($"{employee.EmployeeCode} {employee.FullName} is paid now, and was not when it was processed");
            }
            else if (Differences(processed, now) is { Count: > 0 } differences && !TdsOnly(run, employee, processed, now))
            {
                changes.Add($"{employee.EmployeeCode} {employee.FullName}: {string.Join(", ", differences)}");
            }
        }

        changes.AddRange(context.Existing.Values.Where(p => !paid.Contains(p.EmployeeId)).OrderBy(p => p.EmployeeCode)
            .Select(p => $"{p.EmployeeCode} {p.EmployeeName} was paid when it was processed, and is not now"));
        return changes;
    }

    /// <summary>
    /// How a payslip worked out again differs from the one processed, compared as the payslip keeps them (two decimals): what it
    /// pays and costs (gross, deductions, TDS, net, the employer's PF and ESI), its loss of pay, how it compares with the minimum
    /// wage (the minimum, the shortfall, whether there is one to compare with), whose hold is decided at approval from these, and
    /// what the TDS of this month and the next ones reads from it: the standard gross, basic and HRA (the month's, or a full
    /// month's), and whether TDS was worked out without a PAN (s.206AA). "net ₹28,000.00 then, ₹27,250.00 now".
    /// </summary>
    private static List<string> Differences(Payslip processed, Payslip now)
    {
        var differences = new List<string>();
        foreach (var (what, then, current) in new[]
                 {
                     ("gross", processed.GrossEarnings, now.GrossEarnings),
                     ("standard gross", processed.StandardGross, now.StandardGross),
                     ("deductions", processed.TotalDeductions, now.TotalDeductions),
                     ("TDS", processed.Tds, now.Tds),
                     ("net", processed.NetPay, now.NetPay),
                     ("employer's PF", processed.EmployerPf, now.EmployerPf),
                     ("employer's ESI", processed.EmployerEsi, now.EmployerEsi),
                     ("short of the minimum wage", processed.MinimumWageShortfall, now.MinimumWageShortfall),
                 })
        {
            if (Saved(then) != Saved(current))
            {
                differences.Add($"{what} ₹{Money.FormatInr(Saved(then))} then, ₹{Money.FormatInr(Saved(current))} now");
            }
        }

        // Pay moved between basic and HRA with the gross the same changes the HRA exemption (old regime), and the basic and HRA the
        // later months' TDS reads from this payslip: the month's amounts, or a full month's when those are the same (none paid).
        foreach (var (what, code) in new[] { ("basic", SalaryComponent.BasicCode), ("HRA", PayrollTaxContext.HouseRentCode) })
        {
            var (then, current) = (Earned(processed, code), Earned(now, code));
            if (then.Amount != current.Amount)
            {
                differences.Add($"{what} ₹{Money.FormatInr(then.Amount)} then, ₹{Money.FormatInr(current.Amount)} now");
            }
            else if (then.FullAmount != current.FullAmount)
            {
                differences.Add($"{what} for a full month ₹{Money.FormatInr(then.FullAmount)} then, ₹{Money.FormatInr(current.FullAmount)} now");
            }
        }

        if (WithoutPan(processed) != WithoutPan(now))
        {
            differences.Add(WithoutPan(now) ? "TDS without a PAN (s.206AA) now, not then" : "TDS without a PAN (s.206AA) then, not now");
        }

        if (Saved(processed.LopDays) != Saved(now.LopDays))
        {
            differences.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"loss of pay {Saved(processed.LopDays):0.##} day(s) then, {Saved(now.LopDays):0.##} now"));
        }

        if (Minimum(processed) != Minimum(now))
        {
            differences.Add($"minimum wage {Words(processed)} then, {Words(now)} now");
        }

        return differences;

        static (decimal? Wage, bool Unchecked) Minimum(Payslip p) => (Saved(p.MinimumWage), p.MinimumWageUnchecked);

        static string Words(Payslip p) => p.MinimumWageUnchecked || p.MinimumWage is null ? "none to compare with" : $"₹{Money.FormatInr(Saved(p.MinimumWage.Value))}";
    }

    /// <summary>
    /// Whether a payslip worked out again differs from the one processed in its TDS alone, and so is approved as processed: its
    /// TDS differs (a tax declaration saved since, or an earlier month's payslips worked out again), and everything else is as
    /// processed: gross, the deductions other than TDS, net plus TDS (the net moves by the TDS and by nothing else), the
    /// employer's PF and ESI, the loss of pay, the minimum-wage comparison, and what the TDS projection reads from the month's
    /// pay: the standard gross, basic and HRA (the month's and a full month's: pay moved between them with the gross the same
    /// changes only TDS, through the HRA exemption, yet the payslip would pay the old split), the employee's PF and the
    /// professional tax. TDS is the year's tax spread over its months (s.192): the months left in the year take up a difference
    /// in this one. Not in March, the year's last month, nor in the month an employee leaves in: no month is left to take it up,
    /// so the payslip is worked out again. Nor when a PAN was added or taken off since: without one, TDS is at least 20 % of the
    /// income (s.206AA), a rule of its own, not a projection the months left correct.
    /// </summary>
    private static bool TdsOnly(PayrollRun run, Employee employee, Payslip processed, Payslip now) =>
        run.Month != 3
        && !(employee.LeavingDate is { } leaving && leaving.Year == run.Year && leaving.Month == run.Month)
        && WithoutPan(processed) == WithoutPan(now)
        && Saved(processed.Tds) != Saved(now.Tds)
        && Saved(processed.GrossEarnings) == Saved(now.GrossEarnings)
        && Saved(processed.StandardGross) == Saved(now.StandardGross)
        && Earned(processed, SalaryComponent.BasicCode) == Earned(now, SalaryComponent.BasicCode)
        && Earned(processed, PayrollTaxContext.HouseRentCode) == Earned(now, PayrollTaxContext.HouseRentCode)
        && Saved(processed.TotalDeductions - processed.Tds) == Saved(now.TotalDeductions - now.Tds)
        && Saved(processed.EmployeePf) == Saved(now.EmployeePf)
        && Saved(processed.ProfessionalTax) == Saved(now.ProfessionalTax)
        && Saved(processed.NetPay + processed.Tds) == Saved(now.NetPay + now.Tds)
        && Saved(processed.EmployerPf) == Saved(now.EmployerPf)
        && Saved(processed.EmployerEsi) == Saved(now.EmployerEsi)
        && Saved(processed.LopDays) == Saved(now.LopDays)
        && Saved(processed.MinimumWageShortfall) == Saved(now.MinimumWageShortfall)
        && Saved(processed.MinimumWage) == Saved(now.MinimumWage)
        && processed.MinimumWageUnchecked == now.MinimumWageUnchecked;

    /// <summary>The month's and a full month's amount of the earning <paramref name="code"/> on the payslip, as it keeps them (two decimals).</summary>
    private static (decimal Amount, decimal FullAmount) Earned(Payslip payslip, string code)
    {
        var lines = payslip.Lines.Where(l => l.Kind == SalaryComponentKind.Earning && l.Code == code).ToList();
        return (Saved(lines.Sum(l => l.Amount)), Saved(lines.Sum(l => l.FullAmount)));
    }

    /// <summary>Whether the payslip's TDS was worked out without a PAN, at least 20 % of the income (s.206AA): its warning says so.</summary>
    private static bool WithoutPan(Payslip payslip) => payslip.Warnings.Contains(PayrollTaxContext.WithoutPanWarning);

    private static decimal Saved(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private static decimal? Saved(decimal? value) => value is { } amount ? Saved(amount) : null;

    /// <summary>
    /// Why <paramref name="userId"/> made the month, or null (maker-checker; review theme T3: the maker is whoever made, changed or
    /// asked for it, not only who saved it): they processed it, at any time; they entered one of its inputs or took one off, the
    /// soft-deleted ones included; or they asked for a change to it that was approved: an earning, an override, an import, a
    /// deduction taken off, a leave encashment. What an approval made is saved by the approver, who checked it; it was made by
    /// whoever asked for it.
    /// </summary>
    private async Task<string?> MakerAsync(PayrollRun run, Guid userId, CancellationToken ct)
    {
        if (run.ProcessedByUserId == userId || run.ProcessedByUserIds.Contains(userId))
        {
            return "You processed this payroll, so someone else approves it.";
        }

        var inputs = await db.Set<PayrollInput>().IgnoreQueryFilters().AsNoTracking()
            .Where(i => i.PayrollRunId == run.Id)
            .Select(i => new { i.Id, i.CreatedBy, i.IsDeleted, i.DeletedBy })
            .ToListAsync(ct);
        if (inputs.Count == 0)
        {
            return null;
        }

        var inputIds = inputs.Select(i => i.Id).ToList();
        var approved = await db.Set<ApprovalRequest>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(r => r.Status == PlatformApprovalStatus.Approved
                        && (((r.Kind == PayApprovals.InputKind || r.Kind == PayApprovals.RemovalKind) && inputIds.Contains(r.SubjectId))
                            || (r.Kind == PayApprovals.ImportKind && r.SubjectId == run.Id)))
            .Select(r => new { r.Kind, r.SubjectId, r.Payload, r.RequestedBy })
            .ToListAsync(ct);
        var encashed = await db.Set<LeaveEncashmentRecord>().IgnoreQueryFilters().AsNoTracking()
            .Where(e => e.PayrollInputId != null && inputIds.Contains(e.PayrollInputId.Value) && e.ApprovalId != null)
            .Select(e => new { InputId = e.PayrollInputId!.Value, ApprovalId = e.ApprovalId!.Value })
            .ToListAsync(ct);
        var encashmentIds = encashed.Select(e => e.ApprovalId).ToList();
        var encashmentRequesters = encashmentIds.Count == 0
            ? new Dictionary<Guid, Guid>()
            : await db.Set<ApprovalRequest>().IgnoreQueryFilters().AsNoTracking()
                .Where(r => encashmentIds.Contains(r.Id))
                .ToDictionaryAsync(r => r.Id, r => r.RequestedBy, ct);

        var askedFor = new Dictionary<Guid, Guid>();
        foreach (var request in approved)
        {
            switch (request.Kind)
            {
                case PayApprovals.InputKind:
                    askedFor[request.SubjectId] = request.RequestedBy;
                    break;
                case PayApprovals.ImportKind:
                    foreach (var line in ApprovalPayload.Read<PayrollImportPayload>(request.Payload).Lines)
                    {
                        askedFor[line.InputId] = request.RequestedBy;
                    }

                    break;
            }
        }

        foreach (var encashment in encashed)
        {
            if (encashmentRequesters.TryGetValue(encashment.ApprovalId, out var requestedBy))
            {
                askedFor[encashment.InputId] = requestedBy;
            }
        }

        var removalAskedFor = approved.Where(r => r.Kind == PayApprovals.RemovalKind).GroupBy(r => r.SubjectId).ToDictionary(g => g.Key, g => g.First().RequestedBy);
        foreach (var input in inputs)
        {
            var maker = askedFor.TryGetValue(input.Id, out var requester) ? requester : input.CreatedBy;
            if (maker == userId)
            {
                return "You entered, or asked for, something this payroll pays or deducts, so someone else approves it.";
            }

            var remover = removalAskedFor.TryGetValue(input.Id, out var removalRequester) ? removalRequester : input.DeletedBy;
            if (input.IsDeleted && remover == userId)
            {
                return "You took something off this payroll, or asked for that, so someone else approves it.";
            }
        }

        return null;
    }

    /// <summary>A payslip paid by bank transfer with no account fixed on it: the bank file leaves it out.</summary>
    private static bool Unpayable(Payslip payslip) =>
        payslip.PaymentMode == SalaryPaymentMode.BankTransfer && payslip.NetPay > 0 && (payslip.BankAccountCipher is null || payslip.BankIfscCipher is null);

    /// <summary>"NHEMP00042 Anitha Krishnan; …" for the first five, and how many more.</summary>
    private static string Named(IReadOnlyList<Payslip> payslips) =>
        string.Join("; ", payslips.Take(5).Select(p => $"{p.EmployeeCode} {p.EmployeeName}")) + (payslips.Count > 5 ? $"; and {payslips.Count - 5} more" : string.Empty);

    /// <summary>A transaction of this call's own, unless the caller's is open (then null, and the caller commits).</summary>
    private async Task<IDbContextTransaction?> BeginAsync(CancellationToken ct) =>
        db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;

    private static async Task CommitAsync(IDbContextTransaction? transaction, CancellationToken ct)
    {
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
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
