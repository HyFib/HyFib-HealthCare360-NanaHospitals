using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.Platform.Features;
using HyFib.HealthCare360.Platform.Files;
using HyFib.HealthCare360.Platform.Files.OneDrive;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Http;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Integrations;
using HyFib.HealthCare360.Platform.Jobs;
using HyFib.HealthCare360.Platform.Localization;
using HyFib.HealthCare360.Platform.Logging;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Modules;
using HyFib.HealthCare360.Platform.Networking;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Realtime;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.Platform.Updates;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Quartz;

namespace HyFib.HealthCare360.Platform;

/// <summary>Composition of the platform: called once by the Server host.</summary>
public static class PlatformServiceCollectionExtensions
{
    /// <summary>
    /// Registers persistence, security, auditing, messaging, networking and every module. The connection string
    /// <c>ConnectionStrings:Hospital</c> is required; <paramref name="migrationsAssembly"/> holds EF migrations.
    /// </summary>
    public static ModuleCatalog AddHospitalPlatform(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment,
        IEnumerable<IModule> modules,
        string migrationsAssembly,
        LanCertificateManager? certificates = null)
    {
        var options = configuration.GetSection(PlatformOptions.SectionName).Get<PlatformOptions>() ?? new PlatformOptions();
        services.AddOptions<PlatformOptions>().Bind(configuration.GetSection(PlatformOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<PlatformOptions>, PlatformOptionsValidator>();

        // Checked now as well as when the host starts: the database is migrated before then (SRS SEC-02).
        if (!environment.IsDevelopment() && PlatformOptionsValidator.Problems(options) is { Count: > 0 } problems)
        {
            throw new InvalidOperationException("HC360 cannot start: " + string.Join(" ", problems));
        }

        var directories = new DataDirectories(options);
        directories.EnsureCreated();
        if (FieldMasterKey.SharedFolderProblem(directories) is { } sharedKeys)
        {
            throw new InvalidOperationException("HC360 cannot start: " + sharedKeys);
        }

        services.AddSingleton(directories);
        services.TryAddSingleton(TimeProvider.System);
        services.AddHttpContextAccessor();
        services.AddMemoryCache();
        // Patient-facing answers in the patient's language (PP-06, RequestLanguageMiddleware); staff answers unchanged.
        services.AddProblemDetails(problems => problems.CustomizeProblemDetails = ProblemLocalization.Localize);
        services.AddExceptionHandler<GlobalExceptionHandler>();

        // In the shared folder, protected with the cluster's certificate, when several nodes share the keys (SCAL-01).
        var dataProtection = services.AddDataProtection()
            .PersistKeysToFileSystem(new DirectoryInfo(HospitalDataProtection.KeyRingDirectory(directories)));
        HospitalDataProtection.Configure(dataProtection, directories);

        if (certificates is not null)
        {
            services.AddSingleton(certificates);
        }

        // ---------------- persistence
        var connectionString = configuration.GetConnectionString("Hospital")
            ?? throw new InvalidOperationException("Connection string 'Hospital' is not configured.");

        // A PostgreSQL on another machine only over TLS that checks its certificate, unless a lab says otherwise.
        if (DatabaseTls.Problems(configuration, options.Database) is { Count: > 0 } unencrypted)
        {
            throw new InvalidOperationException("HC360 cannot start: " + string.Join(" ", unencrypted));
        }

        services.AddScoped<IHealthWarningSource, DatabaseTlsWarnings>();
        services.AddScoped<IHealthWarningSource, DatabaseChecksumWarnings>();

        // The password is supplied as each connection opens, so Administration can change it while the server runs.
        var credentials = new DatabaseCredentials(connectionString);
        services.AddSingleton(credentials);
        var (hospitalConnection, supplyPassword) = credentials.For(connectionString);
        services.AddScoped<DomainEventDispatcher>();
        services.AddScoped<UnitOfWorkInterceptor>();
        // Strict replication's standby mode (SRS DED-20): every server reads whether the standby confirms saves, and refuses
        // saves of patient data at once while none does.
        services.AddSingleton<StandbyMode>();
        services.AddSingleton<StandbyModeInterceptor>();
        services.AddHostedService<StandbyModeMonitor>();
        services.AddScoped<IHealthWarningSource, StandbyModeWarnings>();
        services.AddDbContextFactory<HospitalDbContext>((sp, db) =>
        {
            db.UseNpgsql(hospitalConnection, npgsql =>
                {
                    npgsql.MigrationsAssembly(migrationsAssembly);
                    npgsql.MigrationsHistoryTable(MigrationBaseline.HistoryTable, MigrationBaseline.HistorySchema);
                    npgsql.CommandTimeout(60);
                    npgsql.ConfigureDataSource(supplyPassword);
                })
                .UseSnakeCaseNamingConvention()
                .AddInterceptors(sp.GetRequiredService<StandbyModeInterceptor>(), sp.GetRequiredService<UnitOfWorkInterceptor>());
            if (environment.IsDevelopment())
            {
                db.EnableDetailedErrors();
            }
        }, ServiceLifetime.Scoped);
        services.AddScoped(sp => sp.GetRequiredService<IDbContextFactory<HospitalDbContext>>().CreateDbContext());

        // The account that owns the schema, where it is not the one the server works as: migrations and the jobs that add
        // partitions sign in as it, every request as the working account (DatabaseOwner).
        DbContextOptions<HospitalDbContext>? ownerOptions = null;
        if (configuration.GetConnectionString(DatabaseOwner.ConnectionName) is { Length: > 0 } ownerString)
        {
            var (ownerConnection, supplyOwnerPassword) = credentials.For(ownerString);
            ownerOptions = new DbContextOptionsBuilder<HospitalDbContext>()
                .UseNpgsql(ownerConnection, npgsql =>
                {
                    npgsql.MigrationsAssembly(migrationsAssembly);
                    npgsql.MigrationsHistoryTable(MigrationBaseline.HistoryTable, MigrationBaseline.HistorySchema);
                    npgsql.CommandTimeout(60);
                    npgsql.ConfigureDataSource(supplyOwnerPassword);
                })
                .UseSnakeCaseNamingConvention()
                .Options;
        }

        services.AddSingleton(sp => new DatabaseOwner(ownerOptions, sp.GetRequiredService<ModuleCatalog>()));
        services.TryAddSingleton(new SettingsFileProtection(ProtectedSettings.ForThisMachine()));
        services.AddSingleton<IDatabaseRolePassword, PostgresRolePassword>();
        services.AddScoped<DatabasePasswordService>();
        services.AddSingleton<DatabaseInitializer>();

        // ---------------- security
        services.AddScoped<ICurrentUser, HttpCurrentUser>();
        services.AddSingleton<SigningKeyStore>();
        services.AddSingleton<TokenService>();
        services.AddSingleton<PasswordPolicy>();
        services.AddSingleton<PasswordHashing>();
        services.AddSingleton<FieldProtector>();
        services.AddSingleton<IFieldProtector>(sp => sp.GetRequiredService<FieldProtector>());
        services.AddSingleton<IFieldKeyEscrow>(sp => sp.GetRequiredService<FieldProtector>());
        services.AddSingleton<IFieldKeyRing>(sp => sp.GetRequiredService<FieldProtector>());
        services.AddScoped<AadhaarOpening>();
        services.AddScoped<IDocumentStoreLock, PostgresDocumentStoreLock>();
        services.AddSingleton<FieldKeyMoveSignal>();
        services.AddScoped<FieldKeyMover>();
        services.AddScoped<KeyRotationService>();
        // Several servers on one database (SCAL-01): what one of them changes expires the others' caches at once.
        services.AddSingleton<ClusterSignals>();
        services.AddSingleton<IClusterSignals>(sp => sp.GetRequiredService<ClusterSignals>());
        services.AddHostedService(sp => sp.GetRequiredService<ClusterSignals>());
        services.AddSingleton<PermissionService>();
        services.AddSingleton<IPermissionService>(sp => sp.GetRequiredService<PermissionService>());
        services.AddSingleton<IClusterCache>(sp => sp.GetRequiredService<PermissionService>());
        services.AddSingleton<SettingChangeTokens>();
        services.AddSingleton<IClusterCache>(sp => sp.GetRequiredService<SettingChangeTokens>());
        services.AddSingleton<SessionValidator>();
        services.AddSingleton<ISessionValidator>(sp => sp.GetRequiredService<SessionValidator>());
        services.AddSingleton<IClusterCache>(sp => sp.GetRequiredService<SessionValidator>());
        services.AddScoped<AuthService>();
        services.AddScoped<IWitnessConfirmations, WitnessConfirmations>();
        services.AddScoped<WebAuthnUnlockService>();
        services.AddScoped<LoadTestAccounts>();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(jwt =>
        {
            jwt.MapInboundClaims = false;
            jwt.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = options.Security.Issuer,
                ValidAudience = options.Security.Audience,
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256],
                NameClaimType = HcClaims.UserName,
                RoleClaimType = HcClaims.Role,
                ClockSkew = TimeSpan.FromSeconds(30),
            };
            jwt.Events = new JwtBearerEvents
            {
                // SignalR sends the token in the query string for WebSocket connections.
                OnMessageReceived = context =>
                {
                    var token = context.Request.Query["access_token"];
                    if (!string.IsNullOrEmpty(token) && context.HttpContext.Request.Path.StartsWithSegments("/hubs"))
                    {
                        context.Token = token;
                    }

                    return Task.CompletedTask;
                },
                // Ended sessions (sign-out, theft detection, admin action, the session limit) stop working immediately,
                // and a locked one can only be unlocked. The executive dashboard's tokens work on its address alone, and
                // no other token works there: one taken from the staff app reaches nothing from the internet, and one
                // signed in from the internet reaches nothing else.
                OnTokenValidated = async context =>
                {
                    var executiveToken = context.Principal?.FindFirst(HcClaims.Client)?.Value == AuthService.ExecutiveClient;
                    if (executiveToken != (Listeners.Of(context.HttpContext) == Listener.Executive))
                    {
                        context.Fail(executiveToken ? "This token is for the executive dashboard only." : "This token is not for the executive dashboard.");
                        return;
                    }

                    var validator = context.HttpContext.RequestServices.GetRequiredService<ISessionValidator>();
                    var state = Guid.TryParse(context.Principal?.FindFirst(HcClaims.Session)?.Value, out var sessionId)
                        ? await validator.GetStateAsync(sessionId, context.HttpContext.RequestAborted)
                        : SessionState.Ended;
                    if (state == SessionState.Ended)
                    {
                        context.Fail("Session is no longer active.");
                    }
                    else if (state == SessionState.Locked && !SessionLock.Allows(context.HttpContext.Request))
                    {
                        SessionLock.MarkRefused(context.HttpContext);
                        context.Fail("The screen is locked.");
                    }
                },
                OnChallenge = async context =>
                {
                    if (await SessionLock.TryRefuseAsync(context.HttpContext))
                    {
                        context.HandleResponse();
                    }
                },
            };
        });
        // The current key, and the previous one for a few minutes after a rotation (SRS SEC-07). The token's key id lets a
        // node of several notice at once that another node rotated the key (SCAL-01).
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<SigningKeyStore>((jwt, keys) => jwt.TokenValidationParameters.IssuerSigningKeyResolver = (_, _, keyId, _) => keys.ValidationKeys(keyId));

        // Deny by default: a request whose endpoint states no authorization of its own requires a signed-in user. Every
        // endpoint states it (checked by EndpointAuthorizationTests), so this only guards against one that forgets. From
        // .NET 11 SignalR applies it to a hub method too, so a method a guest may call states a policy of its own, which
        // lets through hub calls and nothing else (AllowAnonymousHubCallAttribute, HubMethodAuthorizationTests).
        services.AddAuthorization(authorization =>
        {
            authorization.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
            authorization.AddPolicy(AllowAnonymousHubCallAttribute.PolicyName, AllowAnonymousHubCallAttribute.CallPolicy);
        });
        services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        services.AddSingleton<PermissionGate>();
        services.AddSingleton<IAuthorizationHandler, PermissionAuthorizationHandler>();
        services.AddSingleton<IAdministrationDesktops, AdministrationDesktops>();
        DesktopRequiredResultHandler.Register(services);

        services.AddHospitalRateLimiter();

        // The portal's proof of work (SRS SEC-06), shared by every node of several.
        services.AddAntiAutomation(directories);

        // ---------------- cross-cutting services
        services.AddScoped<IAuditLogger, AuditLogger>();
        services.AddScoped<AuditChainService>();
        services.AddSingleton<AuditSealKey>();
        services.AddSingleton<AuditAnchors>();
        services.AddSingleton<AuditRestores>();

        // Off the server (CERT-In, SRS SEC-09): log events to the syslog collector, and each anchor to a second anchor file
        // on another machine or to the collector, on every node; System health says when either fails.
        services.AddSingleton(sp => new SyslogClient(options.Syslog, sp.GetRequiredService<TimeProvider>()));
        services.AddScoped<IHealthWarningSource, SyslogHealthWarnings>();
        services.AddSingleton<AuditAnchorMirror>();
        services.AddHostedService<AuditAnchorMirrorService>();
        services.AddScoped<IHealthWarningSource, AuditAnchorMirrorWarnings>();

        // A rotated data key that no backup carried away: what it encrypts would be lost with this server's disk.
        services.AddScoped<IHealthWarningSource, BackupKeyWarnings>();

        // How long the audit trail is kept, and the purge of the months it no longer keeps: two super administrators.
        services.AddScoped<AuditRetentionService>();
        services.AddScoped<IApprovalAction, AuditRetentionApproval>();
        services.AddScoped<IApprovalAction, AuditPurgeApproval>();

        services.AddServerClock();
        services.AddScoped<INumberSeries, NumberSeriesService>();

        // Every series' high-water mark, kept outside the database: start-up moves the series past it after a restore.
        services.AddNumberSeriesHighWaterMark();
        services.AddScoped<IOutbox, Outbox>();
        services.AddScoped<OutboxSendOnce>();
        services.AddScoped<INotificationService, NotificationService>();
        services.AddScoped<ApprovalService>();
        services.AddScoped<IApprovals>(sp => sp.GetRequiredService<ApprovalService>());
        services.AddScoped<RecordHistoryService>();
        services.AddScoped<AuditEntityIndex>();
        services.AddScoped<NotificationTemplateRenderer>();
        services.AddScoped<WhatsAppConsent>();
        services.AddSingleton<IRealtimePublisher, SignalRRealtimePublisher>();
        services.AddScoped<RealtimeTopicAuthorizer>();

        // Staff always join their own facility's topic on connect; re-subscribing is allowed for that facility only.
        services.AddRealtimeTopic(new RealtimeTopicPolicy("facility", RealtimeTopicScope.Facility, []));
        services.AddScoped<IFileStore, EncryptedFileStore>();
        services.AddScoped<DocumentTemplates>();
        services.AddScoped<IDocumentTemplates>(sp => sp.GetRequiredService<DocumentTemplates>());
        services.AddScoped<IPrintTemplates>(sp => sp.GetRequiredService<DocumentTemplates>());
        services.AddScoped<PrintTemplates>();
        services.AddScoped<DocumentAssets>();
        services.AddScoped<DocumentPrinter>();
        services.AddScoped<ISettingsService, SettingsService>();

        // A change that loosens a control, or changes where money, patients' data or alerts go, waits for a second administrator.
        services.AddScoped<SettingChanges>();
        services.AddScoped<IApprovalAction, SettingChangeApproval>();
        services.AddScoped<IFeatureFlags, FeatureFlags>();
        services.AddScoped<FeatureSwitches>();
        services.AddScoped<IIntegrationLogger, IntegrationLogger>();
        services.AddScoped<IntegrationTrace>();

        // Cash limit (Income-tax Act s.269ST) over every counter that takes cash: each registers its ICashReceiptSource.
        services.AddScoped<CashLimit>();
        services.AddTransient<CorrelationIdForwardingHandler>();
        services.AddScoped<SystemHealthService>();
        services.AddScoped<SimulatorRecordSweep>();
        services.AddScoped<AlertDrills>();
        services.AddScoped<AlertIncidents>();
        services.AddScoped<ServerRemoval>();

        // Who gives access, alone or with a second person: the decision, its approval actions, and whether the hospital has had two.
        services.AddSingleton<GrantLatch>();
        services.AddScoped<GrantApprovals>();
        services.AddScoped<IApprovalAction, UserGrantApproval>();
        services.AddScoped<IApprovalAction, RoleGrantApproval>();

        // Nobody takes over a colleague's account alone: a password reset goes to the user; a two-step verification reset,
        // another user's contact details, an account linked to a practitioner, a linked practitioner's registration and
        // signature, and another administration desktop wait for a second administrator.
        services.AddScoped<AccountApprovals>();
        services.AddScoped<IApprovalAction, PasswordResetApproval>();
        services.AddScoped<IApprovalAction, MfaResetApproval>();
        services.AddScoped<IApprovalAction, ContactChangeApproval>();
        services.AddScoped<IApprovalAction, PractitionerLinkApproval>();
        services.AddScoped<PractitionerIdentityApprovals>();

        // HPR verification: the simulator until the hospital is connected to ABDM's HPR service (every check names its source).
        services.TryAddSingleton<IHprRegistry, SimulatedHprRegistry>();
        services.AddScoped<PractitionerHprChecks>();
        services.AddScoped<IApprovalAction, PractitionerIdentityApproval>();
        services.AddScoped<PractitionerFeeApprovals>();
        services.AddScoped<IApprovalAction, PractitionerFeeApproval>();
        services.AddScoped<DeviceEnrollmentApprovals>();
        services.AddScoped<IApprovalAction, DeviceEnrollmentApproval>();

        // A service's price changes only when two people agree.
        services.AddScoped<ServicePrices>();
        services.AddScoped<ServiceChargeSources>();

        // Services a department charges by itself (a new dialyzer at its first use) are not ordered in the EMR.
        services.AddScoped<ChargeOnlyServices>();

        // A doctor with work ahead (appointments, admissions, surgeries) is taken out of use only once it is named.
        services.AddScoped<PractitionerWorkSources>();
        services.AddScoped<IApprovalAction, ServicePriceApproval>();
        services.AddHttpClient(AlertHeartbeat.HttpClientName, client => client.DefaultRequestHeaders.UserAgent.ParseAdd("HyFib-HC360-Heartbeat"))
            .ConfigurePrimaryHttpMessageHandler(OutboundHttp.CreateHandler);

        // With several servers, each one's own part of System health, for the API node that answers (SCAL-01).
        services.AddSingleton<ServerNodeBoard>();

        // When each background job last finished a pass: a job that stops is a System health warning (JobHeartbeats).
        services.AddSingleton<JobHeartbeats>();
        services.AddHostedService<ServerNodeSharing>();

        // Every server watches its own network links (DED-06), whatever its role, and alerts under its own name.
        services.AddHostedService<WifiMonitor>();
        services.AddSingleton<IClusterStore, ClusterStore>();
        services.AddScoped<PartitionMaintenance>();
        services.AddMonthlyPartitions(PartitionedTables.Audit);
        services.AddMonthlyPartitions(PartitionedTables.NotificationLogs);
        services.AddMonthlyPartitions(PartitionedTables.IntegrationLogs);
        services.AddScoped<BackupService>();
        services.AddScoped<IPreMigrationBackup>(sp => sp.GetRequiredService<BackupService>());
        services.AddScoped<BackupUpkeep>();
        services.AddScoped<BackupCloudCheck>();
        services.AddScoped<BackupRestoreTest>();
        services.AddSingleton<RecoveryKeyStore>();
        services.AddScoped<RecoveryKeyService>();
        services.AddScoped<IRecoveryKeyCustodyWarnings, RecoveryKeyCustodyWarnings>();
        services.AddReplication();

        // Copies outside the building (DED-16): each verified backup uploaded to an S3-compatible bucket, over https only.
        services.AddScoped<BackupOffsiteUploader>();
        services.AddHttpClient(BackupOffsite.HttpClientName, client =>
            {
                client.Timeout = BackupOffsite.RequestTimeout;
                client.DefaultRequestHeaders.UserAgent.ParseAdd("HyFib-HC360-Backup");
            })
            .ConfigurePrimaryHttpMessageHandler(OutboundHttp.CreateHandler);
        // Every stored document copied to a OneDrive folder before its row commits (gap review D2), over https only.
        services.AddSingleton<IDocumentCopyCertificate, StoreDocumentCopyCertificate>();
        services.AddSingleton<GraphTokens>();
        // A hospital without Microsoft 365: a personal account's OneDrive, which an administrator signs in to once in HC360.
        services.AddSingleton<IPersonalOneDriveStore, PersonalOneDriveStore>();
        services.AddSingleton<PersonalOneDriveTokens>();
        services.AddSingleton<PersonalOneDriveConnection>();
        services.AddSingleton<IGraphTokens>(provider => provider.GetRequiredService<IOptions<PlatformOptions>>().Value.DocumentCopy.IsPersonal
            ? provider.GetRequiredService<PersonalOneDriveTokens>()
            : provider.GetRequiredService<GraphTokens>());
        services.AddSingleton<OneDriveFolder>();
        services.AddSingleton<DocumentCopySignal>();
        services.AddSingleton<DocumentCopyHealth>();
        services.AddScoped<IHealthWarningSource, DocumentCopyWarnings>();
        services.AddSingleton<DocumentCopier>();
        services.AddSingleton<DocumentMirror>();
        services.AddHostedService<DocumentCopyJob>();
        services.AddHttpClient(OneDriveFolder.HttpClientName, client =>
            {
                client.Timeout = OneDriveFolder.RequestTimeout;
                client.DefaultRequestHeaders.UserAgent.ParseAdd("HyFib-HC360-Documents");
            })
            .ConfigurePrimaryHttpMessageHandler(OutboundHttp.CreateHandler);
        services.TryAddSingleton<IPostgresTools, PostgresTools>();
        services.TryAddSingleton<IScratchDatabase, PostgresTools>();
        services.AddSingleton<WifiLinkState>();
        services.AddSingleton<ServedAddresses>();

        // The executive dashboard's address takes only requests that passed Cloudflare Access, when the site uses it: the
        // token Access signs is checked against the team's keys, read over https.
        services.AddSingleton<CloudflareAccess>();
        services.AddScoped<IHealthWarningSource, ExecutiveDashboardWarnings>();
        services.AddHttpClient(CloudflareAccess.HttpClientName, client =>
            {
                client.Timeout = CloudflareAccess.RequestTimeout;
                client.MaxResponseContentBufferSize = CloudflareAccess.MaxKeySetBytes;
                client.DefaultRequestHeaders.UserAgent.ParseAdd("HyFib-HC360-Access");
            })
            .ConfigurePrimaryHttpMessageHandler(OutboundHttp.CreateHandler);

        // HC360 Desktop's self-update (SRS DED-18): packages are checked against the release keys built in.
        services.TryAddSingleton(ReleaseTrust.BuiltIn);
        services.AddSingleton<DesktopPackageStore>();

        // Fallbacks replaced by the Billing, Patients, Clinical, Inpatient, HR and Quality modules / Integrations project when present.
        services.TryAddScoped<IChargePoster, NullChargePoster>();
        services.TryAddScoped<ICounterTerminal, NullCounterTerminal>();
        services.TryAddScoped<IRoomClassDirectory, NullRoomClassDirectory>();
        services.TryAddScoped<IAdmissionDirectory, NullAdmissionDirectory>();
        services.TryAddScoped<IStayDetailsSource, NullStayDetailsSource>();
        services.TryAddScoped<IStayOperationsSource, NullStayOperationsSource>();
        services.TryAddScoped<ICounterCreditSource, NullCounterCreditSource>();
        services.TryAddScoped<IStayCoverSource, NullStayCoverSource>();
        services.TryAddScoped<IIncidentRegister, NullIncidentRegister>();
        services.TryAddScoped<ISurgeryAndTransfusionFacts, NullSurgeryAndTransfusionFacts>();
        services.TryAddScoped<IBillingStatusProvider, NullBillingStatusProvider>();
        services.TryAddScoped<IReturnRefunds, NullReturnRefunds>();
        services.TryAddScoped<IDeathCertificateStatusSource, NullDeathCertificateStatusSource>();
        services.TryAddScoped<IPayerDirectory, NullPayerDirectory>();
        services.TryAddScoped<IPortalAccountResolver, NullPortalAccountResolver>();
        services.TryAddScoped<IVerifiedCodingSource, NullVerifiedCodingSource>();
        services.TryAddScoped<IProcedureCatalogue, NullProcedureCatalogue>();
        services.TryAddScoped<IDiagnosisCatalogue, NullDiagnosisCatalogue>();
        services.TryAddScoped<IPatientLanguageSource, NullPatientLanguageSource>();
        services.TryAddScoped<IRegistrationStanding, NullRegistrationStanding>();
        services.TryAddScoped<IDoctorDutySource, NullDoctorDutySource>();
        services.TryAddScoped<IDoctorDutyListener, NullDoctorDutyListener>();

        services.AddSignalR(hub =>
        {
            hub.EnableDetailedErrors = environment.IsDevelopment();
            hub.KeepAliveInterval = TimeSpan.FromSeconds(15);
            hub.ClientTimeoutInterval = TimeSpan.FromSeconds(45);
        });

        var health = services.AddHealthChecks().AddDbContextCheck<HospitalDbContext>("database", tags: ["ready"]);
        if (directories.IsShared)
        {
            health.AddCheck("shared-folder", new SharedFolderCheck(directories), tags: ["ready"]);
        }

        // ---------------- modules (their registrations may replace the fallbacks above)
        var catalog = services.AddHospitalModules(configuration, modules);

        // Channel providers default to "unconfigured" (never silently succeed) until Integrations registers real ones.
        services.TryAddSingleton<UnconfiguredChannelSender>();
        services.TryAddScoped<ISmsSender>(sp => sp.GetRequiredService<UnconfiguredChannelSender>());
        services.TryAddScoped<IWhatsAppSender>(sp => sp.GetRequiredService<UnconfiguredChannelSender>());
        services.TryAddScoped<IEmailSender>(sp => sp.GetRequiredService<UnconfiguredChannelSender>());
        services.TryAddSingleton<IPdfRenderer, UnavailablePdfRenderer>();
        services.TryAddScoped<IIntegrationHealthSource, NoIntegrationHealthSource>();
        services.TryAddScoped<IAadhaarAuthenticator, UnconfiguredAadhaarAuthenticator>();
        services.TryAddScoped<IPatientRecordAccess, NoPatientRecordAccess>();

        // ---------------- background work
        if (options.RunsJobs)
        {
            services.AddSingleton<OutboxDispatcher>();
            services.AddHostedService(sp => sp.GetRequiredService<OutboxDispatcher>());
            services.AddHostedService<AuditSealer>();
            services.AddHostedService<AuditChainCheckJob>();
            services.AddHostedService<SimulatorSweepJob>();
            services.AddSingleton<SystemHealthAlerts>();
            services.AddHostedService(sp => sp.GetRequiredService<SystemHealthAlerts>());
            services.AddSingleton<AlertHeartbeat>();
            services.AddHostedService(sp => sp.GetRequiredService<AlertHeartbeat>());
            services.AddScoped<IHealthWarningSource, AlertHeartbeatWarnings>();
            services.AddHostedService<IdempotencyCleanupService>();
            services.AddHostedService<PartitionMaintenanceJob>();
            services.AddHostedService<AuditEntityIndexJob>();
            services.AddHostedService<ClusterStoreCleanup>();
            services.AddHostedService<FieldKeyMoverService>();

            services.AddQuartz(quartz =>
            {
                // Each due time runs once for the hospital, whichever server holds the job lease (SCAL-05).
                quartz.AddTriggerListener<JobSlotClaim>([GroupMatcher<TriggerKey>.AnyGroup()]);
                if (options.Backup.Enabled)
                {
                    quartz.ScheduleJob<BackupJob>(trigger => trigger
                        .WithIdentity("nightly-backup")
                        .WithCronSchedule(options.Backup.Schedule, cron => cron.InTimeZone(ResolveTimeZone(options.TimeZone))));
                    // A missed nightly backup: taken in the next backup window, or at once, gently, once the newest is stale.
                    quartz.ScheduleJob<BackupCatchUpJob>(trigger => trigger
                        .WithIdentity("backup-catch-up")
                        .WithCronSchedule(BackupCatchUpJob.Schedule, cron => cron.InTimeZone(TimeZoneInfo.Utc)));

                    // After the nightly backup: the copies the second disk missed, retention on a night without a backup, the
                    // test restore when one is due, and the copies on the second disk read back.
                    quartz.ScheduleJob<BackupUpkeepJob>(trigger => trigger
                        .WithIdentity("backup-upkeep")
                        .WithCronSchedule(options.Backup.UpkeepSchedule, cron => cron.InTimeZone(ResolveTimeZone(options.TimeZone))));

                    // A second copy in a synced folder: whether OneDrive holds the newest backup, asked of Microsoft Graph (SRS BKS-02).
                    if (BackupCloudCheck.IsConfigured(options))
                    {
                        quartz.ScheduleJob<BackupCloudCheckJob>(trigger => trigger
                            .WithIdentity("backup-cloud-check")
                            .WithCronSchedule(BackupCloudCheckJob.Schedule, cron => cron.InTimeZone(TimeZoneInfo.Utc)));
                    }
                }

                // Every quarter of an hour, whether nightly backups are on or not: a backup taken by hand goes off site too.
                // It does nothing until the off-site copy is switched on (backup.offsite).
                quartz.ScheduleJob<BackupOffsiteJob>(trigger => trigger
                    .WithIdentity("backup-offsite")
                    .WithCronSchedule(BackupOffsiteJob.Schedule, cron => cron.InTimeZone(TimeZoneInfo.Utc)));
                quartz.ScheduleReplicationJobs(options);
            });
            services.AddQuartzHostedService(q => q.WaitForJobsToComplete = true);
        }

        if (options.ServesApi)
        {
            services.AddHostedService<MdnsAdvertiser>();
        }

        return catalog;
    }

