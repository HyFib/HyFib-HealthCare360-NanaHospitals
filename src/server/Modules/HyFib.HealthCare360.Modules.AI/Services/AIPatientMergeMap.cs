using HyFib.HealthCare360.Modules.AI.Domain;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.AI.Services;

/// <summary>What a merge of two patient records does with each record of AI's that names a patient (<see cref="IPatientMergeMap"/>).</summary>
internal sealed class AIPatientMergeMap : IPatientMergeMap
{
    public void Describe(PatientMergeMap map) =>
        map
            .Keeps<AiUsage>(nameof(AiUsage.PatientId),
                "A log of what an AI call cost and for whom, kept as it was made.");
}
