using System.Net;
using HyFib.HealthCare360.Integrations.Domain;
using HyFib.HealthCare360.Integrations.Features.Admin;
using HyFib.HealthCare360.Integrations.WhatsApp.Web;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// SRS WAW-02, WAW-08: the WhatsApp Web provider's administration panel through the real API: the state the session's
/// server published, the QR code only while it holds, relink and log out carried out by the server that runs the session,
/// the test message's number checked, the risks acknowledged by a named administrator, and all of it for administrators
/// of integrations only.
/// </summary>
public sealed class WhatsAppWebAdminTests(HospitalServer server)
{
    private const string Base = "/api/v1/admin/integrations/whatsapp-web";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_panel_shows_what_the_sessions_server_published_and_the_qr_code_only_while_it_holds()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var board = server.Services.GetRequiredService<WhatsAppWebStatusBoard>();
        var since = DateTimeOffset.UtcNow.AddMinutes(-3);
        const string Qr = "data:image/png;base64,iVBORw0KGgo=";

        // The session's own server publishes too, every half minute: publish and look again until this test's state is the one read.
        var shown = await PublishedAsync(board, new WhatsAppWebSnapshot(WhatsAppWebState.NeedsQr, since, "Scan the QR code.", Qr, 0, null, "2026.12"),
            () => admin.GetAsync<WhatsAppWebQrDto>(Base + "/qr"), qr => qr.Image == Qr);
        shown.ExpiresAt.ShouldNotBeNull().ShouldBeGreaterThan(DateTimeOffset.UtcNow);

        var status = await PublishedAsync(board, new WhatsAppWebSnapshot(WhatsAppWebState.Linked, since, null, null, 3, since.AddMinutes(1), "2026.12"),
            () => admin.GetAsync<WhatsAppWebStatusDto>(Base), s => s.State == "Linked");
        status.ShouldSatisfyAllConditions(
            s => s.Live.ShouldBeTrue(),
            s => s.HasQr.ShouldBeFalse(),
            s => s.SentToday.ShouldBe(3),
            s => s.Server.ShouldNotBeNullOrWhiteSpace(),
            s => s.StateSince.ShouldNotBeNull().ShouldBe(since, TimeSpan.FromSeconds(1)),
            s => s.Chosen.ShouldBeFalse("WhatsApp Web is not the provider in the test server's settings."),
            s => s.Statement.ShouldContain("terms of service"),
            s => s.Statement.ShouldContain("ban"),
            s => s.StatementVersion.ShouldBe(WhatsAppWebRisk.StatementVersion),
            s => s.ShippedSelectorVersion.ShouldBe(WhatsAppWebSelectors.ShippedVersion),
            s => s.Limits.ShouldBe(new WhatsAppWebLimitsDto(30, 30, 200, 5, 30, true)));

