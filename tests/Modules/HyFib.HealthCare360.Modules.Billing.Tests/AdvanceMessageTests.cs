using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Platform.Security;

namespace HyFib.HealthCare360.Modules.Billing.Tests;

/// <summary>The WhatsApp receipt of an advance is checked by someone who did not take the money, and goes once.</summary>
public sealed class AdvanceMessageTests
{
    private static readonly Guid Cashier = Guid.CreateVersion7();
    private static readonly Guid Admin = Guid.CreateVersion7();
    private static readonly DateTimeOffset At = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Whoever_took_the_advance_does_not_check_it()
    {
        var message = Message(Cashier);

        message.Send(Cashier, "Asha", At).Error!.Code.ShouldBe(AdvanceMessage.OwnAdvanceCode);
        message.Hold("Wrong amount", Cashier, "Asha", At).Error!.Code.ShouldBe(AdvanceMessage.OwnAdvanceCode);
        message.Status.ShouldBe(AdvanceMessageStatus.Waiting);
    }

    [Fact]
    public void One_paid_online_was_taken_by_nobody_so_anyone_who_checks_may_send_it()
    {
        var message = Message(null);

        message.Send(null, null, At).IsSuccess.ShouldBeTrue();
        message.Status.ShouldBe(AdvanceMessageStatus.Sent);
    }

    [Fact]
    public void One_held_back_keeps_its_reason_and_can_be_sent_later_but_never_twice()
    {
        var message = Message(Cashier);

        message.Hold(" Cheque not cleared ", Admin, "Ravi", At).IsSuccess.ShouldBeTrue();
        (message.Status, message.HeldReason, message.DecidedByName).ShouldBe((AdvanceMessageStatus.Held, "Cheque not cleared", "Ravi"));
        message.Send(Admin, "Ravi", At.AddHours(1)).IsSuccess.ShouldBeTrue();
        message.Send(Admin, "Ravi", At.AddHours(2)).Error!.Code.ShouldBe("billing.advance_message_sent");
        message.Hold("Too late", Admin, "Ravi", At.AddHours(2)).IsFailure.ShouldBeTrue();
        message.HeldReason.ShouldBe("Cheque not cleared");
    }

    [Fact]
    public void Only_the_hospital_administrators_check_them_by_default()
    {
        // The hospital's answer of 28 Dec 2026: the accountants no longer approve them.
        new BillingModule().Permissions.Single(p => p.Name == BillingPermissions.AdvancesSend).DefaultRoles.ShouldBe([SystemRoles.HospitalAdmin]);
    }

    private static AdvanceMessage Message(Guid? takenBy) =>
        AdvanceMessage.For(new Receipt { FacilityId = Guid.CreateVersion7(), ReceivedBy = takenBy });
}
