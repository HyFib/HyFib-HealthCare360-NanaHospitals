using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Domain.Safety;
using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Clinical.Tests;

/// <summary>
/// A prescription in the name of a doctor whose medical council registration has lapsed is stopped as any blocking alert
/// stops it: the alert names the registration and when it expired, the override (a clinical reason) takes it, and each line
/// signed over it carries it to the pharmacy. A ward medication order in that doctor's name gets the same alert.
/// </summary>
public sealed class PrescriberRegistrationCheckTests
{
    private static readonly LapsedRegistration Lapsed = new("Tamil Nadu Medical Council", "54321", new DateOnly(2026, 10, 15));

    private static SafetyDrug Drug(string name, string generic) =>
        new(Guid.CreateVersion7(), name, generic, "500 mg", "Oral", "1 tab", DoseFrequency.TDS, null, null, false);

    private static SafetyCheckResult Check(IReadOnlyList<SafetyDrug> items, IReadOnlyList<SafetyAllergy>? allergies = null) =>
        PrescriptionSafetyChecker.Check(new SafetyCheckInput(items, [], allergies ?? [], [], []));

    [Fact]
    public void A_prescription_in_the_name_of_a_doctor_whose_registration_has_lapsed_is_blocked()
    {
        var paracetamol = Drug("Paracetamol 500", "Paracetamol");
        var clean = Check([paracetamol]);
        clean.IsBlocked.ShouldBeFalse();

        var result = PrescriberRegistrationCheck.With(clean, PrescriberRegistrationCheck.Alert("Dr. Arun Kumar", Lapsed, [paracetamol.Id]));

        result.IsBlocked.ShouldBeTrue();
        var alert = result.BlockingAlerts.ShouldHaveSingleItem();
        (alert.Kind, alert.Severity, alert.IsBlocking).ShouldBe((SafetyAlertKind.Registration, SafetyAlertSeverity.Major, true));
        alert.Message.ShouldBe("REGISTRATION: Dr. Arun Kumar's Tamil Nadu Medical Council registration no. 54321 expired on 15 Oct 2026, and no renewal is on record.");
        alert.ItemIds.ShouldBe([paracetamol.Id]);
    }

    [Fact]
    public void The_registration_alert_comes_first_and_every_other_finding_stays()
    {
        var amoxicillin = Drug("Amoxicillin 500", "Amoxicillin");
        var withAllergy = Check([amoxicillin], [new SafetyAllergy("Amoxicillin", AllergyType.Drug, AllergySeverity.Moderate, "rash")]);

        var result = PrescriberRegistrationCheck.With(withAllergy, PrescriberRegistrationCheck.Alert("Dr. Arun Kumar", Lapsed, [amoxicillin.Id]));

        result.Alerts.Select(a => a.Kind).ShouldBe([SafetyAlertKind.Registration, SafetyAlertKind.Allergy]);
        result.BlockingAlerts.Count.ShouldBe(2);
    }

    [Fact]
    public void Without_a_lapsed_registration_the_check_is_as_it_was()
    {
        var clean = Check([Drug("Paracetamol 500", "Paracetamol")]);

        PrescriberRegistrationCheck.With(clean, null).Alerts.ShouldBe(clean.Alerts);
    }

    [Fact]
    public void Each_line_signed_over_it_carries_it_to_the_pharmacy()
    {
        var paracetamol = Drug("Paracetamol 500", "Paracetamol");
        var cetirizine = Drug("Cetirizine 10", "Cetirizine");

        var overridden = PrescriptionService.OverriddenAlerts([PrescriberRegistrationCheck.Alert("Dr. Arun Kumar", Lapsed, [paracetamol.Id, cetirizine.Id])]);

        overridden.Keys.ShouldBe([paracetamol.Id, cetirizine.Id], ignoreOrder: true);
        overridden.Values.ShouldAllBe(text => text.StartsWith("REGISTRATION: Dr. Arun Kumar's Tamil Nadu Medical Council registration no. 54321", StringComparison.Ordinal));
    }

    [Fact]
    public void A_ward_medication_order_in_that_doctors_name_gets_the_same_blocking_alert()
    {
        var clean = Check([Drug("Paracetamol 500", "Paracetamol")]);

        var ward = WardMedicationSafety.ForWard(PrescriberRegistrationCheck.With(clean, PrescriberRegistrationCheck.Alert("Dr. Arun Kumar", Lapsed, [])));

        ward.IsBlocked.ShouldBeTrue();
        var alert = ward.Alerts.ShouldHaveSingleItem();
        (alert.Key, alert.Kind, alert.Severity, alert.IsBlocking).ShouldBe((PrescriberRegistrationCheck.Key, "Registration", "Major", true));
        alert.Message.ShouldBe("REGISTRATION: Dr. Arun Kumar's Tamil Nadu Medical Council registration no. 54321 expired on 15 Oct 2026, and no renewal is on record.");
    }

    [Fact]
    public void A_name_with_spaces_around_it_reads_as_a_name()
    {
        var alert = PrescriberRegistrationCheck.Alert("  Dr. Arun Kumar ", Lapsed, []);

        alert.Message.ShouldStartWith("REGISTRATION: Dr. Arun Kumar's Tamil Nadu Medical Council registration no. 54321 expired on 15 Oct 2026");
        alert.Detail.ShouldNotBeNull().ShouldContain("Medical Council");
    }
}
