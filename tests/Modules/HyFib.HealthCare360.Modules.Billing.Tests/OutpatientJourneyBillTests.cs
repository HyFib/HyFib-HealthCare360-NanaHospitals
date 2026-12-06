using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Billing.Tests;

/// <summary>
/// Billing's step of an out-patient visit's journey (SRS 2.3.D, OPW-06): the consultation charged at check-in, settled once the
/// bill holding it is paid or covered, or once the charge is waived with its reason; a free follow-up and a consultation
/// charged at nothing need no bill.
/// </summary>
public sealed class OutpatientJourneyBillTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 6, 0, 0, TimeSpan.Zero);
    private static readonly Guid Cashier = Guid.CreateVersion7();

    private static BillingJourneySource.ChargeFacts Charge(decimal net = 600m, ChargeStatus status = ChargeStatus.Billed, string? cancelReason = null) =>
        new(net, status, cancelReason, status == ChargeStatus.Cancelled ? Now : null, Cashier, Guid.CreateVersion7());

    private static BillingJourneySource.BillFacts Bill(BillStatus status, decimal due = 0, decimal payerAmount = 0, decimal payerSettled = 0) =>
        new("NHOP260000042", status, due, payerAmount, payerSettled, Now.AddMinutes(-10), Now, Cashier);

    [Fact]
    public void A_free_follow_up_and_a_visit_with_no_consultation_charged_need_no_consultation_bill()
    {
        BillingJourneySource.ConsultationBill(freeFollowUp: true, Charge(), Bill(BillStatus.Finalized, 600m)).ShouldSatisfyAllConditions(
            r => r.Status.ShouldBe(OutpatientStepStatus.NotApplicable),
            r => r.Summary.ShouldBe("A free follow-up: no consultation fee."));
        BillingJourneySource.ConsultationBill(false, null, null).Status.ShouldBe(OutpatientStepStatus.NotApplicable);
        BillingJourneySource.ConsultationBill(false, Charge(net: 0, status: ChargeStatus.Unbilled), null).Status.ShouldBe(OutpatientStepStatus.NotApplicable);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(BillStatus.Draft)]
    [InlineData(BillStatus.Cancelled)]
    [InlineData(BillStatus.Refunded)]
    public void A_consultation_not_on_a_live_bill_waits_for_the_billing_desk(BillStatus? status)
    {
        var step = BillingJourneySource.ConsultationBill(false, Charge(status: ChargeStatus.Unbilled), status is { } s ? Bill(s, 600m) : null);

        (step.Status, step.HoldCode).ShouldBe((OutpatientStepStatus.Pending, "opd.consultation_bill_pending"));
        step.Summary.ShouldStartWith("The consultation is not billed yet");
    }

    [Theory]
    [InlineData(BillStatus.Finalized)]
    [InlineData(BillStatus.PartiallyPaid)]
    public void A_bill_the_patient_still_owes_on_holds_the_step_with_what_is_due(BillStatus status)
    {
        var step = BillingJourneySource.ConsultationBill(false, Charge(), Bill(status, due: 350m));

        (step.Status, step.Summary).ShouldBe((OutpatientStepStatus.Pending, "Bill NHOP260000042: Rs.350.00 due: the billing desk collects it."));
    }

    [Fact]
    public void A_paid_bill_settles_the_step_and_says_when_the_payers_share_is_on_credit()
    {
        var paid = BillingJourneySource.ConsultationBill(false, Charge(), Bill(BillStatus.Paid));
        var covered = BillingJourneySource.ConsultationBill(false, Charge(), Bill(BillStatus.Paid, payerAmount: 600m, payerSettled: 0));

        (paid.Status, paid.Summary, paid.ByUserId, paid.At).ShouldBe((OutpatientStepStatus.Done, "Bill NHOP260000042 paid", (Guid?)Cashier, (DateTimeOffset?)Now));
        (covered.Status, covered.Summary).ShouldBe((OutpatientStepStatus.Done, "Bill NHOP260000042 settled, the payer's share on credit"));
    }

    [Fact]
    public void A_consultation_charge_waived_with_its_reason_settles_the_step_whatever_its_bill()
    {
        var step = BillingJourneySource.ConsultationBill(false, Charge(status: ChargeStatus.Cancelled, cancelReason: "Staff family, waived by the superintendent"), null);

        (step.Status, step.Summary, step.At).ShouldBe(
            (OutpatientStepStatus.Done, "Consultation charge waived: Staff family, waived by the superintendent", (DateTimeOffset?)Now));
    }

    [Fact]
    public void A_visits_consultation_charge_tells_the_journey_its_bill_is_settled_and_one_of_no_visit_does_not()
    {
        var visit = Guid.CreateVersion7();
        var billId = Guid.CreateVersion7();
        var charge = new Charge { FacilityId = Guid.CreateVersion7(), PatientId = Guid.CreateVersion7(), VisitId = visit };
        var walkUp = new Charge { FacilityId = Guid.CreateVersion7(), PatientId = Guid.CreateVersion7() };

        charge.SettleConsultationForVisit(billId, "NHOP260000042", 600m, VisitBillSettlement.OnPayerCredit, Cashier, Now);
        walkUp.SettleConsultationForVisit(billId, "NHOP260000043", 600m, VisitBillSettlement.Paid, Cashier, Now);

        var settled = charge.DomainEvents.OfType<VisitBillSettled>().ShouldHaveSingleItem();
        settled.ShouldBe(new VisitBillSettled(visit, charge.PatientId, charge.FacilityId, OutpatientBill.Consultation, billId, "NHOP260000042", 600m,
            VisitBillSettlement.OnPayerCredit, Cashier, Now) with
        { OccurredAt = settled.OccurredAt });
        walkUp.DomainEvents.OfType<VisitBillSettled>().ShouldBeEmpty();
    }
}
