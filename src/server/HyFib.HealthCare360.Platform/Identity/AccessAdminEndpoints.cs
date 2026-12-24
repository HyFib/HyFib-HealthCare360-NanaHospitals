using FluentValidation;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Http;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Platform.Identity;

public sealed record UserListItem(Guid Id, string UserName, string DisplayName, string? Email, string? Phone, bool IsActive, bool IsLocked, bool MfaEnabled, DateTimeOffset? LastLoginAt, IReadOnlyList<string> Roles);

public sealed record UserDetail(
    Guid Id,
    string UserName,
    string DisplayName,
    string? Email,
    string? Phone,
    bool IsActive,
    bool MfaEnabled,
    bool MustChangePassword,
    DateTimeOffset? LastLoginAt,
    DateTimeOffset? LockoutEndsAt,
    Guid? PractitionerId,
    Guid? DefaultFacilityId,
    IReadOnlyList<Guid> RoleIds,
    bool AllFacilities,
    IReadOnlyList<Guid> FacilityIds,
    uint Version,
    PendingUserGrant? PendingGrant = null,
    IReadOnlyList<PendingAccountChange>? PendingChanges = null);

/// <param name="FacilityIds">The facilities the user works in; none gives none. Left empty with <paramref name="AllFacilities"/>.</param>
/// <param name="Reason">Why the user needs the roles and facilities, for the audit trail and for the administrator who approves them, when they wait for one.</param>
/// <param name="AllFacilities">Every facility, those added later included: access given, like the roles.</param>
public sealed record CreateUserRequest(
    string UserName,
    string DisplayName,
    string? Email,
    string? Phone,
    IReadOnlyList<Guid> RoleIds,
    IReadOnlyList<Guid>? FacilityIds,
    Guid? DefaultFacilityId,
    Guid? PractitionerId,
    string? TemporaryPassword,
    string? Reason = null,
    bool AllFacilities = false);

/// <param name="FacilityIds">The facilities the user works in; none gives none. Left empty with <paramref name="AllFacilities"/>.</param>
/// <param name="AllFacilities">
/// Every facility, those added later included. Given, it is access given, as any widening is
/// (<see cref="GrantApprovals.DecideAccessAsync"/>); taken back to <paramref name="FacilityIds"/>, it applies at once.
/// </param>
public sealed record UpdateUserRequest(
    string DisplayName,
    string? Email,
    string? Phone,
    IReadOnlyList<Guid> RoleIds,
    IReadOnlyList<Guid>? FacilityIds,
    Guid? DefaultFacilityId,
    Guid? PractitionerId,
    bool IsActive,
    uint Version,
    string? Reason = null,
    bool AllFacilities = false);

/// <summary>
/// A new account on a training or test server (demonstration data): its temporary password, made by HC360 (or, through the
/// API alone, given with the request, as the tests make accounts), shown once. A hospital's live server shows it to nobody
/// (<see cref="NewAccountResponse"/>).
/// </summary>
/// <param name="ExpiresAt">When the temporary password stops working, unless the user has replaced it by then.</param>
/// <param name="ApprovalId">The request for the user's roles and facilities, when they wait for a second administrator.</param>
/// <param name="PractitionerLinkApprovalId">The request to link the new account to its practitioner, when it waits for a second administrator.</param>
public sealed record TemporaryPasswordResponse(Guid UserId, string TemporaryPassword, DateTimeOffset ExpiresAt, Guid? ApprovalId = null, Guid? PractitionerLinkApprovalId = null);

/// <summary>
/// A new account on a hospital's live server. Nobody is shown its temporary password, the administrator who made it
/// included: it goes to the account's own mobile number and e-mail address, at once when its roles are given at once, or
/// once a second administrator approves them (<paramref name="ApprovalId"/>); nobody can sign in to it before.
/// </summary>
/// <param name="SentTo">Where the temporary password went, or goes once approved, masked: "mobile +91******3210".</param>
/// <param name="Sent">It went already; false while it waits for <paramref name="ApprovalId"/>.</param>
/// <param name="ExpiresAt">When the temporary password stops working, once sent.</param>
/// <param name="ApprovalId">The request for the user's roles and facilities, when they wait for a second administrator.</param>
/// <param name="PractitionerLinkApprovalId">The request to link the new account to its practitioner, when it waits for a second administrator.</param>
public sealed record NewAccountResponse(
    Guid UserId, IReadOnlyList<string> SentTo, bool Sent, DateTimeOffset? ExpiresAt, Guid? ApprovalId = null, Guid? PractitionerLinkApprovalId = null);

/// <summary>
/// Where to send the temporary password of an account with no mobile number or e-mail address: the holder's own, which
/// become the account's. Left out for an account that has either: the password goes there.
/// </summary>
public sealed record PasswordResetRequest(string? Phone, string? Email);

/// <summary>A password reset made. Nobody is shown the temporary password, the administrator who reset it included.</summary>
/// <param name="SentTo">Where the temporary password went, masked: the account's own mobile number and e-mail address.</param>
/// <param name="ExpiresAt">When the temporary password stops working, unless the user has replaced it by then.</param>
public sealed record PasswordResetResponse(Guid UserId, IReadOnlyList<string> SentTo, DateTimeOffset ExpiresAt);

/// <param name="IsActive">Whether the role is in use (<see cref="Role.IsActive"/>); a role turned off gives nothing.</param>
/// <param name="SoleRoleHolders">
/// The active members of staff for whom it is the only role in use: turning it off leaves them able to do nothing until it
/// is turned back on or they are given another role.
/// </param>
/// <param name="CanTurnOff">Whether the role can ever be turned off: never the Super Administrator's or the Patient role.</param>
/// <param name="Version">The role's version, sent back when it is turned on or off (REL-04).</param>
public sealed record RoleListItem(
    Guid Id, string Name, string? Description, bool IsSystem, int PermissionCount, int UserCount, bool IsActive = true, int SoleRoleHolders = 0,
    bool CanTurnOff = true, uint Version = 0);

/// <param name="IsActive">Whether the role is in use (<see cref="Role.IsActive"/>).</param>
/// <param name="PendingActivation">Turning the role back on, while it waits for a second administrator.</param>
public sealed record RoleDetail(
    Guid Id, string Name, string? Description, bool IsSystem, IReadOnlyList<string> Permissions, uint Version, PendingRoleGrant? PendingGrant = null,
    bool IsActive = true, PendingRoleActivation? PendingActivation = null);

/// <param name="Reason">Why the role needs the permissions added, for the audit trail and for the administrator who approves them, when they wait for one.</param>
public sealed record SaveRoleRequest(string Name, string? Description, IReadOnlyList<string> Permissions, uint? Version, string? Reason = null);

/// <summary>Turns a role off, or back on: at once, or once a second administrator approves it (<see cref="GrantApprovals.DecideAccessAsync"/>).</summary>
/// <param name="Active">True to turn the role on, false to turn it off.</param>
/// <param name="Version">The version the role was shown at: 409 when someone changed it since (REL-04).</param>
/// <param name="Reason">Why, for the audit trail and for the administrator who approves turning it back on, when it waits for one.</param>
public sealed record SetRoleActiveRequest(bool? Active, uint Version, string? Reason = null);

public sealed record PermissionItem(string Name, string Description);

public sealed record PermissionGroup(string Group, IReadOnlyList<PermissionItem> Permissions);

public sealed class CreateUserRequestValidator : AbstractValidator<CreateUserRequest>
{
    public CreateUserRequestValidator()
    {
        RuleFor(x => x.UserName).NotEmpty().Matches("^[a-zA-Z0-9._-]{3,64}$")
            .WithMessage("Use 3–64 letters, digits, dots, dashes or underscores.");
        RuleFor(x => x.DisplayName).NotEmpty().MaximumLength(128);
        RuleFor(x => x.Email).EmailAddress().MaximumLength(256).When(x => !string.IsNullOrWhiteSpace(x.Email));
        RuleFor(x => x.Phone).PhoneNumber();
        RuleFor(x => x.RoleIds).NotEmpty().WithMessage("Assign at least one role.");
        RuleFor(x => x.FacilityIds).Must(f => f is null || f.Count == 0).When(x => x.AllFacilities).WithMessage(FacilityGrant.AllOrSomeMessage);
        RuleFor(x => x.TemporaryPassword).MaximumLength(PasswordPolicy.MaxLength).WithMessage(IdentityRules.PasswordTooLongMessage);
        RuleFor(x => x.Reason).MaximumLength(500);
    }
}

