using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Clinical.Tests;

/// <summary>
/// The medical records and check-up lists apply the restricted-record rule as the doctor's worklist does: a restricted
/// (VIP) patient the user may not open is named by initials, a confidential one keeps the name, and either loses the free
/// text that may carry clinical facts; the UHID and the work stay.
/// </summary>
public sealed class ListPrivacyTests
{
    private static readonly Guid Vip = Guid.CreateVersion7();
    private static readonly Guid Confidential = Guid.CreateVersion7();
    private static readonly Guid Ordinary = Guid.CreateVersion7();

    private static readonly IReadOnlyDictionary<Guid, ChartWithholding> Withheld = new Dictionary<Guid, ChartWithholding>
    {
        [Vip] = ChartWithholding.Restricted,
        [Confidential] = ChartWithholding.Confidential,
    };

    [Fact]
    public void A_restricted_patient_is_named_by_initials_a_confidential_one_by_name_and_neither_shows_its_notes()
    {
        ListPrivacy.Name(Withheld, Vip, "Ravi Kumar Sharma").ShouldBe("R. K. S. (restricted)");
        ListPrivacy.Name(Withheld, Confidential, "Asha Devi").ShouldBe("Asha Devi");
        ListPrivacy.Name(Withheld, Ordinary, "Meena Iyer").ShouldBe("Meena Iyer");
        ListPrivacy.Name(Withheld, Vip, null).ShouldBeNull();

        ListPrivacy.Text(Withheld, Vip, "Old ECGs for the angiogram").ShouldBeNull();
        ListPrivacy.Text(Withheld, Confidential, "Review of HIV treatment").ShouldBeNull();
        ListPrivacy.Text(Withheld, Ordinary, "Fasting from 10 pm").ShouldBe("Fasting from 10 pm");
    }

    [Fact]
    public void A_restricted_patients_own_request_for_their_records_names_them_by_initials_and_a_third_partys_keeps_its_name()
    {
        ListPrivacy.Requester(Withheld, Vip, "Ravi Kumar Sharma", isPatientRequest: true, "Ravi Kumar Sharma").ShouldBe("R. K. S. (restricted)");
        ListPrivacy.Requester(Withheld, Vip, "ravi kumar sharma ", isPatientRequest: false, "Ravi Kumar Sharma")
            .ShouldBe("R. K. S. (restricted)", "the desk typed the patient's own name");
        ListPrivacy.Requester(Withheld, Vip, "Meera Sharma", isPatientRequest: true, "Ravi Kumar Sharma")
            .ShouldBe("M. S. (restricted)", "a family member asking from the portal names the family");
        ListPrivacy.Requester(Withheld, Vip, "Star Health TPA", isPatientRequest: false, "Ravi Kumar Sharma").ShouldBe("Star Health TPA");
        ListPrivacy.Requester(Withheld, Confidential, "Asha Devi", isPatientRequest: true, "Asha Devi").ShouldBe("Asha Devi", "named, as on the bed board");
        ListPrivacy.Requester(Withheld, Ordinary, "Meena Iyer", isPatientRequest: true, "Meena Iyer").ShouldBe("Meena Iyer");
    }

    [Fact]
    public void A_check_up_booking_on_the_list_keeps_its_package_and_stops_but_not_its_summary_or_notes()
    {
        var booking = new PackageBooking
        {
            BookingNumber = "HC26000042",
            PatientId = Confidential,
            PackageCode = "HC-BASIC",
            PackageName = "Basic Health Checkup",
            Notes = "Review of HIV treatment",
        };
        booking.PlanItinerary([new ItineraryStop(null, "Laboratory", "Blood counts", [])]);

        var listed = HealthCheckupService.ToListDto(booking, "Nana Hospitals, Pune", "NH26000042", "Asha Devi", Withheld);
        (listed.PatientName, listed.Uhid, listed.PackageCode, listed.Notes, listed.Summary).ShouldBe(("Asha Devi", "NH26000042", "HC-BASIC", null, null));
        listed.Itinerary.ShouldHaveSingleItem().Description.ShouldBe("Blood counts");
        HealthCheckupService.ToListDto(booking, "Nana Hospitals, Pune", "NH26000042", "Asha Devi", new Dictionary<Guid, ChartWithholding>()).Notes
            .ShouldBe("Review of HIV treatment", "a record the user may open shows its notes");
    }
}
