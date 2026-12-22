namespace HyFib.HealthCare360.Platform.Hosting;

/// <summary>Root configuration section <c>HealthCare360</c> for the Server Node.</summary>
public sealed class PlatformOptions
{
    public const string SectionName = "HealthCare360";

    /// <summary>Data root. Default: %ProgramData%\HyFib\HealthCare360 on Windows, ./hc360-data elsewhere.</summary>
    public string? DataDirectory { get; set; }

    /// <summary>HTTPS port of the staff app, HC360 Desktop and the integrations, served on the hospital LAN/WiFi.</summary>
    public int HttpsPort { get; set; } = 7360;

    /// <summary>
    /// HTTPS port of the patient portal: an address of its own, so script on a portal page, such as the payment checkout,
    /// cannot reach the staff app or a staff session (ASVS V3.5.4, <see cref="Http.ListenerPaths"/>). Portal links to the
    /// staff port are sent here.
    /// </summary>
    public int PortalHttpsPort { get; set; } = 7361;

    /// <summary>
    /// HTTPS port of the interactive API reference while it is on (<see cref="EnableApiReference"/>): an address of its own,
    /// on the server machine only, that takes and sets no cookies.
    /// </summary>
    public int ApiReferencePort { get; set; } = 7362;

    /// <summary>Optional plain-HTTP port used only to redirect to HTTPS (0 = disabled).</summary>
    public int HttpRedirectPort { get; set; }

    /// <summary>Default facility code used on first start (UHID prefix etc.).</summary>
    public string DefaultFacilityCode { get; set; } = "NH";

    public string DefaultFacilityName { get; set; } = "Nana Hospitals";

    public string TimeZone { get; set; } = "Asia/Kolkata";

    /// <summary>
    /// Apply EF Core migrations automatically at start-up, after a verified backup of the existing database
    /// (<see cref="BackupOptions.BeforeMigrations"/>).
    /// </summary>
    public bool AutoMigrate { get; set; } = true;

    /// <summary>
    /// Seed demonstration practitioners/patients (never enable in production). It makes the server a training or test
    /// server, the only kind whose integrations may use their simulators (<see cref="AllowsSimulators"/>).
    /// </summary>
    public bool SeedDemoData { get; set; }

    /// <summary>Process role: <c>all</c> (default), <c>api</c> (no background jobs) or <c>worker</c> (jobs only).</summary>
    public string Role { get; set; } = "all";

    /// <summary>
    /// Serve the interactive API reference at /docs on <see cref="ApiReferencePort"/> (always on in development).
    /// </summary>
    public bool EnableApiReference { get; set; }

    public SecurityOptions Security { get; set; } = new();

    public NetworkOptions Network { get; set; } = new();

    /// <summary>
    /// The executive dashboard: the hospital's headline figures for its leaders away from the hospital, on an address of its
    /// own on the server machine that a tunnel publishes (off by default; <see cref="ExecutiveDashboardOptions"/>).
    /// </summary>
    public ExecutiveDashboardOptions ExecutiveDashboard { get; set; } = new();

    /// <summary>The oldest HC360 Desktop and lab agent supported (<see cref="ClientVersionOptions"/>).</summary>
    public ClientVersionOptions Clients { get; set; } = new();

    public BackupOptions Backup { get; set; } = new();

    public PdfOptions Pdf { get; set; } = new();

    public ClusterOptions Cluster { get; set; } = new();

    public PartitionOptions Partitions { get; set; } = new();

    public RateLimitOptions RateLimits { get; set; } = new();

    public AuditOptions Audit { get; set; } = new();

    public TimeSyncOptions TimeSync { get; set; } = new();

    /// <summary>The server's log events, and the audit chain's anchors, sent off this machine to a syslog collector (off by default).</summary>
    public SyslogOptions Syslog { get; set; } = new();

    /// <summary>How the server reaches PostgreSQL (<see cref="Persistence.DatabaseTls"/>).</summary>
    public DatabaseOptions Database { get; set; } = new();

    /// <summary>Every stored document copied to a OneDrive folder before its row commits (off by default; gap review D2).</summary>
    public Files.OneDrive.DocumentCopyOptions DocumentCopy { get; set; } = new();

    public bool RunsJobs => !string.Equals(Role, "api", StringComparison.OrdinalIgnoreCase);

    public bool ServesApi => !string.Equals(Role, "worker", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the integrations' simulators may stand in for the real ones (<see cref="Integrations.TrainingSimulators"/>):
    /// only on a training or test server, one set up with demonstration data, never on a hospital's live server.
    /// </summary>
    public bool AllowsSimulators => SeedDemoData;
}

public sealed class SecurityOptions
{
    public string Issuer { get; set; } = "hc360";
    public string Audience { get; set; } = "hc360";
    public int AccessTokenMinutes { get; set; } = 10;

    /// <summary>Absolute session length — one clinical shift.</summary>
    public int SessionHours { get; set; } = 12;

    /// <summary>
    /// A staff session ends after this long with nobody using the app. Its screen locks long before, after the
    /// <c>ui.idleLockMinutes</c> setting (10 minutes by default).
    /// </summary>
    public int SessionIdleMinutes { get; set; } = 120;

    /// <summary>A patient portal session ends after this long with nobody using it: portals run on shared phones.</summary>
    public int PortalSessionIdleMinutes { get; set; } = 20;

