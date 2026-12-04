using System.Net;
using HyFib.HealthCare360.Modules.Billing.Domain;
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
/// unknown, rather than staying open for good.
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

    private async Task RecheckAsync()
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PosRecheckRunner>().RecheckSalesAsync(Ct);
    }

    private async Task AgeAsync(Guid saleId, TimeSpan age)
    {
        var startedAt = DateTimeOffset.UtcNow - age;
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<PosTransaction>().IgnoreQueryFilters()
            .Where(s => s.Id == saleId).ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedAt, startedAt), Ct);
    }

    private async Task<PosTransaction> SaleAsync(Guid id)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<PosTransaction>().IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.Id == id, Ct);
    }
}
