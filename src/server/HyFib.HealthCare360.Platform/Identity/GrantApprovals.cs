using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Networking;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Platform.Identity;

/// <summary>Roles and facilities given to a user, and the user reactivated, as asked for.</summary>
/// <param name="AllFacilities">Every facility given, those added later included (<see cref="User.AllFacilities"/>).</param>
/// <param name="NewAccount">
/// An account just created on a hospital's live server, which nobody can sign in to yet: approved, its temporary password is
/// made and sent to <paramref name="Phone"/> and <paramref name="Email"/>, the account's own mobile number and e-mail address
/// as its creator gave them and the approver saw them (<see cref="GrantApprovals.AskForUserAsync"/>). Nobody is shown it.
/// </param>
public sealed record UserGrantPayload(
    Guid UserId, IReadOnlyList<Guid> RoleIds, IReadOnlyList<Guid> FacilityIds, bool Activate, bool AllFacilities = false, bool NewAccount = false,
    string? Phone = null, string? Email = null);

/// <summary>Permissions added to a role, as asked for.</summary>
public sealed record RoleGrantPayload(Guid RoleId, IReadOnlyList<string> Permissions);

/// <summary>A role turned off, turned back on (<see cref="Role.IsActive"/>), as asked for.</summary>
public sealed record RoleActivationPayload(Guid RoleId);

/// <summary>Turning a role back on, waiting for a second administrator: who asked and when.</summary>
public sealed record PendingRoleActivation(Guid ApprovalId, string RequestedBy, DateTimeOffset RequestedAt);

/// <summary>Access asked for a user, waiting for a second administrator: what it gives, who asked and when.</summary>
public sealed record PendingUserGrant(
    Guid ApprovalId, IReadOnlyList<Guid> RoleIds, IReadOnlyList<Guid> FacilityIds, bool Activate, string RequestedBy, DateTimeOffset RequestedAt,
    bool AllFacilities = false);

/// <summary>Permissions asked for a role, waiting for a second administrator.</summary>
public sealed record PendingRoleGrant(Guid ApprovalId, IReadOnlyList<string> Permissions, string RequestedBy, DateTimeOffset RequestedAt);

/// <summary>What happens to access an administrator gives (<see cref="GrantApprovals.DecideAsync"/>).</summary>
public enum GrantDecision
{
    /// <summary>It waits for another person who may approve grants.</summary>
    Ask,

    /// <summary>
    /// Given at once by an administrator who may approve grants, a hospital administrator or a Super Administrator: they
    /// give users and roles access alone (<see cref="GrantApprovals.DecideAccessAsync"/>).
    /// </summary>
    GiveByAdministrator,

    /// <summary>Given at once: the hospital has never had two people who may approve grants (setting up).</summary>
    GiveBeforeSecondApprover,

    /// <summary>Given at once by a Super Administrator when nobody else may approve it (break-glass), audited as critical.</summary>
    GiveBreakGlass,
}

/// <summary>Whether this installation has ever had two people who may approve grants. Once it has, it always has.</summary>
internal sealed class GrantLatch
{
    public bool IsSet { get; set; }
}

