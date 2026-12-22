using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using FluentValidation;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Http;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using OtpNet;

namespace HyFib.HealthCare360.Platform.Identity;

public sealed record LoginRequest(string UserName, string Password, Guid? FacilityId = null, Guid? DeviceId = null, string? DeviceSecret = null);

/// <summary>
/// A user name and password of the lengths they can have. A request that could never sign in is answered before any
/// account is read, so it neither costs a password check nor counts as a failed sign-in.
/// </summary>
public sealed class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    public LoginRequestValidator()
    {
        RuleFor(r => r.UserName).NotEmpty().WithMessage("Enter your user name.").MaximumLength(64);
        RuleFor(r => r.Password).GivenPassword("Enter your password.");
        RuleFor(r => r.FacilityId).OptionalId();
        RuleFor(r => r.DeviceId).OptionalId();
        RuleFor(r => r.DeviceSecret).MaximumLength(IdentityRules.MaxDeviceSecretLength);
    }
}

public sealed record MfaVerifyRequest(Guid ChallengeId, string Code);

public sealed class MfaVerifyRequestValidator : AbstractValidator<MfaVerifyRequest>
{
    public MfaVerifyRequestValidator()
    {
        RuleFor(r => r.ChallengeId).NotEmpty();
        RuleFor(r => r.Code).SixDigitCode(IdentityRules.AuthenticatorCodeMessage);
    }
}

public sealed record OtpRequest(string Phone);

/// <summary>An Indian mobile number, as <see cref="AuthService.RequestOtpAsync"/> wants it, checked before the proof of work.</summary>
public sealed class OtpRequestValidator : AbstractValidator<OtpRequest>
{
    public OtpRequestValidator() =>
        RuleFor(r => r.Phone).Cascade(CascadeMode.Stop).NotEmpty().WithMessage("Enter a valid 10-digit mobile number.").IndianMobile();
}

public sealed record OtpVerifyRequest(Guid ChallengeId, string Code);

/// <summary>A code of the shape sent, checked before the proof of work, so a mistyped one neither spends it nor counts as a guess.</summary>
public sealed class OtpVerifyRequestValidator : AbstractValidator<OtpVerifyRequest>
{
    public OtpVerifyRequestValidator()
    {
        RuleFor(r => r.ChallengeId).NotEmpty();
        RuleFor(r => r.Code).SixDigitCode("Enter the 6-digit code sent to your mobile.");
    }
}

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

/// <summary>The rest of the password policy needs the account (<see cref="PasswordPolicy.Validate"/>).</summary>
public sealed class ChangePasswordRequestValidator : AbstractValidator<ChangePasswordRequest>
{
    public ChangePasswordRequestValidator()
    {
        RuleFor(r => r.CurrentPassword).GivenPassword("Enter your current password.");
        RuleFor(r => r.NewPassword).NotEmpty().WithMessage("Choose a new password.")
            .MaximumLength(PasswordPolicy.MaxLength).WithMessage($"Use at most {PasswordPolicy.MaxLength} characters.");
    }
}

public sealed record SetPinRequest(string Pin, string Password);

/// <summary>A quick-unlock PIN of 4–6 digits that are not all the same or in sequence, as the lock screen asks for it.</summary>
public sealed class SetPinRequestValidator : AbstractValidator<SetPinRequest>
{
    public SetPinRequestValidator()
    {
        RuleFor(r => r.Pin).Must(IdentityRules.IsAcceptablePin).WithMessage("Use 4–6 digits that are not all the same or in sequence.");
        RuleFor(r => r.Password).GivenPassword("Enter your password.");
    }
}

public sealed record UnlockRequest(string? Pin, string? Password);

/// <summary>
/// The PIN or the password. A PIN not of the shape one is set in, or neither, is answered without counting a failed try:
/// it could not have unlocked the screen.
/// </summary>
public sealed class UnlockRequestValidator : AbstractValidator<UnlockRequest>
{
    public UnlockRequestValidator()
    {
        RuleFor(r => r.Pin).Matches("^[0-9]{4,6}$").WithMessage("Enter your PIN of 4–6 digits.").When(r => !string.IsNullOrEmpty(r.Pin));
        RuleFor(r => r.Password).NotEmpty().WithMessage("Enter your PIN or password.").When(r => string.IsNullOrEmpty(r.Pin));
        RuleFor(r => r.Password).MaximumLength(PasswordPolicy.MaxLength).WithMessage(IdentityRules.PasswordTooLongMessage);
    }
}

public sealed record SwitchFacilityRequest(Guid FacilityId);

public sealed class SwitchFacilityRequestValidator : AbstractValidator<SwitchFacilityRequest>
{
    public SwitchFacilityRequestValidator() => RuleFor(r => r.FacilityId).NotEmpty().WithMessage("Choose a facility.");
}

public sealed record MfaSetupRequest(string Password);

public sealed class MfaSetupRequestValidator : AbstractValidator<MfaSetupRequest>
{
    public MfaSetupRequestValidator() => RuleFor(r => r.Password).GivenPassword("Enter your password.");
}

public sealed record MfaEnableRequest(string Code);

public sealed class MfaEnableRequestValidator : AbstractValidator<MfaEnableRequest>
{
    public MfaEnableRequestValidator() => RuleFor(r => r.Code).SixDigitCode(IdentityRules.AuthenticatorCodeMessage);
}

public sealed record MfaDisableRequest(string Password);

public sealed class MfaDisableRequestValidator : AbstractValidator<MfaDisableRequest>
{
    public MfaDisableRequestValidator() => RuleFor(r => r.Password).GivenPassword("Enter your password.");
}

public sealed record MfaSetupResponse(string Secret, string OtpAuthUri);

public sealed record FacilityOption(Guid Id, string Code, string Name);

public sealed record AuthUser(
    Guid Id,
    string UserName,
    string DisplayName,
    string Type,
    Guid? FacilityId,
    string? FacilityName,
    Guid? PractitionerId,
    Guid? PatientId,
    IReadOnlyCollection<string> Roles,
    IReadOnlyCollection<string> Permissions,
    IReadOnlyList<FacilityOption> Facilities,
    bool MfaEnabled,
    bool HasPin,
    bool MustChangePassword,
    string? Restriction,
    bool PasswordBreached = false,
    bool BiometricUnlock = false,
    bool AdministrationNeedsDesktop = false);

/// <summary>
/// What a sign-in, refresh or unlock answers. <paramref name="DraftKey"/> is the key the staff app encrypts the user's
/// drafts with on the computer (SRS DED-10): the same in each of their sessions, and given only to a session that may be
/// used, never to one that is locked or must first change its password or set up two-step verification.
/// <paramref name="IdleMinutes"/> is the session's idle limit: unused that long, it ends. The apps keep a sign-out the
/// server could not be told of for as long (a session nobody has used since cannot be taken up after it).
/// </summary>
public sealed record AuthResult(
    string? AccessToken,
    DateTimeOffset? ExpiresAt,
    AuthUser? User,
    bool MfaRequired = false,
    Guid? ChallengeId = null,
    string? Restriction = null,
    string? DraftKey = null,
    int? IdleMinutes = null);

public sealed record OtpChallengeResponse(Guid ChallengeId, DateTimeOffset ExpiresAt, string MaskedPhone);

public sealed record SessionInfo(
    Guid Id,
    string ClientType,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastActiveAt,
    DateTimeOffset ExpiresAt,
    string? IpAddress,
    string? UserAgent,
    string? DeviceName,
    bool IsCurrent,
    bool IsLocked);

/// <summary>The signed-in user's password, asked again before sessions are ended (ASVS V7.5.2).</summary>
public sealed record ReauthenticateRequest(string Password);

public sealed class ReauthenticateRequestValidator : AbstractValidator<ReauthenticateRequest>
{
    public ReauthenticateRequestValidator() => RuleFor(r => r.Password).GivenPassword("Enter your password.");
}

/// <summary>What the sign-in requests have in common.</summary>
public static class IdentityRules
{
    public const string AuthenticatorCodeMessage = "Enter the 6-digit code from your authenticator app.";

    public static readonly string PasswordTooLongMessage = $"Passwords here have at most {PasswordPolicy.MaxLength} characters.";

    /// <summary>A device secret is 32 random bytes in base64url (43 characters); this leaves room and no more.</summary>
    public const int MaxDeviceSecretLength = 128;

    /// <summary>A password typed to prove who someone is: given, and no longer than one can be set (<see cref="PasswordPolicy.MaxLength"/>).</summary>
    public static IRuleBuilderOptions<T, string?> GivenPassword<T>(this IRuleBuilder<T, string?> rule, string message) =>
        rule.NotEmpty().WithMessage(message).MaximumLength(PasswordPolicy.MaxLength).WithMessage(PasswordTooLongMessage);

    /// <summary>The six digits of an authenticator or text-message code; spaces around them are ignored, as when they are checked.</summary>
    public static IRuleBuilderOptions<T, string?> SixDigitCode<T>(this IRuleBuilder<T, string?> rule, string message) =>
        rule.NotEmpty().WithMessage(message).Matches(@"^\s*[0-9]{6}\s*$").WithMessage(message);

    /// <summary>4–6 digits, not all the same and not a run up or down such as 1234 or 9876.</summary>
    public static bool IsAcceptablePin(string? pin) =>
        pin is { Length: >= 4 and <= 6 } && pin.All(char.IsAsciiDigit) && pin.Distinct().Count() > 1
        && !"0123456789".Contains(pin, StringComparison.Ordinal) && !"9876543210".Contains(pin, StringComparison.Ordinal);
}

public sealed record SessionsEnded(int Ended);

