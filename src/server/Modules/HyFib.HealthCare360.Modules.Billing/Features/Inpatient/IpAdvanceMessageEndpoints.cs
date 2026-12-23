using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.Billing.Features.Inpatient;

/// <summary>
/// /api/v1/billing/ip-advances/messages — the advance receipts waiting to go on WhatsApp: the list, and sending or holding
/// each one (<see cref="AdvanceMessageService"/>).
/// </summary>
internal static class IpAdvanceMessageEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/billing/ip-advances/messages").WithTags("Billing - In-patient")
            .RequirePermission(BillingPermissions.AdvancesSend)
            .RequireFeature(FeatureKeys.Billing);
        group.MapGet("/", List);
        group.MapPost("/send", Send).WithValidation<SendAdvanceMessagesRequest>();
        group.MapPost("/{receiptId:guid}/hold", Hold).WithValidation<HoldAdvanceMessageRequest>();
        group.MapPut("/interval", SetInterval).WithValidation<AdvanceMessageIntervalRequest>().FirstSaveCreates();
    }

    private static async Task<IResult> List(
        [AsParameters] PageQuery query, AdvanceMessageStatus? status, HospitalDbContext db, AdvanceMessageService messages, IStayDetailsSource stays,
        PatientAccessGuard guard, IAuditLogger audit, ICurrentUser currentUser, CancellationToken ct)
    {
        var wanted = status ?? AdvanceMessageStatus.Waiting;
        var listed = db.Set<AdvanceMessage>().AsNoTracking().Where(m => m.Status == wanted);

        // What waits is worked through from the oldest; what was decided is looked up from the newest.
        listed = wanted == AdvanceMessageStatus.Waiting ? listed.OrderBy(m => m.CreatedAt) : listed.OrderByDescending(m => m.DecidedAt);
        var page = await listed.ToPagedResultAsync(query.ToRequest(), ct);
        var ids = page.Items.Select(m => m.ReceiptId).ToList();
        var receipts = await db.Set<Receipt>().AsNoTracking().Include(r => r.Payments).Where(r => ids.Contains(r.Id)).ToListAsync(ct);
        var advances = (await IpAdvanceEndpoints.ItemsAsync(receipts, db, stays, guard, ct)).ToDictionary(a => a.Id);
        var patientIds = receipts.Select(r => r.PatientId).Distinct().ToList();
        var phones = await db.Set<Patient>().AsNoTracking().Where(p => patientIds.Contains(p.Id)).Select(p => new { p.Id, p.Phone }).ToDictionaryAsync(p => p.Id, p => p.Phone, ct);
        await audit.WriteAsync(new AuditEntry(AuditCategories.PhiAccess, "ip_advance_message.listed", "Listed IP advance receipts for WhatsApp")
        {
            Details = new { status = wanted.ToString(), page = page.Page, matched = page.TotalCount, shown = patientIds },
        }, ct);
        var items = page.Items.Select(m =>
        {
            var advance = advances[m.ReceiptId];
            return new IpAdvanceMessageItem(
                advance, phones.GetValueOrDefault(advance.PatientId) is { } phone ? Phone.Mask(phone) : null,
                m.TakenBy is not null && m.TakenBy == currentUser.UserId, m.HeldReason, m.DecidedAt, m.DecidedByName);
        });
        return TypedResults.Ok(new IpAdvanceMessageList(
            [.. items], page.Page, page.PageSize, page.TotalCount,
            await messages.InUseAsync(currentUser.FacilityId, null, ct), await messages.EveryMinutesAsync(currentUser.FacilityId, ct),
            await SettingVersions.OfAsync(db, AdvanceMessageService.EveryMinutesSetting, currentUser.FacilityId, ct)));
    }

    private static async Task<IResult> Send(SendAdvanceMessagesRequest request, AdvanceMessageService messages, CancellationToken ct)
    {
        var (sent, notSent) = await messages.SendAsync(request.ReceiptIds, ct);
        return TypedResults.Ok(new AdvanceMessagesSent(sent, notSent));
    }

    private static async Task<IResult> Hold(Guid receiptId, HoldAdvanceMessageRequest request, AdvanceMessageService messages, CancellationToken ct) =>
        (await messages.HoldAsync(receiptId, request.Reason, ct)).ToNoContent();

    private static async Task<IResult> SetInterval(AdvanceMessageIntervalRequest request, AdvanceMessageService messages, CancellationToken ct)
    {
        await messages.SetEveryMinutesAsync(request.EveryMinutes, request.Version, ct);
        return TypedResults.NoContent();
    }
}
