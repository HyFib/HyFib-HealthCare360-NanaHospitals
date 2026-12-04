using Microsoft.EntityFrameworkCore.Storage;

namespace HyFib.HealthCare360.Modules.Clinical.Services;

/// <summary>
/// The transaction a register number is taken in (<see cref="Platform.Numbering.INumberSeries"/>), with the record that
/// carries it: begun unless the caller already runs in one, and committed or disposed only by the code that began it. A
/// number taken outside a transaction is committed at once, so a record refused or failing to save would leave a gap in a
/// statutory register (births, deaths, the MLC register); taken inside, it is given back with the record.
/// </summary>
internal sealed class RegisterTransaction : IAsyncDisposable
{
    private readonly IDbContextTransaction? _own;

    private RegisterTransaction(IDbContextTransaction? own) => _own = own;

    public static async Task<RegisterTransaction> BeginAsync(HospitalDbContext db, CancellationToken ct) =>
        new(db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null);

    /// <summary>Commits the transaction this began; a caller's own transaction is left for the caller to commit.</summary>
    public Task CommitAsync(CancellationToken ct) => _own?.CommitAsync(ct) ?? Task.CompletedTask;

    public ValueTask DisposeAsync() => _own?.DisposeAsync() ?? ValueTask.CompletedTask;
}
