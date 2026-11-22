using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Integrations;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.SharedKernel;
using static HyFib.HealthCare360.Modules.Billing.Tests.TestData;
using DiscountService = HyFib.HealthCare360.Modules.Billing.Services.DiscountService;

namespace HyFib.HealthCare360.Modules.Billing.Tests;

/// <summary>
/// A return after the final bill (an unopened ₹3,000 injection the ward sends back, say). After a self-paying final bill
/// it goes on the supplementary bill and the patient is refunded. After a final bill an insurer or a package shared, that
/// bill of returns was self-pay: the payer's share is clamped at nothing on it, so the patient was refunded what the
/// insurer or the package paid. Such a return is credited on the final bill instead, split as the bill split the sale.
/// The return of something issued after the final bill still goes with it on the supplementary bill.
/// </summary>
public sealed class LateReturnTests
{
    private static readonly Guid Medicines = Guid.CreateVersion7();
    private const string Injection = "Inj. Meropenem 1 g (batch MR2611)";

    [Fact]
    public void After_an_insured_final_bill_a_return_stays_off_the_supplementary_bill_and_after_a_self_paying_one_it_goes_on_it()
    {
        var late = new[] { Return(), Charge(500m, category: ServiceCategory.DoctorVisit) };

        // Insured: the supplementary bill takes the late visit, and the return waits for the final bill's credit note.
        ReturnCredits.ForNewBill(FinalBill(Insurer()), late, []).ShouldBe([late[1]]);

        // Self-paying: both go on the supplementary bill, and the patient is refunded the return as before.
        ReturnCredits.ForNewBill(FinalBill(null), late, []).ShouldBe(late);
        ReturnCredits.ForNewBill(null, late, []).ShouldBe(late);

        // What the self-pay supplementary bill made of the return after an insured stay: a refund to the patient.
        var supplementary = Bill.Draft(FacilityId, BillType.InPatient, false, PatientId, null, null, null, BillPayerTerms.SelfPay(PayerType.Insurance, null));
        supplementary.AddCharge(Return(), true, null).IsSuccess.ShouldBeTrue();
        supplementary.Finalize("NHIB260000009", null, Now).IsSuccess.ShouldBeTrue();
        (supplementary.PatientAmount, supplementary.RefundableAmount).ShouldBe((-3_000m, 3_000m), "the defect: kept off it now");
    }

    [Fact]
    public void A_final_bill_with_a_package_credits_its_returns_too()
    {
        var packaged = FinalBill(null, coveredByPackage: true);

        ReturnCredits.CreditedOnTheBill(packaged).ShouldBeTrue();
        ReturnCredits.CreditedOnTheBill(FinalBill(null)).ShouldBeFalse();
        ReturnCredits.ForNewBill(packaged, [Return()], []).ShouldBeEmpty();
    }

    [Fact]
    public void A_return_of_something_issued_after_the_final_bill_goes_on_the_supplementary_bill_with_it()
    {
        // After the insured final bill the ward is issued two vials of another batch and sends one back. The insurer paid
        // for none of them: the return goes with the issue on the supplementary bill, and is not credited to the insurer.
        var bill = FinalBill(Insurer());
        const string later = "Inj. Meropenem 1 g (batch MR2612)";
        var issued = Charge(3_000m, quantity: 2m, category: ServiceCategory.Consumable, serviceItemId: Medicines, serviceDate: Now.AddDays(1));
        issued.Description = later;
        var returned = Charge(3_000m, quantity: -1m, category: ServiceCategory.Consumable, serviceItemId: Medicines, serviceDate: Now.AddDays(1));
        returned.Description = "Returned: " + later;
        ChargedItem[] chargedSince = [new(Medicines, later)];

        ReturnCredits.IsCreditedOn(bill, returned, chargedSince).ShouldBeFalse();
        ReturnCredits.ForNewBill(bill, [issued, returned], chargedSince).ShouldBe([issued, returned]);

        // The vial the final bill charged is still credited on it, whatever else of the same service was issued since.
        ReturnCredits.IsCreditedOn(bill, Return(), chargedSince).ShouldBeTrue();
        ReturnCredits.ForNewBill(bill, [issued, Return()], chargedSince).ShouldBe([issued]);
    }

    [Fact]
    public void A_return_named_as_nothing_charged_is_credited_on_the_bill_that_charged_its_service_and_no_other_bill_did()
    {
        var bill = FinalBill(Insurer());
        var returned = Return();
        returned.Description = "Returned: Inj. Meropenem 1 g";

        ReturnCredits.IsCreditedOn(bill, returned, []).ShouldBeTrue();
        ReturnCredits.IsCreditedOn(bill, returned, [new ChargedItem(Medicines, "Inj. Meropenem 1 g")]).ShouldBeFalse("charged since under that name");
        returned.ServiceItemId = Guid.CreateVersion7();
        ReturnCredits.IsCreditedOn(bill, returned, []).ShouldBeFalse("a service the bill did not charge");
        ReturnCredits.IsCreditedOn(FinalBill(null), Return(), []).ShouldBeFalse("a self-paying bill");
    }

    [Fact]
    public void A_return_that_names_the_interim_charge_it_returns_goes_to_the_patient_who_paid_it_and_never_to_the_insurers_final_bill()
    {
        // An interim bill is raised only for a stay with no payer and no package (billing.interim_insured/_package): the
        // patient pays all of it. The stay may be moved onto an insurer afterwards; the return is of the unit the patient paid.
        var (interim, paid) = InterimBill();
        (interim.PayerAmount, interim.PatientAmount).ShouldBe((0m, 3_000m));
        ReturnCredits.CreditedOnTheBill(interim).ShouldBeFalse("nothing of an interim bill is a payer's or a package's");

        var final = FinalBill(Insurer());
        var returned = Return();
        returned.ReturnOfChargeId = paid.Id;
        var billOf = new Dictionary<Guid, Guid?> { [paid.Id] = interim.Id };

        // The name is the same as the final bill's own line (the same batch, here), so the name alone would credit the insurer.
        ReturnCredits.IsCreditedOn(final, returned, [], null).ShouldBeTrue("without the reference, the name matches the final bill's line");
        ReturnCredits.IsCreditedOn(final, returned, [new ChargedItem(Medicines, Injection)], billOf).ShouldBeFalse();
        ReturnCredits.IsCreditedOn(final, returned, [], billOf).ShouldBeFalse("the interim bill charged this unit, whatever name the final bill has");
        ReturnCredits.ForNewBill(final, [returned], [], billOf).ShouldBe([returned]);

        // On a bill of its own (a supplementary bill) the patient is refunded what the patient paid on the interim bill.
        var supplementary = Bill.Draft(FacilityId, BillType.InPatient, false, PatientId, null, null, null, BillPayerTerms.SelfPay(PayerType.Insurance, null));
        supplementary.AddCharge(returned, true, null).IsSuccess.ShouldBeTrue();
        supplementary.Finalize("NHIB260000004", null, Now).IsSuccess.ShouldBeTrue();
        (supplementary.PatientAmount, supplementary.RefundableAmount).ShouldBe((-interim.PatientAmount, interim.PatientAmount));
    }