public sealed class UpdateUserRequestValidator : AbstractValidator<UpdateUserRequest>
{
    public UpdateUserRequestValidator()
    {
        RuleFor(x => x.DisplayName).NotEmpty().MaximumLength(128);
        RuleFor(x => x.Email).EmailAddress().MaximumLength(256).When(x => !string.IsNullOrWhiteSpace(x.Email));
        RuleFor(x => x.Phone).PhoneNumber();
        RuleFor(x => x.RoleIds).NotEmpty().WithMessage("Assign at least one role.");
        RuleFor(x => x.FacilityIds).Must(f => f is null || f.Count == 0).When(x => x.AllFacilities).WithMessage(FacilityGrant.AllOrSomeMessage);
        RuleFor(x => x.Reason).MaximumLength(500);
    }
}

public sealed class PasswordResetRequestValidator : AbstractValidator<PasswordResetRequest>
{
    public PasswordResetRequestValidator()
    {
        RuleFor(x => x.Email).EmailAddress().MaximumLength(256).When(x => !string.IsNullOrWhiteSpace(x.Email));
        RuleFor(x => x.Phone).PhoneNumber();
    }
}

public sealed class SaveRoleRequestValidator : AbstractValidator<SaveRoleRequest>
{
    public SaveRoleRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(64).Matches("^[A-Za-z][A-Za-z0-9 _-]*$");
        RuleFor(x => x.Description).MaximumLength(256);
        RuleFor(x => x.Permissions).NotNull();
        RuleFor(x => x.Reason).MaximumLength(500);
    }
}

public sealed class SetRoleActiveRequestValidator : AbstractValidator<SetRoleActiveRequest>
{
    public SetRoleActiveRequestValidator()
    {
        RuleFor(x => x.Active).NotNull().WithMessage("Say whether the role should be on or off.");
        RuleFor(x => x.Reason).MaximumLength(500);
    }
}

/// <summary>User, role and permission administration (SEC-03). Every change is audited and invalidates permission caches.</summary>
internal static class AccessAdminEndpoints
{
    /// <summary>The audit entry of a role turned off.</summary>
    public const string RoleDeactivatedAction = "role.deactivated";
    public static void Map(IEndpointRouteBuilder app)
    {
        var users = app.MapGroup("/api/v1/admin/users").WithTags("Administration");

        users.MapGet("/", ListUsers).RequirePermission(PlatformPermissions.UsersRead);
        users.MapGet("/{id:guid}", GetUser).RequirePermission(PlatformPermissions.UsersRead);
        users.MapPost("/", CreateUser).RequirePermission(PlatformPermissions.UsersManage).WithValidation<CreateUserRequest>();
        users.MapPut("/{id:guid}", UpdateUser).RequirePermission(PlatformPermissions.UsersManage).WithValidation<UpdateUserRequest>();
        users.MapPost("/{id:guid}/reset-password", ResetPassword).RequirePermission(PlatformPermissions.UsersManage)
            .WithOptionalValidation<PasswordResetRequest>();
        users.MapPost("/{id:guid}/unlock", UnlockUser).RequirePermission(PlatformPermissions.UsersManage);
        users.MapPost("/{id:guid}/reset-mfa", ResetMfa).RequirePermission(PlatformPermissions.UsersManage);
        users.MapPost("/{id:guid}/revoke-sessions", RevokeSessions).RequirePermission(PlatformPermissions.UsersManage);

        var roles = app.MapGroup("/api/v1/admin/roles").WithTags("Administration");
        roles.MapGet("/", ListRoles).RequirePermission(PlatformPermissions.UsersRead);
        roles.MapGet("/{id:guid}", GetRole).RequirePermission(PlatformPermissions.UsersRead);
        roles.MapPost("/", CreateRole).RequirePermission(PlatformPermissions.RolesManage).WithValidation<SaveRoleRequest>();
        roles.MapPut("/{id:guid}", UpdateRole).RequirePermission(PlatformPermissions.RolesManage).WithValidation<SaveRoleRequest>().RequireVersion();
        roles.MapPut("/{id:guid}/active", SetRoleActive).RequirePermission(PlatformPermissions.RolesManage).WithValidation<SetRoleActiveRequest>();
        roles.MapDelete("/{id:guid}", DeleteRole).RequirePermission(PlatformPermissions.RolesManage);

        app.MapGet("/api/v1/admin/permissions", (PermissionRegistry registry) =>
                TypedResults.Ok(registry.All
                    .GroupBy(p => p.Group)
                    .OrderBy(g => g.Key)
                    .Select(g => new PermissionGroup(g.Key, g.OrderBy(p => p.Name).Select(p => new PermissionItem(p.Name, p.Description)).ToList()))
                    .ToList()))
            .WithTags("Administration")
            .RequirePermission(PlatformPermissions.UsersRead);
    }

    private static async Task<IResult> ListUsers([AsParameters] PageQuery query, bool? active, Guid? roleId, HospitalDbContext db, TimeProvider time, CancellationToken ct)
    {
        var page = query.ToRequest();
        var now = time.GetUtcNow();
        var users = db.Set<User>().Where(u => u.Type == UserType.Staff);
        if (page.SearchTerm is { } term)
        {
            var like = term.ToLikePattern();
            users = users.Where(u => EF.Functions.ILike(u.UserName, like, QueryExtensions.LikeEscape) || EF.Functions.ILike(u.DisplayName, like, QueryExtensions.LikeEscape) || (u.Phone != null && u.Phone.Contains(term)));
        }

        if (active is { } isActive)
        {
            users = users.Where(u => u.IsActive == isActive);
        }

        if (roleId is { } rid)
        {
            users = users.Where(u => u.Roles.Any(r => r.RoleId == rid));
        }

        var result = await users
            .OrderBy(u => u.DisplayName)
            .Select(u => new UserListItem(
                u.Id, u.UserName, u.DisplayName, u.Email, u.Phone, u.IsActive, u.LockoutEndsAt != null && u.LockoutEndsAt > now, u.MfaEnabled, u.LastLoginAt,
                u.Roles.Select(r => r.Role!.Name).ToList()))
            .ToPagedResultAsync(page, ct);
        return TypedResults.Ok(result);
    }

    private static async Task<IResult> GetUser(Guid id, HospitalDbContext db, GrantApprovals grants, AccountApprovals accounts, CancellationToken ct)
    {
        var user = await db.Set<User>().Include(u => u.Roles).Include(u => u.Facilities).AsSplitQuery().FirstOrDefaultAsync(u => u.Id == id, ct);
        return user is null
            ? Error.NotFound(nameof(User), id).ToProblem()
            : TypedResults.Ok(ToDetail(user) with
            {
                PendingGrant = await grants.PendingForUserAsync(user.Id, ct),
                PendingChanges = await accounts.PendingForUserAsync(user.Id, ct),
            });
    }

