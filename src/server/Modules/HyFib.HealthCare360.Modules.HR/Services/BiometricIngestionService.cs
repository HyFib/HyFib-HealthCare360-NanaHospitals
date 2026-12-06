using System.Net;
using System.Security.Cryptography;
using System.Text;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Platform.Integrations;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Realtime;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>A punch received from a terminal, already converted to a UTC instant.</summary>
public sealed record PunchCandidate(string Pin, DateTimeOffset PunchedAt, PunchDirection Direction, int? StatusCode, int? VerifyMode, string? WorkCode);

public sealed record PunchIngestResult(int Accepted, int Duplicates, int UnknownPins, int Rejected);

/// <summary>
/// Biometric attendance intake (INT-BIO). Device requests are anonymous, so everything is scoped explicitly to the
/// device's facility; punches are de-duplicated (terminals resend after network drops), implausible timestamps
/// (clock drift into the future, very old backlogs) are refused, and device bookkeeping is written with
/// set-based updates so a terminal polling every 30 seconds does not flood the audit trail.
/// </summary>
public sealed class BiometricIngestionService(
    HospitalDbContext db,
    TimeProvider time,
    IIntegrationLogger integrationLog,
    AttendanceService attendance,
    INotificationService notifications,
    IRealtimePublisher realtime,
    ILogger<BiometricIngestionService> logger)
{
    public const string IntegrationName = "biometric";

    /// <summary>Told to the facility's screens when punches come in, so the live attendance board refetches.</summary>
    public const string PunchedEvent = "hr.attendance.punched";
    public static readonly TimeSpan MaxClockSkew = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan MaxBacklog = TimeSpan.FromDays(90);
    private static readonly TimeSpan SeenThrottle = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The registered, active device with this serial that sends its punches, or null: also when the request comes
    /// from a non-allowed IP, when no address is set for the terminal, or the terminal is one HC360 reads (it sends nothing,
    /// so a push in its name is refused).
    /// </summary>
    public async Task<BiometricDevice?> FindDeviceAsync(string? serialNumber, IPAddress? remoteIp, CancellationToken ct)
    {
        if (!AdmsProtocol.IsValidSerial(serialNumber))
        {
            return null;
        }

        var serial = serialNumber!.Trim();
        var device = await db.Set<BiometricDevice>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .FirstOrDefaultAsync(d => d.SerialNumber == serial, ct);

        // A terminal registered before its address was required pushes nothing until HR sets the address it calls from: a serial
        // number is printed on the device, and taking the first address that calls in would trust whatever called first (R-5).
        var refusal = device switch
        {
            null => "Unregistered serial number.",
            { Connection: BiometricConnection.Pull } => "The terminal is set to be read by HC360, so it may not push.",
            { AllowedIpAddress: null } => $"No address is set for this terminal, so its punches are refused. It called from {NormalizeIp(remoteIp) ?? "an unknown address"}: "
                + "if that is the terminal, set it under HR, Attendance terminals.",
            _ when !device.IsActive
                   || (device.AllowedIpAddress is { } allowed && !string.Equals(allowed, NormalizeIp(remoteIp), StringComparison.OrdinalIgnoreCase))
                => "Device inactive or request from a non-allowed address.",
            _ => null,
        };
        if (refusal is not null)
        {
            await integrationLog.LogAsync(new IntegrationLogEntry(IntegrationName, "zkteco-adms", "device.refused", IntegrationDirection.Inbound, false,
                Reference: serial, Error: refusal, FacilityId: device?.FacilityId), ct);
            return null;
        }

        return device;
    }

    /// <summary>Constant-time check of the JSON punch API key against the stored SHA-256 hash.</summary>
    public static bool VerifyApiKey(BiometricDevice device, string? presentedKey)
    {
        if (string.IsNullOrEmpty(device.ApiKeyHash) || string.IsNullOrEmpty(presentedKey))
        {
            return false;
        }

        var expected = Convert.FromHexString(device.ApiKeyHash);
        var actual = SHA256.HashData(Encoding.UTF8.GetBytes(presentedKey));
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    public static string HashApiKey(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    /// <summary>A new random 256-bit device key (URL-safe).</summary>
    public static string NewApiKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string? NormalizeIp(IPAddress? address) =>
        address is null ? null : (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();

    public async Task<PunchIngestResult> IngestAsync(BiometricDevice device, IReadOnlyList<PunchCandidate> candidates, PunchSource source, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var valid = candidates
            .Where(c => ZkTecoAttLogParser.IsValidPin(c.Pin) && c.PunchedAt <= now + MaxClockSkew && c.PunchedAt >= now - MaxBacklog)
            .ToList();
        var rejected = candidates.Count - valid.Count;
        if (valid.Count == 0)
        {
            return new PunchIngestResult(0, 0, 0, rejected);
        }

        var earliest = valid.Min(c => c.PunchedAt);
        var latest = valid.Max(c => c.PunchedAt);
        var seen = (await db.Set<AttendancePunch>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .Where(p => p.BiometricDeviceId == device.Id && p.PunchedAt >= earliest && p.PunchedAt <= latest)
                .Select(p => new { p.Pin, p.PunchedAt })
                .ToListAsync(ct))
            .Select(p => (p.Pin, p.PunchedAt.UtcTicks))
            .ToHashSet();

        var pins = valid.Select(c => c.Pin).Distinct().ToList();
        var employees = await db.Set<Employee>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(e => e.FacilityId == device.FacilityId && e.BiometricPin != null && pins.Contains(e.BiometricPin))
            .Select(e => new { e.Id, Pin = e.BiometricPin! })
            .ToDictionaryAsync(e => e.Pin, e => e.Id, StringComparer.Ordinal, ct);

        int accepted = 0, duplicates = 0, unknown = 0;
        var matched = new List<(Guid EmployeeId, DateOnly Date)>();
        foreach (var candidate in valid)
        {
            if (!seen.Add((candidate.Pin, candidate.PunchedAt.UtcTicks)))
            {
                duplicates++;
                continue;
            }

            Guid? employeeId = employees.TryGetValue(candidate.Pin, out var id) ? id : null;
            if (employeeId is null)
            {
                unknown++;
            }
            else
            {
                matched.Add((employeeId.Value, DateOnly.FromDateTime(HrClock.ToLocal(candidate.PunchedAt))));
            }

            db.Add(new AttendancePunch
            {
                FacilityId = device.FacilityId,
                EmployeeId = employeeId,
                BiometricDeviceId = device.Id,
                Pin = candidate.Pin,
                PunchedAt = candidate.PunchedAt,
                Direction = candidate.Direction,
                StatusCode = candidate.StatusCode,
                VerifyMode = candidate.VerifyMode,
                WorkCode = candidate.WorkCode,
                Source = source,
                ReceivedAt = now,
            });
            accepted++;
        }

        await db.SaveChangesAsync(ct);

        // The punches are saved: they are acknowledged whatever happens next. A terminal told otherwise sends them again, and they
        // are then skipped as duplicates, so their days would never be computed.
        await RecomputeLateDaysAsync(device, source, matched);
        await integrationLog.LogAsync(new IntegrationLogEntry(IntegrationName, ProviderName(source), "punches.received",
            IntegrationDirection.Inbound, true, Reference: device.SerialNumber,
            Response: $"accepted={accepted} duplicates={duplicates} unknownPins={unknown} rejected={rejected}", FacilityId: device.FacilityId), ct);

        // Punches saved under the caller's transaction (a terminal HC360 reads) are told of once it commits (BiometricPullService).
        if (accepted > 0 && db.Database.CurrentTransaction is null)
        {
            await TellPunchedAsync(device.FacilityId, accepted, ct);
        }

        return new PunchIngestResult(accepted, duplicates, unknown, rejected);
    }

    /// <summary>
    /// Tells the facility's screens that punches came in (<see cref="PunchedEvent"/>), so the live attendance board refetches. It
    /// says only how many: every screen of the facility hears it. One that cannot be sent is logged and dropped by the publisher.
    /// </summary>
    internal Task TellPunchedAsync(Guid facilityId, int punches, CancellationToken ct) =>
        realtime.ToFacilityAsync(facilityId, PunchedEvent, new { punches }, ct);

    /// <summary>
    /// Punches dated yesterday or earlier (a terminal off line sends its backlog late) recompute their days now. The nightly run
    /// computes only the two days before its own date, so those days would stay absent, each a day's loss of pay. A punch also
    /// recomputes the day before its date: a night shift's morning out-punch belongs to it. Days of a month whose payroll is
    /// approved are not computed again: the integration log names them (<c>punches.closed_month</c>) and the attendance managers
    /// are told, to settle any difference with arrears. The punches are already saved, so this runs to its end even if the
    /// terminal hangs up, and a failure is logged (<c>punches.recompute_failed</c>, with the days to compute by hand) rather than
    /// refusing punches that are kept. Where the caller's transaction is open (a terminal HC360 reads, under the job's lock), the
    /// recompute runs in a savepoint: its failure is rolled back alone, and the punches stay.
    /// </summary>
    private async Task RecomputeLateDaysAsync(BiometricDevice device, PunchSource source, IReadOnlyList<(Guid EmployeeId, DateOnly Date)> punches)
    {
        var today = time.LocalToday();
        var late = punches.Where(p => p.Date < today).ToList();
        if (late.Count == 0)
        {
            return;
        }

        var first = late.Min(p => p.Date);
        var to = late.Max(p => p.Date);
        var from = first.AddDays(-1);
        var earliest = to.AddDays(-(AttendanceService.MaxRangeDays - 1));
        from = from < earliest ? earliest : from;
        const string savepoint = "late_punches";

        // The transaction holding the savepoint, while it is held: a savepoint that could not be made is not rolled back to.
        IDbContextTransaction? saved = null;
        try
        {
            if (db.Database.CurrentTransaction is { } transaction)
            {
                await transaction.CreateSavepointAsync(savepoint, CancellationToken.None);
                saved = transaction;
            }

            var closed = await attendance.ClosedMonthNamesAsync(device.FacilityId, first, to, CancellationToken.None);
            await attendance.ComputeAsync(device.FacilityId, from, to, [.. late.Select(p => p.EmployeeId).Distinct()], CancellationToken.None);
            if (closed.Count > 0)
            {
                await TellClosedMonthsAsync(device, source, first, to, closed);
            }

            if (saved is not null)
            {
                await saved.ReleaseSavepointAsync(savepoint, CancellationToken.None);
                saved = null;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (saved is not null)
            {
                await saved.RollbackToSavepointAsync(savepoint, CancellationToken.None);
            }

            db.ChangeTracker.Clear();
            logger.LogError(ex, "Attendance of {From} to {To} was not computed again for the punches terminal {Serial} sent late", from, to, device.SerialNumber);
            await integrationLog.LogAsync(new IntegrationLogEntry(IntegrationName, ProviderName(source), "punches.recompute_failed", IntegrationDirection.Inbound, false,
                Reference: device.SerialNumber,
                Error: $"Punches received late were kept, but the attendance of {from:dd MMM yyyy} to {to:dd MMM yyyy} was not computed again. Compute those days under HR → Attendance.",
                FacilityId: device.FacilityId), CancellationToken.None);
        }
    }

    /// <summary>
    /// Punches of <paramref name="from"/> to <paramref name="to"/> came late for months whose payroll is approved: the integration
    /// log names them, and the attendance managers are told, as for a terminal gone quiet, so the arrears are not missed. Telling
    /// them is not worth undoing the recompute for: a failure to tell them is logged, and goes no further.
    /// </summary>
    private async Task TellClosedMonthsAsync(BiometricDevice device, PunchSource source, DateOnly from, DateOnly to, IReadOnlyList<string> months)
    {
        var paid = string.Join(", ", months);
        await integrationLog.LogAsync(new IntegrationLogEntry(IntegrationName, ProviderName(source), "punches.closed_month", IntegrationDirection.Inbound, true,
            Reference: device.SerialNumber,
            Response: $"Punches of {from:dd MMM yyyy} to {to:dd MMM yyyy} were kept, but the payroll of {paid} is approved, so the attendance of those days is left as it is. Settle any difference with arrears.",
            FacilityId: device.FacilityId), CancellationToken.None);
        try
        {
            await notifications.NotifyPermissionHoldersAsync(HRPermissions.AttendanceManage, device.FacilityId,
                $"Late punches from {device.Name} for a month already paid",
                $"{device.Name} sent punches of {from:dd MMM yyyy} to {to:dd MMM yyyy} late. The payroll of {paid} is approved, so the attendance of those days was left as it is: check the punches of those days and settle any difference with arrears in a later payroll.",
                "/hr/attendance", "hr", "warning", CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "The attendance managers were not told of late punches from terminal {Serial} for {Months}", device.SerialNumber, paid);
        }
    }

    /// <summary>Records a successful upload (and the terminal's new ATTLOG stamp).</summary>
    public async Task RecordPushAsync(BiometricDevice device, IPAddress? remoteIp, string? stamp, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var ip = NormalizeIp(remoteIp);
        var newStamp = AdmsProtocol.IsValidStamp(stamp) ? stamp : device.AttLogStamp;
        await db.Set<BiometricDevice>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(d => d.Id == device.Id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(d => d.LastPushAt, now)
                .SetProperty(d => d.LastHandshakeAt, now)
                .SetProperty(d => d.LastIpAddress, ip)
                .SetProperty(d => d.AttLogStamp, newStamp)
                .SetProperty(d => d.OfflineSince, (DateTimeOffset?)null), ct);
        await LogBackAsync(device, ct);
    }

    /// <summary>
    /// Records that the terminal is alive (handshake/command poll), at most every few minutes; at once when HR was told
    /// it had gone quiet.
    /// </summary>
    public async Task RecordSeenAsync(BiometricDevice device, IPAddress? remoteIp, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (device.OfflineSince is null && device.LastHandshakeAt is { } last && now - last < SeenThrottle)
        {
            return;
        }

        var ip = NormalizeIp(remoteIp);
        await db.Set<BiometricDevice>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(d => d.Id == device.Id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(d => d.LastHandshakeAt, now)
                .SetProperty(d => d.LastIpAddress, ip)
                .SetProperty(d => d.OfflineSince, (DateTimeOffset?)null), ct);
        await LogBackAsync(device, ct);
    }

    /// <summary>A terminal HR was told had gone quiet is heard from again: the integrations dashboard shows it working.</summary>
    internal Task LogBackAsync(BiometricDevice device, CancellationToken ct) =>
        device.OfflineSince is null
            ? Task.CompletedTask
            : integrationLog.LogAsync(new IntegrationLogEntry(IntegrationName, ProviderName(device.Connection == BiometricConnection.Pull ? PunchSource.Pull : PunchSource.Adms),
                "terminal.back", IntegrationDirection.Inbound, true, Reference: device.SerialNumber, FacilityId: device.FacilityId), ct);

    internal static string ProviderName(PunchSource source) => source switch
    {
        PunchSource.Adms => "zkteco-adms",
        PunchSource.Pull => "pull",
        _ => "device-api",
    };
}