    [Fact]
    public void When_the_interim_and_the_final_bill_charged_the_same_batch_each_return_goes_to_the_bill_that_charged_its_unit()
    {
        var (interim, paidOnInterim) = InterimBill();
        var final = FinalBill(Insurer());
        var chargedOnFinal = Guid.CreateVersion7();
        var billOf = new Dictionary<Guid, Guid?> { [paidOnInterim.Id] = interim.Id, [chargedOnFinal] = final.Id };

        var ofInterim = Return();
        ofInterim.ReturnOfChargeId = paidOnInterim.Id;
        var ofFinal = Return();
        ofFinal.ReturnOfChargeId = chargedOnFinal;

        ReturnCredits.IsCreditedOn(final, ofInterim, [], billOf).ShouldBeFalse("the patient's unit");
        ReturnCredits.IsCreditedOn(final, ofFinal, [], billOf).ShouldBeTrue("the insurer's unit");
        ReturnCredits.ForNewBill(final, [ofInterim, ofFinal], [], billOf).ShouldBe([ofInterim]);
    }

    [Fact]
    public void A_return_of_a_charge_that_waits_for_a_bill_is_credited_on_no_bill_and_one_with_no_reference_keeps_the_name_rule()
    {
        var final = FinalBill(Insurer());
        var waiting = Return();
        waiting.ReturnOfChargeId = Guid.CreateVersion7();
        ReturnCredits.IsCreditedOn(final, waiting, [], new Dictionary<Guid, Guid?> { [waiting.ReturnOfChargeId.Value] = null }).ShouldBeFalse();

        // An older return with no reference is credited by name, to the final bill when both bills charged that name.
        ReturnCredits.IsCreditedOn(final, Return(), [new ChargedItem(Medicines, Injection)], new Dictionary<Guid, Guid?>()).ShouldBeTrue();
    }

    [Fact]
    public void Before_the_final_bill_a_return_of_an_interim_billed_item_is_the_patients_by_its_reference_or_else_by_its_name()
    {
        var (_, paid) = InterimBill();
        HashSet<Guid> interimBilled = [paid.Id];
        HashSet<ChargedItem> interimItems = [new(Medicines, Injection)];

        var byReference = Return();
        byReference.ReturnOfChargeId = paid.Id;
        ReturnCredits.ReturnsInterimBilled(byReference, interimBilled, interimItems, []).ShouldBeTrue();

        // A reference to a charge the final bill takes is not the interim bill's, although an interim bill charged that name.
        var ofTheFinal = Return();
        ofTheFinal.ReturnOfChargeId = Guid.CreateVersion7();
        ReturnCredits.ReturnsInterimBilled(ofTheFinal, interimBilled, interimItems, [new ChargedItem(Medicines, Injection)]).ShouldBeFalse();

        // With no reference: by name, unless something waiting for the final bill bears the name too.
        ReturnCredits.ReturnsInterimBilled(Return(), interimBilled, interimItems, []).ShouldBeTrue();
        ReturnCredits.ReturnsInterimBilled(Return(), interimBilled, interimItems, [new ChargedItem(Medicines, Injection)]).ShouldBeFalse();
        var other = Return();
        other.Description = "Returned: Inj. Ceftriaxone 1 g";
        ReturnCredits.ReturnsInterimBilled(other, interimBilled, interimItems, []).ShouldBeFalse();
        ReturnCredits.ReturnsInterimBilled(Charge(3_000m), interimBilled, interimItems, []).ShouldBeFalse("not a return");
    }

    [Fact]
    public void A_self_paying_return_on_a_bill_of_its_own_is_credited_net_of_the_bill_discount_its_sale_had()
    {
        // The interim bill gave 10% off: the patient paid ₹2,700 for the injection.
        var (interim, paid) = InterimBill(billDiscountPercent: 10m);
        (interim.BillDiscountAmount, interim.PatientAmount).ShouldBe((300m, 2_700m));
        var discountBase = interim.Lines.Where(l => l.IsDiscountAllowed).Sum(l => l.TaxableAmount + l.BillDiscountShare);

        var returned = Return();
        returned.ReturnOfChargeId = paid.Id;
        var share = ReturnCredits.DiscountShare(returned.GrossAmount - returned.DiscountAmount, interim.BillDiscountAmount, discountBase);
        share.ShouldBe(-300m);

        var supplementary = Bill.Draft(FacilityId, BillType.InPatient, false, PatientId, null, null, null, BillPayerTerms.SelfPay(PayerType.Insurance, null));
        supplementary.AddCharge(returned, true, null).IsSuccess.ShouldBeTrue();
        supplementary.Lines.Single().LineDiscountAmount = share;
        var totals = supplementary.Recalculate();

        // The refund is what was paid, not the price; no staff discount is counted on the bill, and a staff discount
        // set on the draft keeps the returned discount.
        supplementary.Lines.Single().NetAmount.ShouldBe(-2_700m);
        totals.UserDiscount.ShouldBe(0m);
        supplementary.SetUserDiscounts(null, null, new Dictionary<Guid, decimal>(), null).IsSuccess.ShouldBeTrue();
        supplementary.Recalculate();
        supplementary.Finalize("NHIB260000004", null, Now).IsSuccess.ShouldBeTrue();
        (supplementary.PatientAmount, supplementary.RefundableAmount).ShouldBe((-2_700m, 2_700m));

        // No discount: no share. A return worth less than the share gives back no more than itself.
        ReturnCredits.DiscountShare(-3_000m, 0m, 3_000m).ShouldBe(0m);
        ReturnCredits.DiscountShare(-3_000m, 300m, 0m).ShouldBe(0m);
        ReturnCredits.DiscountShare(-1_000m, 5_000m, 3_000m).ShouldBe(-1_000m);
    }

    [Fact]
    public void A_bill_discount_the_desk_gives_after_the_return_is_on_the_bill_does_not_cut_its_refund_a_second_time()
    {
        // Interim bill #1 at 10% off: the patient paid ₹2,700 for the ₹3,000 injection. Bill #2 (the next interim bill)
        // takes a ₹5,000 service and the injection's return, which gives back the ₹300 its sale had off.
        var (interim, _) = InterimBill(billDiscountPercent: 10m);
        var second = SecondBillWithTheReturn(interim);

        // The desk then gives bill #2 the same 10%: on the service alone, as the return has its discount already.
        second.SetUserDiscounts(10m, null, new Dictionary<Guid, decimal>(), "Staff relative").IsSuccess.ShouldBeTrue();
        var totals = second.Recalculate();
        var returnLine = second.Lines.Single(l => l.GrossAmount < 0m);
        (returnLine.LineDiscountAmount, returnLine.BillDiscountShare, returnLine.NetAmount).ShouldBe((-300m, 0m, -2_700m));
        (totals.BillDiscount, totals.UserDiscount, totals.DiscountBase).ShouldBe((500m, 500m, 5_000m));
        second.Finalize("NHIB260000005", null, Now).IsSuccess.ShouldBeTrue();
        second.PatientAmount.ShouldBe(1_800m, "₹4,500 for the service less the ₹2,700 paid for the injection, not ₹2,070");
    }

    [Fact]
    public void The_discount_preview_measures_what_finalization_measures_on_a_bill_with_a_return_that_gives_back_its_discount()
    {
        var (interim, _) = InterimBill(billDiscountPercent: 10m);
        var second = SecondBillWithTheReturn(interim);
        var tenPercent = new DiscountAuthority(10m, null);

        // What the desk is shown, and what finalization re-checks against the desk's limit, are the same 10%.
        var preview = DiscountService.Preview(second, 10m, null, new Dictionary<Guid, decimal>());
        second.SetUserDiscounts(10m, null, new Dictionary<Guid, decimal>(), "Staff relative").IsSuccess.ShouldBeTrue();
        var saved = second.Recalculate();
        (preview.UserDiscount, preview.DiscountBase, preview.PatientAmount).ShouldBe((saved.UserDiscount, saved.DiscountBase, saved.PatientAmount));
        (preview.UserDiscount, preview.DiscountBase).ShouldBe((500m, 5_000m));
        DiscountPolicy.RequiresApproval(preview.UserDiscount, preview.DiscountBase, tenPercent, 0m).ShouldBeFalse();
        DiscountPolicy.RequiresApproval(saved.UserDiscount, saved.DiscountBase, tenPercent, 0m).ShouldBeFalse();
        DiscountPolicy.RequiresApproval(saved.UserDiscount, saved.DiscountBase, new DiscountAuthority(5m, null), 0m).ShouldBeTrue();
    }

