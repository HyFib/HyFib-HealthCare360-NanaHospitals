using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Purchase;
using HyFib.HealthCare360.Platform.Security;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Maker-checker on purchase orders over the API (SC-3): the hospital administrator holds both purchase.manage and
/// purchase.approve, so an order whose draft the administrator changed, or that the administrator submitted, is approved
/// by someone else, though a store keeper raised it. Before, only the order's creator was refused, and an administrator
/// could rewrite a store keeper's draft (vendor, rates, quantities) and approve it; goods receipts are then checked
/// against those rates.
/// </summary>
public sealed class PurchaseOrderMakerCheckerTests(HospitalServer server)
{
    private const string Orders = "/api/v1/purchase/orders";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_administrator_who_changed_a_store_keeper_s_draft_does_not_approve_it()
    {
        await server.CreateStaffAccountAsync("it-pomaker-keeper", SystemRoles.StoreKeeper);
        var keeper = await server.SignInAsync("it-pomaker-keeper");
        var administrator = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var secondApprover = await server.SignInAsync(HospitalServer.Users.Admin);
        var (order, request) = await DraftAsync(keeper, administrator);

        // The administrator changes the rate on the keeper's draft; the keeper submits it as it now stands.
        var draft = await administrator.GetAsync<PurchaseOrderDetail>($"{Orders}/{order.Id}");
        await administrator.PutAsync($"{Orders}/{order.Id}", request with
        {
            Lines = [request.Lines[0] with { Rate = 95m }],
            Version = draft.Version,
        });
        await keeper.PostAsync($"{Orders}/{order.Id}/submit");

        (await RefusalAsync(administrator, $"{Orders}/{order.Id}/approve"))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "po.approve_own", "You changed this purchase order, so someone else must approve it."));
        var waiting = await administrator.GetAsync<PurchaseOrderDetail>($"{Orders}/{order.Id}");
        (waiting.Status, waiting.YourPart).ShouldBe((PurchaseOrderStatus.Submitted, "changed"));
        (await keeper.GetAsync<PurchaseOrderDetail>($"{Orders}/{order.Id}")).YourPart.ShouldBe("raised");

        // Someone who had no part in it approves it.
        (await secondApprover.GetAsync<PurchaseOrderDetail>($"{Orders}/{order.Id}")).YourPart.ShouldBeNull();
        await secondApprover.PostAsync($"{Orders}/{order.Id}/approve");
        (await keeper.GetAsync<PurchaseOrderDetail>($"{Orders}/{order.Id}")).Status.ShouldBe(PurchaseOrderStatus.Approved);
    }

    [Fact]
    public async Task An_administrator_who_submitted_a_store_keeper_s_draft_does_not_approve_it()
    {
        await server.CreateStaffAccountAsync("it-pomaker-keeper2", SystemRoles.StoreKeeper);
        var keeper = await server.SignInAsync("it-pomaker-keeper2");
        var administrator = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var (order, _) = await DraftAsync(keeper, administrator);

        await administrator.PostAsync($"{Orders}/{order.Id}/submit");

        (await RefusalAsync(administrator, $"{Orders}/{order.Id}/approve"))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "po.approve_own", "You submitted this purchase order, so someone else must approve it."));
        (await administrator.GetAsync<PurchaseOrderDetail>($"{Orders}/{order.Id}")).Status.ShouldBe(PurchaseOrderStatus.Submitted);
    }

    /// <summary>The store keeper's draft order for a new medicine from the usual supplier, into the OP pharmacy.</summary>
    private static async Task<(DocumentCreated Order, SavePurchaseOrderRequest Request)> DraftAsync(ApiClient keeper, ApiClient administrator)
    {
        var store = (await keeper.GetAsync<List<JsonElement>>("/api/v1/inventory/stores"))
            .Single(s => s.GetProperty("code").GetString() == "OPPH").GetProperty("id").GetGuid();
        var item = await SupplyStock.NewMedicineAsync(administrator, "Ceftriaxone 1 g");
        var vendor = await SupplyStock.VendorAsync(keeper, "VEN-SBPD");
        var request = new SavePurchaseOrderRequest(vendor, store, null, null, null, "For the surgical ward", [new PurchaseOrderLineInput(item, 50m, 0m, 42m, 0m, null)], null);
        return (await keeper.PostAsync<DocumentCreated>(Orders, request), request);
    }

    private static async Task<(HttpStatusCode Status, string? Code, string? Detail)> RefusalAsync(ApiClient api, string path)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path);
        var text = await response.Content.ReadAsStringAsync(Ct);
        using var problem = JsonDocument.Parse(text.Length == 0 ? "{}" : text);
        var root = problem.RootElement;
        return (response.StatusCode,
            root.ValueKind == JsonValueKind.Object && root.TryGetProperty("code", out var code) ? code.GetString() : null,
            root.ValueKind == JsonValueKind.Object && root.TryGetProperty("detail", out var detail) ? detail.GetString() : null);
    }
}