    /// <summary>
    /// Defensive response headers (CSP, framing, MIME sniffing). Call before static files, so the app shells
    /// (<c>/</c>, <c>/portal/</c>) and their assets carry them as well as the API.
    /// </summary>
    public static WebApplication UseHospitalSecurityHeaders(this WebApplication app)
    {
        app.UseMiddleware<SecurityHeadersMiddleware>();
        return app;
    }

    /// <summary>
    /// HTTP pipeline for the platform (call after <see cref="UseHospitalSecurityHeaders"/> and after
    /// UseRouting-sensitive middleware such as static files).
    /// </summary>
    public static WebApplication UseHospitalPlatform(this WebApplication app)
    {
        // Which of the server's addresses each request arrived on, so the link monitor knows the cable the workstations use
        // on a server with two network cards (DED-06).
        app.UseMiddleware<ServedAddressesMiddleware>();
        // The correlation id first, so the exception handler's log entries carry it (OBS-04).
        app.UseCorrelationId();
        app.UseExceptionHandler();
        app.UseRouting();
        app.UseAuthentication();
        // After authentication, so a patient's answers follow their preferred language; ahead of everything that may
        // answer with Problem Details.
        app.UseMiddleware<RequestLanguageMiddleware>();
        // After authentication, so the per-user buckets (the global limit, AI) key on the signed-in user rather than on the
        // address; sign-in, OTP and public endpoints stay per address.
        app.UseRateLimiter();
        app.UseAuthorization();
        // After authorization (a caller who may not use an endpoint still gets 401/403) and before the idempotency store
        // (nothing is kept for a write refused because its feature is switched off).
        app.UseMiddleware<FeatureGateMiddleware>();
        app.UseMiddleware<IdempotencyMiddleware>();
        return app;
    }

