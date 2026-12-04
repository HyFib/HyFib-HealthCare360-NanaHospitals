using HyFib.HealthCare360.Modules.Engagement.Domain;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Platform.Messaging;

namespace HyFib.HealthCare360.Modules.Engagement.Services.Handlers;

/// <summary>
/// Closes a patient's open CRM follow-up calls when the patient is marked deceased (Patients raises
/// <see cref="PatientDeceased"/> in the same transaction), in every facility. Left open, the call centre would ring the family
/// to book a review, or remind them of one (FO-4, as Scheduling ends the bookings). Each is cancelled with
/// <see cref="CancelledReason"/>, and one audit entry names them.
/// </summary>
internal sealed class PatientDeceasedHandler(HospitalDbContext db, IAuditLogger audit) : IDomainEventHandler<PatientDeceased>
{
    public const string FollowUpsClosedAction = "crm.followups_closed_at_death";

    internal const string CancelledReason = "Closed when the patient's death was recorded.";

    public async Task HandleAsync(PatientDeceased deceased, CancellationToken cancellationToken)
    {
        var open = await db.Set<FollowUpTask>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(t => t.PatientId == deceased.PatientId && (t.Status == FollowUpStatus.Open || t.Status == FollowUpStatus.InProgress))
            .ToListAsync(cancellationToken);
        var closed = open.Where(t => t.Cancel(CancelledReason).IsSuccess).Select(t => t.Id).ToList();
        if (closed.Count == 0)
        {
            return;
        }

        audit.Add(new AuditEntry(AuditCategories.Data, FollowUpsClosedAction,
            $"The patient's death was recorded: {closed.Count} open follow-up call(s) closed")
        {
            PatientId = deceased.PatientId,
            EntityType = nameof(Patient),
            EntityId = deceased.PatientId.ToString(),
            Details = new { followUps = closed },
        });
    }
}
