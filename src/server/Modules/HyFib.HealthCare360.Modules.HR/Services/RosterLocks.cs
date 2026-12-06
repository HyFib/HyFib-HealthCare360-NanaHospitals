using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>
/// One transaction-scoped advisory lock per facility's roster, the same on every server: a save of roster cells, a period
/// created, published or locked, and an approved swap are taken one after the other, so a cell is never saved into a period
/// as a draft while the period is being published, and two changes to a published period never take the same revision number.
/// </summary>
internal static class RosterLocks
{
    public static async Task LockAsync(HospitalDbContext db, IEnumerable<Guid> facilityIds, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Lock a facility's roster inside the transaction that reads and changes it.");
        }

        // Always in the same order, so two saves spanning the same facilities never wait for each other in a circle.
        foreach (var facilityId in facilityIds.Distinct().Order())
        {
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({Key(facilityId)})", ct);
        }
    }

    internal static long Key(Guid facilityId) =>
        BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes($"hr.roster:{facilityId:N}")));
}
