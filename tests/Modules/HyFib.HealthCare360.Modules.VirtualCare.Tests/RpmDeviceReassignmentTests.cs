using HyFib.HealthCare360.Modules.VirtualCare.Domain;

namespace HyFib.HealthCare360.Modules.VirtualCare.Tests;

/// <summary>
/// A device given to another patient keeps its key, so a store-and-forward device's queued readings arrive after the
/// change: those it measured before it was assigned to the new patient were the previous patient's (review IV-3).
/// </summary>
public sealed class RpmDeviceReassignmentTests
{
    private static readonly DateTimeOffset Monday = new(2026, 9, 28, 4, 30, 0, TimeSpan.Zero);

    private static RpmEnrollment Enrollment() => new() { Id = Guid.NewGuid(), PatientId = Guid.NewGuid(), Status = RpmEnrollmentStatus.Active };

    [Fact]
    public void Readings_measured_before_the_device_was_assigned_to_the_patient_are_not_theirs()
    {
        var device = new RpmDevice { SerialNumber = "BP-104", Type = RpmDeviceType.BpMonitor };
        device.AssignTo(Enrollment(), Monday);
        var reassignedAt = Monday.AddDays(3).AddMilliseconds(400);

        device.AssignTo(Enrollment(), reassignedAt);

        device.MeasuredForCurrentPatient(reassignedAt.AddMinutes(-20)).ShouldBeFalse("measured by the previous patient, still queued on the device");
        device.MeasuredForCurrentPatient(reassignedAt.AddMinutes(5)).ShouldBeTrue();
        device.MeasuredForCurrentPatient(new DateTimeOffset(2026, 10, 1, 4, 30, 0, TimeSpan.Zero)).ShouldBeTrue(
            "devices time-stamp to the second: the second it was assigned in counts");
    }

    [Fact]
    public void Assigning_it_again_to_the_same_enrolment_keeps_the_time_it_was_assigned()
    {
        var enrollment = Enrollment();
        var device = new RpmDevice { SerialNumber = "GLU-9", Type = RpmDeviceType.Glucometer };
        device.AssignTo(enrollment, Monday);

        device.AssignTo(enrollment, Monday.AddDays(2));

        device.AssignedAt.ShouldBe(Monday);
        device.MeasuredForCurrentPatient(Monday.AddDays(1)).ShouldBeTrue("the patient's own readings since Monday stay theirs");
    }

    [Fact]
    public void A_device_taken_back_has_no_patient_to_check_against()
    {
        var device = new RpmDevice { SerialNumber = "WT-3", Type = RpmDeviceType.WeightScale };
        device.AssignTo(Enrollment(), Monday);

        device.AssignTo(null, Monday.AddDays(1));

        (device.EnrollmentId, device.AssignedAt).ShouldBe((null, null));
        device.MeasuredForCurrentPatient(Monday).ShouldBeTrue();
    }
}