    /// <summary>
    /// A new member of staff's account. An administrator who may approve grants gives it its roles, facilities and
    /// practitioner at once, with nobody else asked (<see cref="GrantApprovals.DecideAccessAsync"/>); made by someone who
    /// manages users without that permission, it waits for one who has it. On a hospital's live server nobody chooses or is
    /// shown its temporary password, which goes to the account's own mobile number or e-mail address (at least one is
    /// needed): at once when its roles are given at once; when they wait, only once the administrator who approves them has
    /// been shown the mobile number and e-mail address, and nobody can sign in to the account before (a reset is refused
    /// until then, <see cref="GrantApprovals.NewAccountUncheckedAsync"/>). So nobody without the permission to approve grants
    /// takes over an account they made by giving numbers of their own (ID-2); an administrator who holds it could, and the
    /// audit trail names who made the account, who gave it access and where the password went. The hospital needs SMS or
    /// e-mail set up to send it (<see cref="CredentialNotices.NewAccountUnreachableAsync"/>).
    /// On a training or test server (demonstration data), the administrator is shown the temporary password (the API also
    /// takes one given with the request, as the tests make accounts; the staff app lets HC360 make it), and the account may
    /// have neither (<see cref="TemporaryPasswordResponse"/>).
    /// </summary>
    private static async Task<IResult> CreateUser(
        CreateUserRequest request,
        HospitalDbContext db,
        PasswordPolicy policy,
        PasswordHashing hashing,
        IAuditLogger audit,
        ICurrentUser current,
        IPermissionService permissions,
        IOptions<PlatformOptions> options,
        GrantApprovals grants,
        AccountApprovals accounts,
        INotificationService notifications,
        ISettingsService settings,
        TimeProvider time,
        CancellationToken ct)
    {
        var normalized = User.Normalize(request.UserName);
        if (await db.Set<User>().IgnoreQueryFilters().AnyAsync(u => u.NormalizedUserName == normalized, ct))
        {
            return Error.Conflict("user.duplicate", "That username is already taken.").ToProblem();
        }

        var roleCheck = await ValidateRoleAssignmentAsync(request.RoleIds, db, current, permissions, ct);
        if (roleCheck.IsFailure)
        {
            return roleCheck.Error!.ToProblem();
        }

        var live = !options.Value.SeedDemoData;
        if (live && !string.IsNullOrWhiteSpace(request.TemporaryPassword))
        {
            return Error.Field("temporaryPassword",
                "HC360 makes a new account's temporary password and sends it to the account's own mobile number and e-mail address: nobody chooses it or is shown it. Leave it blank.").ToProblem();
        }

        if (live && string.IsNullOrWhiteSpace(request.Phone) && string.IsNullOrWhiteSpace(request.Email))
        {
            return Error.Field("phone",
                $"Enter {request.DisplayName.Trim()}'s own mobile number or e-mail address: the temporary password is sent there, and nobody is shown it.").ToProblem();
        }

        if (live && await CredentialNotices.NewAccountUnreachableAsync(
                settings, request.DefaultFacilityId, request.DisplayName.Trim(), request.Phone, request.Email, ct) is { } unreachable)
        {
            return Error.Rule("user.password_unsendable", unreachable).ToProblem();
        }

        var password = string.IsNullOrWhiteSpace(request.TemporaryPassword) ? GenerateTemporaryPassword() : request.TemporaryPassword;
        var errors = policy.Validate(password, request.UserName, request.DisplayName, await AuthService.FacilityNamesAsync(db, ct));
        if (errors.Count > 0)
        {
            return Error.Validation("user.weak_password", errors[0], new Dictionary<string, string[]> { ["temporaryPassword"] = errors.ToArray() }).ToProblem();
        }

        // A new user's roles and facilities are access given: at once by an administrator who may approve grants, or once one
        // approves them.
        var administrative = await grants.AdministrativeAsync([.. request.RoleIds.Distinct()], ct);
        var decision = await grants.DecideAccessAsync(self: false, administrative, ct);
        if (decision.IsFailure)
        {
            return decision.Error!.ToProblem();
        }

        // The practitioner a new account is linked to goes with them: it signs notes and prescriptions as that doctor.
        var linkNow = false;
        if (request.PractitionerId is { } practitionerId)
        {
            if (!await accounts.LinkableAsync(practitionerId, ct))
            {
                return Error.Field("practitionerId", "Choose a practitioner who is in use.").ToProblem();
            }

            linkNow = decision.Value != GrantDecision.Ask;
        }

        var roleIds = request.RoleIds.Distinct().ToList();
        var allFacilities = request.AllFacilities;
        var facilityIds = allFacilities ? [] : (request.FacilityIds ?? []).Distinct().ToList();
        var ask = decision.Value == GrantDecision.Ask;
        var user = new User
        {
            UserName = request.UserName.Trim(),
            NormalizedUserName = normalized,
            DisplayName = request.DisplayName.Trim(),
            Email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim(),
            Phone = Phone.Normalize(request.Phone),
            Type = UserType.Staff,
            PasswordHash = hashing.Hash(password),
            MustChangePassword = true,
            TemporaryPasswordExpiresAt = TemporaryPasswordExpiry(options, time),
            PractitionerId = linkNow ? request.PractitionerId : null,
            DefaultFacilityId = request.DefaultFacilityId,
        };
        if (!ask)
        {
            user.Roles.AddRange(roleIds.Select(r => new UserRole { UserId = user.Id, RoleId = r }));
            user.Facilities.AddRange(facilityIds.Select(f => new UserFacility { UserId = user.Id, FacilityId = f }));
            user.AllFacilities = allFacilities;
        }

        db.Add(user);
        var names = await GrantNamesAsync(db, roleIds, facilityIds, ct);
        audit.Add(new AuditEntry(AuditCategories.Admin, "user.created", $"Created user {user.UserName}")
        {
            EntityType = nameof(User),
            EntityId = user.Id.ToString(),
            Details = new
            {
                roles = names.Roles(user.Roles.Select(r => r.RoleId)),
                facilities = names.Facilities(user.Facilities.Select(f => f.FacilityId)),
                allFacilities = user.AllFacilities,
                asked = ask ? new { roles = names.Roles(roleIds), facilities = names.Facilities(facilityIds), allFacilities } : null,
            },
        });
        if (!ask)
        {
            grants.AuditGivenAlone(decision.Value, nameof(User), user.Id,
                $"{user.UserName}, created with the roles {string.Join(", ", names.Roles(roleIds).Select(r => r.Name))}{(allFacilities ? " in all facilities" : string.Empty)}", request.Reason);
        }

        if (linkNow)
        {
            grants.AuditMadeAlone(decision.Value, nameof(User), user.Id, $"{user.UserName}, created linked to a practitioner");
        }

        // On a live server the password goes to the account's own numbers: now when its access is given at once, once approved
        // when it waits (the approval sends a new one then, so nobody knows one before).
        IReadOnlyList<string>? sentTo = null;
        if (live && !ask)
        {
            sentTo = CredentialNotices.QueueTemporaryPassword(notifications, user, password, user.TemporaryPasswordExpiresAt!.Value, time.GetUtcNow());
            audit.Add(new AuditEntry(AuditCategories.Security, GrantApprovals.NewAccountPasswordAction,
                $"Temporary password of the new account {user.UserName} sent to their {string.Join(" and ", sentTo)}")
            {
                EntityType = nameof(User),
                EntityId = user.Id.ToString(),
                Severity = AuditSeverity.Warning,
                Details = new { sentTo },
            });
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        Guid? approvalId = null;
        if (ask)
        {
            var asked = await grants.AskForUserAsync(user, roleIds, facilityIds, allFacilities, activate: false, request.Reason, ct, newAccount: live);
            if (asked.IsFailure)
            {
                return asked.Error!.ToProblem();
            }

            approvalId = asked.Value.Id;
        }

        Guid? linkApprovalId = null;
        if (request.PractitionerId is { } link && !linkNow)
        {
            var asked = await accounts.AskPractitionerLinkAsync(user, link, request.Reason, ct);
            if (asked.IsFailure)
            {
                return asked.Error!.ToProblem();
            }

            linkApprovalId = asked.Value.Id;
        }

        await transaction.CommitAsync(ct);
        if (live)
        {
            return TypedResults.Created($"/api/v1/admin/users/{user.Id}", new NewAccountResponse(
                user.Id, sentTo ?? CredentialNotices.TemporaryPasswordGoesTo(user), Sent: sentTo is not null, sentTo is null ? null : user.TemporaryPasswordExpiresAt,
                approvalId, linkApprovalId));
        }

        return TypedResults.Created($"/api/v1/admin/users/{user.Id}",
            new TemporaryPasswordResponse(user.Id, password, user.TemporaryPasswordExpiresAt!.Value, approvalId, linkApprovalId));
    }

    private static async Task<IResult> UpdateUser(
        Guid id,
        UpdateUserRequest request,
        HospitalDbContext db,
        IAuditLogger audit,
        ICurrentUser current,
        IPermissionService permissions,
        ISessionValidator sessions,
        GrantApprovals grants,
        AccountApprovals accounts,
        INotificationService notifications,
        ISettingsService settings,
        TimeProvider time,
        CancellationToken ct)
    {
        var user = await db.Set<User>().Include(u => u.Roles).Include(u => u.Facilities).AsSplitQuery().FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null)
        {
            return Error.NotFound(nameof(User), id).ToProblem();
        }

        if (user.Id == current.UserId && !request.IsActive)
        {
            return Error.Rule("user.self_deactivate", "You cannot deactivate your own account.").ToProblem();
        }

        var mayManage = await EnsureMayManageAsync(user.Id, db, current, permissions, ct);
        if (mayManage.IsFailure)
        {
            return mayManage.Error!.ToProblem();
        }

        var roleCheck = await ValidateRoleAssignmentAsync(request.RoleIds, db, current, permissions, ct);
        if (roleCheck.IsFailure)
        {
            return roleCheck.Error!.ToProblem();
        }

        db.SetExpectedVersion(user, request.Version);
        user.DisplayName = request.DisplayName.Trim();
        user.DefaultFacilityId = request.DefaultFacilityId;

        // Another user's e-mail address and mobile number, where a reset sends their temporary password, and the
        // practitioner an account signs as, change only when a second administrator agrees; the link taken away applies at
        // once. One's own contact details change at once, and the ones they replace are told. What already waits is not
        // asked for again.
        var self = user.Id == current.UserId;
        var email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim();
        var phone = Phone.Normalize(request.Phone);
        var (emailBefore, phoneBefore) = (user.Email, user.Phone);
        var contactChanges = !string.Equals(email, user.Email, StringComparison.Ordinal) || !string.Equals(phone, user.Phone, StringComparison.Ordinal);
        var pendingContact = contactChanges && !self ? await accounts.PendingContactAsync(user.Id, ct) : null;
        var askContact = contactChanges && !self && !(pendingContact is not null && pendingContact.Email == email && pendingContact.Phone == phone);
        var link = request.PractitionerId is { } practitionerId && practitionerId != user.PractitionerId ? practitionerId : (Guid?)null;
        if (link is { } linking && !await accounts.LinkableAsync(linking, ct))
        {
            return Error.Field("practitionerId", "Choose a practitioner who is in use.").ToProblem();
        }

        var askLink = link is not null && (await accounts.PendingLinkAsync(user.Id, ct))?.Asked != link;
        var accountDecision = GrantDecision.Ask;
        if (askContact || askLink)
        {
            var decided = await accounts.DecideAsync(user.Id, ct);
            if (decided.IsFailure)
            {
                return decided.Error!.ToProblem();
            }

            accountDecision = decided.Value;
        }

        var accountNow = accountDecision != GrantDecision.Ask;
        if (contactChanges && (self || (askContact && accountNow)))
        {
            user.Email = email;
            user.Phone = phone;
            CredentialNotices.QueueContactChanged(notifications, user, emailBefore, phoneBefore, time.GetUtcNow());
            if (!self)
            {
                grants.AuditMadeAlone(accountDecision, nameof(User), user.Id, $"contact details of {user.UserName} changed");
            }
        }

        if (request.PractitionerId is null)
        {
            user.PractitionerId = null;
        }
        else if (askLink && accountNow)
        {
            user.PractitionerId = link;
            grants.AuditMadeAlone(accountDecision, nameof(User), user.Id, $"{user.UserName} linked to a practitioner");
        }

        // What narrows access applies at once: roles and facilities taken away (all facilities taken back to some, or a
        // last facility to none), the account deactivated. What widens it (roles and facilities added, all facilities, the
        // account reactivated) an administrator who may approve grants gives at once, unless it is to themselves; otherwise it
        // waits for one, and what already waits is not asked for again. Such an administrator saving the user also gives what
        // already waits for them, when the form they save still has it: nobody else need approve it.
        var pending = await grants.PendingForUserAsync(user.Id, ct);
        var decides = pending is not null && !self && request.IsActive && await grants.MayGiveAloneAsync(ct);
        var waiting = decides ? null : pending;
        var wasActive = user.IsActive;
        user.IsActive = wasActive && request.IsActive;
        var rolesBefore = user.Roles.Select(r => r.RoleId).ToList();
        var roleIds = request.RoleIds.Distinct().ToHashSet();
        user.Roles.RemoveAll(r => !roleIds.Contains(r.RoleId));
        var allBefore = user.AllFacilities;
        var facilitiesBefore = user.Facilities.Select(f => f.FacilityId).ToList();
        var facilityIds = (request.FacilityIds ?? []).Distinct().ToList();
        var facilities = FacilityGrant.Split(allBefore, facilitiesBefore, request.AllFacilities, facilityIds, waiting);
        user.AllFacilities = facilities.AllNow;
        user.Facilities.RemoveAll(f => !facilities.Now.Contains(f.FacilityId));
        user.Facilities.AddRange(facilities.Now.Where(f => !facilitiesBefore.Contains(f)).Select(f => new UserFacility { UserId = user.Id, FacilityId = f }));

        var addRoles = roleIds.Where(r => !rolesBefore.Contains(r) && waiting?.RoleIds.Contains(r) != true).ToList();
        var addFacilities = facilities.Add;
        var addAll = facilities.AddAll;
        var activate = !wasActive && request.IsActive && waiting?.Activate != true;
        var decision = GrantDecision.Ask;
        var widens = addRoles.Count > 0 || addFacilities.Count > 0 || addAll || activate;
        if (widens)
        {
            // Reactivating gives back what the account's roles hold.
            var administrative = await grants.AdministrativeAsync(activate ? [.. addRoles, .. user.Roles.Select(r => r.RoleId)] : addRoles, ct);
            // The account it changes never approves it: the grant does not wait for them.
            var decided = await grants.DecideAccessAsync(self, administrative, ct, cannotApprove: [user.Id]);
            if (decided.IsFailure)
            {
                return decided.Error!.ToProblem();
            }

            decision = decided.Value;
        }

        var giveNow = widens && decision != GrantDecision.Ask;

        // A new account whose password was never sent (its first request withdrawn, refused or still waiting): asked for again,
        // the approver is shown its numbers and approving sends its password; given at once, the password goes now.
        var uncheckedAccount = widens && await grants.NewAccountUncheckedAsync(user.Id, ct);
        if (uncheckedAccount && giveNow
            && await CredentialNotices.NewAccountUnreachableAsync(settings, user.DefaultFacilityId, user.DisplayName, user.Phone, user.Email, ct) is { } unreachable)
        {
            return Error.Rule("user.password_unsendable", unreachable).ToProblem();
        }

        if (giveNow)
        {
            user.Roles.AddRange(addRoles.Select(r => new UserRole { UserId = user.Id, RoleId = r }));
            user.Facilities.AddRange(addFacilities.Select(f => new UserFacility { UserId = user.Id, FacilityId = f }));
            if (addAll)
            {
                user.AllFacilities = true;
                user.Facilities.Clear();
            }

            user.IsActive = user.IsActive || activate;
            if (uncheckedAccount)
            {
                await grants.SendNewAccountPasswordAloneAsync(user, decision, ct);
            }
        }

        // Deactivated, the user's sessions end. A facility taken away ends their sessions in it, at once too, and the Super
        // Administrator role taken away a session in no facility: a session's tokens carry the facility it is signed in to, or
        // none, which reads every facility's records, and would otherwise go on so until the session ends.
        var rolesNow = user.Roles.Select(r => r.RoleId).ToList();
        var facilitiesNow = user.Facilities.Select(f => f.FacilityId).ToList();
        var ended = wasActive && !user.IsActive
            ? await AccountApprovals.RevokeAllSessionsAsync(db, user.Id, "user_deactivated", time.GetUtcNow(), ct)
            : await AccountApprovals.RevokeSessionsOutsideAsync(db, user, await HoldsSuperAdministratorAsync(db, rolesNow, ct), time.GetUtcNow(), ct);

        // Which roles and facilities the change gave, asked for and took away, by name, in the transaction that makes it.
        var names = await GrantNamesAsync(db, rolesBefore.Concat(roleIds), facilitiesBefore.Concat(facilityIds), ct);
        var asking = widens && !giveNow;
        audit.Add(new AuditEntry(AuditCategories.Admin, "user.updated", $"Updated user {user.UserName}")
        {
            EntityType = nameof(User),
            EntityId = user.Id.ToString(),
            Details = new
            {
                roles = new { granted = names.Roles(rolesNow.Except(rolesBefore)), withdrawn = names.Roles(rolesBefore.Except(rolesNow)) },
                facilities = new { granted = names.Facilities(facilitiesNow.Except(facilitiesBefore)), withdrawn = names.Facilities(facilitiesBefore.Except(facilitiesNow)) },
                allFacilities = new { before = allBefore, now = user.AllFacilities },
                asked = asking ? new { roles = names.Roles(addRoles), facilities = names.Facilities(addFacilities), allFacilities = addAll, reactivate = activate } : null,
                sessionsEnded = ended.Count,
            },
        });
        if (giveNow)
        {
            grants.AuditGivenAlone(decision, nameof(User), user.Id,
                $"{user.UserName}: roles {string.Join(", ", names.Roles(addRoles).Select(r => r.Name))}; {(addAll ? "all facilities" : $"{addFacilities.Count} facilities")}{(activate ? "; reactivated" : string.Empty)}", request.Reason);
        }

        // What waited for this user and is now theirs needs no approval any more.
        var overtaken = decides && Holds(user, pending!) ? await grants.OvertakeAsync(GrantApprovals.UserGrantKind, nameof(User), user.Id, ct) : null;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        ApprovalRequestDto? asked = null;
        if (asking)
        {
            var requested = await grants.AskForUserAsync(user, addRoles, addFacilities, addAll, activate, request.Reason, ct, newAccount: uncheckedAccount);
            if (requested.IsFailure)
            {
                return requested.Error!.ToProblem();
            }

            asked = requested.Value;
        }

        // The answer names the first request a save made; the user's page lists every change that waits.
        if (askContact && !accountNow)
        {
            var requested = await accounts.AskContactChangeAsync(user, email, phone, request.Reason, ct);
            if (requested.IsFailure)
            {
                return requested.Error!.ToProblem();
            }

            asked ??= requested.Value;
        }

        if (askLink && !accountNow)
        {
            var requested = await accounts.AskPractitionerLinkAsync(user, link!.Value, request.Reason, ct);
            if (requested.IsFailure)
            {
                return requested.Error!.ToProblem();
            }

            asked ??= requested.Value;
        }

        await transaction.CommitAsync(ct);
        AccountApprovals.Invalidate(sessions, ended);
        permissions.Invalidate(user.Id);
        await grants.TellOvertakenAsync(overtaken, ct);
        return asked is null ? TypedResults.NoContent() : TypedResults.Accepted($"/api/v1/approvals/{asked.Id}", asked);
    }

