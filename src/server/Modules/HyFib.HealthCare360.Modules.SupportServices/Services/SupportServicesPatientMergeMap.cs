using HyFib.HealthCare360.Modules.SupportServices.Domain.Ambulance;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Canteen;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Cssd;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Dietary;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Mortuary;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.SupportServices.Services;

/// <summary>What a merge of two patient records does with each record of SupportServices's that names a patient (<see cref="IPatientMergeMap"/>).</summary>
internal sealed class SupportServicesPatientMergeMap : IPatientMergeMap
{
    public void Describe(PatientMergeMap map) =>
        map
            .Moves<AmbulanceTrip>(nameof(AmbulanceTrip.PatientId), typeof(SupportServicesPatientsMergedHandler))
            .Moves<BodyRecord>(nameof(BodyRecord.PatientId), typeof(SupportServicesPatientsMergedHandler))
            .Moves<CanteenSale>(nameof(CanteenSale.PatientId), typeof(SupportServicesPatientsMergedHandler))
            .Moves<DietOrder>(nameof(DietOrder.PatientId), typeof(SupportServicesPatientsMergedHandler))
            .Moves<PlannedMeal>(nameof(PlannedMeal.PatientId), typeof(SupportServicesPatientsMergedHandler))
            .Moves<RoomOrder>(nameof(RoomOrder.PatientId), typeof(SupportServicesPatientsMergedHandler))
            .Moves<SetIssue>(nameof(SetIssue.PatientId), typeof(SupportServicesPatientsMergedHandler));
}
