using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Items;
using HyFib.HealthCare360.Modules.SupplyChain.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// An item taken off the cold chain waits for a second person (SC-8), as a drug handled less strictly does: off it, its
/// stock is no longer held when a refrigerator goes out of range. Before, whoever keeps the item master unticked it alone.
/// Put on the cold chain, an item is changed at once.
/// </summary>
public sealed class ColdChainItemApprovalTests(HospitalServer server)
{
    private const string Items = "/api/v1/inventory/items";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Taking_an_item_off_the_cold_chain_waits_for_a_pharmacist()
    {
        var administrator = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var id = await SupplyStock.NewMedicineAsync(administrator, "Insulin regular 40 IU/ml", coldChain: true);
        var item = await administrator.GetAsync<ItemDetail>($"{Items}/{id}");

        // Off the cold chain, with a new reorder level: the reorder level is saved, the cold chain stays until a pharmacist agrees.
        using var asked = await administrator.SendRawAsync(HttpMethod.Put, $"{Items}/{id}",
            Save(item, coldChain: false) with { ReorderLevel = 40, ClassChangeReason = "Kept in the ward refrigerator only by mistake." });
        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted, await asked.Content.ReadAsStringAsync(Ct));
        var request = (await asked.Content.ReadFromJsonAsync<ApprovalRequestDto>(ApiClient.Json, Ct))!;
        request.Kind.ShouldBe("inventory.drug_class");
        request.Details.ShouldContain(d => d.Label == "What it changes" && d.Value.Contains("no longer kept at 2–8 °C", StringComparison.Ordinal));
        var waiting = await administrator.GetAsync<ItemDetail>($"{Items}/{id}");
        (waiting.ReorderLevel, waiting.IsColdChain).ShouldBe((40m, true));
        waiting.PendingClass.ShouldNotBeNull().Asked.IsColdChain.ShouldBeFalse();

        await MakerChecker.ApproveAsync(pharmacist, request, "Room-temperature stock confirmed with the manufacturer.");
        (await administrator.GetAsync<ItemDetail>($"{Items}/{id}")).IsColdChain.ShouldBeFalse();

        // Put back on the cold chain: at once.
        var off = await administrator.GetAsync<ItemDetail>($"{Items}/{id}");
        using var stricter = await administrator.SendRawAsync(HttpMethod.Put, $"{Items}/{id}", Save(off, coldChain: true));
        stricter.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await administrator.GetAsync<ItemDetail>($"{Items}/{id}")).IsColdChain.ShouldBeTrue();
    }

    [Fact]
    public async Task A_change_asked_for_before_the_cold_chain_was_part_of_the_class_is_refused_as_stale_on_a_cold_chain_item()
    {
        var administrator = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var id = await SupplyStock.NewMedicineAsync(administrator, "Human insulin 100 IU/ml", coldChain: true);
        var item = await administrator.GetAsync<ItemDetail>($"{Items}/{id}");
        using var asked = await administrator.SendRawAsync(HttpMethod.Put, $"{Items}/{id}",
            Save(item, coldChain: true) with { Schedule = DrugSchedule.Otc, ClassChangeReason = "Sold over the counter by the hospital pharmacy." });
        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted, await asked.Content.ReadAsStringAsync(Ct));
        var request = (await asked.Content.ReadFromJsonAsync<ApprovalRequestDto>(ApiClient.Json, Ct))!;

        // As the release before this one stored it: no cold chain in either class, so it reads as "not cold chain".
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var stored = await db.Set<ApprovalRequest>().IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.Id == request.Id, Ct);
            var before = BeforeTheColdChain(stored.Payload);
            ApprovalPayload.Read<DrugClassPayload>(before).Asked.IsColdChain.ShouldBeFalse();
            await db.Database.ExecuteSqlAsync(
                $"UPDATE platform.approval_requests SET payload = {before}, payload_hash = {ApprovalPayload.Hash(before)} WHERE id = {request.Id}", Ct);
        }

        // Approved now, it would take the insulin off the cold chain, which nobody asked for: refused as stale.
        var waiting = await pharmacist.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{request.Id}");
        using var approve = await pharmacist.SendRawAsync(HttpMethod.Post, $"/api/v1/approvals/{request.Id}/approve", new ApproveRequest("Agreed.", waiting.Version));
        approve.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await approve.Content.ReadAsStringAsync(Ct));
        (await approve.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct)).GetProperty("code").GetString().ShouldBe("approval.stale");
        var kept = await administrator.GetAsync<ItemDetail>($"{Items}/{id}");
        (kept.IsColdChain, kept.Schedule).ShouldBe((true, DrugSchedule.H));
    }

    /// <summary>A drug-class payload as the release before this one wrote it: the classes without the cold chain.</summary>
    private static string BeforeTheColdChain(string payload)
    {
        var json = JsonNode.Parse(payload)!.AsObject();
        json["replaced"]!.AsObject().Remove("isColdChain").ShouldBeTrue();
        json["asked"]!.AsObject().Remove("isColdChain").ShouldBeTrue();
        return json.ToJsonString();
    }

    /// <summary>The item as read, saved again with the cold chain as given.</summary>
    private static SaveItemRequest Save(ItemDetail i, bool coldChain) => new(
        i.Code, i.Name, i.GenericName, i.BrandName, i.Type, i.CategoryId, i.Strength, i.DosageForm, i.PackSize, i.BaseUnit, i.PurchaseUnit,
        i.PurchaseUnitFactor, i.HsnCode, i.GstRate, i.Schedule, i.IsControlled, coldChain, i.VedClass, i.ReorderLevel, i.ReorderQuantity,
        i.MinimumStock, i.MaximumStock, i.Manufacturer, i.Barcode, i.IsActive, i.Version, i.Specification, i.CeilingPrice, i.IsHighAlert,
        TelemedicineList: i.TelemedicineList);
}
