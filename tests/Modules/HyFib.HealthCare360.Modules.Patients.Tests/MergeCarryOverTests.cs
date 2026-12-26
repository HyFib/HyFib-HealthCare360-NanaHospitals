using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Patients.Tests;

/// <summary>
/// What the surviving record takes from the duplicate merged into it: the duplicate's whole record moves onto it, so it
/// takes what protects that record too. A merge needs only <c>patients.merge</c>, while lifting a restriction waits for
/// someone who may open restricted records, so a merge must never lift one.
/// </summary>
public sealed class MergeCarryOverTests
{
    [Fact]
    public void A_restricted_duplicate_leaves_the_record_kept_restricted()
    {
        var kept = new Patient { Uhid = "NH26000101" };
        var duplicate = new Patient { Uhid = "NH26000102", IsVip = true };

        var carried = MergeCarryOver.Apply(duplicate, kept);

        kept.IsVip.ShouldBeTrue();
        carried.Restriction.ShouldBeTrue("the restriction it brought is audited");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Only_a_restriction_the_record_kept_lacked_is_carried(bool duplicateRestricted, bool keptRestricted)
    {
        var kept = new Patient { IsVip = keptRestricted };

        var carried = MergeCarryOver.Apply(new Patient { IsVip = duplicateRestricted }, kept);

        kept.IsVip.ShouldBe(keptRestricted, "a merge neither lifts a restriction nor adds one the duplicate did not have");
        carried.Restriction.ShouldBeFalse();
    }

    [Fact]
    public void The_duplicates_sensitive_categories_are_added_to_the_record_kept()
    {
        var kept = new Patient { SensitiveCategories = SensitiveCategory.Mtp };

        MergeCarryOver.Apply(new Patient { SensitiveCategories = SensitiveCategory.Hiv }, kept);

        kept.SensitiveCategories.ShouldBe(SensitiveCategory.Hiv | SensitiveCategory.Mtp);
    }

    [Fact]
    public void The_duplicates_abha_and_aadhaar_go_to_a_record_kept_without_them()
    {
        var kept = new Patient();
        var duplicate = new Patient
        {
            AbhaNumberCipher = "cipher",
            AbhaNumberIndex = "index",
            AbhaNumberMasked = "XX-XXXX-XXXX-1234",
            AadhaarLast4 = "9012",
            AadhaarIndex = "aadhaar",
            AadhaarCipher = "aadhaar-cipher",
            AadhaarConsentAt = new DateTimeOffset(2026, 12, 26, 5, 0, 0, TimeSpan.Zero),
            AadhaarConsentBy = Guid.CreateVersion7(),
        };

        var carried = MergeCarryOver.Apply(duplicate, kept);

        carried.AbhaNumber.ShouldBeTrue("a national health ID linked by the merge is audited");
        (kept.AbhaNumberCipher, kept.AbhaNumberIndex, kept.AbhaNumberMasked).ShouldBe(("cipher", "index", "XX-XXXX-XXXX-1234"));
        (kept.AadhaarLast4, kept.AadhaarIndex, kept.AadhaarCipher).ShouldBe(("9012", "aadhaar", "aadhaar-cipher"));
        (kept.AadhaarConsentAt, kept.AadhaarConsentBy).ShouldBe((duplicate.AadhaarConsentAt, duplicate.AadhaarConsentBy));
        duplicate.AadhaarCipher.ShouldBeNull("the full number is kept once, on the record kept");
    }

    [Fact]
    public void The_record_kept_keeps_its_own_abha_and_aadhaar()
    {
        var kept = new Patient { AbhaNumberCipher = "own", AbhaNumberIndex = "own-index", AbhaNumberMasked = "XX-XXXX-XXXX-5678", AadhaarLast4 = "3456", AadhaarIndex = "own-aadhaar" };

        var carried = MergeCarryOver.Apply(new Patient { AbhaNumberCipher = "cipher", AbhaNumberIndex = "index", AadhaarLast4 = "9012", AadhaarIndex = "aadhaar" }, kept);

        carried.AbhaNumber.ShouldBeFalse();
        (kept.AbhaNumberCipher, kept.AbhaNumberIndex, kept.AbhaNumberMasked).ShouldBe(("own", "own-index", "XX-XXXX-XXXX-5678"));
        (kept.AadhaarLast4, kept.AadhaarIndex).ShouldBe(("3456", "own-aadhaar"));
    }

    [Fact]
    public void A_death_recorded_on_the_duplicate_is_the_record_kepts_and_ends_its_bookings()
    {
        var died = new DateTimeOffset(2026, 12, 1, 4, 30, 0, TimeSpan.Zero);
        var kept = new Patient { Uhid = "NH26000101" };
        var duplicate = new Patient { Uhid = "NH26000102" };
        duplicate.SetDeceased(true, died);

        var carried = MergeCarryOver.Apply(duplicate, kept);

        (kept.IsDeceased, kept.DeceasedAt).ShouldBe((true, (DateTimeOffset?)died));
        carried.Death.ShouldBeTrue("the death it brought is audited");
        kept.DomainEvents.OfType<PatientDeceased>().ShouldHaveSingleItem().DiedAt.ShouldBe(died);
    }

    [Fact]
    public void A_record_kept_that_is_already_deceased_keeps_its_own_death()
    {
        var own = new DateTimeOffset(2026, 11, 30, 22, 0, 0, TimeSpan.Zero);
        var kept = new Patient();
        kept.SetDeceased(true, own);
        kept.ClearDomainEvents();
        var duplicate = new Patient();
        duplicate.SetDeceased(true, own.AddHours(3));

        var carried = MergeCarryOver.Apply(duplicate, kept);

        kept.DeceasedAt.ShouldBe(own);
        carried.Death.ShouldBeFalse();
        kept.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void A_living_duplicate_leaves_the_record_kept_alive() =>
        MergeCarryOver.Apply(new Patient(), new Patient()).Death.ShouldBeFalse();
}