        // Linked, there is no QR code to show.
        using var none = await admin.SendRawAsync(HttpMethod.Get, Base + "/qr");
        none.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Relink_and_log_out_are_carried_out_by_the_server_that_runs_the_session()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);

        using var asked = await admin.SendRawAsync(HttpMethod.Post, Base + "/logout");
        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var logOut = (await ApiClient.ReadAsync<WhatsAppWebCommandDto>(asked, HttpMethod.Post, Base + "/logout"));
        (logOut.Kind, logOut.CompletedAt).ShouldBe((WhatsAppWebCommandKind.LogOut, null));
        asked.Headers.Location.ShouldNotBeNull().OriginalString.ShouldBe($"{Base}/commands/{logOut.Id}");

        var done = await CompletedAsync(admin, logOut.Id);
        done.Succeeded.ShouldBe(true, done.Result);
        (await admin.GetAsync<WhatsAppWebStatusDto>(Base)).LastCommand.ShouldNotBeNull().Id.ShouldBe(logOut.Id);
        (await LoggedOutAsync()).ShouldBeTrue("Logged out, the session stays so until someone asks to link it again.");

        var relink = await admin.PostAsync<WhatsAppWebCommandDto>(Base + "/relink");
        (await CompletedAsync(admin, relink.Id)).Succeeded.ShouldBe(true);
        (await LoggedOutAsync()).ShouldBeFalse();

        using var unknown = await admin.SendRawAsync(HttpMethod.Get, $"{Base}/commands/{Guid.CreateVersion7()}");
        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_test_message_needs_a_number_and_keeps_it_encrypted_until_the_test_is_done()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);

        using (var missing = await admin.SendRawAsync(HttpMethod.Post, Base + "/self-test", new WhatsAppWebTestRequest(null)))
        {
            missing.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        using (var wrong = await admin.SendRawAsync(HttpMethod.Post, Base + "/self-test", new WhatsAppWebTestRequest("not a number")))
        {
            wrong.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        var test = await admin.PostAsync<WhatsAppWebCommandDto>(Base + "/self-test", new WhatsAppWebTestRequest("98765 43210"));
        test.Kind.ShouldBe(WhatsAppWebCommandKind.Test);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var row = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<WhatsAppWebCommand>().AsNoTracking().SingleAsync(c => c.Id == test.Id, Ct);
            if (row.CompletedAt is null)
            {
                row.TestRecipient.ShouldNotBeNull().ShouldNotContain("9876543210", Case.Insensitive, "The number is kept encrypted.");
            }
        }

        // WhatsApp Web is not the provider here: the session's server says so, and forgets the number.
        var done = await CompletedAsync(admin, test.Id);
        done.Succeeded.ShouldBe(false);
        done.Result.ShouldNotBeNull().ShouldContain("not the chosen provider");
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var row = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<WhatsAppWebCommand>().AsNoTracking().SingleAsync(c => c.Id == test.Id, Ct);
            row.TestRecipient.ShouldBeNull();
        }
    }

    [Fact]
    public async Task An_administrator_acknowledges_the_current_statement_and_is_named_with_the_time()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);

        using (var stale = await admin.SendRawAsync(HttpMethod.Post, Base + "/acknowledgement", new WhatsAppWebAcknowledgeRequest("0", true)))
        {
            stale.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        using (var declined = await admin.SendRawAsync(HttpMethod.Post, Base + "/acknowledgement",
            new WhatsAppWebAcknowledgeRequest(WhatsAppWebRisk.StatementVersion, false)))
        {
            declined.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        var before = DateTimeOffset.UtcNow.AddSeconds(-5);
        var acknowledged = await admin.PostAsync<WhatsAppWebAcknowledgementDto>(Base + "/acknowledgement",
            new WhatsAppWebAcknowledgeRequest(WhatsAppWebRisk.StatementVersion, true));
        acknowledged.ShouldSatisfyAllConditions(
            a => a.StatementVersion.ShouldBe(WhatsAppWebRisk.StatementVersion),
            a => a.AcknowledgedBy.ShouldNotBeNull(),
            a => a.AcknowledgedByName.ShouldNotBeNullOrWhiteSpace(),
            a => a.AcknowledgedAt.ShouldBeGreaterThan(before));

        var status = await admin.GetAsync<WhatsAppWebStatusDto>(Base);
        var current = status.Acknowledgement.ShouldNotBeNull();
        (current.StatementVersion, current.AcknowledgedBy, current.AcknowledgedByName)
            .ShouldBe((acknowledged.StatementVersion, acknowledged.AcknowledgedBy, acknowledged.AcknowledgedByName));
        current.AcknowledgedAt.ShouldBe(acknowledged.AcknowledgedAt, TimeSpan.FromMilliseconds(1), "PostgreSQL keeps microseconds.");
    }

    [Fact]
    public async Task Only_administrators_of_integrations_see_or_drive_the_session()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);

        foreach (var (method, path, body) in new (HttpMethod, string, object?)[]
                 {
                     (HttpMethod.Get, Base, null),
                     (HttpMethod.Get, Base + "/qr", null),
                     (HttpMethod.Post, Base + "/relink", null),
                     (HttpMethod.Post, Base + "/logout", null),
                     (HttpMethod.Post, Base + "/self-test", new WhatsAppWebTestRequest("9876543210")),
                     (HttpMethod.Post, Base + "/acknowledgement", new WhatsAppWebAcknowledgeRequest(WhatsAppWebRisk.StatementVersion, true)),
                 })
        {
            using var response = await frontOffice.SendRawAsync(method, path, body);
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{method} {path}");
        }
    }

    private static async Task<T> PublishedAsync<T>(WhatsAppWebStatusBoard board, WhatsAppWebSnapshot snapshot, Func<Task<T>> read, Func<T, bool> shows)
    {
        for (var attempt = 1; ; attempt++)
        {
            await board.PublishAsync("test-node", snapshot, Ct);
            var result = await read();
            if (shows(result) || attempt == 5)
            {
                return result;
            }
        }
    }

    /// <summary>The request once the session's server carried it out: it looks for requests every 15 seconds while idle.</summary>
    private static async Task<WhatsAppWebCommandDto> CompletedAsync(ApiClient admin, Guid id)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(90);
        while (true)
        {
            var command = await admin.GetAsync<WhatsAppWebCommandDto>($"{Base}/commands/{id}");
            if (command.CompletedAt is not null)
            {
                return command;
            }

            DateTimeOffset.UtcNow.ShouldBeLessThan(until, "The server that runs WhatsApp Web did not carry the request out.");
            await Task.Delay(500, Ct);
        }
    }

    private async Task<bool> LoggedOutAsync()
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<WhatsAppWebCommands>().LoggedOutAsync(Ct);
    }
}
