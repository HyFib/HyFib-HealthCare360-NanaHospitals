using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// The standing of a clinician's council registration on a day. A doctor's Tamil Nadu Medical Council registration, or a
/// nurse's Tamil Nadu Nurses and Midwives Council registration, that expired with no renewal recorded has lapsed; a
/// renewal counts however HR entered it; a registration for life never lapses; and nothing recorded is not a lapse (HR goes
/// live after the doctors).
/// </summary>
public sealed class CouncilRegistrationsTests
{
    private static readonly DateOnly Today = new(2026, 11, 21);

    private static Credential Registration(CredentialType type, string name, string number, DateOnly? expiresOn)
    {
        var credential = new Credential { Type = type, Name = name, Number = number };
        credential.SetValidity(expiresOn?.AddYears(-5), expiresOn);
        return credential;
    }

    private static Credential Medical(DateOnly? expiresOn, string number = "54321") =>
        Registration(CredentialType.MedicalCouncilRegistration, "Tamil Nadu Medical Council", number, expiresOn);

    private static Credential Nursing(DateOnly? expiresOn) =>
        Registration(CredentialType.NursingCouncil, "Tamil Nadu Nurses and Midwives Council", "N-778", expiresOn);

    private static Credential? MedicalLapsedOn(DateOnly day, params Credential[] credentials) =>
        CouncilRegistrations.LapsedOn(credentials, CredentialType.MedicalCouncilRegistration, day);

    [Fact]
    public void A_registration_that_expired_before_the_day_has_lapsed_and_says_which_and_when()
    {
        var lapsed = MedicalLapsedOn(Today, Medical(new DateOnly(2026, 10, 15))).ShouldNotBeNull();

        CouncilRegistrations.ToLapsed(lapsed).ShouldBe(new LapsedRegistration("Tamil Nadu Medical Council", "54321", new DateOnly(2026, 10, 15)));
        CouncilRegistrations.ToLapsed(lapsed).Describe().ShouldBe("Tamil Nadu Medical Council registration no. 54321 expired on 15 Oct 2026");
    }

    [Fact]
    public void A_registration_is_valid_on_the_day_it_expires_and_lapses_the_day_after()
    {
        var registration = Medical(Today);

        MedicalLapsedOn(Today, registration).ShouldBeNull();
        MedicalLapsedOn(Today.AddDays(1), registration).ShouldBe(registration);
    }

    [Fact]
    public void A_renewal_recorded_as_a_second_credential_keeps_the_doctor_registered()
    {
        var expired = Medical(new DateOnly(2026, 10, 15));
        var renewed = Medical(new DateOnly(2031, 10, 14), number: "54321-R");

        MedicalLapsedOn(Today, expired, renewed).ShouldBeNull();
    }

    [Fact]
    public void A_renewal_recorded_as_new_dates_on_the_same_credential_keeps_the_doctor_registered()
    {
        var registration = Medical(new DateOnly(2026, 10, 15));
        MedicalLapsedOn(Today, registration).ShouldNotBeNull();

        registration.SetValidity(new DateOnly(2026, 11, 2), new DateOnly(2031, 11, 1));

        MedicalLapsedOn(Today, registration).ShouldBeNull();
    }

    [Fact]
    public void A_registration_for_life_never_lapses()
    {
        MedicalLapsedOn(Today.AddYears(30), Medical(null)).ShouldBeNull();
        MedicalLapsedOn(Today, Medical(new DateOnly(2001, 3, 31)), Medical(null)).ShouldBeNull();
    }

    [Fact]
    public void No_registration_recorded_is_not_a_lapse()
    {
        var expiredBls = Registration(CredentialType.BLS, "Basic Life Support", "BLS-1", Today.AddDays(-90));

        MedicalLapsedOn(Today).ShouldBeNull();
        MedicalLapsedOn(Today, expiredBls).ShouldBeNull();
        CouncilRegistrations.LapsedOn([expiredBls], Today).ShouldBeEmpty();
    }

    [Fact]
    public void Of_several_lapsed_registrations_the_one_that_expired_last_is_named()
    {
        var oldest = Medical(new DateOnly(2016, 10, 15), number: "11111");
        var latest = Medical(new DateOnly(2026, 10, 15), number: "54321");

        MedicalLapsedOn(Today, latest, oldest).ShouldBe(latest);
    }

    [Fact]
    public void A_nurse_and_a_doctor_are_each_held_to_their_own_council()
    {
        Credential[] nurse = [Nursing(Today.AddDays(-1))];
        Credential[] doctor = [Medical(Today.AddYears(2))];

        CouncilRegistrations.LapsedOn(nurse, CredentialType.NursingCouncil, Today).ShouldNotBeNull();
        CouncilRegistrations.LapsedOn(nurse, CredentialType.MedicalCouncilRegistration, Today).ShouldBeNull();
        CouncilRegistrations.LapsedOn(nurse, Today).ShouldHaveSingleItem().Type.ShouldBe(CredentialType.NursingCouncil);
        CouncilRegistrations.LapsedOn(doctor, Today).ShouldBeEmpty();

        CouncilRegistrations.TypeOf(ProfessionalCouncil.Medical).ShouldBe(CredentialType.MedicalCouncilRegistration);
        CouncilRegistrations.TypeOf(ProfessionalCouncil.Nursing).ShouldBe(CredentialType.NursingCouncil);
    }

