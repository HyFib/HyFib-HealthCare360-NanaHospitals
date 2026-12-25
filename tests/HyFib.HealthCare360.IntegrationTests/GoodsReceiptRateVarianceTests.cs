using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Items;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Purchase;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Receipts;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stores;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Vendors;
using HyFib.HealthCare360.Modules.SupplyChain.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A receipt against a purchase order is checked against the order: a line for an ordered item names the order's line for it
/// (an item that is not on the order goes in beside them), and one whose net unit cost (rate less discount, over the quantity and free quantity) is above the order's is refused
/// unless a second person who approves purchases, neither the asker nor whoever raised the order, accepts those quantities
/// and rates for that invoice. The approval is used up by the receipt entered on it.
/// </summary>
public sealed class GoodsReceiptRateVarianceTests(HospitalServer server)
{
    private const string Reason = "The supplier raised the price of this batch after the order was placed.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_cost_above_the_purchase_order_is_received_only_after_a_second_person_accepts_it_and_only_once()
    {
        await server.CreateStaffAccountAsync("it-grnrate-keeper", SystemRoles.StoreKeeper);
        var keeper = await server.SignInAsync("it-grnrate-keeper");
        var raiser = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var approver = await server.SignInAsync(HospitalServer.Users.Admin);
        var order = await OrderAsync(raiser, approver);

        // A line for an ordered item that names no line of the order is refused, as is one naming a line of another item on the same order.
        var invoice = $"INV-{Letters(10)}";
        (await RefusalAsync(keeper, GoodsReceipts.Path, order.Receipt(invoice, 50m, 10m, unnamed: true))).ShouldBe((HttpStatusCode.UnprocessableEntity, "grn.order_line_mismatch"));
        (await RefusalAsync(keeper, GoodsReceipts.Path, order.Receipt(invoice, 50m, 10m, orderLine: order.OtherLine))).ShouldBe((HttpStatusCode.UnprocessableEntity, "grn.order_line_mismatch"));

        // The order is ₹50 less 10 % (₹45 a unit). A rate of ₹55 less 10 % is ₹49.50, a higher rate with the discount dropped
        // is above it as well, and a higher rate with a larger discount is not.
        var invoiced = order.Receipt(invoice, 55m, 10m, discount: 10m);
        (await RefusalAsync(keeper, GoodsReceipts.Path, invoiced)).ShouldBe((HttpStatusCode.UnprocessableEntity, "grn.rate_above_order"));
        (await RefusalAsync(keeper, GoodsReceipts.Path, order.Receipt(invoice, 50m, 10m, discount: 0m))).ShouldBe((HttpStatusCode.UnprocessableEntity, "grn.rate_above_order"));
        (await RefusalAsync(keeper, GoodsReceipts.Path, order.Receipt(invoice, 50m, 10m, discount: 5m, freeQuantity: 0m))).ShouldBe((HttpStatusCode.UnprocessableEntity, "grn.rate_above_order"));

        // Nothing to approve while no line is above the order; and the asker says why, at least 10 characters.
        var askPath = $"{GoodsReceipts.Path}/rate-variance-approval";
        (await RefusalAsync(keeper, askPath, order.Receipt(invoice, 52m, 10m, discount: 15m, reason: Reason))).ShouldBe((HttpStatusCode.UnprocessableEntity, "grn.no_rate_variance"));
        (await RefusalAsync(keeper, askPath, invoiced)).Status.ShouldBe(HttpStatusCode.BadRequest);
        (await RefusalAsync(keeper, askPath, invoiced with { RateVarianceReason = "too dear" })).Status.ShouldBe(HttpStatusCode.BadRequest);

        // The store asks. The approver sees the lines against the order, in numbers. Someone who may not approve purchases, and
        // whoever raised the order (who may), cannot decide it, and it stays waiting for the right person.
        invoiced = invoiced with { RateVarianceReason = Reason };
        var asked = await keeper.PostAsync<ApprovalRequestDto>(askPath, invoiced);
        asked.Kind.ShouldBe(GoodsReceiptService.RateVarianceKind);
        asked.Reason.ShouldBe(Reason);
        asked.Details.ShouldContain(d => d.Value.Contains("49.5"));
        (await RefusalAsync(keeper, $"/api/v1/approvals/{asked.Id}/approve", new ApproveRequest("Mine.", asked.Version))).ShouldBe((HttpStatusCode.Forbidden, "approval.not_permitted"));
        (await RefusalAsync(raiser, $"/api/v1/approvals/{asked.Id}/approve", new ApproveRequest("I raised it.", asked.Version))).ShouldBe((HttpStatusCode.Forbidden, "grn.rate_variance_raiser"));
        (await approver.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}")).Status.ShouldBe(ApprovalStatus.Pending);
        (await RefusalAsync(keeper, GoodsReceipts.Path, invoiced)).ShouldBe((HttpStatusCode.UnprocessableEntity, "grn.rate_above_order"));
        var approved = await GoodsReceipts.ApproveAsync(approver, asked.Id);
        approved.Status.ShouldBe(ApprovalStatus.Approved);

        // The approval is for that receipt: another rate, quantity, free quantity or discount, or another invoice, is not covered.
        (await RefusalAsync(keeper, GoodsReceipts.Path, order.Receipt(invoice, 56m, 10m, discount: 10m))).ShouldBe((HttpStatusCode.UnprocessableEntity, "grn.rate_above_order"));
        (await RefusalAsync(keeper, GoodsReceipts.Path, order.Receipt(invoice, 55m, 11m, discount: 10m))).ShouldBe((HttpStatusCode.UnprocessableEntity, "grn.rate_above_order"));
        (await RefusalAsync(keeper, GoodsReceipts.Path, order.Receipt(invoice, 55m, 10m, discount: 10m, freeQuantity: 0.5m))).ShouldBe((HttpStatusCode.UnprocessableEntity, "grn.rate_above_order"));
        (await RefusalAsync(keeper, GoodsReceipts.Path, order.Receipt(invoice, 55m, 10m, discount: 9m))).ShouldBe((HttpStatusCode.UnprocessableEntity, "grn.rate_above_order"));
        (await RefusalAsync(keeper, GoodsReceipts.Path, order.Receipt($"INV-{Letters(10)}", 55m, 10m, discount: 10m))).ShouldBe((HttpStatusCode.UnprocessableEntity, "grn.rate_above_order"));

        // Entered on it, the receipt is audited at Warning with the approval and both names.
        var created = await keeper.PostAsync<GoodsReceiptCreated>(GoodsReceipts.Path, invoiced);
        created.Status.ShouldBe(GoodsReceiptStatus.Draft);
        var entry = (await TrailAsync(nameof(GoodsReceiptNote), created.Id, "grn.rate_variance_accepted")).Single(e => e.Action == "grn.rate_variance_accepted");
        entry.Severity.ShouldBe(AuditSeverity.Warning);
        var details = JsonNode.Parse(entry.Details!)!;
        details["approvalId"]!.GetValue<Guid>().ShouldBe(asked.Id);
        details["approvedBy"]!.GetValue<string>().ShouldBe(approved.DecidedByName.ShouldNotBeNull());
        details["askedBy"]!.GetValue<string>().ShouldBe(approved.RequestedByName);
        entry.Summary.ShouldNotBeNull().ShouldContain(approved.DecidedByName);
        entry.Summary.ShouldContain(asked.Id.ToString());

        // It is used up by that receipt: with the draft cancelled, the same invoice entered again needs a new approval.
        (await RefusalAsync(keeper, GoodsReceipts.Path, invoiced)).ShouldBe((HttpStatusCode.Conflict, "grn.duplicate_invoice"));
        await keeper.PostAsync($"{GoodsReceipts.Path}/{created.Id}/cancel", new InventoryReasonRequest("Entered against the wrong delivery."));
        (await RefusalAsync(keeper, GoodsReceipts.Path, invoiced)).ShouldBe((HttpStatusCode.UnprocessableEntity, "grn.rate_above_order"));
        var again = await keeper.PostAsync<ApprovalRequestDto>(askPath, invoiced);
        again.Id.ShouldNotBe(asked.Id);
        await GoodsReceipts.ApproveAsync(approver, again.Id);
        (await keeper.PostAsync<GoodsReceiptCreated>(GoodsReceipts.Path, invoiced)).Status.ShouldBe(GoodsReceiptStatus.Draft);

        // At or below the order's cost needs no approval: the same rate with the same discount, and a higher rate with a larger one.
        (await keeper.PostAsync<GoodsReceiptCreated>(GoodsReceipts.Path, order.Receipt($"INV-{Letters(10)}", 50m, 10m, discount: 10m))).Status.ShouldBe(GoodsReceiptStatus.Draft);
        (await keeper.PostAsync<GoodsReceiptCreated>(GoodsReceipts.Path, order.Receipt($"INV-{Letters(10)}", 52m, 10m, discount: 15m))).Status.ShouldBe(GoodsReceiptStatus.Draft);
    }

