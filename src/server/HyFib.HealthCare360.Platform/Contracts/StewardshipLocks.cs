using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HyFib.HealthCare360.Platform.Contracts;

/// <summary>
/// Keeps a patient's antimicrobial stewardship requests still while the pharmacy issues on them. The pharmacy's issue to the
/// ward reads the patient's requests for the restricted antibiotics it holds (<see cref="IAntimicrobialStewardship.IssueRefusalAsync"/>
/// and <see cref="IAntimicrobialStewardship.WardIssueRefusalAsync"/>); the stewardship team approves or rejects a request, and
/// a review stops one. Each takes the patient's transaction-scoped advisory lock before it reads or changes them and holds it
/// to its commit, so a rejection or a stop recorded as the vial is issued is either read by the issue, which is then refused,
/// or recorded after it.
/// </summary>
public static class StewardshipLocks
{
    /// <summary>Takes the patient's lock. Call it in the transaction that reads or changes the requests: the lock lasts as long as that transaction.</summary>
    public static async Task LockAsync(HospitalDbContext db, Guid patientId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                "Lock a patient's stewardship requests inside the transaction that reads or changes them: the lock lasts as long as that transaction.");
        }

        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({Key(patientId)})", ct);
    }

    /// <summary>The lock key of a patient's stewardship requests, the same on every server node.</summary>
    internal static long Key(Guid patientId) =>
        BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes($"ams-stewardship:{patientId:N}")));
}
