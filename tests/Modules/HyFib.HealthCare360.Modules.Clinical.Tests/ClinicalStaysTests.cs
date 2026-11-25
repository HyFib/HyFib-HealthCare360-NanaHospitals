using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Platform.Contracts;
using NSubstitute;

namespace HyFib.HealthCare360.Modules.Clinical.Tests;

/// <summary>
/// The stay a Clinical request names beside a patient (<see cref="ClinicalStays"/>, from Inpatient's directory): an order or
/// a prescription goes only on the patient's own stay, in the user's facility, while it goes on; an encounter only on the
/// patient's own stay. ClinicalOrderService.PlaceAsync, PrescriptionService.CreateAsync and EncounterService.StartAsync ask it
/// before anything is stored; IpStayCheckTests (integration tests) runs it over the API.
/// </summary>
public sealed class ClinicalStaysTests
{
    private static readonly Guid Ravi = Guid.Parse("0192a000-0000-7000-8000-00000000fa01");
    private static readonly Guid Meena = Guid.Parse("0192a000-0000-7000-8000-00000000fa02");
    private static readonly Guid Theni = Guid.Parse("0192a000-0000-7000-8000-00000000faf1");
    private static readonly Guid AdmissionId = Guid.Parse("0192a000-0000-7000-8000-00000000faa1");

    private static IAdmissionDirectory Directory(StaySummary? stay)
    {
        var directory = Substitute.For<IAdmissionDirectory>();
        directory.FindAsync(AdmissionId, Arg.Any<CancellationToken>()).Returns(stay);
        return directory;
    }

    private static StaySummary Stay(Guid patientId, StayStatus status = StayStatus.Open) =>
        new(AdmissionId, "NHIP26000042", patientId, status) { FacilityId = Theni };

    [Fact]
    public async Task No_admission_named_asks_nothing()
    {
        var directory = Directory(null);

        (await ClinicalStays.RefusalAsync(directory, null, Ravi, Theni, mustGoOn: true, "ordered", TestContext.Current.CancellationToken)).ShouldBeNull();
        await directory.DidNotReceiveWithAnyArgs().FindAsync(default, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task The_patients_own_open_stay_is_accepted() =>
        (await ClinicalStays.RefusalAsync(Directory(Stay(Ravi)), AdmissionId, Ravi, Theni, mustGoOn: true, "prescribed", TestContext.Current.CancellationToken)).ShouldBeNull();

    [Fact]
    public async Task A_lab_order_or_prescription_for_one_patient_naming_anothers_stay_is_refused()
    {
        var refusal = await ClinicalStays.RefusalAsync(Directory(Stay(Meena)), AdmissionId, Ravi, Theni, mustGoOn: true, "prescribed", TestContext.Current.CancellationToken);

        refusal.ShouldNotBeNull().Fields.ShouldNotBeNull().Keys.ShouldBe(["admissionId"]);
    }

    [Fact]
    public async Task An_admission_nobody_has_is_refused() =>
        (await ClinicalStays.RefusalAsync(Directory(null), AdmissionId, Ravi, Theni, mustGoOn: true, "ordered", TestContext.Current.CancellationToken))
            .ShouldNotBeNull().Fields.ShouldNotBeNull().Keys.ShouldBe(["admissionId"]);

    [Theory]
    [InlineData(StayStatus.Discharged, "admission.closed")]
    [InlineData(StayStatus.Cancelled, "admission.cancelled")]
    public async Task A_prescription_takes_no_stay_that_has_ended(StayStatus status, string code)
    {
        var refusal = await ClinicalStays.RefusalAsync(Directory(Stay(Ravi, status)), AdmissionId, Ravi, Theni, mustGoOn: true, "prescribed", TestContext.Current.CancellationToken);

        refusal.ShouldNotBeNull().Code.ShouldBe(code);
        refusal.Message.ShouldContain("prescribed");
    }

    [Fact]
    public async Task A_record_of_the_stay_may_follow_a_stay_that_has_ended() =>
        (await ClinicalStays.RefusalAsync(Directory(Stay(Ravi, StayStatus.Discharged)), AdmissionId, Ravi, null, mustGoOn: false, "recorded", TestContext.Current.CancellationToken)).ShouldBeNull();

    [Fact]
    public async Task A_stay_of_another_facility_takes_no_order()
    {
        var annexe = Stay(Ravi) with { FacilityId = Guid.Parse("0192a000-0000-7000-8000-00000000faf2") };

        (await ClinicalStays.RefusalAsync(Directory(annexe), AdmissionId, Ravi, Theni, mustGoOn: false, "ordered", TestContext.Current.CancellationToken))
            .ShouldNotBeNull().Fields.ShouldNotBeNull().Keys.ShouldBe(["admissionId"]);
    }
}