    [Fact]
    public async Task Free_goods_beyond_what_the_order_promises_need_the_same_approval()
    {
        await server.CreateStaffAccountAsync("it-grnrate-freekeeper", SystemRoles.StoreKeeper);
        var keeper = await server.SignInAsync("it-grnrate-freekeeper");
        var raiser = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var approver = await server.SignInAsync(HospitalServer.Users.Admin);
        var order = await OrderAsync(raiser, approver);

        // The order promises no free goods, so one free pack at the order's own cost is not taken into stock silently.
        var invoice = $"INV-{Letters(10)}";
        var free = order.Receipt(invoice, 50m, 10m, discount: 10m, freeQuantity: 1m);
        (await RefusalAsync(keeper, GoodsReceipts.Path, free)).ShouldBe((HttpStatusCode.UnprocessableEntity, "grn.rate_above_order"));
        var asked = await keeper.PostAsync<ApprovalRequestDto>($"{GoodsReceipts.Path}/rate-variance-approval", free with { RateVarianceReason = Reason });
        asked.Details.ShouldContain(d => d.Value.Contains("beyond what the order promised"));
        await GoodsReceipts.ApproveAsync(approver, asked.Id);
        (await keeper.PostAsync<GoodsReceiptCreated>(GoodsReceipts.Path, free)).Status.ShouldBe(GoodsReceiptStatus.Draft);
    }

