using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Services;

namespace HyFib.HealthCare360.Modules.Billing.Tests;

/// <summary>
/// Medicines an IP bill collects for the pharmacy's own GSTIN are the pharmacy's supply: a hospital debit note cannot raise
/// them, so the hospital's GST returns never report them.
/// </summary>
public sealed class PharmacyLineDebitNoteTests
{
    private const string Pharmacy = "33AABCP5678G1ZB";

    [Fact]
    public void A_hospital_debit_note_cannot_raise_a_line_the_bill_collects_for_the_pharmacy()
    {
        var medicine = TestData.Charge(112m);
        medicine.SupplierGstin = Pharmacy;
        var bill = TestData.FinalizedBill(TestData.Charge(500m, taxRate: 18m), medicine);
        var pharmacyLine = bill.Lines.Single(l => l.SupplierGstin is not null);

        var refused = DebitNoteService.Lines(bill, new DebitNotePayload(bill.Id, DebitNoteParty.Patient, "Short charged", [new DebitNoteLinePayload(pharmacyLine.Id, 10m)]));

        refused.IsFailure.ShouldBeTrue();
        refused.Error!.Code.ShouldBe("billing.debit_on_pharmacy_line");

        var hospitalLine = bill.Lines.Single(l => l.SupplierGstin is null);
        DebitNoteService.Lines(bill, new DebitNotePayload(bill.Id, DebitNoteParty.Patient, "Short charged", [new DebitNoteLinePayload(hospitalLine.Id, 10m)]))
            .IsSuccess.ShouldBeTrue();
    }
}
