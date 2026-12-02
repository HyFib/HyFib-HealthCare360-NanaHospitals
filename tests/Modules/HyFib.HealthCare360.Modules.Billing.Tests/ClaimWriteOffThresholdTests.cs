using HyFib.HealthCare360.Modules.Billing.Services;

namespace HyFib.HealthCare360.Modules.Billing.Tests;

/// <summary>
/// The insurance write-off threshold is of what a claim writes off in all: a deduction split over tranches, each within it,
/// waits for a second person once the claim's write-offs together go above it.
/// </summary>
public sealed class ClaimWriteOffThresholdTests
{
    [Theory]
    [InlineData(0, 4_000, 5_000, false)]
    [InlineData(4_000, 1_000, 5_000, false)]
    [InlineData(4_000, 1_001, 5_000, true)]
    [InlineData(4_999, 4_999, 5_000, true)]
    [InlineData(0, 6_000, 5_000, true)]
    public void A_write_off_waits_once_the_claims_write_offs_together_go_above_the_threshold(int before, int now, int threshold, bool waits) =>
        ClaimService.WriteOffWaits(before, now, threshold).ShouldBe(waits);

    [Fact]
    public void A_tranche_that_writes_nothing_off_does_not_wait()
    {
        // The insurer's money of a tranche without deductions is posted whatever the claim wrote off before.
        ClaimService.WriteOffWaits(20_000m, 0m, 5_000m).ShouldBeFalse();
    }

    [Fact]
    public void Every_write_off_waits_at_a_threshold_of_nothing()
    {
        ClaimService.WriteOffWaits(0m, 1m, 0m).ShouldBeTrue();
        ClaimService.WriteOffWaits(0m, 1m, -100m).ShouldBeTrue();
    }
}
