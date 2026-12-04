using System.Net;
using HyFib.HealthCare360.Integrations.Domain;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Gateway;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Platform.Integrations;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A terminal sale HC360 can no longer follow: it was sent through another terminal integration than the one configured
/// now. The counter is told so (and can close the sale and record the payment from the slip) rather than following an
/// answer about another provider's sale, and cancelling is refused the same way. The background re-check does not apply the
/// other provider's answer, and at the end of its window the sale lapses into the reconciliation exceptions, with its outcome
/// unknown, rather than staying open for good. If the customer paid, the cashier records the sale from the slip on the sale
/// itself: its own receipt, which the terminal's approval, once it can be asked again, does not record a second time; a
/// terminal that then reports the sale not paid puts the receipt in the accountants' exceptions.
/// </summary>
public sealed class PosStuckSaleTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_sale_of_another_terminal_integration_is_not_followed_and_lapses_into_the_exceptions_at_the_end_of_the_window()
    {
        await using var terminal = await TrainingTerminal.UseAsync(server, 300);
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        await TrainingTerminal.OpenCounterShiftAsync(billing);
        var bill = await TrainingTerminal.FinalizedBillAsync(server, billing);
        var started = await billing.PostAsync<PosSaleDto>("/api/v1/billing/pos/sales", new StartPosSaleRequest(bill.Id, null, bill.DueAmount, "OPD-9", PaymentMode.Card));

        // The sale was started with an integration since switched away from.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<PosTransaction>().IgnoreQueryFilters()
                .Where(s => s.Id == started.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Provider, "retired-acquirer"), Ct);
        }

        foreach (var (method, path) in new[]
                 {
                     (HttpMethod.Get, $"/api/v1/billing/pos/sales/{started.Id}"),
                     (HttpMethod.Post, $"/api/v1/billing/pos/sales/{started.Id}/cancel"),
                 })
        {
            using var answer = await billing.SendRawAsync(method, path, method == HttpMethod.Post ? new { } : null);
            var text = await answer.Content.ReadAsStringAsync(Ct);
            answer.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, text);
            text.ShouldContain("billing.pos_provider_changed");
        }

        // Re-checked within the window: the other provider is not asked, and the sale stays as it was.
        await AgeAsync(started.Id, TimeSpan.FromHours(3));
        await RecheckAsync();
        (await SaleAsync(started.Id)).Status.ShouldBe(PosTransactionStatus.AwaitingCustomer);

        // In the last hour of the window: it lapses, kept in the exceptions for the accountants.
        await AgeAsync(started.Id, PosRecheckRunner.Window - TimeSpan.FromMinutes(30));
        await RecheckAsync();
        var sale = await SaleAsync(started.Id);
        (sale.Status, sale.ReceiptId).ShouldBe((PosTransactionStatus.Lapsed, (Guid?)null));
        await using var check = server.Services.CreateAsyncScope();
        var exception = await check.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<GatewayDiscrepancy>().IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(d => d.Kind == DiscrepancyKind.UnrecordedPayment && d.Key == sale.TransactionId, Ct);
        exception.Summary.ShouldContain("never finished it");
    }

    [Fact]
    public async Task A_bill_paid_by_a_sale_recorded_from_the_slip_is_not_paid_again_when_the_terminal_approves_it()
    {
        await using var terminal = await TrainingTerminal.UseAsync(server, approveAfterSeconds: 60);
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        await TrainingTerminal.OpenCounterShiftAsync(billing);
        var bill = await TrainingTerminal.FinalizedBillAsync(server, billing);
        var started = await billing.PostAsync<PosSaleDto>("/api/v1/billing/pos/sales", new StartPosSaleRequest(bill.Id, null, bill.DueAmount, "OPD-9", PaymentMode.Card));
        await SetProviderAsync(started.Id, "retired-acquirer");

        // HC360 cannot follow it; the slip shows the payment, and the cashier records it from the slip on the sale.
        var recorded = await billing.PostAsync<PosSaleDto>($"/api/v1/billing/pos/sales/{started.Id}/record-from-slip",
            new RecordPosSaleFromSlipRequest("612345678901", "A1B2C3", null));
        recorded.ReceiptId.ShouldNotBeNull();
        (await billing.GetAsync<BillDetail>($"/api/v1/billing/bills/{bill.Id}")).DueAmount.ShouldBe(0m);

        // Recording it again records nothing more.
        (await billing.PostAsync<PosSaleDto>($"/api/v1/billing/pos/sales/{started.Id}/record-from-slip",
            new RecordPosSaleFromSlipRequest("612345678901", null, null))).ReceiptId.ShouldBe(recorded.ReceiptId);

        // The terminal can be asked again, and reports the sale approved: it is the sale's receipt already, not a second one.
        await SetProviderAsync(started.Id, "simulator");
        await AgeAsync(started.Id, TimeSpan.FromMinutes(2), started.TransactionId);
        await RecheckAsync();
        await RecheckAsync();
        var sale = await SaleAsync(started.Id);
        (sale.Status, sale.ReceiptId).ShouldBe((PosTransactionStatus.Approved, recorded.ReceiptId));
        (await ReceiptsAsync(r => r.BillId == bill.Id)).ShouldBe(1);
        var paid = await billing.GetAsync<BillDetail>($"/api/v1/billing/bills/{bill.Id}");
        (paid.DueAmount, paid.PaidAmount, paid.RefundableAmount).ShouldBe((0m, bill.DueAmount, 0m));
    }

    [Fact]
    public async Task An_advance_recorded_from_the_slip_is_not_taken_again_when_the_terminal_approves_it()
    {
        await using var terminal = await TrainingTerminal.UseAsync(server, approveAfterSeconds: 60);
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        await TrainingTerminal.OpenCounterShiftAsync(billing);
        await using var stay = await BillingStay.AdmitAsync(server);
        var account = await stay.AccountAsync(billing);
        var started = await billing.PostAsync<PosSaleDto>("/api/v1/billing/pos/sales", new StartPosSaleRequest(null, account.Id, 5_000m, "IPD-9", PaymentMode.Upi));
        await SetProviderAsync(started.Id, "retired-acquirer");

        var recorded = await billing.PostAsync<PosSaleDto>($"/api/v1/billing/pos/sales/{started.Id}/record-from-slip",
            new RecordPosSaleFromSlipRequest("UPI612345678", null, null));
        recorded.ReceiptId.ShouldNotBeNull();
        (await stay.AccountAsync(billing)).DepositBalance.ShouldBe(account.DepositBalance + 5_000m);

        await SetProviderAsync(started.Id, "simulator");
        await AgeAsync(started.Id, TimeSpan.FromMinutes(2), started.TransactionId);
        await RecheckAsync();
        (await SaleAsync(started.Id)).ShouldSatisfyAllConditions(
            s => s.Status.ShouldBe(PosTransactionStatus.Approved), s => s.ReceiptId.ShouldBe(recorded.ReceiptId));
        (await ReceiptsAsync(r => r.IpAccountId == account.Id)).ShouldBe(1);
        (await stay.AccountAsync(billing)).DepositBalance.ShouldBe(account.DepositBalance + 5_000m, "one advance, not two");
    }

    [Fact]
    public async Task A_sale_recorded_from_the_slip_that_the_terminal_then_reports_not_paid_goes_to_the_accountants()
    {
        await using var terminal = await TrainingTerminal.UseAsync(server, approveAfterSeconds: 300);
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        await TrainingTerminal.OpenCounterShiftAsync(billing);
        var bill = await TrainingTerminal.FinalizedBillAsync(server, billing);
        var started = await billing.PostAsync<PosSaleDto>("/api/v1/billing/pos/sales", new StartPosSaleRequest(bill.Id, null, bill.DueAmount, "OPD-9", PaymentMode.Card));
        await SetProviderAsync(started.Id, "retired-acquirer");
        var recorded = await billing.PostAsync<PosSaleDto>($"/api/v1/billing/pos/sales/{started.Id}/record-from-slip",
            new RecordPosSaleFromSlipRequest("612345678902", null, null));

        // The terminal can be asked again: the customer never paid, and the terminal cancelled the sale.
        await SetProviderAsync(started.Id, "simulator");
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<SimulatorTransaction>()
                .Where(t => t.ExternalId == started.TransactionId)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.Status, SimulatorTransactionStatus.Cancelled), Ct);
        }

        await AgeAsync(started.Id, TimeSpan.FromMinutes(3), null);
        await RecheckAsync();
        (await SaleAsync(started.Id)).Status.ShouldBe(PosTransactionStatus.Cancelled);
        await using var check = server.Services.CreateAsyncScope();
        var exception = await check.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<GatewayDiscrepancy>().IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(d => d.Kind == DiscrepancyKind.AmountMismatch && d.Key == started.TransactionId, Ct);
        (exception.ReceiptId, exception.RecordedAmount, exception.GatewayAmount).ShouldBe((recorded.ReceiptId, (decimal?)bill.DueAmount, (decimal?)0m));
        exception.Summary.ShouldContain("recorded from the slip");
    }

    private async Task SetProviderAsync(Guid saleId, string provider)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<PosTransaction>().IgnoreQueryFilters()
            .Where(s => s.Id == saleId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Provider, provider), Ct);
    }

    private async Task<int> ReceiptsAsync(System.Linq.Expressions.Expression<Func<Receipt, bool>> which)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Receipt>().IgnoreQueryFilters().CountAsync(which, Ct);
    }

    private async Task RecheckAsync()
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PosRecheckRunner>().RecheckSalesAsync(Ct);
    }

    /// <summary>Moves the sale's start back, and the training terminal's (which approves by its own clock) when named.</summary>
    private async Task AgeAsync(Guid saleId, TimeSpan age, string? terminalTransactionId = null)
    {
        var startedAt = DateTimeOffset.UtcNow - age;
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        await db.Set<PosTransaction>().IgnoreQueryFilters()
            .Where(s => s.Id == saleId).ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedAt, startedAt), Ct);
        if (terminalTransactionId is not null)
        {
            await db.Set<SimulatorTransaction>().Where(t => t.ExternalId == terminalTransactionId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedAt, startedAt), Ct);
        }
    }

    private async Task<PosTransaction> SaleAsync(Guid id)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<PosTransaction>().IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.Id == id, Ct);
    }
}
