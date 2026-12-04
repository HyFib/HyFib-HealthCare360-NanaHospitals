using System.Net;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Sales;
using System.Text.Json;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Contracts;
using Microsoft.Extensions.DependencyInjection;
using PaymentMode = HyFib.HealthCare360.Modules.Pharmacy.Domain.PaymentMode;
using SalePayment = HyFib.HealthCare360.Modules.Pharmacy.Domain.SalePayment;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A full return of an invoice rounded to the rupee (review finding PH-1), over the real API and its approval. The tablet
/// sells at ₹37.02, the invoice comes to ₹37.00 and the customer pays ₹37.00 in cash. The return is asked for, approved and
/// made for the ₹37.00 paid. Before, it was asked for the line's ₹37.02, which no payment could pay back, and the approval
/// failed: about half of all invoices are rounded down.
/// </summary>
public sealed class PharmacyRoundedReturnTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_full_return_of_an_invoice_rounded_down_is_approved_and_gives_back_what_was_paid()
    {
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var second = await server.SignInAsync(HospitalServer.Users.SecondPharmacist);
        var accountant = await server.SignInAsync(HospitalServer.Users.Accountant);
        var medicine = await OwnMedicine.OnTheShelfAsync(server, pharmacist, tablets: 5m, mrp: 37.02m);
        var sold = await pharmacist.PostAsync<PharmacySaleCreated>("/api/v1/pharmacy/sales/counter", new CounterSaleRequest(
            medicine.StoreId, null, "Walk-in customer", null, null, [new CounterSaleLine(medicine.ItemId, 1m, medicine.Batch.BatchId)], 0m,
            [new SalePayment(PaymentMode.Cash, 37.00m, null)], false));
        var invoice = await pharmacist.GetAsync<PharmacySaleDetail>(Sale(sold.Id));
        var line = invoice.Items.ShouldHaveSingleItem();
        (invoice.NetAmount, invoice.RoundOff, line.NetAmount).ShouldBe((37.00m, -0.02m, 37.02m));

        // Everything comes back: the return is asked for what the customer paid.
        var request = new SaleReturnRequest([new SaleReturnLine(line.Id, 1m, true)], "Customer bought the wrong strength");
        using var response = await second.SendRawAsync(HttpMethod.Post, Returns(sold.Id), request);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Ct));
        var asked = await ApiClient.ReadAsync<ApprovalRequestDto>(response, HttpMethod.Post, Returns(sold.Id));
        (Detail(asked, "Refund"), Detail(asked, "Paid back")).ShouldBe(($"₹{37.00m:N2}", $"₹{37.00m:N2} in cash"));

        // Approved, it is made: ₹37.00 back in cash, the tablet back on the shelf, nothing left on the invoice to give back.
        await MakerChecker.ApproveAsync(accountant, asked);
        var made = (await second.GetAsync<List<SaleReturnDto>>(Returns(sold.Id))).ShouldHaveSingleItem();
        // The line comes back at its own ₹37.02, so the credit note reverses exactly the GST it was charged; the invoice's
        // round-off comes back as the return's.
        (made.RefundAmount, made.CashRefund, made.RoundOff, made.Items.ShouldHaveSingleItem().RefundAmount).ShouldBe((37.00m, 37.00m, -0.02m, 37.02m));
        var after = await second.GetAsync<PharmacySaleDetail>(Sale(sold.Id));
        (after.ReturnedAmount, after.RefundedAmount, after.Items.Single().ReturnedQuantity).ShouldBe((37.00m, 37.00m, 1m));
        var refund = after.Payments.Single(p => p.IsRefund);
        (refund.Mode, refund.Amount).ShouldBe((PaymentMode.Cash, 37.00m));
    }

    [Fact]
    public async Task A_return_that_gives_nothing_back_is_no_credit_note_in_the_gst_return()
    {
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var second = await server.SignInAsync(HospitalServer.Users.SecondPharmacist);
        var accountant = await server.SignInAsync(HospitalServer.Users.Accountant);
        var facilityId = (await pharmacist.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("facilityId").GetGuid();

        // ₹37.01 and a tablet at ₹0.01 come to ₹37.02, the invoice to ₹37.00: the first line alone gives back all that was paid.
        var dear = await OwnMedicine.OnTheShelfAsync(server, pharmacist, tablets: 2m, mrp: 37.01m);
        var cheap = await OwnMedicine.OnTheShelfAsync(server, pharmacist, tablets: 2m, mrp: 0.01m, storeId: dear.StoreId);
        var sold = await pharmacist.PostAsync<PharmacySaleCreated>("/api/v1/pharmacy/sales/counter", new CounterSaleRequest(
            dear.StoreId, null, "Walk-in customer", null, null,
            [new CounterSaleLine(dear.ItemId, 1m, dear.Batch.BatchId), new CounterSaleLine(cheap.ItemId, 1m, cheap.Batch.BatchId)], 0m,
            [new SalePayment(PaymentMode.Cash, 37.00m, null)], false));
        var items = (await pharmacist.GetAsync<PharmacySaleDetail>(Sale(sold.Id))).Items;

        var asked = await second.PostAsync<ApprovalRequestDto>(Returns(sold.Id),
            new SaleReturnRequest([new SaleReturnLine(items.Single(i => i.ItemId == dear.ItemId).Id, 1m, true)], "Wrong strength"));
        await MakerChecker.ApproveAsync(accountant, asked);
        var nothing = await second.PostAsync<SaleReturnCreated>(Returns(sold.Id),
            new SaleReturnRequest([new SaleReturnLine(items.Single(i => i.ItemId == cheap.ItemId).Id, 1m, true)], "Not needed"));
        nothing.RefundAmount.ShouldBe(0m);
        var returns = await second.GetAsync<List<SaleReturnDto>>(Returns(sold.Id));
        returns.Count.ShouldBe(2);

        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));
        await using var scope = server.Services.CreateAsyncScope();
        var documents = new List<GstReturnDocument>();
        foreach (var source in scope.ServiceProvider.GetServices<IGstReturnSource>())
        {
            documents.AddRange(await source.OutwardAsync([facilityId], today.AddDays(-1), today.AddDays(1), Ct));
        }

        documents.ShouldContain(d => d.Number == returns.Single(r => r.RefundAmount > 0).ReturnNumber);
        documents.ShouldNotContain(d => d.Number == nothing.ReturnNumber);
    }

    private static string Sale(Guid id) => $"/api/v1/pharmacy/sales/{id}";

    private static string Returns(Guid id) => $"/api/v1/pharmacy/sales/{id}/returns";

    private static string Detail(ApprovalRequestDto request, string label) => request.Details.Single(d => d.Label == label).Value;
}
