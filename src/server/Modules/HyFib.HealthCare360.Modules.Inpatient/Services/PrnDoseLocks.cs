using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace HyFib.HealthCare360.Modules.Inpatient.Services;

/// <summary>
/// Keeps the doses of a medicine given only when required charted one at a time (MAR-1), and those of an order given less often
/// than daily, a weekly one say (medication-safety-3). A dose charted as given is judged against the doses of its order already
/// given (<see cref="Domain.PrnLimits"/>); two nurses charting a dose of it at the same
/// moment would each read the other's as not there yet, and both would go. So each takes the order's transaction-scoped
/// advisory lock before it reads the doses, and holds it to its commit, as <c>IncidentLocks</c> does for an incident.
/// </summary>
internal static class PrnDoseLocks
{
    /// <summary>Takes the order's lock, in the transaction that charts its dose as given: it lasts as long as that transaction.</summary>
    public static async Task LockAsync(HospitalDbContext db, Guid orderId, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                "Lock a medication order inside the transaction that charts its dose as given: the lock lasts as long as that transaction.");
        }

        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({Key(orderId)})", ct);
    }

    /// <summary>The lock key of an order's doses given when required, the same on every server node.</summary>
    internal static long Key(Guid orderId) =>
        BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes($"inpatient.prn:{orderId:N}")));
}
