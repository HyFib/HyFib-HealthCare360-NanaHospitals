using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Notifications;

namespace HyFib.HealthCare360.Platform.Contracts;

/// <summary>What a merge of two patient records does with each record of the platform's that names a patient (<see cref="IPatientMergeMap"/>).</summary>
internal sealed class PlatformPatientMergeMap : IPatientMergeMap
{
    public void Describe(PatientMergeMap map) =>
        map
            .Keeps<ApprovalRequest>(nameof(ApprovalRequest.PatientId),
                "A decision asked for about that record (the merge itself among them), kept as it was asked.")
            .Keeps<AuditEvent>(nameof(AuditEvent.PatientId),
                "The audit trail: append-only and hash-chained. The merge's own entry names both records.")
            .Keeps<NotificationLog>(nameof(NotificationLog.PatientId),
                "A log of messages as they were sent to that UHID's contacts, with their delivery receipts.")
            .Keeps<User>(nameof(User.PatientId),
                "A portal account's patient is followed forward at sign-in (PortalAccountPatient.FollowAsync).")
            .Keeps<WhatsAppOptIn>(nameof(WhatsAppOptIn.PatientId),
                "Consent to WhatsApp reminders goes by phone number; the patient is noted for context only.")
            .Keeps<WitnessConfirmation>(nameof(WitnessConfirmation.PatientId),
                "Who witnessed what, for the record it was used for within minutes of being given.");
}