    [Fact]
    public void A_return_follows_the_charge_it_returns_as_that_charge_stands_when_it_is_billed()
    {
        var final = new BillHolder(Guid.CreateVersion7(), IsDraft: true, IsFinalBill: true);
        var refund = new BillHolder(Guid.CreateVersion7(), IsDraft: true, IsFinalBill: false);
        var draftInterim = new BillHolder(Guid.CreateVersion7(), IsDraft: true, IsFinalBill: false);
        var paidInterim = new BillHolder(Guid.CreateVersion7(), IsDraft: false, IsFinalBill: false);
        var finalized = new BillHolder(Guid.CreateVersion7(), IsDraft: false, IsFinalBill: true);

        foreach (var shared in new[] { true, false })
        {
            // Its charge waits for a bill: the return waits with it, and the final bill takes both. One on a bill of its own
            // goes back with it (the interim bill that held the charge was cancelled or discarded since).
            ReturnCredits.Place(null, null, shared).ShouldBe(ReturnPlace.Stays);
            ReturnCredits.Place(final, null, shared).ShouldBe(ReturnPlace.Stays);
            ReturnCredits.Place(refund, null, shared).ShouldBe(ReturnPlace.WithItsCharge);
            ReturnCredits.Place(refund, final, shared).ShouldBe(ReturnPlace.WithItsCharge);

            // Its charge is on a draft interim bill: the return reduces that draft, wherever it was.
            ReturnCredits.Place(null, draftInterim, shared).ShouldBe(ReturnPlace.WithItsCharge);
            ReturnCredits.Place(final, draftInterim, shared).ShouldBe(ReturnPlace.WithItsCharge);
            ReturnCredits.Place(refund, draftInterim, shared).ShouldBe(ReturnPlace.WithItsCharge);
            ReturnCredits.Place(draftInterim, draftInterim, shared).ShouldBe(ReturnPlace.Stays);

            // Its charge is on a finalized interim bill, which the patient paid: on a self-pay bill of its own already, the
            // return stays; and so on the finalized final bill, where IsCreditedOn decides.
            ReturnCredits.Place(refund, paidInterim, shared).ShouldBe(ReturnPlace.Stays);
            ReturnCredits.Place(null, finalized, shared).ShouldBe(ReturnPlace.Stays);
        }

        // A payer or a package shares the final bill: the return of what the patient paid on an interim bill goes on a bill of
        // its own, never on the final bill, whose payer share or package cover would take it.
        ReturnCredits.Place(null, paidInterim, finalBillShared: true).ShouldBe(ReturnPlace.OnItsOwn);
        ReturnCredits.Place(final, paidInterim, finalBillShared: true).ShouldBe(ReturnPlace.OnItsOwn);

        // A self-paying final bill takes it, as any return of the stay: the patient pays the final bill less what came back.
        ReturnCredits.Place(null, paidInterim, finalBillShared: false).ShouldBe(ReturnPlace.Stays);
        ReturnCredits.Place(final, paidInterim, finalBillShared: false).ShouldBe(ReturnPlace.Stays);
    }

    [Fact]
    public void A_self_paying_final_bill_nets_the_return_of_what_an_interim_bill_charged_with_the_discount_its_sale_had()
    {
        // The interim bill gave 10% off: the patient paid ₹2,700 for the injection. The stay pays for itself to the end, so the
        // final bill, ₹47,000 of care, takes the injection's return as the stay's other returns, giving back what was paid.
        var (interim, paid) = InterimBill(billDiscountPercent: 10m);
        var final = Bill.Draft(FacilityId, BillType.InPatient, true, PatientId, null, null, null, BillPayerTerms.SelfPay(PayerType.Self, null));
        final.AddCharge(Charge(47_000m, category: ServiceCategory.Procedure), true, null).IsSuccess.ShouldBeTrue();
        var returned = Return();
        returned.ReturnOfChargeId = paid.Id;
        final.AddCharge(returned, true, null).IsSuccess.ShouldBeTrue();
        final.Lines.Single(l => l.ChargeId == returned.Id).LineDiscountAmount = ReturnCredits.DiscountGivenBack(interim, returned, []);
        final.Recalculate();
        final.Finalize("NHIB260000006", null, Now).IsSuccess.ShouldBeTrue();

        final.PatientAmount.ShouldBe(44_300m, "₹47,000 less the ₹2,700 paid for the injection, on the bill the family pays");
        final.RefundableAmount.ShouldBe(0m);
    }

    [Fact]
    public void A_return_that_names_no_charge_is_placed_by_its_name_waiting_on_the_final_bill_or_on_the_bill_of_returns()
    {
        // A return posted before returns named their charge, which the migration could not link.
        var final = new BillHolder(Guid.CreateVersion7(), IsDraft: true, IsFinalBill: true);
        var refund = new BillHolder(Guid.CreateVersion7(), IsDraft: true, IsFinalBill: false);

        // By its name a finalized interim bill charged it, which the patient paid, and a payer or a package shares the final
        // bill: it goes to the patient's bill of returns, from the draft final bill too, where it sat before the upgrade.
        ReturnCredits.PlaceByName(null, interimBilled: true, finalBillShared: true).ShouldBe(ReturnPlace.OnItsOwn);
        ReturnCredits.PlaceByName(final, interimBilled: true, finalBillShared: true).ShouldBe(ReturnPlace.OnItsOwn);
        ReturnCredits.PlaceByName(refund, interimBilled: true, finalBillShared: true).ShouldBe(ReturnPlace.Stays);

        // Its name no longer says so (its interim bill cancelled since, say): it goes back to the final bill, with the service.
        ReturnCredits.PlaceByName(refund, interimBilled: false, finalBillShared: true).ShouldBe(ReturnPlace.WithItsCharge);
        ReturnCredits.PlaceByName(final, interimBilled: false, finalBillShared: true).ShouldBe(ReturnPlace.Stays);
        ReturnCredits.PlaceByName(null, interimBilled: false, finalBillShared: true).ShouldBe(ReturnPlace.Stays);

        // A self-paying final bill takes it either way.
        ReturnCredits.PlaceByName(null, interimBilled: true, finalBillShared: false).ShouldBe(ReturnPlace.Stays);
        ReturnCredits.PlaceByName(final, interimBilled: true, finalBillShared: false).ShouldBe(ReturnPlace.Stays);

        // What the name says: a finalized interim bill charged that service under that name, and nothing else of the stay did.
        HashSet<ChargedItem> interimItems = [new(Medicines, Injection)];
        ReturnCredits.ReturnsInterimBilled(Return(), new HashSet<Guid>(), interimItems, []).ShouldBeTrue();
        ReturnCredits.ReturnsInterimBilled(Return(), new HashSet<Guid>(), [], []).ShouldBeFalse("its interim bill was cancelled");
        ReturnCredits.ReturnsInterimBilled(Return(), new HashSet<Guid>(), interimItems, [new ChargedItem(Medicines, Injection)])
            .ShouldBeFalse("the stay was charged the same name again");
    }

