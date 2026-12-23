using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Downtime;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Inpatient;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Sales;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stores;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PaymentMode = HyFib.HealthCare360.Modules.Pharmacy.Domain.PaymentMode;
using SalePayment = HyFib.HealthCare360.Modules.Pharmacy.Domain.SalePayment;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Once the pharmacy sells under its own GSTIN, its invoices take a new series of their own, over the real API: a counter
/// sale, an issue to a ward and a block of downtime sale numbers take consecutive numbers of it, a paper sale on a number
/// issued before still goes in under that number, and GSTR-1 table 13 lists the series as one, the old number apart. The
/// ward issue is collected on the patient's account with no hospital GST. The registration is taken back at the end: the
/// other tests of this server sell under the hospital's GSTIN.
/// </summary>
public sealed class PharmacyOwnInvoiceSeriesTests(HospitalServer server)
{
    private const string Gstin = "33AABCP5678G1ZB";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Counter_sales_ward_issues_and_paper_numbers_share_the_pharmacys_own_series()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var mrd = await server.SignInAsync(HospitalServer.Users.MrdOfficer);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var facility = (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId ?? throw new InvalidOperationException("No facility.");
        var onCounter = await OwnMedicine.OnTheShelfAsync(server, pharmacist);
        var ipStore = (await admin.GetAsync<List<StoreDto>>("/api/v1/inventory/stores")).Single(s => s.Code == "IPPH").Id;
        var onWard = await OwnMedicine.OnTheShelfAsync(server, pharmacist, storeId: ipStore);
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Lakshmi", "Series" + string.Concat(Enumerable.Range(0, 8).Select(_ => (char)('a' + Random.Shared.Next(26)))), isVip: false);
        var admission = await new WardIssueShelfLifeTests(server).AdmitAsync(frontOffice, doctor, patient.Id);

        IpIssueRequest ToWard() => new(
            ipStore, null, null, patient.Id, admission.Id, admission.VisitId, [new IpIssueLineInput(onWard.ItemId, 2m, null, null, null, null, false)], false);

        // Under the hospital's GSTIN: the series as they always were.
        (await SellAsync(pharmacist, onCounter, null)).InvoiceNumber.ShouldContain("PH");
        (await pharmacist.PostAsync<IpIssueCreated>("/api/v1/pharmacy/ip-issues", ToWard())).Number.ShouldContain("IPI");
        var before = await BlockAsync(mrd);
        before.Numbers[0].Number.ShouldContain("PH");

        try
        {
            // The block above was issued yesterday; the pharmacy's registration applies from today.
            await SetAsync(facility, before.Block.Id);

            var sale = await SellAsync(pharmacist, onCounter, null);
            var issue = await pharmacist.PostAsync<IpIssueCreated>("/api/v1/pharmacy/ip-issues", ToWard());
            var block = await BlockAsync(mrd);
            var after = await SellAsync(pharmacist, onCounter, null);
            string[] own = [sale.InvoiceNumber, issue.Number, block.Numbers[0].Number, block.Numbers[1].Number, after.InvoiceNumber];
            var first = Sequence(own[0]);
            own.Select(Sequence).ShouldBe([first, first + 1, first + 2, first + 3, first + 4], "one series, with no gap");
            own.ShouldAllBe(n => n.Contains("PT") && n.Length <= 16, "GST rule 46");

            // A paper that already carries a number of the old series keeps it.
            var onOldPaper = await SellAsync(pharmacist, onCounter, new PaperNumber(before.Numbers[0].Number, DateTimeOffset.UtcNow));
            onOldPaper.InvoiceNumber.ShouldBe(before.Numbers[0].Number);

            // The ward's tax invoice is on the patient's account, supplied by the pharmacy, with no GST of the hospital's.
            await using (var scope = server.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
                var lineIds = (await pharmacist.GetAsync<IpIssueDetail>($"/api/v1/pharmacy/ip-issues/{issue.Id}")).Lines.Select(l => l.Id.ToString()).ToList();
                var charge = await db.Set<Charge>().AsNoTracking().SingleAsync(c => lineIds.Contains(c.SourceReference), Ct);
                (charge.SupplierGstin, charge.TaxAmount).ShouldBe((Gstin, 0m));
            }

            var accountant = await server.SignInAsync(HospitalServer.Users.Accountant);
            var month = $"{HospitalClock.ToLocalDate(DateTimeOffset.UtcNow):yyyy-MM}";
            var issued = (await accountant.GetAsync<Gstr1Return>($"/api/v1/billing/gst-returns/gstr1?month={month}&registration=Pharmacy")).DocumentsIssued;
            var series = issued.Single(d => d.Series == "Pharmacy tax invoices");
            (series.From, series.To, series.Total).ShouldBe((sale.InvoiceNumber, after.InvoiceNumber, 3));
            var old = issued.Single(d => d.Series == "Pharmacy invoices");
            (old.From, old.To, old.Total).ShouldBe((onOldPaper.InvoiceNumber, onOldPaper.InvoiceNumber, 1));
        }
        finally
        {
            await using var scope = server.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ISettingsService>().RemoveAsync(PharmacyGstRegistrations.SettingKey, facility, CancellationToken.None);
        }

        (await SellAsync(pharmacist, onCounter, null)).InvoiceNumber.ShouldContain("PH");
    }

    private static int Sequence(string number) => int.Parse(number[^6..], System.Globalization.CultureInfo.InvariantCulture);

    private static Task<DowntimeNumberBlockDetail> BlockAsync(ApiClient mrd) =>
        mrd.PostAsync<DowntimeNumberBlockDetail>("/api/v1/downtime/number-blocks", new IssueDowntimeNumbersRequest(DowntimeNumberKind.PharmacySale, "OP pharmacy counter 1", 2));

    private static Task<PharmacySaleCreated> SellAsync(ApiClient pharmacist, OwnMedicine medicine, PaperNumber? paper) =>
        pharmacist.PostAsync<PharmacySaleCreated>("/api/v1/pharmacy/sales/counter", new CounterSaleRequest(
            medicine.StoreId, null, "Walk-in customer", null, null, [new CounterSaleLine(medicine.ItemId, 1m, null)], 0m,
            [new SalePayment(PaymentMode.Cash, Math.Round(medicine.Batch.Mrp, MidpointRounding.AwayFromZero), null)], false, Paper: paper));

    /// <summary>The pharmacy sells under its own GSTIN from today, and the block was issued the day before.</summary>
    private async Task SetAsync(Guid facility, Guid blockId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var dayBefore = DateTimeOffset.UtcNow.AddDays(-1);
        await db.Database.ExecuteSqlAsync(
            $"UPDATE patients.downtime_number_blocks SET created_at = {dayBefore} WHERE id = {blockId}", Ct);
        await scope.ServiceProvider.GetRequiredService<ISettingsService>().SetAsync(
            PharmacyGstRegistrations.SettingKey,
            new PharmacyGstRegistration(Gstin, "Test Pharmacy", null, HospitalClock.ToLocalDate(DateTimeOffset.UtcNow)), facility, cancellationToken: Ct);
    }
}
