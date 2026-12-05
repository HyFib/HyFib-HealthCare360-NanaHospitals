using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HyFib.HealthCare360.LabAgent;

/// <summary>
/// Runs the backup witness (<see cref="BackupWitness"/>, SRS BKS-04) in the service: once it is set up
/// (<see cref="WitnessCommand"/>), a pass every <see cref="BackupWitnessSettings.EveryMinutes"/>, whose report goes to the
/// server with the device's credential, again every five minutes while the server cannot be reached; the server answers how
/// long the vault may keep a backup, which the next pass keeps to (SRS BKS-07). Not set up, it looks
/// for its settings every quarter hour and does nothing else. It never touches the analysers' relays.
/// </summary>
internal sealed class BackupWitnessWorker(AgentPaths paths, IWitnessFiles files, TimeProvider time, ILoggerFactory loggers) : BackgroundService
{
    private static readonly TimeSpan FirstWait = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan NotSetUpWait = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan ResendEvery = TimeSpan.FromMinutes(5);

    private readonly ILogger _logger = loggers.CreateLogger<BackupWitnessWorker>();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var witness = new BackupWitness(files, time, loggers.CreateLogger<BackupWitness>());
        try
        {
            // The relays start first.
            await Task.Delay(FirstWait, time, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                BackupWitnessSettings? settings;
                try
                {
                    settings = BackupWitnessSettings.Load(paths.WitnessFile);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning("The backup witness's settings in {Path} cannot be read: {Reason}", paths.WitnessFile, ex.Message);
                    settings = null;
                }

                if (settings is null)
                {
                    await Task.Delay(NotSetUpWait, time, stoppingToken);
                    continue;
                }

                var next = time.GetUtcNow() + TimeSpan.FromMinutes(Math.Clamp(settings.EveryMinutes, 15, 1440));
                var report = (await PassAsync(witness, settings, stoppingToken)).ToReport(ServerApi.AppVersion);
                while (!await SendAsync(report, settings, stoppingToken) && time.GetUtcNow() + ResendEvery < next)
                {
                    await Task.Delay(ResendEvery, time, stoppingToken);
                }

                var wait = next - time.GetUtcNow();
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, time, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The service is stopping.
        }
    }

    /// <summary>One pass; one that could not finish is a report of why (internal for the tests).</summary>
    internal async Task<WitnessPass> PassAsync(BackupWitness witness, BackupWitnessSettings settings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(witness);
        try
        {
            return await witness.RunAsync(settings, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogWarning("The backup witness could not finish its pass: {Reason}", ex.Message);
            return WitnessPass.Unchecked(settings,
                $"The backup witness could not finish its check: {ex.Message} Check that the HC360LabAgent service may read the synced folder and write the vault (Install-HC360LabAgent.ps1 grants both).");
        }
    }

    /// <summary>
    /// Sends the report, and records in the vault how long the server says a backup may be kept there (SRS BKS-07); false
    /// when it could not be sent: the agent not enrolled, the server unreachable or refusing it.
    /// </summary>
    private async Task<bool> SendAsync(BackupWitnessReport report, BackupWitnessSettings settings, CancellationToken ct)
    {
        var configuration = AgentConfiguration.Load(paths.ConfigurationFile);
        var secret = configuration.DeviceSecret;
        if (!configuration.IsEnrolled || secret is null)
        {
            _logger.LogWarning("The backup witness's report cannot be sent: this lab agent is not enrolled (Install-HC360LabAgent.ps1).");
            return false;
        }

        try
        {
            using var trust = new ServerTrust(configuration.CaCertificatePem!, configuration.PreviousCaCertificatePem, configuration.NextCaCertificatePem);
            using var api = new ServerApi(configuration.ServerUri!, trust);
            if (await api.ReportBackupWitnessAsync(configuration.DeviceId!.Value, secret, report, ct) is not { } answer)
            {
                _logger.LogWarning("The HC360 server no longer knows this lab agent: the backup witness's report was not taken. Enrol it again.");
                return false;
            }

            Keep(answer, settings);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or CryptographicException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            _logger.LogWarning("The backup witness's report could not be sent ({Reason}); it is sent again shortly", ex.Message);
            return false;
        }
    }

    /// <summary>Records the days the server's answer gives, for the next pass to keep no older backup (internal for the tests).</summary>
    internal void Keep(BackupWitnessAnswer answer, BackupWitnessSettings settings)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(settings);
        if (answer.KeepDays is not { } days || days is < 1 or > BackupVault.MaxKeepDays || settings.VaultDirectory is not { Length: > 0 } vault)
        {
            return;
        }

        try
        {
            BackupVault.SaveKeepDays(BackupWitnessSettings.Normal(vault), days);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("How long the vault may keep a backup could not be recorded in {Vault}: {Reason}", vault, ex.Message);
        }
    }
}
