using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.EInvoices;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A bill of a month whose GSTR-1 was filed, cancelled after the filing, is in that return as issued; the GSTR-1 of the
/// month it was cancelled in lists it, to report its cancellation as an amendment, so no return leaves it out. A bill
/// cancelled in the month it was billed needs nothing of the kind.
/// </summary>
public sealed class GstCancelledAfterFilingTests(HospitalServer server)
{
    private const string Bills = "/api/v1/billing/bills";
    private const string Returns = "/api/v1/billing/gst-returns";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_bill_cancelled_after_its_months_gstr1_was_filed_is_listed_in_the_return_of_the_month_it_was_cancelled()
    {
        await using var gstin = await server.EInvoicingAsync(null, Ct);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var billing = await server.SignInAsync(Users.Billing);
        var accountant = await server.SignInAsync(Users.Accountant);
        var today = EInvoicing.Today();
        var last = today.AddMonths(-1);
        await ForgetAsync(last);
        try
        {
            // A bill of the 15th of last month, and one of today.
            var billed = await FinalizedBillAsync(admin, billing, 1_200m);
            var billedOn = new DateOnly(last.Year, last.Month, 15);
            await BackdateAsync(billed.Id, billedOn);
            var todays = await FinalizedBillAsync(admin, billing, 800m);

            // Last month's GSTR-1 is filed today, with the first bill in it; then both bills are cancelled.
            var filing = await accountant.PostAsync<Gstr1Filing>($"{Returns}/gstr1/filing", new MarkGstr1FiledRequest($"{last:yyyy-MM}", "AA330000000777Z", today));
            await CancelAsync(admin, billing, billed);
            await CancelAsync(admin, billing, todays);

            // This month's return says to report the first bill's cancellation; the bill of today is no concern of a filed return.
            var gstr1 = await accountant.GetAsync<Gstr1Return>($"{Returns}/gstr1?month={today:yyyy-MM}");
            var listed = gstr1.Problems.Where(p => p.Contains("was cancelled on", StringComparison.Ordinal)).ToList();
            listed.ShouldContain(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{billed.BillNumber} of {billedOn:d MMM yyyy} (₹1,200.00) was cancelled on {today:d MMM yyyy}, after GSTR-1 for {new DateOnly(last.Year, last.Month, 1):MMMM yyyy} was filed (ARN {filing.Arn}) with it as issued. Report its cancellation in this return as an amendment of that invoice (B2BA or B2CSA)."));
            listed.ShouldNotContain(p => p.StartsWith(todays.BillNumber!, StringComparison.Ordinal));
        }
        finally
        {
            await ForgetAsync(last);
        }
    }

    private async Task CancelAsync(ApiClient admin, ApiClient billing, BillDetail bill)
    {
        var current = await billing.GetAsync<BillDetail>($"{Bills}/{bill.Id}");
        await admin.PostAsync<BillDetail>($"{Bills}/{bill.Id}/cancel", new CancelBillRequest("Billed in error", current.Version));
    }

    /// <summary>The bill as if it had been finalized on <paramref name="day"/>, at noon in India.</summary>
    private async Task BackdateAsync(Guid billId, DateOnly day)
    {
        var at = new DateTimeOffset(day.ToDateTime(new TimeOnly(12, 0)), TimeSpan.FromHours(5.5));
        await using var scope = server.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Bill>().IgnoreQueryFilters().Where(b => b.Id == billId)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.FinalizedAt, at), Ct)).ShouldBe(1);
    }

    private async Task ForgetAsync(DateOnly month)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<GstReturnFiling>()
            .Where(f => f.Gstin == EInvoicing.Hospital && f.Year == month.Year && f.Month == month.Month).ExecuteDeleteAsync(Ct);
    }

    private async Task<BillDetail> FinalizedBillAsync(ApiClient admin, ApiClient billing, decimal price)
    {
        var service = await server.CreateServiceAsync(admin, new SaveServiceItemRequest(
            $"SV-{Letters(8)}", "Counselling session", null, ServiceCategory.Miscellaneous, null, price, 0m, null, true, false, null, true, null));
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var patient = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Ms.", FirstName: TestPatients.FirstName("Lakshmi"), MiddleName: null, LastName: "Gst" + Letters(8), Gender: Gender.Female,
            DateOfBirth: new DateOnly(1982, 1, 1).AddDays(Random.Shared.Next(365 * 20)), AgeYears: null, AgeMonths: null,
            Phone: "9" + string.Concat(Enumerable.Range(0, 9).Select(_ => Random.Shared.Next(10))), AlternatePhone: null, Email: null, Address: null,
            BloodGroup: null, MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null, Category: null, AbhaNumber: null,
            AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null, ConfirmedNotDuplicate: false));
        var draft = await billing.PostAsync<BillDetail>(Bills, new CreateBillRequest(null, patient.Id, null));
        draft = await billing.PostAsync<BillDetail>($"{Bills}/{draft.Id}/lines", new AddBillLineRequest(service.Id, 1m, null, null, null, null, draft.Version));
        return await billing.PostAsync<BillDetail>($"{Bills}/{draft.Id}/finalize", new BillVersionRequest(draft.Version));
    }

    private static string Letters(int count) => new(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))).ToArray());
}
