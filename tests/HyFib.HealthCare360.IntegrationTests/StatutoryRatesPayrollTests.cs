using System.Net;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Employees;
using HyFib.HealthCare360.Modules.HR.Features.Payroll;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// PF and ESI rates and ceilings as effective-dated configuration, and the minimum wage, through payroll over the real API:
/// an employee recorded as a person with a disability is covered by ESI up to ₹25,000 and others up to ₹21,000; wages below
/// the minimum wage of the employee's state and category (or that cannot be compared with one) hold the payroll until a second
/// person approves an exception with a reason; a minimum wage that is lowered, or reaches a payroll not yet approved, waits for
/// a second approver; a saved rate set reaches the payslip of its month.
/// </summary>
public sealed class StatutoryRatesPayrollTests(HospitalServer server)
{
    private const string Payroll = "/api/v1/hr/payroll";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_person_with_a_disability_is_covered_by_esi_up_to_25000_and_others_up_to_21000()
    {
        var hr = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var components = (await hr.GetAsync<List<SalaryComponentDto>>($"{Payroll}/components")).ToDictionary(c => c.Code);

        // Both are paid ₹24,000 a month: basic 16,000, house rent (40 %) 6,400 and conveyance 1,600.
        var ordinary = await hr.PostAsync<EmployeeCreated>("/api/v1/hr/employees/", Employee());
        var disabled = await hr.PostAsync<EmployeeCreated>("/api/v1/hr/employees/", Employee() with { HasDisability = true, DisabilityCertificateNumber = "UDID" + Letters(8).ToUpperInvariant() });
        foreach (var employee in new[] { ordinary, disabled })
        {
            await AddStructureAsync(hr, components, employee.Id, 16_000m, esi: true);
        }

        // A certificate that was valid until before the month: the ordinary ceiling applies again, and the run says so.
        var lapsedRequest = Employee() with
        {
            HasDisability = true,
            DisabilityCertificateNumber = "UDID" + Letters(8).ToUpperInvariant(),
            DisabilityIssuedBy = "District medical board, Theni",
            DisabilityValidUntil = new DateOnly(2026, 2, 28),
        };
        var lapsed = await hr.PostAsync<EmployeeCreated>("/api/v1/hr/employees/", lapsedRequest);
        await AddStructureAsync(hr, components, lapsed.Id, 16_000m, esi: true);

        var run = await RunAsync(hr, 2026, 3);
        var processed = await hr.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
        processed.Messages.ShouldContain(m => m.Contains("disability certificate", StringComparison.Ordinal) && m.Contains("ordinary ESI ceiling of ₹21,000.00", StringComparison.Ordinal));

        var withoutCertificate = await hr.SendRawAsync(HttpMethod.Post, "/api/v1/hr/employees/", Employee() with { HasDisability = true });
        withoutCertificate.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var ordinarySlip = await PayslipAsync(hr, run, ordinary);
        var disabledSlip = await PayslipAsync(hr, run, disabled);
        ordinarySlip.EsiWage.ShouldBe(0m);
        ordinarySlip.Deductions.ShouldNotContain(d => d.Code == SalaryComponent.EsiCode);
        disabledSlip.EsiWage.ShouldBe(24_000m);
        disabledSlip.Deductions.Single(d => d.Code == SalaryComponent.EsiCode).Amount.ShouldBe(180m);
        disabledSlip.EmployerEsi.ShouldBe(780m);
        (await hr.GetAsync<EmployeeDetail>($"/api/v1/hr/employees/{disabled.Id}")).HasDisability.ShouldBeTrue();
        var lapsedSlip = await PayslipAsync(hr, run, lapsed);
        lapsedSlip.EsiWage.ShouldBe(0m);
        lapsedSlip.Warnings.ShouldContain(w => w.Contains("disability certificate was valid until 28 Feb 2026", StringComparison.Ordinal));
        var lapsedDetail = await hr.GetAsync<EmployeeDetail>($"/api/v1/hr/employees/{lapsed.Id}");
        lapsedDetail.ShouldSatisfyAllConditions(
            e => e.DisabilityIssuedBy.ShouldBe("District medical board, Theni"),
            e => e.DisabilityValidUntil.ShouldBe(new DateOnly(2026, 2, 28)));

        // The certificate is renewed after the month was processed: the month goes back to draft, and processed again, the
        // renewed certificate brings the payslip under the disability ceiling.
        using (var renewed = await hr.SendRawAsync(HttpMethod.Put, $"/api/v1/hr/employees/{lapsed.Id}",
                   lapsedRequest with { DisabilityValidUntil = new DateOnly(2027, 3, 31), Version = lapsedDetail.Version }))
        {
            renewed.StatusCode.ShouldBe(HttpStatusCode.NoContent, await renewed.Content.ReadAsStringAsync(Ct));
        }

        (await hr.GetAsync<PayrollRunDto>($"{Payroll}/runs/{run}")).Status.ShouldBe(PayrollRunStatus.Draft);
        await hr.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
        (await PayslipAsync(hr, run, lapsed)).EsiWage.ShouldBe(24_000m);

        using var deleted = await hr.SendRawAsync(HttpMethod.Delete, $"{Payroll}/runs/{run}");
    }

