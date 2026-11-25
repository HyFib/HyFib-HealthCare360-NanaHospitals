using HyFib.HealthCare360.SharedKernel;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// An admission id a request names beside a patient is stored only when it is that patient's own stay, and in the facility
/// asked for (<see cref="StayOwnership.Refusal"/>): an order, a prescription or an encounter naming another patient's stay
/// would put the work and its charge on someone else's bill.
/// </summary>
public sealed class StayOwnershipTests
{
    private static readonly Guid Ravi = Guid.Parse("0192a000-0000-7000-8000-00000000f901");
    private static readonly Guid Meena = Guid.Parse("0192a000-0000-7000-8000-00000000f902");
    private static readonly Guid Theni = Guid.Parse("0192a000-0000-7000-8000-00000000f9f1");
    private static readonly Guid Annexe = Guid.Parse("0192a000-0000-7000-8000-00000000f9f2");

    private static StaySummary Stay(Guid patientId, Guid facilityId) =>
        new(Guid.Parse("0192a000-0000-7000-8000-00000000f9a1"), "NHIP26000042", patientId, StayStatus.Open) { FacilityId = facilityId };

    [Fact]
    public void The_patients_own_stay_in_the_facility_is_accepted()
    {
        StayOwnership.Refusal(Stay(Ravi, Theni), Ravi, Theni).ShouldBeNull();
        StayOwnership.Refusal(Stay(Ravi, Annexe), Ravi).ShouldBeNull("no facility asked for");
    }

    [Fact]
    public void Another_patients_stay_is_a_field_error_on_admission_id_and_is_not_named_back()
    {
        var refusal = StayOwnership.Refusal(Stay(Meena, Theni), Ravi, Theni).ShouldNotBeNull();

        refusal.Type.ShouldBe(ErrorType.Validation);
        refusal.Fields.ShouldNotBeNull().Keys.ShouldBe(["admissionId"]);
        refusal.Message.ShouldNotContain("NHIP26000042", Case.Sensitive);
    }

    [Fact]
    public void An_admission_nobody_has_is_a_field_error_on_admission_id() =>
        StayOwnership.Refusal(null, Ravi, Theni).ShouldNotBeNull().Fields.ShouldNotBeNull().Keys.ShouldBe(["admissionId"]);

    [Fact]
    public void A_stay_of_another_facility_is_a_field_error_on_admission_id()
    {
        var refusal = StayOwnership.Refusal(Stay(Ravi, Annexe), Ravi, Theni).ShouldNotBeNull();

        refusal.Fields.ShouldNotBeNull().Keys.ShouldBe(["admissionId"]);
        refusal.Message.ShouldContain("another facility");
    }
}
