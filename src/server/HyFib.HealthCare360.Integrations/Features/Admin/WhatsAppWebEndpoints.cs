using HyFib.HealthCare360.Integrations.Domain;
using HyFib.HealthCare360.Integrations.WhatsApp;
using HyFib.HealthCare360.Integrations.WhatsApp.Web;

namespace HyFib.HealthCare360.Integrations.Features.Admin;

/// <summary>
/// /api/v1/admin/integrations/whatsapp-web — the WhatsApp Web provider's panel (WAW-08): its state, the QR code to link
/// the hospital's WhatsApp Business app, relink and log out, a test message, and the acknowledgement of its risks. The
/// session runs on the server that runs the background jobs: these endpoints read what it published and leave it
/// requests (<see cref="WhatsAppWebCommands"/>), so they answer the same on every server. The provider is chosen in the
/// WhatsApp settings, as any provider is.
/// </summary>
internal static class WhatsAppWebEndpoints
{
    public const string Base = "/api/v1/admin/integrations/whatsapp-web";

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Base)
            .WithTags("Administration")
            .RequirePermission(PlatformPermissions.IntegrationsManage);

        group.MapGet("/", Status);
        group.MapGet("/qr", Qr);
        group.MapPost("/relink", (WhatsAppWebCommands commands, CancellationToken ct) => RequestAsync(commands, WhatsAppWebCommandKind.Relink, null, ct));
        group.MapPost("/logout", (WhatsAppWebCommands commands, CancellationToken ct) => RequestAsync(commands, WhatsAppWebCommandKind.LogOut, null, ct));
        group.MapPost("/self-test", Test).WithValidation<WhatsAppWebTestRequest>();
        group.MapGet("/commands/{id:guid}", Command);
        group.MapPost("/acknowledgement", Acknowledge).WithValidation<WhatsAppWebAcknowledgeRequest>();
    }

    private static async Task<IResult> Status(
        IntegrationSettingsReader settings, WhatsAppWebStatusBoard board, IWhatsAppWebAcknowledgements acknowledgements, HospitalDbContext db,
        CancellationToken ct)
    {
        var config = await settings.ReadForAllFacilitiesAsync<WhatsAppSettings, WhatsAppSecrets>(IntegrationNames.WhatsApp, requireEnabled: true, ct);
        var web = config.Settings?.Web ?? new WhatsAppWebSettings();
        var published = await board.ReadAsync(ct);
        var acknowledgement = await acknowledgements.CurrentAsync(ct);
        var last = await db.Set<WhatsAppWebCommand>().AsNoTracking()
            .Where(c => c.Kind != WhatsAppWebCommandKind.Test)
            .OrderByDescending(c => c.CreatedAt)
            .FirstOrDefaultAsync(ct);
        var status = published?.Status;
        var live = published?.Live == true;
        return TypedResults.Ok(new WhatsAppWebStatusDto(
            config.ActiveProvider == ProviderKeys.WhatsAppWeb,
            status?.State ?? "NotRunning",
            status?.StateSince,
            status?.Detail,
            live,
            status?.Node,
            live && status?.Qr is not null,
            status?.SentToday ?? 0,
            status?.LastSentAt,
            new WhatsAppWebLimitsDto(
                (int)web.MinimumInterval.TotalSeconds, (int)web.Jitter.TotalSeconds, web.Cap, web.RecipientCap, (int)web.AlertAfter.TotalMinutes, web.ScanForOptOuts),
            string.IsNullOrWhiteSpace(web.Selectors?.Version) ? WhatsAppWebSelectors.ShippedVersion : web.Selectors.Version,
            WhatsAppWebSelectors.ShippedVersion,
            WhatsAppWebRisk.Statement,
            WhatsAppWebRisk.StatementVersion,
            acknowledgement is null ? null : ToDto(acknowledgement),
            last is null ? null : ToDto(last)));
    }

    /// <summary>The QR code while the session waits to be linked and a server runs it; 404 otherwise.</summary>
    private static async Task<IResult> Qr(WhatsAppWebStatusBoard board, CancellationToken ct) =>
        await board.ReadAsync(ct) is ({ Qr: { } image } status, true)
            ? TypedResults.Ok(new WhatsAppWebQrDto(image, status.QrExpiresAt))
            : Error.NotFound("WhatsApp Web QR code").ToProblem();

    private static Task<IResult> Test(WhatsAppWebTestRequest request, WhatsAppWebCommands commands, CancellationToken ct) =>
        RequestAsync(commands, WhatsAppWebCommandKind.Test, Phone.Normalize(request.Phone!), ct);

    private static async Task<IResult> RequestAsync(WhatsAppWebCommands commands, WhatsAppWebCommandKind kind, string? phone, CancellationToken ct)
    {
        var command = await commands.RequestAsync(kind, phone, ct);
        return TypedResults.Accepted($"{Base}/commands/{command.Id}", ToDto(command));
    }

    private static async Task<IResult> Command(Guid id, WhatsAppWebCommands commands, CancellationToken ct) =>
        await commands.FindAsync(id, ct) is { } command ? TypedResults.Ok(ToDto(command)) : Error.NotFound("WhatsApp Web request", id).ToProblem();

    private static async Task<IResult> Acknowledge(
        WhatsAppWebAcknowledgeRequest request, HospitalDbContext db, ICurrentUser user, TimeProvider time, CancellationToken ct)
    {
        var acknowledgement = new WhatsAppWebAcknowledgement
        {
            StatementVersion = WhatsAppWebRisk.StatementVersion,
            AcknowledgedBy = user.UserId,
            AcknowledgedByName = IntegrationTrace.Truncate(user.DisplayName ?? user.UserName, 200) ?? "Unknown",
            AcknowledgedAt = time.GetUtcNow(),
        };
        db.Set<WhatsAppWebAcknowledgement>().Add(acknowledgement);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(ToDto(acknowledgement));
    }

    private static WhatsAppWebAcknowledgementDto ToDto(WhatsAppWebAcknowledgement a) => new(a.StatementVersion, a.AcknowledgedBy, a.AcknowledgedByName, a.AcknowledgedAt);

    private static WhatsAppWebCommandDto ToDto(WhatsAppWebCommand c) => new(c.Id, c.Kind, c.CreatedAt, c.CompletedAt, c.Succeeded, c.Result);
}
