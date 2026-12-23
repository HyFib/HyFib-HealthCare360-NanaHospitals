using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Modules.Pharmacy.Tests;

/// <summary>
/// The IP pharmacy indents and issues only on the patient's own stay, in its facility, while the stay goes on
/// (<see cref="InpatientStays.Refusal"/>): an admission the client names for another patient, or of another facility, would
/// put this patient's medicines and their charges on someone else's stay. InpatientPharmacyService asks it, from Inpatient's
/// directory, before anything is stored or charged; IpStayCheckTests (integration tests) runs it over the API.
/// </summary>
public sealed class InpatientStayTests
{
    private static readonly Guid Ravi = Guid.Parse("0192a000-0000-7000-8000-00000000d901");
    private static readonly Guid Meena = Guid.Parse("0192a000-0000-7000-8000-00000000d902");
    private static readonly Guid Theni = Guid.Parse("0192a000-0000-7000-8000-00000000d9f1");
    private static readonly Guid Annexe = Guid.Parse("0192a000-0000-7000-8000-00000000d9f2");

    [Fact]
    public void The_patients_own_stay_going_on_in_this_facility_takes_indents_and_issues() =>
        InpatientStays.Refusal(Stay(Ravi), Ravi, Theni).ShouldBeNull();

    [Fact]
    public void Another_patients_stay_is_refused_as_a_wrong_admission()
    {
        // The ward picked Ravi, but the admission sent is Meena's: Ravi's morphine would go on Meena's bill.
        var refusal = InpatientStays.Refusal(Stay(Meena), Ravi, Theni).ShouldNotBeNull();

        refusal.Type.ShouldBe(ErrorType.Validation);
        refusal.Fields.ShouldNotBeNull().Keys.ShouldBe(["admissionId"]);
        refusal.Message.ShouldContain("not this patient's");
        refusal.Message.ShouldNotContain("NHIP26000042", Case.Sensitive, "the other patient's admission number is theirs, not shown back");
    }

    [Fact]
    public void An_admission_nobody_has_is_refused_as_a_wrong_admission()
    {
        var refusal = InpatientStays.Refusal(null, Ravi, Theni).ShouldNotBeNull();

        refusal.Type.ShouldBe(ErrorType.Validation);
        refusal.Fields.ShouldNotBeNull().Keys.ShouldBe(["admissionId"]);
    }

    [Fact]
    public void A_stay_in_another_facility_is_refused_as_a_wrong_admission()
    {
        var refusal = InpatientStays.Refusal(Stay(Ravi, facilityId: Annexe), Ravi, Theni).ShouldNotBeNull();

        refusal.Type.ShouldBe(ErrorType.Validation);
        refusal.Fields.ShouldNotBeNull().Keys.ShouldBe(["admissionId"]);
        refusal.Message.ShouldContain("another facility");
    }

    [Theory]
    [InlineData(StayStatus.Discharged, "admission.closed")]
    [InlineData(StayStatus.Cancelled, "admission.cancelled")]
    public void A_stay_that_ended_or_was_cancelled_takes_nothing_more(StayStatus status, string code)
    {
        var refusal = InpatientStays.Refusal(Stay(Ravi, status), Ravi, Theni).ShouldNotBeNull();

        (refusal.Type, refusal.Code).ShouldBe((ErrorType.BusinessRule, code));
        refusal.Message.ShouldContain("NHIP26000042");
    }

    [Fact]
    public void The_ward_returns_medicine_until_the_patient_is_discharged()
    {
        InpatientStays.ReturnRefusal(Stay(Ravi)).ShouldBeNull();
        InpatientStays.ReturnRefusal(Stay(Ravi, StayStatus.Cancelled)).ShouldBeNull("medicine issued on an admission made in error still comes back");
        InpatientStays.ReturnRefusal(null).ShouldBeNull();

        var refusal = InpatientStays.ReturnRefusal(Stay(Ravi, StayStatus.Discharged)).ShouldNotBeNull();
        refusal.Code.ShouldBe("pharmacy.return_after_discharge");
        refusal.Message.ShouldContain("NHIP26000042");
    }

    [Fact]
    public void A_mismatch_is_named_before_the_stays_status()
    {
        // Meena's stay has ended: what is wrong with the request is first that the stay is not Ravi's.
        InpatientStays.Refusal(Stay(Meena, StayStatus.Discharged), Ravi, Theni).ShouldNotBeNull().Fields.ShouldNotBeNull().Keys.ShouldBe(["admissionId"]);
    }

    private static readonly Guid StayVisit = Guid.Parse("0192a000-0000-7000-8000-00000000d9b1");

    [Fact]
    public void No_visit_named_is_charged_to_the_stays_own_visit()
    {
        var visit = InpatientStays.VisitFor(Stay(Ravi), null);

        visit.IsSuccess.ShouldBeTrue();
        visit.Value.ShouldBe(StayVisit);
    }

    [Fact]
    public void The_stays_own_visit_named_is_kept()
    {
        var visit = InpatientStays.VisitFor(Stay(Ravi), StayVisit);

        visit.IsSuccess.ShouldBeTrue();
        visit.Value.ShouldBe(StayVisit);
    }

    [Fact]
    public void Another_visit_is_refused_as_a_wrong_visit_id_and_not_named_back()
    {
        var refused = InpatientStays.VisitFor(Stay(Ravi), Guid.Parse("0192a000-0000-7000-8000-00000000d9b2"));

        refused.IsFailure.ShouldBeTrue();
        refused.Error!.Type.ShouldBe(ErrorType.Validation);
        refused.Error.Fields.ShouldNotBeNull().Keys.ShouldBe(["visitId"]);
    }

    [Fact]
    public void A_stay_with_no_visit_takes_no_named_visit()
    {
        var stay = Stay(Ravi) with { VisitId = null };

        InpatientStays.VisitFor(stay, null).Value.ShouldBeNull();
        InpatientStays.VisitFor(stay, Guid.CreateVersion7()).Error!.Fields.ShouldNotBeNull().Keys.ShouldBe(["visitId"]);
    }

    [Fact]
    public void An_issue_from_the_queue_or_an_indent_is_charged_to_the_stays_own_visit_whatever_visit_it_carries()
    {
        var other = Guid.Parse("0192a000-0000-7000-8000-00000000d9b3");
        InpatientStays.ChargedVisit(Stay(Ravi), StayVisit).ShouldBe(StayVisit);
        InpatientStays.ChargedVisit(Stay(Ravi), null).ShouldBe(StayVisit);
        InpatientStays.ChargedVisit(Stay(Ravi), other).ShouldBe(StayVisit, "another of the patient's visits does not take the charge");
        InpatientStays.ChargedVisit(Stay(Ravi) with { VisitId = null }, other).ShouldBeNull();
    }

    /// <summary>A stay as Inpatient's directory gives it (an open stay may have its discharge begun: take-home medicines go then).</summary>
    private static StaySummary Stay(Guid patientId, StayStatus status = StayStatus.Open, Guid? facilityId = null) =>
        new(Guid.Parse("0192a000-0000-7000-8000-00000000d9a1"), "NHIP26000042", patientId, status)
        {
            FacilityId = facilityId ?? Theni,
            VisitId = StayVisit,
        };
}
