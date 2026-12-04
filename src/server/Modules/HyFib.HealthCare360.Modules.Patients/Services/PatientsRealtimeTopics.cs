using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Platform.Realtime;

namespace HyFib.HealthCare360.Modules.Patients.Services;

/// <summary>Who may follow the Patients module's realtime topics (checked by <see cref="RealtimeTopicAuthorizer"/>).</summary>
internal static class PatientsRealtimeTopics
{
    public static void Register(IServiceCollection services)
    {
        // A patient's record: staff who may read patients (restricted records need restricted access); a portal user
        // only a record the portal shows them (PortalPatientScope).
        services.AddRealtimeTopic(new RealtimeTopicPolicy(
            "patient", RealtimeTopicScope.Record, [PatientsPermissions.Read], PatientAsync, AllowPortal: true));

        // A department's queue: the desk, the doctors' consoles and the waiting-area display of the same facility.
        services.AddRealtimeTopic(new RealtimeTopicPolicy(
            "queue",
            RealtimeTopicScope.Record,
            [PatientsPermissions.QueueManage, PatientsPermissions.QueueDisplay, PatientsPermissions.VisitsRead],
            DepartmentAsync));
    }

    /// <summary>
    /// A portal account follows a patient's topic only while the portal shows it the record, by the rules every portal
    /// request meets (<see cref="PortalPatientScope.CanAccessAsync"/>, as the video waiting room checks them): its own number
    /// once verified, a family link in force (the family member's number proved), and a record in a protected category
    /// only on a number of its own. The account's patient claim is not enough: it is the record the account first signed in
    /// as, which may have moved to another number since (the number now someone else's), or never have been confirmed.
    /// </summary>
    private static async Task<bool> PatientAsync(IServiceProvider services, RealtimeSubscriber subscriber, Guid patientId, CancellationToken ct)
    {
        if (subscriber.IsPortalUser)
        {
            var scope = new PortalPatientScope(services.GetRequiredService<HospitalDbContext>(), new PortalSubscriber(subscriber));
            return await scope.CanAccessAsync(patientId, ct);
        }

        var restricted = await services.GetRequiredService<HospitalDbContext>().Set<Patient>().AsNoTracking()
            .Where(p => p.Id == patientId)
            .Select(p => (bool?)p.IsVip)
            .FirstOrDefaultAsync(ct);
        return restricted switch
        {
            null => false,
            false => true,
            true => subscriber.UserId is { } userId
                    && await services.GetRequiredService<IPermissionService>().HasPermissionAsync(userId, PatientsPermissions.ReadRestricted, ct),
        };
    }

    private static Task<bool> DepartmentAsync(IServiceProvider services, RealtimeSubscriber subscriber, Guid departmentId, CancellationToken ct) =>
        services.GetRequiredService<HospitalDbContext>().Set<Department>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .AnyAsync(d => d.Id == departmentId && d.FacilityId == subscriber.FacilityId, ct);

    /// <summary>
    /// The subscribing portal account as <see cref="ICurrentUser"/>, for <see cref="PortalPatientScope"/>: read from the
    /// connection's own claims (<see cref="RealtimeSubscriber"/>), since a hub invocation has no dependable HttpContext.
    /// </summary>
    private sealed class PortalSubscriber(RealtimeSubscriber subscriber) : ICurrentUser
    {
        public bool IsAuthenticated => true;

        public Guid? UserId => subscriber.UserId;

        public string? UserName => null;

        public string? DisplayName => null;

        public Guid? FacilityId => subscriber.FacilityId;

        public Guid? SessionId => null;

        public Guid? DeviceId => null;

        public Guid? PractitionerId => null;

        public Guid? PatientId => subscriber.PatientId;

        public bool IsPatient => subscriber.IsPortalUser;

        public IReadOnlyCollection<string> Roles => [];

        public string? IpAddress => null;

        public string? CorrelationId => null;
    }
}
