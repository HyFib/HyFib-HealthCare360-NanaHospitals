using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.SpecialtyCare.Services;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Services;

/// <summary>
/// The notices about a unit already issued from a donation another unit of which caused a transfusion reaction. Those that go
/// to every holder of a permission in the facility (the ward, the blood bank) name the patient by UHID only, never by name;
/// the requesting doctor's own notice names the patient, as the restricted initials for a restricted (VIP) patient. A unit
/// being transfused is stopped, the patient assessed and the bag returned; one not yet started is not started.
/// </summary>
public sealed class SiblingRecallNoticesTests
{
    private const string Uhid = "NH26000456";
    private const string Name = "Lakshmi Ammal";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_facility_wide_notices_name_the_patient_by_uhid_only(bool transfusing)
    {
        foreach (var body in new[]
                 {
                     SiblingRecallNotices.Ward("NHBB26000412-PL", Uhid, "NHBB26000412-FF", transfusing),
                     SiblingRecallNotices.BloodBank("NHBB26000412-PL", Uhid, "NHBB26000412-FF", transfusing),
                 })
        {
            body.ShouldContain(Uhid);
            body.ShouldContain("NHBB26000412-PL");
            body.ShouldContain("NHBB26000412-FF");
        }
    }

    [Fact]
    public void A_unit_being_transfused_is_stopped_and_one_not_yet_started_is_not_started()
    {
        SiblingRecallNotices.Ward("NHBB26000412-PL", Uhid, "NHBB26000412-FF", transfusing: true)
            .ShouldEndWith("Its transfusion is marked stopped in the record: stop the bag now, assess the patient, and return the bag to the blood bank.");
        SiblingRecallNotices.WardTitle(transfusing: true).ShouldBe("Stop this blood transfusion");

        var notStarted = SiblingRecallNotices.Ward("NHBB26000412-PL", Uhid, "NHBB26000412-FF", transfusing: false);
        notStarted.ShouldEndWith("Do not start it; return it to the blood bank.");
        notStarted.ShouldNotContain("stop the bag");
        SiblingRecallNotices.WardTitle(transfusing: false).ShouldBe("Do not give this blood unit");
    }

    [Fact]
    public void The_requesting_doctor_is_told_the_patients_name_restricted_for_a_restricted_patient()
    {
        var named = SiblingRecallNotices.Doctor("NHBB26000412-PL", Uhid, Name, restricted: false, "NHBB26000412-FF", transfusing: false);
        named.ShouldContain($"{Name} ({Uhid})");

        var restricted = SiblingRecallNotices.Doctor("NHBB26000412-PL", Uhid, Name, restricted: true, "NHBB26000412-FF", transfusing: true);
        restricted.ShouldContain($"{PatientNames.Restricted(Name)} ({Uhid})");
        restricted.ShouldNotContain(Name);
        restricted.ShouldEndWith("Its transfusion is marked stopped in the record: stop the bag now, assess the patient, and return the bag to the blood bank.");
    }
}
