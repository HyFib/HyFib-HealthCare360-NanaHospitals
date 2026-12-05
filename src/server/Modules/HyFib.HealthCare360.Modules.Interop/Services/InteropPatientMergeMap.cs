using HyFib.HealthCare360.Modules.Interop.Domain;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Interop.Services;

/// <summary>What a merge of two patient records does with each record of Interop's that names a patient (<see cref="IPatientMergeMap"/>).</summary>
internal sealed class InteropPatientMergeMap : IPatientMergeMap
{
    public void Describe(PatientMergeMap map) =>
        map
            .Keeps<AbdmAbhaVerification>(nameof(AbdmAbhaVerification.PatientId),
                "An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService).")
            .Keeps<AbdmConsent>(nameof(AbdmConsent.PatientId),
                "An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService).")
            .Keeps<AbdmConsentArtefact>(nameof(AbdmConsentArtefact.PatientId),
                "An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService).")
            .Keeps<AbdmConsentRequest>(nameof(AbdmConsentRequest.PatientId),
                "An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService).")
            .Keeps<AbdmDiscovery>(nameof(AbdmDiscovery.PatientId),
                "An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService).")
            .Keeps<AbdmHealthInformationRequest>(nameof(AbdmHealthInformationRequest.PatientId),
                "An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService).")
            .Keeps<AbdmLinkRequest>(nameof(AbdmLinkRequest.PatientId),
                "An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService).")
            .Keeps<AbdmLinkedCareContext>(nameof(AbdmLinkedCareContext.PatientId),
                "A care context linked to the patient's ABHA under its reference number, which their PHR app holds; the export follows the merge link forward.")
            .Keeps<AbdmProfileShare>(nameof(AbdmProfileShare.PatientId),
                "An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService).")
            .Keeps<AbdmReceivedRecord>(nameof(AbdmReceivedRecord.PatientId),
                "An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService).")
            .Keeps<AbdmTransfer>(nameof(AbdmTransfer.PatientId),
                "An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService).")
            .Keeps<SmartAccessToken>(nameof(SmartAccessToken.PatientId),
                "A minutes-long SMART token, refused once its patient is merged (SmartAuthorization).")
            .Keeps<SmartAuthorizationCode>(nameof(SmartAuthorizationCode.PatientId),
                "A single-use, ten-minute SMART code, refused once its patient is merged (SmartAuthorization).");
}
