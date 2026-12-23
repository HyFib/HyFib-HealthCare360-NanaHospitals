using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.SharedKernel;
using static HyFib.HealthCare360.Modules.Billing.Tests.TestData;

namespace HyFib.HealthCare360.Modules.Billing.Tests;

/// <summary>A visit's consultation and its investigations come out as separate bills (Nana Hospitals, 23 Dec 2026).</summary>
public sealed class OpBillKindsTests
{
    [Fact]
    public void Lab_scans_and_heart_tests_are_investigations_and_all_else_goes_with_the_consultation()
    {
        var investigations = Enum.GetValues<ServiceCategory>().Where(c => OpBillKinds.For(c) == OpBillKind.Investigation);

        investigations.ShouldBe([ServiceCategory.Laboratory, ServiceCategory.Radiology, ServiceCategory.Cardiology], ignoreOrder: true);
    }

    [Fact]
    public void A_package_and_a_pre_authorisation_keep_a_visit_on_one_bill()
    {
        var selfPay = BillPayerTerms.SelfPay(PayerType.Self, null);

        OpBillKinds.BilledApart(selfPay, packageId: null).ShouldBeTrue();
        OpBillKinds.BilledApart(selfPay, Guid.CreateVersion7()).ShouldBeFalse("A package's price covers services of both kinds.");
        OpBillKinds.BilledApart(selfPay with { PreAuthorizationId = Guid.CreateVersion7() }, packageId: null)
            .ShouldBeFalse("One approval is claimed once, and its limit counts once.");
    }

    [Fact]
    public void Only_an_op_draft_is_told_what_it_holds()
    {
        var draft = DraftBill(null, Charge(500m));
        draft.OpKind.ShouldBe(OpBillKind.Whole, "A bill made before the split holds all the visit's services.");
        draft.HoldOnly(OpBillKind.Consultation).IsSuccess.ShouldBeTrue();
        draft.OpKind.ShouldBe(OpBillKind.Consultation);

        FinalizedBill(Charge(500m)).HoldOnly(OpBillKind.Investigation).Error!.Code.ShouldBe("billing.bill_not_draft");
        Bill.Draft(FacilityId, BillType.InPatient, true, PatientId, null, Guid.CreateVersion7(), Guid.CreateVersion7(), BillPayerTerms.SelfPay(PayerType.Self, null))
            .HoldOnly(OpBillKind.Consultation).Error!.Code.ShouldBe("billing.use_ip_account");
    }
}