    /// <summary>
    /// Wrong passwords and wrong authenticator codes in a row before an account locks for <see cref="LockoutMinutes"/>;
    /// each further run of this many doubles the lock, up to 24 hours.
    /// </summary>
    public int MaxFailedLogins { get; set; } = 5;
    public int LockoutMinutes { get; set; } = 15;

    /// <summary>
    /// Failures are forgotten after this long without another, so the occasional mistyped password does not add up to
    /// ever longer locks.
    /// </summary>
    public int FailedLoginResetHours { get; set; } = 24;

    /// <summary>How long a temporary password an administrator gives out works; the user replaces it at first sign-in.</summary>
    public int TemporaryPasswordHours { get; set; } = 72;

    public int MinPasswordLength { get; set; } = 12;
    public int PasswordHashIterations { get; set; } = 210_000;

    /// <summary>
    /// Enforce TOTP for <see cref="MfaRequiredRoles"/> and, with <see cref="MfaForAdministration"/>, for administrators
    /// (disable only on development machines).
    /// </summary>
    public bool EnforceMfa { get; set; } = true;

    /// <summary>
    /// Roles that must use TOTP multi-factor authentication: the administrators, and those who handle accounts, payroll
    /// and staff bank details.
    /// </summary>
    public string[] MfaRequiredRoles { get; set; } = ["SuperAdmin", "HospitalAdmin", "Accountant", "HrManager"];

    /// <summary>
    /// Also require TOTP from anyone holding an administrative permission (<see cref="Security.PlatformPermissions.IsAdministrative"/>),
    /// whatever their roles are called, so a custom role with administrative rights needs it too.
    /// </summary>
    public bool MfaForAdministration { get; set; } = true;

    /// <summary>Roles that may sign in only from enrolled HC360 Desktop devices.</summary>
    public string[] EnrolledDeviceRequiredRoles { get; set; } = [];

    /// <summary>
    /// Administration works only in HC360 Desktop on an enrolled computer (<see cref="Security.AdministrationOnDesktop"/>,
    /// SRS SEC-08). The <c>security.administrationRequiresDesktop</c> setting, under Administration › Settings, overrides it.
    /// </summary>
    public bool AdministrationRequiresDesktop { get; set; } = true;

    public int MaxPinAttempts { get; set; } = 5;
}

public sealed class NetworkOptions
{
    public bool EnableMdns { get; set; } = true;
    public string MdnsServiceType { get; set; } = "_hc360._tcp";

    /// <summary>
    /// The link monitor (DED-06): the Server Node's WiFi and, on a cabled LAN, its network cables, sampled every
    /// <see cref="WifiSampleSeconds"/>. Off, neither is watched, and System health judges no link.
    /// </summary>
    public bool EnableWifiMonitor { get; set; } = true;

    public int WifiSampleSeconds { get; set; } = 30;

    /// <summary>Signal quality (0–100) below which the link is considered degraded.</summary>
    public int WifiWeakSignalThreshold { get; set; } = 40;

    /// <summary>Approved staff SSIDs; connecting elsewhere raises a security warning (empty = no check).</summary>
    public string[] ApprovedSsids { get; set; } = [];

    /// <summary>Generate a private hospital CA + server certificate on first start.</summary>
    public bool GenerateLanCertificate { get; set; } = true;

    /// <summary>Administrator-supplied PFX (overrides the generated certificate).</summary>
    public string? CertificatePath { get; set; }

    public string? CertificatePassword { get; set; }

    /// <summary>Extra DNS names to include in the generated server certificate.</summary>
    public string[] AdditionalHostNames { get; set; } = [];

    /// <summary>
    /// Addresses of the reverse proxies in front of the server (SCAL-01), such as <c>10.0.0.5</c>. A request from one of
    /// them is taken to come from the client its <c>X-Forwarded-For</c> header names, and over the scheme its
    /// <c>X-Forwarded-Proto</c> names, so per-address rate limits, the audit trail, device and webhook address checks see
    /// the real client. Empty (the default): the headers are ignored, so nobody can claim another address by sending them.
    /// </summary>
    public string[] KnownProxies { get; set; } = [];

    /// <summary>Networks the reverse proxies are on, in CIDR form (<c>10.0.0.0/29</c>), as for <see cref="KnownProxies"/>.</summary>
    public string[] KnownNetworks { get; set; } = [];

    /// <summary>
    /// The hospital's own IPv6 networks with internet (global) addresses, in CIDR form (<c>2001:db8:12::/48</c>), where they
    /// are not the server's own: per-address limits count each address in them on its own, as on the server's own network,
    /// instead of by its /64 (<see cref="Http.ClientAddresses"/>). Needed only where workstations on other subnets reach the
    /// server over such addresses.
    /// </summary>
    public string[] LocalNetworks { get; set; } = [];

    public bool BehindReverseProxy => KnownProxies.Length > 0 || KnownNetworks.Length > 0;
}

/// <summary>
/// The executive dashboard's address (<see cref="Http.Listener.Executive"/>): the Executive dashboard's KPIs, to read only,
/// for the hospital's leaders away from the hospital. It listens on the server machine alone (localhost), for a tunnel agent
/// on the same machine to publish (Cloudflare Tunnel's cloudflared, or Tailscale), so nothing is opened in the firewall
/// and the staff app's address stays on the hospital network. It answers its own app, its sign-in and the KPIs, and nothing
/// else (<see cref="Http.ListenerPaths"/>); signing in there takes an authenticator code, always
/// (<see cref="Identity.AuthService"/>). docs/deployment/DEPLOYMENT.md, "The executive dashboard from outside the hospital".
/// </summary>
public sealed class ExecutiveDashboardOptions
{
    public const int DefaultPort = 7363;