    [Fact]
    public void A_bill_with_a_return_that_belongs_elsewhere_is_refused_with_what_to_do_in_its_case()
    {
        const string Returned = "Returned: " + Injection;
        var draftInterim = new BillHolder(Guid.CreateVersion7(), IsDraft: true, IsFinalBill: false);
        var draftFinal = new BillHolder(Guid.CreateVersion7(), IsDraft: true, IsFinalBill: true);
        var paidInterim = new BillHolder(Guid.CreateVersion7(), IsDraft: false, IsFinalBill: false);

        // The final bill. Its return's issue is on another draft (an interim bill, which has no number yet): finalize that bill
        // first, or refresh the final bill. Its issue is on an interim bill the patient paid: refresh the final bill.
        var onDraft = ReturnCredits.Refusal(new MisplacedReturn(Returned, draftInterim, "the draft interim bill of 20 Nov 2026", false, true), finalBill: true, billOfReturns: false);
        onDraft.Code.ShouldBe("billing.final_bill_stale");
        onDraft.Message.ShouldBe($"{Returned} returns a service on the draft interim bill of 20 Nov 2026, which is not finalized. Finalize that bill first, or refresh the final bill, which moves the return onto that bill with its service.");
        var paid = ReturnCredits.Refusal(new MisplacedReturn(Returned, paidInterim, "NHIB260000002", false, false), finalBill: true, billOfReturns: false);
        paid.Code.ShouldBe("billing.final_bill_stale");
        paid.Message.ShouldBe($"{Returned} returns a service the patient paid on interim bill NHIB260000002. Refresh the final bill first: the return then goes to the patient on a bill of returns, not to the payer or the package.");
        var byName = ReturnCredits.Refusal(new MisplacedReturn(Returned, ReturnCredits.InterimBillByName, null, true, false), finalBill: true, billOfReturns: false);
        byName.Code.ShouldBe("billing.final_bill_stale");
        byName.Message.ShouldContain("an interim bill charged under that name, which the patient paid there. Refresh the final bill first");

        // The bill of returns, or another interim bill. The issue is on a draft interim bill: finalize it first; on the draft
        // final bill: refresh it. Neither speaks of a cancelled interim bill.
        var interimFirst = ReturnCredits.Refusal(new MisplacedReturn(Returned, draftInterim, "the draft interim bill of 19 Nov 2026", false, true), finalBill: false, billOfReturns: false);
        interimFirst.Code.ShouldBe("billing.return_moved");
        interimFirst.Message.ShouldBe($"{Returned} returns a service on the draft interim bill of 19 Nov 2026, which is not finalized. Finalize that bill first.");
        var finalFirst = ReturnCredits.Refusal(new MisplacedReturn(Returned, draftFinal, "the draft final bill", false, false), finalBill: false, billOfReturns: true);
        finalFirst.Code.ShouldBe("billing.return_moved");
        finalFirst.Message.ShouldBe($"{Returned} returns a service on the draft final bill. Refresh the final bill first: it takes the return with that service.");

        // The issue waits for a bill, its interim bill cancelled or discarded. Once the discharge is initiated: as before,
        // prepare the final bill again. While the patient is in: never a final bill during the stay.
        const string Cancelled = Returned + " returns a service that is no longer on a finalized bill (its interim bill was cancelled or discarded)";
        var discharged = ReturnCredits.Refusal(new MisplacedReturn(Returned, null, null, false, PatientIn: false), finalBill: false, billOfReturns: true);
        discharged.Code.ShouldBe("billing.return_moved");
        discharged.Message.ShouldBe($"{Cancelled}. Prepare the final bill again: the return goes with that service.");
        var stillIn = ReturnCredits.Refusal(new MisplacedReturn(Returned, null, null, false, PatientIn: true), finalBill: false, billOfReturns: true);
        stillIn.Code.ShouldBe("billing.return_moved");
        stillIn.Message.ShouldBe($"{Cancelled}: the final bill takes the return with that service. Prepare the final bill once the patient's discharge is initiated.");
        var interimStillIn = ReturnCredits.Refusal(new MisplacedReturn(Returned, null, null, false, PatientIn: true), finalBill: false, billOfReturns: false);
        interimStillIn.Message.ShouldStartWith($"{Cancelled}. Discard this draft and draft the interim bill again");
        interimStillIn.Message.ShouldEndWith("prepared once the patient's discharge is initiated.");

        // With a payer or a package on the stay no interim bill is drafted, so the desk is not told to draft one again.
        var sharedStillIn = ReturnCredits.Refusal(new MisplacedReturn(Returned, null, null, false, PatientIn: true, SelfPaying: false), finalBill: false, billOfReturns: false);
        sharedStillIn.Message.ShouldBe($"{Cancelled}. Leave both to the final bill, prepared once the patient's discharge is initiated: no interim bill is drafted while a payer or a package shares the stay.");

        // An older return, placed by its name, whose name no longer says a finalized interim bill alone charged it.
        var nameGone = ReturnCredits.Refusal(new MisplacedReturn(Returned, null, null, true, PatientIn: false), finalBill: false, billOfReturns: true);
        nameGone.Code.ShouldBe("billing.return_moved");
        nameGone.Message.ShouldBe($"{Returned} names a service that no finalized interim bill alone charged any more (an older return, placed by its name). Prepare the final bill again: the return goes with that service.");
    }

    [Fact]
    public void A_return_on_a_bill_of_its_own_gives_back_its_share_of_the_staff_line_discount_its_sale_had_and_of_the_bill_discount_after_it()
    {
        // ₹100 off the injection's line: the patient paid ₹2,900, and is refunded ₹2,900.
        var (lineOnly, soldLineOnly) = InterimBill(lineDiscount: 100m);
        lineOnly.PatientAmount.ShouldBe(2_900m);
        RefundOf(lineOnly, soldLineOnly).ShouldBe((-100m, 2_900m));

        // ₹100 off the line and 10% off the bill: the patient paid ₹2,610 (₹2,900 less ₹290), and is refunded ₹2,610, not ₹2,700.
        var (both, soldBoth) = InterimBill(billDiscountPercent: 10m, lineDiscount: 100m);
        both.PatientAmount.ShouldBe(2_610m);
        RefundOf(both, soldBoth).ShouldBe((-390m, 2_610m));

        // One of two vials comes back: half the line's discount comes with it.
        var interim = Bill.Draft(FacilityId, BillType.InPatient, false, PatientId, null, null, null, BillPayerTerms.SelfPay(PayerType.Self, null));
        var vials = Charge(3_000m, quantity: 2m, category: ServiceCategory.Consumable, serviceItemId: Medicines);
        vials.Description = Injection;
        interim.AddCharge(vials, true, null).IsSuccess.ShouldBeTrue();
        interim.SetUserDiscounts(null, null, new Dictionary<Guid, decimal> { [interim.Lines.Single().Id] = 200m }, "Staff relative").IsSuccess.ShouldBeTrue();
        interim.Recalculate();
        interim.Finalize("NHIB260000007", null, Now).IsSuccess.ShouldBeTrue();
        RefundOf(interim, vials).ShouldBe((-100m, 2_900m));

        // An older return that names no charge gives back the discount of the line of its name.
        ReturnCredits.DiscountGivenBack(both, Return(), []).ShouldBe(-390m);
        var notSold = Charge(500m, quantity: -1m, category: ServiceCategory.Consumable);
        ReturnCredits.DiscountsReturned(both, [notSold])[notSold.Id].Line.ShouldBe(0m, "the bill sold nothing of the kind");

        // A bill's discount was shared out on its services, not on a return on it that gave back its own sale's: the return of
        // the ₹5,000 albumin from bill #2 (₹500 off it alone) gives back ₹500, not a share worked out over ₹2,300.
        var second = SecondBillWithTheReturn(InterimBill(billDiscountPercent: 10m).Bill);
        second.SetUserDiscounts(10m, null, new Dictionary<Guid, decimal>(), "Staff relative").IsSuccess.ShouldBeTrue();
        second.Recalculate();
        second.Finalize("NHIB260000008", null, Now).IsSuccess.ShouldBeTrue();
        var albumin = second.Lines.Single(l => l.GrossAmount > 0m);
        var albuminBack = Charge(5_000m, quantity: -1m, category: ServiceCategory.Procedure, serviceItemId: albumin.ServiceItemId);
        albuminBack.ReturnOfChargeId = albumin.ChargeId;
        ReturnCredits.DiscountGivenBack(second, albuminBack, []).ShouldBe(-500m);
    }

