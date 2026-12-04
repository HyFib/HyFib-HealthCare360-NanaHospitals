using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Adjustments;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Purchase;
using HyFib.HealthCare360.Platform.Security;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Maker-checker on a physical count's variances over the API (SC-4): whoever entered the counts made the variances as much
/// as whoever submitted the sheet, so they do not approve the write-off either. Before, only the submitter was refused:
/// the hospital administrator, who holds both inventory.counts and inventory.adjustments.approve, could type the counts,
/// have a store keeper submit the sheet, and approve the variance.
/// </summary>
public sealed class CountVarianceMakerCheckerTests(HospitalServer server)
{
    private const string Counts = "/api/v1/inventory/counts";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Whoever_entered_the_counts_does_not_approve_their_variance()
    {
        await server.CreateStaffAccountAsync("it-countmaker-keeper", SystemRoles.StoreKeeper);
        await server.CreateStaffAccountAsync("it-countmaker-checker", SystemRoles.HospitalAdmin);
        var keeper = await server.SignInAsync("it-countmaker-keeper");
        var checker = await server.SignInAsync("it-countmaker-checker");
        var administrator = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var store = await SupplyStock.NewStoreAsync(administrator, "Count store");
        var item = await SupplyStock.NewMedicineAsync(administrator, "Gentamicin 80 mg");
        await SupplyStock.ReceiveAsync(server, administrator, store, item, await SupplyStock.VendorAsync(administrator, "VEN-SBPD"), $"GN{SupplyStock.Letters(6)}", 20m);

        // The administrator counts the shelf (three vials short); the store keeper submits the sheet.
        var started = await administrator.PostAsync<DocumentCreated>(Counts, new StartCountRequest(store, null, null, "Month-end count"));
        var sheet = await administrator.GetAsync<CountDetail>($"{Counts}/{started.Id}");
        var line = sheet.Lines.ShouldHaveSingleItem();
        await administrator.PutAsync($"{Counts}/{started.Id}/lines", new RecordCountsRequest([new CountEntry(line.Id, 17m, "Three vials broken")], sheet.Version));
        var counted = await keeper.GetAsync<CountDetail>($"{Counts}/{started.Id}");
        var submitted = await keeper.PostAsync<JsonElement>($"{Counts}/{started.Id}/submit", new SubmitCountRequest(counted.Version));
        var adjustmentId = submitted.GetProperty("adjustmentId").GetGuid();

        // The administrator who counted may not approve the variance, nor may the store keeper who submitted it.
        var adjustment = await administrator.GetAsync<AdjustmentDetail>($"/api/v1/inventory/adjustments/{adjustmentId}");
        adjustment.CountedBy.ShouldNotBeNull().ShouldHaveSingleItem();
        using (var refused = await administrator.SendRawAsync(HttpMethod.Post, $"/api/v1/inventory/adjustments/{adjustmentId}/approve"))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            var problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(Ct)).RootElement;
            problem.GetProperty("code").GetString().ShouldBe("adjustment.self_approval");
            problem.GetProperty("detail").GetString().ShouldNotBeNull().ShouldStartWith("You entered counts");
        }

        (await administrator.GetAsync<AdjustmentDetail>($"/api/v1/inventory/adjustments/{adjustmentId}")).Status.ShouldBe(AdjustmentStatus.PendingApproval);

        // Another approver, who had no part in the count, approves it, and the stock follows the count.
        await checker.PostAsync($"/api/v1/inventory/adjustments/{adjustmentId}/approve");
        (await checker.GetAsync<AdjustmentDetail>($"/api/v1/inventory/adjustments/{adjustmentId}")).Status.ShouldBe(AdjustmentStatus.Approved);
        (await SupplyStock.BatchesAsync(server, store, item)).ShouldHaveSingleItem().QuantityOnHand.ShouldBe(17m);
    }
}