    /// <summary>The header Cloudflare names the visitor's address in.</summary>
    public const string CloudflareClientAddressHeader = "CF-Connecting-IP";

    /// <summary>The longest a session of the dashboard may go unused (<see cref="SessionIdleMinutes"/>).</summary>
    public const int MaxSessionIdleMinutes = 60;

    private const string AccessDomainSuffix = ".cloudflareaccess.com";

    /// <summary>Listen on <see cref="Port"/>. Off by default: nothing answers there.</summary>
    public bool Enabled { get; set; }

    /// <summary>The HTTPS port on localhost the tunnel agent forwards to.</summary>
    public int Port { get; set; } = DefaultPort;

    /// <summary>
    /// The header the tunnel agent names the visitor's address in. Every request comes from the agent on this machine, so
    /// without it all visitors would share one sign-in budget and the audit trail would show the server's own address.
    /// Cloudflare's <c>CF-Connecting-IP</c> by default; <c>X-Forwarded-For</c> for Tailscale Serve, whose last address is
    /// taken. It is read on this address only, which nothing but a program on the server machine can reach. Empty: none.
    /// </summary>
    public string? ClientAddressHeader { get; set; } = CloudflareClientAddressHeader;

    /// <summary>Minutes without use before a session of the dashboard ends (it has no lock screen); at most 60.</summary>
    public int SessionIdleMinutes { get; set; } = 15;

    /// <summary>
    /// The Cloudflare Zero Trust team domain whose Access application stands in front of the dashboard, such as
    /// <c>nanahospitals.cloudflareaccess.com</c>. With <see cref="CloudflareAccessAudience"/>, every request must carry the
    /// token Access signs for that application (<see cref="Http.CloudflareAccess"/>), so a request that did not pass
    /// Access is refused: one through a second public hostname that Access does not cover, or from a program on this machine.
    /// </summary>
    public string? CloudflareAccessTeamDomain { get; set; }

    /// <summary>The Access application's audience tag (AUD), from its Additional settings in Cloudflare Zero Trust.</summary>
    public string? CloudflareAccessAudience { get; set; }

    /// <summary>Whether every request must carry a Cloudflare Access token (either setting given; both are needed).</summary>
    public bool RequiresCloudflareAccess =>
        !string.IsNullOrWhiteSpace(CloudflareAccessTeamDomain) || !string.IsNullOrWhiteSpace(CloudflareAccessAudience);

    /// <summary>The team domain's host name, as given with or without <c>https://</c> and a closing slash.</summary>
    public string? CloudflareAccessHost =>
        CloudflareAccessTeamDomain?.Trim() is { Length: > 0 } domain
            ? (domain.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? domain[8..] : domain).TrimEnd('/').ToLowerInvariant()
            : null;

    /// <summary>The settings that cannot work, for the start-up check (the port's own is <see cref="Http.Listeners.PortProblem"/>).</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        if (SessionIdleMinutes is < 1 or > MaxSessionIdleMinutes)
        {
            problems.Add($"HealthCare360:ExecutiveDashboard:SessionIdleMinutes is {SessionIdleMinutes}; it must be between 1 and {MaxSessionIdleMinutes}.");
        }

        if (ClientAddressHeader is { Length: > 0 } header && !header.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
        {
            problems.Add($"HealthCare360:ExecutiveDashboard:ClientAddressHeader is '{header}', which is not the name of a header such as {CloudflareClientAddressHeader}.");
        }

        if (RequiresCloudflareAccess)
        {
            var host = CloudflareAccessHost;
            if (host is null || !host.EndsWith(AccessDomainSuffix, StringComparison.Ordinal) || host.Length == AccessDomainSuffix.Length
                || Uri.CheckHostName(host) != UriHostNameType.Dns)
            {
                problems.Add("HealthCare360:ExecutiveDashboard:CloudflareAccessTeamDomain must be the Zero Trust team domain, such as " +
                             $"nanahospitals{AccessDomainSuffix} (Cloudflare Zero Trust › Settings), not '{CloudflareAccessTeamDomain}'.");
            }

            if (string.IsNullOrWhiteSpace(CloudflareAccessAudience) || CloudflareAccessAudience.Any(char.IsWhiteSpace))
            {
                problems.Add("HealthCare360:ExecutiveDashboard:CloudflareAccessAudience must be the Access application's audience tag (AUD), " +
                             "from its Additional settings in Cloudflare Zero Trust.");
            }
        }

        return problems;
    }
}

/// <summary>
/// Several HC360 servers on one database (SCAL-01): API nodes behind a reverse proxy and one node that runs the jobs
/// (<c>--role</c>). Any node may answer any request, so what a request may need from a file is kept in
/// <see cref="SharedDirectory"/>, the same folder for every node.
/// </summary>
public sealed class ClusterOptions
{
    /// <summary>
    /// A folder every node reads and writes, such as a file share (<c>\\hc360-files\hc360</c>): the keys (the data
    /// encryption keys, the sign-in token key, the backup recovery key and the Data Protection key ring that protects them)
    /// and the stored documents are kept here instead of under each node's data directory. Empty (the default) on a single
    /// Server Node.
    /// </summary>
    public string? SharedDirectory { get; set; }

