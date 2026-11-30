using System.Data.Common;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Networking;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Platform.Persistence;

/// <summary>
/// System health while PostgreSQL runs without data checksums: a page the disk silently damages is read as good, and goes
/// into every backup and, by replication, to the standby, so the copies meant to replace it carry the damage too. With
/// checksums PostgreSQL refuses the page as it reads it, while the backups still hold it whole. A warning, not critical:
/// Install-PostgreSQL.ps1 turns them on in a new cluster, and a cluster in use needs a planned stop (DEPLOYMENT.md).
/// Nothing is said on a training or test server (<see cref="PlatformOptions.AllowsSimulators"/>).
/// </summary>
internal sealed class DatabaseChecksumWarnings(HospitalDbContext db, IOptions<PlatformOptions> options) : IHealthWarningSource
{
    public const string Code = "database.checksums_off";

    public async Task<IReadOnlyList<HealthWarning>> WarningsAsync(CancellationToken cancellationToken)
    {
        if (options.Value.AllowsSimulators)
        {
            return [];
        }

        string? setting;
        try
        {
            setting = await db.Database.SqlQuery<string>($"SELECT current_setting('data_checksums') AS \"Value\"").SingleAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            // The database cannot be asked: System health says so on its own.
            return [];
        }

        return Warning(setting) is { } warning ? [warning] : [];
    }

    /// <summary>The warning for PostgreSQL's <c>data_checksums</c> setting; null when they are on, or the setting is not known.</summary>
    internal static HealthWarning? Warning(string? setting) =>
        string.Equals(setting?.Trim(), "off", StringComparison.OrdinalIgnoreCase)
            ? new HealthWarning(Code, "warning",
                "PostgreSQL runs without data checksums: a page the disk damages is read as good, and goes into every backup and to the standby. " +
                "Plan a stop, take a backup, then turn them on with pg_checksums --enable with the PostgreSQL service stopped (docs/deployment/DEPLOYMENT.md, \"Data checksums\").")
            : null;
}