    /// <summary>Whether the user, as saved now, has everything a request waiting for them asks.</summary>
    private static bool Holds(User user, PendingUserGrant asked) =>
        asked.RoleIds.All(r => user.Roles.Any(x => x.RoleId == r))
        && (user.AllFacilities || (!asked.AllFacilities && asked.FacilityIds.All(f => user.Facilities.Any(x => x.FacilityId == f))))
        && (user.IsActive || !asked.Activate);

    /// <summary>
    /// A temporary password goes to the account's own mobile number and e-mail address, never to an administrator, who is
    /// told where it went (masked). For an account with neither, the administrator gives the holder's own
    /// (<see cref="PasswordResetRequest"/>), and the reset waits for a second administrator who checks them; approved, they
    /// become the account's and the password goes there (<see cref="AccountApprovals"/>). A hospital that has never had two
    /// administrators who may approve (setting up), or a Super Administrator's break-glass, makes it at once, audited.
    /// </summary>
    private static async Task<IResult> ResetPassword(
        Guid id,
        PasswordResetRequest? request,
        HospitalDbContext db,
        PasswordHashing hashing,
        IAuditLogger audit,
        ISessionValidator sessions,
        ICurrentUser current,
        IPermissionService permissions,
        INotificationService notifications,
        GrantApprovals grants,
        AccountApprovals accounts,
        IOptions<PlatformOptions> options,
        TimeProvider time,
        CancellationToken ct)
    {
        var user = await db.Set<User>().FirstOrDefaultAsync(u => u.Id == id && u.Type == UserType.Staff, ct);
        if (user is null)
        {
            return Error.NotFound(nameof(User), id).ToProblem();
        }

        var mayManage = await EnsureMayManageAsync(user.Id, db, current, permissions, ct);
        if (mayManage.IsFailure)
        {
            return mayManage.Error!.ToProblem();
        }

        // A new account's numbers are its creator's word until an administrator who may approve grants gives or approves its
        // access: a reset before would send its password to them, to the creator's own phone if they gave it (ID-2).
        if (await grants.NewAccountUncheckedAsync(user.Id, ct))
        {
            return Error.Rule("user.new_account_unchecked",
                $"{user.DisplayName}'s account is new: its temporary password goes to its mobile number and e-mail address once its roles are given, and not before. An administrator who may approve grants gives them by opening the user and saving, or by approving the request. If that request was withdrawn or refused, add the roles again.").ToProblem();
        }

        var sendable = !string.IsNullOrWhiteSpace(user.Phone) || !string.IsNullOrWhiteSpace(user.Email);
        var email = request?.Email is { } given && !string.IsNullOrWhiteSpace(given) ? given.Trim() : null;
        var phone = Phone.Normalize(request?.Phone);
        if (sendable && (email is not null || phone is not null))
        {
            return Error.Rule("user.reset_has_contact",
                $"The temporary password goes to {user.DisplayName}'s own mobile number and e-mail address. To send it elsewhere, change them first: another administrator approves it.").ToProblem();
        }

        if (!sendable)
        {
            if (email is null && phone is null)
            {
                return Error.Field("phone", $"{user.DisplayName} has no mobile number or e-mail address. Enter their own: the temporary password goes there, and nobody is shown it.").ToProblem();
            }

            var decided = await accounts.DecideAsync(user.Id, ct);
            if (decided.IsFailure)
            {
                return decided.Error!.ToProblem();
            }

            if (decided.Value == GrantDecision.Ask)
            {
                var asked = await accounts.AskPasswordResetAsync(user, phone, email, ct);
                return asked.IsFailure ? asked.Error!.ToProblem() : TypedResults.Accepted($"/api/v1/approvals/{asked.Value.Id}", asked.Value);
            }

            // Nobody else may approve it: the holder's details become the account's at once, and the password goes there.
            user.Phone = phone;
            user.Email = email;
            grants.AuditMadeAlone(decided.Value, nameof(User), user.Id, $"contact details of {user.UserName} given with a password reset, and the temporary password sent there");
        }

        var now = time.GetUtcNow();
        var (password, ended) = await AccountApprovals.ResetPasswordAsync(db, user, hashing, options, now, ct);
        var expiresAt = user.TemporaryPasswordExpiresAt!.Value;
        var sentTo = CredentialNotices.QueueTemporaryPassword(notifications, user, password, expiresAt, now);
        audit.Add(new AuditEntry(AuditCategories.Security, "user.password_reset", $"Password reset for {user.UserName}, the temporary password sent to their {string.Join(" and ", sentTo)}")
        {
            EntityType = nameof(User),
            EntityId = user.Id.ToString(),
            Severity = AuditSeverity.Warning,
        });
        CredentialNotices.QueueEmail(notifications, user, CredentialNotices.PasswordReset, now);
        await db.SaveChangesAsync(ct);
        AccountApprovals.Invalidate(sessions, ended);
        await CredentialNotices.SendInAppAsync(notifications, user, CredentialNotices.PasswordReset, ct);
        return TypedResults.Ok(new PasswordResetResponse(user.Id, sentTo, expiresAt));
    }