    /// <summary>
    /// Thumbprint of the certificate, with its RSA private key, in the Local Computer's Personal store of every node, that
    /// protects the Data Protection key ring in <see cref="SharedDirectory"/>: machine DPAPI, which protects it on a single
    /// node, cannot be read on another machine.
    /// </summary>
    public string? KeyCertificateThumbprint { get; set; }

    /// <summary>Or a PFX file holding that certificate and its private key, opened with <see cref="KeyCertificatePassword"/>.</summary>
    public string? KeyCertificatePath { get; set; }

    public string? KeyCertificatePassword { get; set; }

    public bool IsShared => !string.IsNullOrWhiteSpace(SharedDirectory);
}

/// <summary>
/// Monthly partitions of the busiest tables (SCAL-04): the audit trail, remote-monitoring readings, the patient and staff
/// message log and the integration log. The node that runs the jobs adds each month's partition ahead of time. It never
/// drops one: what is deleted, and when, is the Privacy module's retention schedule, which keeps each kind of record at
/// least as long as the law asks, sends medical records for review instead of deleting them, and audits every run.
/// </summary>
public sealed class PartitionOptions
{
    /// <summary>How many months ahead partitions are made (1–24, default 3). Rows for a later month go to the default one.</summary>
    public int MonthsAhead { get; set; } = 3;
}

/// <summary>Where the audit chain's anchors go (<see cref="Auditing.AuditAnchors"/>).</summary>
public sealed class AuditOptions
{
    /// <summary>
    /// The anchor file: one line per anchor, only ever appended to. Default <c>audit/anchors.log</c> in the shared folder of
    /// several nodes, or the data directory. Point it at storage the database's administrators cannot write (a write-once
    /// share, another machine), so a chain rewritten in the database no longer matches what was written here.
    /// </summary>
    public string? AnchorFile { get; set; }

    /// <summary>How often the chain's end is anchored, at most (default an hour; at least a minute).</summary>
    public TimeSpan AnchorInterval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>
    /// Where a purge of old months of the audit trail writes their export before removing them (default
    /// <c>audit/archive</c> beside the anchor file's default). Keep it, and copy it off the server, for as long as an auditor
    /// may ask for those months.
    /// </summary>
    public string? ArchiveDirectory { get; set; }

    /// <summary>
    /// A second anchor file, on another machine (a UNC path such as <c>\\audit-nas\hc360\anchors.log</c>, ideally a share
    /// the server may only add files to): every anchor is copied there as it is written (<see cref="Auditing.AuditAnchorMirror"/>),
    /// and System health warns while it cannot be. Empty (the default): no copy on another machine, unless
    /// <see cref="AnchorsToSyslog"/>.
    /// </summary>
    public string? AnchorMirrorFile { get; set; }

    /// <summary>
    /// Send every anchor to the syslog collector too (<see cref="PlatformOptions.Syslog"/>, which must be on), as a message
    /// of its own (facility "log audit", MSGID <c>AUDIT_ANCHOR</c>). System health warns while it cannot be delivered.
    /// </summary>
    public bool AnchorsToSyslog { get; set; }

    /// <summary>Whether anchors are copied anywhere off this server.</summary>
    public bool IsMirrored => !string.IsNullOrWhiteSpace(AnchorMirrorFile) || AnchorsToSyslog;
}

/// <summary>
/// A syslog collector (a SIEM, or the hospital's rsyslog or syslog-ng server) that receives the server's log events and the
/// audit chain's anchors as they happen, in RFC 5424's format over TLS (RFC 5425, TCP port 6514), so that what the server
/// logged is kept on a machine its own administrators cannot change (CERT-In Directions of 28 April 2022, direction (iv)).
/// Every message is masked as the log file is (<see cref="Security.SensitiveText"/>): no phone, Aadhaar or ABHA number,
/// e-mail address or secret leaves the server in it.
/// </summary>
public sealed class SyslogOptions
{
    public const int DefaultPort = 6514;

    /// <summary>Send to the collector (default off).</summary>
    public bool Enabled { get; set; }

    /// <summary>The collector's DNS name, which its certificate must carry (an address only if the certificate names it).</summary>
    public string? Host { get; set; }

    public int Port { get; set; } = DefaultPort;

    /// <summary>
    /// The CA certificate (a .cer or .pem file) the collector's certificate must chain to, instead of the machine's trusted
    /// roots: the hospital's own CA, say. The collector's name is checked either way.
    /// </summary>
    public string? CaCertificatePath { get; set; }

    /// <summary>A PFX with this server's own certificate and key, for a collector that asks clients for one (mutual TLS).</summary>
    public string? ClientCertificatePath { get; set; }

    public string? ClientCertificatePassword { get; set; }

    /// <summary>The APP-NAME field (default <c>hc360</c>): printable ASCII, at most 48 characters.</summary>
    public string AppName { get; set; } = "hc360";

    /// <summary>
    /// The facility of the log events (RFC 5424 section 6.2.1; default 16, local0). Anchors always go as 13, log audit.
    /// </summary>
    public int Facility { get; set; } = 16;

    /// <summary>The least severe log events sent: Verbose, Debug, Information (the default), Warning, Error or Fatal.</summary>
    public string MinimumLevel { get; set; } = "Information";

    /// <summary>
    /// Messages waiting while the collector cannot be reached (default 10,000). Beyond that the newest are dropped, counted,
    /// and System health says so; the log file on this server still has them.
    /// </summary>
    public int QueueLimit { get; set; } = 10_000;