/// <summary>
/// Who gives access. An administrator who holds <see cref="PlatformPermissions.GrantsApprove"/> (hospital administrators by
/// default) or all-access (the Super Administrator) gives it alone: roles or facilities added to a user (all facilities
/// among them), a new user's included, a user reactivated, permissions added to a role, a role turned back on
/// (<see cref="DecideAccessAsync"/>). It is given at once and audited (<see cref="AloneAction"/>). Two things still wait for
/// a second person who may approve grants: access such an administrator gives themselves (their own account, or a role they
/// hold), and access given by someone who manages users or roles without the permission to approve grants. What narrows
/// access (roles, facilities or permissions taken away, a user deactivated, a role turned off) applies at once.
/// <para>
/// What waits, and the changes to accounts, practitioners and administration desktops (<see cref="AccountApprovals"/>,
/// <see cref="DeviceEnrollmentApprovals"/>), go by <see cref="DecideAsync"/>. A hospital setting up has one person who may
/// approve: until it has had two, they are made at once and audited so. Once it has had two (a one-way latch,
/// <see cref="LatchAction"/> in the audit trail), one nobody else can approve is refused, except to a Super
/// Administrator, for whom it is made at once as a break-glass and audited as critical. Nobody approves access given to
/// themselves, nor gives it to themselves alone. Someone who may approve grants but not this one (the account it changes,
/// or someone who holds the role it changes) is not waited for: when only such people are left, the grant is refused at
/// once, never given alone, rather than left waiting for someone who can never approve it. Each request names who may
/// approve it and when they last signed in, so the one who asked knows whom to ask.
/// </para>
/// </summary>
internal sealed class GrantApprovals(
    HospitalDbContext db, ICurrentUser current, IPermissionService permissions, PermissionRegistry registry, IAuditLogger audit, IApprovals approvals,
    GrantLatch latch, PasswordHashing hashing, INotificationService notifications, ISessionValidator sessions, IOptions<PlatformOptions> platform,
    ISettingsService settings, TimeProvider time)
{
    /// <summary>The audit entry of a new account's temporary password, sent once its access is approved.</summary>
    public const string NewAccountPasswordAction = "user.temporary_password_sent";

    public const string UserGrantKind = "identity.user_grant";
    public const string RoleGrantKind = "identity.role_grant";

    /// <summary>A role turned off, turned back on: a kind of its own, so it can wait beside permissions asked for the role.</summary>
    public const string RoleActivationKind = "identity.role_activation";

    /// <summary>The audit entry of a role turned back on.</summary>
    public const string RoleReactivatedAction = "role.reactivated";

    /// <summary>The audit entry written once, when the hospital first has two people who may approve grants.</summary>
    public const string LatchAction = "access.two_approvers";

    /// <summary>The audit entry of a request closed because what it asks was given while it waited.</summary>
    public const string OvertakenAction = "approval.overtaken";

    /// <summary>The audit entry of access given without a second person.</summary>
    public const string AloneAction = "access.granted_alone";

    /// <summary>Refused: access given to oneself with nobody else to approve it, or approved by the person it is given to.</summary>
    public const string SelfGrantCode = "access.self_grant";

    /// <summary>Refused: nobody else may approve the grant, and the one giving it is not a Super Administrator.</summary>
    public const string NoSecondApproverCode = "access.no_second_approver";

    /// <summary>System health's warning once the hospital has had two people who may approve grants and has fewer now.</summary>
    public const string OneApproverCode = "access.one_approver";

    /// <summary>
    /// Refused: the only others who may approve grants may not approve this one (it is their own account, or a role they
    /// hold), so it would wait for nobody.
    /// </summary>
    public const string ConflictedApproverCode = "access.approvers_conflicted";

    /// <summary>System health's warning when fewer than two of the people who may approve grants have signed in lately.</summary>
    public const string ApproversAwayCode = "access.approvers_away";

    /// <summary>The request's detail naming who may approve it.</summary>
    public const string WhoMayApproveLabel = "Who may approve it";

    /// <summary>How long without signing in before an approver counts as away (System health, and the request's names).</summary>
    public static readonly TimeSpan ApproverAwayAfter = TimeSpan.FromDays(30);

    /// <summary>How many approvers a request names; the rest are counted.</summary>
    internal const int ApproversNamed = 8;

    /// <summary>How long System health says a break-glass grant was made.</summary>
    public static readonly TimeSpan BreakGlassShown = TimeSpan.FromDays(1);

    private const string NoReason = "No reason given.";

    /// <summary>
    /// Whether access the signed-in administrator gives waits for a second person, is given at once, or is refused.
    /// <paramref name="self"/>: it widens their own access (their own account, or a role they hold).
    /// <paramref name="administrative"/>: the administrative permissions it gives, which only someone who holds them may
    /// approve (as only someone who holds them may give them).
    /// <paramref name="cannotApprove"/>: who would be refused approving it however much they hold, as it gives them access
    /// (the account it changes, or those who hold the role it changes): the grant does not wait for them.
    /// </summary>
    public async Task<Result<GrantDecision>> DecideAsync(
        bool self, IReadOnlyCollection<string> administrative, CancellationToken ct, IReadOnlyCollection<Guid>? cannotApprove = null)
    {
        var (mayApprove, maker, latched, makerHoldsAll) = await ApproversNowAsync(administrative, ct);
        return Decide(mayApprove, maker, self, latched, makerHoldsAll, cannotApprove);
    }

    /// <summary>
    /// Who may approve a grant that gives <paramref name="administrative"/>, who gives it and whether they hold all-access,
    /// and whether the hospital has ever had two people who may approve grants (recorded the first time it has).
    /// </summary>
    private async Task<(List<Guid> MayApprove, Guid Maker, bool Latched, bool MakerHoldsAll)> ApproversNowAsync(
        IReadOnlyCollection<string> administrative, CancellationToken ct)
    {
        var maker = current.UserId ?? Guid.Empty;
        var holdings = await HoldingsAsync(db, ct);
        var latched = await LatchedAsync(Approvers(holdings, []).Count, ct);
        var makerHoldsAll = (await permissions.GetPermissionsAsync(maker, ct)).Contains(PermissionRegistry.Wildcard);
        return (Approvers(holdings, administrative), maker, latched, makerHoldsAll);
    }

    /// <summary>
    /// Whether access given to a user or a role is given at once, waits for a second person, or is refused: given at once by
    /// an administrator who may approve this grant themselves (they hold all-access, or the permission to approve grants and
    /// every administrative permission it gives), unless it widens their own access; decided as <see cref="DecideAsync"/>
    /// has it otherwise. The parameters are that method's.
    /// </summary>
    public async Task<Result<GrantDecision>> DecideAccessAsync(
        bool self, IReadOnlyCollection<string> administrative, CancellationToken ct, IReadOnlyCollection<Guid>? cannotApprove = null)
    {
        var (mayApprove, maker, latched, makerHoldsAll) = await ApproversNowAsync(administrative, ct);
        return DecideAccess(mayApprove, maker, self, latched, makerHoldsAll, cannotApprove);
    }

    /// <summary>The rule <see cref="DecideAccessAsync"/> applies to what it found; the parameters are <see cref="Decide"/>'s.</summary>
    internal static Result<GrantDecision> DecideAccess(
        IReadOnlyCollection<Guid> mayApprove, Guid maker, bool self, bool latched, bool makerHoldsAll, IReadOnlyCollection<Guid>? cannotApprove = null) =>
        !self && mayApprove.Contains(maker)
            ? GrantDecision.GiveByAdministrator
            : Decide(mayApprove, maker, self, latched, makerHoldsAll, cannotApprove);

    /// <summary>Whether the signed-in administrator is one of those who may approve grants, and so gives others access alone.</summary>
    public async Task<bool> MayGiveAloneAsync(CancellationToken ct) =>
        current.UserId is { } maker && Approvers(await HoldingsAsync(db, ct), []).Contains(maker);

    /// <summary>
    /// The rule <see cref="DecideAsync"/> applies to what it found: <paramref name="mayApprove"/>, who may approve this grant
    /// (<see cref="Approvers"/>); <paramref name="maker"/>, who gives it; <paramref name="self"/>, whether it widens the
    /// maker's own access; <paramref name="latched"/>, whether the hospital has ever had two people who may approve grants;
    /// <paramref name="makerHoldsAll"/>, whether the maker holds all-access (a Super Administrator);
    /// <paramref name="cannotApprove"/>, those among them who may not approve this one, as it gives them access. A grant only
    /// they could approve is refused, never given alone: it is not one nobody else may approve, but one nobody else will.
    /// </summary>
    internal static Result<GrantDecision> Decide(
        IReadOnlyCollection<Guid> mayApprove, Guid maker, bool self, bool latched, bool makerHoldsAll, IReadOnlyCollection<Guid>? cannotApprove = null)
    {
        var others = mayApprove.Where(a => a != maker).ToList();
        if (others.Any(a => cannotApprove?.Contains(a) != true))
        {
            return GrantDecision.Ask;
        }

        if (self)
        {
            return Error.Rule(SelfGrantCode,
                "Nobody else may approve access you give yourself. Ask another administrator who may approve grants to give it.");
        }

        if (others.Count > 0)
        {
            return Error.Rule(ConflictedApproverCode,
                "Nobody else may approve this: the other administrators who approve grants are the account it changes, or hold the role it changes, and nobody approves access given to themselves. Give another administrator the permission to approve grants (admin.grants.approve) first, then ask again.");
        }

        if (!latched)
        {
            return GrantDecision.GiveBeforeSecondApprover;
        }

        return makerHoldsAll
            ? GrantDecision.GiveBreakGlass
            : Error.Rule(NoSecondApproverCode,
                "Nobody else may approve this grant now. Ask the Super Administrator to give it, or to let a second administrator approve grants.");
    }

    /// <summary>
    /// Audits access given without a second person, as <paramref name="decision"/> allowed it, with the reason the
    /// administrator gave, if any.
    /// </summary>
    public void AuditGivenAlone(GrantDecision decision, string entityType, Guid entityId, string what, string? reason = null) =>
        audit.Add(new AuditEntry(AuditCategories.Admin, AloneAction, Fit(decision switch
        {
            GrantDecision.GiveBreakGlass => $"Given by a Super Administrator with nobody else to approve it (break-glass): {what}",
            GrantDecision.GiveByAdministrator => $"Given by {Name()}, without a second person: {what}",
            _ => $"Given before the hospital had a second person to approve grants: {what}",
        }, 1000))
        {
            EntityType = entityType,
            EntityId = entityId.ToString(),
            Severity = decision == GrantDecision.GiveBreakGlass ? AuditSeverity.Critical : AuditSeverity.Warning,
            Details = new { breakGlass = decision == GrantDecision.GiveBreakGlass, reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim() },
        });

    /// <summary>
    /// Audits a change to an account, a practitioner's identity or an administration desktop's enrolment made without a
    /// second person (<see cref="AccountApprovals"/>), as <paramref name="decision"/> allowed it: the same entry as access
    /// given alone, so System health counts a break-glass among them.
    /// </summary>
    public void AuditMadeAlone(GrantDecision decision, string entityType, Guid entityId, string what) =>
        audit.Add(new AuditEntry(AuditCategories.Admin, AloneAction, Fit(decision switch
        {
            GrantDecision.GiveBreakGlass => $"Made by a Super Administrator with nobody else to approve it (break-glass): {what}",
            GrantDecision.GiveByAdministrator => $"Made by {Name()}, without a second person: {what}",
            _ => $"Made before the hospital had a second person to approve it: {what}",
        }, 1000))
        {
            EntityType = entityType,
            EntityId = entityId.ToString(),
            Severity = decision == GrantDecision.GiveBreakGlass ? AuditSeverity.Critical : AuditSeverity.Warning,
            Details = new { breakGlass = decision == GrantDecision.GiveBreakGlass },
        });

    /// <summary>
    /// Asks a second person to give <paramref name="user"/> these roles and facilities, or all facilities
    /// (<paramref name="allFacilities"/>), or to reactivate them. For an account just created on a live server
    /// (<paramref name="newAccount"/>), the approver also sees, in full, the mobile number and e-mail address its creator gave,
    /// where its temporary password goes once it is approved: nobody can sign in to the account before, and nobody is shown
    /// the password, so the creator cannot take over the account they made by giving numbers of their own (ID-2).
    /// </summary>
    public async Task<Result<ApprovalRequestDto>> AskForUserAsync(
        User user, IReadOnlyList<Guid> roleIds, IReadOnlyList<Guid> facilityIds, bool allFacilities, bool activate, string? reason, CancellationToken ct,
        bool newAccount = false)
    {
        var roleNames = await db.Set<Role>().IgnoreQueryFilters().Where(r => roleIds.Contains(r.Id)).OrderBy(r => r.Name).Select(r => r.Name).ToListAsync(ct);
        var facilityNames = await db.Set<Facility>().IgnoreQueryFilters().Where(f => facilityIds.Contains(f.Id)).OrderBy(f => f.Name).Select(f => f.Name).ToListAsync(ct);
        var heldIds = user.Roles.Select(r => r.RoleId).ToList();
        var held = await db.Set<Role>().IgnoreQueryFilters().Where(r => heldIds.Contains(r.Id)).OrderBy(r => r.Name).Select(r => r.Name).ToListAsync(ct);

        List<string> parts = [];
        List<ApprovalDetail> details = [new("User", $"{user.DisplayName} ({user.UserName})")];
        if (roleNames.Count > 0)
        {
            parts.Add($"roles {string.Join(", ", roleNames)}");
            details.Add(new("Roles to give", string.Join(", ", roleNames)));
        }

        if (allFacilities)
        {
            parts.Add("all facilities");
            details.Add(new("Facilities to give", "All facilities, those added later included"));
        }
        else if (facilityNames.Count > 0)
        {
            parts.Add($"facilities {string.Join(", ", facilityNames)}");
            details.Add(new("Facilities to give", string.Join(", ", facilityNames)));
        }

        if (activate)
        {
            parts.Add("reactivated");
            details.Add(new("Account", "Reactivated"));
        }

        details.Add(new("Roles held now", held.Count == 0 ? "None" : string.Join(", ", held)));
        // Who may approve it holds what it gives and what the account already holds, as only they may manage the account
        // (ApplyUserGrantAsync): its roles' administrative permissions, active or not, which reactivating also gives back.
        List<string> required = [.. await AdministrativeAsync([.. roleIds.Distinct()], ct), .. await AdministrativeOfUserAsync(user.Id, ct)];
        details.Add(await WhoMayApproveAsync([.. required.Distinct(StringComparer.Ordinal)], [user.Id], ct));
        if (newAccount)
        {
            parts.Add("a new account, its temporary password sent to the mobile number and e-mail address given for it");
            details.Add(new("New account's mobile number", user.Phone ?? "None"));
            details.Add(new("New account's e-mail address", user.Email ?? "None"));
            details.Add(new("What approving does",
                "The new account gets these roles and facilities, and its temporary password is sent to this mobile number and e-mail address: nobody is shown it, you included. Check they are the holder's own."));
        }

        var facility = current.FacilityId ?? user.DefaultFacilityId ?? facilityIds.FirstOrDefault();
        if (facility == Guid.Empty)
        {
            facility = await db.Set<Facility>().OrderBy(f => f.CreatedAt).Select(f => f.Id).FirstOrDefaultAsync(ct);
        }

        return await approvals.RequestAsync(
            UserGrantKind,
            new ApprovalSubject(nameof(User), user.Id, user.Version, facility, null),
            new UserGrantPayload(
                user.Id, [.. roleIds.Distinct()], allFacilities ? [] : [.. facilityIds.Distinct()], activate, allFacilities, newAccount,
                newAccount ? user.Phone : null, newAccount ? user.Email : null),
            $"Access for {user.DisplayName}: {string.Join("; ", parts)}",
            details,
            string.IsNullOrWhiteSpace(reason) ? NoReason : reason,
            ct);
    }

    /// <summary>Asks a second person to add these permissions to <paramref name="role"/>.</summary>
    public async Task<Result<ApprovalRequestDto>> AskForRoleAsync(Role role, IReadOnlyList<string> added, string? reason, CancellationToken ct)
    {
        var holders = await db.Set<UserRole>().CountAsync(ur => ur.RoleId == role.Id, ct);
        var who = await WhoMayApproveAsync([.. added.Where(PlatformPermissions.IsAdministrative)], await HoldersAsync(role.Id, ct), ct);
        var facility = current.FacilityId ?? await db.Set<Facility>().OrderBy(f => f.CreatedAt).Select(f => f.Id).FirstOrDefaultAsync(ct);
        return await approvals.RequestAsync(
            RoleGrantKind,
            new ApprovalSubject(nameof(Role), role.Id, role.Version, facility, null),
            new RoleGrantPayload(role.Id, [.. added.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]),
            $"Permissions for the role {role.Name}: {string.Join(", ", added.Order(StringComparer.Ordinal))}",
            [
                new("Role", role.Name),
                new("Permissions to add", string.Join(", ", added.Order(StringComparer.Ordinal).Select(Describe))),
                new("People holding the role", holders.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                who,
            ],
            string.IsNullOrWhiteSpace(reason) ? NoReason : reason,
            ct);
    }

    /// <summary>Asks a second person to turn <paramref name="role"/> back on, giving everyone who holds it what it holds.</summary>
    public async Task<Result<ApprovalRequestDto>> AskToActivateRoleAsync(Role role, string? reason, CancellationToken ct)
    {
        var holders = await db.Set<UserRole>().CountAsync(ur => ur.RoleId == role.Id, ct);
        var held = await db.Set<RolePermission>().Where(rp => rp.RoleId == role.Id).Select(rp => rp.Permission).OrderBy(p => p).ToListAsync(ct);
        var who = await WhoMayApproveAsync([.. held.Where(PlatformPermissions.IsAdministrative)], await HoldersAsync(role.Id, ct), ct);
        var facility = current.FacilityId ?? await db.Set<Facility>().OrderBy(f => f.CreatedAt).Select(f => f.Id).FirstOrDefaultAsync(ct);
        return await approvals.RequestAsync(
            RoleActivationKind,
            new ApprovalSubject(nameof(Role), role.Id, role.Version, facility, null),
            new RoleActivationPayload(role.Id),
            $"Turn the role {role.Name} back on",
            [
                new("Role", role.Name),
                new("Permissions it gives back", held.Count == 0 ? "None" : string.Join(", ", held.Select(Describe))),
                new("People holding the role", holders.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                who,
            ],
            string.IsNullOrWhiteSpace(reason) ? NoReason : reason,
            ct);
    }

    /// <summary>
    /// Takes the request of this kind waiting on this user or role out of the queue, in the caller's save: what it asks has
    /// just been given by an administrator who gives access alone, so nobody is left to approve it, and approving it later
    /// would do nothing. Audited. Null when none waits (one decided meanwhile stands: the save then finds it changed). The
    /// caller tells the one who asked once it is saved (<see cref="TellOvertakenAsync"/>).
    /// </summary>
    public async Task<ApprovalRequest?> OvertakeAsync(string kind, string subjectType, Guid subjectId, CancellationToken ct)
    {
        if (current.UserId is not { } giver
            || await Pending(kind, subjectType, subjectId).OrderByDescending(r => r.RequestedAt).FirstOrDefaultAsync(ct) is not { } request
            || request.Overtake(giver, Name(), Fit($"Given by {Name()} while it waited, so it needs no approval", 500), time.GetUtcNow()).IsFailure)
        {
            return null;
        }

        audit.Add(new AuditEntry(AuditCategories.Data, OvertakenAction,
            Fit($"{request.Title}: {request.Summary}, asked for by {request.RequestedByName}, was given by {Name()} while it waited for approval", 1000))
        {
            EntityType = nameof(ApprovalRequest),
            EntityId = request.Id.ToString(),
            Severity = AuditSeverity.Warning,
            Details = new { request.Kind, request.SubjectType, request.SubjectId, requestedBy = request.RequestedBy },
        });
        return request;
    }

    /// <summary>Tells the one who asked, unless they gave it themselves, that what they asked for was given.</summary>
    public async Task TellOvertakenAsync(ApprovalRequest? overtaken, CancellationToken ct)
    {
        if (overtaken is not null && overtaken.RequestedBy != current.UserId)
        {
            await notifications.NotifyUsersAsync([overtaken.RequestedBy], $"{overtaken.Title}: done", $"{overtaken.Summary}. {overtaken.Outcome}.",
                $"/approvals/{overtaken.Id}", "approvals", cancellationToken: ct);
        }
    }

    /// <summary>Turning this role back on, while it waits for approval.</summary>
    public async Task<PendingRoleActivation?> PendingActivationAsync(Guid roleId, CancellationToken ct) =>
        await PendingAsync(RoleActivationKind, nameof(Role), roleId, ct) is { } request
            ? new PendingRoleActivation(request.Id, request.RequestedByName, request.RequestedAt)
            : null;

    /// <summary>The grant to this user waiting for approval, if any.</summary>
    public async Task<PendingUserGrant?> PendingForUserAsync(Guid userId, CancellationToken ct)
    {
        if (await PendingAsync(UserGrantKind, nameof(User), userId, ct) is not { } request)
        {
            return null;
        }

        var asked = ApprovalPayload.Read<UserGrantPayload>(request.Payload);
        return new PendingUserGrant(request.Id, asked.RoleIds, asked.FacilityIds, asked.Activate, request.RequestedByName, request.RequestedAt, asked.AllFacilities);
    }

    /// <summary>
    /// Whether this is a new account made on a hospital's live server whose mobile number and e-mail address nobody else has
    /// checked yet: its access was asked for as a new account's (<see cref="UserGrantPayload.NewAccount"/>), and no temporary
    /// password has been sent it since (<see cref="NewAccountPasswordAction"/>). Until one is, only an administrator who may
    /// approve grants has one sent (approving its access, or giving it): a reset is refused, or someone who makes accounts
    /// without that permission, giving numbers of their own, would be sent its password (ID-2).
    /// </summary>
    public async Task<bool> NewAccountUncheckedAsync(Guid userId, CancellationToken ct)
    {
        var asked = await db.Set<ApprovalRequest>().IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.Kind == UserGrantKind && r.SubjectId == userId)
            .Select(r => r.Payload)
            .ToListAsync(ct);
        if (!asked.Any(p => ApprovalPayload.Read<UserGrantPayload>(p).NewAccount))
        {
            return false;
        }

        var entity = userId.ToString();
        return !await db.Set<AuditEvent>().AsNoTracking()
            .AnyAsync(e => e.Category == AuditCategories.Security && e.Action == NewAccountPasswordAction && e.EntityId == entity, ct);
    }

    /// <summary>
    /// Makes an unchecked new account's temporary password and sends it to the account's own mobile number and e-mail address
    /// when its access is given at once, by an administrator who gives access alone, audited.
    /// Returns where it went, masked.
    /// </summary>
    internal Task<IReadOnlyList<string>> SendNewAccountPasswordAloneAsync(User user, GrantDecision decision, CancellationToken ct) =>
        QueueNewAccountPasswordAsync(user,
            to => $"Temporary password of the new account {user.UserName} sent to their {to}, its access given by {current.DisplayName ?? current.UserName} alone",
            new { decision = decision.ToString() }, ct);

    /// <summary>The permissions waiting to be added to this role, if any.</summary>
    public async Task<PendingRoleGrant?> PendingForRoleAsync(Guid roleId, CancellationToken ct)
    {
        if (await PendingAsync(RoleGrantKind, nameof(Role), roleId, ct) is not { } request)
        {
            return null;
        }

        return new PendingRoleGrant(request.Id, ApprovalPayload.Read<RoleGrantPayload>(request.Payload).Permissions, request.RequestedByName, request.RequestedAt);
    }

    /// <summary>
    /// Gives an approved grant to a user, in the approval's transaction. It gives what was asked if it still may be given, by
    /// the person approving it: the user is still a member of staff, still active unless the grant reactivates them, and not
    /// that person; the roles and facilities still exist; and the approver may manage the user and give those roles.
    /// </summary>
    internal async Task<Result<string>> ApplyUserGrantAsync(ApprovalRequest request, CancellationToken ct)
    {
        var asked = ApprovalPayload.Read<UserGrantPayload>(request.Payload);
        if (current.UserId == asked.UserId)
        {
            return Error.Forbidden(SelfGrantCode, "You cannot approve access given to yourself. Another person who may approve grants must decide it.");
        }

        var user = await db.Set<User>().Include(u => u.Roles).Include(u => u.Facilities).AsSplitQuery().FirstOrDefaultAsync(u => u.Id == asked.UserId, ct);
        if (user is null || user.Type != UserType.Staff)
        {
            return Error.Rule("access.user_gone", "The user no longer exists, so nothing was given.");
        }

        if (!user.IsActive && !asked.Activate)
        {
            return Error.Rule("access.user_inactive", $"{user.UserName} was deactivated after this was asked for, so nothing was given.");
        }

        // A new account's temporary password goes where the approver saw it would: changed since, it is asked for again.
        if (asked.NewAccount && (!string.Equals(user.Phone, asked.Phone, StringComparison.Ordinal) || !string.Equals(user.Email, asked.Email, StringComparison.Ordinal)))
        {
            return Error.Rule("approval.stale",
                $"{user.DisplayName}'s mobile number or e-mail address changed after this was asked for, so nothing was given. Ask again, for the account as it is now.");
        }

        if (asked.NewAccount
            && await CredentialNotices.NewAccountUnreachableAsync(settings, user.DefaultFacilityId, user.DisplayName, user.Phone, user.Email, ct) is { } unreachable)
        {
            return Error.Rule("user.password_unsendable", $"Nothing was given. {unreachable}");
        }

        var mayManage = await AccessAdminEndpoints.EnsureMayManageAsync(user.Id, db, current, permissions, ct);
        if (mayManage.IsFailure)
        {
            return mayManage.Error!;
        }

        var roleCheck = await AccessAdminEndpoints.ValidateRoleAssignmentAsync(asked.RoleIds, db, current, permissions, ct);
        if (roleCheck.IsFailure)
        {
            return roleCheck.Error!.Type == ErrorType.Validation
                ? Error.Rule("access.role_gone", "A role asked for no longer exists, so nothing was given. Ask again.")
                : roleCheck.Error!;
        }

        var facilities = asked.FacilityIds.Distinct().ToList();
        if (await db.Set<Facility>().CountAsync(f => facilities.Contains(f.Id), ct) != facilities.Count)
        {
            return Error.Rule("access.facility_gone", "A facility asked for no longer exists, so nothing was given. Ask again.");
        }

        var roles = asked.RoleIds.Where(r => user.Roles.All(x => x.RoleId != r)).Distinct().ToList();
        var added = user.AllFacilities ? [] : facilities.Where(f => user.Facilities.All(x => x.FacilityId != f)).ToList();
        user.Roles.AddRange(roles.Select(r => new UserRole { UserId = user.Id, RoleId = r }));
        user.Facilities.AddRange(added.Select(f => new UserFacility { UserId = user.Id, FacilityId = f }));
        var allFacilities = asked.AllFacilities && !user.AllFacilities;
        if (asked.AllFacilities)
        {
            // Every facility, those added later included: the list it replaces goes.
            user.AllFacilities = true;
            user.Facilities.Clear();
        }

        var reactivated = asked.Activate && !user.IsActive;
        user.IsActive = user.IsActive || asked.Activate;
        audit.Add(new AuditEntry(AuditCategories.Admin, "user.access_granted",
            Fit($"Gave {user.UserName} {request.Summary} (asked for by {request.RequestedByName}, approved by {current.DisplayName ?? current.UserName})", 1000))
        {
            EntityType = nameof(User),
            EntityId = user.Id.ToString(),
            Severity = AuditSeverity.Warning,
            Details = new { roles, facilities = added, allFacilities, reactivated, approval = request.Id, requestedBy = request.RequestedBy },
        });
        db.AfterCommit(() => permissions.Invalidate(user.Id));
        var facilitiesGiven = allFacilities ? "all facilities" : Count(added.Count, "facility", "facilities");
        // Not sent again to an account whose access was given in part, and its password sent, while this waited.
        var sent = asked.NewAccount && await NewAccountUncheckedAsync(user.Id, ct) ? await SendNewAccountPasswordAsync(user, request, ct) : null;
        return $"{Count(roles.Count, "role")}, {facilitiesGiven}{(reactivated ? ", reactivated" : string.Empty)}{sent}";
    }

    /// <summary>
    /// Makes an approved new account's temporary password, in the approval's transaction, and sends it to the account's own
    /// mobile number and e-mail address, as the approver saw them: nobody is shown it, the approver included. Returns how the
    /// approval's outcome says where it went.
    /// </summary>
    private async Task<string> SendNewAccountPasswordAsync(User user, ApprovalRequest request, CancellationToken ct)
    {
        var sentTo = await QueueNewAccountPasswordAsync(user,
            to => $"Temporary password of the new account {user.UserName} sent to their {to}, asked for by {request.RequestedByName}, approved by {current.DisplayName ?? current.UserName}",
            new { approval = request.Id, requestedBy = request.RequestedBy }, ct);
        return $"; temporary password sent to the {string.Join(" and ", sentTo)} given for the account (nobody was shown it)";
    }

    /// <summary>
    /// Makes the new account's temporary password, in the caller's transaction, sends it to the account's own numbers and
    /// audits it (<see cref="NewAccountPasswordAction"/>, which ends <see cref="NewAccountUncheckedAsync"/>).
    /// <paramref name="summary"/> makes the audit's summary from where it went, masked; it is never parsed as a format, so
    /// names with braces in them ("Admin {IT}") are written as they are.
    /// </summary>
    private async Task<IReadOnlyList<string>> QueueNewAccountPasswordAsync(User user, Func<string, string> summary, object details, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var (password, ended) = await AccountApprovals.ResetPasswordAsync(db, user, hashing, platform, now, ct);
        var sentTo = CredentialNotices.QueueTemporaryPassword(notifications, user, password, user.TemporaryPasswordExpiresAt!.Value, now);
        audit.Add(new AuditEntry(AuditCategories.Security, NewAccountPasswordAction,
            Fit(summary(string.Join(" and ", sentTo)), 1000))
        {
            EntityType = nameof(User),
            EntityId = user.Id.ToString(),
            Severity = AuditSeverity.Warning,
            Details = new { details, sentTo },
        });
        db.AfterCommit(() => AccountApprovals.Invalidate(sessions, ended));
        return sentTo;
    }

    /// <summary>
    /// Adds an approved grant's permissions to its role, in the approval's transaction, if they still may be added by the
    /// person approving it: the role still exists and may be changed, the approver does not hold it (nobody approves access
    /// given to themselves), and the approver holds any administrative one.
    /// </summary>
    internal async Task<Result<string>> ApplyRoleGrantAsync(ApprovalRequest request, CancellationToken ct)
    {
        var asked = ApprovalPayload.Read<RoleGrantPayload>(request.Payload);
        var role = await db.Set<Role>().Include(r => r.Permissions).FirstOrDefaultAsync(r => r.Id == asked.RoleId, ct);
        if (role is null)
        {
            return Error.Rule("access.role_gone", "The role no longer exists, so nothing was added.");
        }

        if (role.Name is SystemRoles.SuperAdmin or SystemRoles.Patient)
        {
            return Error.Rule("role.protected", $"The {role.Name} role cannot be changed.");
        }

        if (await ApproverHoldsAsync(role.Id, ct))
        {
            return Error.Forbidden(SelfGrantCode,
                "You hold this role, so the permissions added to it are given to you too: another person who may approve grants must decide it.");
        }

        if (asked.Permissions.Any(p => p == PermissionRegistry.Wildcard || !registry.IsDefined(p)))
        {
            return Error.Rule("access.permission_gone", "A permission asked for no longer exists, so nothing was added. Ask again.");
        }

        var mayGrant = await AccessAdminEndpoints.EnsureMayGrantAsync(asked.Permissions, current, permissions, ct);
        if (mayGrant.IsFailure)
        {
            return mayGrant.Error!;
        }

        var added = asked.Permissions.Where(p => role.Permissions.All(x => x.Permission != p)).Distinct(StringComparer.Ordinal).ToList();
        role.Permissions.AddRange(added.Select(p => new RolePermission { RoleId = role.Id, Permission = p }));
        role.UpdatedAt = time.GetUtcNow(); // a version bump even when only child rows change
        audit.Add(new AuditEntry(AuditCategories.Admin, "role.permissions_granted",
            Fit($"Added to the role {role.Name}: {string.Join(", ", added)} (asked for by {request.RequestedByName}, approved by {current.DisplayName ?? current.UserName})", 1000))
        {
            EntityType = nameof(Role),
            EntityId = role.Id.ToString(),
            Severity = AuditSeverity.Warning,
            Details = new { added, approval = request.Id, requestedBy = request.RequestedBy },
        });
        db.AfterCommit(permissions.InvalidateAll);
        return $"{Count(added.Count, "permission")} added to {role.Name}";
    }

    /// <summary>
    /// Turns an approved role back on, in the approval's transaction, if the person approving it may: they do not hold the
    /// role (nobody approves access given to themselves), and they hold any administrative permission it gives, as only they
    /// may give one. A role turned on meanwhile is left as it is.
    /// </summary>
    internal async Task<Result<string>> ApplyRoleActivationAsync(ApprovalRequest request, CancellationToken ct)
    {
        var asked = ApprovalPayload.Read<RoleActivationPayload>(request.Payload);
        var role = await db.Set<Role>().Include(r => r.Permissions).FirstOrDefaultAsync(r => r.Id == asked.RoleId, ct);
        if (role is null)
        {
            return Error.Rule("access.role_gone", "The role no longer exists, so nothing was turned on.");
        }

        if (await ApproverHoldsAsync(role.Id, ct))
        {
            return Error.Forbidden(SelfGrantCode,
                "You hold this role, so turning it back on gives you access: another person who may approve grants must decide it.");
        }

        var mayGrant = await AccessAdminEndpoints.EnsureMayGrantAsync(role.Permissions.Select(p => p.Permission), current, permissions, ct);
        if (mayGrant.IsFailure)
        {
            return mayGrant.Error!;
        }

        if (role.IsActive)
        {
            return $"{role.Name} was already in use";
        }

        role.IsActive = true;
        audit.Add(new AuditEntry(AuditCategories.Admin, RoleReactivatedAction,
            Fit($"Turned the role {role.Name} back on (asked for by {request.RequestedByName}, approved by {current.DisplayName ?? current.UserName})", 1000))
        {
            EntityType = nameof(Role),
            EntityId = role.Id.ToString(),
            Severity = AuditSeverity.Warning,
            Details = new { reason = request.Reason, approval = request.Id, requestedBy = request.RequestedBy },
        });
        db.AfterCommit(permissions.InvalidateAll);
        return $"{role.Name} is in use again";
    }

    /// <summary>
    /// System health's warnings about who approves grants, on a live server: a break-glass grant in the last day (critical, so
    /// IT on-call is told), and fewer than two people who may approve grants once the hospital has had two.
    /// </summary>
    public static async Task<IReadOnlyList<HealthWarning>> WarningsAsync(HospitalDbContext db, PlatformOptions options, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(options);
        if (options.AllowsSimulators)
        {
            return [];
        }

        var since = now - BreakGlassShown;
        var breakGlass = await db.Set<AuditEvent>().AsNoTracking()
            .Where(e => e.Category == AuditCategories.Admin && e.Action == AloneAction && e.Severity == AuditSeverity.Critical && e.OccurredAt >= since)
            .CountAsync(ct);
        var latched = await db.Set<AuditEvent>().AsNoTracking().AnyAsync(e => e.Category == AuditCategories.Admin && e.Action == LatchAction, ct);
        if (!latched)
        {
            return Warnings(breakGlass, latched, 0);
        }

        var approvers = Approvers(await HoldingsAsync(db, ct), []);
        var lately = now - ApproverAwayAfter;
        var signedIn = await db.Set<User>().AsNoTracking().CountAsync(u => approvers.Contains(u.Id) && u.LastLoginAt != null && u.LastLoginAt >= lately, ct);
        return Warnings(breakGlass, latched, approvers.Count, signedIn);
    }

    /// <summary>
    /// The warnings <see cref="WarningsAsync"/> gives from what it found: <paramref name="breakGlass"/>, the break-glass grants
    /// in the last day; <paramref name="latched"/>, whether the hospital has ever had two people who may approve grants;
    /// <paramref name="approvers"/>, how many it has now; <paramref name="signedInLately"/>, how many of them signed in within
    /// <see cref="ApproverAwayAfter"/> (all of them when not given).
    /// </summary>
    internal static IReadOnlyList<HealthWarning> Warnings(int breakGlass, bool latched, int approvers, int? signedInLately = null)
    {
        List<HealthWarning> warnings = [];
        if (breakGlass > 0)
        {
            warnings.Add(new HealthWarning(AloneAction, "critical",
                $"A Super Administrator changed an account or gave access with nobody else to approve it {breakGlass} time(s) in the last day (break-glass). Check each in the audit trail ({AloneAction})."));
        }

        if (latched && approvers < 2)
        {
            warnings.Add(new HealthWarning(OneApproverCode, "warning",
                "Only one person may approve the changes to accounts that need a second person (contact details, two-step verification, a doctor's link, another administration desktop), so none of them can wait for a second one: give a second administrator the permission to approve grants (admin.grants.approve)."));
        }
        else if (latched && signedInLately is { } lately && lately < 2)
        {
            warnings.Add(new HealthWarning(ApproversAwayCode, "warning",
                $"{approvers} people may approve the changes to accounts that need a second person, but only {lately} of them signed in during the last {ApproverAwayAfter.TotalDays:0} days, so one may wait {ApprovalRequest.Lifetime.TotalDays:0} days for someone who never comes. Each request names who may approve it: ask one of them to sign in on an enrolled HC360 desktop, or turn off the approver accounts nobody uses."));
        }

        return warnings;
    }

    /// <summary>The administrative permissions these roles carry: only someone who holds them may give or approve them.</summary>
    public async Task<List<string>> AdministrativeAsync(IReadOnlyCollection<Guid> roleIds, CancellationToken ct) =>
        roleIds.Count == 0
            ? []
            : (await db.Set<RolePermission>().Where(rp => roleIds.Contains(rp.RoleId)).Select(rp => rp.Permission).Distinct().ToListAsync(ct))
                .Where(PlatformPermissions.IsAdministrative).ToList();

    /// <summary>
    /// The administrative permissions an account holds through its roles, the account and its roles active or not: only
    /// someone who holds them all may change the account (<see cref="AccessAdminEndpoints.EnsureMayManageAsync"/>), or
    /// approve a change to it. A role turned off may be turned on again, so it still protects the accounts that hold it.
    /// </summary>
    public async Task<List<string>> AdministrativeOfUserAsync(Guid userId, CancellationToken ct) =>
        (await (from ur in db.Set<UserRole>()
                join rp in db.Set<RolePermission>() on ur.RoleId equals rp.RoleId
                where ur.UserId == userId
                select rp.Permission).Distinct().ToListAsync(ct))
            .Where(PlatformPermissions.IsAdministrative).ToList();

    /// <summary>
    /// The administrative permissions (all-access included) the active members of staff hold, through their roles in use: a
    /// role turned off makes nobody an approver, as it gives them nothing (<see cref="Role.IsActive"/>).
    /// </summary>
    private static async Task<List<(Guid User, string Permission)>> HoldingsAsync(HospitalDbContext db, CancellationToken ct) =>
        [.. (await (from u in db.Set<User>()
                    where u.IsActive && u.Type == UserType.Staff
                    join ur in db.Set<UserRole>() on u.Id equals ur.UserId
                    where ur.Role!.IsActive
                    join rp in db.Set<RolePermission>() on ur.RoleId equals rp.RoleId
                    where rp.Permission == PermissionRegistry.Wildcard || rp.Permission.StartsWith("admin.")
                    select new { u.Id, rp.Permission }).Distinct().ToListAsync(ct))
            .Select(h => (h.Id, h.Permission))];

    /// <summary>
    /// Who may approve a grant that gives <paramref name="required"/>: whoever holds all-access, or holds the permission to
    /// approve grants and every one of those administrative permissions.
    /// </summary>
    internal static List<Guid> Approvers(IEnumerable<(Guid User, string Permission)> holdings, IReadOnlyCollection<string> required) =>
        [.. holdings.GroupBy(h => h.User)
            .Where(g =>
            {
                var held = g.Select(h => h.Permission).ToHashSet(StringComparer.Ordinal);
                return held.Contains(PermissionRegistry.Wildcard) || (held.Contains(PlatformPermissions.GrantsApprove) && required.All(held.Contains));
            })
            .Select(g => g.Key)];

    /// <summary>Whether the hospital has ever had two people who may approve grants; records it the first time it has.</summary>
    private async Task<bool> LatchedAsync(int approvers, CancellationToken ct)
    {
        if (latch.IsSet)
        {
            return true;
        }

        if (await db.Set<AuditEvent>().AnyAsync(e => e.Category == AuditCategories.Admin && e.Action == LatchAction, ct))
        {
            latch.IsSet = true;
            return true;
        }

        if (approvers < 2)
        {
            return false;
        }

        audit.Add(new AuditEntry(AuditCategories.Admin, LatchAction,
            "Two people may now approve grants: from now on a change to an account that needs a second person waits for one of them.")
        {
            Severity = AuditSeverity.Warning,
        });
        latch.IsSet = true;
        return true;
    }

    /// <summary>Who holds the role, in use or not: what is given to the role is given to them, so none of them approves it.</summary>
    public async Task<List<Guid>> HoldersAsync(Guid roleId, CancellationToken ct) =>
        await db.Set<UserRole>().Where(ur => ur.RoleId == roleId).Select(ur => ur.UserId).Distinct().ToListAsync(ct);

    /// <summary>
    /// The request's detail naming who may approve a grant that gives <paramref name="administrative"/>: whoever may, other
    /// than the one asking and <paramref name="cannotApprove"/>, with when each last signed in.
    /// </summary>
    private async Task<ApprovalDetail> WhoMayApproveAsync(IReadOnlyCollection<string> administrative, IReadOnlyCollection<Guid> cannotApprove, CancellationToken ct)
    {
        var maker = current.UserId ?? Guid.Empty;
        var ids = Approvers(await HoldingsAsync(db, ct), administrative).Where(a => a != maker && !cannotApprove.Contains(a)).ToList();
        var people = await db.Set<User>().AsNoTracking().Where(u => ids.Contains(u.Id))
            .Select(u => new { u.DisplayName, u.UserName, u.LastLoginAt })
            .ToListAsync(ct);
        return new ApprovalDetail(WhoMayApproveLabel, WhoMayApprove([.. people.Select(p => (p.DisplayName, p.UserName, p.LastLoginAt))], time.GetUtcNow()));
    }

    /// <summary>
    /// Who may approve, in words: the most recently signed in first, each with when they last signed in (dates in UTC), the
    /// first <see cref="ApproversNamed"/> named and the rest counted; and a word when none has signed in lately.
    /// </summary>
    internal static string WhoMayApprove(IReadOnlyList<(string Name, string UserName, DateTimeOffset? LastSignIn)> people, DateTimeOffset now)
    {
        if (people.Count == 0)
        {
            return "Nobody else yet: give a second administrator the permission to approve grants (admin.grants.approve).";
        }

        var ordered = people.OrderByDescending(p => p.LastSignIn ?? DateTimeOffset.MinValue).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var named = ordered.Take(ApproversNamed).Select(p => $"{p.Name} ({p.UserName}), " + (p.LastSignIn is { } at
            ? $"last signed in {at.UtcDateTime.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture)}"
            : "never signed in"));
        var text = string.Join("; ", named);
        if (ordered.Count > ApproversNamed)
        {
            text += $"; and {ordered.Count - ApproversNamed} more";
        }

        if (ordered.All(p => p.LastSignIn is not { } at || now - at >= ApproverAwayAfter))
        {
            text += $". None of them has signed in during the last {ApproverAwayAfter.TotalDays:0} days: ask one to sign in on an enrolled HC360 desktop, or withdraw this.";
        }

        return Fit(text, 1000);
    }

    /// <summary>
    /// Whether the person approving holds the role: what is given to the role (permissions added, the role turned back on) is
    /// given to them too, and nobody approves access given to themselves. Whether the role is in use does not matter: it
    /// gives them what it holds once it is.
    /// </summary>
    private async Task<bool> ApproverHoldsAsync(Guid roleId, CancellationToken ct) =>
        current.UserId is { } approver && await db.Set<UserRole>().AnyAsync(ur => ur.UserId == approver && ur.RoleId == roleId, ct);

    private async Task<ApprovalRequest?> PendingAsync(string kind, string subjectType, Guid subjectId, CancellationToken ct)
    {
        return await Pending(kind, subjectType, subjectId).AsNoTracking().OrderByDescending(r => r.RequestedAt).FirstOrDefaultAsync(ct);
    }

    /// <summary>The requests of this kind for this record still waiting for a decision (one at most: the approvals service sees to it).</summary>
    private IQueryable<ApprovalRequest> Pending(string kind, string subjectType, Guid subjectId)
    {
        var now = time.GetUtcNow();
        return db.Set<ApprovalRequest>()
            .Where(r => r.Kind == kind && r.SubjectType == subjectType && r.SubjectId == subjectId && r.Status == ApprovalStatus.Pending && r.ExpiresAt > now);
    }

    private string Name() => current.DisplayName ?? current.UserName ?? "Unknown user";

    private string Describe(string permission) =>
        registry.All.FirstOrDefault(d => d.Name == permission) is { } definition ? $"{permission} ({definition.Description})" : permission;

    private static string Count(int count, string one, string? many = null) =>
        $"{count} {(count == 1 ? one : many ?? one + "s")}";

    private static string Fit(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";
}

/// <summary>Roles and facilities given to a user, or a user reactivated: one administrator asks, another approves.</summary>
internal sealed class UserGrantApproval(GrantApprovals grants) : IApprovalAction
{
    public string Kind => GrantApprovals.UserGrantKind;

    public string Title => "Access given to a user";

    public string ApprovePermission => PlatformPermissions.GrantsApprove;

    public Task<Result<string>> ApplyAsync(ApprovalRequest request, CancellationToken ct) => grants.ApplyUserGrantAsync(request, ct);
}

/// <summary>Permissions added to a role: one administrator asks, another approves.</summary>
internal sealed class RoleGrantApproval(GrantApprovals grants) : IApprovalAction
{
    public string Kind => GrantApprovals.RoleGrantKind;

    public string Title => "Permissions added to a role";

    public string ApprovePermission => PlatformPermissions.GrantsApprove;

    public Task<Result<string>> ApplyAsync(ApprovalRequest request, CancellationToken ct) => grants.ApplyRoleGrantAsync(request, ct);
}

/// <summary>A role turned off, turned back on: one administrator asks, another approves.</summary>
internal sealed class RoleActivationApproval(GrantApprovals grants) : IApprovalAction
{
    public string Kind => GrantApprovals.RoleActivationKind;

    public string Title => "A role turned back on";

    public string ApprovePermission => PlatformPermissions.GrantsApprove;

    public Task<Result<string>> ApplyAsync(ApprovalRequest request, CancellationToken ct) => grants.ApplyRoleActivationAsync(request, ct);
}
