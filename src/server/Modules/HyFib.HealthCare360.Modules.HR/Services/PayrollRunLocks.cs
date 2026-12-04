using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>
/// Keeps a payroll month's processing, approval and deletion, and every change to its inputs, one at a time. Processing reads
/// the month's inputs and works each payslip out from them: an input saved while it ran would be missing from the payslips
/// and the month approved without it (a canteen deduction marked recovered but never deducted, an approved earning never
/// paid). Each takes the month's transaction-scoped advisory lock before it reads the month, and holds it to its commit, as
/// <c>IncidentLocks</c> does for an incident's actions.
/// </summary>
internal static class PayrollRunLocks
{
    /// <summary>Takes the month's lock, in the transaction that reads and changes it: it lasts as long as that transaction.</summary>
    public static async Task LockAsync(HospitalDbContext db, Guid runId, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                "Lock a payroll month inside the transaction that reads and changes it: the lock lasts as long as that transaction.");
        }

        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({Key(runId)})", ct);
    }

    /// <summary>
    /// Takes the locks of the facility's payrolls for the months from <paramref name="from"/>'s to <paramref name="to"/>'s (those
    /// made), in the caller's transaction and always in the same order, so two callers never wait on each other. A check of
    /// their status made after it holds until the commit: leave or a correction on days of a month cannot be saved while that
    /// month's payroll is approved, nor the payroll approved while they are saved.
    /// </summary>
    public static async Task LockMonthsAsync(HospitalDbContext db, Guid facilityId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var (fromKey, toKey) = ((from.Year * 100) + from.Month, (to.Year * 100) + to.Month);
        var runs = await db.Set<PayrollRun>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(r => r.FacilityId == facilityId && (r.Year * 100) + r.Month >= fromKey && (r.Year * 100) + r.Month <= toKey)
            .Select(r => r.Id)
            .ToListAsync(ct);
        foreach (var runId in runs.OrderBy(Key))
        {
            await LockAsync(db, runId, ct);
        }
    }

    /// <summary>The lock key of a payroll month, the same on every server node.</summary>
    internal static long Key(Guid runId) =>
        BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes($"hr.payroll_run:{runId:N}")));

    /// <summary>
    /// The month an input is about to be added to or taken off, in the caller's transaction: locked, read afresh, and refused
    /// once approved (<paramref name="closed"/> words the refusal). A processed month goes back to draft, so it is processed
    /// again, with the change, before it can be approved: approving it as it was would pay the payslips worked out without it.
    /// The caller saves the input and the month together.
    /// </summary>
    public static async Task<Result<PayrollRun>> OpenForInputsAsync(HospitalDbContext db, Guid runId, Func<PayrollRun, Error> closed, CancellationToken ct)
    {
        await LockAsync(db, runId, ct);

        // A month this request read before the lock was taken is read again: another request may have processed or approved it.
        var tracked = db.ChangeTracker.Entries<PayrollRun>().FirstOrDefault(e => e.Entity.Id == runId);
        if (tracked is { State: EntityState.Unchanged })
        {
            await tracked.ReloadAsync(ct);
        }

        var run = tracked is { State: not EntityState.Detached }
            ? tracked.Entity
            : await db.Set<PayrollRun>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null || run.IsDeleted)
        {
            return Error.Rule("payroll.gone", "The payroll no longer exists, so nothing was changed.");
        }

        if (!run.IsEditable)
        {
            return closed(run);
        }

        run.NeedsReprocessing();
        return run;
    }
}
