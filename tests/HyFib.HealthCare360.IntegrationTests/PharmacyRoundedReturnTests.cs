using System.Net;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Sales;
using HyFib.HealthCare360.Platform.Approvals;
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

    private static string Sale(Guid id) => $"/api/v1/pharmacy/sales/{id}";

    private static string Returns(Guid id) => $"/api/v1/pharmacy/sales/{id}/returns";

    private static string Detail(ApprovalRequestDto request, string label) => request.Details.Single(d => d.Label == label).Value;
}
