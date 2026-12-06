using System.Globalization;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Domain.Safety;
using HyFib.HealthCare360.Modules.Clinical.Features.Prescriptions;
using HyFib.HealthCare360.Modules.Clinical.Features.Vitals;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A dose per kilogram is worked out from the weight last recorded with the patient's vitals (review medication-safety-1).
/// "75 mg/kg" was read as 75 mg, so a child's 75 mg/kg four times a day, 6000 mg a day at 20 kg, passed paracetamol's maximum
/// of 4000 as 300 mg. A reading marked entered in error is not the patient's weight; with no weight, the dose is reported as
/// not verified, and the doctor is told to weigh the patient.
/// </summary>
public sealed class DosePerKilogramTests(HospitalServer server)
{
    private const string Prescriptions = "/api/v1/clinical/prescriptions";

    private const string NoWeight = "no weight is recorded for the patient";

    [Fact]
    public async Task A_dose_per_kilogram_is_checked_against_the_last_weight_recorded_and_not_one_entered_in_error()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(await server.SignInAsync(HospitalServer.Users.FrontOffice));
        var syrup = (await doctor.GetAsync<List<PrescribableDrug>>("/api/v1/emr/drugs?search=Paracetamol")).Single(d => d.Code == "DRG-PCMSUS");

        // 75 mg/kg four times a day: 3000 mg a day at 10 kg, within paracetamol's 4000; 6000 mg at 20 kg, above it.
        var draft = await doctor.PostAsync<PrescriptionDto>(Prescriptions, new CreatePrescriptionRequest(
            patient.Id, EncounterId: null, VisitId: null, AdmissionId: null, IsInpatient: false, PractitionerId: null, Notes: null, Advice: null,
            RefillsAllowed: 0,
            [
                new PrescriptionItemRequest(
                    syrup.Id, syrup.Name, syrup.GenericName, syrup.Strength, syrup.DosageForm, Route: "Oral", Dose: "75 mg/kg", DoseFrequency.QID,
                    CustomFrequency: null, DosesPerDay: null, DurationDays: 3, Quantity: 1, Instructions: null, syrup.IsControlled,
                    syrup.ControlledSchedule),
            ]));
        async Task<List<SafetyAlert>> DoseAlertsAsync() =>
            [.. (await doctor.PostAsync<SafetyCheckResponse>($"{Prescriptions}/{draft.Id}/check")).Alerts
                .Where(a => a.Kind is SafetyAlertKind.MaxDose or SafetyAlertKind.DoseUnverified)];

        // No weight is recorded yet: the dose is not verified, and the doctor is told to weigh the patient.
        var unweighed = (await DoseAlertsAsync()).ShouldHaveSingleItem();
        unweighed.Kind.ShouldBe(SafetyAlertKind.DoseUnverified);
        unweighed.Message.ShouldContain(NoWeight);

        var now = DateTimeOffset.UtcNow;
        var ten = await WeighAsync(nurse, patient.Id, 10m, now.AddMinutes(-2));
        var twenty = await WeighAsync(nurse, patient.Id, 20m, now.AddMinutes(-1));

        // The last weight, 20 kg: above the maximum, with the weight and the day it was taken.
        var heavy = (await DoseAlertsAsync()).ShouldHaveSingleItem();
        heavy.Kind.ShouldBe(SafetyAlertKind.MaxDose);
        heavy.IsBlocking.ShouldBeTrue();
        heavy.Detail.ShouldBe($"{syrup.Name}: 6000 mg/day (75 mg/kg × 20 kg, weighed on {Day(twenty.RecordedAt)})");

        // 20 kg was another child's: entered in error, the weight is 10 kg again, and the dose is within the maximum.
        await nurse.PostAsync<VitalsDto>($"/api/v1/emr/vitals/{twenty.Id}/entered-in-error", new EnteredInErrorRequest("Another child's weight"));
        (await DoseAlertsAsync()).ShouldBeEmpty();

        // With 10 kg entered in error too, no weight is left.
        await nurse.PostAsync<VitalsDto>($"/api/v1/emr/vitals/{ten.Id}/entered-in-error", new EnteredInErrorRequest("The scale was not zeroed"));
        (await DoseAlertsAsync()).ShouldHaveSingleItem().Message.ShouldContain(NoWeight);
    }

    private static Task<VitalsDto> WeighAsync(ApiClient nurse, Guid patientId, decimal kg, DateTimeOffset at) =>
        nurse.PostAsync<VitalsDto>($"/api/v1/emr/patients/{patientId}/vitals", new RecordVitalsRequest(
            null, at, null, TemperatureUnit.Celsius, null, null, null, null, null, false, null, kg, null, null, GlucoseTiming.Random, null, null));

    /// <summary>The day, in India, of <paramref name="at"/>, as the check writes it.</summary>
    private static string Day(DateTimeOffset at) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, HospitalTimeZone.Zone).DateTime).ToString("d MMM yyyy", CultureInfo.InvariantCulture);
}
