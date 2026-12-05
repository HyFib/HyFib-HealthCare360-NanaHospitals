namespace HyFib.HealthCare360.LabAgent;

/// <summary>
/// The server endpoints the agent calls and how it identifies itself. They mirror the server's
/// <c>LabAgentProtocol</c> (Integrations › Laboratory › Relay); a test checks the two agree. Paths are relative to the
/// server address the agent was enrolled with.
/// </summary>
internal static class AgentProtocol
{
    public const string CaCertificatePath = "api/v1/system/ca-certificate";
    public const string SystemInfoPath = "api/v1/system/info";
    public const string EnrolPath = "api/v1/devices/enroll";
    public const string HeartbeatPath = "api/v1/integrations/lab/agent/heartbeat";
    public const string RelayPath = "api/v1/integrations/lab/agent/relay/{code}";

    /// <summary>Where the backup witness reports (the server's <c>BackupWitnessProtocol.ReportPath</c>), with the same device credential.</summary>
    public const string BackupWitnessPath = "api/v1/devices/backup-witness";

    public const string DeviceIdHeader = "X-Device-Id";
    public const string DeviceKeyHeader = "X-Device-Key";

    /// <summary>The relay's WebSocket sub-protocol: binary messages carry the serial line's bytes, nothing else.</summary>
    public const string Subprotocol = "hc360.lab-relay.v1";

    public static string RelayPathFor(string code) => RelayPath.Replace("{code}", Uri.EscapeDataString(code), StringComparison.Ordinal);
}

/// <summary>What the server says about itself (the agent compares the CA fingerprint it announces).</summary>
internal sealed record SystemInfo(string Product, string Version, string ServerName, string? FacilityName, string? FacilityCode, string? CaFingerprint);

internal sealed record EnrolRequest(string Code, string Name, string? MachineName, string? OsVersion, string? AppVersion);

internal sealed record EnrolResult(Guid DeviceId, string DeviceSecret, string ServerName, string? CaFingerprint);

/// <summary>
/// Every minute: the agent's version, for each COM port it was asked to open whether it is open, and the hospital CAs it
/// trusts the server through, the one it pins first.
/// </summary>
internal sealed record HeartbeatRequest(string? AppVersion, IReadOnlyList<PortReport> Ports, IReadOnlyList<string> CaFingerprints);

internal sealed record PortReport(string Code, bool Open, string? Error);

/// <summary>The server's answer: the analysers this agent relays, or none while the gateway is off.</summary>
internal sealed record Assignments(Guid DeviceId, string DeviceName, bool GatewayEnabled, int HeartbeatSeconds, IReadOnlyList<Assignment> Instruments);

internal sealed record Assignment(string Code, string? Name, string Protocol, SerialSettings Port);

/// <summary>A COM port's settings, named as System.IO.Ports names them.</summary>
internal sealed record SerialSettings(string PortName, int BaudRate, int DataBits, string Parity, string StopBits, string Handshake, bool DtrEnable, bool RtsEnable);

/// <summary>
/// What the backup witness found in its last pass (SRS BKS-04), as the server's <c>BackupWitnessReportRequest</c> reads it:
/// the newest backup it saw, the newest it holds whole in its vault and the manifest it checked it against, the files it
/// needs that are online-only on this PC, its problems, and the vault's use.
/// </summary>
internal sealed record BackupWitnessReport(
    bool DatabaseOnly,
    string? NewestBackupId,
    string? VerifiedBackupId,
    string? VerifiedManifestSha256,
    DateTimeOffset? VerifiedAt,
    int FilesVerified,
    long BytesVerified,
    int NotDownloaded,
    IReadOnlyList<string> Problems,
    long VaultBytes,
    long VaultQuotaBytes,
    int VaultSets,
    string? AgentVersion)
{
    /// <summary>The most problems one report lists, each at most <see cref="MaxProblemLength"/> characters, as the server takes them.</summary>
    public const int MaxProblems = 50;

    public const int MaxProblemLength = 500;

    public const int MaxVersionLength = 50;
}

/// <summary>
/// The server's answer to a report, as its <c>BackupWitnessAnswer</c> writes it: the most days the vault may keep a backup,
/// counted from when it was made, the days the server keeps its own (SRS BKS-07); null from a server that does not say.
/// </summary>
internal sealed record BackupWitnessAnswer(int? KeepDays);
