using HyFib.HealthCare360.Modules.Patients;
using HyFib.HealthCare360.Modules.SpecialtyCare.Services;
using HyFib.HealthCare360.Platform.Modules;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Services;

/// <summary>
/// The holds on a donation's units change one at a time, under the donation's advisory lock (a reaction holding them, a close
/// settling them, an officer lifting one, a unit coming back from the ward): taken only inside the transaction that changes
/// them, so that it lasts to the commit, with a key of its own, the same on every server node.
/// </summary>
public sealed class BloodDonationLocksTests
{
    private static readonly Guid Donation = Guid.Parse("0192a000-0000-7000-8000-00000000b001");

    [Fact]
    public void The_key_is_the_same_on_every_node_and_apart_from_the_patients_grouping_lock()
    {
        BloodDonationLocks.Key(Donation).ShouldBe(BloodDonationLocks.Key(Guid.Parse("0192a000-0000-7000-8000-00000000b001")));
        BloodDonationLocks.Key(Donation).ShouldNotBe(BloodDonationLocks.Key(Guid.Parse("0192a000-0000-7000-8000-00000000b002")));
        BloodDonationLocks.Key(Donation).ShouldNotBe(BloodGroupingLocks.Key(Donation), "a donation's lock never waits on a patient's grouping lock");
    }

    [Fact]
    public async Task The_lock_is_taken_only_inside_the_transaction_that_changes_the_holds()
    {
        var options = new DbContextOptionsBuilder<HospitalDbContext>()
            .UseNpgsql("Host=localhost;Database=hc360_lock_check")
            .UseSnakeCaseNamingConvention()
            .Options;
        await using var db = new HospitalDbContext(options, new ModuleCatalog([new PatientsModule(), new SpecialtyCareModule()]));

        var refused = await Should.ThrowAsync<InvalidOperationException>(() => BloodDonationLocks.LockAsync(db, Donation, TestContext.Current.CancellationToken));

        refused.Message.ShouldContain("inside the transaction that changes them");
    }
}