    /// <summary>Problems with these settings, each a sentence; none when it is off.</summary>
    public IReadOnlyList<string> Problems()
    {
        if (!Enabled)
        {
            return [];
        }

        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(Host))
        {
            problems.Add("HealthCare360:Syslog:Enabled is true but HealthCare360:Syslog:Host is empty: name the syslog collector.");
        }

        if (Port is < 1 or > 65535)
        {
            problems.Add($"HealthCare360:Syslog:Port is {Port}; it must be between 1 and 65535 (6514 for syslog over TLS).");
        }

        if (Facility is < 0 or > 23)
        {
            problems.Add($"HealthCare360:Syslog:Facility is {Facility}; it must be between 0 and 23 (RFC 5424).");
        }

        if (string.IsNullOrEmpty(AppName) || AppName.Length > 48 || AppName.Any(c => c is < '!' or > '~'))
        {
            problems.Add("HealthCare360:Syslog:AppName must be 1 to 48 printable ASCII characters without spaces (RFC 5424).");
        }

        if (!Enum.TryParse<Microsoft.Extensions.Logging.LogLevel>(MinimumLevel, true, out _)
            && !new[] { "Verbose", "Fatal" }.Contains(MinimumLevel, StringComparer.OrdinalIgnoreCase))
        {
            problems.Add($"HealthCare360:Syslog:MinimumLevel is '{MinimumLevel}'; it must be Verbose, Debug, Information, Warning, Error or Fatal.");
        }

        if (QueueLimit < 100)
        {
            problems.Add($"HealthCare360:Syslog:QueueLimit is {QueueLimit}; it must be at least 100.");
        }

        return problems;
    }
}

/// <summary>How the server reaches PostgreSQL, and which newer database it may start on.</summary>
public sealed class DatabaseOptions
{
    /// <summary>
    /// Let the server reach a PostgreSQL on another machine without checking who it is talking to (no <c>SSL Mode=VerifyFull</c>,
    /// nor <c>Require</c> with a pinned <c>Root Certificate</c>; <see cref="Persistence.DatabaseTls"/>). For a lab or a
    /// training server only: anyone on the network between them could then read or change what goes to the database. System
    /// health says so while it is on.
    /// </summary>
    public bool AllowUnverifiedRemoteConnection { get; set; }

    /// <summary>
    /// The next release's database changes this version may start beside, by name, as start-up names them when it stops on a
    /// database a newer version changed: going back one release without restoring the backup (docs/deployment/DEPLOYMENT.md,
    /// section 7, "Going back"). A release's changes take away nothing the release before uses (expand/contract), so that
    /// release runs on them and keeps what was entered since the upgrade. A change not named still stops start-up. Empty by
    /// default.
    /// </summary>
    public string[] AcceptNewerMigrations { get; set; } = [];
}

/// <summary>
/// The server clock's check against the national time servers (CERT-In Directions of 28 April 2022, direction (i): ICT
/// systems synchronise their clocks to the NTP servers of NIC or NPL, or servers traceable to them).
/// </summary>
public sealed class TimeSyncOptions
{
    /// <summary>NPL's and NIC's public NTP servers, asked when <see cref="Servers"/> lists none.</summary>
    public static readonly IReadOnlyList<string> NationalServers = ["time.nplindia.org", "samay1.nic.in", "samay2.nic.in"];

    /// <summary>Check the clock (default on).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>NTP servers asked in turn, the first that answers used: a hospital time server that follows NIC or NPL, say. Empty: <see cref="NationalServers"/>.</summary>
    public List<string> Servers { get; set; } = [];

    public IReadOnlyList<string> ServersToAsk => Servers.Count > 0 ? Servers : NationalServers;

    /// <summary>How far the server clock may be from theirs before System health warns (default 1 second).</summary>
    public TimeSpan MaxOffset { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>How often the clock is checked (default every 15 minutes).</summary>
    public TimeSpan CheckInterval { get; set; } = TimeSpan.FromMinutes(15);
}

public sealed class BackupOptions
{
    /// <summary>The nightly backup (<see cref="Schedule"/>).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Quartz cron expression (default 01:30 every day).</summary>
    public string Schedule { get; set; } = "0 30 1 * * ?";

    /// <summary>
    /// Back up the database before start-up applies migrations to it, and do not change the database when that backup
    /// fails. Independent of <see cref="Enabled"/>; turn it off only on development machines without pg_dump.
    /// </summary>
    public bool BeforeMigrations { get; set; } = true;

    public string? Directory { get; set; }

    /// <summary>
    /// Secondary copy target: a USB drive or NAS share (<see cref="SecondaryKind"/> <c>Disk</c>), or the folder the OneDrive
    /// client syncs on this server (<c>SyncedFolder</c>, <see cref="SyncedFolder"/>).
    /// </summary>
    public string? SecondaryDirectory { get; set; }

    /// <summary>
    /// What <see cref="SecondaryDirectory"/> is (SRS BKS-01): a disk or NAS share HC360 writes like any folder (default), or
    /// a folder the OneDrive client syncs, which HC360 writes only by moving finished files in from
    /// <see cref="SyncedFolderOptions.StagingDirectory"/> (<see cref="Jobs.BackupSecondary"/>), so the client never uploads a
    /// file half written.
    /// </summary>
    public BackupSecondaryKind SecondaryKind { get; set; } = BackupSecondaryKind.Disk;

