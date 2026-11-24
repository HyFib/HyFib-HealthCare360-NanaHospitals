using HyFib.HealthCare360.Modules.Interop.Services;

namespace HyFib.HealthCare360.Modules.Interop.Tests;

/// <summary>
/// A SMART access token reads only while all it was issued on stands, checked on each request it signs in (#251, gap
/// review P1): the account's facility, the facility itself, the client's grant and the patient in context. Before, a
/// grant taken away left the token working until it expired, up to 15 minutes later.
/// </summary>
public sealed class SmartGrantTests
{
    private static readonly SmartGrant Stands = new(AccountActive: true, AssignedToFacility: true, FacilityInUse: true, ClientsOwn: true, PatientStands: true);

    [Fact]
    public void A_token_whose_grant_stands_reads() => Stands.Refusal.ShouldBeNull();

    [Fact]
    public void A_token_stops_once_its_account_no_longer_works_in_its_facility() =>
        (Stands with { AssignedToFacility = false }).Refusal.ShouldBe("The account the token reads as no longer works in the token's facility.");

    [Fact]
    public void A_token_stops_once_its_facility_is_taken_out_of_use() =>
        (Stands with { FacilityInUse = false }).Refusal.ShouldBe("The token's facility is no longer in use.");

    [Fact]
    public void A_token_stops_once_its_account_is_no_longer_active() =>
        (Stands with { AccountActive = false }).Refusal.ShouldBe("The account the token reads as is no longer active.");

    [Fact]
    public void A_backend_services_token_stops_once_its_client_reads_as_another_account_or_at_another_facility() =>
        (Stands with { ClientsOwn = false }).Refusal.ShouldBe("The client no longer reads as this account at this facility.");

    [Fact]
    public void A_patient_launch_token_stops_once_its_patient_is_no_longer_a_record_of_their_own() =>
        (Stands with { PatientStands = false }).Refusal.ShouldBe("The patient the app was authorized for is no longer an active record of their own (removed, made inactive, or merged into another).");

    [Fact]
    public void An_account_no_longer_active_is_said_first() =>
        new SmartGrant(false, false, false, false, false).Refusal.ShouldBe("The account the token reads as is no longer active.");
}