/// <summary>
/// Sign-in, token refresh and session management (SEC-01/02, ADR-006). Refresh tokens rotate on every use;
/// re-use of an old token outside a short grace window revokes the whole session (theft detection), while a
/// re-use inside the window is treated as a lost response on flaky WiFi and simply re-issued.
/// </summary>
public sealed class AuthService(
    HospitalDbContext db,
    TokenService tokens,
    PasswordHashing hashing,
    PasswordPolicy passwordPolicy,
    IFieldProtector protector,
    IPermissionService permissions,
    PermissionRegistry permissionRegistry,
    IAdministrationDesktops administrationDesktops,
    ISessionValidator sessionValidator,
    IAuditLogger audit,
    INotificationService notifications,
    IPortalAccountResolver portalAccounts,
    ICurrentUser currentUser,
    ISettingsService settings,
    IEnumerable<WitnessPurpose> witnessPurposes,
    IOptions<PlatformOptions> options,
    TimeProvider time)
{
    public const string RefreshCookieName = "hc360_rt";

    /// <summary>
    /// The patient portal's refresh cookie. The portal has an address of its own, but browsers send a host's cookies to
    /// every port of it, so each app keeps its own cookie and each address reads only its own app's: signing in to one
    /// never replaces the other's session in the same browser.
    /// </summary>
    public const string PortalRefreshCookieName = "hc360_prt";

    /// <summary>
    /// The executive dashboard's refresh cookie, kept apart for the same reason: its address reads only this one, and the
    /// staff app's and the portal's addresses never read it.
    /// </summary>
    public const string ExecutiveRefreshCookieName = "hc360_ert";
    public const string RefreshCookiePath = "/api/v1/auth";

    /// <summary>The client type of the patient portal's sessions.</summary>
    public const string PortalClient = "portal";

    /// <summary>
    /// The client type of the executive dashboard's sessions (<see cref="Listener.Executive"/>). They are signed in only on
    /// its address, with an authenticator code every time, and their tokens work only there (<see cref="HcClaims.Client"/>).
    /// </summary>
    public const string ExecutiveClient = "executive";
    public const string ClientHeader = "X-HC360-Client";
    public const string RestrictionPasswordChange = "password";
    public const string RestrictionMfaSetup = "mfa-setup";

    /// <summary>The screen is locked (<see cref="SessionLock"/>): the token is good for unlocking only.</summary>
    public const string RestrictionLocked = "locked";

    /// <summary>
    /// Whole seconds since someone last used the app (a key press, click or touch), sent with each refresh. The refresh
    /// itself is no sign of anyone at the screen: the app refreshes in the background every few minutes. A page that has
    /// just opened (a reload, a new window) reports the last use the app keeps on the computer, or, knowing of none,
    /// <see cref="NoUseReported"/>.
    /// </summary>
    public const string IdleHeader = "X-HC360-Idle";

    /// <summary>
    /// <see cref="IdleHeader"/> from a page that knows of no use of its session: it has just opened and the computer kept no
    /// last use (its storage was cleared or is blocked, or its user signed out). Opening a page is no sign of the session's
    /// user at the screen (the next person may have reloaded it), so it is not use: a staff session comes back locked
    /// wherever the idle lock is on, and any session ends once its last recorded use is past the idle limit. Any other value
    /// that is not a number of seconds counts the same.
    /// </summary>
    public const string NoUseReported = "none";

    /// <summary>Minutes without use before a staff screen locks (0: never); the app's lock and the server's agree.</summary>
    public const string IdleLockMinutesSetting = "ui.idleLockMinutes";

    /// <summary>
    /// Whether staff may unlock the lock screen with the device's Windows Hello, fingerprint or face (false unless set to
    /// true, for the hospital or a facility; <see cref="WebAuthnUnlockService"/>). Windows Hello proves who owns the
    /// Windows login, not who owns the HC360 account: where staff share one Windows login, whoever knows its Windows
    /// Hello PIN, or has a finger or face set up on it, could unlock a colleague's screen. So it is for hospitals where
    /// every staff member signs in to Windows with their own account. The PIN and the password work either way.
    /// </summary>
    public const string BiometricUnlockSetting = "ui.biometricUnlock";

    /// <summary>How many sessions one staff account may have at once (0: no limit).</summary>
    public const string MaxSessionsSetting = "security.maxSessionsPerUser";

    public const int DefaultIdleLockMinutes = 10;
    public const int DefaultMaxSessions = 3;

    private const int MaxChallengeAttempts = 5;

    /// <summary>Portal codes one number may be sent in 24 hours (each is <see cref="MaxChallengeAttempts"/> guesses).</summary>
    internal const int MaxOtpCodesPerDay = 10;
    private static readonly TimeSpan MfaChallengeLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan OtpLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RefreshReuseGrace = TimeSpan.FromSeconds(60);
    private static string? _dummyHash;

    // Also the answer for a locked account, so a response never confirms that an account exists.
    private static readonly Error InvalidCredentials = new(
        "auth.invalid_credentials",
        "Invalid username or password. After repeated failures an account is locked for a while; an administrator can unlock it.",
        ErrorType.Unauthorized);
    internal static readonly Error SessionEnded = new("auth.session_ended", "Your session has ended. Please sign in again.", ErrorType.Unauthorized);

    /// <summary>Refused: the account is given no facility to work in (<see cref="User.AllFacilities"/>, an empty list is none).</summary>
    internal static readonly Error NoFacility = Error.Forbidden("auth.no_facility",
        "Your account is not given a facility to work in, so you cannot sign in. Ask an administrator to give you one.");
    private static readonly Error ChallengeExpired = new("auth.challenge_expired", "This sign-in attempt has expired. Please start again.", ErrorType.Unauthorized);
    private static readonly Error TemporaryPasswordExpired = new(
        "auth.temporary_password_expired", "This temporary password has expired. Ask an administrator for a new one.", ErrorType.Unauthorized);

    // The executive dashboard's address is on the internet and answers nothing but the dashboard, so an account is put
    // right at the hospital: two-step verification set up, a new password chosen.
    private static readonly Error ExecutiveMfaRequired = Error.Forbidden("auth.executive_mfa_required",
        "The executive dashboard asks for a code from your authenticator app at every sign-in. Set up two-step verification in HC360 at the hospital first.");
    private static readonly Error ExecutivePasswordChange = Error.Forbidden("auth.executive_password_change",
        "Your password must be changed before you can use the executive dashboard. Sign in to HC360 at the hospital to change it.");

    /// <summary>Why, for the audit trail; whoever asked is told only what a wrong password is told.</summary>
    private const string ExecutiveNotGiven = "the account is not given the executive dashboard";

    private SecurityOptions Security => options.Value.Security;

    // ---------------------------------------------------------------- password sign-in

    public async Task<Result<AuthResult>> LoginAsync(LoginRequest request, HttpContext http, CancellationToken ct)
    {
        // Signing in records the session and the attempt: bookkeeping, which goes on while saving is paused (StandbyMode).
        using var bookkeeping = db.CommitLocally();
        var now = time.GetUtcNow();
        var normalized = User.Normalize(request.UserName ?? string.Empty);
        var clientType = ClientTypeOf(http);
        var user = await LoadUserAsync(u => u.NormalizedUserName == normalized && u.Type != UserType.Patient, ct);

        if (user?.PasswordHash is null || !user.IsActive)
        {
            // Equalise timing so response time does not reveal whether the account exists.
            hashing.Verify(_dummyHash ??= hashing.Hash("hc360-timing-equaliser"), request.Password ?? string.Empty);
            await audit.WriteAsync(new AuditEntry(AuditCategories.Auth, "auth.login_failed", user is null ? "Unknown user" : "Inactive user")
            {
                UserId = user?.Id,
                UserName = Truncate(normalized, 64),
                Severity = AuditSeverity.Warning,
            }, ct);
            return InvalidCredentials;
        }

        if (clientType == ExecutiveClient && !await IsGivenExecutiveDashboardAsync(user, ct))
        {
            // The executive dashboard's address is on the internet. For an account not given the dashboard, the password is
            // not checked, so nobody can test one there, and not counted, so nobody outside can lock the account of someone
            // at work in the hospital. The same work and the same answer as a wrong password.
            hashing.Verify(_dummyHash ??= hashing.Hash("hc360-timing-equaliser"), request.Password ?? string.Empty);
            await audit.WriteAsync(new AuditEntry(AuditCategories.Auth, "auth.executive_refused", $"Sign-in to the executive dashboard refused: {ExecutiveNotGiven}")
            {
                UserId = user.Id,
                UserName = user.UserName,
                Severity = AuditSeverity.Warning,
            }, ct);
            return InvalidCredentials;
        }

        if (user.LockoutEndsAt is { } lockedUntil && lockedUntil > now)
        {
            // The same work and the same answer as a wrong password: neither says whether the account exists. The
            // password is not checked against the lock, so the lock cannot be used to test guesses.
            hashing.Verify(_dummyHash ??= hashing.Hash("hc360-timing-equaliser"), request.Password ?? string.Empty);
            await AuditLockedAsync(user, "Sign-in attempted while locked", ct);
            return InvalidCredentials;
        }

        var check = hashing.Verify(user.PasswordHash, request.Password ?? string.Empty);

        // Attempts sent at once all read the account before any of them was counted. Read it again under its row lock, one
        // attempt at a time, so that each wrong password counts and none gets in once the others have locked the account
        // (ASVS V6.3.1). The lock is held only while this is decided.
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await LockAndReloadAsync(user, ct);
            if (user.LockoutEndsAt > now)
            {
                await AuditLockedAsync(user, "Sign-in attempted while locked", ct);
                return InvalidCredentials;
            }

            if (!check.Succeeded)
            {
                var locked = SignInPolicy.RecordFailure(Security, user, now);
                audit.Add(new AuditEntry(AuditCategories.Auth, "auth.login_failed", "Wrong password")
                {
                    UserId = user.Id,
                    UserName = user.UserName,
                    Severity = locked ? AuditSeverity.Critical : AuditSeverity.Warning,
                });
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return InvalidCredentials;
            }
        }

        // A temporary password works only for a while (ASVS V6.4.1); an administrator gives out a new one.
        if (user.MustChangePassword && user.TemporaryPasswordExpiresAt <= now)
        {
            await audit.WriteAsync(new AuditEntry(AuditCategories.Auth, "auth.temporary_password_expired", "Signed in with an expired temporary password")
            {
                UserId = user.Id,
                UserName = user.UserName,
                Severity = AuditSeverity.Warning,
            }, ct);
            return TemporaryPasswordExpired;
        }

        if (check.NeedsRehash)
        {
            user.PasswordHash = hashing.Hash(request.Password!);
        }

        // A password attackers try first has to be changed before anything else (SRS SEC-01). It was set before HC360
        // checked new passwords against breaches, or the lists have grown since.
        if (user.Type == UserType.Staff && !user.MustChangePassword && PasswordPolicy.IsKnownToAttackers(request.Password!))
        {
            user.MustChangePassword = true;
            user.PasswordBreachedAt = now;
            audit.Add(new AuditEntry(AuditCategories.Security, "auth.password_breached",
                "Signed in with a password published from data breaches or on the common-password list; it must be changed")
            {
                UserId = user.Id,
                UserName = user.UserName,
                Severity = AuditSeverity.Warning,
            });
        }

        var roles = RoleNames(user);
        if (clientType == ExecutiveClient && await ExecutiveRefusalAsync(user, ct) is { } refusal)
        {
            // Saved with what the password check changed: a new hash, or a password found among breached ones, holds either way.
            audit.Add(new AuditEntry(AuditCategories.Auth, "auth.executive_refused", $"Sign-in to the executive dashboard refused: {refusal.Reason}")
            {
                UserId = user.Id,
                UserName = user.UserName,
                Severity = AuditSeverity.Warning,
            });
            await db.SaveChangesAsync(ct);
            return refusal.Error;
        }

        // The executive dashboard's address is no workstation: device credentials sent there count for nothing.
        var deviceId = clientType == ExecutiveClient ? null : await VerifyDeviceAsync(request.DeviceId, request.DeviceSecret, ct);
        if (deviceId is null && roles.Any(r => Security.EnrolledDeviceRequiredRoles.Contains(r, StringComparer.OrdinalIgnoreCase)))
        {
            return Error.Forbidden("auth.device_required", "This account can sign in only from an enrolled HC360 Desktop workstation.");
        }

        var facility = await ResolveFacilityAsync(user, roles, request.FacilityId, ct);
        if (facility.IsFailure)
        {
            return facility.Error!;
        }

        // Always so on the executive dashboard's address (ExecutiveRefusalAsync).
        if (user.MfaEnabled)
        {
            var challenge = new AuthChallenge
            {
                Kind = AuthChallengeKind.Mfa,
                UserId = user.Id,
                FacilityId = facility.Value?.Id,
                DeviceId = deviceId,
                ClientType = clientType,
                CreatedAt = now,
                ExpiresAt = now + MfaChallengeLifetime,
            };
            db.Add(challenge);
            await db.SaveChangesAsync(ct);
            return new AuthResult(null, null, null, MfaRequired: true, ChallengeId: challenge.Id);
        }

        return await IssueSessionAsync(user, roles, facility.Value, deviceId, clientType, RestrictionFor(user, roles), http, ct);
    }

    public async Task<Result<AuthResult>> VerifyMfaAsync(MfaVerifyRequest request, HttpContext http, CancellationToken ct)
    {
        using var bookkeeping = db.CommitLocally();
        var now = time.GetUtcNow();
        var challenge = await db.Set<AuthChallenge>().FirstOrDefaultAsync(c => c.Id == request.ChallengeId && c.Kind == AuthChallengeKind.Mfa, ct);
        if (challenge is null || challenge.ConsumedAt is not null || challenge.ExpiresAt <= now || challenge.Attempts >= MaxChallengeAttempts || challenge.UserId is null)
        {
            return ChallengeExpired;
        }

        // A sign-in begun on the executive dashboard's address finishes there, and one begun elsewhere does not: that
        // address's own checks were made, or not, where the password was given.
        if ((challenge.ClientType == ExecutiveClient) != (ClientTypeOf(http) == ExecutiveClient))
        {
            return ChallengeExpired;
        }

        challenge.Attempts++;
        var user = await LoadUserAsync(u => u.Id == challenge.UserId, ct);
        if (user is null || !user.IsActive || user.LockoutEndsAt > now)
        {
            await db.SaveChangesAsync(ct);
            return ChallengeExpired;
        }

        // As for passwords: codes sent at once are judged one at a time, against the account as read under its row lock,
        // so that each wrong code counts and none gets in once the others have locked the account (ASVS V6.3.1). The code
        // is checked after the account is read again, so that it is checked against the last code used.
        long timeStep;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await LockAndReloadAsync(user, ct);
            if (user.LockoutEndsAt > now)
            {
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return ChallengeExpired;
            }

            if (!VerifyTotp(user, request.Code, out timeStep))
            {
                // Whoever is guessing codes already knows the password, so a wrong code counts against the account like a
                // wrong password, whichever sign-in attempt it comes in.
                var locked = SignInPolicy.RecordFailure(Security, user, now);
                audit.Add(new AuditEntry(AuditCategories.Auth, "auth.mfa_failed", locked ? "Wrong authenticator code; the account is locked" : "Wrong authenticator code")
                {
                    UserId = user.Id,
                    UserName = user.UserName,
                    Severity = locked ? AuditSeverity.Critical : AuditSeverity.Warning,
                });
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return Error.Field("code", "The code is incorrect or has expired.");
            }
        }

        user.MfaLastTimeStep = timeStep;
        challenge.ConsumedAt = now;
        var roles = RoleNames(user);
        var facility = challenge.FacilityId is { } facilityId
            ? await db.Set<Facility>().FirstOrDefaultAsync(f => f.Id == facilityId, ct)
            : null;

        return await IssueSessionAsync(user, roles, facility, challenge.DeviceId, challenge.ClientType, RestrictionFor(user, roles), http, ct);
    }

    // ---------------------------------------------------------------- a witness at another user's screen

    // The same answer for an unknown, inactive or locked account and a wrong password or code, as at sign-in. It is a rule
    // error, not 401: the signed-in user's own session is fine.
    private static readonly Error WitnessInvalid = Error.Rule("witness.invalid",
        "The witness's user name, password or authenticator code is not right. After repeated failures their account is locked for a while.");

    /// <summary>
    /// A second member of staff proves who they are at the signed-in user's screen, to witness what that user does
    /// (<see cref="WitnessPurpose"/>): their user name and password, and their authenticator code when their account has
    /// one, checked as sign-in checks them. A wrong one counts towards their lockout, judged one at a time under the
    /// account's row lock; nothing is accepted while the account is locked; an unknown account gets the same answer, after
    /// the same work. Nothing is signed in: no session, no cookie, no token. What comes back is a confirmation the
    /// signed-in user uses once, within <see cref="WitnessConfirmation.Lifetime"/>, for one record of that purpose and
    /// patient (<see cref="IWitnessConfirmations"/>). The witness is never the signed-in user, holds the purpose's
    /// permission, may work in this facility, and has finished setting up their own account.
    /// </summary>
    public async Task<Result<WitnessConfirmed>> ConfirmWitnessAsync(ConfirmWitnessRequest request, CancellationToken ct)
    {
        if (currentUser.UserId is not { } forUserId || currentUser.IsPatient)
        {
            return Error.Forbidden("witness.staff_only", "Only a signed-in member of staff asks for a witness.");
        }

        if (witnessPurposes.FirstOrDefault(p => p.Key == request.Purpose) is not { } purpose)
        {
            return Error.Field("purpose", "This is not something a witness confirms.");
        }

        var now = time.GetUtcNow();
        var normalized = User.Normalize(request.UserName);
        var user = await LoadUserAsync(u => u.NormalizedUserName == normalized && u.Type == UserType.Staff, ct);

        // Typing one's own user name proves nothing about anyone else: answered before the password is looked at.
        if (user is not null && user.Id == forUserId)
        {
            return Error.Rule("witness.self", "A witness is someone else: you do not witness what you do yourself.");
        }

        if (user?.PasswordHash is null || !user.IsActive || user.LockoutEndsAt > now)
        {
            hashing.Verify(_dummyHash ??= hashing.Hash("hc360-timing-equaliser"), request.Password);
            await audit.WriteAsync(WitnessFailed(user, normalized, purpose,
                user is null ? "Unknown user" : !user.IsActive ? "Inactive user" : "Account locked", locked: false), ct);
            return WitnessInvalid;
        }

        var check = hashing.Verify(user.PasswordHash, request.Password);

        // As at sign-in: attempts sent at once are judged one at a time against the account read under its row lock, so each
        // wrong password or code counts and none is accepted once the others have locked the account (ASVS V6.3.1).
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAndReloadAsync(user, ct);
        if (user.LockoutEndsAt > now)
        {
            await audit.WriteAsync(WitnessFailed(user, normalized, purpose, "Account locked", locked: false), ct);
            return WitnessInvalid;
        }

        if (!check.Succeeded)
        {
            return await WitnessFailureAsync(user, normalized, purpose, "Wrong password", transaction, ct);
        }

        if (user.MfaEnabled)
        {
            // The password was right: ask for the code, as sign-in does, without counting anything.
            if (string.IsNullOrWhiteSpace(request.Code))
            {
                return Error.Rule("witness.code_required", "Enter the 6-digit code from the witness's authenticator app.");
            }

            if (!VerifyTotp(user, request.Code, out var timeStep))
            {
                return await WitnessFailureAsync(user, normalized, purpose, "Wrong authenticator code", transaction, ct);
            }

            user.MfaLastTimeStep = timeStep;
        }

        var roles = RoleNames(user);
        if (RestrictionFor(user, roles) is not null)
        {
            return Error.Rule("witness.restricted",
                $"{user.DisplayName} must first sign in themselves and finish setting up their account (a new password or two-step sign-in).");
        }

        var facilities = await AllowedFacilitiesAsync(user, roles, ct);
        if (!await permissions.HasPermissionAsync(user.Id, purpose.Permission, ct)
            || (currentUser.FacilityId is { } facilityId && facilities.All(f => f.Id != facilityId)))
        {
            return Error.Rule("witness.not_allowed", $"{user.DisplayName} may not witness {purpose.Description} here.");
        }

        // The id is what the screen holds until the record is saved: random, not the time-ordered kind, though it is good only
        // for this user, here, once and briefly.
        var confirmation = new WitnessConfirmation
        {
            Id = Guid.NewGuid(),
            WitnessUserId = user.Id,
            WitnessName = user.DisplayName,
            ForUserId = forUserId,
            FacilityId = currentUser.FacilityId,
            Purpose = purpose.Key,
            PatientId = request.PatientId,
            ConfirmedAt = now,
            ExpiresAt = now + WitnessConfirmation.Lifetime,
        };
        db.Add(confirmation);
        (user.FailedLoginCount, user.LastFailedLoginAt) = (0, null);
        if (check.NeedsRehash)
        {
            user.PasswordHash = hashing.Hash(request.Password);
        }

        audit.Add(new AuditEntry(AuditCategories.Auth, "auth.witness_confirmed", $"Witnessing {purpose.Description} for {currentUser.DisplayName ?? currentUser.UserName}")
        {
            UserId = user.Id,
            UserName = user.UserName,
            PatientId = request.PatientId,
            Details = new { purpose = purpose.Key, forUserId, forUserName = currentUser.UserName },
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new WitnessConfirmed(confirmation.Id, user.Id, user.DisplayName, confirmation.ExpiresAt);
    }

    private async Task<Result<WitnessConfirmed>> WitnessFailureAsync(
        User user, string normalized, WitnessPurpose purpose, string what, Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction,
        CancellationToken ct)
    {
        var locked = SignInPolicy.RecordFailure(Security, user, time.GetUtcNow());
        audit.Add(WitnessFailed(user, normalized, purpose, what, locked));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return WitnessInvalid;
    }

    /// <summary>A failed witness, recorded against the account named (as a failed sign-in is) and the user who asked.</summary>
    private AuditEntry WitnessFailed(User? user, string normalized, WitnessPurpose purpose, string what, bool locked) =>
        new(AuditCategories.Auth, "auth.witness_failed", locked ? $"{what} given to witness; the account is locked" : $"{what} given to witness")
        {
            UserId = user?.Id,
            UserName = user?.UserName ?? Truncate(normalized, 64),
            Severity = locked ? AuditSeverity.Critical : AuditSeverity.Warning,
            Details = new { purpose = purpose.Key, forUserId = currentUser.UserId, forUserName = currentUser.UserName },
        };

    // ---------------------------------------------------------------- patient portal OTP

    public async Task<Result<OtpChallengeResponse>> RequestOtpAsync(OtpRequest request, CancellationToken ct)
    {
        using var bookkeeping = db.CommitLocally();
        var phone = SharedKernel.Phone.Normalize(request.Phone);
        if (!SharedKernel.Phone.IsIndianMobile(phone))
        {
            return Error.Field("phone", "Enter a valid 10-digit mobile number.");
        }

        // Requests for one number take turns under a lock on it, so codes asked for at once, from many machines, cannot get
        // past three in 15 minutes: each code sent is five more guesses at the account.
        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"auth.otp:" + phone}, 0))", ct);
        var windowStart = now.AddMinutes(-15);
        var recent = await db.Set<AuthChallenge>()
            .Where(c => c.Kind == AuthChallengeKind.Otp && c.Phone == phone && c.CreatedAt > windowStart)
            .OrderByDescending(c => c.CreatedAt).Select(c => c.CreatedAt).Take(3).ToListAsync(ct);
        if (recent.Count >= 3)
        {
            // Another code is allowed once the third latest leaves the 15 minutes: the portal counts down to then.
            var wait = recent[2].AddMinutes(15) - now;
            var throttled = Error.Rule("auth.otp_throttled", "Too many codes requested for this number. Please wait a few minutes.");
            return throttled with { Data = new { retryAfterSeconds = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)) } };
        }

        // And ten in a day: three every 15 minutes, kept up, would be 1,440 guesses a day at one number; ten codes are fifty.
        var dayStart = now.AddDays(-1);
        var today = await db.Set<AuthChallenge>()
            .Where(c => c.Kind == AuthChallengeKind.Otp && c.Phone == phone && c.CreatedAt > dayStart)
            .OrderByDescending(c => c.CreatedAt).Select(c => c.CreatedAt).Take(MaxOtpCodesPerDay).ToListAsync(ct);
        if (today.Count >= MaxOtpCodesPerDay)
        {
            var wait = today[MaxOtpCodesPerDay - 1].AddDays(1) - now;
            var throttled = Error.Rule("auth.otp_throttled", "Too many codes requested for this number. Please wait a few minutes.");
            return throttled with { Data = new { retryAfterSeconds = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)) } };
        }

        var code = SecretTokens.NewNumericCode(6);
        var challenge = new AuthChallenge
        {
            Kind = AuthChallengeKind.Otp,
            Phone = phone,
            ClientType = PortalClient,
            CreatedAt = now,
            ExpiresAt = now + OtpLifetime,
        };
        challenge.CodeHash = SecretTokens.Hash($"{challenge.Id:N}:{code}");
        db.Add(challenge);

        notifications.Queue(
            "auth.otp",
            new NotificationRecipient(phone, null, null, null),
            new Dictionary<string, string> { ["code"] = code, ["minutes"] = ((int)OtpLifetime.TotalMinutes).ToString(CultureInfo.InvariantCulture) },
            [NotificationChannel.Sms],
            OtpLifetime);

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new OtpChallengeResponse(challenge.Id, challenge.ExpiresAt, SharedKernel.Phone.Mask(phone));
    }

    /// <summary>
    /// The number a portal sign-in code was sent to. Giving a code names only its challenge, so the anti-automation check
    /// (SRS SEC-06) looks the number up this way, by key, when an attempt fails, to count the failure against it.
    /// </summary>
    public Task<string?> OtpPhoneAsync(Guid challengeId, CancellationToken ct) =>
        db.Set<AuthChallenge>().AsNoTracking()
            .Where(c => c.Id == challengeId && c.Kind == AuthChallengeKind.Otp)
            .Select(c => c.Phone)
            .FirstOrDefaultAsync(ct);

    public async Task<Result<AuthResult>> VerifyOtpAsync(OtpVerifyRequest request, HttpContext http, CancellationToken ct)
    {
        using var bookkeeping = db.CommitLocally();
        var now = time.GetUtcNow();

        // A portal account has no lock: the five tries of each code, and three codes per number in 15 minutes, are what
        // stop guessing. So codes sent at once, from many machines, are judged one at a time under the challenge's row
        // lock, as staff passwords and authenticator codes are under the account's: each try counts, none is judged after
        // the fifth, and a code is used once (ASVS V6.3.1).
        AuthChallenge? challenge;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM identity.auth_challenges WHERE id = {request.ChallengeId} FOR NO KEY UPDATE", ct);
            challenge = await db.Set<AuthChallenge>().FirstOrDefaultAsync(c => c.Id == request.ChallengeId && c.Kind == AuthChallengeKind.Otp, ct);
            if (challenge?.Phone is null || challenge.ConsumedAt is not null || challenge.ExpiresAt <= now || challenge.Attempts >= MaxChallengeAttempts)
            {
                return ChallengeExpired;
            }

            challenge.Attempts++;
            var expected = SecretTokens.Hash($"{challenge.Id:N}:{(request.Code ?? string.Empty).Trim()}");
            var correct = challenge.CodeHash is not null && SecretTokens.FixedTimeEquals(challenge.CodeHash, expected);
            if (correct)
            {
                challenge.ConsumedAt = now;
            }

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            if (!correct)
            {
                return Error.Field("code", "The code is incorrect.");
            }
        }

        var user = await LoadUserAsync(u => u.Type == UserType.Patient && u.Phone == challenge.Phone, ct);
        if (user is null)
        {
            var account = await portalAccounts.ResolveAsync(challenge.Phone, ct);
            var digits = challenge.Phone.TrimStart('+');
            user = new User
            {
                UserName = "p" + digits,
                NormalizedUserName = "p" + digits,
                DisplayName = account?.DisplayName ?? SharedKernel.Phone.Mask(challenge.Phone),
                Type = UserType.Patient,
                Phone = challenge.Phone,
                PatientId = account?.PatientId,
            };
            var patientRole = await db.Set<Role>().FirstOrDefaultAsync(r => r.Name == SystemRoles.Patient, ct);
            if (patientRole is not null)
            {
                user.Roles.Add(new UserRole { UserId = user.Id, RoleId = patientRole.Id, Role = patientRole });
            }

            db.Add(user);
        }
        else
        {
            // The account's patient while still the account's to see; one whose record has moved to another number since is
            // not, and the account takes the patient the number finds now.
            await FollowPortalPatientAsync(user, ct);
        }

        if (!user.IsActive)
        {
            await db.SaveChangesAsync(ct);
            return Error.Forbidden("auth.inactive", "This portal account is disabled. Please contact the hospital.");
        }

        return await IssueSessionAsync(user, [SystemRoles.Patient], null, null, PortalClient, null, http, ct);
    }

    // ---------------------------------------------------------------- refresh / sign-out

    public async Task<Result<AuthResult>> RefreshAsync(HttpContext http, CancellationToken ct)
    {
        using var bookkeeping = db.CommitLocally();
        if (!http.Request.Headers.ContainsKey(ClientHeader))
        {
            return Error.Forbidden("auth.client_header", $"Missing {ClientHeader} header.");
        }

        var raw = http.Request.Cookies[RefreshCookieFor(ClientTypeOf(http))];
        if (string.IsNullOrEmpty(raw))
        {
            return SessionEnded;
        }

        var now = time.GetUtcNow();
        var hash = SecretTokens.Hash(raw);
        var sessionId = await db.Set<RefreshToken>().AsNoTracking()
            .Where(t => t.TokenHash == hash)
            .Select(t => (Guid?)t.SessionId)
            .FirstOrDefaultAsync(ct);
        if (sessionId is null)
        {
            ClearRefreshCookie(http);
            return SessionEnded;
        }

        // Refreshes of one session are judged one at a time, under its row lock, and each reads the token as the one before
        // left it. Two presenting the same token at once (two windows, or a copy replayed beside the real client) would
        // otherwise both find it unused and each start a chain of its own, which reuse detection never sees. The second now
        // finds it used: within the grace it is answered as a retry (the first one's replacement retired), after it the
        // session ends.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM identity.user_sessions WHERE id = {sessionId} FOR NO KEY UPDATE", ct);
        var token = await db.Set<RefreshToken>().FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        var session = await db.Set<UserSession>().FirstOrDefaultAsync(s => s.Id == sessionId, ct);

        if (token is null || session is null || session.RevokedAt is not null || session.ExpiresAt <= now || token.ExpiresAt <= now
            || RefreshCookieFor(session.ClientType) != RefreshCookieFor(ClientTypeOf(http)))
        {
            ClearRefreshCookie(http);
            return SessionEnded;
        }

        // Spent past the grace, or retired by a retry: two parties hold this session's tokens, so it ends for both.
        if (token.RetiredAt is not null || (token.UsedAt is { } usedAt && now - usedAt > RefreshReuseGrace))
        {
            session.RevokedAt = now;
            session.RevokedReason = "refresh_token_reuse";
            audit.Add(new AuditEntry(AuditCategories.Security, "auth.refresh_reuse_detected", "Refresh token replayed; session revoked")
            {
                UserId = session.UserId,
                Severity = AuditSeverity.Critical,
            });
            return await EndedAsync(session, transaction, http, ct);
        }

        // Presented again within the grace: the previous response was probably lost on the WiFi link. Retire the
        // replacement the client never saw. If it did see it, and this is a copy being replayed, the client presents the
        // retired token next and the session ends.
        if (token.UsedAt is not null && token.ReplacedById is { } replacedId)
        {
            await db.Set<RefreshToken>().Where(t => t.Id == replacedId).ExecuteUpdateAsync(s => s.SetProperty(t => t.RetiredAt, now), ct);
        }

        var user = await LoadUserAsync(u => u.Id == session.UserId, ct);
        if (user is null || !user.IsActive)
        {
            session.RevokedAt = now;
            session.RevokedReason = "user_inactive";
            return await EndedAsync(session, transaction, http, ct);
        }

        // A staff session is renewed only where its user may sign in now (FacilityGrant.KeepsSession): in a facility still theirs
        // and in use, or, signed in to no facility, while they are a Super Administrator. Signing in or switching facility would
        // refuse the rest. Saving the user or the facility ends such sessions at once; this ends any that were left open,
        // whatever changed. A patient's session is in no facility, and is left alone.
        var roles = RoleNames(user);
        if (user.Type != UserType.Patient && !await MayRenewWhereSignedInAsync(user, roles, session, ct))
        {
            await EndOutsideFacilityAsync(session, user, now, ct);
            return await EndedAsync(session, transaction, http, ct);
        }

        // An executive dashboard session is renewed only while its account may still sign in there.
        if (session.ClientType == ExecutiveClient && await ExecutiveRefusalAsync(user, ct) is { } refusal)
        {
            session.RevokedAt = now;
            session.RevokedReason = "executive_not_allowed";
            audit.Add(new AuditEntry(AuditCategories.Auth, "auth.executive_session_ended", $"Executive dashboard session ended: {refusal.Reason}")
            {
                UserId = user.Id,
                UserName = user.UserName,
            });
            return await EndedAsync(session, transaction, http, ct);
        }

        // Nobody has used the app for too long: the session ends (ASVS V7.3.1). Use is what the app reports, since the
        // refresh itself happens in the background; a locked screen's reports are not use, as nobody has unlocked it, and
        // neither is a page that knows of no use: it has just opened, and the computer kept no last use of the session
        // (NoUseReported). Such a page does not keep a session open: a staff session comes back locked where the idle lock
        // is on, whatever its last use (a reload by its own user finds the last use kept, so only a page whose storage is
        // cleared or blocked asks for the PIN), and any session ends past the idle limit. So a session its user left, or
        // signed out of while the server could not be reached, is not open to whoever reloads it.
        //
        // A page of the executive dashboard in use renews its session before its access token runs out. One that has not for
        // the idle limit and a token's life was closed or asleep all that time, on a device outside the hospital: the use it
        // reports now is that of whoever opened it again, and does not bring the session back.
        var left = session.ClientType == ExecutiveClient
                   && now - session.LastSeenAt > IdleLimit(session) + TimeSpan.FromMinutes(Security.AccessTokenMinutes);
        var used = session.LockedAt is not null || (!left && RecordActivity(session, http, now));

        if (now - session.LastActiveAt > IdleLimit(session))
        {
            EndIdle(session, user, now);
            return await EndedAsync(session, transaction, http, ct);
        }

        var lockMinutes = session.LockedAt is null ? await IdleLockMinutesAsync(user, roles, session, ct) : 0;
        var locks = lockMinutes > 0 && (!used || now - session.LastActiveAt >= TimeSpan.FromMinutes(lockMinutes));
        if (locks)
        {
            // The app should have locked the screen itself: it may have been kept from it, or the request was lost; or the
            // page has just opened and knows of no use of the session.
            Lock(session, user, now, used
                ? "Screen locked by the server: nobody had used it for the idle lock time"
                : "Screen locked by the server: the page that asked for the session had just opened, and knew of no use of it");
        }

        // The account's patient: the one it has while that record is still the account's to see, else the one the number
        // finds now, so the token names no patient whose record has moved to another number since.
        await FollowPortalPatientAsync(user, ct);

        token.UsedAt ??= now; // the grace runs from the first use: retries do not extend it
        var next = CreateRefreshToken(session, now);
        token.ReplacedById = next.Entity.Id;
        session.LastSeenAt = now;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        if (locks)
        {
            sessionValidator.Invalidate(session.Id);
        }

        SetRefreshCookie(http, session.ClientType, next.Raw, next.Entity.ExpiresAt);
        var restriction = RestrictionFor(user, roles, session);
        var access = tokens.CreateAccessToken(Subject(user, roles, session, restriction));
        return new AuthResult(access.Token, access.ExpiresAt, await BuildAuthUserAsync(user, roles, session.FacilityId, session.DeviceId, restriction, ct), Restriction: restriction, DraftKey: DraftKeyFor(user, restriction, session), IdleMinutes: (int)IdleLimit(session).TotalMinutes);
    }

    public async Task<Result> LogoutAsync(HttpContext http, CancellationToken ct)
    {
        using var bookkeeping = db.CommitLocally();
        // As for refresh: the custom header cannot be sent cross-site without a CORS preflight the server never grants.
        if (!http.Request.Headers.ContainsKey(ClientHeader))
        {
            return Error.Forbidden("auth.client_header", $"Missing {ClientHeader} header.");
        }

        var now = time.GetUtcNow();
        UserSession? session = null;
        if (http.Request.Cookies[RefreshCookieFor(ClientTypeOf(http))] is { Length: > 0 } raw)
        {
            var hash = SecretTokens.Hash(raw);
            var token = await db.Set<RefreshToken>().FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
            session = token is null ? null : await db.Set<UserSession>().FirstOrDefaultAsync(s => s.Id == token.SessionId, ct);
        }

        if (session is null && currentUser.SessionId is { } sessionId)
        {
            session = await db.Set<UserSession>().FirstOrDefaultAsync(s => s.Id == sessionId, ct);
        }

        if (session is { RevokedAt: null })
        {
            session.RevokedAt = now;
            session.RevokedReason = "signed_out";
            audit.Add(new AuditEntry(AuditCategories.Auth, "auth.logout", "Signed out") { UserId = session.UserId });
            await db.SaveChangesAsync(ct);
            sessionValidator.Invalidate(session.Id);
        }

        ClearRefreshCookie(http);
        return Result.Success();
    }

    // ---------------------------------------------------------------- current user

    public async Task<Result<AuthUser>> GetMeAsync(CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId)
        {
            return SessionEnded;
        }

        var user = await LoadUserAsync(u => u.Id == userId, ct);
        if (user is null)
        {
            return SessionEnded;
        }

        var roles = RoleNames(user);
        var locked = currentUser.SessionId is { } sessionId
                     && await db.Set<UserSession>().AnyAsync(s => s.Id == sessionId && s.LockedAt != null, ct);
        return await BuildAuthUserAsync(user, roles, currentUser.FacilityId, currentUser.DeviceId, RestrictionFor(user, roles) ?? (locked ? RestrictionLocked : null), ct);
    }

    public async Task<Result<AuthResult>> SwitchFacilityAsync(SwitchFacilityRequest request, CancellationToken ct)
    {
        using var bookkeeping = db.CommitLocally();
        var (user, session) = await CurrentUserAndSessionAsync(ct);
        if (user is null || session is null)
        {
            return SessionEnded;
        }

        var roles = RoleNames(user);
        var allowed = await AllowedFacilitiesAsync(user, roles, ct);
        if (allowed.All(f => f.Id != request.FacilityId))
        {
            return Error.Forbidden("auth.facility_denied", "You do not have access to that facility.");
        }

        session.FacilityId = request.FacilityId;
        audit.Add(new AuditEntry(AuditCategories.Auth, "auth.facility_switched", "Switched facility") { EntityType = nameof(Facility), EntityId = request.FacilityId.ToString() });
        await db.SaveChangesAsync(ct);

        var restriction = RestrictionFor(user, roles);
        var access = tokens.CreateAccessToken(Subject(user, roles, session, restriction));
        return new AuthResult(access.Token, access.ExpiresAt, await BuildAuthUserAsync(user, roles, session.FacilityId, session.DeviceId, restriction, ct), Restriction: restriction, DraftKey: DraftKeyFor(user, restriction, session), IdleMinutes: (int)IdleLimit(session).TotalMinutes);
    }

    public async Task<Result<AuthResult>> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken ct)
    {
        var (user, session) = await CurrentUserAndSessionAsync(ct);
        if (user?.PasswordHash is null || session is null)
        {
            return SessionEnded;
        }

        if (!await PasswordConfirmedAsync(user, request.CurrentPassword, ct))
        {
            return Error.Field("currentPassword", "Current password is incorrect.");
        }

        var errors = passwordPolicy.Validate(request.NewPassword, user.UserName, user.DisplayName, await FacilityNamesAsync(db, ct));
        if (errors.Count > 0)
        {
            return Error.Validation("auth.weak_password", errors[0], new Dictionary<string, string[]> { ["newPassword"] = errors.ToArray() });
        }

        if (hashing.Verify(user.PasswordHash, request.NewPassword).Succeeded)
        {
            return Error.Field("newPassword", "Choose a password you have not used just now.");
        }

        var now = time.GetUtcNow();
        user.PasswordHash = hashing.Hash(request.NewPassword);
        user.PasswordChangedAt = now;
        user.MustChangePassword = false;
        user.PasswordBreachedAt = null;
        user.TemporaryPasswordExpiresAt = null;

        // Sign out every other session of this user.
        var others = await EndSessionsAsync(OtherSessionsOf(user, session), "password_changed", now, ct);
        audit.Add(new AuditEntry(AuditCategories.Security, "auth.password_changed", "Password changed") { UserId = user.Id });
        CredentialNotices.QueueEmail(notifications, user, CredentialNotices.PasswordChanged, now);
        await db.SaveChangesAsync(ct);
        InvalidateAll(others);
        await CredentialNotices.SendInAppAsync(notifications, user, CredentialNotices.PasswordChanged, ct);

        // The first administrator now has a password of their own: the one-time password's file is no longer needed.
        if (user.UserName == InitialAdminPassword.UserName)
        {
            InitialAdminPassword.Delete(new DataDirectories(options.Value));
        }

        var roles = RoleNames(user);
        var restriction = RestrictionFor(user, roles);
        var access = tokens.CreateAccessToken(Subject(user, roles, session, restriction));
        return new AuthResult(access.Token, access.ExpiresAt, await BuildAuthUserAsync(user, roles, session.FacilityId, session.DeviceId, restriction, ct), Restriction: restriction, DraftKey: DraftKeyFor(user, restriction, session), IdleMinutes: (int)IdleLimit(session).TotalMinutes);
    }

    // ---------------------------------------------------------------- idle lock screen

    public async Task<Result> SetPinAsync(SetPinRequest request, CancellationToken ct)
    {
        var (user, _) = await CurrentUserAndSessionAsync(ct);
        if (user?.PasswordHash is null)
        {
            return SessionEnded;
        }

        if (!await PasswordConfirmedAsync(user, request.Password, ct))
        {
            return Error.Field("password", "Password is incorrect.");
        }

        user.PinHash = hashing.Hash(request.Pin);
        audit.Add(new AuditEntry(AuditCategories.Security, "auth.pin_set", "Quick-unlock PIN set") { UserId = user.Id });
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    /// <summary>
    /// Locks the screen of this session, as the app does after the idle lock time or when asked to (Ctrl+Shift+L).
    /// Until it is unlocked, the session's tokens reach nothing else (<see cref="SessionLock"/>). Patient portal and
    /// executive dashboard sessions have no lock screen: they end after a quiet spell instead.
    /// </summary>
    public async Task<Result> LockAsync(CancellationToken ct)
    {
        using var bookkeeping = db.CommitLocally();
        var (user, session) = await CurrentUserAndSessionAsync(ct);
        if (user is null || session is null)
        {
            return SessionEnded;
        }

        if (session.LockedAt is null && LocksScreen(session) && RestrictionFor(user, RoleNames(user)) is null)
        {
            Lock(session, user, time.GetUtcNow(), "Screen locked");
            await db.SaveChangesAsync(ct);
            sessionValidator.Invalidate(session.Id);
        }

        return Result.Success();
    }

    public async Task<Result<AuthResult>> UnlockAsync(UnlockRequest request, HttpContext http, CancellationToken ct)
    {
        using var bookkeeping = db.CommitLocally();
        var (user, session) = await CurrentUserAndSessionAsync(ct);
        if (user is null || session is null)
        {
            return SessionEnded;
        }

        var withPin = request.Pin is { Length: > 0 } && user.PinHash is not null;
        var ok = withPin
            ? hashing.Verify(user.PinHash!, request.Pin!).Succeeded
            : request.Password is { Length: > 0 } password && user.PasswordHash is not null && hashing.Verify(user.PasswordHash, password).Succeeded;
        return await FinishUnlockAsync(
            user,
            session,
            ok,
            withPin ? "Screen unlocked with the PIN" : "Screen unlocked with the password",
            Error.Field(request.Pin is { Length: > 0 } ? "pin" : "password", "That did not match. Try again."),
            http,
            ct);
    }

    /// <summary>
    /// Unlocks the screen of <paramref name="session"/> once its user has proven who they are (<paramref name="verified"/>),
    /// with the PIN, the password or a device set up for it (<see cref="WebAuthnUnlockService"/>), or counts a failed try:
    /// <see cref="SecurityOptions.MaxPinAttempts"/> of them end the session. Whatever the proof, it only resumes this
    /// session, and only while it is still open: a session that ended, or that nobody used for the idle limit, is not
    /// unlocked but ended, and its user signs in again (ASVS V7.3.1).
    /// </summary>
    /// <param name="unlockedWith">The audit trail's description of the unlock.</param>
    /// <param name="mismatch">The answer to a failed try.</param>
    internal async Task<Result<AuthResult>> FinishUnlockAsync(
        User user, UserSession session, bool verified, string unlockedWith, Error mismatch, HttpContext http, CancellationToken ct)
    {
        // Attempts sent at once all read the session before any of them was counted. Read it again under its row lock, one
        // attempt at a time, so that each wrong PIN counts and none is judged once the session has ended (ASVS V6.3.1).
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM identity.user_sessions WHERE id = {session.Id} FOR NO KEY UPDATE", ct);
        await db.Entry(session).ReloadAsync(ct);
        var now = time.GetUtcNow();
        if (session.RevokedAt is not null || session.ExpiresAt <= now)
        {
            return SessionEnded;
        }

        // Nobody has used it for the idle limit: the next refresh would end it, so no unlock resumes it meanwhile.
        if (now - session.LastActiveAt > IdleLimit(session))
        {
            EndIdle(session, user, now);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            sessionValidator.Invalidate(session.Id);
            ClearRefreshCookie(http, session.ClientType);
            return SessionEnded;
        }

        if (verified)
        {
            session.FailedUnlockAttempts = 0;
            session.LastActiveAt = now;
            if (session.LockedAt is not null)
            {
                session.LockedAt = null;
                audit.Add(new AuditEntry(AuditCategories.Auth, "auth.screen_unlocked", unlockedWith)
                {
                    UserId = user.Id,
                    UserName = user.UserName,
                });
            }

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            sessionValidator.Invalidate(session.Id);

            var roles = RoleNames(user);
            var restriction = RestrictionFor(user, roles);
            var access = tokens.CreateAccessToken(Subject(user, roles, session, restriction));
            return new AuthResult(access.Token, access.ExpiresAt, await BuildAuthUserAsync(user, roles, session.FacilityId, session.DeviceId, restriction, ct), Restriction: restriction, DraftKey: DraftKeyFor(user, restriction, session), IdleMinutes: (int)IdleLimit(session).TotalMinutes);
        }

        session.FailedUnlockAttempts++;
        if (session.FailedUnlockAttempts >= Security.MaxPinAttempts)
        {
            session.RevokedAt = now;
            session.RevokedReason = "unlock_attempts_exceeded";
            audit.Add(new AuditEntry(AuditCategories.Security, "auth.unlock_locked_out", "Too many unlock attempts; session ended")
            {
                UserId = user.Id,
                Severity = AuditSeverity.Warning,
            });
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            sessionValidator.Invalidate(session.Id);
            ClearRefreshCookie(http, session.ClientType);
            return SessionEnded;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return mismatch;
    }

    // ---------------------------------------------------------------- MFA enrolment

    /// <summary>Starts setting up two-step verification; the password is asked again first (ASVS V7.5.1).</summary>
    public async Task<Result<MfaSetupResponse>> BeginMfaSetupAsync(MfaSetupRequest request, CancellationToken ct)
    {
        var (user, _) = await CurrentUserAndSessionAsync(ct);
        if (user is null)
        {
            return SessionEnded;
        }

        if (user.MfaEnabled)
        {
            return Error.Rule("auth.mfa_already_enabled", "Two-step verification is already enabled.");
        }

        if (!await PasswordConfirmedAsync(user, request.Password, ct))
        {
            return Error.Field("password", "Password is incorrect.");
        }

        var secret = Base32Encoding.ToString(KeyGeneration.GenerateRandomKey(20));
        user.MfaSecret = protector.Protect(secret);
        await db.SaveChangesAsync(ct);

        var issuer = Uri.EscapeDataString("HC360 " + options.Value.DefaultFacilityName);
        var account = Uri.EscapeDataString(user.UserName);
        return new MfaSetupResponse(secret, $"otpauth://totp/{issuer}:{account}?secret={secret}&issuer={issuer}&algorithm=SHA1&digits=6&period=30");
    }

    public async Task<Result<AuthResult>> EnableMfaAsync(MfaEnableRequest request, CancellationToken ct)
    {
        var (user, session) = await CurrentUserAndSessionAsync(ct);
        if (user is null || session is null)
        {
            return SessionEnded;
        }

        if (user.MfaSecret is null)
        {
            return Error.Rule("auth.mfa_not_started", "Start two-step verification setup first.");
        }

        if (!VerifyTotp(user, request.Code, out var timeStep))
        {
            return Error.Field("code", "The code is incorrect. Check the time on your phone and try again.");
        }

        var now = time.GetUtcNow();
        user.MfaEnabled = true;
        user.MfaLastTimeStep = timeStep;

        // Sessions signed in before need no code: end them (ASVS V7.4.3).
        var others = await EndSessionsAsync(OtherSessionsOf(user, session), "mfa_enabled", now, ct);
        audit.Add(new AuditEntry(AuditCategories.Security, "auth.mfa_enabled", "Two-step verification enabled") { UserId = user.Id });
        CredentialNotices.QueueEmail(notifications, user, CredentialNotices.MfaEnabled, now);
        await db.SaveChangesAsync(ct);
        InvalidateAll(others);
        await CredentialNotices.SendInAppAsync(notifications, user, CredentialNotices.MfaEnabled, ct);

        var roles = RoleNames(user);
        var restriction = RestrictionFor(user, roles);
        var access = tokens.CreateAccessToken(Subject(user, roles, session, restriction));
        return new AuthResult(access.Token, access.ExpiresAt, await BuildAuthUserAsync(user, roles, session.FacilityId, session.DeviceId, restriction, ct), Restriction: restriction, DraftKey: DraftKeyFor(user, restriction, session), IdleMinutes: (int)IdleLimit(session).TotalMinutes);
    }

    public async Task<Result> DisableMfaAsync(MfaDisableRequest request, CancellationToken ct)
    {
        var (user, session) = await CurrentUserAndSessionAsync(ct);
        if (user?.PasswordHash is null || session is null)
        {
            return SessionEnded;
        }

        if (RequiresMfa(user, RoleNames(user)))
        {
            return Error.Forbidden("auth.mfa_required", "Your account requires two-step verification.");
        }

        if (!await PasswordConfirmedAsync(user, request.Password, ct))
        {
            return Error.Field("password", "Password is incorrect.");
        }

        var now = time.GetUtcNow();
        user.MfaEnabled = false;
        user.MfaSecret = null;
        user.MfaLastTimeStep = null;

        // Whoever turned it off may not be the account's owner: end the account's other sessions (ASVS V7.4.3).
        var others = await EndSessionsAsync(OtherSessionsOf(user, session), "mfa_disabled", now, ct);
        audit.Add(new AuditEntry(AuditCategories.Security, "auth.mfa_disabled", "Two-step verification disabled") { UserId = user.Id, Severity = AuditSeverity.Warning });
        CredentialNotices.QueueEmail(notifications, user, CredentialNotices.MfaDisabled, now);
        await db.SaveChangesAsync(ct);
        InvalidateAll(others);
        await CredentialNotices.SendInAppAsync(notifications, user, CredentialNotices.MfaDisabled, ct);
        return Result.Success();
    }

    // ---------------------------------------------------------------- sessions

    /// <summary>The signed-in user's sessions that are still open: not ended, expired or left idle too long.</summary>
    public async Task<IReadOnlyList<SessionInfo>> ListSessionsAsync(CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId)
        {
            return [];
        }

        var now = time.GetUtcNow();
        var sessions = (await db.Set<UserSession>()
                .Where(s => s.UserId == userId && s.RevokedAt == null && s.ExpiresAt > now)
                .ToListAsync(ct))
            .Where(s => IsOpen(s, now))
            .OrderByDescending(s => s.LastActiveAt)
            .ToList();
        var deviceIds = sessions.Where(s => s.DeviceId != null).Select(s => s.DeviceId!.Value).Distinct().ToList();
        var devices = await db.Set<Device>().Where(d => deviceIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Name, ct);

        return sessions.Select(s => new SessionInfo(
            s.Id, s.ClientType, s.CreatedAt, s.LastActiveAt, s.ExpiresAt, s.IpAddress, s.UserAgent,
            s.DeviceId is { } d && devices.TryGetValue(d, out var name) ? name : null,
            s.Id == currentUser.SessionId,
            s.LockedAt is not null)).ToList();
    }

    /// <summary>
    /// Checks the signed-in user's password again before a sensitive action elsewhere, such as making a new backup recovery
    /// key, which is shown on screen.
    /// </summary>
    public async Task<Result> ConfirmPasswordAsync(ReauthenticateRequest request, CancellationToken ct)
    {
        var (user, _) = await CurrentUserAndSessionAsync(ct);
        if (user is null)
        {
            return SessionEnded;
        }

        return await PasswordConfirmedAsync(user, request.Password, ct) ? Result.Success() : Error.Field("password", "Password is incorrect.");
    }

    /// <summary>Signs out one of the user's sessions, once the password is given again (ASVS V7.5.2).</summary>
    public async Task<Result> EndSessionAsync(Guid sessionId, ReauthenticateRequest request, CancellationToken ct)
    {
        var (user, _) = await CurrentUserAndSessionAsync(ct);
        if (user is null)
        {
            return SessionEnded;
        }

        if (!await PasswordConfirmedAsync(user, request.Password, ct))
        {
            return Error.Field("password", "Password is incorrect.");
        }

        var target = db.Set<UserSession>().Where(s => s.Id == sessionId && s.UserId == user.Id);
        if (!await target.AnyAsync(ct))
        {
            return Error.NotFound("Session", sessionId);
        }

        var ended = await EndSessionsAsync(target, "ended_by_user", time.GetUtcNow(), ct);
        audit.Add(new AuditEntry(AuditCategories.Auth, "auth.session_ended", "Signed out one of their sessions") { UserId = user.Id, UserName = user.UserName });
        await db.SaveChangesAsync(ct);
        InvalidateAll(ended);
        return Result.Success();
    }

    /// <summary>Signs out every other session of the user ("sign out everywhere else"), once the password is given again.</summary>
    public async Task<Result<SessionsEnded>> EndOtherSessionsAsync(ReauthenticateRequest request, CancellationToken ct)
    {
        var (user, session) = await CurrentUserAndSessionAsync(ct);
        if (user is null || session is null)
        {
            return SessionEnded;
        }

        if (!await PasswordConfirmedAsync(user, request.Password, ct))
        {
            return Error.Field("password", "Password is incorrect.");
        }

        var ended = await EndSessionsAsync(OtherSessionsOf(user, session), "ended_by_user", time.GetUtcNow(), ct);
        audit.Add(new AuditEntry(AuditCategories.Security, "auth.other_sessions_ended", $"Signed out everywhere else ({ended.Count} session(s))")
        {
            UserId = user.Id,
            UserName = user.UserName,
        });
        await db.SaveChangesAsync(ct);
        InvalidateAll(ended);
        return new SessionsEnded(ended.Count);
    }

    /// <summary>
    /// Signs out everybody, staff and patients, except the administrator's own session: for a suspected break-in, or
    /// after a leaked password list (ASVS V7.4.5). The administrator's password is asked again first.
    /// </summary>
    public async Task<Result<SessionsEnded>> EndAllSessionsAsync(ReauthenticateRequest request, CancellationToken ct)
    {
        var (user, session) = await CurrentUserAndSessionAsync(ct);
        if (user is null || session is null)
        {
            return SessionEnded;
        }

        if (!await PasswordConfirmedAsync(user, request.Password, ct))
        {
            return Error.Field("password", "Password is incorrect.");
        }

        var now = time.GetUtcNow();
        var ended = await EndSessionsAsync(db.Set<UserSession>().Where(s => s.Id != session.Id && s.ExpiresAt > now), "ended_by_administrator", now, ct);
        audit.Add(new AuditEntry(AuditCategories.Security, "auth.all_sessions_ended", $"Signed out everybody else: {ended.Count} session(s) ended")
        {
            UserId = user.Id,
            UserName = user.UserName,
            Severity = AuditSeverity.Critical,
        });
        await db.SaveChangesAsync(ct);
        InvalidateAll(ended);
        return new SessionsEnded(ended.Count);
    }

    // ---------------------------------------------------------------- helpers

    private async Task<Result<AuthResult>> IssueSessionAsync(
        User user,
        IReadOnlyList<string> roles,
        Facility? facility,
        Guid? deviceId,
        string clientType,
        string? restriction,
        HttpContext http,
        CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var session = new UserSession
        {
            UserId = user.Id,
            FacilityId = facility?.Id,
            DeviceId = deviceId,
            ClientType = clientType,
            CreatedAt = now,
            LastSeenAt = now,
            LastActiveAt = now,
            ExpiresAt = now.AddHours(Security.SessionHours),
            IpAddress = http.Connection.RemoteIpAddress?.ToString(),
            UserAgent = Truncate(http.Request.Headers.UserAgent.ToString(), 512),
        };
        db.Add(session);
        var refresh = CreateRefreshToken(session, now);
        var ended = await EnforceSessionLimitAsync(user, session, now, ct);

        user.FailedLoginCount = 0;
        user.LastFailedLoginAt = null;
        user.LockoutEndsAt = null;
        user.LastLoginAt = now;
        audit.Add(new AuditEntry(AuditCategories.Auth, "auth.login", $"Signed in ({clientType})") { UserId = user.Id, UserName = user.UserName });
        await db.SaveChangesAsync(ct);
        InvalidateAll(ended);

        SetRefreshCookie(http, clientType, refresh.Raw, refresh.Entity.ExpiresAt);
        var access = tokens.CreateAccessToken(Subject(user, roles, session, restriction));
        return new AuthResult(access.Token, access.ExpiresAt, await BuildAuthUserAsync(user, roles, facility?.Id, deviceId, restriction, ct), Restriction: restriction, DraftKey: DraftKeyFor(user, restriction, session), IdleMinutes: (int)IdleLimit(session).TotalMinutes);
    }

    private (string Raw, RefreshToken Entity) CreateRefreshToken(UserSession session, DateTimeOffset now)
    {
        var raw = SecretTokens.NewOpaqueToken();
        var idleExpiry = now + IdleLimit(session);
        var entity = new RefreshToken
        {
            SessionId = session.Id,
            TokenHash = SecretTokens.Hash(raw),
            CreatedAt = now,
            ExpiresAt = idleExpiry < session.ExpiresAt ? idleExpiry : session.ExpiresAt,
        };
        db.Add(entity);
        return (raw, entity);
    }

    /// <remarks>
    /// The token names the roles in use (<see cref="RolesInUse"/>), what the person works as now. Nothing is allowed by a
    /// role's name: permissions are read on the server for every request (<see cref="IPermissionService"/>).
    /// </remarks>
    private static AccessTokenSubject Subject(User user, IReadOnlyList<string> roles, UserSession session, string? restriction) => new(
        user.Id,
        user.UserName,
        user.DisplayName,
        user.Type == UserType.Patient ? HcClaims.PatientType : HcClaims.StaffType,
        session.Id,
        session.FacilityId,
        session.DeviceId,
        user.PractitionerId,
        user.PatientId,
        RolesInUse(user, roles),
        restriction,
        session.ClientType == ExecutiveClient ? ExecutiveClient : null);

    private async Task<AuthUser> BuildAuthUserAsync(User user, IReadOnlyList<string> roles, Guid? facilityId, Guid? deviceId, string? restriction, CancellationToken ct)
    {
        // A locked session's screens stay as they were behind the lock screen, so its user keeps the permissions; the
        // server refuses the requests themselves (SessionLock).
        var held = restriction is null or RestrictionLocked ? await permissions.GetPermissionsAsync(user.Id, ct) : new HashSet<string>();

        // The app is given what the server allows the session: administration only on an enrolled workstation or tablet
        // (SRS SEC-08).
        var granted = held.Any(PlatformPermissions.IsAdministrative) && await administrationDesktops.RequiredAsync(ct)
                      && !await administrationDesktops.AdministersFromAsync(deviceId, ct)
            ? AdministrationOnDesktop.Elsewhere(held, permissionRegistry, firstEnrolment: !await administrationDesktops.EnrolledAsync(ct))
            : held;
        var facilities = await AllowedFacilitiesAsync(user, roles, ct);

        return new AuthUser(
            user.Id,
            user.UserName,
            user.DisplayName,
            user.Type.ToString().ToLowerInvariant(),
            facilityId,
            facilities.FirstOrDefault(f => f.Id == facilityId)?.Name,
            user.PractitionerId,
            user.PatientId,
            RolesInUse(user, roles),
            granted,
            facilities,
            user.MfaEnabled,
            user.PinHash is not null,
            user.MustChangePassword,
            restriction,
            user.MustChangePassword && user.PasswordBreachedAt is not null,
            user.Type == UserType.Staff && await BiometricUnlockAllowedAsync(facilityId, ct),
            held.Any(p => PlatformPermissions.IsAdministrative(p) && !granted.Contains(p)));
    }

    /// <summary>
    /// Whether the facility lets staff unlock the lock screen with a device's Windows Hello, fingerprint or face (the
    /// <see cref="BiometricUnlockSetting"/>: off unless an administrator set it to true, for the hospital or the facility).
    /// </summary>
    internal async Task<bool> BiometricUnlockAllowedAsync(Guid? facilityId, CancellationToken ct) =>
        await settings.GetAsync<JsonElement?>(BiometricUnlockSetting, facilityId, ct) switch
        {
            { ValueKind: JsonValueKind.True } => true,
            { ValueKind: JsonValueKind.String } text => string.Equals(text.GetString()?.Trim(), "true", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };

    /// <summary>The facilities' names and legal names, refused in passwords (ASVS V6.2.11).</summary>
    internal static async Task<List<string?>> FacilityNamesAsync(HospitalDbContext db, CancellationToken ct) =>
        (await db.Set<Facility>().IgnoreQueryFilters().Select(f => new { f.Name, f.LegalName }).ToListAsync(ct))
            .SelectMany(f => new[] { f.Name, f.LegalName })
            .ToList();

    private async Task<List<FacilityOption>> AllowedFacilitiesAsync(User user, IReadOnlyList<string> roles, CancellationToken ct)
    {
        // Patients act only on their own records, never in a facility's name (a facility session would, for one, receive
        // the facility's live events).
        if (user.Type == UserType.Patient)
        {
            return [];
        }

        // Every facility only for a user given all of them (and a Super Administrator); otherwise those given, and with
        // none, none.
        var query = db.Set<Facility>().Where(f => f.IsActive);
        if (!roles.Contains(SystemRoles.SuperAdmin) && !user.AllFacilities)
        {
            var ids = user.Facilities.Select(f => f.FacilityId).ToList();
            query = query.Where(f => ids.Contains(f.Id));
        }

        return await query.OrderBy(f => f.Name).Select(f => new FacilityOption(f.Id, f.Code, f.Name)).ToListAsync(ct);
    }

    private async Task<Result<Facility?>> ResolveFacilityAsync(User user, IReadOnlyList<string> roles, Guid? requested, CancellationToken ct)
    {
        var allowed = await AllowedFacilitiesAsync(user, roles, ct);
        if (allowed.Count == 0)
        {
            // A session without a facility is not limited to one: the facility filter is off without it. So a member of
            // staff given no facility (an empty list is none) does not sign in, rather than reading every facility's
            // records. A Super Administrator of a hospital with no facility yet signs in to set one up.
            return user.Type == UserType.Patient || roles.Contains(SystemRoles.SuperAdmin) ? Result<Facility?>.Ok(null) : NoFacility;
        }

        var targetId = requested ?? user.DefaultFacilityId ?? allowed[0].Id;
        if (allowed.All(f => f.Id != targetId))
        {
            if (requested is not null)
            {
                return Error.Forbidden("auth.facility_denied", "You do not have access to that facility.");
            }

            targetId = allowed[0].Id;
        }

        return await db.Set<Facility>().FirstOrDefaultAsync(f => f.Id == targetId, ct);
    }

    private async Task<Guid?> VerifyDeviceAsync(Guid? deviceId, string? secret, CancellationToken ct)
    {
        if (deviceId is not { } id || string.IsNullOrEmpty(secret))
        {
            return null;
        }

        // Only an HC360 Desktop installation counts: a lab agent's credential never satisfies the enrolled-device rule.
        var device = await db.Set<Device>().FirstOrDefaultAsync(d => d.Id == id && !d.IsRevoked, ct);
        var matches = device is not null && SecretTokens.FixedTimeEquals(device.SecretHash, SecretTokens.Hash(secret));
        return matches && device!.Kind.IsDesktop() ? device.Id : null;
    }

    private bool VerifyTotp(User user, string? code, out long timeStep)
    {
        timeStep = 0;
        if (user.MfaSecret is null || string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        var secret = protector.Unprotect(user.MfaSecret)!;
        var totp = new Totp(Base32Encoding.ToBytes(secret));
        var ok = totp.VerifyTotp(time.GetUtcNow().UtcDateTime, code.Trim(), out timeStep, VerificationWindow.RfcSpecifiedNetworkDelay);
        return ok && timeStep > (user.MfaLastTimeStep ?? 0);
    }

    private string? RestrictionFor(User user, IReadOnlyList<string> roles) =>
        user.MustChangePassword ? RestrictionPasswordChange
        : RequiresMfa(user, roles) && !user.MfaEnabled ? RestrictionMfaSetup
        : null;

    /// <summary>The account must change its password or set up two-step verification before anything else.</summary>
    internal bool IsRestricted(User user) => RestrictionFor(user, RoleNames(user)) is not null;

    /// <summary>The account's restriction, else the session's lock.</summary>
    private string? RestrictionFor(User user, IReadOnlyList<string> roles, UserSession session) =>
        RestrictionFor(user, roles) ?? (session.LockedAt is null ? null : RestrictionLocked);

    /// <summary>
    /// The key the staff app encrypts this user's drafts with on the computer (SRS DED-10, audit P10). It is the same in
    /// each of the user's sessions, so a draft typed before a crash or an outage opens again once they sign in again, and
    /// only the server can make it: someone else signed in on the same Windows account is given their own. None while
    /// the session may not be used (<paramref name="restriction"/>), nor to the executive dashboard, which keeps no drafts
    /// and runs on computers and phones outside the hospital.
    /// </summary>
    private string? DraftKeyFor(User user, string? restriction, UserSession session) =>
        restriction is null && session.ClientType != ExecutiveClient
            ? Convert.ToBase64String(HMACSHA256.HashData(protector.DeriveKey("draft-keys"), user.Id.ToByteArray()))
            : null;

    private bool RequiresMfa(User user, IReadOnlyList<string> roles) =>
        SignInPolicy.RequiresMfa(Security, roles, user.Roles.SelectMany(r => r.Role?.Permissions ?? []).Select(p => p.Permission));

    /// <summary>
    /// Checks the password a signed-in user gives again to confirm an action: changing it, setting a PIN, two-step
    /// verification, signing out sessions, key and backup actions. A wrong one counts against the account as at sign-in,
    /// because whoever guesses here holds a session, say on a workstation left signed in, but not the password. While the
    /// account is locked no password is accepted, so the lock stops guessing here too (ASVS V6.3.1).
    /// </summary>
    private async Task<bool> PasswordConfirmedAsync(User user, string? password, CancellationToken ct)
    {
        if (user.PasswordHash is null || string.IsNullOrEmpty(password))
        {
            return false;
        }

        var matches = hashing.Verify(user.PasswordHash, password).Succeeded;
        var now = time.GetUtcNow();

        // As at sign-in: attempts sent at once are counted one at a time under the account's row lock.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAndReloadAsync(user, ct);
        if (user.LockoutEndsAt > now)
        {
            await AuditLockedAsync(user, "Password given to confirm an action while locked", ct);
            return false;
        }

        if (matches)
        {
            if (user.FailedLoginCount > 0)
            {
                user.FailedLoginCount = 0;
                user.LastFailedLoginAt = null;
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }

            return true;
        }

        var locked = SignInPolicy.RecordFailure(Security, user, now);
        audit.Add(new AuditEntry(AuditCategories.Auth, "auth.reauthentication_failed", "Wrong password given to confirm an action")
        {
            UserId = user.Id,
            UserName = user.UserName,
            Severity = locked ? AuditSeverity.Critical : AuditSeverity.Warning,
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return false;
    }

    /// <summary>
    /// Whether sessions of <paramref name="clientType"/> lock: the staff app's (browser and HC360 Desktop) do; the patient
    /// portal's and the executive dashboard's end after a quiet spell instead.
    /// </summary>
    internal static bool LocksScreen(string clientType) => clientType is not (PortalClient or ExecutiveClient);

    private static bool LocksScreen(UserSession session) => LocksScreen(session.ClientType);

    /// <summary>How long a session may go unused before it ends.</summary>
    private TimeSpan IdleLimit(UserSession session) => TimeSpan.FromMinutes(session.ClientType switch
    {
        PortalClient => Security.PortalSessionIdleMinutes,
        ExecutiveClient => options.Value.ExecutiveDashboard.SessionIdleMinutes,
        _ => Security.SessionIdleMinutes,
    });

    /// <summary>
    /// Whether a role gives the account the executive dashboard by name (<see cref="PlatformPermissions.ExecutiveDashboard"/>).
    /// A Super Admin's right to everything is not enough: the account that can do most, whose name is the first an attacker
    /// tries, is neither signed in to nor locked from the internet unless the hospital gives it the dashboard as well.
    /// </summary>
    private async Task<bool> IsGivenExecutiveDashboardAsync(User user, CancellationToken ct) =>
        user.Type == UserType.Staff && (await permissions.GetPermissionsAsync(user.Id, ct)).Contains(PlatformPermissions.ExecutiveDashboard);

    /// <summary>
    /// Why the account may not use the executive dashboard now, or null when it may: it must be given the dashboard
    /// (<see cref="IsGivenExecutiveDashboardAsync"/>), have two-step verification on, as every sign-in there asks for a code,
    /// and need no new password, which is chosen at the hospital.
    /// </summary>
    private async Task<(Error Error, string Reason)?> ExecutiveRefusalAsync(User user, CancellationToken ct)
    {
        if (!await IsGivenExecutiveDashboardAsync(user, ct))
        {
            return (InvalidCredentials, ExecutiveNotGiven);
        }

        if (!user.MfaEnabled)
        {
            return (ExecutiveMfaRequired, "the account has no two-step verification, which every sign-in there asks for");
        }

        return user.MustChangePassword ? (ExecutivePasswordChange, "the account must change its password first, at the hospital") : null;
    }

    /// <summary>Not ended, expired, or left unused past the idle limit (which the next refresh would end).</summary>
    private bool IsOpen(UserSession session, DateTimeOffset now) =>
        session.RevokedAt is null && session.ExpiresAt > now && now - session.LastActiveAt <= IdleLimit(session);

    /// <summary>
    /// Takes the app's report of when someone last used it (<see cref="IdleHeader"/>); it can only move forward. A page
    /// that has just opened and knows of no use reports none (<see cref="NoUseReported"/>), and anything else that is not
    /// a number of seconds counts the same: opening a page is no use. Answers whether the report was one of use: false
    /// for none, which locks a staff session where the idle lock is on (<see cref="RefreshAsync"/>). An app that sends no
    /// report at all, still open from before the server learned to read it, counts each refresh as use, as it did then,
    /// until the page is reloaded. A client could claim use either way, so this weakens nothing: the idle lock is there
    /// for a workstation left unattended, which runs the hospital's own app.
    /// </summary>
    private static bool RecordActivity(UserSession session, HttpContext http, DateTimeOffset now)
    {
        DateTimeOffset activeAt;
        if (!http.Request.Headers.TryGetValue(IdleHeader, out var reported))
        {
            activeAt = now;
        }
        else if (int.TryParse(reported.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var idleSeconds))
        {
            activeAt = now - TimeSpan.FromSeconds(idleSeconds);
        }
        else
        {
            return false;
        }

        if (activeAt > session.LastActiveAt)
        {
            session.LastActiveAt = activeAt;
        }

        return true;
    }

    /// <summary>
    /// Keeps a portal account on its patient while that record is still one the account is shown on its own number, and
    /// once it is not (its number moved to another, or another patient now shares the number of a record in a protected
    /// category), points it at the patient the number finds now if the account is shown that one, else at the earliest
    /// record it is shown, else at none (<see cref="PortalAccountPatient.FollowAsync"/>). So the tokens it is given name no
    /// record that is no longer its to see (the <c>pat</c> claim the real-time topics read), and an older record on a shared
    /// number verified later does not take the account (review ID-6). The account takes the patient's name from the number's
    /// match, or the masked number. Staff accounts are left alone.
    /// </summary>
    private async Task FollowPortalPatientAsync(User user, CancellationToken ct)
    {
        if (user.Type != UserType.Patient || string.IsNullOrEmpty(user.Phone))
        {
            return;
        }

        var account = await PortalAccountPatient.FollowAsync(db, portalAccounts, user.Phone, user.PatientId, ct);
        if (account?.PatientId == user.PatientId)
        {
            return;
        }

        user.PatientId = account?.PatientId;
        user.DisplayName = account is { DisplayName.Length: > 0 } ? account.DisplayName : SharedKernel.Phone.Mask(user.Phone);
    }

    /// <summary>
    /// Saves the end of a session being refreshed, then has every server forget what it cached about it (once committed,
    /// never before), and clears the refresh cookie.
    /// </summary>
    private async Task<Result<AuthResult>> EndedAsync(UserSession session, IDbContextTransaction transaction, HttpContext http, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        sessionValidator.Invalidate(session.Id);
        ClearRefreshCookie(http);
        return SessionEnded;
    }

    /// <summary>
    /// Whether the session may be renewed where it is signed in (<see cref="FacilityGrant.KeepsSession"/>): in a facility its
    /// user may sign in to now, or in none while its user is a Super Administrator.
    /// </summary>
    private async Task<bool> MayRenewWhereSignedInAsync(User user, IReadOnlyList<string> roles, UserSession session, CancellationToken ct)
    {
        var allowed = session.FacilityId is null ? [] : (await AllowedFacilitiesAsync(user, roles, ct)).Select(f => f.Id).ToList();
        return FacilityGrant.KeepsSession(session.FacilityId, everyFacility: false, allowed, superAdministrator: roles.Contains(SystemRoles.SuperAdmin));
    }

    /// <summary>
    /// Ends, and saves, a session its user may no longer renew where it is signed in: in a facility taken away from them
    /// (<see cref="FacilityGrant.FacilityRemovedReason"/>) or out of use (<see cref="FacilityGrant.FacilityInactiveReason"/>),
    /// or in no facility now they are not a Super Administrator (<see cref="FacilityGrant.FacilityRequiredReason"/>: they
    /// must sign in to a facility). Invalidate it next.
    /// </summary>
    private async Task EndOutsideFacilityAsync(UserSession session, User user, DateTimeOffset now, CancellationToken ct)
    {
        string reason, summary;
        if (session.FacilityId is not { } facilityId)
        {
            (reason, summary) = (FacilityGrant.FacilityRequiredReason, "Session ended: it was signed in to no facility, which only a Super Administrator's may be");
        }
        else if (await db.Set<Facility>().AnyAsync(f => f.Id == facilityId && f.IsActive, ct))
        {
            (reason, summary) = (FacilityGrant.FacilityRemovedReason, "Session ended: its facility was taken away from the user");
        }
        else
        {
            (reason, summary) = (FacilityGrant.FacilityInactiveReason, "Session ended: its facility was taken out of use");
        }

        session.RevokedAt = now;
        session.RevokedReason = reason;
        audit.Add(new AuditEntry(AuditCategories.Auth, "auth.session_facility_ended", summary)
        {
            UserId = user.Id,
            UserName = user.UserName,
            EntityType = session.FacilityId is null ? null : nameof(Facility),
            EntityId = session.FacilityId?.ToString(),
        });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Ends a session nobody has used for its idle limit (ASVS V7.3.1); save, then invalidate it.</summary>
    private void EndIdle(UserSession session, User user, DateTimeOffset now)
    {
        session.RevokedAt = now;
        session.RevokedReason = "idle_timeout";
        audit.Add(new AuditEntry(AuditCategories.Auth, "auth.session_idle_ended",
            $"Session ended after {IdleLimit(session).TotalMinutes:0} minutes without use ({session.ClientType})")
        {
            UserId = user.Id,
            UserName = user.UserName,
        });
    }

    private void Lock(UserSession session, User user, DateTimeOffset now, string description)
    {
        session.LockedAt = now;
        audit.Add(new AuditEntry(AuditCategories.Auth, "auth.screen_locked", description) { UserId = user.Id, UserName = user.UserName });
    }

    /// <summary>
    /// The idle lock time of a staff session (the <see cref="IdleLockMinutesSetting"/> of its facility, else the
    /// hospital's), or 0 when it does not lock: a portal or executive dashboard session, or a session that must first
    /// change its password or set up two-step verification (it shows only that screen).
    /// </summary>
    private async Task<int> IdleLockMinutesAsync(User user, IReadOnlyList<string> roles, UserSession session, CancellationToken ct) =>
        LocksScreen(session) && RestrictionFor(user, roles) is null
            ? await IntSettingAsync(IdleLockMinutesSetting, session.FacilityId, DefaultIdleLockMinutes, ct)
            : 0;

    /// <summary>
    /// A staff account may have <see cref="MaxSessionsSetting"/> sessions at once (ASVS V7.1.2): signing in once more
    /// signs out the one used least recently. Returns the sessions it ended, to invalidate once saved.
    /// </summary>
    /// <remarks>
    /// Two sign-ins of one account at once cannot both find room under the limit: each also updates the account's row
    /// (its last sign-in), whose version (xmin) lets only the first commit. The other fails, its new session with it.
    /// </remarks>
    private async Task<List<UserSession>> EnforceSessionLimitAsync(User user, UserSession session, DateTimeOffset now, CancellationToken ct)
    {
        if (user.Type != UserType.Staff || await IntSettingAsync(MaxSessionsSetting, session.FacilityId, DefaultMaxSessions, ct) is not (> 0 and var max))
        {
            return [];
        }

        // The new session is not saved yet, so it is not among these.
        var open = (await db.Set<UserSession>().Where(s => s.UserId == user.Id && s.RevokedAt == null && s.ExpiresAt > now).ToListAsync(ct))
            .Where(s => IsOpen(s, now))
            .OrderBy(s => s.LastActiveAt)
            .ToList();
        var ended = open.Take(open.Count - (max - 1)).ToList();
        foreach (var oldest in ended)
        {
            oldest.RevokedAt = now;
            oldest.RevokedReason = "session_limit";
            audit.Add(new AuditEntry(AuditCategories.Security, "auth.session_limit",
                $"Signed out the session started {oldest.CreatedAt:yyyy-MM-dd HH:mm} UTC ({oldest.ClientType}, {oldest.IpAddress ?? "unknown address"}): " +
                $"the account may have {max} session(s) at once")
            {
                UserId = user.Id,
                UserName = user.UserName,
                Severity = AuditSeverity.Warning,
            });
        }

        return ended;
    }

    /// <summary>A whole-number setting; a value that is not one (or no value) gives the default.</summary>
    private async Task<int> IntSettingAsync(string key, Guid? facilityId, int fallback, CancellationToken ct)
    {
        var value = await settings.GetAsync<JsonElement?>(key, facilityId, ct);
        return value switch
        {
            { ValueKind: JsonValueKind.Number } number when number.TryGetInt32(out var n) => Math.Max(0, n),
            { ValueKind: JsonValueKind.String } text when int.TryParse(text.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) => Math.Max(0, n),
            _ => fallback,
        };
    }

    private IQueryable<UserSession> OtherSessionsOf(User user, UserSession session) =>
        db.Set<UserSession>().Where(s => s.UserId == user.Id && s.Id != session.Id);

    /// <summary>Ends the sessions not ended yet; save, then <see cref="InvalidateAll"/>, so their tokens stop at once.</summary>
    private static async Task<List<UserSession>> EndSessionsAsync(IQueryable<UserSession> sessions, string reason, DateTimeOffset now, CancellationToken ct)
    {
        var open = await sessions.Where(s => s.RevokedAt == null).ToListAsync(ct);
        foreach (var session in open)
        {
            session.RevokedAt = now;
            session.RevokedReason = reason;
        }

        return open;
    }

    private void InvalidateAll(IEnumerable<UserSession> sessions)
    {
        foreach (var session in sessions)
        {
            sessionValidator.Invalidate(session.Id);
        }
    }

    /// <summary>The signed-in user and their session, while it has not ended; nulls otherwise.</summary>
    internal async Task<(User? User, UserSession? Session)> CurrentUserAndSessionAsync(CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId || currentUser.SessionId is not { } sessionId)
        {
            return (null, null);
        }

        var user = await LoadUserAsync(u => u.Id == userId, ct);
        var session = await db.Set<UserSession>().FirstOrDefaultAsync(s => s.Id == sessionId && s.RevokedAt == null, ct);
        return (user, session);
    }

    private Task<User?> LoadUserAsync(System.Linq.Expressions.Expression<Func<User, bool>> predicate, CancellationToken ct) =>
        db.Set<User>()
            .Include(u => u.Roles).ThenInclude(r => r.Role!).ThenInclude(r => r.Permissions)
            .Include(u => u.Facilities)
            .AsSplitQuery()
            .FirstOrDefaultAsync(predicate, ct);

    /// <summary>
    /// Locks the account's row until the caller's transaction ends, then reads the account again: it now shows every
    /// failure counted, and every lock set, by attempts that got there first. The lock is the one an update takes, so
    /// rows that refer to the account by foreign key, such as its roles, can still be written meanwhile.
    /// </summary>
    private async Task LockAndReloadAsync(User user, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM identity.users WHERE id = {user.Id} FOR NO KEY UPDATE", ct);
        await db.Entry(user).ReloadAsync(ct);
    }

    private Task AuditLockedAsync(User user, string summary, CancellationToken ct) =>
        audit.WriteAsync(new AuditEntry(AuditCategories.Auth, "auth.login_locked", summary)
        {
            UserId = user.Id,
            UserName = user.UserName,
            Severity = AuditSeverity.Warning,
        }, ct);

    /// <summary>
    /// Every role the account holds, in use or not: what a role requires of its holders (two-step verification, signing in
    /// from an enrolled workstation, its idle lock) still applies while it is turned off (<see cref="Role.IsActive"/>).
    /// </summary>
    private static List<string> RoleNames(User user) => user.Roles.Where(r => r.Role is not null).Select(r => r.Role!.Name).ToList();

    /// <summary>
    /// Of <paramref name="roles"/> (<see cref="RoleNames"/>), those in use: what the token and the apps say the person
    /// works as. A role turned off gives nothing, so it is not shown as one of theirs.
    /// </summary>
    private static List<string> RolesInUse(User user, IReadOnlyList<string> roles)
    {
        var off = user.Roles.Where(r => r.Role is { IsActive: false }).Select(r => r.Role!.Name).ToHashSet(StringComparer.Ordinal);
        return off.Count == 0 ? [.. roles] : [.. roles.Where(r => !off.Contains(r))];
    }

    /// <summary>A request to the patient portal's address, which refreshes and signs out the portal's own sessions.</summary>
    internal static bool IsPortalRequest(HttpRequest request) => ClientTypeOf(request.HttpContext) == PortalClient;

    /// <summary>
    /// The app a request comes from. The portal and the executive dashboard are told by the address the request came to,
    /// not by what the request says (ASVS V3.5.4): browsers send the staff app's cookie to the portal's address too, and
    /// script on a portal page must not be able to present it as the staff app. Nothing on the staff app's address is the
    /// portal or the executive dashboard either.
    /// </summary>
    private static string ClientTypeOf(HttpContext http) => Listeners.Of(http) switch
    {
        Listener.Portal => PortalClient,
        Listener.Executive => ExecutiveClient,
        _ => http.Request.Headers[ClientHeader].ToString() == "desktop" ? "desktop" : "web",
    };

    /// <summary>The refresh cookie of an app: the portal's, the executive dashboard's, or the staff app's (browser and HC360 Desktop).</summary>
    internal static string RefreshCookieFor(string clientType) => clientType switch
    {
        PortalClient => PortalRefreshCookieName,
        ExecutiveClient => ExecutiveRefreshCookieName,
        _ => RefreshCookieName,
    };

    private static void SetRefreshCookie(HttpContext http, string clientType, string token, DateTimeOffset expires) =>
        http.Response.Cookies.Append(RefreshCookieFor(clientType), token, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            Path = RefreshCookiePath,
            Expires = expires,
            IsEssential = true,
        });

    /// <summary>Clears the refresh cookie of the given app, by default the app that sent the request.</summary>
    private static void ClearRefreshCookie(HttpContext http, string? clientType = null) =>
        http.Response.Cookies.Delete(RefreshCookieFor(clientType ?? ClientTypeOf(http)), new CookieOptions { Path = RefreshCookiePath, Secure = true, SameSite = SameSiteMode.Strict, HttpOnly = true });

    private static string? Truncate(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}