    /// <summary>The synced folder's settings, read when <see cref="SecondaryKind"/> is <c>SyncedFolder</c>.</summary>
    public SyncedFolderOptions SyncedFolder { get; set; } = new();

    /// <summary>
    /// The secondary directory is an append-only or WORM share: HC360 may add files there but not delete or rename them,
    /// and the share's own retention removes each file a fixed number of days after it was written (DEPLOYMENT.md section
    /// 8): at least the daily backups' days and a generation (<see cref="Jobs.BackupRetention.AppendOnlyMinimumDays"/>).
    /// Backups there then keep their documents in weekly generations (docs/design/incremental-backup.md, section 5.6), and
    /// grandfather-father-son retention (<see cref="Retention"/>) does not apply there. HC360 also finds a share that
    /// refuses to rename or delete by itself, but not a WORM folder that allows deleting for a while after each write: set
    /// this for those.
    /// </summary>
    public bool SecondaryAppendOnly { get; set; }

    /// <summary>
    /// How many days a backup disk may stay in place, where two or more take turns at <see cref="SecondaryDirectory"/>,
    /// before System health asks for it to be swapped (default 7: a weekly swap). Each disk is known by the id it is given
    /// on its first copy (<see cref="Jobs.BackupDisk"/>). 0 never asks.
    /// </summary>
    public int DiskRotationDays { get; set; } = 7;

    /// <summary>
    /// Which backups are kept wherever HC360 removes them, on the server and on a second disk or NAS it may delete from,
    /// grandfather-father-son: every backup of the newest days that have one, then the last of each of the newest weeks and
    /// months (<see cref="Jobs.BackupRetention"/>). The documents a backup needs stay in its backup folder while any backup
    /// kept there lists them (<see cref="Jobs.BackupStore.Prune"/>). An append-only share (<see cref="SecondaryAppendOnly"/>)
    /// and the off-site bucket remove copies by age with their own rules.
    /// </summary>
    public BackupRetentionOptions Retention { get; set; } = new();

    /// <summary>
    /// The longest a backup is kept on the server and its second copy, in days, from <see cref="Retention"/>, which the
    /// privacy notice and the erasure answer count (<see cref="Jobs.BackupRetention.DaysAsync"/>). It replaced the setting of
    /// this name, which kept every backup 30 days and is no longer read.
    /// </summary>
    public int RetentionDays => Retention.LongestDays;

    /// <summary>
    /// How far back a restore to a point in time can go, in days, where the WAL is archived (Enable-HC360Replication.ps1
    /// -WalArchive): the encrypted base backups older than this go, all but the newest, and with them the archived WAL older
    /// than the oldest base backup kept, on the server and on the second disk or NAS. The nightly backups keep the long-term
    /// copies (<see cref="Retention"/>); the WAL is for undoing the recent past to the minute, and a year of it would fill
    /// the second disk. 30 by default.
    /// </summary>
    public int PointInTimeDays { get; set; } = 30;

    /// <summary>
    /// When the backups' nightly upkeep runs (Quartz cron, default 03:30 every day, after the nightly backup): it copies to
    /// the second disk or NAS the backups it missed while it was away (<see cref="Jobs.BackupUpkeep"/>), test-restores the
    /// newest backup when one is due (<see cref="TestRestore"/>), and reads back the copies on the second disk or NAS.
    /// </summary>
    public string UpkeepSchedule { get; set; } = "0 30 3 * * ?";

    /// <summary>
    /// How often each copy on the second disk or NAS is read back, in days: the backup's file against the SHA-256 it was
    /// verified with, and every copy of a document there against its own SHA-256, a share of them each night
    /// (<see cref="Jobs.BackupUpkeep"/>).
    /// </summary>
    public int CopyCheckDays { get; set; } = 7;

    /// <summary>The test restores of the newest backup into a scratch database (<see cref="Jobs.BackupRestoreTest"/>).</summary>
    public BackupTestRestoreOptions TestRestore { get; set; } = new();

    public string PgDumpPath { get; set; } = "pg_dump";

    /// <summary>pg_restore, used to verify each backup. By default the one next to pg_dump.</summary>
    public string? PgRestorePath { get; set; }
}

/// <summary>What the backups' secondary directory is (<see cref="BackupOptions.SecondaryKind"/>).</summary>
public enum BackupSecondaryKind
{
    /// <summary>A USB disk or a NAS share.</summary>
    Disk = 0,

    /// <summary>A folder the OneDrive client syncs on this server, and on the lab PC that witnesses the copy (SRS BKS-01).</summary>
    SyncedFolder,
}

/// <summary>
/// The backups' second copy in a folder the OneDrive client syncs (<see cref="BackupOptions.SecondaryKind"/>
/// <c>SyncedFolder</c>, SRS BKS-01 to BKS-07). Sync is not backup: OneDrive passes on a deletion, a file cut short or a file
/// ransomware encrypted as faithfully as a good one. So HC360 writes each file under a temporary name in
/// <see cref="StagingDirectory"/> and moves it in whole; rewrites nothing in the folder; keeps its lock out of it; writes a
/// manifest of every file of each backup (with the SHA-256 and the QuickXorHash OneDrive gives) and checks that the copy
/// reached OneDrive (<see cref="CloudPath"/>) and the lab PC (the lab agent's witness) before System health counts it.
/// The folder holds <c>db\</c> (the backups, their lists and manifests, <c>latest.json</c> and the sidecars) and
/// <c>files\</c> (the stored documents), so a lab PC with a small disk can sync <c>db\</c> alone.
/// </summary>
public sealed class SyncedFolderOptions
{
    public const string Section = PlatformOptions.SectionName + ":Backup:SyncedFolder";

