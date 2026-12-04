using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The care messages decided again as they go (review of 2 December 2026, DX-2) are messages HC360 sends: a key spelt
/// wrongly, or a template renamed, would let that message go to a shared number unchecked. Each is a template the platform
/// or a module seeds.
/// </summary>
public sealed class CareMessageTemplateTests(HospitalServer server)
{
    [Fact]
    public async Task Every_care_message_decided_again_is_a_template_HC360_sends()
    {
        await using var scope = server.Services.CreateAsyncScope();
        var seeded = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<NotificationTemplate>().AsNoTracking()
            .Select(t => t.Key)
            .Distinct()
            .ToListAsync(TestContext.Current.CancellationToken);

        PatientNumberCheck.CareMessages.Where(key => !seeded.Contains(key)).ShouldBeEmpty();
    }
}
