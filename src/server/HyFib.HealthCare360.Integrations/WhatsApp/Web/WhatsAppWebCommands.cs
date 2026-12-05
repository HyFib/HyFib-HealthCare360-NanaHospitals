using HyFib.HealthCare360.Integrations.Domain;

namespace HyFib.HealthCare360.Integrations.WhatsApp.Web;

/// <summary>
/// Administrators' requests to the session (WAW-08): asked for by any server, carried out by the one that runs the
/// session. A request nobody carried out within <see cref="Lifetime"/> is closed as not done.
/// </summary>
internal sealed class WhatsAppWebCommands(HospitalDbContext db, IFieldProtector protector, TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    public async Task<WhatsAppWebCommand> RequestAsync(WhatsAppWebCommandKind kind, string? testPhone, CancellationToken cancellationToken)
    {
        var command = new WhatsAppWebCommand { Kind = kind, TestRecipient = testPhone is null ? null : protector.Protect(testPhone) };
        db.Set<WhatsAppWebCommand>().Add(command);
        await db.SaveChangesAsync(cancellationToken);
        return command;
    }

    public Task<WhatsAppWebCommand?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.Set<WhatsAppWebCommand>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

    /// <summary>The requests not yet carried out, oldest first; stale ones are closed on the way.</summary>
    public async Task<IReadOnlyList<WhatsAppWebCommand>> PendingAsync(CancellationToken cancellationToken)
    {
        var pending = await db.Set<WhatsAppWebCommand>().Where(c => c.CompletedAt == null).OrderBy(c => c.CreatedAt).Take(20).ToListAsync(cancellationToken);
        var stale = time.GetUtcNow() - Lifetime;
        foreach (var command in pending.Where(c => c.CreatedAt < stale))
        {
            Close(command, false, "Not carried out in time: the server that runs WhatsApp Web was not running.");
        }

        await db.SaveChangesAsync(cancellationToken);
        return [.. pending.Where(c => c.CompletedAt is null)];
    }

    public string? TestPhoneOf(WhatsAppWebCommand command) => protector.Unprotect(command.TestRecipient);

    public async Task CompleteAsync(WhatsAppWebCommand command, bool succeeded, string result, CancellationToken cancellationToken)
    {
        Close(command, succeeded, result);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Whether an administrator logged the session out and nobody has asked to link it again since.</summary>
    public async Task<bool> LoggedOutAsync(CancellationToken cancellationToken) =>
        await db.Set<WhatsAppWebCommand>().AsNoTracking()
            .Where(c => c.Kind != WhatsAppWebCommandKind.Test && c.CompletedAt != null && c.Succeeded == true)
            .OrderByDescending(c => c.CompletedAt)
            .Select(c => (WhatsAppWebCommandKind?)c.Kind)
            .FirstOrDefaultAsync(cancellationToken) == WhatsAppWebCommandKind.LogOut;

    private void Close(WhatsAppWebCommand command, bool succeeded, string result)
    {
        command.CompletedAt = time.GetUtcNow();
        command.Succeeded = succeeded;
        command.Result = result.Length > 500 ? result[..500] : result;

        // The test's number is not kept once the test is done.
        command.TestRecipient = null;
    }
}
