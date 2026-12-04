using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.BloodBank;
using HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Support;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Tests.BloodBank;

/// <summary>
/// Since when a transfusion consent counts for a unit. Blood asked for during a stay relies on a consent of the stay; blood
/// asked for before it (in casualty, at the OPD), which joins the stay when the patient is admitted, keeps relying on the
/// consent taken when it was asked for, as before it joined.
/// </summary>
public sealed class ConsentWindowTests
{
    private static readonly DateTimeOffset AskedAt = TestData.Now.AddHours(-6);

    [Fact]
    public void Blood_asked_for_during_the_stay_counts_a_consent_from_the_admission() =>
        BedsideCheck.ConsentSince(AskedAt, AskedAt.AddDays(-2)).ShouldBe(AskedAt.AddDays(-2));

    [Fact]
    public void Blood_asked_for_before_the_stay_keeps_its_own_window_after_joining_it()
    {
        var admittedLater = AskedAt.AddHours(3);

        BedsideCheck.ConsentSince(AskedAt, admittedLater).ShouldBe(AskedAt - BedsideCheck.ConsentLookBack);
        BedsideCheck.ConsentSince(AskedAt, admittedAt: null).ShouldBe(AskedAt - BedsideCheck.ConsentLookBack);
    }

    [Fact]
    public void Blood_asked_for_at_the_moment_of_admission_is_the_stays() =>
        BedsideCheck.ConsentSince(AskedAt, AskedAt).ShouldBe(AskedAt);
}
