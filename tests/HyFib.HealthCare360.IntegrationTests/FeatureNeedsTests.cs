using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Features;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.Server;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// What each department switch needs (MODULE-ROLLOUT-PLAN.md, section 3.2), over the real API and the server's own
/// service. The Features screen refuses (422) to turn a switch on before what it needs, or off while something that needs
/// it is on, naming what to change first and changing nothing. A branch's own switch, saved in the settings store, is held
/// to the same rule at that branch. A rollout profile (<c>features apply</c>) is applied as a whole or not at all, and each
/// switch it changes is audited under the name of whoever applied it. The switches are hospital-wide, so this class is in
/// the feature switch collection and puts every switch back in a <c>finally</c> block.
/// </summary>
[Collection(FeatureSwitchCollection.Name)]
public sealed class FeatureNeedsTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_switch_is_not_turned_off_while_something_that_needs_it_is_on()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var audited = await ChangeCountAsync(FeatureKeys.Wards);
        try
        {
            using (var refused = await PutFeatureAsync(admin, FeatureKeys.Wards, enabled: false))
            {
                refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
                var problem = await ProblemAsync(refused);
                problem.GetProperty("code").GetString().ShouldBe(FeatureRules.NeededCode);
                problem.GetProperty("detail").GetString().ShouldBe("Wards, beds and nursing cannot be turned off while Dietary needs it: turn it off first.");
                problem.GetProperty("data").GetProperty("neededBy").EnumerateArray().Select(e => e.GetString()).ShouldBe(["dietary"]);
            }

            (await FeatureAsync(admin, FeatureKeys.Wards)).Enabled.ShouldBeTrue("A refused change changes nothing.");
            (await ChangeCountAsync(FeatureKeys.Wards)).ShouldBe(audited, "A refused change is not audited as made.");

            // Turned off in the order the refusal gives, each change is taken.
            (await admin.SetFeatureAsync(FeatureKeys.Dietary, new SetFeatureRequest(false))).Enabled.ShouldBeFalse();
            (await admin.SetFeatureAsync(FeatureKeys.Wards, new SetFeatureRequest(false))).Enabled.ShouldBeFalse();
        }
        finally
        {
            await TurnOnAsync(admin, FeatureKeys.Wards, FeatureKeys.Dietary);
        }
    }

    [Fact]
    public async Task A_switch_is_not_turned_on_before_what_it_needs()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        try
        {
            await admin.SetFeatureAsync(FeatureKeys.Dietary, new SetFeatureRequest(false));
            await admin.SetFeatureAsync(FeatureKeys.Wards, new SetFeatureRequest(false));

            using (var refused = await PutFeatureAsync(admin, FeatureKeys.Dietary, enabled: true))
            {
                refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
                var problem = await ProblemAsync(refused);
                problem.GetProperty("code").GetString().ShouldBe(FeatureRules.NeedsCode);
                problem.GetProperty("detail").GetString().ShouldBe("Dietary needs Wards, beds and nursing: turn it on first.");
                problem.GetProperty("data").GetProperty("needs").EnumerateArray().Select(e => e.GetString()).ShouldBe(["wards"]);
            }

            // Saved in the settings store instead of on the Features screen, it is refused the same way.
            using (var stored = await admin.SendRawAsync(HttpMethod.Put, $"/api/v1/admin/settings/{FeatureKeys.Dietary}",
                       new SaveSettingRequest(JsonValue.Create(true), null, false, null, await admin.SettingVersionAsync(FeatureKeys.Dietary))))
            {
                stored.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
                (await ProblemAsync(stored)).GetProperty("code").GetString().ShouldBe(FeatureRules.NeedsCode);
            }

            (await FeatureAsync(admin, FeatureKeys.Dietary)).Enabled.ShouldBeFalse();
        }
        finally
        {
            await TurnOnAsync(admin, FeatureKeys.Wards, FeatureKeys.Dietary);
        }
    }

    [Fact]
    public async Task A_branch_keeps_what_its_own_switches_need()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var branch = (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId.ShouldNotBeNull();
        var name = await BranchNameAsync(branch);
        try
        {
            // The pharmacy is on at the branch, as everywhere: the branch cannot turn its stores off for itself.
            using (var refused = await SaveForBranchAsync(admin, FeatureKeys.Stores, branch, false))
            {
                refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
                var problem = await ProblemAsync(refused);
                problem.GetProperty("code").GetString().ShouldBe(FeatureRules.NeededCode);
                problem.GetProperty("detail").GetString().ShouldBe($"Stores and purchase cannot be turned off at {name} while Pharmacy needs it: turn it off first.");
            }

            // With the pharmacy off hospital-wide, it can.
            await admin.SetFeatureAsync(FeatureKeys.Pharmacy, new SetFeatureRequest(false));
            using (var saved = await SaveForBranchAsync(admin, FeatureKeys.Stores, branch, false))
            {
                saved.StatusCode.ShouldBe(HttpStatusCode.NoContent);
            }

            // Then the pharmacy is not turned back on hospital-wide, which would leave the branch a pharmacy without stores ...
            using (var held = await PutFeatureAsync(admin, FeatureKeys.Pharmacy, enabled: true))
            {
                held.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
                var problem = await ProblemAsync(held);
                problem.GetProperty("code").GetString().ShouldBe(FeatureRules.NeedsCode);
                problem.GetProperty("detail").GetString().ShouldBe($"Pharmacy needs Stores and purchase at {name}: turn it on first.");
            }

            // ... nor by a rollout profile, which is refused as a whole, before a dry run says what it would change.
            var everything = Profile(7, FeatureCatalog.All.Where(f => f.DefaultEnabled).Select(f => f.Code));
            var applied = await ApplyAsync(everything, dryRun: true, actor: null);
            applied.Error.ShouldNotBeNull().Code.ShouldBe(FeatureRules.NeedsCode);
            applied.Error.Message.ShouldBe($"At {name}, Pharmacy needs Stores and purchase. The branch has turned Stores and purchase off for itself: change its own switch first.");
            (await FeatureAsync(admin, FeatureKeys.Pharmacy)).Enabled.ShouldBeFalse();

            // The console lists what the branch has turned off for itself.
            FeaturesCli.Describe(await BoardAsync())
                .ShouldContain(line => line.StartsWith($"{name} has turned off for itself: ", StringComparison.Ordinal) && line.Contains("stores", StringComparison.Ordinal));
        }
        finally
        {
            await using (var scope = server.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<ISettingsService>().RemoveAsync(FeatureKeys.Stores, branch, Ct);
            }

            await TurnOnAsync(admin, FeatureKeys.Pharmacy);
        }
    }

    [Fact]
    public async Task A_rollout_profile_sets_every_switch_and_each_change_is_audited_under_whoever_applied_it()
    {
        var before = await BoardAsync();
        var onBefore = before.Switches.Where(s => s.Enabled).Select(s => s.Feature.Code).ToList();
        before.On.ShouldContain(FeatureKeys.Canteen);
        before.On.ShouldContain(FeatureKeys.Linen);

        // Everything that is on except two support services, which no endpoint answers to yet.
        var profile = Profile(6, onBefore.Except(["canteen", "linen"], StringComparer.Ordinal));
        const string Actor = @"Server console (HOSPITAL\administrator)";
        try
        {
            FeaturesCli.Differences(before, profile).Off.Select(f => f.Code).ShouldBe(["canteen", "linen"]);

            var preview = (await ApplyAsync(profile, dryRun: true, Actor)).Value;
            preview.TurnedOn.ShouldBeEmpty();
            preview.TurnedOff.Select(f => f.Code).ShouldBe(["canteen", "linen"]);
            preview.Checksum.ShouldBe(profile.Checksum);
            (await BoardAsync()).Checksum.ShouldBe(before.Checksum, "A dry run changes nothing.");

            var applied = (await ApplyAsync(profile, dryRun: false, Actor)).Value;
            applied.TurnedOff.Select(f => f.Code).ShouldBe(["canteen", "linen"]);
            var after = await BoardAsync();
            after.Checksum.ShouldBe(profile.Checksum, "What features show prints matches the profile.");
            after.On.ShouldNotContain(FeatureKeys.Canteen);
            FeaturesCli.Differences(after, profile).ShouldSatisfyAllConditions(d => d.On.ShouldBeEmpty(), d => d.Off.ShouldBeEmpty());

            var change = await LastChangeAsync(FeatureKeys.Canteen);
            change.Summary.ShouldBe("Canteen: turned off");
            change.UserName.ShouldBe(Actor);
            using (var details = JsonDocument.Parse(change.Details.ShouldNotBeNull()))
            {
                var applying = details.RootElement.GetProperty("profile");
                applying.GetProperty("site").GetString().ShouldBe("nana-theni");
                applying.GetProperty("wave").GetInt32().ShouldBe(6);
                applying.GetProperty("checksum").GetString().ShouldBe(profile.Checksum);
            }

            // The servers are told at once, as the console does after applying.
            await using (var scope = server.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<FeatureSwitches>().SignalServersAsync(applied.Keys, Ct);
            }

            // Applied again, it changes nothing.
            var again = (await ApplyAsync(profile, dryRun: false, Actor)).Value;
            again.TurnedOn.ShouldBeEmpty();
            again.TurnedOff.ShouldBeEmpty();

            // A profile that would leave a switch without what it needs is refused, and nothing is changed.
            var broken = Profile(6, onBefore.Except(["stores"], StringComparer.Ordinal));
            var refused = await ApplyAsync(broken, dryRun: false, Actor);
            refused.Error.ShouldNotBeNull().Code.ShouldBe(FeatureRules.NeedsCode);
            refused.Error.Message.ShouldBe("Pharmacy needs Stores and purchase.");
            (await BoardAsync()).Checksum.ShouldBe(profile.Checksum);
        }
        finally
        {
            (await ApplyAsync(Profile(7, onBefore), dryRun: false, actor: null)).IsSuccess.ShouldBeTrue();
        }
    }

    private static RolloutProfile Profile(int wave, IEnumerable<string> on) => new("nana-theni", wave, new Version(1, 0, 0), [.. on]);

    private async Task<Result<FeatureProfileChanges>> ApplyAsync(RolloutProfile profile, bool dryRun, string? actor)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<FeatureSwitches>().ApplyAsync(profile, dryRun, actor, Ct);
    }

    private async Task<FeatureBoard> BoardAsync()
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<FeatureSwitches>().ReadAsync(Ct);
    }

    private static async Task<FeatureDto> FeatureAsync(ApiClient admin, string key) =>
        (await admin.GetAsync<List<FeatureDto>>("/api/v1/admin/features")).Single(f => f.Key == key);

    /// <summary>Turns a switch on or off on the Features screen, without checking the answer.</summary>
    private static async Task<HttpResponseMessage> PutFeatureAsync(ApiClient admin, string key, bool enabled) =>
        await admin.SendRawAsync(HttpMethod.Put, $"/api/v1/admin/features/{key}", new SetFeatureRequest(enabled, (await FeatureAsync(admin, key)).Version));

    /// <summary>Saves a branch's own value for a switch in the settings store, without checking the answer.</summary>
    private static async Task<HttpResponseMessage> SaveForBranchAsync(ApiClient admin, string key, Guid branch, bool enabled) =>
        await admin.SendRawAsync(HttpMethod.Put, $"/api/v1/admin/settings/{key}",
            new SaveSettingRequest(JsonValue.Create(enabled), branch, false, null, await admin.SettingVersionAsync(key, branch)));

    /// <summary>Turns the switches on hospital-wide, in this order, where they are off.</summary>
    private static async Task TurnOnAsync(ApiClient admin, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (!(await FeatureAsync(admin, key)).Enabled)
            {
                (await admin.SetFeatureAsync(key, new SetFeatureRequest(true))).Enabled.ShouldBeTrue();
            }
        }
    }

    private async Task<string> BranchNameAsync(Guid branch)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Facility>().AsNoTracking().IgnoreQueryFilters()
            .Where(f => f.Id == branch).Select(f => f.Name).SingleAsync(Ct);
    }

    private async Task<int> ChangeCountAsync(string key)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .CountAsync(a => a.Action == FeatureSwitches.ChangedAction && a.EntityId == key, Ct);
    }

    private async Task<AuditEvent> LastChangeAsync(string key)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(a => a.Action == FeatureSwitches.ChangedAction && a.EntityId == key)
            .OrderByDescending(a => a.Id)
            .FirstAsync(Ct);
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response)
    {
        response.Content.Headers.ContentType.ShouldNotBeNull().MediaType.ShouldBe("application/problem+json");
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
    }
}
