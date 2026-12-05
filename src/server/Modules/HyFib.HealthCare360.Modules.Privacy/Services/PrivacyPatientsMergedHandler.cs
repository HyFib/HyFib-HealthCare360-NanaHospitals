using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Privacy.Domain;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Messaging;

namespace HyFib.HealthCare360.Modules.Privacy.Services;

/// <summary>
/// The duplicate's data protection records go to the record kept when two records are merged, in the merge's transaction
/// (review of 4 December 2026). Before, they stayed on the merged-away UHID, which these services refuse
/// (<see cref="NomineeService"/>, <see cref="DataRequestService"/>): the patient's nominee, a parent's verified consent for a
/// child, a consent manager's artefacts and an open request about their data were lost to the record kept.
/// <para>
/// A patient has one nominee and one verified guardian consent. When the record kept has its own, it stands, and the
/// duplicate's stays with the duplicate, as a record of what was given; the audit says so
/// (<see cref="RecordsMovedAction"/>), for the data protection officer to confirm with the patient.
/// </para>
/// </summary>
internal sealed class PrivacyPatientsMergedHandler(HospitalDbContext db, IAuditLogger audit) : IDomainEventHandler<PatientsMerged>
{
    public const string RecordsMovedAction = "privacy.records_moved";

    public async Task HandleAsync(PatientsMerged merged, CancellationToken cancellationToken)
    {
        var ct = cancellationToken;
        var from = merged.SourcePatientId;
        var to = merged.TargetPatientId;

        var artefacts = await db.Set<ConsentArtefact>().IgnoreQueryFilters().Where(a => a.PatientId == from).ToListAsync(ct);
        artefacts.ForEach(a => a.PatientId = to);
        var requests = await db.Set<DataRequest>().IgnoreQueryFilters().Where(r => r.PatientId == from).ToListAsync(ct);
        requests.ForEach(r => r.PatientId = to);

        // One nominee and one verified guardian consent per patient (their unique indexes): the record kept's stands.
        var keptNominee = await db.Set<Nominee>().AnyAsync(n => n.PatientId == to, ct);
        var nominees = await db.Set<Nominee>().IgnoreQueryFilters()
            .Where(n => n.PatientId == from && (n.IsDeleted || !keptNominee))
            .ToListAsync(ct);
        nominees.ForEach(n => n.PatientId = to);
        var nomineeLeft = keptNominee && await db.Set<Nominee>().AnyAsync(n => n.PatientId == from, ct);

        var keptGuardian = await db.Set<GuardianConsent>().AnyAsync(c => c.PatientId == to && c.Status == GuardianConsentStatus.Verified, ct);
        var consents = await db.Set<GuardianConsent>().IgnoreQueryFilters()
            .Where(c => c.PatientId == from && (c.IsDeleted || c.Status != GuardianConsentStatus.Verified || !keptGuardian))
            .ToListAsync(ct);
        consents.ForEach(c => c.PatientId = to);
        var guardianLeft = keptGuardian && await db.Set<GuardianConsent>().AnyAsync(c => c.PatientId == from && c.Status == GuardianConsentStatus.Verified, ct);

        if (artefacts.Count + requests.Count + nominees.Count + consents.Count == 0 && !nomineeLeft && !guardianLeft)
        {
            return;
        }

        audit.Add(new AuditEntry(AuditCategories.Data, RecordsMovedAction,
            $"Merge moved {artefacts.Count} consent artefact(s), {requests.Count} data request(s), {nominees.Count} nominee record(s) and "
            + $"{consents.Count} guardian consent(s) to the surviving record"
            + (nomineeLeft ? "; the duplicate's nominee was left with it, as the surviving record has its own" : string.Empty)
            + (guardianLeft ? "; the duplicate's verified guardian consent was left with it, as the surviving record has its own" : string.Empty))
        {
            PatientId = to,
            EntityType = nameof(Patient),
            EntityId = to.ToString(),
            Severity = nomineeLeft || guardianLeft ? AuditSeverity.Warning : AuditSeverity.Info,
            Details = new { mergedFrom = from, nomineeLeft, guardianLeft },
        });
    }
}
