using System.Net;
using System.Net.Http.Json;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A new account's temporary password on a hospital's live server (review of 2 December 2026, ID-2, MAKER-CHECKER.md slice
/// 4). The administrator who made an account was shown its temporary password, or chose it, and gave its mobile number and
/// e-mail address alone, which the administrator approving its roles never saw: giving numbers of their own, they signed in
/// as the new member of staff once the roles were approved. Now nobody chooses or is shown the password: it goes to the
/// account's own numbers once the second administrator, shown them in full, approves the account, and nobody can sign in
/// to it before. (A training or test server, with demonstration data, still shows it: the other tests make accounts so.)
/// </summary>
public sealed class NewAccountPasswordTests(HospitalServer server)
{
    private const string UsersPath = "/api/v1/admin/users";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Nobody_is_shown_a_new_accounts_password_which_goes_to_the_numbers_the_approver_saw_once_approved()
    {
        var hospitalAdmin = await server.SignInAsync(Users.HospitalAdmin);
        var nurse = (await hospitalAdmin.GetAsync<List<RoleListItem>>("/api/v1/admin/roles")).Single(r => r.Name == "Nurse").Id;
        var facilityId = (await hospitalAdmin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId.ShouldNotBeNull();
        var name = "it-new-nurse-" + Guid.NewGuid().ToString("N")[..8];
        var mobile = "9" + Random.Shared.Next(100_000_000, 999_999_999);
        var phone = Phone.Normalize(mobile).ShouldNotBeNull();

        using (server.AsLiveServer())
        {
            // With neither SMS nor e-mail set up, there is no way to send a new account its password.
            using (var unsendable = await hospitalAdmin.SendRawAsync(HttpMethod.Post, UsersPath, Request(name, nurse, facilityId, mobile)))
            {
                unsendable.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
                (await unsendable.Content.ReadAsStringAsync(Ct)).ShouldContain("Set up SMS or e-mail");
            }

            try
            {
                // SMS on for the hospital but switched off at the account's facility: the facility's setting is the one its
                // messages go by.
                await SetSmsAsync(new { enabled = true, provider = "msg91" }, facility: null);
                await SetSmsAsync(new { enabled = false, provider = "msg91" }, facilityId);
                using (var off = await hospitalAdmin.SendRawAsync(HttpMethod.Post, UsersPath, Request(name, nurse, facilityId, mobile)))
                {
                    off.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
                    (await off.Content.ReadAsStringAsync(Ct)).ShouldContain("Set up SMS or e-mail");
                }

                // SMS set up for the facility alone is enough. The account is asked for by an administrator whose name has
                // braces in it, which the audit's summary writes as it is.
                await SetSmsAsync(null, facility: null);
                await SetSmsAsync(new { enabled = true, provider = "msg91" }, facilityId);
                await RenameAsync(Users.HospitalAdmin, "Hospital Admin {IT}");
                var braced = await server.SignInFromDeviceAsync(Users.HospitalAdmin, server.Desktop.Id, server.Desktop.Secret);
                await MakeAndApproveAsync(braced, name, nurse, facilityId, mobile, phone);
            }
            finally
            {
                await RenameAsync(Users.HospitalAdmin, null);
                await SetSmsAsync(null, facility: null);
                await SetSmsAsync(null, facilityId);
            }
        }
    }

    private string? _nameBefore;

    /// <summary>A seeded account's display name changed for the test (null puts back the one it had).</summary>
    private async Task RenameAsync(string userName, string? displayName)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var user = await db.Set<User>().SingleAsync(u => u.UserName == userName, CancellationToken.None);
        if (displayName is not null)
        {
            _nameBefore ??= user.DisplayName;
            user.DisplayName = displayName;
        }
        else if (_nameBefore is not null)
        {
            user.DisplayName = _nameBefore;
        }

        await db.SaveChangesAsync(CancellationToken.None);
    }

    private async Task MakeAndApproveAsync(ApiClient hospitalAdmin, string name, Guid nurse, Guid facilityId, string mobile, string phone)
    {
        {
            // A password the administrator chooses is known to them; an account with no number or address has nowhere to send one.
            using (var chosen = await hospitalAdmin.SendRawAsync(HttpMethod.Post, UsersPath, Request(name, nurse, facilityId, mobile) with { TemporaryPassword = "It-chosen-" + Guid.NewGuid().ToString("N") }))
            {
                chosen.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
                (await chosen.Content.ReadAsStringAsync(Ct)).ShouldContain("temporaryPassword");
            }

            using (var nowhere = await hospitalAdmin.SendRawAsync(HttpMethod.Post, UsersPath, Request(name, nurse, facilityId, phone: null)))
            {
                nowhere.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
                (await nowhere.Content.ReadAsStringAsync(Ct)).ShouldContain("own mobile number or e-mail address");
            }

            // Made: nobody is shown its password, and none is sent while its roles wait for the other administrator.
            using var made = await hospitalAdmin.SendRawAsync(HttpMethod.Post, UsersPath, Request(name, nurse, facilityId, mobile));
            made.StatusCode.ShouldBe(HttpStatusCode.Created);
            (await made.Content.ReadAsStringAsync(Ct)).ShouldNotContain("temporaryPassword");
            var created = (await made.Content.ReadFromJsonAsync<NewAccountResponse>(ApiClient.Json, Ct)).ShouldNotBeNull();
            (created.Sent, created.ExpiresAt).ShouldBe((false, null));
            created.SentTo.ShouldBe([$"mobile {Phone.Mask(phone)}"]);
            var approvalId = created.ApprovalId.ShouldNotBeNull();
            (await PasswordsQueuedAsync(phone)).ShouldBe(0, "nobody knows a password of the account before it is approved");

            // Its creator cannot have one sent to the numbers they gave by resetting it before the approver has seen them.
            using (var reset = await hospitalAdmin.SendRawAsync(HttpMethod.Post, $"{UsersPath}/{created.UserId}/reset-password", new PasswordResetRequest(null, null)))
            {
                reset.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
                (await reset.Content.ReadAsStringAsync(Ct)).ShouldContain("user.new_account_unchecked");
            }

            (await PasswordsQueuedAsync(phone)).ShouldBe(0, "a reset sends nothing while the account's numbers wait for the approver");

            // The approver sees, in full, where it goes.
            var asked = await hospitalAdmin.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{approvalId}");
            asked.Details.ShouldContain(new ApprovalDetail("New account's mobile number", phone));
            asked.Details.ShouldContain(new ApprovalDetail("New account's e-mail address", "None"));

            // Approved: the password goes to the account's own mobile number, and signs in once, to be changed.
            var approved = await server.ApproveGrantAsync(approvalId);
            approved.Status.ShouldBe(ApprovalStatus.Approved);
            approved.Outcome.ShouldNotBeNull().ShouldContain("temporary password sent");
            (await PasswordsQueuedAsync(phone)).ShouldBe(1);
            var password = await server.TemporaryPasswordSentAsync(created.UserId);

            using var signIn = await server.Anonymous(ownAddress: true).Http.PostAsJsonAsync("/api/v1/auth/login",
                new LoginRequest(name, password, DeviceId: server.Desktop.Id, DeviceSecret: server.Desktop.Secret), ApiClient.Json, Ct);
            (await ApiClient.ReadAsync<AuthResult>(signIn, HttpMethod.Post, "/api/v1/auth/login")).Restriction.ShouldBe(AuthService.RestrictionPasswordChange);

            await using var scope = server.Services.CreateAsyncScope();
            (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
                    .CountAsync(e => e.Action == GrantApprovals.NewAccountPasswordAction && e.EntityId == created.UserId.ToString(), Ct))
                .ShouldBe(1);
        }
    }

    /// <summary>
    /// SMS for the hospital (<paramref name="facility"/> null) or a facility, switched on or off with a real provider (nothing
    /// is sent: the test server's outbox only queues), or the setting taken away (null).
    /// </summary>
    private async Task SetSmsAsync(object? value, Guid? facility)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
        if (value is null)
        {
            await settings.RemoveAsync("integrations.sms", facility, CancellationToken.None);
        }
        else
        {
            await settings.SetAsync("integrations.sms", value, facility, cancellationToken: Ct);
        }
    }

    private static CreateUserRequest Request(string name, Guid role, Guid facilityId, string? phone) =>
        new(name, "IT new nurse", Email: null, Phone: phone, [role], [facilityId], facilityId, PractitionerId: null, TemporaryPassword: null, Reason: "Joins ward 3.");

    /// <summary>The temporary passwords queued for <paramref name="phone"/> (the test server sends nothing: they wait in the outbox).</summary>
    private async Task<int> PasswordsQueuedAsync(string phone)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var messages = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<OutboxMessage>().AsNoTracking()
            .Where(m => m.Type == NotificationService.SmsType)
            .OrderByDescending(m => m.CreatedAt)
            .Take(500)
            .ToListAsync(Ct);
        return messages.Select(m => m.Read<NotificationDelivery>())
            .Count(d => d.TemplateKey == CredentialNotices.TemporaryPasswordTemplateKey && d.To == phone);
    }
}