    [Fact]
    public async Task Rates_and_ceilings_are_saved_from_an_effective_date_by_the_approver_and_audited()
    {
        var hr = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var outsider = await server.SignInAsync(HospitalServer.Users.Accountant);

        // A change notified for a distant date: it is listed and audited, and moves no payroll of today.
        var path = $"{Payroll}/statutory-rates/2090-04-01";
        var body = new SaveStatutoryRatesRequest(25_000m, 0.12m, 0.12m, 30_000m, 35_000m, 0.0075m, 0.0325m, 20_000m, 18_000m, 0.0833m, "Test notification", null);
        using (var saved = await hr.SendRawAsync(HttpMethod.Put, path, body))
        {
            saved.StatusCode.ShouldBe(HttpStatusCode.NoContent, await saved.Content.ReadAsStringAsync(Ct));
        }

        var listed = await hr.GetAsync<StatutoryRatesDto>($"{Payroll}/statutory-rates");
        listed.Default.ShouldSatisfyAllConditions(
            d => d.PfWageCeiling.ShouldBe(15_000m),
            d => d.EsiWageCeiling.ShouldBe(21_000m),
            d => d.EsiDisabilityWageCeiling.ShouldBe(25_000m));
        var change = listed.Changes.Single(c => c.EffectiveFrom == new DateOnly(2090, 4, 1));
        (change.PfWageCeiling, change.EsiDisabilityWageCeiling).ShouldBe((25_000m, 35_000m));
        (change.EpsWageCeiling, change.EdliWageCeiling, change.EpsRate).ShouldBe((20_000m, 18_000m, 0.0833m));
        (listed.Default.EpsWageCeiling, listed.Default.EdliWageCeiling).ShouldBe((15_000m, 15_000m));
        (await AuditAsync("payroll.statutory_rates_changed", "2090-04-01")).Summary.ShouldNotBeNull().ShouldContain("ESI ceiling");

        // Saving again needs the version it loaded; the first day of a month; and the approver's permission.
        using (var stale = await hr.SendRawAsync(HttpMethod.Put, path, body))
        {
            stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        }

        using (var edited = await hr.SendRawAsync(HttpMethod.Put, path, body with { Version = change.Version }))
        {
            edited.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        using (var midMonth = await hr.SendRawAsync(HttpMethod.Put, $"{Payroll}/statutory-rates/2090-04-15", body))
        {
            midMonth.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        using (var refused = await outsider.SendRawAsync(HttpMethod.Put, $"{Payroll}/statutory-rates/2090-05-01", body))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }
    }

    [Fact]
    public async Task Wages_below_the_minimum_wage_or_with_none_to_compare_hold_the_payroll_until_a_second_person_approves_an_exception()
    {
        var hr = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var components = (await hr.GetAsync<List<SalaryComponentDto>>($"{Payroll}/components")).ToDictionary(c => c.Code);
        var designation = await hr.PostAsync<Created>("/api/v1/hr/designations", new SaveDesignationRequest("MW" + Letters(8).ToUpperInvariant(), "Minimum wage test " + Letters(5), StaffCategory.Medical, 9, true, null));

        // Basic ₹8,000 is the wages (the allowances left out are under half of the pay); the state's minimum is ₹12,000.
        var employee = await hr.PostAsync<EmployeeCreated>("/api/v1/hr/employees/", Employee() with { DesignationId = designation.Id });
        await AddStructureAsync(hr, components, employee.Id, 8_000m, esi: false, state: "TN");
        // The same pay and no designation: there is no category to look a minimum up by.
        var undesignated = await hr.PostAsync<EmployeeCreated>("/api/v1/hr/employees/", Employee());
        await AddStructureAsync(hr, components, undesignated.Id, 8_000m, esi: false, state: "TN");
        var run = await RunAsync(hr, 2026, 3);
        try
        {
            // Nothing set yet: neither payslip can be compared with a minimum, so both are held and the run says how many and why.
            var first = await hr.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            first.Messages.ShouldContain(m => m.Contains("have no minimum-wage category: their payslips are held until one is set or an exception is approved", StringComparison.Ordinal));
            first.Messages.ShouldContain(m => m.Contains("No minimum wage is set for TN Medical staff from Mar 2026", StringComparison.Ordinal) && m.Contains("HR → Payroll → Minimum wages", StringComparison.Ordinal));
            var unchecked1 = await PayslipAsync(hr, run, employee);
            (unchecked1.MinimumWageHeld, unchecked1.MinimumWageUnchecked).ShouldBe((true, true));
            (await PayslipAsync(hr, run, undesignated)).MinimumWageHeld.ShouldBeTrue();

            // A minimum for the state and category: made at once only when it is not lowered and reaches no open payroll. This
            // month's payroll is open, so it waits for a second person.
            await SetMinimumWageAsync(hr, "TN", StaffCategory.Medical, "2026-03-01", 12_000m, expectApproval: true);
            (await hr.GetAsync<List<MinimumWageDto>>($"{Payroll}/minimum-wages?stateCode=TN")).ShouldContain(m => m.Category == StaffCategory.Medical && m.MonthlyWage == 12_000m);

            // The month was processed against no minimum: the change sends it back to draft, so it is not approved on payslips
            // checked against what the minimum was before; it is processed again first.
            (await hr.GetAsync<PayrollRunDto>($"{Payroll}/runs/{run}")).Status.ShouldBe(PayrollRunStatus.Draft);
            using (var stale = await hr.SendRawAsync(HttpMethod.Post, $"{Payroll}/runs/{run}/approve"))
            {
                stale.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
                (await stale.Content.ReadAsStringAsync(Ct)).ShouldContain("payroll.not_processed");
            }

            // Another state's minimum does not reach this state's payslips.
            await SetMinimumWageAsync(hr, "KA", StaffCategory.Medical, "2026-03-01", 30_000m, expectApproval: true);
            (await hr.GetAsync<List<MinimumWageDto>>($"{Payroll}/minimum-wages?stateCode=KA")).Single(m => m.Category == StaffCategory.Medical).MonthlyWage.ShouldBe(30_000m);

            // Processed, the payslip is held and says by how much; the payroll is not approved with it.
            await hr.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            var held = await PayslipAsync(hr, run, employee);
            held.ShouldSatisfyAllConditions(
                s => s.MinimumWageHeld.ShouldBeTrue(),
                s => s.MinimumWageUnchecked.ShouldBeFalse(),
                s => s.MinimumWageShortfall.ShouldBe(4_000m),
                s => s.Warnings.ShouldContain(w => w.Contains("₹4,000.00 below the minimum wage", StringComparison.Ordinal)));
            using (var approval = await hr.SendRawAsync(HttpMethod.Post, $"{Payroll}/runs/{run}/approve"))
            {
                approval.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
                var text = await approval.Content.ReadAsStringAsync(Ct);
                text.ShouldContain("payroll.below_minimum_wage");

                // The refusal names the first five held payslips; other tests' employees on the shared database may come first.
                text.ShouldContain("pay below the minimum wage, or cannot be compared with one, and are held");
            }

            // An exception needs a reason, and waits for a second person who approves payroll.
            using (var noReason = await hr.SendRawAsync(HttpMethod.Post, $"{Payroll}/runs/{run}/inputs",
                       new SavePayrollInputRequest(employee.Id, PayrollInputKind.MinimumWageException, null, "short", 4_000m)))
            {
                noReason.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            }

            var asked = await hr.PostAsync<ApprovalRequestDto>($"{Payroll}/runs/{run}/inputs",
                new SavePayrollInputRequest(employee.Id, PayrollInputKind.MinimumWageException, null, "New joiner on a trial wage, regularised next month", 4_000m));
            await hr.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            (await PayslipAsync(hr, run, employee)).MinimumWageHeld.ShouldBeTrue("a request waiting for approval is not an exception");

            var approved = await server.ApproveHrChangeAsync(asked.Id);
            await hr.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            var excused = await PayslipAsync(hr, run, employee);
            excused.ShouldSatisfyAllConditions(
                s => s.MinimumWageHeld.ShouldBeFalse(),
                s => s.MinimumWageShortfall.ShouldBe(4_000m),
                s => s.Warnings.ShouldContain(w => w.Contains("an exception of up to ₹4,000.00 was approved", StringComparison.Ordinal)));
            var audit = await AuditAsync("payroll.input_added", approved.SubjectId.ToString());
            audit.Summary.ShouldNotBeNull().ShouldContain("New joiner on a trial wage");
            audit.Summary.ShouldContain($"approved by {approved.DecidedByName}");

            // The employee with no designation is held until an exception, too: nothing was compared with.
            var undesignatedAsked = await hr.PostAsync<ApprovalRequestDto>($"{Payroll}/runs/{run}/inputs",
                new SavePayrollInputRequest(undesignated.Id, PayrollInputKind.MinimumWageException, null, "Visiting staff on a fixed fee, no designation", 1m));
            await server.ApproveHrChangeAsync(undesignatedAsked.Id);
            await hr.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            (await PayslipAsync(hr, run, undesignated)).MinimumWageHeld.ShouldBeFalse();

            // Lowering the minimum waits for a second payroll approver: one approver cannot get round the exception that way.
            using (var lowered = await hr.SendRawAsync(HttpMethod.Put, $"{Payroll}/minimum-wages/TN/Medical/2026-03-01", new SaveMinimumWageRequest(0m, "Lowered to pay less", await VersionAsync(hr, "TN", "2026-03-01"))))
            {
                lowered.StatusCode.ShouldBe(HttpStatusCode.Accepted);
                var request = await ApiClient.ReadAsync<ApprovalRequestDto>(lowered, HttpMethod.Put, $"{Payroll}/minimum-wages/TN/Medical/2026-03-01");
                (await hr.GetAsync<List<MinimumWageDto>>($"{Payroll}/minimum-wages?stateCode=TN")).Single(m => m.Category == StaffCategory.Medical).MonthlyWage
                    .ShouldBe(12_000m, "the minimum stays what it was until the second person approves");
                await hr.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
                (await PayslipAsync(hr, run, employee)).MinimumWageShortfall.ShouldBe(4_000m);
                await server.ApproveHrChangeAsync(request.Id);
            }

            // Approved by the second person, the minimum is gone and the payslip is no longer short of anything: it is held for
            // having no minimum to be compared with, until the exception, which was approved, releases it.
            await hr.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            var cleared = await PayslipAsync(hr, run, employee);
            (cleared.MinimumWageShortfall, cleared.MinimumWageUnchecked, cleared.MinimumWageHeld).ShouldBe((0m, true, false));
        }
        finally
        {
            // Leave no minimum wage behind for the payrolls of other tests, and the month as it was found.
            foreach (var state in new[] { "TN", "KA" })
            {
                var current = (await hr.GetAsync<List<MinimumWageDto>>($"{Payroll}/minimum-wages?stateCode={state}"))
                    .SingleOrDefault(m => m.Category == StaffCategory.Medical && m.EffectiveFrom == new DateOnly(2026, 3, 1));
                if (current is { MonthlyWage: > 0 })
                {
                    await SetMinimumWageAsync(hr, state, StaffCategory.Medical, "2026-03-01", 0m, expectApproval: true);
                }
            }

            using var deleted = await hr.SendRawAsync(HttpMethod.Delete, $"{Payroll}/runs/{run}");
        }
    }

    [Fact]
    public async Task A_rate_set_saved_for_the_run_month_reaches_the_payslip_and_putting_it_back_restores_it()
    {
        var hr = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var components = (await hr.GetAsync<List<SalaryComponentDto>>($"{Payroll}/components")).ToDictionary(c => c.Code);
        const string path = $"{Payroll}/statutory-rates/2026-03-01";

        // ₹24,000 a month: PF wages ₹16,000 (the house rent and conveyance are under half of the pay), above the ₹15,000 PF
        // ceiling and the ₹21,000 ESI ceiling of today.
        var employee = await hr.PostAsync<EmployeeCreated>("/api/v1/hr/employees/", Employee());
        await AddStructureAsync(hr, components, employee.Id, 16_000m, esi: true, pf: true);
        var run = await RunAsync(hr, 2026, 3);
        try
        {
            await hr.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            var today = await PayslipAsync(hr, run, employee);
            (today.PfWage, today.EsiWage, Deduction(today, SalaryComponent.PfCode)).ShouldBe((15_000m, 0m, 1_800m));

            // A notified change from March: PF ceiling ₹25,000 at 10 % (employer 11 %), ESI ceiling ₹30,000 at 1 % (employer 3 %).
            using (var saved = await hr.SendRawAsync(HttpMethod.Put, path, new SaveStatutoryRatesRequest(25_000m, 0.10m, 0.11m, 30_000m, 35_000m, 0.01m, 0.03m, 15_000m, 15_000m, 0.0833m, "Test", null)))
            {
                saved.StatusCode.ShouldBe(HttpStatusCode.NoContent, await saved.Content.ReadAsStringAsync(Ct));
            }

            // The month was processed with today's rates: the change sends it back to draft, so it is not approved on them.
            (await hr.GetAsync<PayrollRunDto>($"{Payroll}/runs/{run}")).Status.ShouldBe(PayrollRunStatus.Draft);
            using (var stale = await hr.SendRawAsync(HttpMethod.Post, $"{Payroll}/runs/{run}/approve"))
            {
                (await stale.Content.ReadAsStringAsync(Ct)).ShouldContain("payroll.not_processed");
            }

            await hr.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            var notified = await PayslipAsync(hr, run, employee);
            notified.ShouldSatisfyAllConditions(
                s => s.PfWage.ShouldBe(16_000m),
                s => Deduction(s, SalaryComponent.PfCode).ShouldBe(1_600m),
                s => s.EmployerPf.ShouldBe(1_760m),
                s => s.EsiWage.ShouldBe(24_000m),
                s => Deduction(s, SalaryComponent.EsiCode).ShouldBe(240m),
                s => s.EmployerEsi.ShouldBe(720m));
        }
        finally
        {
            // Put it back: the same date at today's values, so the month is as it was found for the payrolls of other tests.
            var change = (await hr.GetAsync<StatutoryRatesDto>($"{Payroll}/statutory-rates")).Changes.SingleOrDefault(c => c.EffectiveFrom == new DateOnly(2026, 3, 1));
            if (change is not null)
            {
                var d = (await hr.GetAsync<StatutoryRatesDto>($"{Payroll}/statutory-rates")).Default;
                using var back = await hr.SendRawAsync(HttpMethod.Put, path, new SaveStatutoryRatesRequest(
                    d.PfWageCeiling, d.PfEmployeeRate, d.PfEmployerRate, d.EsiWageCeiling, d.EsiDisabilityWageCeiling, d.EsiEmployeeRate, d.EsiEmployerRate,
                    d.EpsWageCeiling, d.EdliWageCeiling, d.EpsRate, "Put back", change.Version));
                back.StatusCode.ShouldBe(HttpStatusCode.NoContent);
            }
        }

        try
        {
            await hr.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            var restored = await PayslipAsync(hr, run, employee);
            (restored.PfWage, restored.EsiWage, Deduction(restored, SalaryComponent.PfCode)).ShouldBe((15_000m, 0m, 1_800m));
        }
        finally
        {
            using var deleted = await hr.SendRawAsync(HttpMethod.Delete, $"{Payroll}/runs/{run}");
        }
    }

    [Fact]
    public async Task A_payroll_processed_before_a_designation_changes_category_or_before_the_upgrade_is_processed_again_before_approval()
    {
        var hr = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var components = (await hr.GetAsync<List<SalaryComponentDto>>($"{Payroll}/components")).ToDictionary(c => c.Code);
        var code = "CAT" + Letters(8).ToUpperInvariant();
        var designation = await hr.PostAsync<Created>("/api/v1/hr/designations", new SaveDesignationRequest(code, "Category test " + Letters(5), StaffCategory.Support, 9, true, null));
        var request = Employee() with { DesignationId = designation.Id };
        var employee = await hr.PostAsync<EmployeeCreated>("/api/v1/hr/employees/", request);
        await AddStructureAsync(hr, components, employee.Id, 20_000m, esi: false, state: "TN");
        var run = await RunAsync(hr, 2026, 8);
        try
        {
            await hr.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            (await hr.GetAsync<PayrollRunDto>($"{Payroll}/runs/{run}")).Status.ShouldBe(PayrollRunStatus.Processed);

            // The designation's category decides which minimum the payslip is compared with: moved to another category, the month
            // goes back to draft and cannot be approved on payslips compared with the old one.
            var saved = (await hr.GetAsync<List<DesignationDto>>("/api/v1/hr/designations")).Single(d => d.Id == designation.Id);
            await hr.PutAsync($"/api/v1/hr/designations/{designation.Id}", new SaveDesignationRequest(code, saved.Name, StaffCategory.Medical, 9, true, saved.Version));
            (await hr.GetAsync<PayrollRunDto>($"{Payroll}/runs/{run}")).Status.ShouldBe(PayrollRunStatus.Draft);
            using (var stale = await hr.SendRawAsync(HttpMethod.Post, $"{Payroll}/runs/{run}/approve"))
            {
                stale.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
                (await stale.Content.ReadAsStringAsync(Ct)).ShouldContain("payroll.not_processed");
            }

            // Renamed only, the category as it was: nothing the payslips were worked out with changed, the month stays processed.
            await hr.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            saved = (await hr.GetAsync<List<DesignationDto>>("/api/v1/hr/designations")).Single(d => d.Id == designation.Id);
            await hr.PutAsync($"/api/v1/hr/designations/{designation.Id}", new SaveDesignationRequest(code, saved.Name + " II", StaffCategory.Medical, 9, true, saved.Version));
            (await hr.GetAsync<PayrollRunDto>($"{Payroll}/runs/{run}")).Status.ShouldBe(PayrollRunStatus.Processed);

            // The employee's own designation, and so their category, changes: the month goes back to draft too.
            var detail = await hr.GetAsync<EmployeeDetail>($"/api/v1/hr/employees/{employee.Id}");
            using (var moved = await hr.SendRawAsync(HttpMethod.Put, $"/api/v1/hr/employees/{employee.Id}",
                       request with { DesignationId = null, Version = detail.Version }))
            {
                moved.StatusCode.ShouldBe(HttpStatusCode.NoContent, await moved.Content.ReadAsStringAsync(Ct));
            }

            (await hr.GetAsync<PayrollRunDto>($"{Payroll}/runs/{run}")).Status.ShouldBe(PayrollRunStatus.Draft);
            await hr.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");

            // The upgrade's step: a month processed before minimum wages were checked goes back to draft. Run in a transaction that
            // is rolled back, so the processed months of tests running alongside are left as they are.
            await using var scope = server.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            (await db.Database.ExecuteSqlRawAsync(
                HyFib.HealthCare360.Server.Persistence.Migrations.AddWaveSixSevenSafetyAndPayrollFields.LegacyProcessedPayrollSql, Ct)).ShouldBeGreaterThanOrEqualTo(1);
            (await db.Set<PayrollRun>().IgnoreQueryFilters().AsNoTracking().Where(r => r.Id == run).Select(r => r.Status).SingleAsync(Ct))
                .ShouldBe(PayrollRunStatus.Draft);
            await transaction.RollbackAsync(Ct);
        }
        finally
        {
            using var deleted = await hr.SendRawAsync(HttpMethod.Delete, $"{Payroll}/runs/{run}");
        }
    }

    [Fact]
    public async Task A_payslip_keeps_the_minimum_wage_it_was_compared_with_and_a_salary_structure_revision_sends_the_month_back()
    {
        var hr = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var components = (await hr.GetAsync<List<SalaryComponentDto>>($"{Payroll}/components")).ToDictionary(c => c.Code);
        var code = "SNAP" + Letters(8).ToUpperInvariant();
        var designation = await hr.PostAsync<Created>("/api/v1/hr/designations", new SaveDesignationRequest(code, "Snapshot test " + Letters(5), StaffCategory.Support, 9, true, null));
        var employee = await hr.PostAsync<EmployeeCreated>("/api/v1/hr/employees/", Employee() with { DesignationId = designation.Id });
        await AddStructureAsync(hr, components, employee.Id, 20_000m, esi: false, state: "GJ");
        await SetMinimumWageAsync(hr, "GJ", StaffCategory.Support, "2026-09-01", 15_000m, expectApproval: null);
        var run = await RunAsync(hr, 2026, 9);
        try
        {
            // Processed, the payslip keeps the minimum it was compared with, and the month's minimum wage is that one.
            await hr.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            (await KeptMinimumWageAsync(run, employee.Id)).ShouldBe(15_000m);
            (await MinimumWageOfMonthAsync(employee.Id, 2026, 9)).ShouldBe(15_000m);

            // The designation moved to a category with no minimum in that state: the month's minimum, as a register for the month
            // (the statutory bonus) reads it, is still the one the payslip was compared with, not what the category gives today.
            var saved = (await hr.GetAsync<List<DesignationDto>>("/api/v1/hr/designations")).Single(d => d.Id == designation.Id);
            await hr.PutAsync($"/api/v1/hr/designations/{designation.Id}", new SaveDesignationRequest(code, saved.Name, StaffCategory.Medical, 9, true, saved.Version));
            (await MinimumWageOfMonthAsync(employee.Id, 2026, 9)).ShouldBe(15_000m);

            // Back to its category and processed again; a salary structure revision from that month, approved, sends it back to draft.
            saved = (await hr.GetAsync<List<DesignationDto>>("/api/v1/hr/designations")).Single(d => d.Id == designation.Id);
            await hr.PutAsync($"/api/v1/hr/designations/{designation.Id}", new SaveDesignationRequest(code, saved.Name, StaffCategory.Support, 9, true, saved.Version));
            await hr.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            (await hr.GetAsync<PayrollRunDto>($"{Payroll}/runs/{run}")).Status.ShouldBe(PayrollRunStatus.Processed);
            await AddStructureAsync(hr, components, employee.Id, 21_000m, esi: false, state: "GJ", from: new DateOnly(2026, 9, 1));
            (await hr.GetAsync<PayrollRunDto>($"{Payroll}/runs/{run}")).Status.ShouldBe(PayrollRunStatus.Draft);
            using (var stale = await hr.SendRawAsync(HttpMethod.Post, $"{Payroll}/runs/{run}/approve"))
            {
                stale.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
                (await stale.Content.ReadAsStringAsync(Ct)).ShouldContain("payroll.not_processed");
            }
        }
        finally
        {
            await SetMinimumWageAsync(hr, "GJ", StaffCategory.Support, "2026-09-01", 0m, expectApproval: null);
            using var deleted = await hr.SendRawAsync(HttpMethod.Delete, $"{Payroll}/runs/{run}");
        }
    }

    private async Task<decimal?> KeptMinimumWageAsync(Guid run, Guid employeeId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Payslip>().IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.PayrollRunId == run && p.EmployeeId == employeeId).Select(p => p.MinimumWage).SingleAsync(Ct);
    }