    [Fact]
    public void A_lines_returns_a_unit_at_a_time_give_back_its_discount_at_most_and_all_of_it_once_every_unit_came_back()
    {
        // ₹5 off 1,000 vials. Each vial's own share, ₹0.005, rounds to ₹0.01: worked out a return at a time, the 1,000 returns
        // gave back ₹10, and the family was refunded ₹5 less than it paid.
        var interim = Bill.Draft(FacilityId, BillType.InPatient, false, PatientId, null, null, null, BillPayerTerms.SelfPay(PayerType.Self, null));
        var vials = Charge(10m, quantity: 1_000m, category: ServiceCategory.Consumable, serviceItemId: Medicines);
        vials.Description = Injection;
        interim.AddCharge(vials, true, null).IsSuccess.ShouldBeTrue();
        interim.SetUserDiscounts(null, null, new Dictionary<Guid, decimal> { [interim.Lines.Single().Id] = 5m }, "Staff relative").IsSuccess.ShouldBeTrue();
        interim.Recalculate();
        interim.Finalize("NHIB260000010", null, Now).IsSuccess.ShouldBeTrue();
        var returns = Enumerable.Range(1, 1_000).Select(i => VialBack(vials, 1m, Now.AddMinutes(i))).ToList();

        // Each takes the discount on the vials come back with it, less that on those before it: ₹0.01 or nothing.
        var returned = ReturnCredits.DiscountsReturned(interim, returns);
        var shares = returns.Select(r => returned[r.Id].Line).ToList();
        shares.ShouldAllBe(s => s == 0m || s == 0.01m);
        shares.Take(500).Sum().ShouldBe(2.5m, "half the vials, half the discount");
        shares.Sum().ShouldBe(5m, "every vial back, the whole discount and no more");

        // A return's share depends only on those before it, whatever order they are given in, and is the same worked out with
        // the first alone.
        ReturnCredits.DiscountsReturned(interim, Enumerable.Reverse(returns))[returns[^1].Id].Line.ShouldBe(shares[^1]);
        ReturnCredits.DiscountsReturned(interim, returns.Take(1))[returns[0].Id].Line.ShouldBe(shares[0]);
    }

    [Fact]
    public void After_returns_on_its_draft_a_lines_discount_is_given_back_over_the_units_it_still_held()
    {
        // ₹100 off 10 vials. Three came back while the interim bill was a draft, and the draft cut the line's discount to the
        // ₹70 of the seven kept: the family paid for seven vials less ₹70.
        var interim = Bill.Draft(FacilityId, BillType.InPatient, false, PatientId, null, null, null, BillPayerTerms.SelfPay(PayerType.Self, null));
        var vials = Charge(300m, quantity: 10m, category: ServiceCategory.Consumable, serviceItemId: Medicines);
        vials.Description = Injection;
        interim.AddCharge(vials, true, null).IsSuccess.ShouldBeTrue();
        var onTheDraft = VialBack(vials, 3m, Now.AddHours(1));
        interim.AddCharge(onTheDraft, true, null).IsSuccess.ShouldBeTrue();
        var sold = interim.Lines.Single(l => l.ChargeId == vials.Id);
        interim.SetUserDiscounts(null, null, new Dictionary<Guid, decimal> { [sold.Id] = 70m }, "Staff relative").IsSuccess.ShouldBeTrue();
        interim.Recalculate();
        interim.Finalize("NHIB260000011", null, Now).IsSuccess.ShouldBeTrue();
        interim.PatientAmount.ShouldBe(2_030m);

        // Two vials come back, then the other five: ₹70 over the seven, ₹20 and ₹50, not ₹14 and ₹35 over the ten sold. All
        // seven refund the ₹2,030 paid for them.
        var two = VialBack(vials, 2m, Now.AddDays(1));
        var five = VialBack(vials, 5m, Now.AddDays(2));
        List<Charge> all = [onTheDraft, two, five];
        var returned = ReturnCredits.DiscountsReturned(interim, all);
        (returned[two.Id].Line, returned[five.Id].Line).ShouldBe((20m, 50m));
        var givenBack = (Two: ReturnCredits.DiscountGivenBack(interim, two, all), Five: ReturnCredits.DiscountGivenBack(interim, five, all));
        givenBack.ShouldBe((-20m, -50m));
        (two.GrossAmount - givenBack.Two + five.GrossAmount - givenBack.Five).ShouldBe(-interim.PatientAmount);

        // A bill finalized before drafts cut the discount kept all ₹100 on the seven vials: they give back all of it.
        var older = Bill.Draft(FacilityId, BillType.InPatient, false, PatientId, null, null, null, BillPayerTerms.SelfPay(PayerType.Self, null));
        var olderVials = Charge(300m, quantity: 10m, category: ServiceCategory.Consumable, serviceItemId: Medicines);
        olderVials.Description = Injection;
        older.AddCharge(olderVials, true, null).IsSuccess.ShouldBeTrue();
        var olderOnTheDraft = VialBack(olderVials, 3m, Now.AddHours(1));
        older.AddCharge(olderOnTheDraft, true, null).IsSuccess.ShouldBeTrue();
        older.SetUserDiscounts(null, null, new Dictionary<Guid, decimal> { [older.Lines.Single(l => l.ChargeId == olderVials.Id).Id] = 100m }, "Staff relative")
            .IsSuccess.ShouldBeTrue();
        older.Recalculate();
        older.Finalize("NHIB260000012", null, Now).IsSuccess.ShouldBeTrue();
        var seven = VialBack(olderVials, 7m, Now.AddDays(1));
        ReturnCredits.DiscountsReturned(older, [olderOnTheDraft, seven])[seven.Id].Line.ShouldBe(100m);
    }

    [Fact]
    public void A_bills_returns_a_unit_at_a_time_give_back_its_bill_discount_at_most_and_all_of_it_once_everything_came_back()
    {
        // ₹5 off a bill of 1,000 vials of ₹10: the family paid ₹9,995. Each vial's own share of the bill discount, ₹0.005,
        // rounds to ₹0.01: worked out a return at a time, the 1,000 returns gave back ₹10, refunding ₹5 less than was paid.
        var interim = Bill.Draft(FacilityId, BillType.InPatient, false, PatientId, null, null, null, BillPayerTerms.SelfPay(PayerType.Self, null));
        var vials = Charge(10m, quantity: 1_000m, category: ServiceCategory.Consumable, serviceItemId: Medicines);
        vials.Description = Injection;
        interim.AddCharge(vials, true, null).IsSuccess.ShouldBeTrue();
        interim.SetUserDiscounts(null, 5m, new Dictionary<Guid, decimal>(), "Staff relative").IsSuccess.ShouldBeTrue();
        interim.Recalculate();
        interim.Finalize("NHIB260000013", null, Now).IsSuccess.ShouldBeTrue();
        interim.PatientAmount.ShouldBe(9_995m);
        var returns = Enumerable.Range(1, 1_000).Select(i => VialBack(vials, 1m, Now.AddMinutes(i))).ToList();

        // On a bill of returns each takes the bill discount on the vials come back with it, less that on those before it.
        var givenBack = returns.Select(r => ReturnCredits.DiscountGivenBack(interim, r, returns)).ToList();
        givenBack.ShouldAllBe(g => g == 0m || g == -0.01m);
        givenBack.Take(500).Sum().ShouldBe(-2.5m, "half the vials, half the discount");
        givenBack.Sum().ShouldBe(-5m, "every vial back, the whole discount and no more");
        (returns.Sum(r => r.GrossAmount) - givenBack.Sum()).ShouldBe(-interim.PatientAmount, "the refunds are what was paid");
    }

