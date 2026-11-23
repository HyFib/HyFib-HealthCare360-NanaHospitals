using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace HyFib.HealthCare360.Modules.Quality.Services;

/// <summary>
/// Keeps an incident's closing and the raising of its corrective actions one at a time. Closing reads the incident's actions
/// to see that each is verified or cancelled; raising one adds a row beside that read. Saved at the same moment, the close
/// would miss the new action and leave a closed incident with an open one. So each takes the incident's transaction-scoped
/// advisory lock before it reads the actions, and holds it to its commit, as <c>BloodDonationLocks</c> does for a donation.
/// </summary>
internal static class IncidentLocks
{
    /// <summary>Takes the incident's lock, in the transaction that closes it or raises an action for it: it lasts as long as that transaction.</summary>
    public static async Task LockAsync(HospitalDbContext db, Guid incidentId, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                "Lock an incident inside the transaction that closes it or raises an action for it: the lock lasts as long as that transaction.");
        }

        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({Key(incidentId)})", ct);
    }

    /// <summary>The lock key of an incident's actions, the same on every server node.</summary>
    internal static long Key(Guid incidentId) =>
        BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes($"quality.incident:{incidentId:N}")));
}
