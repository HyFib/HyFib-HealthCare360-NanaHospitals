using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Modules.Patients.Tests;

/// <summary>
/// FO-01, a registration the duplicate check holds: the desk that says the patient is not one of the records it was shown
/// says why, in at least 10 characters (kept in the audit trail with the records named), and names the records it was shown,
/// which the confirmation covers alone, so one registered since then, or any a caller confirms without naming what it
/// showed, is shown first. Two desks registering the same person at the same
/// moment take turns on a lock of each identity the duplicate check matches on, however each desk wrote the details, so
/// the second finds the first as a match.
/// </summary>
public sealed class DuplicateRegistrationTests
{
    private const string Reason = "Mother and daughter, they share the number";

    private static readonly DuplicateCandidate Shown = Candidate("NH0000123", 90, "Same mobile number and first name");
    private static readonly DuplicateCandidate RegisteredSince = Candidate("NH0000456", 85, "Same name and date of birth");

    [Fact]
    public void Without_a_strong_match_nothing_needs_confirming() =>
        DuplicateConfirmation.Refusal([], confirmed: false, reason: null, shown: null).ShouldBeNull();

    [Fact]
    public void A_strong_match_holds_the_registration_until_the_desk_has_looked()
    {
        var refused = DuplicateConfirmation.Refusal([Shown], confirmed: false, reason: null, shown: null).ShouldNotBeNull();

        (refused.Code, refused.Type).ShouldBe(("patient.possible_duplicate", ErrorType.Conflict));
        refused.Data.ShouldBeAssignableTo<IEnumerable<DuplicateCandidate>>().ShouldNotBeNull().ShouldBe([Shown]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   twins    ")]
    [InlineData("Different")]
    public void Confirming_a_different_person_without_a_reason_of_ten_characters_is_refused(string? reason)
    {
        var refused = DuplicateConfirmation.Refusal([Shown], confirmed: true, reason, shown: [Shown.Id]).ShouldNotBeNull();

        refused.Type.ShouldBe(ErrorType.Validation);
        refused.Fields.ShouldNotBeNull().Keys.ShouldBe(["notDuplicateReason"]);
    }

    [Fact]
    public void Confirming_a_different_person_with_a_reason_against_the_records_shown_goes_ahead() =>
        DuplicateConfirmation.Refusal([Shown], confirmed: true, Reason, shown: [Shown.Id]).ShouldBeNull();

    /// <summary>
    /// An API client that confirms with a reason but names no records was shown none: it would otherwise confirm, unseen, a
    /// record another desk registered a moment before. The matches are shown (409) and nobody is registered.
    /// </summary>
    [Fact]
    public void Confirming_without_naming_the_records_shown_shows_every_strong_match_first()
    {
        foreach (var shown in new[] { null, Array.Empty<Guid>() })
        {
            var refused = DuplicateConfirmation.Refusal([Shown, RegisteredSince], confirmed: true, Reason, shown).ShouldNotBeNull();

            (refused.Code, refused.Type).ShouldBe(("patient.possible_duplicate", ErrorType.Conflict));
            refused.Data.ShouldBeAssignableTo<IEnumerable<DuplicateCandidate>>().ShouldNotBeNull().Select(c => c.Id)
                .ShouldBe([Shown.Id, RegisteredSince.Id], ignoreOrder: true);
        }
    }

    [Fact]
    public void A_record_registered_after_the_desk_was_shown_the_matches_is_shown_before_the_registration_goes_ahead()
    {
        var refused = DuplicateConfirmation.Refusal([Shown, RegisteredSince], confirmed: true, Reason, shown: [Shown.Id]).ShouldNotBeNull();

        (refused.Code, refused.Type).ShouldBe(("patient.possible_duplicate", ErrorType.Conflict));
        refused.Data.ShouldBeAssignableTo<IEnumerable<DuplicateCandidate>>().ShouldNotBeNull().Select(c => c.Id)
            .ShouldBe([Shown.Id, RegisteredSince.Id], ignoreOrder: true);
    }

    [Fact]
    public void The_reason_is_kept_to_what_the_audit_trail_holds()
    {
        var validator = new RegisterPatientRequestValidator(TimeProvider.System);

        validator.Validate(Request(confirmed: true, Reason)).IsValid.ShouldBeTrue();
        validator.Validate(Request(confirmed: true, new string('r', 501))).Errors.Select(e => e.PropertyName)
            .ShouldBe([nameof(RegisterPatientRequest.NotDuplicateReason)]);
        validator.Validate(Request(confirmed: true, Reason) with { NotDuplicateOf = [.. Enumerable.Range(0, 26).Select(_ => Guid.CreateVersion7())] })
            .Errors.Select(e => e.PropertyName).ShouldBe([nameof(RegisterPatientRequest.NotDuplicateOf)]);
    }

    [Fact]
    public void Two_desks_writing_the_same_person_differently_take_the_same_locks()
    {
        var born = new DateOnly(1974, 3, 2);

        var first = FrontDeskLocks.Registration("+91 98765 43210", "  Lakshmi ", born, abhaIndex: null, aadhaarIndex: null);
        var second = FrontDeskLocks.Registration("9876543210", "LAKSHMI", born, abhaIndex: null, aadhaarIndex: null);

        first.Count.ShouldBe(2, "the mobile number, and the first name with the date of birth");
        second.ShouldBe(first, ignoreOrder: true);
    }

    [Fact]
    public void A_registration_locks_each_identity_the_duplicate_check_matches_on_and_nothing_else()
    {
        var born = new DateOnly(1974, 3, 2);

        // A first name without a date of birth matches nobody, so it locks nothing.
        FrontDeskLocks.Registration(null, "Lakshmi", null, null, null).ShouldBeEmpty();
        FrontDeskLocks.Registration(null, "Lakshmi", born, null, null).Count.ShouldBe(1);
        FrontDeskLocks.Registration("9876543210", null, null, null, null).Count.ShouldBe(1);
        FrontDeskLocks.Registration(null, null, null, "abha-index", "aadhaar-index").Count.ShouldBe(2);

        // A daughter on her mother's number shares the number's lock with her, and nothing else.
        var mother = FrontDeskLocks.Registration("9876543210", "Lakshmi", born, null, null);
        var daughter = FrontDeskLocks.Registration("9876543210", "Priya", new DateOnly(2001, 5, 6), null, null);
        mother.Intersect(daughter).ShouldHaveSingleItem();

        // Locks are taken by a 64-bit key; different identities have different keys.
        FrontDeskLocks.KeyOf(mother[0]).ShouldNotBe(FrontDeskLocks.KeyOf(mother[1]));
    }

    private static DuplicateCandidate Candidate(string uhid, int score, string reason) =>
        new(Guid.CreateVersion7(), uhid, "Lakshmi Devi", Gender.Female, "52 Y", "98XXXXXX10", score, reason);

    private static RegisterPatientRequest Request(bool confirmed, string? reason) => new(
        Title: null, FirstName: "Lakshmi", MiddleName: null, LastName: "Devi", Gender: Gender.Female, DateOfBirth: new DateOnly(1974, 3, 2),
        AgeYears: null, AgeMonths: null, Phone: "9876543210", AlternatePhone: null, Email: null, Address: new Address(), BloodGroup: null,
        MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
        EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null, Category: null,
        AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null, ConfirmedNotDuplicate: confirmed,
        NotDuplicateReason: reason, NotDuplicateOf: [Shown.Id]);
}
