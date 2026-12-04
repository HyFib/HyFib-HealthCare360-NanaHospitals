using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The check of a stay's discharge-with-dues approval runs after the change to the stay's charges is saved, through the
/// outbox (<c>billing.discharge_approval_recheck</c>): a test that changes the charges waits for it before reading the stay.
/// </summary>
internal static class DischargeApprovalRechecks
{
    private const string Type = "billing.discharge_approval_recheck";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(60);

    /// <summary>Waits until no check of <paramref name="accountId"/>'s approval is still to run.</summary>
    public static async Task SettledAsync(HospitalServer server, Guid accountId)
    {
        var id = accountId.ToString();
        var until = DateTimeOffset.UtcNow + Wait;
        while (true)
        {
            await using (var scope = server.Services.CreateAsyncScope())
            {
                var waiting = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<OutboxMessage>().AsNoTracking()
                    .Where(m => m.Type == Type && m.Status == OutboxStatus.Pending)
                    .Select(m => new { m.Payload, m.LastError })
                    .ToListAsync(TestContext.Current.CancellationToken);
                var mine = waiting.Where(m => m.Payload.Contains(id, StringComparison.OrdinalIgnoreCase)).ToList();
                if (mine.Count == 0)
                {
                    return;
                }

                if (DateTimeOffset.UtcNow > until)
                {
                    throw new TimeoutException($"The discharge approval check of {accountId} did not run: {mine[0].LastError}");
                }
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250), TestContext.Current.CancellationToken);
        }
    }
}
