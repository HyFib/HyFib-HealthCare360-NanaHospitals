using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A discount is approved on the bill as it was asked about, and holds for that bill: a draft changed before the approval
/// is not approved, and one changed after it needs approving again before it is finalized. A user's own discount limit
/// removed, so a facility default applies, is weighed against every facility's default, not the approver's own.
/// </summary>
public sealed class DiscountApprovalBindingTests(HospitalServer server)
{
    private const string Bills = "/api/v1/billing/bills";
    private const string Limits = "/api/v1/billing/discount-limits";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_discount_asked_on_a_draft_that_changed_since_is_not_approved()
    {
        var (admin, billing, accountant) = await StaffAsync();
        var draft = await DraftAsync(admin, billing, 1_000m);
        var asked = await AskAsync(billing, draft, 90m);

        // A service is added before the approver gets to it: 90 % of more than was asked about.
        var physio = await ServiceAsync(admin, 500m);
        draft = await billing.GetAsync<BillDetail>($"{Bills}/{draft.Id}");
        await billing.PostAsync<BillDetail>($"{Bills}/{draft.Id}/lines", new AddBillLineRequest(physio.Id, 1m, null, null, null, null, draft.Version));

        (await RefusalAsync(accountant, $"/api/v1/billing/discount-approvals/{asked}/approve", new DecideDiscountRequest("Agreed")))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "billing.discount_bill_changed"));
        var after = await billing.GetAsync<BillDetail>($"{Bills}/{draft.Id}");
        (after.PendingDiscount, after.BillDiscountPercent, after.ApprovedDiscountAmount).ShouldBe((null, null, 0m));
    }

    [Fact]
    public async Task A_discount_approved_on_a_draft_that_changes_after_needs_approving_again()
    {
        var (admin, billing, accountant) = await StaffAsync();
        var draft = await DraftAsync(admin, billing, 1_000m);
        var physio = await ServiceAsync(admin, 1_000m);
        draft = await billing.PostAsync<BillDetail>($"{Bills}/{draft.Id}/lines", new AddBillLineRequest(physio.Id, 1m, null, null, null, null, draft.Version));

        // ₹1,800 off ₹2,000 of services, approved by the accountant.
        var asked = await AskAsync(billing, draft, null, 1_800m);
        using (var approved = await accountant.SendRawAsync(HttpMethod.Post, $"/api/v1/billing/discount-approvals/{asked}/approve", new DecideDiscountRequest("Agreed")))
        {
            approved.StatusCode.ShouldBe(HttpStatusCode.NoContent, await approved.Content.ReadAsStringAsync(Ct));
        }

        draft = await billing.GetAsync<BillDetail>($"{Bills}/{draft.Id}");
        draft.ApprovedDiscountAmount.ShouldBe(1_800m);

        // A service is taken off: the ₹1,800 would now be off ₹1,000. It was not approved for that bill.
        var line = $"{Bills}/{draft.Id}/lines/{draft.Lines.Single(l => l.ServiceItemId == physio.Id).Id}?version={draft.Version}";
        using var removal = await billing.SendRawAsync(HttpMethod.Delete, line);
        removal.StatusCode.ShouldBe(HttpStatusCode.OK, await removal.Content.ReadAsStringAsync(Ct));
        var removed = await ApiClient.ReadAsync<BillDetail>(removal, HttpMethod.Delete, line);
        removed.ApprovedDiscountAmount.ShouldBe(0m);
        (await RefusalAsync(billing, $"{Bills}/{draft.Id}/finalize", new BillVersionRequest(removed.Version)))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "billing.discount_needs_approval"));
    }

    [Fact]
    public async Task Removing_a_users_own_limit_waits_when_any_facilitys_default_gives_them_more()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var cashier = await server.SignInAsync(Users.Cashier);
        var cashierId = (await cashier.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("id").GetGuid();
        await using var setup = await DefaultsAsync(home: 5m, branch: 20m);

        // The cashier may give 10 % on their own. Removed, the default applies: 5 % here, where the administrator works, but
        // 20 % at the branch, where the cashier may work: a raise, which waits for a second approver.
        var limitId = await setup.LimitAsync(cashierId, 10m);
        using var response = await admin.SendRawAsync(HttpMethod.Delete, $"{Limits}/{limitId}");
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, text);
        var asked = JsonSerializer.Deserialize<ApprovalRequestDto>(text, ApiClient.Json).ShouldNotBeNull();
        setup.Asked(asked);
        asked.Details.Single(d => d.Label == "Own-authority discount limit").Value.ShouldBe("10% → the default (20%)");
    }

    [Fact]
    public async Task Setting_a_limit_equal_to_the_approvers_own_default_waits_when_the_users_other_facility_gives_less()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var cashier = await server.SignInAsync(Users.Cashier);
        var cashierId = (await cashier.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("id").GetGuid();
        await using var setup = await DefaultsAsync(home: 10m, branch: 0m);
        await setup.NoLimitAsync(cashierId);

        // 10 % is no raise at the hospital, where the administrator works, but the cashier may work at the branch, where they
        // give nothing on their own: a raise, which waits for a second approver.
        using var response = await admin.SendRawAsync(HttpMethod.Put, $"{Limits}/", new SaveDiscountLimitRequest(cashierId, 10m, null, "Counter cover"));
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, text);
        setup.Asked(JsonSerializer.Deserialize<ApprovalRequestDto>(text, ApiClient.Json).ShouldNotBeNull());
    }

    private async Task<(ApiClient Admin, ApiClient Billing, ApiClient Accountant)> StaffAsync() =>
        (await server.SignInAsync(Users.HospitalAdmin), await server.SignInAsync(Users.Billing), await server.SignInAsync(Users.Accountant));

    /// <summary>The billing desk asks for a discount above its own limit: the approval's id.</summary>
    private static async Task<Guid> AskAsync(ApiClient billing, BillDetail draft, decimal? percent, decimal? amount = null)
    {
        var outcome = await billing.PostAsync<DiscountOutcome>($"{Bills}/{draft.Id}/discount", new ApplyDiscountRequest(percent, amount, null, "Hospital staff's parent", draft.Version));
        outcome.Applied.ShouldBeFalse();
        return outcome.ApprovalId.ShouldNotBeNull();
    }

    private async Task<BillDetail> DraftAsync(ApiClient admin, ApiClient billing, decimal price)
    {
        var service = await ServiceAsync(admin, price);
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var patient = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mrs.", FirstName: TestPatients.FirstName("Kavitha"), MiddleName: null, LastName: "Discount" + Letters(8), Gender: Gender.Female,
            DateOfBirth: new DateOnly(1960, 1, 1).AddDays(Random.Shared.Next(365 * 20)), AgeYears: null, AgeMonths: null,
            Phone: "9" + string.Concat(Enumerable.Range(0, 9).Select(_ => Random.Shared.Next(10))), AlternatePhone: null, Email: null, Address: null,
            BloodGroup: null, MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null, Category: null, AbhaNumber: null,
            AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null, ConfirmedNotDuplicate: false));
        var draft = await billing.PostAsync<BillDetail>(Bills, new CreateBillRequest(null, patient.Id, null));
        return await billing.PostAsync<BillDetail>($"{Bills}/{draft.Id}/lines", new AddBillLineRequest(service.Id, 1m, null, null, null, null, draft.Version));
    }

    private Task<ServiceItemDto> ServiceAsync(ApiClient admin, decimal price) =>
        server.CreateServiceAsync(admin, new SaveServiceItemRequest(
            $"SV-{Letters(8)}", "Physiotherapy session", null, ServiceCategory.Physiotherapy, null, price, 0m, null, true, false, null, true, null));

    private static async Task<(HttpStatusCode Status, string? Code)> RefusalAsync(ApiClient api, string path, object body)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        using var problem = JsonDocument.Parse(text.Length == 0 ? "{}" : text);
        return (response.StatusCode, problem.RootElement.ValueKind == JsonValueKind.Object && problem.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null);
    }

    /// <summary>
    /// For the rest of the test: the facility default <paramref name="home"/> at the hospital, and a branch with
    /// <paramref name="branch"/>; then the hospital's default put back, the branch closed, the limit and the request it made
    /// taken away, because the server is shared.
    /// </summary>
    private async Task<Defaults> DefaultsAsync(decimal home, decimal branch)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
        var hospital = await db.Set<Facility>().OrderBy(f => f.CreatedAt).FirstAsync(Ct);
        var before = await settings.GetAsync<decimal?>(DiscountService.DefaultLimitSetting, hospital.Id, Ct);
        var sister = new Facility
        {
            Code = "B" + Letters(5).ToUpperInvariant(),
            Name = "Nana Hospitals, Hosur",
            Address = new Address { City = "Hosur", State = "Tamil Nadu", Country = "India" },
        };
        db.Add(sister);
        await db.SaveChangesAsync(Ct);
        await settings.SetAsync<decimal?>(DiscountService.DefaultLimitSetting, home, hospital.Id, cancellationToken: Ct);
        await settings.SetAsync<decimal?>(DiscountService.DefaultLimitSetting, branch, sister.Id, cancellationToken: Ct);
        return new Defaults(server, hospital.Id, before, sister.Id);
    }

    private sealed class Defaults(HospitalServer server, Guid hospitalId, decimal? hospitalDefault, Guid sisterId) : IAsyncDisposable
    {
        private Guid? _limitId;
        private ApprovalRequestDto? _asked;
        private (Guid UserId, decimal MaxPercent, decimal? MaxAmount, string? Notes)? _restore;

        /// <summary>The user's own limit of <paramref name="percent"/>, as if it had been set and approved before the test.</summary>
        public async Task<Guid> LimitAsync(Guid userId, decimal percent)
        {
            await using var scope = server.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            await db.Set<DiscountLimit>().Where(l => l.UserId == userId).ExecuteDeleteAsync(Ct);
            var limit = new DiscountLimit { UserId = userId, MaxPercent = percent };
            db.Add(limit);
            await db.SaveChangesAsync(Ct);
            _limitId = limit.Id;
            return limit.Id;
        }

        public void Asked(ApprovalRequestDto asked) => _asked = asked;

        /// <summary>The user has no limit of their own for the rest of the test; theirs is put back after.</summary>
        public async Task NoLimitAsync(Guid userId)
        {
            await using var scope = server.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var own = await db.Set<DiscountLimit>().AsNoTracking().FirstOrDefaultAsync(l => l.UserId == userId, Ct);
            if (own is not null)
            {
                _restore = (userId, own.MaxPercent, own.MaxAmount, own.Notes);
                await db.Set<DiscountLimit>().Where(l => l.UserId == userId).ExecuteDeleteAsync(Ct);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await using var scope = server.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
            if (_asked is not null)
            {
                await db.Set<ApprovalRequest>().Where(r => r.Id == _asked.Id).ExecuteDeleteAsync(CancellationToken.None);
            }

            if (_limitId is { } limitId)
            {
                await db.Set<DiscountLimit>().Where(l => l.Id == limitId).ExecuteDeleteAsync(CancellationToken.None);
            }

            if (_restore is { } own)
            {
                db.Add(new DiscountLimit { UserId = own.UserId, MaxPercent = own.MaxPercent, MaxAmount = own.MaxAmount, Notes = own.Notes });
            }

            if (hospitalDefault is null)
            {
                await settings.RemoveAsync(DiscountService.DefaultLimitSetting, hospitalId, CancellationToken.None);
            }
            else
            {
                await settings.SetAsync(DiscountService.DefaultLimitSetting, hospitalDefault, hospitalId, cancellationToken: CancellationToken.None);
            }

            await settings.RemoveAsync(DiscountService.DefaultLimitSetting, sisterId, CancellationToken.None);
            var sister = await db.Set<Facility>().FirstAsync(f => f.Id == sisterId, CancellationToken.None);
            sister.IsDeleted = true;
            sister.DeletedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(CancellationToken.None);
        }
    }

    private static string Letters(int count) => new(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))).ToArray());
}
