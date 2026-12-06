using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Files;

namespace HyFib.HealthCare360.Modules.Patients.Services;

/// <summary>What a merge of two patient records does with each record of Patients's that names a patient (<see cref="IPatientMergeMap"/>).</summary>
internal sealed class PatientsPatientMergeMap : IPatientMergeMap
{
    public void Describe(PatientMergeMap map) =>
        map
            .Keeps<BreakGlassAccess>(nameof(BreakGlassAccess.PatientId),
                "An audited emergency opening of that record by one user: a record of access to it, not of the patient's care.")
            .Keeps<DowntimeNumber>(nameof(DowntimeNumber.PatientId),
                "A number of a paper downtime block: the register of what was issued, and for which record it was entered.")
            .Keeps<DowntimeUhid>(nameof(DowntimeUhid.PatientId),
                "The UHID issued on paper for that record: the duplicate's own number.")
            .Keeps<PortalFamilyCode>(nameof(PortalFamilyCode.PatientId),
                "A minutes-long code for a family member, left to expire.")
            .Keeps<PortalLink>(nameof(PortalLink.PatientId),
                "A seven-day link to the portal sent to the record's number, no longer honoured once the record is merged.")
            .Moves<Enquiry>(nameof(Enquiry.PatientId), typeof(PatientRegistrationService))
            .Moves<PatientConsent>(nameof(PatientConsent.PatientId), typeof(PatientRegistrationService))
            .Moves<PatientDocument>(nameof(PatientDocument.PatientId), typeof(PatientRegistrationService))
            .Moves<PatientIdentityCheck>(nameof(PatientIdentityCheck.PatientId), typeof(PatientRegistrationService))
            .Moves<PatientPhoneChange>(nameof(PatientPhoneChange.PatientId), typeof(PatientRegistrationService))
            .Moves<PortalFamilyLink>(nameof(PortalFamilyLink.PatientId), typeof(PatientRegistrationService))
            .Moves<QueueToken>(nameof(QueueToken.PatientId), typeof(PatientRegistrationService))
            .Moves<StoredFile>(nameof(StoredFile.PatientId), typeof(PatientRegistrationService))
            .Moves<Visit>(nameof(Visit.PatientId), typeof(PatientRegistrationService))
            .Moves<VisitJourneyOverride>(nameof(VisitJourneyOverride.PatientId), typeof(PatientRegistrationService))
            .Moves<VisitorPass>(nameof(VisitorPass.PatientId), typeof(PatientRegistrationService));
}