    /// <summary>The fewest minutes between two refreshes of a sidecar in the folder (<see cref="SidecarRefreshMinutes"/>).</summary>
    public const int MinSidecarRefreshMinutes = 15;

    /// <summary>
    /// Where each file is written before it is moved into the synced folder: on the same volume as the folder, so the move is
    /// a rename, and outside the OneDrive folder. Default <c>backup-staging</c> in the data directory, which must then be on
    /// the folder's volume; the installer sets it otherwise.
    /// </summary>
    public string? StagingDirectory { get; set; }

    /// <summary>
    /// Which backups the synced folder keeps, grandfather-father-son (<see cref="Jobs.BackupRetention"/>): fewer than the
    /// server keeps (7 daily, 4 weekly and 3 monthly by default), as OneDrive's space and the lab PC's disk are smaller.
    /// </summary>
    public BackupRetentionOptions Retention { get; set; } = new() { Daily = 7, Weekly = 4, Monthly = 3 };

    /// <summary>
    /// How often, at most, the sidecars in the folder (the number series' high-water mark) are replaced when they changed:
    /// every 15 minutes by default, and not more often, so OneDrive does not upload a new version every minute. The mark
    /// read from the folder after a disaster is therefore up to this old, and start-up moves the series past it by a margin
    /// that covers it (<see cref="Numbering.NumberSeriesHighWater.MarginFor"/>). The erasure ledger's copy, which changes only
    /// with an erasure, is replaced at once (<see cref="Jobs.ErasureLedgerFiles.ReplaceMirror"/>).
    /// </summary>
    public int SidecarRefreshMinutes { get; set; } = MinSidecarRefreshMinutes;

    /// <summary>
    /// Where the synced folder is in the OneDrive, as Microsoft Graph names it (<c>HC360-Backups</c>, or
    /// <c>Backups/HC360</c>): with the document copy's app registration (<see cref="Files.OneDrive.DocumentCopyOptions"/>),
    /// HC360 then compares each backup's files with what OneDrive holds. Empty:
    /// no such check, and the lab witness alone shows the copy left the server.
    /// </summary>
    public string? CloudPath { get; set; }

    /// <summary>The OneDrive's drive ID (Graph's <c>b!…</c>); by default the document copy's (<see cref="Files.OneDrive.DocumentCopyOptions.DriveId"/>).</summary>
    public string? CloudDriveId { get; set; }

    /// <summary>How many hours after a backup OneDrive must hold all of its files before System health warns (default 12; <c>backup.cloud_unconfirmed</c>).</summary>
    public int CloudConfirmHours { get; set; } = 12;

    /// <summary>The most files asked of Microsoft Graph in one pass of the cloud check (default 2000): a first backup with every document takes several passes.</summary>
    public int CloudConfirmBatch { get; set; } = 2000;

    /// <summary>How many hours old the newest backup the lab PC verified may be before System health warns (default 36; <c>backup.lab_copy_stale</c>).</summary>
    public int LabCopyStaleHours { get; set; } = 36;

    /// <summary>
    /// How many days OneDrive keeps a deleted file in its recycle bins (93 for work or school accounts), which the privacy
    /// notice counts as part of how long a backup is kept (<see cref="Jobs.BackupRetention.DaysAsync"/>).
    /// </summary>
    public int CloudRecycleDays { get; set; } = 93;
}

/// <summary>
/// The test restores (<see cref="Jobs.BackupRestoreTest"/>): during the backups' nightly upkeep, when none has passed for
/// <see cref="EveryDays"/>, the newest backup is restored into a scratch database on the hospital's PostgreSQL, its key
/// tables' rows counted against those recorded when it was made, and the scratch database dropped.
/// </summary>
public sealed class BackupTestRestoreOptions
{
    /// <summary>Test-restore the backups (default on). Off, System health says so.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>How many days after one passes the next test restore is made (default 7: weekly). A failed one is made again the next night.</summary>
    public int EveryDays { get; set; } = 7;

    /// <summary>How many days without a test restore that passed before System health warns (default 14).</summary>
    public int WarnAfterDays { get; set; } = 14;

    /// <summary>
    /// Check that PostgreSQL's disk has room for the restored copy before restoring (default on): a disk that fills up
    /// stops the hospital's own database. Off only where the database is on another server, whose disk HC360 cannot see.
    /// </summary>
    public bool CheckRoom { get; set; } = true;
}

/// <summary>
/// How many backups grandfather-father-son retention keeps (<see cref="BackupOptions.Retention"/>). Each count is of days,
/// weeks or months that have a backup, not of days on the calendar, so backups that stop (a disk that failed, a server
/// switched off) are not all removed while nothing replaces them.
/// </summary>
public sealed class BackupRetentionOptions
{
    public const int MaxDaily = 3650;
    public const int MaxWeekly = 520;
    public const int MaxMonthly = 120;

    /// <summary>The most <see cref="LongestDays"/> can be: <see cref="MaxMonthly"/> months.</summary>
    public const int MaxLongestDays = ((MaxMonthly - 1) * 31) + 1;

    /// <summary>Every backup of the newest this many days that have one (at least 1).</summary>
    public int Daily { get; set; } = 14;

    /// <summary>The last backup of each of the newest this many weeks, Monday to Sunday (0: none past the daily ones).</summary>
    public int Weekly { get; set; } = 8;

