using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace HyFib.HealthCare360.Modules.Patients.Services;

/// <summary>
/// PostgreSQL transaction-scoped advisory locks for the front desk, so that two desks doing the same thing at the same
/// moment take turns from their look to their commit. A check-in takes the patient's lock (<see cref="CheckIn"/>): the
/// second desk finds the first's open visit. A registration takes a lock for each identity the duplicate check matches on
/// (<see cref="Registration"/>): the second desk finds the first's record as a likely duplicate. Keys are taken in
/// ascending order, so two requests never wait on each other, and are released when the transaction ends.
/// </summary>
internal static class FrontDeskLocks
{
    /// <summary>The lock a check-in of <paramref name="patientId"/> takes.</summary>
    public static string CheckIn(Guid patientId) => $"patients:check-in:{patientId:N}";

    /// <summary>
    /// The locks a registration takes: one for each identity the duplicate check matches a record on, normalised as the
    /// check compares it, so two desks typing the same person differently take the same locks. The mobile number; the
    /// first name (whatever its case) with the date of birth, as one is matched only with the other; and the ABHA and
    /// Aadhaar numbers' blind indexes. A daughter registered on her mother's number shares only the number's lock.
    /// </summary>
    public static IReadOnlyList<string> Registration(string? phone, string? firstName, DateOnly? dateOfBirth, string? abhaIndex, string? aadhaarIndex)
    {
        var locks = new List<string>();
        if (Phone.Normalize(phone) is { } number)
        {
            locks.Add($"patients:register:phone:{number}");
        }

        if (!string.IsNullOrWhiteSpace(firstName) && dateOfBirth is { } born)
        {
            locks.Add($"patients:register:name:{firstName.Trim().ToLowerInvariant()}:{born.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
        }

        if (!string.IsNullOrWhiteSpace(abhaIndex))
        {
            locks.Add($"patients:register:abha:{abhaIndex}");
        }

        if (!string.IsNullOrWhiteSpace(aadhaarIndex))
        {
            locks.Add($"patients:register:aadhaar:{aadhaarIndex}");
        }

        return locks;
    }

    /// <summary>Takes the locks inside the current transaction; they are held until it commits or rolls back.</summary>
    public static async Task AcquireAsync(HospitalDbContext db, IEnumerable<string> names, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Take a front-desk lock inside the transaction that saves: the lock lasts as long as that transaction.");
        }

        foreach (var key in names.Select(KeyOf).Distinct().Order())
        {
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({key})", ct);
        }
    }

    /// <summary>The 64-bit key of a lock, the same on every server node; the name itself (a mobile number) never reaches the database.</summary>
    internal static long KeyOf(string name) => BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(name)));
}
