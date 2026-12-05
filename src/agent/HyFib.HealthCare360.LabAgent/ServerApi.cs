using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using HyFib.HealthCare360.WindowsInterop.Trust;

namespace HyFib.HealthCare360.LabAgent;

/// <summary>The outcome of a heartbeat: the agent's analysers, or that the server no longer knows the agent.</summary>
internal sealed record HeartbeatOutcome(Assignments? Assignments, bool NotEnrolled);

/// <summary>The few calls the agent makes to the HC360 server, all over the pinned connection (<see cref="ServerTrust"/>).</summary>
internal sealed class ServerApi(Uri baseUri, ServerTrust trust) : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _http = trust.CreateHttpClient(baseUri, TimeSpan.FromSeconds(30));

    public static string AppVersion { get; } =
        typeof(ServerApi).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "1.0.0";

    public Task<SystemInfo?> GetSystemInfoAsync(CancellationToken cancellationToken) =>
        _http.GetFromJsonAsync<SystemInfo>(AgentProtocol.SystemInfoPath, Json, cancellationToken);

    public async Task<EnrolResult> EnrolAsync(string code, string name, CancellationToken cancellationToken)
    {
        using var response = await _http.PostAsJsonAsync(AgentProtocol.EnrolPath,
            new EnrolRequest(code, name, Environment.MachineName, Environment.OSVersion.VersionString, AppVersion), Json, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new AgentProblemException(await ProblemAsync(response, cancellationToken));
        }

        return await response.Content.ReadFromJsonAsync<EnrolResult>(Json, cancellationToken)
               ?? throw new AgentProblemException("The server returned an empty enrolment answer.");
    }

    /// <summary>Reports the COM ports and gets the analysers to relay. Throws HttpRequestException when the server cannot be reached.</summary>
    public async Task<HeartbeatOutcome> HeartbeatAsync(Guid deviceId, string secret, HeartbeatRequest report, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, AgentProtocol.HeartbeatPath) { Content = JsonContent.Create(report, options: Json) };
        request.Headers.Add(AgentProtocol.DeviceIdHeader, deviceId.ToString());
        request.Headers.Add(AgentProtocol.DeviceKeyHeader, secret);
        using var response = await _http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            return new HeartbeatOutcome(null, NotEnrolled: true);
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(await ProblemAsync(response, cancellationToken), null, response.StatusCode);
        }

        return new HeartbeatOutcome(await response.Content.ReadFromJsonAsync<Assignments>(Json, cancellationToken), NotEnrolled: false);
    }

    /// <summary>
    /// Sends the backup witness's report (SRS BKS-04) with the device's credential: the server's answer, how long the vault
    /// may keep a backup (SRS BKS-07); null when the server no longer knows the agent. Throws HttpRequestException when the
    /// server cannot be reached or refuses the report.
    /// </summary>
    public async Task<BackupWitnessAnswer?> ReportBackupWitnessAsync(Guid deviceId, string secret, BackupWitnessReport report, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, AgentProtocol.BackupWitnessPath) { Content = JsonContent.Create(report, options: Json) };
        request.Headers.Add(AgentProtocol.DeviceIdHeader, deviceId.ToString());
        request.Headers.Add(AgentProtocol.DeviceKeyHeader, secret);
        using var response = await _http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(await ProblemAsync(response, cancellationToken), null, response.StatusCode);
        }

        // A server that answers nothing gives no keeping time: the vault then keeps the newest backups its quota holds.
        return response.StatusCode == HttpStatusCode.NoContent
            ? new BackupWitnessAnswer(null)
            : await response.Content.ReadFromJsonAsync<BackupWitnessAnswer>(Json, cancellationToken) ?? new BackupWitnessAnswer(null);
    }

    /// <summary>
    /// The hospital CA rollover's next step for this agent (<see cref="HospitalCaFollow.CheckAsync"/>): hold the next CA the
    /// server prepared, on the word of the CA it pins, or switch to it once the server did. Asked over the pinned connection;
    /// null when there is nothing to do.
    /// </summary>
    public Task<HospitalCaStep?> CheckCaAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        HospitalCaFollow.CheckAsync(_http, trust.Pins, now, cancellationToken);

    /// <summary>
    /// First contact with a server not yet trusted: download its public CA certificate. The TLS certificate cannot be
    /// checked yet, so the caller trusts the result only when its fingerprint equals the one IT gave at installation.
    /// </summary>
    [SuppressMessage("Security", "CA5359:Do not disable certificate validation",
        Justification = "Trust on first use: the downloaded CA is used only if its fingerprint equals the one IT passed to the installer (EnrolCommand).")]
    public static async Task<(string Pem, string Fingerprint)> FetchCaCertificateAsync(Uri baseUri, CancellationToken cancellationToken)
    {
        using var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true },
        };
        using var http = new HttpClient(handler) { BaseAddress = baseUri, Timeout = TimeSpan.FromSeconds(15) };
        var pem = await http.GetStringAsync(AgentProtocol.CaCertificatePath, cancellationToken);
        using var certificate = X509Certificate2.CreateFromPem(pem);
        if (!certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(b => b.CertificateAuthority))
        {
            throw new AgentProblemException("The server did not return a CA certificate.");
        }

        return (pem, ServerTrust.ComputeFingerprint(certificate));
    }

    public void Dispose() => _http.Dispose();

    private static async Task<string> ProblemAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var root = document.RootElement;
            var title = root.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            var detail = root.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
            if (title is not null || detail is not null)
            {
                return string.Join(" ", new[] { title, detail }.Where(s => !string.IsNullOrWhiteSpace(s)));
            }
        }
        catch (JsonException)
        {
            // Not a problem-details body.
        }

        return $"The server answered {(int)response.StatusCode} {response.ReasonPhrase}.";
    }
}

/// <summary>A problem the server described, to show the person installing the agent as it is.</summary>
internal sealed class AgentProblemException(string message) : Exception(message);
