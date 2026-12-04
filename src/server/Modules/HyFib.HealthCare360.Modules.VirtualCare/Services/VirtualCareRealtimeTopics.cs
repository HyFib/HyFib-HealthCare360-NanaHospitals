using System.Security.Claims;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.VirtualCare.Domain;
using HyFib.HealthCare360.Modules.VirtualCare.Hubs;
using HyFib.HealthCare360.Platform.Realtime;

namespace HyFib.HealthCare360.Modules.VirtualCare.Services;

/// <summary>Who may follow a telehealth session's topic (checked by <see cref="RealtimeTopicAuthorizer"/>).</summary>
internal static class VirtualCareRealtimeTopics
{
    public static void Register(IServiceCollection services) =>
        services.AddRealtimeTopic(new RealtimeTopicPolicy(
            "tele",
            RealtimeTopicScope.Record,
            [VirtualCarePermissions.TelehealthRead, VirtualCarePermissions.TelehealthManage, VirtualCarePermissions.TelehealthConsult],
            SessionAsync,
            AllowPortal: true));

    /// <summary>
    /// Staff follow sessions of their own facility. A portal account follows the sessions of the patients its number reaches
    /// now (<see cref="PortalPatientScope.CanAccessAsync"/>), as joining a call checks it (<see cref="TelehealthHub.JoinAsPatient"/>),
    /// not the patient its token was issued for: that patient may no longer be the account's (a family link revoked, a
    /// number changed), and the account may reach others.
    /// </summary>
    private static async Task<bool> SessionAsync(IServiceProvider services, RealtimeSubscriber subscriber, Guid sessionId, CancellationToken ct)
    {
        var db = services.GetRequiredService<HospitalDbContext>();
        var sessions = db.Set<TelehealthSession>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]);
        if (!subscriber.IsPortalUser)
        {
            return await sessions.AnyAsync(s => s.Id == sessionId && s.FacilityId == subscriber.FacilityId, ct);
        }

        var patientId = await sessions.Where(s => s.Id == sessionId).Select(s => (Guid?)s.PatientId).FirstOrDefaultAsync(ct);
        return patientId is { } id && subscriber.UserId is { } userId
               && await new PortalPatientScope(db, new HubCallerUser(PortalAccount(userId))).CanAccessAsync(id, ct);
    }

    /// <summary>The portal account as <see cref="PortalPatientScope"/> reads it: its user id, as a patient.</summary>
    private static ClaimsPrincipal PortalAccount(Guid userId) => new(new ClaimsIdentity(
        [new Claim(HcClaims.UserId, userId.ToString()), new Claim(HcClaims.UserType, HcClaims.PatientType)], "realtime"));
}