    [Fact]
    public void Returns_credited_in_turn_on_a_payer_shared_bill_give_back_its_bill_discount_at_most()
    {
        // The insurer was billed ₹9,995 for 1,000 vials of ₹10, ₹5 off the bill. They come back a unit at a time and are
        // credited in two goes: each return takes its share of the bill discount after those before it, so the two credits
        // give the insurer back the ₹9,995 to the paisa (worked out a return at a time, they gave back ₹9,990).
        var bill = Bill.Draft(FacilityId, BillType.InPatient, true, PatientId, Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Insurer());
        var vials = Charge(10m, quantity: 1_000m, category: ServiceCategory.Consumable, serviceItemId: Medicines);
        vials.Description = Injection;
        bill.AddCharge(vials, true, null).IsSuccess.ShouldBeTrue();
        bill.SetUserDiscounts(null, 5m, new Dictionary<Guid, decimal>(), "Corporate goodwill").IsSuccess.ShouldBeTrue();
        bill.Recalculate();
        bill.Finalize("NHIB260000014", null, Now).IsSuccess.ShouldBeTrue();
        bill.PayerAmount.ShouldBe(9_995m);
        var returns = Enumerable.Range(1, 1_000).Select(i => VialBack(vials, 1m, Now.AddMinutes(i))).ToList();

        ReturnCredit Credit(IReadOnlyCollection<Charge> batch, IReadOnlyCollection<Charge> before, IReadOnlyDictionary<Guid, decimal> creditedBefore)
        {
            var discounts = ReturnCredits.DiscountsReturned(bill, before.Concat(batch));
            var late = batch.Select(c => new LateReturn(c.Id, c.ServiceItemId, c.Description, c.UnitPrice,
                    new BillLineInput(c.GrossAmount, 0m, c.DiscountPercent, -discounts[c.Id].Line, c.IsDiscountAllowed, c.TaxRate, true),
                    discounts[c.Id].ValueBefore))
                .ToList();
            var split = ReturnCredits.Split(bill, late, creditedBefore);
            split.IsSuccess.ShouldBeTrue(split.Error?.Message);
            return split.Value;
        }

        var first = Credit([.. returns.Take(500)], [], new Dictionary<Guid, decimal>());
        (first.Payer, first.Patient).ShouldBe((4_997.5m, 0m));
        var second = Credit([.. returns.Skip(500)], [.. returns.Take(500)], first.Lines.ToDictionary(l => l.BillLineId, l => l.Payer + l.Patient));
        (second.Payer, second.Patient).ShouldBe((4_997.5m, 0m));
        (first.Payer + second.Payer).ShouldBe(bill.PayerAmount);
    }

    [Fact]
    public void A_return_credited_after_another_on_a_package_bill_is_worked_out_after_it_not_as_if_it_had_not_come_back()
    {
        // The package takes up to ₹10,000 of consumables. The stay used eight kits of ₹1,500, so the patient paid the ₹2,000
        // beyond it. One kit comes back and is credited: ₹1,500 of what was paid beyond the package is refunded.
        var bill = Bill.Draft(FacilityId, BillType.InPatient, true, PatientId, Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
            BillPayerTerms.SelfPay(PayerType.Self, null));
        var kits = Charge(1_500m, quantity: 8m, category: ServiceCategory.Consumable, serviceItemId: Medicines);
        bill.AddCharge(kits, true, null).IsSuccess.ShouldBeTrue();
        var line = bill.Lines.Single();
        bill.ApplyPackageCoverage(new Dictionary<Guid, decimal> { [line.Id] = 10_000m });
        bill.Recalculate();
        bill.Finalize("NHIB260000015", null, Now).IsSuccess.ShouldBeTrue();
        line.NetAmount.ShouldBe(2_000m);
        List<PackageRule> rules = [new(null, ServiceCategory.Consumable, null, 10_000m)];
        var first = VialBack(kits, 1m, Now.AddDays(1));
        var second = VialBack(kits, 1m, Now.AddDays(2));
        ReturnCredits.PackageCover(bill, 40_000m, rules, [first])[first.Id].ShouldBe(0m);

        // Then another comes back. Worked out on its own, as if the first had not come back, it took ₹1,500 more of the ₹500
        // left beyond the package. In turn after the first, it takes that ₹500 and gives the package back ₹1,000.
        ReturnCredits.PackageCover(bill, 40_000m, rules, [second])[second.Id].ShouldBe(0m, "on its own");
        var inTurn = ReturnCredits.PackageCover(bill, 40_000m, rules, [second, first]);
        (inTurn[first.Id], inTurn[second.Id]).ShouldBe((0m, -1_000m));

        // So it is credited for the ₹500, within what is left of the line; on its own it did not fit, and was not credited.
        var creditedBefore = new Dictionary<Guid, decimal> { [line.Id] = 1_500m };
        var split = ReturnCredits.Split(bill, [Late(second, inTurn[second.Id], true)], creditedBefore);
        split.IsSuccess.ShouldBeTrue(split.Error?.Message);
        (split.Value.Payer, split.Value.Patient).ShouldBe((0m, 500m));
        ReturnCredits.Split(bill, [Late(second, 0m, true)], creditedBefore).Error!.Code.ShouldBe("billing.return_not_on_bill");
    }

    [Fact]
    public void After_a_final_bill_a_payer_shared_a_return_is_credited_less_its_share_of_the_staff_line_discount_its_sale_had()
    {
        // The insurer paid ₹2,900 for the injection, ₹100 off its line: the credit is ₹2,900, all of it the insurer's. Before,
        // the ₹3,000 credit did not fit the line's ₹2,900 and could not be credited at all.
        var bill = FinalBill(Insurer(), injectionLineDiscount: 100m);
        InjectionLine(bill).NetAmount.ShouldBe(2_900m);
        var returned = Return();
        var late = new LateReturn(returned.Id, returned.ServiceItemId, returned.Description, returned.UnitPrice,
            new BillLineInput(returned.GrossAmount, 0m, returned.DiscountPercent, -ReturnCredits.DiscountsReturned(bill, [returned])[returned.Id].Line,
                returned.IsDiscountAllowed, returned.TaxRate, true));

        var split = ReturnCredits.Split(bill, [late], new Dictionary<Guid, decimal>());

        split.IsSuccess.ShouldBeTrue(split.Error?.Message);
        (split.Value.Payer, split.Value.Patient).ShouldBe((2_900m, 0m));
        split.Value.Lines.ShouldHaveSingleItem().ShouldBe(new ReturnCreditLine(InjectionLine(bill).Id, 2_900m, 0m));
    }

