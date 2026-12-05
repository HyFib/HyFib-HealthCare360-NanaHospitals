using HyFib.HealthCare360.Modules.Engagement.Domain;
using HyFib.HealthCare360.Modules.Engagement.Services.Handlers;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Engagement.Services;

/// <summary>What a merge of two patient records does with each record of Engagement's that names a patient (<see cref="IPatientMergeMap"/>).</summary>
internal sealed class EngagementPatientMergeMap : IPatientMergeMap
{
    public void Describe(PatientMergeMap map) =>
        map
            .Moves<CampaignRecipient>(nameof(CampaignRecipient.PatientId), typeof(PatientsMergedHandler))
            .Moves<Complaint>(nameof(Complaint.PatientId), typeof(PatientsMergedHandler))
            .Moves<FeedbackInvitation>(nameof(FeedbackInvitation.PatientId), typeof(PatientsMergedHandler))
            .Moves<FeedbackResponse>(nameof(FeedbackResponse.PatientId), typeof(PatientsMergedHandler))
            .Moves<FollowUpTask>(nameof(FollowUpTask.PatientId), typeof(PatientsMergedHandler))
            .Moves<Lead>(nameof(Lead.ConvertedPatientId), typeof(PatientsMergedHandler))
            .Moves<PatientSpendEntry>(nameof(PatientSpendEntry.PatientId), typeof(PatientsMergedHandler));
}