    private async Task<decimal> MinimumWageOfMonthAsync(Guid employeeId, int year, int month)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<HyFib.HealthCare360.Modules.HR.Services.StatutoryService>()
            .DefaultMinimumWagesAsync([employeeId], year, month, Ct)).GetValueOrDefault(employeeId);
    }

    private static decimal Deduction(PayslipDto slip, string code) => slip.Deductions.SingleOrDefault(d => d.Code == code)?.Amount ?? 0m;

    /// <summary>Saves a minimum wage: made at once (204), or asked for a second payroll approver (202) and then approved.</summary>
    private async Task SetMinimumWageAsync(ApiClient hr, string state, StaffCategory category, string from, decimal wage, bool? expectApproval)
    {
        var path = $"{Payroll}/minimum-wages/{state}/{category}/{from}";
        var version = (await hr.GetAsync<List<MinimumWageDto>>($"{Payroll}/minimum-wages?stateCode={state}"))
            .SingleOrDefault(m => m.Category == category && m.EffectiveFrom == DateOnly.ParseExact(from, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture))?.Version;
        using var response = await hr.SendRawAsync(HttpMethod.Put, path, new SaveMinimumWageRequest(wage, "Test", version));
        if (response.StatusCode == HttpStatusCode.Accepted)
        {
            expectApproval?.ShouldBeTrue("this change was meant to be made at once");
            var asked = await ApiClient.ReadAsync<ApprovalRequestDto>(response, HttpMethod.Put, path);
            await server.ApproveHrChangeAsync(asked.Id);
            return;
        }

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
        expectApproval?.ShouldBeFalse("this change was meant to wait for a second approver");
    }

    private static async Task<uint?> VersionAsync(ApiClient hr, string state, string from) =>
        (await hr.GetAsync<List<MinimumWageDto>>($"{Payroll}/minimum-wages?stateCode={state}"))
            .Single(m => m.Category == StaffCategory.Medical && m.EffectiveFrom == DateOnly.ParseExact(from, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)).Version;

    private async Task AddStructureAsync(ApiClient hr, Dictionary<string, SalaryComponentDto> components, Guid employeeId, decimal basic, bool esi, bool pf = false, string? state = null,
        DateOnly? from = null)
    {
        var structure = await hr.PostAsync<ApprovalRequestDto>($"/api/v1/hr/employees/{employeeId}/salary-structures", new SaveSalaryStructureRequest(
            from ?? new DateOnly(2026, 1, 1), null, 0, PfApplicable: pf, PfOnActualBasic: false, EsiApplicable: esi, state, null,
            [
                new SalaryStructureLineInput(components["BASIC"].Id, basic),
                new SalaryStructureLineInput(components["HRA"].Id, 40),
                new SalaryStructureLineInput(components["CONV"].Id, 1_600),
            ]));
        await server.ApproveHrChangeAsync(structure.Id);
    }

    private static async Task<PayslipDto> PayslipAsync(ApiClient hr, Guid run, EmployeeCreated employee)
    {
        var listed = (await hr.GetAsync<PagedResult<PayslipListItem>>($"{Payroll}/runs/{run}/payslips?search={employee.EmployeeCode}")).Items.Single(p => p.EmployeeId == employee.Id);
        return await hr.GetAsync<PayslipDto>($"{Payroll}/payslips/{listed.Id}");
    }

    /// <summary>The month's payroll: a new one, or the one already made for that month.</summary>
    private static async Task<Guid> RunAsync(ApiClient hr, int year, int month)
    {
        using (var created = await hr.SendRawAsync(HttpMethod.Post, $"{Payroll}/runs", new CreatePayrollRunRequest(year, month, null)))
        {
            if (created.StatusCode != HttpStatusCode.Conflict)
            {
                return await ApiClient.ReadAsync<Guid>(created, HttpMethod.Post, $"{Payroll}/runs");
            }
        }

        return (await hr.GetAsync<PagedResult<PayrollRunDto>>($"{Payroll}/runs?year={year}&pageSize=12")).Items.Single(r => r.Month == month).Id;
    }

    private async Task<AuditEvent> AuditAsync(string action, string entityId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .OrderByDescending(a => a.OccurredAt).FirstAsync(a => a.Action == action && a.EntityId == entityId, Ct);
    }

    /// <summary>Exempt from attendance, so every day of the month is paid without punches.</summary>
    private static SaveEmployeeRequest Employee() => new(
        null, "Kavya", null, "Esi" + Letters(6), Gender.Female, new DateOnly(1995, 5, 10), null, null, null, null, null, null, null,
        EmploymentType.Permanent, EmployeeStatus.Active, new DateOnly(2025, 12, 1), null, null, null, null, null, null, null,
        IsAttendanceExempt: true, SalaryPaymentMode.Cash, null, null, null, null, null, null, null, null);

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));

    private sealed record Created(Guid Id);
}
