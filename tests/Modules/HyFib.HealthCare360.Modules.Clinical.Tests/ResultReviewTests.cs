using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Clinical.Tests;

/// <summary>A released report on the doctor's results to review (EMR-01): one review per report, re-opened by later releases.</summary>
public sealed class ResultReviewTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 2, 5, 0, 0, TimeSpan.Zero);

    private static ResultReview Review(bool critical) => new()
    {
        PatientId = Guid.CreateVersion7(),
        ReportId = Guid.CreateVersion7(),
        Kind = DiagnosticKind.Laboratory,
        Title = "Kidney function test",
        HasCriticalFindings = critical,
        ReleasedAt = Now,
    };

    [Fact]
    public void A_critical_result_not_yet_acknowledged_stays_critical_whatever_is_released_after_it()
    {
        var review = Review(critical: true);

        review.Reopen("Complete blood count", hasCriticalFindings: false, Now.AddHours(2));

        review.HasCriticalFindings.ShouldBeTrue("The critical potassium has not been seen yet.");
        review.Title.ShouldBe("Complete blood count");
        review.ReleasedAt.ShouldBe(Now.AddHours(2));
        review.IsReviewed.ShouldBeFalse();
    }

    [Fact]
    public void A_release_after_the_acknowledgement_needs_a_fresh_review_with_its_own_flag()
    {
        var review = Review(critical: true);
        review.Acknowledge(Guid.CreateVersion7(), "Potassium corrected", Now.AddMinutes(30)).IsSuccess.ShouldBeTrue();

        review.Reopen("Complete blood count", hasCriticalFindings: false, Now.AddHours(2));

        review.IsReviewed.ShouldBeFalse();
        review.ReviewNote.ShouldBeNull();
        review.HasCriticalFindings.ShouldBeFalse("The critical result was acknowledged; what came after is not critical.");

        review.Reopen("Kidney function test (amended)", hasCriticalFindings: true, Now.AddHours(3));
        review.HasCriticalFindings.ShouldBeTrue();
    }

    private static readonly Guid OrderDoctor = Guid.CreateVersion7();
    private static readonly Guid OtherDoctor = Guid.CreateVersion7();
    private static readonly Guid OrderFacility = Guid.CreateVersion7();
    private static readonly Guid ReportFacility = Guid.CreateVersion7();

    [Fact]
    public void The_clinical_orders_doctor_and_facility_win_over_the_events()
    {
        var (doctor, facility) = ResultReview.Route(OrderDoctor, OrderFacility, OtherDoctor, ReportFacility);

        doctor.ShouldBe(OrderDoctor);
        facility.ShouldBe(OrderFacility);
    }

    [Fact]
    public void A_counter_order_without_a_clinical_order_goes_to_the_events_doctor_and_facility()
    {
        var (doctor, facility) = ResultReview.Route(null, null, OtherDoctor, ReportFacility);

        doctor.ShouldBe(OtherDoctor);
        facility.ShouldBe(ReportFacility);
    }

    [Fact]
    public void With_neither_there_is_no_doctor_and_an_empty_facility()
    {
        var (doctor, facility) = ResultReview.Route(null, null, null, null);

        doctor.ShouldBeNull();
        facility.ShouldBe(Guid.Empty);
    }

    [Fact]
    public void A_review_filed_without_a_doctor_or_facility_is_completed_and_one_that_has_them_is_left_alone()
    {
        var orphan = Review(critical: false);
        orphan.FillMissingRouting(OtherDoctor, ReportFacility);
        orphan.PractitionerId.ShouldBe(OtherDoctor);
        orphan.FacilityId.ShouldBe(ReportFacility);

        orphan.FillMissingRouting(OrderDoctor, OrderFacility);
        orphan.PractitionerId.ShouldBe(OtherDoctor);
        orphan.FacilityId.ShouldBe(ReportFacility);
    }
}
