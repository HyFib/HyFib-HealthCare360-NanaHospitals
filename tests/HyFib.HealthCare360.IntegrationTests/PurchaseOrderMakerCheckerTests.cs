using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Purchase;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Receipts;
using HyFib.HealthCare360.Platform.Approvals;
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

    [Fact]
    public async Task An_administrator_who_changed_the_order_s_rates_does_not_accept_an_invoice_priced_above_them()
    {
        await server.CreateStaffAccountAsync("it-pomaker-keeper3", SystemRoles.StoreKeeper);
        var keeper = await server.SignInAsync("it-pomaker-keeper3");
        var administrator = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var secondApprover = await server.SignInAsync(HospitalServer.Users.Admin);
        var (order, request) = await DraftAsync(keeper, administrator);

        // The administrator sets the rate at ₹40, the keeper submits, and someone else approves the order.
        var draft = await administrator.GetAsync<PurchaseOrderDetail>($"{Orders}/{order.Id}");
        await administrator.PutAsync($"{Orders}/{order.Id}", request with { Lines = [request.Lines[0] with { Rate = 40m }], Version = draft.Version });
        await keeper.PostAsync($"{Orders}/{order.Id}/submit");
        await secondApprover.PostAsync($"{Orders}/{order.Id}/approve");
        var approved = await keeper.GetAsync<PurchaseOrderDetail>($"{Orders}/{order.Id}");
        var line = approved.Lines.Single();

        // The supplier invoices ₹46: the store asks for the higher cost to be accepted for this invoice.
        var today = server.Today;
        var asked = await keeper.PostAsync<ApprovalRequestDto>($"{GoodsReceipts.Path}/rate-variance-approval", new CreateGoodsReceiptRequest(
            request.VendorId, request.StoreId, order.Id, $"INV-{SupplyStock.Letters(10)}", today, today, null,
            [new GoodsReceiptLineInput(line.ItemId, line.Id, $"GRN{SupplyStock.Letters(8)}", null, today.AddYears(2), 50m, 0m, 46m, 80m, 0m, null, AcceptShortExpiry: false)],
            SendForApproval: false, RateVarianceReason: "The supplier's price list went up after the order was placed."));

        // The administrator agreed the order's rate by changing it, so a higher one is someone else's to accept. Before, only
        // whoever raised the order was refused.
        (await RefusalAsync(administrator, $"/api/v1/approvals/{asked.Id}/approve", new ApproveRequest("Agreed with the supplier.", asked.Version)))
            .ShouldBe((HttpStatusCode.Forbidden, "grn.rate_variance_raiser",
                $"You changed purchase order {approved.Number}: someone else who approves purchases accepts a cost above the one it was approved at."));
        (await GoodsReceipts.ApproveAsync(secondApprover, asked.Id)).Status.ShouldBe(ApprovalStatus.Approved);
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

    private static async Task<(HttpStatusCode Status, string? Code, string? Detail)> RefusalAsync(ApiClient api, string path, object? body = null)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        using var problem = JsonDocument.Parse(text.Length == 0 ? "{}" : text);
        var root = problem.RootElement;
        return (response.StatusCode,
            root.ValueKind == JsonValueKind.Object && root.TryGetProperty("code", out var code) ? code.GetString() : null,
            root.ValueKind == JsonValueKind.Object && root.TryGetProperty("detail", out var detail) ? detail.GetString() : null);
    }
}
