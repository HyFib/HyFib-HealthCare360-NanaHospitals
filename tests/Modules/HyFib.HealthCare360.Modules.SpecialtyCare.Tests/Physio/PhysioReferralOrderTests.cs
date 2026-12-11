using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Physiotherapy;
using HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Support;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Physio;

/// <summary>
/// A physiotherapy referral made from a doctor's EMR order tells the EMR how far its line has got: In progress when the first
/// session is given, completed, with the referral as the line's reference, when the physiotherapist completes the referral, and
/// withdrawn, with the reason, when they cancel it.
/// </summary>
public sealed class PhysioReferralOrderTests
{
    private static PhysioReferral Referral(bool fromEmr = true, PhysioReferralStatus status = PhysioReferralStatus.InTreatment) => new()
    {
        FacilityId = Guid.CreateVersion7(),
        PatientId = Guid.CreateVersion7(),
        OrderItemId = fromEmr ? Guid.CreateVersion7() : null,
        OrderNumber = fromEmr ? "NHOR260000042" : null,
        ServiceName = "Physiotherapy session",
        SessionsOrdered = 6,
        ReferredAt = TestData.Now.AddDays(-1),
        Status = status,
    };

    [Fact]
    public void The_first_session_given_puts_the_order_line_in_progress_once()
    {
        var referral = Referral();

        referral.SessionGiven(1, TestData.Now);
        referral.SessionGiven(2, TestData.Now.AddDays(2));

        var started = referral.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ServiceOrderStarted>();
        (started.OrderItemId, started.PatientId, started.StartedAt).ShouldBe((referral.OrderItemId!.Value, referral.PatientId, TestData.Now));
        referral.Status.ShouldBe(PhysioReferralStatus.InTreatment, "the course goes on");
    }

    [Fact]
    public void Completing_the_referral_completes_the_order_line_with_the_referral_as_its_reference()
    {
        var referral = Referral();

        referral.Complete("  Full range of motion; walking without support  ", TestData.Now.AddDays(10)).IsSuccess.ShouldBeTrue();

        var completed = referral.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ServiceOrderCompleted>();
        (completed.OrderItemId, completed.PatientId, completed.CompletedAt, completed.Reference)
            .ShouldBe((referral.OrderItemId!.Value, referral.PatientId, TestData.Now.AddDays(10), referral.Id.ToString()));
        (referral.Status, referral.DischargeSummary).ShouldBe((PhysioReferralStatus.Completed, "Full range of motion; walking without support"));

        referral.Complete("Again", TestData.Now.AddDays(11)).Error!.Code.ShouldBe("physio.not_in_treatment");
        referral.DomainEvents.Count.ShouldBe(1, "a closed referral tells the EMR nothing more");
    }

    [Fact]
    public void A_referral_completed_after_assessment_alone_completes_its_line()
    {
        // Assessed, and sent home with exercises: no session was given, and the line goes straight from Ordered to Completed.
        var referral = Referral(status: PhysioReferralStatus.Assessed);

        referral.Complete("Home exercise programme taught; no supervised sessions needed", TestData.Now).IsSuccess.ShouldBeTrue();

        referral.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ServiceOrderCompleted>().Reference.ShouldBe(referral.Id.ToString());
    }

    [Fact]
    public void Cancelling_the_referral_withdraws_the_order_line_with_the_reason()
    {
        var referral = Referral(status: PhysioReferralStatus.Assessed);

        referral.Cancel("  Patient declined treatment ", hasAttendedSessions: false, TestData.Now).IsSuccess.ShouldBeTrue();

        var withdrawn = referral.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ServiceOrderWithdrawn>();
        (withdrawn.OrderItemId, withdrawn.PatientId, withdrawn.Reason)
            .ShouldBe((referral.OrderItemId!.Value, referral.PatientId, "Physiotherapy referral cancelled: Patient declined treatment"));

        referral.Cancel("Again", hasAttendedSessions: false, TestData.Now).Error!.Code.ShouldBe("physio.referral_closed");
        referral.DomainEvents.Count.ShouldBe(1, "a closed referral tells the EMR nothing more");
    }

    [Fact]
    public void A_referral_whose_cancellation_is_refused_leaves_its_line_as_it_is()
    {
        var referral = Referral();

        referral.Cancel("Patient moved away", hasAttendedSessions: true, TestData.Now).Error!.Code.ShouldBe("physio.has_sessions");

        referral.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void A_referral_not_made_from_an_emr_order_tells_the_emr_nothing()
    {
        var referral = Referral(fromEmr: false);

        referral.SessionGiven(1, TestData.Now);
        referral.Complete("Discharged with a home programme", TestData.Now.AddDays(5)).IsSuccess.ShouldBeTrue();

        referral.DomainEvents.ShouldBeEmpty();

        var cancelled = Referral(fromEmr: false);
        cancelled.Cancel("Booked by mistake", hasAttendedSessions: false, TestData.Now).IsSuccess.ShouldBeTrue();
        cancelled.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void A_session_counted_on_a_closed_referral_does_not_move_its_line()
    {
        var referral = Referral(status: PhysioReferralStatus.New);
        referral.Cancel("Order cancelled: patient discharged", hasAttendedSessions: false, TestData.Now).IsSuccess.ShouldBeTrue();
        referral.ClearDomainEvents();

        referral.SessionGiven(1, TestData.Now.AddHours(1));

        referral.DomainEvents.ShouldBeEmpty();
    }
}
