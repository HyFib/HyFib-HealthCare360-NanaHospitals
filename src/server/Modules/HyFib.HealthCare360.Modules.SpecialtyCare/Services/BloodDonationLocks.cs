using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Services;

/// <summary>
/// Keeps the holds on a donation's units one change at a time. A reaction to one unit holds the donation's other units; closing
/// it lifts them, unless another reaction to the donation is still open, or discards them; a blood bank officer lifts one; a
/// unit coming back from the ward is restocked only if no closed reaction implicates its donation. Two of these saved at the
/// same moment would each read the donation's units and reactions as they were before the other, and a hold could be lifted
/// while a second reaction is open. So each takes the donation's transaction-scoped advisory lock before it reads them, and
/// holds it to its commit, as <see cref="BloodGroupingLocks"/> does for a patient's groupings.
/// </summary>
internal static class BloodDonationLocks
{
    /// <summary>Takes the donation's lock, in the transaction that changes its holds: it lasts as long as that transaction.</summary>
    public static async Task LockAsync(HospitalDbContext db, Guid donationId, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                "Lock a donation's holds inside the transaction that changes them: the lock lasts as long as that transaction.");
        }

        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({Key(donationId)})", ct);
    }

    /// <summary>The lock key of a donation's holds, the same on every server node, and apart from a patient's grouping lock.</summary>
    internal static long Key(Guid donationId) =>
        BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes($"bloodbank.donation:{donationId:N}")));
}
