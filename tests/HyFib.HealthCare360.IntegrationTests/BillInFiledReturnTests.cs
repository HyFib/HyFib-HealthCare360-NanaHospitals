using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A bill in a GSTR-1 already filed is in that return as issued (B-7): cancelled, it would drop out of every return, the
/// filed one and those after it. So its cancellation is refused, naming the return, and the bill is corrected with a credit
/// note, which the next return reports. Before the return is recorded as filed, the bill is cancelled as before.
/// </summary>
public sealed class BillInFiledReturnTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_bill_in_a_filed_gstr1_is_not_cancelled_and_is_corrected_with_a_credit_note()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var hospitalAdmin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var bill = await MakerCheckerTests.FinalizedBillAsync(frontOffice, billing);

        // The hospital files GSTR-1 under its GSTIN, and the return of the bill's month is recorded as filed. A return is filed
        // only once its month has ended, so the test records this month's as the accountant would, and takes it away again
        // (with the GSTIN it gave the hospital) when it is done.
        var gstinBefore = await SetGstinAsync(bill.FacilityId, EInvoicing.Hospital);
        var filingId = await RecordFilingAsync(EInvoicing.Hospital);
        try
        {
            using var refused = await hospitalAdmin.SendRawAsync(HttpMethod.Post, $"/api/v1/billing/bills/{bill.Id}/cancel",
                new CancelBillRequest("Billed to the wrong patient", bill.Version));
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await refused.Content.ReadAsStringAsync(Ct));
            var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
            problem.GetProperty("code").GetString().ShouldBe("billing.bill_in_filed_return");
            var detail = problem.GetProperty("detail").GetString().ShouldNotBeNull();
            var month = new DateOnly(server.Today.Year, server.Today.Month, 1).ToString("MMMM yyyy", CultureInfo.InvariantCulture);
            detail.ShouldContain($"Bill {bill.BillNumber} is in GSTR-1 for {month}");
            detail.ShouldContain("(ARN AA29TEST00000");
            detail.ShouldContain("Correct it with a credit note instead");
            (await billing.GetAsync<BillDetail>($"/api/v1/billing/bills/{bill.Id}")).Status.ShouldBe(BillStatus.Finalized);
        }
        finally
        {
            await RemoveFilingAsync(filingId);
            await SetGstinAsync(bill.FacilityId, gstinBefore);
        }

        // With no return filed for the month, the bill is cancelled as before.
        var current = await billing.GetAsync<BillDetail>($"/api/v1/billing/bills/{bill.Id}");
        (await hospitalAdmin.PostAsync<BillDetail>($"/api/v1/billing/bills/{bill.Id}/cancel", new CancelBillRequest("Billed to the wrong patient", current.Version)))
            .Status.ShouldBe(BillStatus.Cancelled);
    }

    /// <summary>Gives the facility this GSTIN; the one it had.</summary>
    private async Task<string?> SetGstinAsync(Guid facilityId, string? gstin)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var facility = await db.Set<Facility>().IgnoreQueryFilters().SingleAsync(f => f.Id == facilityId, Ct);
        var before = facility.Gstin;
        facility.Gstin = gstin;
        await db.SaveChangesAsync(Ct);
        return before;
    }

    /// <summary>This month's GSTR-1 of the GSTIN, recorded as filed now; the filing's id.</summary>
    private async Task<Guid> RecordFilingAsync(string gstin)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var today = server.Today;
        var filing = new GstReturnFiling
        {
            Gstin = gstin,
            ReturnType = GstReturnFiling.Gstr1,
            Year = today.Year,
            Month = today.Month,
            Arn = "AA29TEST00000" + Random.Shared.Next(10, 99),
            FiledOn = today,
            RecordedAt = DateTimeOffset.UtcNow,
            RecordedByName = "Integration test",
        };
        db.Add(filing);
        await db.SaveChangesAsync(Ct);
        return filing.Id;
    }

    private async Task RemoveFilingAsync(Guid filingId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<GstReturnFiling>().IgnoreQueryFilters()
            .Where(f => f.Id == filingId).ExecuteDeleteAsync(Ct);
    }
}