    [Fact]
    public void A_return_names_only_a_charge_it_can_return_of_the_same_patient_stay_and_service()
    {
        var admissionId = Guid.CreateVersion7();
        var visitId = Guid.CreateVersion7();
        Charge Issued()
        {
            var issued = Charge(3_000m, category: ServiceCategory.Consumable, serviceItemId: Medicines);
            (issued.AdmissionId, issued.VisitId) = (admissionId, visitId);
            return issued;
        }

        ReturnCredits.CanReturn(Issued(), PatientId, admissionId, visitId, Medicines).ShouldBeTrue();
        ReturnCredits.CanReturn(Issued(), Guid.CreateVersion7(), admissionId, visitId, Medicines).ShouldBeFalse("another patient's");
        ReturnCredits.CanReturn(Issued(), PatientId, Guid.CreateVersion7(), visitId, Medicines).ShouldBeFalse("another stay's");
        ReturnCredits.CanReturn(Issued(), PatientId, admissionId, visitId, Guid.CreateVersion7()).ShouldBeFalse("another service's");
        var cancelled = Issued();
        cancelled.Cancel("Ordered in error", Now).IsSuccess.ShouldBeTrue();
        ReturnCredits.CanReturn(cancelled, PatientId, admissionId, visitId, Medicines).ShouldBeFalse("cancelled");
        var credit = Issued();
        credit.Quantity = -1m;
        ReturnCredits.CanReturn(credit, PatientId, admissionId, visitId, Medicines).ShouldBeFalse("a return itself");
        var deleted = Issued();
        deleted.IsDeleted = true;
        ReturnCredits.CanReturn(deleted, PatientId, admissionId, visitId, Medicines).ShouldBeFalse("deleted");

        // An out-patient return names a charge of its visit, of no admission.
        var outPatient = Issued();
        outPatient.AdmissionId = null;
        ReturnCredits.CanReturn(outPatient, PatientId, null, visitId, Medicines).ShouldBeTrue();
        ReturnCredits.CanReturn(outPatient, PatientId, null, Guid.CreateVersion7(), Medicines).ShouldBeFalse("another visit's");
        ReturnCredits.CanReturn(Issued(), PatientId, null, visitId, Medicines).ShouldBeFalse("an admission's, for a return of none");
    }

    [Fact]
    public void The_insurers_share_of_a_return_goes_back_to_the_insurer_and_nothing_to_the_patient()
    {
        var bill = FinalBill(Insurer());
        (bill.PayerAmount, bill.PatientAmount).ShouldBe((50_000m, 0m));

        var credit = Split(bill, Return()).ShouldNotBeNull();

        (credit.Payer, credit.Patient, credit.Amount).ShouldBe((3_000m, 0m, 3_000m));
        credit.Lines.ShouldHaveSingleItem().ShouldBe(new ReturnCreditLine(InjectionLine(bill).Id, 3_000m, 0m), "the line that charged the injection");
    }

    [Fact]
    public void With_a_co_pay_the_return_is_split_as_the_sale_was()
    {
        var bill = FinalBill(Insurer(coPay: 10m));
        (bill.PayerAmount, bill.PatientAmount).ShouldBe((45_000m, 5_000m));

        var credit = Split(bill, Return()).ShouldNotBeNull();

        (credit.Payer, credit.Patient).ShouldBe((2_700m, 300m));
        credit.Returns.ShouldHaveSingleItem().ShouldSatisfyAllConditions(r => r.Payer.ShouldBe(2_700m), r => r.Patient.ShouldBe(300m));
    }

    [Fact]
    public void A_payer_capped_at_its_approved_amount_still_pays_it_so_the_return_is_the_patients()
    {
        var bill = FinalBill(Insurer(cap: 40_000m));
        (bill.PayerAmount, bill.PatientAmount).ShouldBe((40_000m, 10_000m));

        var credit = Split(bill, Return()).ShouldNotBeNull();

        (credit.Payer, credit.Patient).ShouldBe((0m, 3_000m));
    }

    [Fact]
    public void A_return_the_package_absorbed_gives_its_allowance_back_and_nobody_money()
    {
        var bill = FinalBill(Insurer(), coveredByPackage: true);
        InjectionLine(bill).NetAmount.ShouldBe(0m, "the package absorbed the injection");

        var credit = Split(bill, Return(), packageCovered: -3_000m).ShouldNotBeNull();

        (credit.Payer, credit.Patient).ShouldBe((0m, 0m));
        credit.Lines.ShouldBeEmpty();
    }

    [Fact]
    public void A_return_of_a_service_not_on_the_bill_is_not_credited_on_it()
    {
        var bill = FinalBill(Insurer());
        var other = Return();
        other.ServiceItemId = Guid.CreateVersion7();

        var refused = ReturnCredits.Split(bill, [Late(other, 0m, true)], new Dictionary<Guid, decimal>());

        refused.Error!.Code.ShouldBe("billing.return_not_on_bill");
    }

    [Fact]
    public void A_line_credited_already_takes_no_more_than_is_left_of_it()
    {
        var bill = FinalBill(Insurer());
        var injection = InjectionLine(bill);

        var refused = ReturnCredits.Split(bill, [Late(Return(), 0m, true)], new Dictionary<Guid, decimal> { [injection.Id] = 1_000m });

        refused.Error!.Code.ShouldBe("billing.return_not_on_bill");
    }

    [Fact]
    public void The_payers_share_comes_off_what_it_owes_and_counts_with_what_it_will_not_pay()
    {
        var bill = FinalBill(Insurer());

        bill.ApplyPayerCredit(3_000m).IsSuccess.ShouldBeTrue();

        (bill.PayerOutstanding, bill.PayerDisallowedAmount, bill.RefundableAmount).ShouldBe((47_000m, 3_000m, 0m));
        bill.ApplyPayerCredit(47_000.01m).Error!.Code.ShouldBe("billing.payer_credit_exceeds_owed");
        bill.ApplyPayerCredit(0m).Error!.Code.ShouldBe("billing.amount_invalid");
        FinalBill(null).ApplyPayerCredit(10m).Error!.Code.ShouldBe("billing.no_payer");
    }

    [Fact]
    public void Returns_waiting_on_the_final_bill_hold_up_no_discharge_and_say_so()
    {
        var clearance = DischargeClearanceRules.Evaluate(new AdmissionBillingPosition(0, 0m, true, true, 0m, 0m, false, ReturnsToCreditCount: 1, ReturnsToCreditAmount: 3_000m));

        clearance.Cleared.ShouldBeTrue();
        clearance.Outstanding.ShouldBe(0m);
        clearance.Reason.ShouldBe("A return worth ₹3,000.00 waits to be credited on the final bill.");
    }

    [Fact]
    public void A_payers_credit_note_for_returns_comes_off_its_ledger_against_the_bill()
    {
        var day = new TallyDayBook(new DateOnly(2026, 9, 26), [], [], [], [],
            [new TallyCreditNote("NHCN26000031", new DateOnly(2026, 9, 26), CreditNoteKind.PayerReturn, 3_000m) { PayerName = "Star Health", BillNumber = "NHIB260000001" }],
            [], []);

        var voucher = TallyVoucherBuilder.Build(day, new TallyLedgerMap()).ShouldHaveSingleItem();

        voucher.VoucherType.ShouldBe(TallyVoucherBuilder.CreditNoteType);
        var payer = voucher.Entries.Single(e => e.LedgerName == "Star Health");
        (payer.Amount, payer.IsDebit).ShouldBe((3_000m, false));
        payer.BillAllocations.ShouldBe([new AccountingBillAllocation("NHIB260000001", AccountingBillType.AgainstRef, 3_000m)]);
        voucher.Entries.Single(e => e.LedgerName == "Sales Returns & Allowances").IsDebit.ShouldBeTrue();
        voucher.Entries.ShouldNotContain(e => e.LedgerName == "Insurance Disallowances" || e.LedgerName == "Patient Receivables");
    }