    private static async Task<IResult> UnlockUser(Guid id, HospitalDbContext db, IAuditLogger audit, ICurrentUser current, IPermissionService permissions, CancellationToken ct)
    {
        var user = await db.Set<User>().FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null)
        {
            return Error.NotFound(nameof(User), id).ToProblem();
        }

        var mayManage = await EnsureMayManageAsync(user.Id, db, current, permissions, ct);
        if (mayManage.IsFailure)
        {
            return mayManage.Error!.ToProblem();
        }

        user.FailedLoginCount = 0;
        user.LastFailedLoginAt = null;
        user.LockoutEndsAt = null;
        audit.Add(new AuditEntry(AuditCategories.Security, "user.unlocked", $"Unlocked {user.UserName}") { EntityType = nameof(User), EntityId = user.Id.ToString() });
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>A two-step verification reset waits for a second administrator (<see cref="AccountApprovals"/>); nothing changes until then.</summary>
    private static async Task<IResult> ResetMfa(
        Guid id,
        HospitalDbContext db,
        IAuditLogger audit,
        ISessionValidator sessions,
        ICurrentUser current,
        IPermissionService permissions,
        INotificationService notifications,
        GrantApprovals grants,
        AccountApprovals accounts,
        TimeProvider time,
        CancellationToken ct)
    {
        var user = await db.Set<User>().FirstOrDefaultAsync(u => u.Id == id && u.Type == UserType.Staff, ct);
        if (user is null)
        {
            return Error.NotFound(nameof(User), id).ToProblem();
        }

        var mayManage = await EnsureMayManageAsync(user.Id, db, current, permissions, ct);
        if (mayManage.IsFailure)
        {
            return mayManage.Error!.ToProblem();
        }

        var decision = await accounts.DecideAsync(user.Id, ct);
        if (decision.IsFailure)
        {
            return decision.Error!.ToProblem();
        }

        if (decision.Value == GrantDecision.Ask)
        {
            var asked = await accounts.AskMfaResetAsync(user, ct);
            return asked.IsFailure ? asked.Error!.ToProblem() : TypedResults.Accepted($"/api/v1/approvals/{asked.Value.Id}", asked.Value);
        }

        var now = time.GetUtcNow();
        var ended = await AccountApprovals.ResetMfaAsync(db, user, now, ct);
        audit.Add(new AuditEntry(AuditCategories.Security, "user.mfa_reset", $"Two-step verification reset for {user.UserName}")
        {
            EntityType = nameof(User),
            EntityId = user.Id.ToString(),
            Severity = AuditSeverity.Warning,
        });
        grants.AuditMadeAlone(decision.Value, nameof(User), user.Id, $"two-step verification reset for {user.UserName}");
        CredentialNotices.QueueEmail(notifications, user, CredentialNotices.MfaReset, now);
        await db.SaveChangesAsync(ct);
        AccountApprovals.Invalidate(sessions, ended);
        await CredentialNotices.SendInAppAsync(notifications, user, CredentialNotices.MfaReset, ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> RevokeSessions(
        Guid id,
        HospitalDbContext db,
        IAuditLogger audit,
        ISessionValidator sessions,
        ICurrentUser current,
        IPermissionService permissions,
        TimeProvider time,
        CancellationToken ct)
    {
        var mayManage = await EnsureMayManageAsync(id, db, current, permissions, ct);
        if (mayManage.IsFailure)
        {
            return mayManage.Error!.ToProblem();
        }

        var ended = await AccountApprovals.RevokeAllSessionsAsync(db, id, "revoked_by_admin", time.GetUtcNow(), ct);
        audit.Add(new AuditEntry(AuditCategories.Security, "user.sessions_revoked", "All sessions revoked") { EntityType = nameof(User), EntityId = id.ToString() });
        await db.SaveChangesAsync(ct);
        AccountApprovals.Invalidate(sessions, ended);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> ListRoles(HospitalDbContext db, CancellationToken ct) =>
        TypedResults.Ok(await db.Set<Role>()
            .OrderByDescending(r => r.IsSystem).ThenBy(r => r.Name)
            .Select(r => new RoleListItem(
                r.Id, r.Name, r.Description, r.IsSystem, r.Permissions.Count, db.Set<UserRole>().Count(ur => ur.RoleId == r.Id), r.IsActive,
                db.Set<UserRole>().Count(ur => ur.RoleId == r.Id
                    && db.Set<User>().Any(u => u.Id == ur.UserId && u.IsActive && u.Type == UserType.Staff)
                    && !db.Set<UserRole>().Any(other => other.UserId == ur.UserId && other.RoleId != r.Id && other.Role!.IsActive)),
                r.Name != SystemRoles.SuperAdmin && r.Name != SystemRoles.Patient,
                r.Version))
            .ToListAsync(ct));

    private static async Task<IResult> GetRole(Guid id, HospitalDbContext db, GrantApprovals grants, CancellationToken ct)
    {
        var role = await db.Set<Role>().Include(r => r.Permissions).FirstOrDefaultAsync(r => r.Id == id, ct);
        return role is null
            ? Error.NotFound(nameof(Role), id).ToProblem()
            : TypedResults.Ok(new RoleDetail(role.Id, role.Name, role.Description, role.IsSystem, role.Permissions.Select(p => p.Permission).OrderBy(p => p).ToList(), role.Version,
                await grants.PendingForRoleAsync(role.Id, ct), role.IsActive, await grants.PendingActivationAsync(role.Id, ct)));
    }

    /// <summary>
    /// Turns a role off, or back on (<see cref="Role.IsActive"/>). Off narrows access, at once: its holders lose what it
    /// gives from their next request. On gives everyone who holds it back what it holds: at once by an administrator who may
    /// approve grants and does not hold the role, and otherwise once one approves it, as giving the role to each of them
    /// would be (<see cref="GrantApprovals.DecideAccessAsync"/>). The
    /// Super Administrator's role is how the hospital is administered and every portal account holds the Patient role
    /// (which the patient portal's switch turns off), so neither is ever off; and nobody turns off a role they hold, which
    /// would take their own access with nobody to give it back.
    /// </summary>
    private static async Task<IResult> SetRoleActive(
        Guid id,
        SetRoleActiveRequest request,
        HospitalDbContext db,
        IAuditLogger audit,
        ICurrentUser current,
        IPermissionService permissions,
        GrantApprovals grants,
        CancellationToken ct)
    {
        var role = await db.Set<Role>().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (role is null)
        {
            return Error.NotFound(nameof(Role), id).ToProblem();
        }

        var on = request.Active!.Value;
        var holds = current.UserId is { } me && await db.Set<UserRole>().AnyAsync(ur => ur.UserId == me && ur.RoleId == role.Id, ct);
        if (RoleSwitchRefusal(role.Name, on, holds) is { } refused)
        {
            return refused.ToProblem();
        }

        if (role.IsActive == on)
        {
            return TypedResults.NoContent();
        }

        // A switch shown before someone else changed the role is refused (REL-04), whether it changes the role now or asks
        // for it to be changed; the expected version also catches a change made between this read and the save.
        if (role.Version != request.Version)
        {
            return Error.ConcurrencyConflict.ToProblem();
        }

        db.SetExpectedVersion(role, request.Version);
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        if (!on)
        {
            // Turning a role off takes what it gives from everyone who holds it: an administrative permission among them
            // only someone who holds it may take away, as only they may give it.
            var gives = await db.Set<RolePermission>().Where(rp => rp.RoleId == role.Id).Select(rp => rp.Permission).ToListAsync(ct);
            var mayWithdraw = await EnsureMayWithdrawAsync(gives, current, permissions, "turn off this role", ct);
            if (mayWithdraw.IsFailure)
            {
                return mayWithdraw.Error!.ToProblem();
            }

            var holders = await db.Set<UserRole>().CountAsync(ur => ur.RoleId == role.Id, ct);
            role.IsActive = false;
            audit.Add(new AuditEntry(AuditCategories.Admin, RoleDeactivatedAction, $"Turned off the role {role.Name}")
            {
                EntityType = nameof(Role),
                EntityId = role.Id.ToString(),
                Details = new { reason, holders },
                Severity = AuditSeverity.Warning,
            });
            await db.SaveChangesAsync(ct);
            permissions.InvalidateAll();
            return TypedResults.NoContent();
        }

        // Turning it back on gives its holders what it holds: the administrative permissions among them only someone who
        // holds them may give or approve; and someone who holds the role gives it to themselves.
        var decision = await grants.DecideAccessAsync(holds, await grants.AdministrativeAsync([role.Id], ct), ct, await grants.HoldersAsync(role.Id, ct));
        if (decision.IsFailure)
        {
            return decision.Error!.ToProblem();
        }

        if (decision.Value == GrantDecision.Ask)
        {
            var asked = await grants.AskToActivateRoleAsync(role, reason, ct);
            return asked.IsFailure ? asked.Error!.ToProblem() : TypedResults.Accepted($"/api/v1/approvals/{asked.Value.Id}", asked.Value);
        }

        role.IsActive = true;
        audit.Add(new AuditEntry(AuditCategories.Admin, GrantApprovals.RoleReactivatedAction, $"Turned the role {role.Name} back on")
        {
            EntityType = nameof(Role),
            EntityId = role.Id.ToString(),
            Details = new { reason },
            Severity = AuditSeverity.Warning,
        });
        grants.AuditGivenAlone(decision.Value, nameof(Role), role.Id, $"the role {role.Name} turned back on", reason);
        var overtaken = await grants.OvertakeAsync(GrantApprovals.RoleActivationKind, nameof(Role), role.Id, ct);
        await db.SaveChangesAsync(ct);
        permissions.InvalidateAll();
        await grants.TellOvertakenAsync(overtaken, ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// Why the role named <paramref name="roleName"/> may not be turned on (<paramref name="on"/>) or off by someone who
    /// holds it, or not (<paramref name="holds"/>); null when it may. The Super Administrator and Patient roles are never
    /// switched, and nobody turns off a role they hold. Turning a held role on is not refused here: it waits for someone
    /// else, as access given to oneself does (<see cref="GrantApprovals.DecideAccessAsync"/>).
    /// </summary>
    internal static Error? RoleSwitchRefusal(string roleName, bool on, bool holds) => roleName switch
    {
        SystemRoles.SuperAdmin => Error.Rule("role.protected", "The Super Administrator role cannot be turned off: it is how the hospital is administered."),
        SystemRoles.Patient => Error.Rule("role.protected",
            "The Patient role cannot be turned off: every patient portal account holds it. To stop patients signing in, turn off the patient portal under Hospital setup, Features."),
        _ when !on && holds => Error.Rule("role.self_deactivate",
            "You hold this role, so turning it off would take your own access. Ask another administrator to turn it off."),
        _ => null,
    };

    private static async Task<IResult> CreateRole(
        SaveRoleRequest request,
        HospitalDbContext db,
        PermissionRegistry registry,
        IAuditLogger audit,
        ICurrentUser current,
        IPermissionService permissions,
        GrantApprovals grants,
        CancellationToken ct)
    {
        if (await db.Set<Role>().AnyAsync(r => r.Name == request.Name.Trim(), ct))
        {
            return Error.Conflict("role.duplicate", "A role with that name already exists.").ToProblem();
        }

        var invalid = InvalidPermissions(request.Permissions, registry);
        if (invalid is not null)
        {
            return invalid.ToProblem();
        }

        var mayGrant = await EnsureMayGrantAsync(request.Permissions, current, permissions, ct);
        if (mayGrant.IsFailure)
        {
            return mayGrant.Error!.ToProblem();
        }

        // A new role's permissions are access given to whoever will hold it: at once by an administrator who may approve
        // grants, or once one approves them.
        var wanted = request.Permissions.Distinct(StringComparer.Ordinal).ToList();
        var decision = GrantDecision.Ask;
        if (wanted.Count > 0)
        {
            var decided = await grants.DecideAccessAsync(self: false, [.. wanted.Where(PlatformPermissions.IsAdministrative)], ct);
            if (decided.IsFailure)
            {
                return decided.Error!.ToProblem();
            }

            decision = decided.Value;
        }

        var ask = wanted.Count > 0 && decision == GrantDecision.Ask;
        var role = new Role { Name = request.Name.Trim(), Description = request.Description?.Trim() };
        if (!ask)
        {
            role.Permissions.AddRange(wanted.Select(p => new RolePermission { RoleId = role.Id, Permission = p }));
        }

        db.Add(role);
        audit.Add(new AuditEntry(AuditCategories.Admin, "role.created", $"Created role {role.Name}")
        {
            EntityType = nameof(Role),
            EntityId = role.Id.ToString(),
            Details = new { permissions = ask ? [] : wanted, asked = ask ? wanted : [] },
        });
        if (!ask && wanted.Count > 0)
        {
            grants.AuditGivenAlone(decision, nameof(Role), role.Id, $"the role {role.Name}, created with {string.Join(", ", wanted)}", request.Reason);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        PendingRoleGrant? pending = null;
        if (ask)
        {
            var asked = await grants.AskForRoleAsync(role, wanted, request.Reason, ct);
            if (asked.IsFailure)
            {
                return asked.Error!.ToProblem();
            }

            pending = new PendingRoleGrant(asked.Value.Id, wanted, asked.Value.RequestedByName, asked.Value.RequestedAt);
        }

        await transaction.CommitAsync(ct);
        return TypedResults.Created($"/api/v1/admin/roles/{role.Id}",
            new RoleDetail(role.Id, role.Name, role.Description, false, [.. role.Permissions.Select(p => p.Permission).Order(StringComparer.Ordinal)], role.Version, pending));
    }

    private static async Task<IResult> UpdateRole(
        Guid id,
        SaveRoleRequest request,
        HospitalDbContext db,
        PermissionRegistry registry,
        IPermissionService permissions,
        IAuditLogger audit,
        ICurrentUser current,
        GrantApprovals grants,
        TimeProvider time,
        CancellationToken ct)
    {
        var role = await db.Set<Role>().Include(r => r.Permissions).FirstOrDefaultAsync(r => r.Id == id, ct);
        if (role is null)
        {
            return Error.NotFound(nameof(Role), id).ToProblem();
        }

        if (role.Name == SystemRoles.SuperAdmin)
        {
            return Error.Rule("role.protected", "The Super Administrator role cannot be changed.").ToProblem();
        }

        // Every portal account holds this role: a staff permission added to it would reach every patient.
        if (role.Name == SystemRoles.Patient)
        {
            return Error.Rule("role.protected", "The Patient role cannot be changed.").ToProblem();
        }

        var invalid = InvalidPermissions(request.Permissions, registry);
        if (invalid is not null)
        {
            return invalid.ToProblem();
        }

        // Adding a permission to a role is granting it to everyone who holds the role, the editor included; taking one away
        // withdraws it from them, which for an administrative one is only for someone who holds it too.
        var mayGrant = await EnsureMayGrantAsync(request.Permissions.Where(p => role.Permissions.All(x => x.Permission != p)), current, permissions, ct);
        if (mayGrant.IsFailure)
        {
            return mayGrant.Error!.ToProblem();
        }

        var mayWithdraw = await EnsureMayWithdrawAsync(
            role.Permissions.Select(p => p.Permission).Where(p => !request.Permissions.Contains(p, StringComparer.Ordinal)), current, permissions,
            "take them from this role", ct);
        if (mayWithdraw.IsFailure)
        {
            return mayWithdraw.Error!.ToProblem();
        }

        if (request.Version is { } version)
        {
            db.SetExpectedVersion(role, version);
        }

        if (!role.IsSystem)
        {
            role.Name = request.Name.Trim();
        }

        role.Description = request.Description?.Trim();
        var wanted = request.Permissions.Distinct().ToHashSet(StringComparer.Ordinal);

        // Permissions taken away apply at once. Those added an administrator who may approve grants gives at once, with those
        // already waiting that the form still has, unless they hold the role: adding to a role you hold is giving them to
        // yourself. Otherwise they wait for one, unless they already wait.
        var removed = role.Permissions.Where(p => !wanted.Contains(p.Permission)).Select(p => p.Permission).ToList();
        role.Permissions.RemoveAll(p => !wanted.Contains(p.Permission));
        var pending = await grants.PendingForRoleAsync(role.Id, ct);
        var self = current.UserId is { } me && await db.Set<UserRole>().AnyAsync(ur => ur.UserId == me && ur.RoleId == role.Id, ct);
        var decides = pending is not null && !self && await grants.MayGiveAloneAsync(ct);
        var waiting = decides ? null : pending;
        var adding = wanted.Where(p => role.Permissions.All(x => x.Permission != p) && waiting?.Permissions.Contains(p) != true).Order(StringComparer.Ordinal).ToList();
        var decision = GrantDecision.Ask;
        if (adding.Count > 0)
        {
            // Its holders never approve it (it gives them the permissions too): the grant does not wait for them.
            var decided = await grants.DecideAccessAsync(self, [.. adding.Where(PlatformPermissions.IsAdministrative)], ct, await grants.HoldersAsync(role.Id, ct));
            if (decided.IsFailure)
            {
                return decided.Error!.ToProblem();
            }

            decision = decided.Value;
        }

        var giveNow = adding.Count > 0 && decision != GrantDecision.Ask;
        List<string> added = giveNow ? adding : [];
        role.Permissions.AddRange(added.Select(p => new RolePermission { RoleId = role.Id, Permission = p }));
        role.UpdatedAt = time.GetUtcNow(); // force a version bump even when only child rows change

        audit.Add(new AuditEntry(AuditCategories.Admin, "role.permissions_changed", $"Updated role {role.Name}")
        {
            EntityType = nameof(Role),
            EntityId = role.Id.ToString(),
            Details = new { added, removed, asked = giveNow ? [] : adding },
            Severity = AuditSeverity.Warning,
        });
        if (giveNow)
        {
            grants.AuditGivenAlone(decision, nameof(Role), role.Id, $"the role {role.Name}: {string.Join(", ", added)}", request.Reason);
        }

        // What waited for this role and is now in it needs no approval any more.
        var overtaken = decides && pending!.Permissions.All(p => role.Permissions.Any(x => x.Permission == p))
            ? await grants.OvertakeAsync(GrantApprovals.RoleGrantKind, nameof(Role), role.Id, ct)
            : null;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        ApprovalRequestDto? asked = null;
        if (adding.Count > 0 && !giveNow)
        {
            var requested = await grants.AskForRoleAsync(role, adding, request.Reason, ct);
            if (requested.IsFailure)
            {
                return requested.Error!.ToProblem();
            }

            asked = requested.Value;
        }

        await transaction.CommitAsync(ct);
        permissions.InvalidateAll();
        await grants.TellOvertakenAsync(overtaken, ct);
        return asked is null ? TypedResults.NoContent() : TypedResults.Accepted($"/api/v1/approvals/{asked.Id}", asked);
    }

    private static async Task<IResult> DeleteRole(Guid id, HospitalDbContext db, IAuditLogger audit, CancellationToken ct)
    {
        var role = await db.Set<Role>().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (role is null)
        {
            return Error.NotFound(nameof(Role), id).ToProblem();
        }

        if (role.IsSystem)
        {
            return Error.Rule("role.protected", "Built-in roles cannot be deleted.").ToProblem();
        }

        if (await db.Set<UserRole>().AnyAsync(ur => ur.RoleId == id, ct))
        {
            return Error.Rule("role.in_use", "Remove this role from all users before deleting it.").ToProblem();
        }

        db.Remove(role);
        audit.Add(new AuditEntry(AuditCategories.Admin, "role.deleted", $"Deleted role {role.Name}") { EntityType = nameof(Role), EntityId = role.Id.ToString() });
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static Error? InvalidPermissions(IReadOnlyList<string> permissions, PermissionRegistry registry)
    {
        if (permissions.Contains(PermissionRegistry.Wildcard))
        {
            return Error.Field("permissions", "The all-access permission is reserved for the Super Administrator role.");
        }

        var unknown = permissions.Where(p => !registry.IsDefined(p)).ToList();
        return unknown.Count == 0 ? null : Error.Field("permissions", $"Unknown permission(s): {string.Join(", ", unknown)}");
    }

    /// <summary>
    /// A role that carries administrative permissions can only be given by someone who holds them (and only a Super
    /// Administrator grants that role). Clinical and business roles are the user administrators' everyday work.
    /// </summary>
    internal static async Task<Result> ValidateRoleAssignmentAsync(IReadOnlyList<Guid> roleIds, HospitalDbContext db, ICurrentUser current, IPermissionService permissions, CancellationToken ct)
    {
        var roles = await db.Set<Role>().Where(r => roleIds.Contains(r.Id)).Select(r => r.Name).ToListAsync(ct);
        if (roles.Count != roleIds.Distinct().Count())
        {
            return Error.Field("roleIds", "One or more roles do not exist.");
        }

        if (roles.Contains(SystemRoles.Patient))
        {
            return Error.Field("roleIds", "The Patient role is reserved for portal accounts.");
        }

        var granted = await db.Set<RolePermission>().Where(rp => roleIds.Contains(rp.RoleId)).Select(rp => rp.Permission).Distinct().ToListAsync(ct);
        var mayGrant = await EnsureMayGrantAsync(granted, current, permissions, ct);
        if (mayGrant.IsFailure && roles.Contains(SystemRoles.SuperAdmin))
        {
            return Error.Forbidden("role.escalation", "Only a Super Administrator can grant the Super Administrator role.");
        }

        return mayGrant;
    }

    /// <summary>Nobody gives out an administrative permission they do not hold themselves.</summary>
    internal static async Task<Result> EnsureMayGrantAsync(IEnumerable<string> permissionsToGrant, ICurrentUser current, IPermissionService permissions, CancellationToken ct)
    {
        var held = await CallerPermissionsAsync(current, permissions, ct);
        if (held.Contains(PermissionRegistry.Wildcard))
        {
            return Result.Success();
        }

        var missing = permissionsToGrant.Where(PlatformPermissions.IsAdministrative).Where(p => !held.Contains(p)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return missing.Count == 0
            ? Result.Success()
            : Error.Forbidden("role.escalation", $"Only an administrator who holds these permissions can give them: {string.Join(", ", missing)}.");
    }

    /// <summary>
    /// Nobody takes an administrative permission away from those who hold it through a role (the permission taken from the
    /// role, or the role turned off) unless they hold it themselves: a role editor without, say, the permission to approve
    /// grants or to read the audit trail could otherwise leave the hospital with nobody who may. <paramref name="what"/>
    /// says what is refused: "turn off this role".
    /// </summary>
    internal static async Task<Result> EnsureMayWithdrawAsync(
        IEnumerable<string> permissionsToWithdraw, ICurrentUser current, IPermissionService permissions, string what, CancellationToken ct)
    {
        var held = await CallerPermissionsAsync(current, permissions, ct);
        if (held.Contains(PermissionRegistry.Wildcard))
        {
            return Result.Success();
        }

        var missing = permissionsToWithdraw.Where(PlatformPermissions.IsAdministrative).Where(p => !held.Contains(p)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return missing.Count == 0
            ? Result.Success()
            : Error.Forbidden("role.more_privileged",
                $"Only an administrator who holds {(missing.Count == 1 ? "this permission" : "these permissions")} can {what}: {string.Join(", ", missing)}.");
    }

    /// <summary>
    /// Changing another account (its roles, status, password, two-step verification or sessions) needs every
    /// administrative permission that account holds. Otherwise a password reset would hand the administrator control
    /// they were never given: a hospital administrator could take over a Super Administrator.
    /// </summary>
    internal static async Task<Result> EnsureMayManageAsync(Guid targetId, HospitalDbContext db, ICurrentUser current, IPermissionService permissions, CancellationToken ct)
    {
        var held = await CallerPermissionsAsync(current, permissions, ct);
        if (held.Contains(PermissionRegistry.Wildcard))
        {
            return Result.Success();
        }

        // From the account's roles, the account and its roles active or not: a deactivated Super Administrator is still one,
        // and a role turned off may be turned on again.
        var target = await (from ur in db.Set<UserRole>()
                            join rp in db.Set<RolePermission>() on ur.RoleId equals rp.RoleId
                            where ur.UserId == targetId
                            select rp.Permission).Distinct().ToListAsync(ct);
        return target.Where(PlatformPermissions.IsAdministrative).All(held.Contains)
            ? Result.Success()
            : Error.Forbidden("user.more_privileged", "This account has administrative permissions you do not hold, so only an administrator who holds them can change it.");
    }

    private static async Task<IReadOnlySet<string>> CallerPermissionsAsync(ICurrentUser current, IPermissionService permissions, CancellationToken ct) =>
        current.UserId is { } callerId ? await permissions.GetPermissionsAsync(callerId, ct) : new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Whether these roles hold the Super Administrator's, which works in every facility, as signing in has it.</summary>
    private static Task<bool> HoldsSuperAdministratorAsync(HospitalDbContext db, IReadOnlyCollection<Guid> roleIds, CancellationToken ct) =>
        db.Set<Role>().AnyAsync(r => roleIds.Contains(r.Id) && r.Name == SystemRoles.SuperAdmin, ct);

    /// <summary>The names of these roles and facilities, deleted ones included, for an audit entry to name what it gave or took.</summary>
    private static async Task<GrantNames> GrantNamesAsync(HospitalDbContext db, IEnumerable<Guid> roleIds, IEnumerable<Guid> facilityIds, CancellationToken ct)
    {
        var roles = roleIds.Distinct().ToList();
        var facilities = facilityIds.Distinct().ToList();
        return new GrantNames(
            await db.Set<Role>().IgnoreQueryFilters().Where(r => roles.Contains(r.Id)).Select(r => new { r.Id, r.Name }).ToDictionaryAsync(r => r.Id, r => r.Name, ct),
            await db.Set<Facility>().IgnoreQueryFilters().Where(f => facilities.Contains(f.Id)).Select(f => new { f.Id, f.Name }).ToDictionaryAsync(f => f.Id, f => f.Name, ct));
    }

    private static UserDetail ToDetail(User user) => new(
        user.Id, user.UserName, user.DisplayName, user.Email, user.Phone, user.IsActive, user.MfaEnabled, user.MustChangePassword,
        user.LastLoginAt, user.LockoutEndsAt, user.PractitionerId, user.DefaultFacilityId,
        user.Roles.Select(r => r.RoleId).ToList(), user.AllFacilities, user.Facilities.Select(f => f.FacilityId).ToList(), user.Version);

    /// <summary>When a temporary password given out now stops working (ASVS V6.4.1).</summary>
    private static DateTimeOffset TemporaryPasswordExpiry(IOptions<PlatformOptions> options, TimeProvider time) =>
        time.GetUtcNow() + TimeSpan.FromHours(Math.Max(1, options.Value.Security.TemporaryPasswordHours));

    /// <summary>
    /// A random temporary password the password policy accepts. A random code matches the breached-password set by chance
    /// about once in a million (<see cref="BreachedPasswords"/>), and the policy would then refuse it and fail the request, so
    /// such a code is drawn again.
    /// </summary>
    internal static string GenerateTemporaryPassword() => GenerateTemporaryPassword(
        () => $"{SecretTokens.NewReadableCode(4)}-{SecretTokens.NewReadableCode(4)}-{SecretTokens.NewReadableCode(4)}");

    internal static string GenerateTemporaryPassword(Func<string> draw)
    {
        string password;
        do
        {
            password = draw();
        }
        while (PasswordPolicy.IsKnownToAttackers(password));

        return password;
    }

    /// <summary>Roles and facilities as a user's audit entries list them: by id and name, in order of name.</summary>
    private sealed record GrantNames(IReadOnlyDictionary<Guid, string> RoleNames, IReadOnlyDictionary<Guid, string> FacilityNames)
    {
        public List<Grant> Roles(IEnumerable<Guid> ids) => Named(ids, RoleNames);

        public List<Grant> Facilities(IEnumerable<Guid> ids) => Named(ids, FacilityNames);

        private static List<Grant> Named(IEnumerable<Guid> ids, IReadOnlyDictionary<Guid, string> names) =>
            [.. ids.Distinct().Select(id => new Grant(id, names.GetValueOrDefault(id))).OrderBy(g => g.Name, StringComparer.Ordinal).ThenBy(g => g.Id)];
    }

    private sealed record Grant(Guid Id, string? Name);
}
