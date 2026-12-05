using HyFib.HealthCare360.Modules.Pharmacy.Services;

namespace HyFib.HealthCare360.Modules.Pharmacy.Tests;

/// <summary>
/// Pharmacy's steps of an out-patient visit's journey (SRS 2.3.D): the pharmacy, done once every prescription of the visit is
/// dispensed or closed saying why the rest was not (OPW-05), and the pharmacy bill, settled once no invoice leaves the patient
/// anything to pay or what is left is on credit to the visit's payer (OPW-06).
/// </summary>
public sealed class OutpatientJourneyPharmacyTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 5, 0, 0, TimeSpan.Zero);
    private static readonly Guid Pharmacist = Guid.CreateVersion7();

    private static PharmacyJourneySource.EntryFacts Entry(string number, QueueEntryStatus status, PharmacyRemainder? remainder = null, int openLines = 0,
        string? closeReason = null, DateTimeOffset? at = null) =>
        new(Guid.CreateVersion7(), number, status, remainder, closeReason, null, at ?? Now, Pharmacist, openLines);

    private static PharmacyJourneySource.SaleFacts Sale(string invoice, SaleStatus status, decimal due, DateTimeOffset? soldAt = null) =>
        new(invoice, status, 46m, due, soldAt ?? Now, Pharmacist);

    [Fact]
    public void A_visit_that_sent_no_medicines_to_the_pharmacy_needs_neither_the_pharmacy_nor_its_bill()
    {
        var pharmacy = PharmacyJourneySource.Pharmacy([]);
        var bill = PharmacyJourneySource.Bill([], pharmacyPending: false, payerCovers: false);

        (pharmacy.Status, bill.Status).ShouldBe((OutpatientStepStatus.NotApplicable, OutpatientStepStatus.NotApplicable));
    }

    [Fact]
    public void A_prescription_still_open_at_the_pharmacy_holds_the_step_and_says_how_much_is_left()
    {
        var pharmacy = PharmacyJourneySource.Pharmacy(
        [
            Entry("NHRX260000041", QueueEntryStatus.Dispensed),
            Entry("NHRX260000042", QueueEntryStatus.PartiallyDispensed, openLines: 1),
            Entry("NHRX260000043", QueueEntryStatus.Pending, openLines: 2),
        ]);

        (pharmacy.Status, pharmacy.HoldCode).ShouldBe((OutpatientStepStatus.Pending, "opd.pharmacy_pending"));
        pharmacy.Summary.ShouldStartWith("Prescription NHRX260000042: 1 medicine not dispensed; Prescription NHRX260000043: 2 medicines not dispensed: ");
        PharmacyJourneySource.Bill([], pharmacyPending: true, payerCovers: false).HoldCode.ShouldBe("opd.pharmacy_bill_pending");
    }

    [Fact]
    public void Every_prescription_dispensed_or_closed_with_why_the_rest_was_not_resolves_the_step_with_the_last_to_close()
    {
        var pharmacist = Guid.CreateVersion7();
        var last = new PharmacyJourneySource.EntryFacts(Guid.CreateVersion7(), "NHRX260000044", QueueEntryStatus.Cancelled, PharmacyRemainder.BoughtOutside,
            "Cheaper outside", null, Now.AddMinutes(30), pharmacist, 0);

        var pharmacy = PharmacyJourneySource.Pharmacy(
        [
            Entry("NHRX260000041", QueueEntryStatus.Dispensed),
            Entry("NHRX260000042", QueueEntryStatus.Dispensed, PharmacyRemainder.NotInStock),
            Entry("NHRX260000043", QueueEntryStatus.Dispensed, PharmacyRemainder.Declined),
            last,
            Entry("NHRX260000045", QueueEntryStatus.Cancelled, closeReason: "Prescriber cancelled"),
        ]);

        (pharmacy.Status, pharmacy.ByUserId, pharmacy.At).ShouldBe((OutpatientStepStatus.Done, (Guid?)pharmacist, (DateTimeOffset?)Now.AddMinutes(30)));
        pharmacy.Summary.ShouldBe(
            "Prescription NHRX260000041 dispensed; Prescription NHRX260000042 dispensed, the rest not in stock; "
            + "Prescription NHRX260000043 dispensed, the rest declined by the patient; Prescription NHRX260000044 not dispensed: bought outside; "
            + "Prescription NHRX260000045 closed: Prescriber cancelled");
    }

    [Fact]
    public void An_invoice_with_a_balance_the_patient_owes_holds_the_bill_and_one_paid_settles_it()
    {
        var owed = PharmacyJourneySource.Bill([Sale("NHPH260000101", SaleStatus.Paid, 0), Sale("NHPH260000102", SaleStatus.PartiallyPaid, 26m)],
            pharmacyPending: false, payerCovers: false);
        var paid = PharmacyJourneySource.Bill([Sale("NHPH260000101", SaleStatus.Paid, 0), Sale("NHPH260000102", SaleStatus.Paid, 0, Now.AddMinutes(5))],
            pharmacyPending: false, payerCovers: false);

        (owed.Status, owed.HoldCode).ShouldBe((OutpatientStepStatus.Pending, "opd.pharmacy_bill_pending"));
        owed.Summary.ShouldBe("Invoice NHPH260000102: Rs.26.00 due: collect it at the pharmacy counter.");
        (paid.Status, paid.Summary, paid.At).ShouldBe((OutpatientStepStatus.Done, "Invoice NHPH260000101, NHPH260000102 paid", (DateTimeOffset?)Now.AddMinutes(5)));
    }

    [Fact]
    public void A_balance_left_on_credit_settles_the_bill_only_when_a_payer_stands_behind_the_visit()
    {
        IReadOnlyList<PharmacyJourneySource.SaleFacts> sales = [Sale("NHPH260000103", SaleStatus.Credit, 46m)];

        var covered = PharmacyJourneySource.Bill(sales, pharmacyPending: false, payerCovers: true);
        var selfPaying = PharmacyJourneySource.Bill(sales, pharmacyPending: false, payerCovers: false);

        (covered.Status, covered.Summary).ShouldBe((OutpatientStepStatus.Done, "Invoice NHPH260000103 on credit to the visit's payer"));
        selfPaying.Status.ShouldBe(OutpatientStepStatus.Pending);
    }

    [Fact]
    public void Closing_a_visits_prescription_keeps_why_the_rest_was_not_dispensed_and_dispensing_again_clears_it()
    {
        var entry = PharmacyQueueEntry.FromPrescription(QueueEntryTests.Prescription(), Now);
        entry.RecordDispensed(entry.Lines[0].Id, 10, Now).IsSuccess.ShouldBeTrue();

        entry.Close("The patient will buy the rest outside", PharmacyRemainder.BoughtOutside, Now).IsSuccess.ShouldBeTrue();

        (entry.Status, entry.Remainder, entry.CloseReason).ShouldBe((QueueEntryStatus.Dispensed, (PharmacyRemainder?)PharmacyRemainder.BoughtOutside,
            "The patient will buy the rest outside"));
        entry.IsVisitPrescription.ShouldBeTrue();
    }

    [Fact]
    public void The_visits_pharmacy_is_resolved_only_by_a_closed_prescription_of_its_own_not_an_open_one_a_refill_or_an_in_patients()
    {
        var entry = PharmacyQueueEntry.FromPrescription(QueueEntryTests.Prescription(), Now);
        var other = Guid.CreateVersion7();

        entry.ResolveVisitPharmacy([other, entry.Id], Pharmacist, Now);
        entry.DomainEvents.OfType<VisitPharmacyResolved>().ShouldBeEmpty("the prescription is still open");

        entry.Close("Not in stock anywhere in town", PharmacyRemainder.NotInStock, Now).IsSuccess.ShouldBeTrue();
        entry.ResolveVisitPharmacy([other, entry.Id], Pharmacist, Now);

        var resolved = entry.DomainEvents.OfType<VisitPharmacyResolved>().ShouldHaveSingleItem();
        (resolved.VisitId, resolved.PatientId, resolved.FacilityId, resolved.ByUserId, resolved.At).ShouldBe(
            (entry.VisitId!.Value, entry.PatientId, entry.FacilityId, (Guid?)Pharmacist, Now));
        resolved.QueueEntryIds.ShouldBe([other, entry.Id]);

        var inpatient = PharmacyQueueEntry.FromPrescription(QueueEntryTests.Prescription(inpatient: true), Now);
        inpatient.Close("Discharged", Now).IsSuccess.ShouldBeTrue();
        inpatient.IsVisitPrescription.ShouldBeFalse();
        inpatient.ResolveVisitPharmacy([inpatient.Id], Pharmacist, Now);
        inpatient.DomainEvents.OfType<VisitPharmacyResolved>().ShouldBeEmpty();

        var refill = PharmacyQueueEntry.FromPrescription(QueueEntryTests.Prescription(), Now);
        refill.RefillOfEntryId = entry.Id;
        refill.Close("Patient left", Now).IsSuccess.ShouldBeTrue();
        refill.IsVisitPrescription.ShouldBeFalse();
    }

    [Fact]
    public void A_visits_invoice_tells_the_journey_it_is_settled_when_paid_or_on_the_payers_credit_and_not_while_the_patient_owes()
    {
        static PharmacySale Sold(Guid? visitId, params SalePayment[] payments)
        {
            var sale = new PharmacySale
            {
                FacilityId = Guid.CreateVersion7(),
                InvoiceNumber = "NHPH260000104",
                SoldAt = Now,
                PatientId = Guid.CreateVersion7(),
                VisitId = visitId,
            };
            var item = new PharmacySaleItem { ItemName = "Paracetamol 500 mg", BatchNumber = "PC1", UnitMrp = 46m, Quantity = 1, GstRate = 12 };
            item.Price(0);
            sale.Items.Add(item);
            sale.Complete(payments, creditAllowed: true, Now, Pharmacist).IsSuccess.ShouldBeTrue();
            return sale;
        }

        var visit = Guid.CreateVersion7();
        var paid = Sold(visit, new SalePayment(PaymentMode.Cash, 46m, null));
        var onCredit = Sold(visit, new SalePayment(PaymentMode.Cash, 20m, null), new SalePayment(PaymentMode.Credit, 26m, null));
        var owed = Sold(visit, new SalePayment(PaymentMode.Cash, 20m, null), new SalePayment(PaymentMode.Credit, 26m, null));
        var counter = Sold(null, new SalePayment(PaymentMode.Cash, 46m, null));

        paid.SettleForVisit(payerCovers: false, Pharmacist, Now);
        onCredit.SettleForVisit(payerCovers: true, Pharmacist, Now);
        owed.SettleForVisit(payerCovers: false, Pharmacist, Now);
        counter.SettleForVisit(payerCovers: false, Pharmacist, Now);

        var settled = paid.DomainEvents.OfType<VisitBillSettled>().ShouldHaveSingleItem();
        settled.ShouldBe(new VisitBillSettled(visit, paid.PatientId!.Value, paid.FacilityId, OutpatientBill.Pharmacy, paid.Id, "NHPH260000104", 46m,
            VisitBillSettlement.Paid, Pharmacist, Now) with
        { OccurredAt = settled.OccurredAt });
        onCredit.DomainEvents.OfType<VisitBillSettled>().ShouldHaveSingleItem().Settlement.ShouldBe(VisitBillSettlement.OnPayerCredit);
        owed.DomainEvents.OfType<VisitBillSettled>().ShouldBeEmpty();
        counter.DomainEvents.OfType<VisitBillSettled>().ShouldBeEmpty();
    }
}