    public static IEndpointRouteBuilder MapHospitalPlatform(this IEndpointRouteBuilder endpoints)
    {
        AuthEndpoints.Map(endpoints);
        AntiAutomationEndpoints.Map(endpoints);
        AccessAdminEndpoints.Map(endpoints);
        DeviceEndpoints.Map(endpoints);
        OrganizationEndpoints.Map(endpoints);
        AuditEndpoints.Map(endpoints);
        AuditRetentionEndpoints.Map(endpoints);
        NumberSeriesEndpoints.Map(endpoints);
        PrintTemplateEndpoints.Map(endpoints);
        DocumentTemplateEndpoints.Map(endpoints);
        NotificationEndpoints.Map(endpoints);
        OutboxHoldEndpoints.Map(endpoints);
        ApprovalEndpoints.Map(endpoints);
        RecordHistoryEndpoints.Map(endpoints);
        FileEndpoints.Map(endpoints);
        SettingsEndpoints.Map(endpoints);
        FeatureEndpoints.Map(endpoints);
        SystemEndpoints.Map(endpoints);
        BackupEndpoints.Map(endpoints);
        BackupWitnessEndpoints.Map(endpoints);
        PersonalOneDriveEndpoints.Map(endpoints);
        DesktopUpdateEndpoints.Map(endpoints);
        // A connection lasts only as long as the access token it opened with: the client reconnects with a fresh one,
        // which a signed-out or revoked session cannot get.
        endpoints.MapHub<EventsHub>("/hubs/events", hub => hub.CloseOnAuthenticationExpiration = true);
        endpoints.MapHospitalModules();
        return endpoints;
    }

    /// <summary>
    /// The zone the backups are scheduled in: India Standard Time where the machine does not know it, as every clock of the
    /// hospital's (<see cref="SharedKernel.HospitalTimeZone"/>), not the machine's own, which may be UTC.
    /// </summary>
    internal static TimeZoneInfo ResolveTimeZone(string id) => SharedKernel.HospitalTimeZone.Resolve(id);
}
