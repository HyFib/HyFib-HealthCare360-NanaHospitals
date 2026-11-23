using HyFib.HealthCare360.Modules.Diagnostics.Services;
using HyFib.HealthCare360.Platform.Organization;

namespace HyFib.HealthCare360.Modules.Diagnostics.Tests.Laboratory;

/// <summary>The doctor a counter order names decides who gets the results: an active doctor who consults at the lab's facility.</summary>
public sealed class CounterOrderDoctorTests
{
    private static readonly Guid Lab = Guid.CreateVersion7();
    private static readonly Guid Annexe = Guid.CreateVersion7();

    [Theory]
    [InlineData(PractitionerKind.Consultant)]
    [InlineData(PractitionerKind.Resident)]
    [InlineData(PractitionerKind.Visiting)]
    public void Every_kind_of_doctor_may_be_named(PractitionerKind kind) =>
        LabOrderService.CanOrderAtCounter(true, kind, [], Lab).ShouldBeTrue();

    [Theory]
    [InlineData(PractitionerKind.Nurse)]
    [InlineData(PractitionerKind.Therapist)]
    [InlineData(PractitionerKind.Technician)]
    [InlineData(PractitionerKind.Dietitian)]
    [InlineData(PractitionerKind.Other)]
    public void Staff_who_are_not_doctors_are_refused(PractitionerKind kind) =>
        LabOrderService.CanOrderAtCounter(true, kind, [], Lab).ShouldBeFalse();

    [Fact]
    public void An_inactive_doctor_is_refused() =>
        LabOrderService.CanOrderAtCounter(false, PractitionerKind.Consultant, [], Lab).ShouldBeFalse();

    [Fact]
    public void A_doctor_who_consults_only_elsewhere_is_refused_and_one_listing_the_facility_or_none_is_accepted()
    {
        LabOrderService.CanOrderAtCounter(true, PractitionerKind.Consultant, [Annexe], Lab).ShouldBeFalse();
        LabOrderService.CanOrderAtCounter(true, PractitionerKind.Consultant, [Annexe, Lab], Lab).ShouldBeTrue();
    }
}
