using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.GstRegistration;

namespace HyFib.HealthCare360.Modules.Pharmacy.Tests;

/// <summary>
/// The pharmacy's own GST registration: when it applies, who a document of a day is issued by, and what a change to it
/// must respect. The GSTINs are made up for the tests (their check characters are right); none is the hospital's.
/// </summary>
public sealed class PharmacyGstRegistrationTests
{
    private const string Hospital = "33AAACN1234F1Z4";
    private const string Pharmacy = "33AABCP5678G1ZB";
    private const string OtherState = "29AABCP5678G1Z0";
    private static readonly DateOnly Today = new(2026, 12, 19);

    private static PharmacyGstRegistration Registration(DateOnly from, string gstin = Pharmacy, string? legalName = "Test Pharmacy LLP") =>
        new(gstin, legalName, "Test Pharmacy", from);

    [Fact]
    public void Documents_before_the_day_stay_the_hospitals_and_from_it_are_the_pharmacys()
    {
        var registration = Registration(new DateOnly(2027, 1, 1));
        registration.SellerOn(new DateOnly(2026, 12, 31)).ShouldBeNull();
        var seller = registration.SellerOn(new DateOnly(2027, 1, 1)).ShouldNotBeNull();
        seller.Gstin.ShouldBe(Pharmacy);
        seller.LegalName.ShouldBe("Test Pharmacy LLP");
        seller.StateCode.ShouldBe("33");
    }

    [Fact]
    public void A_registration_missing_its_gstin_name_or_day_applies_on_no_day()
    {
        new PharmacyGstRegistration(Pharmacy, null, null, Today).AppliesOn(Today).ShouldBeFalse();
        new PharmacyGstRegistration(null, "Test Pharmacy LLP", null, Today).AppliesOn(Today).ShouldBeFalse();
        new PharmacyGstRegistration(Pharmacy, "Test Pharmacy LLP", null, null).AppliesOn(Today).ShouldBeFalse();
    }

    [Fact]
    public void A_new_registration_is_checked_against_the_hospitals_own()
    {
        PharmacyGstRules.Refusal(null, Registration(Today), Hospital, Today).ShouldBeNull();
        PharmacyGstRules.Refusal(null, Registration(Today, gstin: Hospital), Hospital, Today)!.Fields!.Keys.ShouldBe(["gstin"]);
        PharmacyGstRules.Refusal(null, Registration(Today, gstin: OtherState), Hospital, Today)!.Fields!.Keys.ShouldBe(["gstin"]);
        PharmacyGstRules.Refusal(null, Registration(Today, gstin: "33AABCP5678G1ZC"), Hospital, Today)!.Fields!.Keys.ShouldBe(["gstin"]);
        PharmacyGstRules.Refusal(null, Registration(Today, legalName: null), Hospital, Today)!.Fields!.Keys.ShouldBe(["legalName"]);
        PharmacyGstRules.Refusal(null, Registration(Today), hospitalGstin: null, Today)!.Code.ShouldBe("gst.facility_gstin");
    }

    [Fact]
    public void The_day_it_applies_from_is_not_set_in_the_past()
    {
        PharmacyGstRules.Refusal(null, Registration(Today.AddDays(-1)), Hospital, Today)!.Fields!.Keys.ShouldBe(["effectiveFrom"]);
        PharmacyGstRules.Refusal(null, Registration(Today.AddDays(10)), Hospital, Today).ShouldBeNull();
    }

    [Fact]
    public void Once_in_force_only_the_names_can_be_corrected()
    {
        var inForce = Registration(Today.AddDays(-3));
        PharmacyGstRules.Refusal(inForce, inForce with { LegalName = "Test Pharmacy Private Limited" }, Hospital, Today).ShouldBeNull();
        PharmacyGstRules.Refusal(inForce, inForce with { EffectiveFrom = Today }, Hospital, Today)!.Code.ShouldBe("pharmacy.gst.in_force");
        PharmacyGstRules.Refusal(inForce, inForce with { Gstin = "33AABCP5678G2Z" + "A" }, Hospital, Today)!.Code.ShouldBe("pharmacy.gst.in_force");
        PharmacyGstRules.Refusal(inForce, new PharmacyGstRegistration(null, null, null, null), Hospital, Today)!.Code.ShouldBe("pharmacy.gst.in_force");
    }

    [Fact]
    public void A_registration_not_yet_in_force_can_be_moved_or_taken_back()
    {
        var planned = Registration(Today.AddDays(12));
        PharmacyGstRules.Refusal(planned, planned with { EffectiveFrom = Today.AddDays(5) }, Hospital, Today).ShouldBeNull();
        PharmacyGstRules.Refusal(planned, new PharmacyGstRegistration(null, null, null, null), Hospital, Today).ShouldBeNull();
    }

    [Fact]
    public void A_sale_keeps_the_gstin_it_was_issued_under()
    {
        var before = new PharmacySale();
        before.IssueUnder(Registration(Today.AddDays(1)).SellerOn(Today));
        before.SellerGstin.ShouldBeNull();
        before.IsPharmacyGstin.ShouldBeFalse();

        var after = new PharmacySale();
        after.IssueUnder(Registration(Today).SellerOn(Today));
        after.SellerGstin.ShouldBe(Pharmacy);
        after.SellerLegalName.ShouldBe("Test Pharmacy LLP");
        after.SellerTradeName.ShouldBe("Test Pharmacy");
        after.IsPharmacyGstin.ShouldBeTrue();
    }

    [Fact]
    public void A_request_is_tidied_before_it_is_judged()
    {
        var cleaned = PharmacyGstRules.Clean(new PharmacyGstRegistration(" 33aabcp5678g1zb ", "  Test Pharmacy LLP ", "  ", Today));
        cleaned.Gstin.ShouldBe(Pharmacy);
        cleaned.LegalName.ShouldBe("Test Pharmacy LLP");
        cleaned.TradeName.ShouldBeNull();
    }
}
