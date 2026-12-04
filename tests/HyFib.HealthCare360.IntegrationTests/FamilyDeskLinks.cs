using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Sharing a patient's records with a family member's portal account at the front desk (MAKER-CHECKER.md, slice 14; FO-1):
/// one code goes to the patient's own number and one to the family member's, and the desk enters both as each reads theirs
/// out. The test server sends no SMS, so both are read from the outbox.
/// </summary>
internal static class FamilyDeskLinks
{
    /// <summary>Sends both codes and enters them: the link the desk makes, in force at once.</summary>
    public static async Task<FamilyLinkCreated> LinkAsync(HospitalServer server, ApiClient staff, Guid patientId, LinkFamilyMemberRequest request)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(staff);
        ArgumentNullException.ThrowIfNull(request);
        var sent = await staff.PostAsync<FamilyDeskCodeSent>($"/api/v1/patients/{patientId}/portal-family", request);
        return await staff.PostAsync<FamilyLinkCreated>(
            $"/api/v1/patients/{patientId}/portal-family/codes/{sent.CodeId}/confirm",
            new ConfirmFamilyLinkRequest(await server.DeskFamilyCodeAsync(patientId), request.ConsentGivenBy, await MemberCodeAsync(server, request.AccountPhone)));
    }

    /// <summary>The last code the front desk had sent to a family member's number (<paramref name="accountPhone"/>), from the outbox.</summary>
    public static async Task<string> MemberCodeAsync(HospitalServer server, string accountPhone) =>
        (await MessagesToAsync(server, accountPhone)).First(d => d.TemplateKey == PortalFamilyService.MemberCodeTemplate).Values["code"];

    /// <summary>The SMS waiting in the outbox for <paramref name="phone"/>, newest first.</summary>
    public static async Task<List<NotificationDelivery>> MessagesToAsync(HospitalServer server, string phone)
    {
        ArgumentNullException.ThrowIfNull(server);
        var to = Phone.Normalize(phone);
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var deliveries = await db.Set<OutboxMessage>().AsNoTracking()
            .Where(m => m.Type == NotificationService.SmsType)
            .OrderByDescending(m => m.CreatedAt)
            .Take(300)
            .ToListAsync(TestContext.Current.CancellationToken);
        return [.. deliveries.Select(m => m.Read<NotificationDelivery>()).Where(d => d.To == to)];
    }
}
