using System.Net;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Settings;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The hold on outgoing messages after a restore (<see cref="OutboxHold"/>) ends only by its release on System health, by
/// those who manage the server, audited with what it held (review of 2 December 2026, PF-1). Through the general settings
/// API, which a hospital administrator uses, clearing or moving the setting would send the messages queued before the
/// backup again, unchecked, and end System health's warning with nobody having looked.
/// </summary>
public sealed class OutboxHoldSettingTests(HospitalServer server)
{
    private const string Settings = "/api/v1/admin/settings";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_hold_on_outgoing_messages_is_not_changed_through_the_settings_by_anyone()
    {
        var hold = new OutboxHold("The SMS gateway is being changed", DateTimeOffset.UtcNow.AddMinutes(-1), null);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ISettingsService>().SetAsync(OutboxHold.SettingKey, hold, cancellationToken: Ct);
        }

        try
        {
            foreach (var who in new[] { Users.HospitalAdmin, Users.Admin })
            {
                var client = await server.SignInAsync(who);
                var version = (await client.GetAsync<List<SettingDto>>($"{Settings}?prefix={OutboxHold.SettingKey}")).Single(s => s.Key == OutboxHold.SettingKey).Version;
                JsonNode?[] values = [null, JsonNode.Parse("""{"reason":"done","since":"2020-01-01T00:00:00Z"}""")];
                foreach (var value in values)
                {
                    using var put = await client.SendRawAsync(HttpMethod.Put, $"{Settings}/{OutboxHold.SettingKey}", new SaveSettingRequest(value, null, false, null, version));
                    put.StatusCode.ShouldBe(HttpStatusCode.BadRequest, $"{who} may not clear or move the hold here");
                    (await put.Content.ReadAsStringAsync(Ct)).ShouldContain("Release the held messages on System health");

                    using var check = await client.SendRawAsync(HttpMethod.Post, $"{Settings}/{OutboxHold.SettingKey}/check", new SaveSettingRequest(value, null, false, null, version));
                    check.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
                }

                // The key is refused whatever its case.
                using var shouting = await client.SendRawAsync(HttpMethod.Put, $"{Settings}/{OutboxHold.SettingKey.ToUpperInvariant()}", new SaveSettingRequest(null, null, false, null));
                shouting.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            }

            await using var read = server.Services.CreateAsyncScope();
            (await OutboxHolds.ReadAsync(read.ServiceProvider.GetRequiredService<ISettingsService>(), Ct)).ShouldBe(hold, "the messages are still held, as they were");
        }
        finally
        {
            await using var scope = server.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ISettingsService>().RemoveAsync(OutboxHold.SettingKey, null, CancellationToken.None);
        }
    }
}
