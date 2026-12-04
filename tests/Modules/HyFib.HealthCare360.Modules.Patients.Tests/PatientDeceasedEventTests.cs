using HyFib.HealthCare360.Modules.Patients.Domain;

namespace HyFib.HealthCare360.Modules.Patients.Tests;

/// <summary>
/// Marking a patient deceased tells other modules once (FO-4): Scheduling ends the patient's bookings, so no reminder or
/// waitlist offer goes to the family. Taking the mark back tells nobody.
/// </summary>
public sealed class PatientDeceasedEventTests
{
    private static readonly DateTimeOffset Died = new(2026, 12, 2, 4, 30, 0, TimeSpan.Zero);

    [Fact]
    public void Marking_a_living_patient_deceased_raises_the_event_with_the_time_of_death()
    {
        var patient = new Patient();

        patient.SetDeceased(true, Died);

        (patient.IsDeceased, patient.DeceasedAt).ShouldBe((true, Died));
        var raised = patient.DomainEvents.OfType<PatientDeceased>().ShouldHaveSingleItem();
        (raised.PatientId, raised.DiedAt).ShouldBe((patient.Id, (DateTimeOffset?)Died));
    }

    [Fact]
    public void A_patient_already_deceased_is_not_announced_again()
    {
        var patient = new Patient();
        patient.SetDeceased(true, Died);
        patient.ClearDomainEvents();

        patient.SetDeceased(true, Died.AddHours(1));

        patient.DeceasedAt.ShouldBe(Died.AddHours(1));
        patient.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void Taking_the_mark_back_clears_it_and_tells_nobody()
    {
        var patient = new Patient();
        patient.SetDeceased(true, Died);
        patient.ClearDomainEvents();

        patient.SetDeceased(false, Died);

        (patient.IsDeceased, patient.DeceasedAt).ShouldBe((false, (DateTimeOffset?)null));
        patient.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void A_death_whose_time_is_not_known_is_announced_without_one()
    {
        var patient = new Patient();

        patient.SetDeceased(true, null);

        patient.DomainEvents.OfType<PatientDeceased>().ShouldHaveSingleItem().DiedAt.ShouldBeNull();
    }
}