    [Fact]
    public async Task Two_drafts_of_one_scheme_line_entered_before_either_is_posted_are_judged_together()
    {
        await server.CreateStaffAccountAsync("it-grnrate-draftkeeper", SystemRoles.StoreKeeper);
        var keeper = await server.SignInAsync("it-grnrate-draftkeeper");
        var raiser = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var approver = await server.SignInAsync(HospitalServer.Users.Admin);

        // 100 + 10 free at ₹50 less 10 %: a first draft of 50 and nothing free is a part-delivery with the free goods still to come.
        var order = await OrderAsync(raiser, approver, freeQuantity: 10m);
        var first = order.Receipt($"INV-{Letters(10)}", 50m, 50m, discount: 10m);
        (await keeper.PostAsync<GoodsReceiptCreated>(GoodsReceipts.Path, first)).Status.ShouldBe(GoodsReceiptStatus.Draft);

        // A second draft of 50 and nothing free, entered before the first is posted, completes the line with the 10 free withheld.
        var second = order.Receipt($"INV-{Letters(10)}", 50m, 50m, discount: 10m);
        (await RefusalAsync(keeper, GoodsReceipts.Path, second)).ShouldBe((HttpStatusCode.UnprocessableEntity, "grn.rate_above_order"));
        var asked = await keeper.PostAsync<ApprovalRequestDto>($"{GoodsReceipts.Path}/rate-variance-approval", second with { RateVarianceReason = Reason });
        asked.Details.ShouldContain(d => d.Value.Contains("free goods short of what the order promised"));

        // 50 and the 10 free is exactly what is left of the order.
        (await keeper.PostAsync<GoodsReceiptCreated>(GoodsReceipts.Path, order.Receipt($"INV-{Letters(10)}", 50m, 50m, discount: 10m, freeQuantity: 10m))).Status.ShouldBe(GoodsReceiptStatus.Draft);

        // Free goods on two drafts: the second one's are beyond what the order promised, since the first's are not posted yet.
        var otherOrder = await OrderAsync(raiser, approver, freeQuantity: 10m);
        (await keeper.PostAsync<GoodsReceiptCreated>(GoodsReceipts.Path, otherOrder.Receipt($"INV-{Letters(10)}", 50m, 50m, discount: 10m, freeQuantity: 10m))).Status.ShouldBe(GoodsReceiptStatus.Draft);
        (await RefusalAsync(keeper, GoodsReceipts.Path, otherOrder.Receipt($"INV-{Letters(10)}", 50m, 50m, discount: 10m, freeQuantity: 10m)))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "grn.rate_above_order"));
    }

    [Fact]
    public async Task A_receipt_is_judged_again_when_it_is_posted_and_refused_when_free_goods_are_short_without_an_approval_that_covers_it()
    {
        await server.CreateStaffAccountAsync("it-grnrate-postkeeper", SystemRoles.StoreKeeper);
        var keeper = await server.SignInAsync("it-grnrate-postkeeper");
        var raiser = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var approver = await server.SignInAsync(HospitalServer.Users.Admin);
        var order = await OrderAsync(raiser, approver, freeQuantity: 10m);

        // Two drafts of 50 with nothing free, sent for approval to post. The second completes the line short of its free goods
        // (the first is not posted yet), so a second person accepted that for it; the first needed nothing.
        var first = await keeper.PostAsync<GoodsReceiptCreated>(GoodsReceipts.Path,
            order.Receipt($"INV-{Letters(10)}", 50m, 50m, discount: 10m) with { SendForApproval = true });
        var secondRequest = order.Receipt($"INV-{Letters(10)}", 50m, 50m, discount: 10m);
        var asked = await keeper.PostAsync<ApprovalRequestDto>($"{GoodsReceipts.Path}/rate-variance-approval", secondRequest with { RateVarianceReason = Reason });
        await GoodsReceipts.ApproveAsync(approver, asked.Id);
        var second = await keeper.PostAsync<GoodsReceiptCreated>(GoodsReceipts.Path, secondRequest with { SendForApproval = true });

        // The second is posted first, against an order that has received nothing: it does not complete the line, and goes in.
        (await GoodsReceipts.ApproveAsync(approver, second.ApprovalId.ShouldNotBeNull())).Status.ShouldBe(ApprovalStatus.Approved);

        // The first is now the one that completes the line with the free goods short, and no approval covers it: refused, not posted.
        var firstApproval = await approver.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{first.ApprovalId.ShouldNotBeNull()}");
        (await RefusalAsync(approver, $"/api/v1/approvals/{firstApproval.Id}/approve", new ApproveRequest("Checked against the invoice.", firstApproval.Version)))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "grn.rate_above_order"));
        (await approver.GetAsync<GoodsReceiptDetail>($"{GoodsReceipts.Path}/{first.Id}")).Status.ShouldBe(GoodsReceiptStatus.Draft);
    }

    [Fact]
    public async Task A_receipt_with_no_order_is_told_of_the_vendors_open_orders_for_the_same_items_and_the_approver_sees_them()
    {
        await server.CreateStaffAccountAsync("it-grnrate-openkeeper", SystemRoles.StoreKeeper);
        var keeper = await server.SignInAsync("it-grnrate-openkeeper");
        var raiser = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var approver = await server.SignInAsync(HospitalServer.Users.Admin);
        var order = await OrderAsync(raiser, approver);

        var open = await keeper.GetAsync<List<OpenOrderLine>>($"{GoodsReceipts.Path}/open-orders?vendorId={order.Vendor}&storeId={order.Store}&itemIds={order.Item}");
        var line = open.ShouldHaveSingleItem();
        (line.OrderId, line.ItemId, line.PendingQuantity, line.NetCost).ShouldBe((order.Id, order.Item, 100m, 45m));
        (await keeper.GetAsync<List<OpenOrderLine>>($"{GoodsReceipts.Path}/open-orders?vendorId={order.Vendor}&storeId={order.Store}&itemIds={Guid.NewGuid()}")).ShouldBeEmpty();

        // Direct purchase: not blocked, but the second person who posts it is shown the order.
        var direct = order.Receipt($"INV-{Letters(10)}", 60m, 10m, discount: 0m) with { PurchaseOrderId = null };
        direct = direct with { Lines = [direct.Lines[0] with { PurchaseOrderLineId = null }], SendForApproval = true };
        var created = await keeper.PostAsync<GoodsReceiptCreated>(GoodsReceipts.Path, direct);
        var approval = await approver.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{created.ApprovalId.ShouldNotBeNull()}");
        approval.Details.ShouldContain(d => d.Label.Contains("Receivable orders") && d.Value.Contains(line.OrderNumber) && d.Value.Contains("45"));
    }

    [Fact]
    public async Task An_invoice_with_an_item_that_is_not_on_the_order_is_one_receipt_and_the_approver_is_told_which_item()
    {
        await server.CreateStaffAccountAsync("it-grnrate-extrakeeper", SystemRoles.StoreKeeper);
        var keeper = await server.SignInAsync("it-grnrate-extrakeeper");
        var raiser = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var approver = await server.SignInAsync(HospitalServer.Users.Admin);
        var order = await OrderAsync(raiser, approver);
        var extra = await MedicineAsync(raiser, "Domperidone 10 mg Tablet");

        var ordered = order.Receipt($"INV-{Letters(10)}", 50m, 10m);
        var request = ordered with
        {
            Lines = [ordered.Lines[0], ordered.Lines[0] with { ItemId = extra, PurchaseOrderLineId = null, BatchNumber = $"GRN{Letters(8)}", Quantity = 7m, Rate = 33m, DiscountPercent = 0m }],
            SendForApproval = true,
        };

        // It cannot be passed off as a line of the order it is not on.
        (await RefusalAsync(keeper, GoodsReceipts.Path, request with { Lines = [request.Lines[0], request.Lines[1] with { PurchaseOrderLineId = order.Line }] }))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "grn.order_line_mismatch"));

        var created = await keeper.PostAsync<GoodsReceiptCreated>(GoodsReceipts.Path, request);
        var approval = await approver.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{created.ApprovalId.ShouldNotBeNull()}");
        var told = approval.Details.Single(d => d.Label.Contains("not on the purchase order")).Value;
        told.ShouldContain("Domperidone");
        told.ShouldContain("33");
        told.ShouldNotContain("Cetirizine");
        (await GoodsReceipts.ApproveAsync(approver, approval.Id)).Status.ShouldBe(ApprovalStatus.Approved);

        // Both items are in stock from the one receipt, and the order counts only its own line.
        var posted = await approver.GetAsync<GoodsReceiptDetail>($"{GoodsReceipts.Path}/{created.Id}");
        posted.Status.ShouldBe(GoodsReceiptStatus.Posted);
        posted.Lines.Count.ShouldBe(2);
        posted.Lines.ShouldAllBe(l => l.StockBatchId != null);
        posted.Lines.Single(l => l.ItemId == extra).PurchaseOrderLineId.ShouldBeNull();
        var after = await raiser.GetAsync<PurchaseOrderDetail>($"/api/v1/purchase/orders/{order.Id}");
        after.Lines.Sum(l => l.ReceivedQuantity).ShouldBe(10m);
    }

    [Fact]
    public async Task The_pharmacist_converts_an_order_into_a_purchase_entry_and_someone_else_posts_it()
    {
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var raiser = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var approver = await server.SignInAsync(HospitalServer.Users.Admin);
        var order = await OrderAsync(raiser, approver);

        // What the form reads: the order, the vendors and the stores.
        (await pharmacist.GetAsync<PurchaseOrderDetail>($"/api/v1/purchase/orders/{order.Id}")).Id.ShouldBe(order.Id);
        (await pharmacist.GetAsync<PagedResult<VendorListItem>>("/api/v1/purchase/vendors?pageSize=100")).Items.ShouldNotBeEmpty();

        var created = await pharmacist.PostAsync<GoodsReceiptCreated>(GoodsReceipts.Path, order.Receipt($"INV-{Letters(10)}", 50m, 10m) with { SendForApproval = true });
        created.Status.ShouldBe(GoodsReceiptStatus.Draft);
        var approval = created.ApprovalId.ShouldNotBeNull();
        var asked = await pharmacist.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{approval}");
        (await RefusalAsync(pharmacist, $"/api/v1/approvals/{approval}/approve", new ApproveRequest("Mine.", asked.Version))).Status.ShouldBe(HttpStatusCode.Forbidden);
        (await GoodsReceipts.ApproveAsync(approver, approval)).Status.ShouldBe(ApprovalStatus.Approved);
        (await pharmacist.GetAsync<GoodsReceiptDetail>($"{GoodsReceipts.Path}/{created.Id}")).Status.ShouldBe(GoodsReceiptStatus.Posted);

        // It is the entry alone: not raising or approving orders, requisitions, or returns to suppliers.
        foreach (var path in new[] { "/api/v1/purchase/requisitions", "/api/v1/purchase/debit-notes" })
        {
            using var read = await pharmacist.SendRawAsync(HttpMethod.Get, path);
            read.StatusCode.ShouldBe(HttpStatusCode.Forbidden, path);
        }

        (await RefusalAsync(pharmacist, $"/api/v1/purchase/orders/{order.Id}/approve", new { })).Status.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Nobody_approves_their_own_request_even_with_the_permission_that_approves()
    {
        var raiser = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var order = await OrderAsync(raiser, admin);

        // The Super Administrator holds the receiving and the approving permissions: what refuses is the rule that nobody approves what they asked.
        var asked = await admin.PostAsync<ApprovalRequestDto>($"{GoodsReceipts.Path}/rate-variance-approval",
            order.Receipt($"INV-{Letters(10)}", 60m, 10m, discount: 10m, reason: Reason));

        (await RefusalAsync(admin, $"/api/v1/approvals/{asked.Id}/approve", new ApproveRequest("Mine.", asked.Version))).ShouldBe((HttpStatusCode.Forbidden, "approval.self"));
        await admin.PostAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}/withdraw", new WithdrawApprovalRequest(asked.Version));
    }

    [Fact]
    public async Task The_facilitys_tolerance_lets_a_small_excess_in_without_a_second_person_and_waits_for_a_second_administrator_to_raise()
    {
        await server.CreateStaffAccountAsync("it-grnrate-tolkeeper", SystemRoles.StoreKeeper);
        var keeper = await server.SignInAsync("it-grnrate-tolkeeper");
        var raiser = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var approver = await server.SignInAsync(HospitalServer.Users.Admin);
        var order = await OrderAsync(raiser, approver);
        var facility = (await raiser.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId.ShouldNotBeNull();
        const string key = GoodsReceiptSettings.RateTolerancePercent;

        // Raising it from none is asked for, not made: one administrator cannot switch the second person off.
        Guid asked;
        using (var response = await raiser.SendRawAsync(HttpMethod.Put, $"/api/v1/admin/settings/{key}",
                   new SaveSettingRequest(JsonValue.Create(5), facility, false, null, await raiser.SettingVersionAsync(key, facility), "Small rounding differences on invoices.")))
        {
            response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
            asked = (await ApiClient.ReadAsync<ApprovalRequestDto>(response, HttpMethod.Put, $"/api/v1/admin/settings/{key}")).Id;
        }

        (await RefusalAsync(keeper, GoodsReceipts.Path, order.Receipt($"INV-{Letters(10)}", 50m, 10m, discount: 6m))).ShouldBe((HttpStatusCode.UnprocessableEntity, "grn.rate_above_order"), "the setting is as it was until approved");

        try
        {
            await server.ApproveSettingAsync(asked);

            // The order's ₹45 and 5 %: ₹47.25. ₹47.50 (₹50 less 5 %) is above it, ₹47 (less 6 %) is not.
            (await RefusalAsync(keeper, GoodsReceipts.Path, order.Receipt($"INV-{Letters(10)}", 50m, 10m, discount: 5m))).ShouldBe((HttpStatusCode.UnprocessableEntity, "grn.rate_above_order"));
            (await keeper.PostAsync<GoodsReceiptCreated>(GoodsReceipts.Path, order.Receipt($"INV-{Letters(10)}", 50m, 10m, discount: 6m))).Status.ShouldBe(GoodsReceiptStatus.Draft);
        }
        finally
        {
            // Lowering it is made at once.
            await server.SaveSettingAsync(raiser, key, new SaveSettingRequest(JsonValue.Create(0), facility, false, null));
        }
    }

    /// <summary>
    /// An approved order raised by the hospital administrator, from the usual vendor, for the OP pharmacy: a new medicine at ₹50
    /// less 10 % a pack (ordered 100) and another at ₹20, which a line of the first may not name.
    /// </summary>
    private async Task<OrderUnderTest> OrderAsync(ApiClient raiser, ApiClient approver, decimal freeQuantity = 0m)
    {
        var store = (await raiser.GetAsync<List<StoreDto>>("/api/v1/inventory/stores?type=Pharmacy")).Single(s => s.Code == "OPPH").Id;
        var item = await MedicineAsync(raiser, "Cetirizine 10 mg Tablet");
        var other = await MedicineAsync(raiser, "Montelukast 10 mg Tablet");
        var vendor = (await raiser.GetAsync<PagedResult<VendorListItem>>("/api/v1/purchase/vendors?pageSize=100")).Items.Single(v => v.Code == "VEN-SBPD").Id;
        var created = await raiser.PostAsync<DocumentCreated>("/api/v1/purchase/orders", new SavePurchaseOrderRequest(
            vendor, store, null, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7), null, null,
            [new PurchaseOrderLineInput(item, 100m, freeQuantity, 50m, 10m, null), new PurchaseOrderLineInput(other, 100m, 0m, 20m, 0m, null)], null));
        await raiser.PostAsync($"/api/v1/purchase/orders/{created.Id}/submit");
        await approver.PostAsync($"/api/v1/purchase/orders/{created.Id}/approve");
        var detail = await raiser.GetAsync<PurchaseOrderDetail>($"/api/v1/purchase/orders/{created.Id}");
        return new OrderUnderTest(created.Id, store, vendor, item, detail.Lines.Single(l => l.ItemId == item).Id, detail.Lines.Single(l => l.ItemId == other).Id);
    }

    private static async Task<Guid> MedicineAsync(ApiClient admin, string name) =>
        (await admin.PostAsync<JsonElement>("/api/v1/inventory/items", new SaveItemRequest(
            Code: $"IT-{Letters(10)}", Name: $"{name} {Letters(6)}", GenericName: name, BrandName: null, Type: ItemType.Drug,
            CategoryId: null, Strength: "10 mg", DosageForm: "Tablet", PackSize: "Strip of 10", BaseUnit: "TAB", PurchaseUnit: "TAB", PurchaseUnitFactor: 1,
            HsnCode: "300490", GstRate: 5m, Schedule: DrugSchedule.Otc, IsControlled: false, IsColdChain: false, VedClass: VedClass.Essential,
            ReorderLevel: 0, ReorderQuantity: 0, MinimumStock: 0, MaximumStock: 0, Manufacturer: "Test Pharma", Barcode: null, IsActive: true, Version: null)))
            .GetProperty("id").GetGuid();

    /// <summary>The audit trail of one record, newest first, as Administration › Audit log shows it.</summary>
    private async Task<List<AuditEventDto>> TrailAsync(string entityType, Guid entityId, string action)
    {
        var auditor = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var path = $"/api/v1/admin/audit?entityType={entityType}&entityId={entityId}&action={action}&pageSize=200";
        return [.. (await auditor.GetAsync<PagedResult<AuditEventDto>>(path)).Items];
    }

    private static async Task<(HttpStatusCode Status, string? Code)> RefusalAsync(ApiClient api, string path, object body)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        using var problem = JsonDocument.Parse(text.Length == 0 ? "{}" : text);
        return (response.StatusCode, problem.RootElement.ValueKind == JsonValueKind.Object && problem.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null);
    }

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('A' + Random.Shared.Next(26))));

    /// <summary>The order the receipts are entered against: its first line (the medicine ordered at ₹50 less 10 %) and the other item's line.</summary>
    private sealed record OrderUnderTest(Guid Id, Guid Store, Guid Vendor, Guid Item, Guid Line, Guid OtherLine)
    {
        /// <param name="unnamed">The receipt line names no line of the order.</param>
        public CreateGoodsReceiptRequest Receipt(
            string invoice, decimal rate, decimal quantity, decimal discount = 10m, decimal freeQuantity = 0m, Guid? orderLine = null, string? reason = null,
            bool unnamed = false)
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            return new CreateGoodsReceiptRequest(
                Vendor, Store, Id, invoice, today, today, null,
                [new GoodsReceiptLineInput(Item, unnamed ? null : orderLine ?? Line, $"GRN{Letters(8)}", null, today.AddYears(2), quantity, freeQuantity, rate, 80m, discount, null, AcceptShortExpiry: false)],
                SendForApproval: false, RateVarianceReason: reason);
        }
    }
}
