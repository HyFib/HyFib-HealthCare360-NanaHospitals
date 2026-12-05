using System.Security.Cryptography;
using System.Text.Json;
using HyFib.HealthCare360.WindowsInterop.Trust;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HyFib.HealthCare360.LabAgent;

/// <summary>Where the agent keeps its configuration (the service default, or <c>--config</c>).</summary>
internal sealed record AgentPaths(string ConfigurationFile)
{
    /// <summary>The backup witness's settings, beside the configuration (<see cref="BackupWitnessSettings"/>).</summary>
    public string WitnessFile => WitnessFileBeside(ConfigurationFile);

    public static string WitnessFileBeside(string configurationFile) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configurationFile))!, BackupWitnessSettings.FileName);
}

/// <summary>Which relays to start and stop so the running ones match the server's assignments.</summary>
internal static class RelayPlan
{
    private static readonly JsonSerializerOptions SignatureJson = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Relays whose analyser is no longer assigned, or whose port settings changed, are stopped; new and changed ones are
    /// started. Unchanged relays keep running untouched, so a heartbeat never interrupts a working line.
    /// </summary>
    public static (IReadOnlyList<Assignment> Start, IReadOnlyList<string> Stop) Diff(IReadOnlyDictionary<string, Assignment> running, IReadOnlyList<Assignment> assigned)
    {
        var wanted = assigned.GroupBy(a => a.Code, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var stop = running.Where(r => !wanted.TryGetValue(r.Key, out var want) || Signature(want) != Signature(r.Value)).Select(r => r.Key).ToList();
        var start = wanted.Values.Where(w => !running.ContainsKey(w.Code) || stop.Contains(w.Code, StringComparer.OrdinalIgnoreCase)).ToList();
        return (start, stop);
    }

    private static string Signature(Assignment assignment) => JsonSerializer.Serialize(assignment, SignatureJson);
}

/// <summary>
/// The service's main loop. Every minute (as the server says) it sends a heartbeat with the state of each COM port and
/// gets back its analysers, then starts, restarts or stops relays to match. While the server cannot be reached the
/// relays keep trying on their own. When the server no longer knows the agent (revoked, or enrolled again elsewhere), every
/// relay stops until the agent is enrolled again. A changed configuration file (a new enrolment) is picked up without a
/// restart. While it relays an analyser, it keeps the PC from sleeping (<see cref="KeepAwake"/>).
/// </summary>
internal sealed class AgentWorker(AgentPaths paths, ISerialLineFactory lines, IPowerRequests power, TimeProvider time, ILoggerFactory loggers)
    : BackgroundService
{
    private static readonly TimeSpan NotEnrolledWait = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan RevokedWait = TimeSpan.FromMinutes(5);

    /// <summary>How often the agent asks the server for the next hospital CA, and whether it switched to it.</summary>
    private static readonly TimeSpan FollowCaEvery = TimeSpan.FromHours(6);

    private readonly ILogger _logger = loggers.CreateLogger<AgentWorker>();
    private readonly Dictionary<string, InstrumentRelay> _relays = new(StringComparer.OrdinalIgnoreCase);
    private readonly KeepAwake _awake = new(power, loggers.CreateLogger<KeepAwake>());

    public override void Dispose()
    {
        _awake.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var stamp = Stamp();
                var configuration = AgentConfiguration.Load(paths.ConfigurationFile);
                var secret = configuration.DeviceSecret;
                if (!configuration.IsEnrolled || secret is null)
                {
                    _logger.LogError(
                        "This lab agent is not enrolled (or its configuration cannot be read on this PC). Run Install-HC360LabAgent.ps1 with an enrolment code from Administration › Devices.");
                    await StopAllAsync();
                    await Task.Delay(NotEnrolledWait, time, stoppingToken);
                    continue;
                }

                using var trust = new ServerTrust(configuration.CaCertificatePem!, configuration.PreviousCaCertificatePem, configuration.NextCaCertificatePem);
                using var api = new ServerApi(configuration.ServerUri!, trust);
                var connector = new RelayConnector(configuration.ServerUri!, trust, configuration.DeviceId!.Value, secret);
                await RunEnrolledAsync(configuration, secret, trust, api, connector, stamp, stoppingToken);
                await StopAllAsync();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The service is stopping.
        }
        finally
        {
            await StopAllAsync();
        }
    }