    // ------------------------------------------------------------------ issue dates

    private static Credential Issued(CredentialType type, DateOnly? issuedOn, DateOnly? expiresOn)
    {
        var credential = new Credential { Type = type, Name = "Tamil Nadu Medical Council", Number = "54321-R" };
        credential.SetValidity(issuedOn, expiresOn);
        return credential;
    }

    [Fact]
    public void A_renewal_issued_after_the_day_does_not_cover_the_gap_before_it()
    {
        var expired = Medical(new DateOnly(2026, 10, 15));
        var renewal = Issued(CredentialType.MedicalCouncilRegistration, new DateOnly(2026, 12, 10), new DateOnly(2031, 12, 9));

        var lapsed = MedicalLapsedOn(Today, expired, renewal).ShouldNotBeNull();

        // It is the registration that expired that is named, not the renewal not yet in force.
        CouncilRegistrations.ToLapsed(lapsed).ExpiredOn.ShouldBe(new DateOnly(2026, 10, 15));
        MedicalLapsedOn(new DateOnly(2026, 12, 10), expired, renewal).ShouldBeNull();
        MedicalLapsedOn(new DateOnly(2026, 12, 9), expired, renewal).ShouldNotBeNull();
    }

    [Fact]
    public void A_registration_for_life_issued_after_the_day_does_not_cover_the_gap_either()
    {
        var expired = Medical(new DateOnly(2026, 10, 15));
        var forLife = Issued(CredentialType.MedicalCouncilRegistration, new DateOnly(2026, 12, 10), null);

        CouncilRegistrations.ToLapsed(MedicalLapsedOn(Today, expired, forLife)!).ExpiredOn.ShouldBe(new DateOnly(2026, 10, 15));
    }

    [Fact]
    public void A_registration_not_yet_issued_with_nothing_expired_is_no_lapse()
    {
        // Entered in advance, with no earlier registration on record: nothing has expired, so there is no lapse to block on.
        MedicalLapsedOn(Today, Issued(CredentialType.MedicalCouncilRegistration, new DateOnly(2026, 12, 10), new DateOnly(2031, 12, 9))).ShouldBeNull();
    }

    [Fact]
    public void A_registration_is_valid_from_its_issue_date()
    {
        var registration = Issued(CredentialType.MedicalCouncilRegistration, Today, new DateOnly(2031, 11, 20));

        CouncilRegistrations.IsValidOn(registration, Today).ShouldBeTrue();
        CouncilRegistrations.IsValidOn(registration, Today.AddDays(-1)).ShouldBeFalse();
        CouncilRegistrations.IsValidOn(registration, new DateOnly(2031, 11, 21)).ShouldBeFalse();
    }

    // ------------------------------------------------------------------ changing the credentials so that a lapse is lifted

    private static readonly DateOnly Expired = new(2026, 10, 15);

    private static IReadOnlyList<CouncilLapse> Lapses(params Credential[] credentials) => CouncilRegistrations.LapsesOn(credentials, Today);

    private static Credential EditedTo(Credential credential, CredentialType type, DateOnly? issuedOn, DateOnly? expiresOn)
    {
        credential.Type = type;
        credential.SetValidity(issuedOn, expiresOn);
        return credential;
    }

    [Fact]
    public void The_lapses_on_a_day_are_plain_values_that_a_later_edit_does_not_change()
    {
        var expired = Medical(Expired);

        var before = Lapses(expired);
        expired.SetValidity(null, new DateOnly(2031, 10, 14));

        before.ShouldBe([new CouncilLapse(CredentialType.MedicalCouncilRegistration, new LapsedRegistration("Tamil Nadu Medical Council", "54321", Expired))]);
        Lapses(expired).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(CredentialType.MedicalCouncilRegistration, "2031-10-14", true)] // renewed: a later expiry
    [InlineData(CredentialType.MedicalCouncilRegistration, null, true)] // cleared: for life
    [InlineData(CredentialType.Other, "2026-10-15", true)] // no longer a registration
    [InlineData(CredentialType.NursingCouncil, "2026-10-15", true)] // another council's: the medical lapse is gone
    [InlineData(CredentialType.MedicalCouncilRegistration, "2026-10-15", false)] // nothing lifted: a correction of the name or number
    [InlineData(CredentialType.MedicalCouncilRegistration, "2026-09-01", false)] // an earlier expiry
    [InlineData(CredentialType.MedicalCouncilRegistration, "2026-10-20", false)] // corrected to a later day that is still past: still lapsed
    public void An_edit_of_an_expired_registration_lifts_its_lapse_only_when_it_no_longer_has_lapsed(CredentialType newType, string? newExpiry, bool lifts)
    {
        var credential = Medical(Expired);
        var before = Lapses(credential);

        EditedTo(credential, newType, null, newExpiry is null ? null : DateOnly.Parse(newExpiry));

        CouncilRegistrations.LapsesLifted(before, Lapses(credential)).Count.ShouldBe(lifts ? 1 : 0);
    }

