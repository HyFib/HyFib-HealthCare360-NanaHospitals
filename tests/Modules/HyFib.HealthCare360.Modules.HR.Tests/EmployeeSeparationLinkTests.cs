using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// Separation lets the practitioner link go: a practitioner is linked by one employee record at most, so a clinician who rejoins
/// is linked by the new record, whose council registrations are the ones their prescribing is checked against. The sign-in link
/// stays, so the separated employee is still kept from settling their own dues.
/// </summary>
public sealed class EmployeeSeparationLinkTests
{
    [Fact]
    public void Separation_lets_the_practitioner_link_go_and_keeps_the_sign_in_link()
    {
        var practitioner = Guid.NewGuid();
        var user = Guid.NewGuid();
        var employee = new Employee { EmployeeCode = "NHEMP00042", JoiningDate = new DateOnly(2020, 6, 1), PractitionerId = practitioner, UserId = user };

        employee.Separate(new DateOnly(2026, 1, 31), SeparationReason.Resignation, "Moved away", new DateOnly(2026, 12, 9)).IsSuccess.ShouldBeTrue();

        (employee.PractitionerId, employee.UserId).ShouldBe((null, user));
        employee.DomainEvents.OfType<EmployeeSeparated>().ShouldHaveSingleItem().UserId.ShouldBe(user);
    }

    [Fact]
    public void A_refused_separation_keeps_the_practitioner_link()
    {
        var practitioner = Guid.NewGuid();
        var employee = new Employee { JoiningDate = new DateOnly(2026, 6, 1), PractitionerId = practitioner };

        employee.Separate(new DateOnly(2026, 5, 31), SeparationReason.Resignation, null, new DateOnly(2026, 12, 9)).IsFailure.ShouldBeTrue();

        employee.PractitionerId.ShouldBe(practitioner);
    }
}
