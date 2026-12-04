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
/// <para>
/// The lock is the facility's month, not its payroll: leave or a correction on days of a month takes it before the month's
/// payroll has been made, and a payroll made meanwhile is processed and approved under the same lock, so it waits for that
/// change instead of being approved without it.
/// </para>
/// </summary>
internal static class PayrollRunLocks
{
    /// <summary>Takes the lock of the payroll's month, in the transaction that reads and changes it: it lasts as long as that transaction.</summary>
    public static async Task LockAsync(HospitalDbContext db, Guid runId, CancellationToken ct)
    {
        RequireTransaction(db);

        // A payroll's facility and month never change, so they can be read before the lock is taken.
        var tracked = db.ChangeTracker.Entries<PayrollRun>().FirstOrDefault(e => e.Entity.Id == runId)?.Entity;
        var month = tracked is not null
            ? new RunMonth(tracked.FacilityId, tracked.Year, tracked.Month)
            : await db.Set<PayrollRun>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                .Where(r => r.Id == runId)
                .Select(r => new RunMonth(r.FacilityId, r.Year, r.Month))
                .FirstOrDefaultAsync(ct);
        if (month is null)
        {
            // No such payroll: the caller reads none and says so.
            return;
        }

        await LockMonthAsync(db, month.FacilityId, month.Year, month.Month, ct);
    }

    /// <summary>
    /// Takes the locks of the facility's months from <paramref name="from"/>'s to <paramref name="to"/>'s, whether or not their
    /// payrolls have been made, in the caller's transaction and always in the same order (the earliest month first), so two
    /// callers never wait on each other. A check of their payrolls' status made after it holds until the commit: leave or a
    /// correction on days of a month cannot be saved while that month's payroll is approved, nor the payroll processed or
    /// approved while they are saved, even one made after this took the lock.
    /// </summary>
    public static async Task LockMonthsAsync(HospitalDbContext db, Guid facilityId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        RequireTransaction(db);
        for (var month = new DateOnly(from.Year, from.Month, 1); month <= to; month = month.AddMonths(1))
        {
            await LockMonthAsync(db, facilityId, month.Year, month.Month, ct);
        }
    }

    /// <summary>The lock key of a facility's payroll month, the same on every server node.</summary>
    internal static long Key(Guid facilityId, int year, int month) =>
        BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes($"hr.payroll_month:{facilityId:N}:{year:D4}-{month:D2}")));

    private static async Task LockMonthAsync(HospitalDbContext db, Guid facilityId, int year, int month, CancellationToken ct) =>
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({Key(facilityId, year, month)})", ct);

    private static void RequireTransaction(HospitalDbContext db)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                "Lock a payroll month inside the transaction that reads and changes it: the lock lasts as long as that transaction.");
        }
    }

    private sealed record RunMonth(Guid FacilityId, int Year, int Month);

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