    /// <summary>The last backup of each of the newest this many months (0: none past the weekly ones).</summary>
    public int Monthly { get; set; } = 12;

    /// <summary>The daily count in use: at least the newest day's backups, so a setting of 0 never removes them.</summary>
    public int DailyKept => Math.Clamp(Daily, 1, MaxDaily);

    public int WeeklyKept => Math.Clamp(Weekly, 0, MaxWeekly);

    public int MonthlyKept => Math.Clamp(Monthly, 0, MaxMonthly);

    /// <summary>
    /// The longest a backup is kept with nightly backups, in days: the newest day's goes once as many newer days have one
    /// (<see cref="DailyKept"/> days); the last of the oldest week kept, a Sunday, once the week after the newest has its
    /// first, a Monday (7 days a week, and the day between); the last of the oldest month kept once the month after the
    /// newest has its first (31 days a month, and the day between). A backup past it is removed even while the counts
    /// would keep it, the newest full backup aside, so this holds when backups stop too.
    /// </summary>
    public int LongestDays => Math.Max(DailyKept, Math.Max(WeeklyKept > 0 ? ((WeeklyKept - 1) * 7) + 1 : 0, MonthlyKept > 0 ? ((MonthlyKept - 1) * 31) + 1 : 0));
}

/// <summary>
/// Server-side PDFs (ADR-009): documents are laid out in HTML and printed to PDF by headless Microsoft Edge, which
/// every Windows 10/11 and Windows Server 2022 machine has. The browser starts with the first PDF and closes when idle.
/// </summary>
public sealed class PdfOptions
{
    /// <summary>
    /// msedge.exe or chrome.exe. By default Microsoft Edge from its standard install, then Google Chrome. Set this only
    /// when the browser is installed somewhere else.
    /// </summary>
    public string? BrowserPath { get; set; }

    /// <summary>PDFs made at the same time, each in a browser tab of its own (1–8).</summary>
    public int MaxConcurrent { get; set; } = 2;

    /// <summary>A PDF that takes longer is abandoned, and the browser restarted if it no longer answers.</summary>
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>Close the browser after this many minutes without a PDF. The next one starts it again (about a second).</summary>
    public int IdleMinutes { get; set; } = 10;

    /// <summary>Start a fresh browser after this many PDFs, which keeps memory in check and applies Edge updates.</summary>
    public int RecycleAfter { get; set; } = 500;
}

/// <summary>Resolved on-disk locations under the data root.</summary>
public sealed class DataDirectories
{
    public DataDirectories(PlatformOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Cluster = options.Cluster;
        Root = ResolveRoot(options.DataDirectory);
        Shared = Cluster.IsShared ? Path.GetFullPath(Environment.ExpandEnvironmentVariables(Cluster.SharedDirectory!)) : null;
        Config = Path.Combine(Root, "config");
        Keys = Path.Combine(Shared ?? Root, "keys");
        Certificates = Path.Combine(Root, "certs");
        Files = Path.Combine(Shared ?? Root, "files");
        Logs = Path.Combine(Root, "logs");
        Backups = string.IsNullOrWhiteSpace(options.Backup.Directory) ? Path.Combine(Root, "backups") : options.Backup.Directory;
        Temp = Path.Combine(Root, "temp");
        AuditAnchors = string.IsNullOrWhiteSpace(options.Audit.AnchorFile)
            ? Path.Combine(Shared ?? Root, "audit", "anchors.log")
            : Path.GetFullPath(Environment.ExpandEnvironmentVariables(options.Audit.AnchorFile));
        AuditArchive = string.IsNullOrWhiteSpace(options.Audit.ArchiveDirectory)
            ? Path.Combine(Shared ?? Root, "audit", "archive")
            : Path.GetFullPath(Environment.ExpandEnvironmentVariables(options.Audit.ArchiveDirectory));
    }

    public string Root { get; }

    /// <summary>
    /// The folder every node of several shares (<see cref="ClusterOptions.SharedDirectory"/>), which then holds
    /// <see cref="Keys"/> and <see cref="Files"/>; null on a single Server Node. Each node keeps its own settings, TLS
    /// certificates, logs, backups and temporary files under <see cref="Root"/>.
    /// </summary>
    public string? Shared { get; }

    public bool IsShared => Shared is not null;

    public ClusterOptions Cluster { get; }

    /// <summary>The site's settings (<c>hc360.settings.json</c>) and what the elevated checks record for the server.</summary>
    public string Config { get; }

    public string Keys { get; }
    public string Certificates { get; }
    public string Files { get; }
    public string Logs { get; }
    public string Backups { get; }
    public string Temp { get; }

    /// <summary>The audit chain's anchor file (<see cref="AuditOptions.AnchorFile"/>).</summary>
    public string AuditAnchors { get; }

    /// <summary>Where a purge of the audit trail writes the export of what it removes (<see cref="AuditOptions.ArchiveDirectory"/>).</summary>
    public string AuditArchive { get; }

    public void EnsureCreated()
    {
        foreach (var dir in new[] { Root, Config, Keys, Certificates, Files, Logs, Backups, Temp })
        {
            Directory.CreateDirectory(dir);
        }
    }

    public static string ResolveRoot(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return Path.GetFullPath(Environment.ExpandEnvironmentVariables(configured));
        }

        return OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "HyFib", "HealthCare360")
            : Path.Combine(AppContext.BaseDirectory, "hc360-data");
    }
}