    [Fact]
    public void Adding_a_valid_registration_or_removing_the_expired_one_lifts_the_lapse_and_an_unrelated_credential_does_not()
    {
        var expired = Medical(Expired);
        var before = Lapses(expired);

        CouncilRegistrations.LapsesLifted(before, Lapses(expired, Medical(new DateOnly(2031, 10, 14), "54321-R"))).Count.ShouldBe(1);
        CouncilRegistrations.LapsesLifted(before, Lapses()).Count.ShouldBe(1);
        CouncilRegistrations.LapsesLifted(before, Lapses(expired, Registration(CredentialType.BLS, "BLS", "B-1", new DateOnly(2027, 1, 1)))).ShouldBeEmpty();
        CouncilRegistrations.LapsesLifted([], Lapses(expired)).ShouldBeEmpty();
    }

    [Fact]
    public void A_registration_edited_to_a_new_day_that_is_still_lapsed_lifts_nothing_and_a_renewal_entered_in_advance_does_not_hide_the_gap()
    {
        var expired = Medical(Expired);
        var before = Lapses(expired);

        // Added in advance (issued after today): the gap is still a lapse today.
        var renewal = Registration(CredentialType.MedicalCouncilRegistration, "Tamil Nadu Medical Council", "54321-R", new DateOnly(2031, 12, 9));
        renewal.SetValidity(new DateOnly(2026, 12, 10), new DateOnly(2031, 12, 9));

        CouncilRegistrations.LapsesLifted(before, Lapses(expired, renewal)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(CredentialType.MedicalCouncilRegistration, "2026-10-14", CredentialType.MedicalCouncilRegistration, "2026-12-10", true)] // moved past the old expiry
    [InlineData(CredentialType.MedicalCouncilRegistration, "2026-10-14", CredentialType.NursingCouncil, "2026-12-10", true)]
    [InlineData(CredentialType.MedicalCouncilRegistration, "2026-10-14", CredentialType.MedicalCouncilRegistration, "2026-10-14", false)] // not past it
    [InlineData(CredentialType.MedicalCouncilRegistration, "2026-10-14", CredentialType.MedicalCouncilRegistration, null, false)] // no issue date given
    [InlineData(CredentialType.MedicalCouncilRegistration, null, CredentialType.MedicalCouncilRegistration, "2026-12-10", false)] // no old expiry
    [InlineData(CredentialType.BLS, "2026-10-14", CredentialType.BLS, "2026-12-10", false)] // not a council registration
    public void An_edit_that_moves_the_issue_date_of_a_council_registration_past_its_old_expiry_is_a_renewal_not_an_edit(
        CredentialType oldType, string? oldExpiry, CredentialType newType, string? newIssue, bool refused) =>
        CouncilRegistrations.MovesIssueDatePastExpiry(oldType, oldExpiry is null ? null : DateOnly.Parse(oldExpiry), newType, newIssue is null ? null : DateOnly.Parse(newIssue))
            .ShouldBe(refused);

    [Theory]
    [InlineData("Lifetime registration, National Medical Register", true)]
    [InlineData("Registered for life", true)]
    [InlineData("LIFETIME", true)]
    [InlineData("wildlife officer", false)]
    [InlineData("BLS life support course", false)]
    [InlineData("see file", false)]
    [InlineData(null, false)]
    [InlineData("  ", false)]
    public void A_registration_with_no_expiry_date_says_in_its_note_that_it_is_for_life(string? notes, bool says) =>
        CouncilRegistrations.SaysLifetime(notes).ShouldBe(says);

    [Fact]
    public void A_registration_without_an_expiry_date_needs_a_note_saying_it_is_for_life_but_other_credentials_do_not()
    {
        var validator = new HyFib.HealthCare360.Modules.HR.Features.Credentials.SaveCredentialRequestValidator();
        HyFib.HealthCare360.Modules.HR.Features.Credentials.SaveCredentialRequest Request(CredentialType type, DateOnly? expiresOn, string? notes) =>
            new(type, "Tamil Nadu Medical Council", "54321", null, null, expiresOn, null, notes, null);

        validator.Validate(Request(CredentialType.MedicalCouncilRegistration, null, null)).Errors.ShouldContain(e => e.PropertyName == "Notes");
        validator.Validate(Request(CredentialType.NursingCouncil, null, "see file")).Errors.ShouldContain(e => e.PropertyName == "Notes");
        validator.Validate(Request(CredentialType.MedicalCouncilRegistration, null, "Lifetime registration")).IsValid.ShouldBeTrue();
        validator.Validate(Request(CredentialType.MedicalCouncilRegistration, new DateOnly(2031, 10, 14), null)).IsValid.ShouldBeTrue();
        validator.Validate(Request(CredentialType.Other, null, null)).IsValid.ShouldBeTrue();
    }
}