    /// <summary>
    /// Heartbeats until the configuration file changes or the server no longer knows the agent. Every six hours, after a
    /// heartbeat that reached the server, it also follows the hospital CA's rollover (<see cref="FollowCaAsync"/>).
    /// </summary>
    private async Task RunEnrolledAsync(
        AgentConfiguration configuration, string secret, ServerTrust trust, ServerApi api, IRelayConnector connector, DateTime stamp,
        CancellationToken stoppingToken)
    {
        var deviceId = configuration.DeviceId!.Value;
        var unreachable = new Backoff(TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(1));
        var reportedOutage = false;
        var nextCaCheck = time.GetUtcNow();
        while (!stoppingToken.IsCancellationRequested && Stamp() == stamp)
        {
            var report = new HeartbeatRequest(ServerApi.AppVersion, _relays.Values.Select(r => r.Report).ToList(), trust.Pins.Fingerprints(time.GetUtcNow()));
            HeartbeatOutcome outcome;
            try
            {
                outcome = await api.HeartbeatAsync(deviceId, secret, report, stoppingToken);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !stoppingToken.IsCancellationRequested)
            {
                if (!reportedOutage)
                {
                    _logger.LogWarning("The HC360 server cannot be reached ({Reason}); the analysers keep reconnecting on their own", ex.Message);
                    reportedOutage = true;
                }

                await Task.Delay(unreachable.Next(), time, stoppingToken);
                continue;
            }

            unreachable.Reset();
            if (reportedOutage)
            {
                _logger.LogInformation("The HC360 server can be reached again");
                reportedOutage = false;
            }

            if (outcome.NotEnrolled || outcome.Assignments is null)
            {
                _logger.LogError("The HC360 server no longer knows this lab agent (revoked, or enrolled again). Enrol it again with a new code from Administration › Devices.");
                await StopAllAsync();
                await Task.Delay(RevokedWait, time, stoppingToken);
                return;
            }

            if (time.GetUtcNow() >= nextCaCheck)
            {
                nextCaCheck = time.GetUtcNow() + FollowCaEvery;
                stamp = await FollowCaAsync(configuration, trust, api, stamp, stoppingToken);
            }

            var assignments = outcome.Assignments;
            await ApplyAsync(assignments.GatewayEnabled ? assignments.Instruments : [], connector);
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(assignments.HeartbeatSeconds, 15, 300)), time, stoppingToken);
        }
    }

    /// <summary>
    /// Follows the hospital CA's two-step rollover (CA-ROLLOVER.md): once IT prepared the next CA ('certificates prepare-ca'),
    /// holds it as a second pin on the word of the CA the agent pins; once the server switched to it ('certificates
    /// switch-ca'), pins it, and keeps the CA it replaced as a second pin until that expires. The heartbeat reports the CAs
    /// held, so System health names an agent that does not hold the next CA, and the switch waits for it. The relays keep
    /// running: the check they use changes in place, and the configuration file's new time is the agent's own write, not a
    /// new enrolment. Returns the file time to watch from now on.
    /// </summary>
    private async Task<DateTime> FollowCaAsync(AgentConfiguration configuration, ServerTrust trust, ServerApi api, DateTime stamp, CancellationToken stoppingToken)
    {
        HospitalCaStep? step;
        try
        {
            step = await api.CheckCaAsync(time.GetUtcNow(), stoppingToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or CryptographicException
            || (ex is TaskCanceledException && !stoppingToken.IsCancellationRequested))
        {
            _logger.LogDebug(ex, "Could not ask the HC360 server for its CAs; trying again later");
            return stamp;
        }

        // A new enrolment written meanwhile is not overwritten: the loop picks it up.
        if (step is null || Stamp() != stamp)
        {
            return stamp;
        }

        try
        {
            configuration.Take(step, paths.ConfigurationFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "The hospital CA's rollover could not be saved; this lab agent keeps the CAs it holds and tries again later");
            return stamp;
        }

        switch (step)
        {
            case HospitalCaStep.HoldNext hold:
                trust.Pins.Hold(hold.Next);
                _logger.LogInformation("The HC360 server prepared the next hospital CA {Fingerprint}: this lab agent holds it for the switch", hold.Next.Fingerprint);
                break;
            case HospitalCaStep.SwitchToNext switched:
                trust.Pins.SwitchToNext();
                _logger.LogInformation(
                    "The HC360 server switched to the hospital CA {Fingerprint}: this lab agent pins it, and the one it replaced until that expires",
                    switched.Fingerprint);
                break;
        }

        return Stamp();
    }

    /// <summary>Starts, restarts and stops relays to match <paramref name="assigned"/> (internal for the tests).</summary>
    internal async Task ApplyAsync(IReadOnlyList<Assignment> assigned, IRelayConnector connector)
    {
        var (start, stop) = RelayPlan.Diff(_relays.ToDictionary(r => r.Key, r => r.Value.Assignment, StringComparer.OrdinalIgnoreCase), assigned);
        foreach (var code in stop)
        {
            _logger.LogInformation("Stopping the relay of analyser {Instrument}", code);
            await _relays[code].DisposeAsync();
            _relays.Remove(code);
        }

        foreach (var assignment in start)
        {
            _logger.LogInformation("Starting the relay of analyser {Instrument} on {Port}", assignment.Code, assignment.Port.PortName);
            var relay = new InstrumentRelay(assignment, lines, connector, time, loggers.CreateLogger<InstrumentRelay>());
            _relays[assignment.Code] = relay;
            relay.Start();
        }

        _awake.Relaying(_relays.Values.Select(r => r.Assignment.Port.PortName));
    }

    /// <summary>Stops every relay (internal for the tests).</summary>
    internal async Task StopAllAsync()
    {
        foreach (var relay in _relays.Values)
        {
            await relay.DisposeAsync();
        }

        _relays.Clear();
        _awake.Relaying([]);
    }

    /// <summary>When the configuration file was last written, so a new enrolment is noticed.</summary>
    private DateTime Stamp() => File.Exists(paths.ConfigurationFile) ? File.GetLastWriteTimeUtc(paths.ConfigurationFile) : DateTime.MinValue;
}