    private static BillPayerTerms Insurer(decimal coPay = 0m, decimal? cap = null) =>
        new(PayerType.Insurance, Guid.CreateVersion7(), null, Guid.CreateVersion7(), Guid.CreateVersion7(), coPay, cap);

    /// <summary>
    /// A finalized final bill of ₹50,000: the ₹3,000 injection and ₹47,000 of the stay's other care, on the payer's terms
    /// (self-paying with none); with a package that absorbed the injection when <paramref name="coveredByPackage"/>, and
    /// <paramref name="injectionLineDiscount"/> off the injection's line when given.
    /// </summary>
    private static Bill FinalBill(BillPayerTerms? terms, bool coveredByPackage = false, decimal injectionLineDiscount = 0m)
    {
        var bill = Bill.Draft(FacilityId, BillType.InPatient, true, PatientId, Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
            terms ?? BillPayerTerms.SelfPay(PayerType.Self, null));
        var injection = Charge(3_000m, category: ServiceCategory.Consumable, serviceItemId: Medicines);
        injection.Description = Injection;
        bill.AddCharge(injection, true, null).IsSuccess.ShouldBeTrue();
        bill.AddCharge(Charge(47_000m, category: ServiceCategory.Procedure), true, null).IsSuccess.ShouldBeTrue();
        if (coveredByPackage)
        {
            bill.ApplyPackageCoverage(new Dictionary<Guid, decimal> { [bill.Lines.Single(l => l.ChargeId == injection.Id).Id] = 3_000m });
        }

        if (injectionLineDiscount > 0m)
        {
            bill.SetUserDiscounts(null, null, new Dictionary<Guid, decimal> { [bill.Lines.Single(l => l.ChargeId == injection.Id).Id] = injectionLineDiscount },
                "Staff relative").IsSuccess.ShouldBeTrue();
        }

        bill.Recalculate();
        bill.Finalize("NHIB260000001", null, Now).IsSuccess.ShouldBeTrue();
        return bill;
    }

    /// <summary>
    /// A finalized interim bill of the self-paying stay: the ₹3,000 injection the patient paid (the charge is returned too),
    /// with <paramref name="billDiscountPercent"/> off the bill and <paramref name="lineDiscount"/> off the injection's line
    /// when given.
    /// </summary>
    private static (Bill Bill, Charge Paid) InterimBill(decimal? billDiscountPercent = null, decimal lineDiscount = 0m)
    {
        var interim = Bill.Draft(FacilityId, BillType.InPatient, false, PatientId, Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
            BillPayerTerms.SelfPay(PayerType.Self, null));
        var paid = Charge(3_000m, category: ServiceCategory.Consumable, serviceItemId: Medicines);
        paid.Description = Injection;
        interim.AddCharge(paid, true, null).IsSuccess.ShouldBeTrue();
        if (billDiscountPercent is not null || lineDiscount > 0m)
        {
            var lines = lineDiscount > 0m ? new Dictionary<Guid, decimal> { [interim.Lines.Single().Id] = lineDiscount } : new Dictionary<Guid, decimal>();
            interim.SetUserDiscounts(billDiscountPercent, null, lines, "Staff concession").IsSuccess.ShouldBeTrue();
        }

        interim.Recalculate();
        interim.Finalize("NHIB260000002", null, Now).IsSuccess.ShouldBeTrue();
        return (interim, paid);
    }

    /// <summary>
    /// What the return of one unit of <paramref name="sold"/>, on a self-pay bill of its own, gives back of the discounts its
    /// sale had on <paramref name="sale"/> (<see cref="ReturnCredits.DiscountGivenBack"/>), and what that bill refunds.
    /// </summary>
    private static (decimal GivenBack, decimal Refunded) RefundOf(Bill sale, Charge sold)
    {
        var returned = Return();
        returned.ReturnOfChargeId = sold.Id;
        var givenBack = ReturnCredits.DiscountGivenBack(sale, returned, []);
        var ofReturns = Bill.Draft(FacilityId, BillType.InPatient, false, PatientId, null, null, null, BillPayerTerms.SelfPay(PayerType.Self, null));
        ofReturns.AddCharge(returned, true, null).IsSuccess.ShouldBeTrue();
        ofReturns.Lines.Single().LineDiscountAmount = givenBack;
        ofReturns.Recalculate();
        ofReturns.Finalize("NHIB260000009", null, Now).IsSuccess.ShouldBeTrue();
        ofReturns.PatientAmount.ShouldBe(-ofReturns.RefundableAmount);
        return (givenBack, ofReturns.RefundableAmount);
    }

    /// <summary>
    /// A draft second bill of the self-paying stay (its next interim bill): a ₹5,000 service, and the return of the injection
    /// <paramref name="interim"/> charged, giving back its share of that bill's discount as billing sets it (<see cref="ReturnCredits.DiscountShare"/>).
    /// </summary>
    private static Bill SecondBillWithTheReturn(Bill interim)
    {
        var second = Bill.Draft(FacilityId, BillType.InPatient, false, PatientId, Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
            BillPayerTerms.SelfPay(PayerType.Self, null));
        second.AddCharge(Charge(5_000m, category: ServiceCategory.Procedure), true, null).IsSuccess.ShouldBeTrue();
        var returned = Return();
        returned.ReturnOfChargeId = interim.Lines.Single().ChargeId;
        second.AddCharge(returned, true, null).IsSuccess.ShouldBeTrue();
        var discountBase = interim.Lines.Where(l => l.IsDiscountAllowed).Sum(l => l.TaxableAmount + l.BillDiscountShare);
        second.Lines.Single(l => l.ChargeId == returned.Id).LineDiscountAmount =
            ReturnCredits.DiscountShare(returned.GrossAmount - returned.DiscountAmount, interim.BillDiscountAmount, discountBase);
        second.Recalculate();
        second.PatientAmount.ShouldBe(2_300m, "₹5,000 less the ₹2,700 paid for the injection");
        return second;
    }

    private static BillLine InjectionLine(Bill bill) => bill.Lines.Single(l => l.Description == Injection);

    /// <summary><paramref name="quantity"/> of <paramref name="sold"/> sent back at <paramref name="at"/>, naming the charge, as the IP pharmacy posts it.</summary>
    private static Charge VialBack(Charge sold, decimal quantity, DateTimeOffset at)
    {
        var returned = Charge(sold.UnitPrice, quantity: -quantity, category: ServiceCategory.Consumable, serviceItemId: sold.ServiceItemId, serviceDate: at);
        returned.Description = "Returned: " + sold.Description;
        returned.ReturnOfChargeId = sold.Id;
        return returned;
    }

    /// <summary>The injection sent back unopened, as the IP pharmacy posts it.</summary>
    private static Charge Return()
    {
        var returned = Charge(3_000m, quantity: -1m, category: ServiceCategory.Consumable, serviceItemId: Medicines, serviceDate: Now.AddDays(1));
        returned.Description = "Returned: " + Injection;
        return returned;
    }

    private static LateReturn Late(Charge charge, decimal packageCovered, bool payerPayable) => new(
        charge.Id, charge.ServiceItemId, charge.Description, charge.UnitPrice,
        new BillLineInput(charge.GrossAmount, packageCovered, charge.DiscountPercent, 0m, charge.IsDiscountAllowed, charge.TaxRate, payerPayable));

    private static ReturnCredit? Split(Bill bill, Charge returned, decimal packageCovered = 0m)
    {
        var split = ReturnCredits.Split(bill, [Late(returned, packageCovered, true)], new Dictionary<Guid, decimal>());
        split.IsSuccess.ShouldBeTrue(split.Error?.Message);
        return split.Value;
    }
}
