using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Adjustments;
using HyFib.HealthCare360.Modules.SupplyChain.Features.ColdChain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Items;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Receipts;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stock;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stores;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Transfers;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Vendors;
using HyFib.HealthCare360.Modules.SupplyChain.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Server.Persistence.Migrations;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The cold-chain temperature log over the real API: a refrigerator set up with its range, readings entered by hand and
/// sent by a logger with its own key, an excursion alerted once to the store's in-charge with the cold-chain stock kept
/// there, the action recorded, the daily register, and a missed twice-daily check alerted. An excursion, live or found in
/// readings sent late, holds every cold-chain batch in the store, whatever else holds it, and stock received while it is
/// open; a batch goes back into use only when each excursion's hold on it is decided (usable, once the excursion has ended,
/// with evidence and a second person; or discard, with its write-off, both or neither) and no hold of its own is left. A
/// reading sent late that shows an excursion worse than when a batch was decided usable holds it again, once an upload, and
/// a release asked for on the excursion as it was is refused. A unit is taken out of use only with why and where its stock
/// went; a failed one ends its excursion there (audited at Critical), and comes back in use clean. Out of use it still takes
/// readings: one from before it went out of use is a reading sent late (it holds a released batch again), one taken since
/// is kept, marked, holding nothing, and alerted once a run out of range. Stock found by a count while an excursion is open
/// is held too; a unit's readings are recorded one at a time.
/// </summary>
public sealed class ColdChainLogTests(HospitalServer server)
{
    private const string Base = "/api/v1/inventory/cold-chain";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_excursion_is_alerted_once_to_the_in_charge_with_the_insulin_kept_there_and_ends_back_in_range()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var suffix = Letters(6);
        var inCharge = await UserIdAsync(pharmacist);
        var store = (await admin.PostAsync<JsonElement>("/api/v1/inventory/stores",
            new SaveStoreRequest($"CC{suffix}", $"Ward pharmacy {suffix}", StoreType.Pharmacy, null, inCharge, null, true, null))).GetProperty("id").GetGuid();
        var insulin = await InsulinAsync(admin, suffix);
        await ReceiveAsync(admin, store, insulin, $"INS{suffix}");

        // The pharmacist sets up the refrigerator; with no range given it takes 2–8 °C.
        var unitId = await CreateUnitAsync(pharmacist, store, $"F{suffix}", $"Fridge {suffix}");
        var unit = (await pharmacist.GetAsync<List<ColdStorageUnitDto>>($"{Base}/units?storeId={store}")).ShouldHaveSingleItem();
        (unit.Id, unit.MinCelsius, unit.MaxCelsius).ShouldBe((unitId, 2m, 8m));

        // The nurse reads 5 °C: in range, no alert.
        (await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(5m, null, null)))
            .OutOfRange.ShouldBeFalse();
        (await AlertsAsync(inCharge, suffix)).ShouldBeEmpty();

        // 11.2 °C: out of range, an excursion, and one alert to the in-charge naming the insulin and its batch.
        var warm = await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(11.2m, null, "Door found ajar"));
        (warm.OutOfRange, warm.AllowedRange).ShouldBe((true, "2 °C to 8 °C"));
        var excursionId = warm.ExcursionId.ShouldNotBeNull();
        var alert = (await AlertsAsync(inCharge, suffix)).ShouldHaveSingleItem();
        alert.GetProperty("title").GetString().ShouldBe($"Temperature out of range: Fridge {suffix}, Ward pharmacy {suffix}");
        alert.GetProperty("body").GetString().ShouldNotBeNull().ShouldContain($"batch INS{suffix}");

        // Still warm a little later: the same excursion, no second alert. Back to 6 °C: it ends.
        await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(12m, null, null));
        await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(6m, null, null));
        (await AlertsAsync(inCharge, suffix)).Count.ShouldBe(1);

        // The excursion waits for its action; the nurse records what was done.
        var open = (await nurse.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}&openOnly=true")).ShouldHaveSingleItem();
        (open.Id, open.HighestCelsius, open.ReadingsOutOfRange, open.EndedAt is not null, open.Extreme).ShouldBe((excursionId, 12m, 2, true, "up to 12 °C"));
        await nurse.PostAsync($"{Base}/excursions/{excursionId}/action", new ExcursionActionRequest("Insulin moved to the IP pharmacy fridge; kept, as below 25 °C for under an hour"));
        // The action is recorded, but the excursion stays open while the insulin it held waits for its decision.
        (await nurse.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}&openOnly=true")).ShouldHaveSingleItem().BatchesWaiting.ShouldBe(1);

        // The day's register: every reading, the low and the high, and the excursion with its action.
        var register = await pharmacist.GetAsync<ColdChainDailyRegister>($"{Base}/units/{unitId}/register");
        register.Readings.Select(r => r.Celsius).ShouldBe([5m, 11.2m, 12m, 6m]);
        (register.LowestCelsius, register.HighestCelsius).ShouldBe(((decimal?)5m, (decimal?)12m));
        register.Excursions.ShouldHaveSingleItem().ActionTaken.ShouldNotBeNull().ShouldStartWith("Insulin moved");
        register.Checks.Select(c => c.Slot).ShouldBe([ColdChainSlot.Morning, ColdChainSlot.Evening]);

        // A doctor (no cold-chain permission) does not record readings.
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        using var refused = await doctor.SendRawAsync(HttpMethod.Post, $"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(5m, null, null));
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task An_excursion_blocks_the_cold_chain_stock_until_each_batch_is_decided_usable_with_a_second_persons_approval()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        var other = await StoreAsync(admin, $"CD{suffix}", $"Destination {suffix}");

        // The fridge reads 11 °C overnight: the insulin is blocked from issue at once, whatever the reading is next.
        var warm = await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(11m, null, null));
        var excursionId = warm.ExcursionId.ShouldNotBeNull();
        var held = await BatchAsync(admin, store, insulin);
        held.IsBlocked.ShouldBeTrue();
        held.BlockReason.ShouldNotBeNull().ShouldContain($"Fridge {suffix}");

        // Back at 5 °C by morning: the excursion ends, but the quarantine stays until the batch is decided.
        await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(5m, null, null));
        var view = (await nurse.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}&openOnly=true")).ShouldHaveSingleItem();
        (view.EndedAt is not null, view.BatchesBlocked, view.BatchesWaiting).ShouldBe((true, 1, 1));
        view.Batches.ShouldHaveSingleItem().Status.ShouldBe(ColdChainHoldStatus.Pending);
        (await DispatchAcceptedAsync(admin, store, other, insulin)).ShouldBeFalse("a blocked batch is not issued");

        // The batch cannot be unblocked by the quality-hold route either.
        using (var unblock = await admin.SendRawAsync(HttpMethod.Post, $"/api/v1/inventory/stock/batches/{held.BatchId}/unblock", new UnblockBatchRequest(null)))
        {
            unblock.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await unblock.Content.ReadAsStringAsync(Ct)).ShouldContain("stock.cold_chain_hold");
        }

        // Usable needs evidence of at least 10 characters, and then a second person.
        var route = $"{Base}/excursions/{excursionId}/batches/{held.BatchId}/usable";
        using (var thin = await pharmacist.SendRawAsync(HttpMethod.Post, route, new ColdChainUsableRequest("ok")))
        {
            thin.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        var asked = await pharmacist.PostAsync<ApprovalRequestDto>(route, new ColdChainUsableRequest("Manufacturer stability data: 28 days below 30 C, letter of 9 November"));
        asked.Kind.ShouldBe(ColdChainReleaseApprovals.Kind);
        (await BatchAsync(admin, store, insulin)).IsBlocked.ShouldBeTrue();
        using (var self = await pharmacist.SendRawAsync(HttpMethod.Post, $"/api/v1/approvals/{asked.Id}/approve", new ApproveRequest(null, asked.Version)))
        {
            self.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        (await DispatchAcceptedAsync(admin, store, other, insulin)).ShouldBeFalse("still blocked until a second person approves");

        await MakerChecker.ApproveAsync(admin, await admin.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}"));
        (await BatchAsync(admin, store, insulin)).IsBlocked.ShouldBeFalse();
        var decided = (await nurse.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}")).ShouldHaveSingleItem();
        decided.BatchesWaiting.ShouldBe(0);
        var hold = decided.Batches.ShouldHaveSingleItem();
        (hold.Status, hold.BatchReleased, hold.Evidence).ShouldBe((ColdChainHoldStatus.Released, true, "Manufacturer stability data: 28 days below 30 C, letter of 9 November"));
        (await DispatchAcceptedAsync(admin, store, other, insulin)).ShouldBeTrue("released, it can be issued again");
    }

    [Fact]
    public async Task A_discarded_batch_stays_blocked_and_goes_to_a_write_off()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);

        var excursionId = (await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(12m, null, null))).ExcursionId.ShouldNotBeNull();
        var held = await BatchAsync(admin, store, insulin);

        var discarded = await pharmacist.PostAsync<ColdChainDiscarded>($"{Base}/excursions/{excursionId}/batches/{held.BatchId}/discard", new ColdChainDiscardRequest("Above 25 C for six hours"));
        discarded.AdjustmentNumber.ShouldNotBeNull();
        var batch = await BatchAsync(admin, store, insulin);
        (batch.IsBlocked, batch.OnHand).ShouldBe((true, 10m));

        var view = (await nurse.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}")).ShouldHaveSingleItem();
        view.BatchesWaiting.ShouldBe(0);
        view.Batches.ShouldHaveSingleItem().Status.ShouldBe(ColdChainHoldStatus.Discarded);

        // Not released by the quality-hold route while it has stock.
        using (var unblock = await admin.SendRawAsync(HttpMethod.Post, $"/api/v1/inventory/stock/batches/{held.BatchId}/unblock", new UnblockBatchRequest(null)))
        {
            unblock.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await unblock.Content.ReadAsStringAsync(Ct)).ShouldContain("stock.cold_chain_discarded");
        }

        // The write-off is approved by someone else, as every write-off is; the batch is then empty and still blocked.
        var adjustment = await admin.GetAsync<AdjustmentDetail>($"/api/v1/inventory/adjustments/{discarded.AdjustmentId}");
        adjustment.Lines.ShouldHaveSingleItem().QuantityChange.ShouldBe(-10m);
        await admin.PostAsync($"/api/v1/inventory/adjustments/{adjustment.Id}/approve");
        (await BatchAsync(admin, store, insulin)).OnHand.ShouldBe(0m);

        // A decided batch is not decided again.
        using var again = await pharmacist.SendRawAsync(HttpMethod.Post, $"{Base}/excursions/{excursionId}/batches/{held.BatchId}/usable",
            new ColdChainUsableRequest("Manufacturer stability data: 28 days below 30 C"));
        again.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        // The fridge back in range, the same lot arrives fresh: written off and empty, the discard does not hold it.
        await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(5m, null, null));
        await ReceiveAsync(admin, store, insulin, $"INS{suffix}");
        var fresh = await BatchAsync(admin, store, insulin);
        (fresh.BatchId, fresh.OnHand, fresh.IsBlocked).ShouldBe((held.BatchId, 10m, false));
        (await AuditAsync(held.BatchId, "stock_batch.cold_chain_lifted")).ShouldHaveSingleItem().Severity.ShouldBe(AuditSeverity.Warning);

        // The discard is spent: a quality hold put on the fresh stock is released at once, the old discard no part of it.
        await admin.PostAsync($"/api/v1/inventory/stock/batches/{held.BatchId}/block", new BlockBatchRequest("Quality hold: label check"));
        (await StatusAsync(admin, $"/api/v1/inventory/stock/batches/{held.BatchId}/unblock", new UnblockBatchRequest(null))).ShouldBe(HttpStatusCode.NoContent);
        (await BatchAsync(admin, store, insulin)).IsBlocked.ShouldBeFalse();
    }

    [Fact]
    public async Task An_excursion_open_across_the_update_that_brought_holds_has_its_stock_held_by_the_update()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        var other = await StoreAsync(admin, $"CD{suffix}", $"Destination {suffix}");

        // The fridge reads 11 °C. As before the update: the excursion open, nothing held, the insulin issuable.
        var excursionId = (await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(11m, null, null)))
            .ExcursionId.ShouldNotBeNull();
        var live = await BatchAsync(admin, store, insulin);
        var words = live.ColdChainHold.ShouldNotBeNull();
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            await db.Set<ColdChainBatchHold>().IgnoreQueryFilters().Where(h => h.ExcursionId == excursionId).ExecuteDeleteAsync(Ct);
            await db.Database.ExecuteSqlAsync($"UPDATE supplychain.stock_batches SET cold_chain_hold_reason = NULL, is_blocked = false WHERE id = {live.BatchId}", Ct);
        }

        (await BatchAsync(admin, store, insulin)).IsBlocked.ShouldBeFalse();

        // The update holds it, in the words the excursion gives its holds as it starts; run again, it holds nothing twice.
        for (var run = 0; run < 2; run++)
        {
            await using var scope = server.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Database.ExecuteSqlRawAsync(AddColdChainBatchHolds.HoldOpenExcursionsSql, Ct);
        }

        var held = await BatchAsync(admin, store, insulin);
        (held.IsBlocked, held.ColdChainHold).ShouldBe((true, words));
        (await DispatchAcceptedAsync(admin, store, other, insulin)).ShouldBeFalse("a held batch is not issued");
        var hold = (await nurse.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}&openOnly=true")).ShouldHaveSingleItem()
            .Batches.ShouldHaveSingleItem();
        (hold.BatchId, hold.BatchNumber, hold.Quantity, hold.Status).ShouldBe((live.BatchId, $"INS{suffix}", 10m, ColdChainHoldStatus.Pending));

        // Back in range, it stays held; it is decided as any hold is.
        await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(5m, null, null));
        (await BatchAsync(admin, store, insulin)).IsBlocked.ShouldBeTrue();
        var discarded = await pharmacist.PostAsync<ColdChainDiscarded>($"{Base}/excursions/{excursionId}/batches/{live.BatchId}/discard", new ColdChainDiscardRequest("Above 25 C for six hours"));
        discarded.AdjustmentNumber.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_logger_upload_that_starts_an_excursion_holds_the_cold_chain_stock()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        var key = await admin.PostAsync<ColdChainLoggerKey>($"{Base}/units/{unitId}/logger-key");

        var now = DateTimeOffset.UtcNow;
        var upload = new LoggerUploadRequest([new LoggerReadingInput(now.AddMinutes(-10), 5m), new LoggerReadingInput(now.AddMinutes(-5), 11.5m)]);
        (await UploadAsync(server.Anonymous().Http, key.Key, upload)).ShouldBe((HttpStatusCode.OK, 2, 0));

        var held = await BatchAsync(admin, store, insulin);
        held.IsBlocked.ShouldBeTrue();
        held.ColdChainHold.ShouldNotBeNull().ShouldContain($"Fridge {suffix}");
        var open = (await admin.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}&openOnly=true")).ShouldHaveSingleItem();
        (open.EndedAt, open.BatchesBlocked, open.BatchesWaiting).ShouldBe(((DateTimeOffset?)null, 1, 1));
        open.Batches.ShouldHaveSingleItem().BatchId.ShouldBe(held.BatchId);
        (await QueuedAsync(suffix)).Where(a => a.GetProperty("title").GetString()!.StartsWith("Temperature out of range", StringComparison.Ordinal))
            .ShouldHaveSingleItem().GetProperty("body").GetString().ShouldNotBeNull().ShouldContain("1 cold-chain batch(es) blocked");
    }

    [Fact]
    public async Task A_logger_upload_sent_late_that_was_out_of_range_holds_the_stock_that_was_in_the_store_then()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        await ReceiveAsync(admin, store, insulin, $"NEW{suffix}");
        var key = await admin.PostAsync<ColdChainLoggerKey>($"{Base}/units/{unitId}/logger-key");

        // The first lot has been in the store since yesterday; the second arrived this morning, after the night.
        var lots = await BatchesAsync(admin, store, insulin);
        var old = lots.Single(b => b.BatchNumber == $"INS{suffix}");
        var arrived = lots.Single(b => b.BatchNumber == $"NEW{suffix}");
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<StockBatch>().IgnoreQueryFilters()
                .Where(b => b.Id == old.BatchId).ExecuteUpdateAsync(u => u.SetProperty(b => b.CreatedAt, DateTimeOffset.UtcNow.AddDays(-1)), Ct);
        }

        // The morning check by hand: 5 °C, in range, nothing open.
        (await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(5m, null, null))).OutOfRange.ShouldBeFalse();

        // Two pens of the old lot go to another store before anyone knows.
        var other = await StoreAsync(admin, $"CD{suffix}", $"Destination {suffix}");
        using (var sent = await admin.SendRawAsync(HttpMethod.Post, "/api/v1/inventory/transfers",
                   new DispatchTransferRequest(store, other, null, [new TransferLineInput(insulin, 2m, old.BatchId)])))
        {
            sent.IsSuccessStatusCode.ShouldBeTrue(await sent.Content.ReadAsStringAsync(Ct));
        }

        // The logger was offline overnight; back on the network it sends what it kept: 11 °C and 12 °C, then 6 °C.
        var now = DateTimeOffset.UtcNow;
        var night = new LoggerUploadRequest(
            [new LoggerReadingInput(now.AddHours(-3), 11m), new LoggerReadingInput(now.AddHours(-2.5), 12m), new LoggerReadingInput(now.AddHours(-2), 6m)]);
        (await UploadAsync(server.Anonymous().Http, key.Key, night)).ShouldBe((HttpStatusCode.OK, 3, 0));

        // An excursion over the span, found late: the lot that was there is held, the one that came after is not.
        var found = (await nurse.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}&openOnly=true")).ShouldHaveSingleItem();
        (found.EndedAt.ShouldNotBeNull() - found.StartedAt).ShouldBe(TimeSpan.FromHours(1));
        (found.HighestCelsius, found.ReadingsOutOfRange, found.BatchesWaiting).ShouldBe((12m, 2, 1));
        found.Batches.ShouldHaveSingleItem().BatchId.ShouldBe(old.BatchId);
        lots = await BatchesAsync(admin, store, insulin);
        var heldLot = lots.Single(b => b.BatchId == old.BatchId);
        heldLot.IsBlocked.ShouldBeTrue();
        heldLot.ColdChainHold.ShouldNotBeNull().ShouldContain("found in readings sent late");
        lots.Single(b => b.BatchId == arrived.BatchId).IsBlocked.ShouldBeFalse();
        (await admin.GetAsync<List<ColdStorageUnitDto>>($"{Base}/units?storeId={store}")).ShouldHaveSingleItem().OpenExcursionId.ShouldBeNull("the unit is in range now");

        // What had already left the store is not held, but it is listed, with where it went, for the pharmacist to block there.
        var movedOut = found.StockMovedOut.ShouldNotBeNull();
        movedOut.ShouldContain($"batch INS{suffix}: 2 PEN transferred to Destination {suffix}");
        movedOut.ShouldNotContain($"NEW{suffix}");

        // One alert, naming the extreme the upload shows within the span (12 °C), not only its first reading.
        var alert = (await QueuedAsync(suffix)).Single(a => a.GetProperty("title").GetString()!.StartsWith("Temperature out of range (found late)", StringComparison.Ordinal))
            .GetProperty("body").GetString().ShouldNotBeNull();
        alert.ShouldContain(", up to 12 °C, allowed");
        alert.ShouldContain($"2 PEN transferred to Destination {suffix}");
    }

    [Fact]
    public async Task A_release_is_asked_for_only_once_the_excursion_has_ended_and_shows_its_extreme_and_duration()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        var start = DateTimeOffset.UtcNow.AddHours(-2);

        var excursionId = (await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(11m, start, null)))
            .ExcursionId.ShouldNotBeNull();
        var held = await BatchAsync(admin, store, insulin);
        var route = $"{Base}/excursions/{excursionId}/batches/{held.BatchId}/usable";
        var evidence = new ColdChainUsableRequest("Manufacturer stability data: 28 days below 30 C");
        using (var open = await pharmacist.SendRawAsync(HttpMethod.Post, route, evidence))
        {
            open.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await open.Content.ReadAsStringAsync(Ct)).ShouldContain("cold_chain.excursion_open");
        }

        await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(5m, start.AddMinutes(40), null));
        var asked = await pharmacist.PostAsync<ApprovalRequestDto>(route, evidence);
        var excursion = asked.Details.Single(d => d.Label == "Excursion").Value;
        excursion.ShouldContain($"Fridge {suffix}");
        excursion.ShouldContain("(40 min), up to 11 °C");
        asked.Details.ShouldNotContain(d => d.Label == "Also held");
    }

    [Fact]
    public async Task A_hold_put_over_the_cold_chain_hold_does_not_release_the_batch_and_is_released_only_after_it()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        var other = await StoreAsync(admin, $"CD{suffix}", $"Destination {suffix}");
        var excursionId = await EndedExcursionAsync(unitId, DateTimeOffset.UtcNow.AddHours(-2));
        var held = await BatchAsync(admin, store, insulin);
        var batchRoute = $"/api/v1/inventory/stock/batches/{held.BatchId}";

        // One person puts a quality hold over it, then releases it: refused while the excursion's hold waits for its decision.
        await admin.PostAsync($"{batchRoute}/block", new BlockBatchRequest("x"));
        (await UnblockCodeAsync(admin, held.BatchId)).ShouldBe("stock.cold_chain_hold");
        var still = await BatchAsync(admin, store, insulin);
        (still.IsBlocked, still.ColdChainHold is not null).ShouldBe((true, true));

        // Nor does a recall put over it go to a recall's approval.
        await admin.PostAsync($"{batchRoute}/block", new BlockBatchRequest("Recall notice RC-3", Recall: true));
        (await UnblockCodeAsync(admin, held.BatchId)).ShouldBe("stock.cold_chain_hold");
        (await DispatchAcceptedAsync(admin, store, other, insulin)).ShouldBeFalse();

        // Decided usable and approved: the decision is recorded, and the batch stays held on its recall.
        var asked = await pharmacist.PostAsync<ApprovalRequestDto>($"{Base}/excursions/{excursionId}/batches/{held.BatchId}/usable",
            new ColdChainUsableRequest("Manufacturer stability data: 28 days below 30 C"));
        asked.Details.Single(d => d.Label == "Also held").Value.ShouldContain("Recall notice RC-3");
        await MakerChecker.ApproveAsync(admin, await admin.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}"));
        var recalled = await BatchAsync(admin, store, insulin);
        (recalled.IsBlocked, recalled.IsRecalled, recalled.ColdChainHold).ShouldBe((true, true, (string?)null));
        var decided = (await admin.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}")).ShouldHaveSingleItem().Batches.ShouldHaveSingleItem();
        (decided.Status, decided.BatchReleased, decided.BatchBlocked).ShouldBe((ColdChainHoldStatus.Released, false, true));

        // The recall released as a recall is: two people. Then the batch is used again.
        using (var unblock = await admin.SendRawAsync(HttpMethod.Post, $"{batchRoute}/unblock", new UnblockBatchRequest("Recall withdrawn")))
        {
            unblock.StatusCode.ShouldBe(HttpStatusCode.Accepted);
            var recallAsked = (await unblock.Content.ReadFromJsonAsync<ApprovalRequestDto>(ApiClient.Json, Ct)).ShouldNotBeNull();
            await MakerChecker.ApproveAsync(pharmacist, await pharmacist.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{recallAsked.Id}"));
        }

        (await BatchAsync(admin, store, insulin)).IsBlocked.ShouldBeFalse();
        (await DispatchAcceptedAsync(admin, store, other, insulin)).ShouldBeTrue();
    }

    [Fact]
    public async Task A_batch_on_a_quality_hold_when_the_excursion_starts_is_held_by_it_too_and_stays_blocked_until_both_are_released()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        var held = await BatchAsync(admin, store, insulin);
        await admin.PostAsync($"/api/v1/inventory/stock/batches/{held.BatchId}/block", new BlockBatchRequest("Quality hold: label check"));

        var excursionId = await EndedExcursionAsync(unitId, DateTimeOffset.UtcNow.AddHours(-2));

        // The excursion holds it too, its quality hold left as it was.
        var hold = (await admin.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}&openOnly=true")).ShouldHaveSingleItem().Batches.ShouldHaveSingleItem();
        (hold.BatchId, hold.Status).ShouldBe((held.BatchId, ColdChainHoldStatus.Pending));
        hold.HeldFor.ShouldNotBeNull().ShouldStartWith("Quality hold: label check; Cold-chain excursion at");

        // Its quality hold is not released while the excursion's waits, as the Release button in the batch drawer would try.
        (await UnblockCodeAsync(admin, held.BatchId)).ShouldBe("stock.cold_chain_hold");
        (await BatchAsync(admin, store, insulin)).IsBlocked.ShouldBeTrue();

        // Decided usable: still on its quality hold, which is then released at once, as quality holds are.
        var asked = await pharmacist.PostAsync<ApprovalRequestDto>($"{Base}/excursions/{excursionId}/batches/{held.BatchId}/usable",
            new ColdChainUsableRequest("Manufacturer stability data: 28 days below 30 C"));
        await MakerChecker.ApproveAsync(admin, await admin.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}"));
        (await BatchAsync(admin, store, insulin)).BlockReason.ShouldBe("Quality hold: label check");
        (await StatusAsync(admin, $"/api/v1/inventory/stock/batches/{held.BatchId}/unblock", new UnblockBatchRequest(null))).ShouldBe(HttpStatusCode.NoContent);
        (await BatchAsync(admin, store, insulin)).IsBlocked.ShouldBeFalse();
    }

    [Fact]
    public async Task A_recall_release_asked_before_an_excursion_is_not_made_while_the_excursions_hold_waits()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        var held = await BatchAsync(admin, store, insulin);
        await admin.PostAsync($"/api/v1/inventory/stock/batches/{held.BatchId}/block", new BlockBatchRequest("Recall notice RC-7", Recall: true));
        ApprovalRequestDto recallAsked;
        using (var unblock = await admin.SendRawAsync(HttpMethod.Post, $"/api/v1/inventory/stock/batches/{held.BatchId}/unblock", new UnblockBatchRequest("Recall withdrawn")))
        {
            unblock.StatusCode.ShouldBe(HttpStatusCode.Accepted);
            recallAsked = (await unblock.Content.ReadFromJsonAsync<ApprovalRequestDto>(ApiClient.Json, Ct)).ShouldNotBeNull();
        }

        await EndedExcursionAsync(unitId, DateTimeOffset.UtcNow.AddHours(-2));

        // Approved after the excursion held the batch: not made, and the batch stays blocked.
        using (var approve = await pharmacist.SendRawAsync(HttpMethod.Post, $"/api/v1/approvals/{recallAsked.Id}/approve", new ApproveRequest(null, recallAsked.Version)))
        {
            approve.IsSuccessStatusCode.ShouldBeFalse();
            (await approve.Content.ReadAsStringAsync(Ct)).ShouldContain("stock.cold_chain_hold");
        }

        (await pharmacist.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{recallAsked.Id}")).Status.ShouldBe(ApprovalStatus.Failed);
        var batch = await BatchAsync(admin, store, insulin);
        (batch.IsBlocked, batch.IsRecalled, batch.ColdChainHold is not null).ShouldBe((true, true, true));
    }

    [Fact]
    public async Task A_second_excursion_holds_the_batch_again_and_it_goes_back_into_use_only_when_both_are_decided()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        var start = DateTimeOffset.UtcNow.AddHours(-3);
        var first = await EndedExcursionAsync(unitId, start);
        var second = await EndedExcursionAsync(unitId, start.AddHours(1));
        var held = await BatchAsync(admin, store, insulin);

        var excursions = await admin.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}&openOnly=true");
        excursions.Select(e => e.Id).ShouldBe([second, first]);
        excursions.ShouldAllBe(e => e.Batches.Single().BatchId == held.BatchId && e.Batches.Single().Status == ColdChainHoldStatus.Pending);

        // The first decided usable: the batch stays held, by the second. The approver sees the other excursion too, and the
        // batch's time out of range in all, which stability data limits.
        var asked = await pharmacist.PostAsync<ApprovalRequestDto>($"{Base}/excursions/{first}/batches/{held.BatchId}/usable",
            new ColdChainUsableRequest("Manufacturer stability data: 28 days below 30 C"));
        asked.Details.Single(d => d.Label == "Also held").Value.ShouldContain("waiting for its own decision");
        asked.Details.Single(d => d.Label == "Earlier excursions").Value.ShouldBe("None");
        asked.Details.Single(d => d.Label == "Later excursions").Value.ShouldEndWith("(30 min), up to 11 °C: waiting for its decision");
        asked.Details.Single(d => d.Label == "Time out of range in all").Value.ShouldBe("1 h over 2 excursions");
        await MakerChecker.ApproveAsync(admin, await admin.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}"));
        (await BatchAsync(admin, store, insulin)).IsBlocked.ShouldBeTrue();
        var after = await admin.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}");
        var firstHold = after.Single(e => e.Id == first).Batches.ShouldHaveSingleItem();
        (firstHold.Status, firstHold.BatchReleased, firstHold.BatchBlocked).ShouldBe((ColdChainHoldStatus.Released, false, true));
        firstHold.HeldFor.ShouldNotBeNull().ShouldStartWith("Cold-chain excursion at");
        after.Single(e => e.Id == second).BatchesWaiting.ShouldBe(1);

        // The second decided usable too, the first shown decided: it goes back into use.
        asked = await pharmacist.PostAsync<ApprovalRequestDto>($"{Base}/excursions/{second}/batches/{held.BatchId}/usable",
            new ColdChainUsableRequest("Manufacturer stability data: 28 days below 30 C"));
        var earlier = asked.Details.Single(d => d.Label == "Earlier excursions").Value;
        earlier.ShouldStartWith($"Fridge {suffix}: ");
        earlier.ShouldContain("(30 min), up to 11 °C: decided usable by");
        asked.Details.ShouldNotContain(d => d.Label == "Later excursions");
        asked.Details.Single(d => d.Label == "Time out of range in all").Value.ShouldBe("1 h over 2 excursions");
        await MakerChecker.ApproveAsync(admin, await admin.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}"));
        (await BatchAsync(admin, store, insulin)).IsBlocked.ShouldBeFalse();
    }

    [Fact]
    public async Task Stock_received_into_the_store_while_an_excursion_is_open_is_held_too()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(11m, null, null));

        await ReceiveAsync(admin, store, insulin, $"NEW{suffix}");
        var during = (await BatchesAsync(admin, store, insulin)).Single(b => b.BatchNumber == $"NEW{suffix}");
        during.IsBlocked.ShouldBeTrue();
        during.ColdChainHold.ShouldNotBeNull().ShouldContain($"Fridge {suffix}");
        (await admin.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}&openOnly=true")).ShouldHaveSingleItem().Batches.Count.ShouldBe(2);

        // Back in range: stock received after that is not held.
        await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(5m, null, null));
        await ReceiveAsync(admin, store, insulin, $"AFT{suffix}");
        (await BatchesAsync(admin, store, insulin)).Single(b => b.BatchNumber == $"AFT{suffix}").IsBlocked.ShouldBeFalse();
    }

    [Fact]
    public async Task A_batch_the_excursion_did_not_hold_or_another_facilitys_hold_is_not_found()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        var elsewhere = await StoreAsync(admin, $"CE{suffix}", $"Elsewhere {suffix}");
        await ReceiveAsync(admin, elsewhere, insulin, $"ELS{suffix}");
        var notHeld = await BatchAsync(admin, elsewhere, insulin);
        var excursionId = await EndedExcursionAsync(unitId, DateTimeOffset.UtcNow.AddHours(-2));
        var held = await BatchAsync(admin, store, insulin);
        var evidence = new ColdChainUsableRequest("Manufacturer stability data: 28 days below 30 C");

        // A batch in another store, which the excursion did not hold.
        (await StatusAsync(pharmacist, $"{Base}/excursions/{excursionId}/batches/{notHeld.BatchId}/usable", evidence)).ShouldBe(HttpStatusCode.NotFound);
        (await StatusAsync(pharmacist, $"{Base}/excursions/{excursionId}/batches/{notHeld.BatchId}/discard", new ColdChainDiscardRequest(null)))
            .ShouldBe(HttpStatusCode.NotFound);

        // The excursion's hold as another facility of the group has it: a user here does not find it, and nothing changes.
        var annexe = await AnnexeAsync(admin);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<ColdChainBatchHold>().IgnoreQueryFilters()
                .Where(h => h.ExcursionId == excursionId).ExecuteUpdateAsync(u => u.SetProperty(h => h.FacilityId, annexe), Ct);
        }

        (await StatusAsync(pharmacist, $"{Base}/excursions/{excursionId}/batches/{held.BatchId}/usable", evidence)).ShouldBe(HttpStatusCode.NotFound);
        (await StatusAsync(pharmacist, $"{Base}/excursions/{excursionId}/batches/{held.BatchId}/discard", new ColdChainDiscardRequest(null)))
            .ShouldBe(HttpStatusCode.NotFound);
        (await BatchAsync(admin, store, insulin)).IsBlocked.ShouldBeTrue();
        (await WriteOffLinesAsync(held.BatchId)).ShouldBe(0);
    }

    [Fact]
    public async Task Concurrent_decisions_on_a_held_batch_leave_one_standing_and_raise_at_most_one_write_off()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        await ReceiveAsync(admin, store, insulin, $"TWO{suffix}");
        var excursionId = await EndedExcursionAsync(unitId, DateTimeOffset.UtcNow.AddHours(-2));
        var lots = await BatchesAsync(admin, store, insulin);
        var first = lots.Single(b => b.BatchNumber == $"INS{suffix}").BatchId;
        var second = lots.Single(b => b.BatchNumber == $"TWO{suffix}").BatchId;

        // A release waiting for approval, and a discard, at the same moment: one decision stands, with its write-off or none.
        var asked = await pharmacist.PostAsync<ApprovalRequestDto>($"{Base}/excursions/{excursionId}/batches/{first}/usable",
            new ColdChainUsableRequest("Manufacturer stability data: 28 days below 30 C"));
        var answers = await Task.WhenAll(
            pharmacist.SendRawAsync(HttpMethod.Post, $"{Base}/excursions/{excursionId}/batches/{first}/discard", new ColdChainDiscardRequest("Above 25 C")),
            admin.SendRawAsync(HttpMethod.Post, $"/api/v1/approvals/{asked.Id}/approve", new ApproveRequest(null, asked.Version)));
        var (discarded, approved) = (answers[0].IsSuccessStatusCode, answers[1].IsSuccessStatusCode);
        foreach (var answer in answers)
        {
            answer.Dispose();
        }

        var decision = (await admin.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}")).ShouldHaveSingleItem()
            .Batches.Single(b => b.BatchId == first);
        (discarded ^ approved).ShouldBeTrue("one of the two is made, never both");
        decision.Status.ShouldBe(discarded ? ColdChainHoldStatus.Discarded : ColdChainHoldStatus.Released);
        (await WriteOffLinesAsync(first)).ShouldBe(discarded ? 1 : 0);
        (await BatchesAsync(admin, store, insulin)).Single(b => b.BatchId == first).IsBlocked.ShouldBe(discarded);

        // Two discards at the same moment: one is made, the other finds it decided; one write-off.
        var discards = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
            pharmacist.SendRawAsync(HttpMethod.Post, $"{Base}/excursions/{excursionId}/batches/{second}/discard", new ColdChainDiscardRequest(null))));
        discards.Count(r => r.IsSuccessStatusCode).ShouldBe(1);
        foreach (var answer in discards)
        {
            answer.Dispose();
        }

        (await WriteOffLinesAsync(second)).ShouldBe(1);
    }

    [Fact]
    public async Task A_reading_sent_late_that_shows_the_excursion_worse_after_its_release_holds_the_batch_again()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        var other = await StoreAsync(admin, $"CD{suffix}", $"Destination {suffix}");
        var key = await admin.PostAsync<ColdChainLoggerKey>($"{Base}/units/{unitId}/logger-key");

        // Read by hand: 11 °C, back to 5 °C half an hour later. Decided usable on that, approved, and the insulin used again.
        var start = DateTimeOffset.UtcNow.AddHours(-3);
        var excursionId = await EndedExcursionAsync(unitId, start);
        var held = await BatchAsync(admin, store, insulin);
        var asked = await pharmacist.PostAsync<ApprovalRequestDto>($"{Base}/excursions/{excursionId}/batches/{held.BatchId}/usable",
            new ColdChainUsableRequest("Manufacturer stability data: 28 days below 30 C"));
        await MakerChecker.ApproveAsync(admin, await admin.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}"));
        (await DispatchAcceptedAsync(admin, store, other, insulin)).ShouldBeTrue();

        // The logger, offline meanwhile, sends what it kept: 15 °C, then 27 °C, inside the excursion.
        var late = new LoggerUploadRequest([new LoggerReadingInput(start.AddMinutes(10), 15m), new LoggerReadingInput(start.AddMinutes(20), 27m)]);
        (await UploadAsync(server.Anonymous().Http, key.Key, late)).ShouldBe((HttpStatusCode.OK, 2, 0));

        // What is left of the insulin is blocked again, waiting for a decision on the excursion as it now reads.
        var again = await BatchAsync(admin, store, insulin);
        (again.IsBlocked, again.OnHand).ShouldBe((true, 9m));
        again.ColdChainHold.ShouldNotBeNull().ShouldContain($"Fridge {suffix}");
        (await DispatchAcceptedAsync(admin, store, other, insulin)).ShouldBeFalse();
        var excursion = (await admin.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}&openOnly=true")).ShouldHaveSingleItem();
        (excursion.Id, excursion.HighestCelsius, excursion.ReadingsOutOfRange, excursion.BatchesWaiting).ShouldBe((excursionId, 27m, 3, 1));
        var hold = excursion.Batches.ShouldHaveSingleItem();
        (hold.Status, hold.Evidence, hold.Quantity).ShouldBe((ColdChainHoldStatus.Pending, (string?)null, 9m));
        excursion.StockMovedOut.ShouldNotBeNull().ShouldContain($"batch INS{suffix}: 1 PEN transferred to Destination {suffix}");

        // One critical alert, found late: the extreme the whole upload shows, the batch held again, and the pen that had left
        // the store.
        var alert = (await QueuedAsync(suffix))
            .Where(a => a.GetProperty("title").GetString()!.StartsWith("Temperature out of range (found late)", StringComparison.Ordinal)).ShouldHaveSingleItem();
        alert.GetProperty("severity").GetString().ShouldBe("critical");
        var body = alert.GetProperty("body").GetString().ShouldNotBeNull();
        body.ShouldContain("it was up to 27 °C");
        body.ShouldContain($"batch INS{suffix} (9 on hand)");
        body.ShouldContain($"1 PEN transferred to Destination {suffix}");
        (await AuditAsync(held.BatchId, "stock_batch.cold_chain_reheld")).ShouldHaveSingleItem().Severity.ShouldBe(AuditSeverity.Critical);
    }

    [Fact]
    public async Task A_release_waiting_when_a_reading_sent_late_changes_the_excursion_is_refused_as_stale()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        var start = DateTimeOffset.UtcNow.AddHours(-3);
        var excursionId = await EndedExcursionAsync(unitId, start);
        var held = await BatchAsync(admin, store, insulin);
        var route = $"{Base}/excursions/{excursionId}/batches/{held.BatchId}/usable";
        var evidence = new ColdChainUsableRequest("Manufacturer stability data: 28 days below 30 C");
        var asked = await pharmacist.PostAsync<ApprovalRequestDto>(route, evidence);

        // A night reading entered late, inside the excursion and no warmer: the excursion is not what the release was asked on.
        (await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(10m, start.AddMinutes(10), null)))
            .OutOfRange.ShouldBeTrue();
        using (var approve = await admin.SendRawAsync(HttpMethod.Post, $"/api/v1/approvals/{asked.Id}/approve", new ApproveRequest(null, asked.Version)))
        {
            approve.IsSuccessStatusCode.ShouldBeFalse();
            (await approve.Content.ReadAsStringAsync(Ct)).ShouldContain("approval.stale");
        }

        (await admin.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}")).Status.ShouldBe(ApprovalStatus.Failed);
        (await BatchAsync(admin, store, insulin)).IsBlocked.ShouldBeTrue();
        var excursion = (await admin.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}&openOnly=true")).ShouldHaveSingleItem();
        (excursion.ReadingsOutOfRange, excursion.Batches.Single().Status).ShouldBe((2, ColdChainHoldStatus.Pending));

        // Asked again, on the excursion as it is now: approved, and the batch goes back into use.
        var again = await pharmacist.PostAsync<ApprovalRequestDto>(route, evidence);
        again.Details.Single(d => d.Label == "Excursion").Value.ShouldContain("2 readings out of range");
        await MakerChecker.ApproveAsync(admin, await admin.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{again.Id}"));
        (await BatchAsync(admin, store, insulin)).IsBlocked.ShouldBeFalse();
    }

    [Fact]
    public async Task Stock_received_while_the_excursion_is_open_into_a_batch_discarded_and_written_off_waits_for_a_new_decision()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        var excursionId = (await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(11m, null, null)))
            .ExcursionId.ShouldNotBeNull();
        var held = await BatchAsync(admin, store, insulin);
        var discard = $"{Base}/excursions/{excursionId}/batches/{held.BatchId}/discard";
        var discarded = await pharmacist.PostAsync<ColdChainDiscarded>(discard, new ColdChainDiscardRequest("Above 25 C"));
        await admin.PostAsync($"/api/v1/inventory/adjustments/{discarded.AdjustmentId}/approve");
        (await BatchAsync(admin, store, insulin)).OnHand.ShouldBe(0m);

        // The same lot arrives while the fridge is still out of range: it went into the failing cold chain too, and the
        // discard was a decision about the stock written off, not about it.
        await ReceiveAsync(admin, store, insulin, $"INS{suffix}");
        var fresh = await BatchAsync(admin, store, insulin);
        (fresh.BatchId, fresh.OnHand, fresh.IsBlocked).ShouldBe((held.BatchId, 10m, true));
        var hold = (await admin.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}&openOnly=true")).ShouldHaveSingleItem()
            .Batches.ShouldHaveSingleItem();
        (hold.Status, hold.AdjustmentId, hold.Quantity).ShouldBe((ColdChainHoldStatus.Pending, (Guid?)null, 10m));
        (await AuditAsync(held.BatchId, "stock_batch.cold_chain_reheld")).ShouldHaveSingleItem().Severity.ShouldBe(AuditSeverity.Warning);
        (await AuditAsync(held.BatchId, "stock_batch.cold_chain_lifted")).ShouldBeEmpty("it came in under the open excursion: its hold was never lifted");

        // It is decided as any held batch is: discarded again, with a write-off of its own.
        (await pharmacist.PostAsync<ColdChainDiscarded>(discard, new ColdChainDiscardRequest(null))).AdjustmentId.ShouldNotBe(discarded.AdjustmentId);
    }

    [Fact]
    public async Task A_hold_placed_or_released_waits_for_its_batchs_stock_lock_and_an_excursion_waits_only_on_items_the_store_has()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        var none = await InsulinAsync(admin, $"{suffix}N"); // cold chain, and none of it in the store
        var route = $"/api/v1/inventory/stock/batches/{(await BatchAsync(admin, store, insulin)).BatchId}";

        // A movement of the insulin in this store holds its lock: a hold placed or released waits for it, then goes through.
        await WaitsForStockLockAsync(store, insulin, () => admin.PostAsync($"{route}/block", new BlockBatchRequest("Quality hold: label check")));
        (await BatchAsync(admin, store, insulin)).IsBlocked.ShouldBeTrue();
        await WaitsForStockLockAsync(store, insulin, () => admin.PostAsync($"{route}/unblock", new UnblockBatchRequest(null)));
        (await BatchAsync(admin, store, insulin)).IsBlocked.ShouldBeFalse();

        // An excursion holds the store's insulin without waiting on a movement of an item the store has none of.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            await using var movement = await db.Database.BeginTransactionAsync(Ct);
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({StockService.LockKey(store, none)})", Ct);
            var warm = nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(11m, null, null));
            (await Task.WhenAny(warm, Task.Delay(TimeSpan.FromSeconds(10), Ct))).ShouldBeSameAs(warm, "Nothing of that item is in the store to hold.");
            (await warm).ExcursionId.ShouldNotBeNull();
            await movement.CommitAsync(Ct);
        }

        (await BatchAsync(admin, store, insulin)).IsBlocked.ShouldBeTrue();
    }

    [Fact]
    public async Task A_recall_released_while_a_discard_still_holds_the_batch_says_it_is_still_held()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        var held = await BatchAsync(admin, store, insulin);
        var batchRoute = $"/api/v1/inventory/stock/batches/{held.BatchId}";
        await admin.PostAsync($"{batchRoute}/block", new BlockBatchRequest("Recall notice RC-8", Recall: true));
        ApprovalRequestDto recallAsked;
        using (var unblock = await admin.SendRawAsync(HttpMethod.Post, $"{batchRoute}/unblock", new UnblockBatchRequest("Recall withdrawn")))
        {
            unblock.StatusCode.ShouldBe(HttpStatusCode.Accepted);
            recallAsked = (await unblock.Content.ReadFromJsonAsync<ApprovalRequestDto>(ApiClient.Json, Ct)).ShouldNotBeNull();
        }

        // An excursion holds it meanwhile, and it is discarded: its write-off waits for approval.
        var excursionId = await EndedExcursionAsync(unitId, DateTimeOffset.UtcNow.AddHours(-2));
        await pharmacist.PostAsync<ColdChainDiscarded>($"{Base}/excursions/{excursionId}/batches/{held.BatchId}/discard", new ColdChainDiscardRequest("Above 25 C"));

        // The recall's release approved: the recall goes, the discard keeps the batch blocked, and the outcome says so.
        var approved = await MakerChecker.ApproveAsync(pharmacist, await pharmacist.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{recallAsked.Id}"));
        approved.Outcome.ShouldNotBeNull().ShouldContain("recall released, still held: Cold-chain excursion at");
        var batch = await BatchAsync(admin, store, insulin);
        (batch.IsBlocked, batch.IsRecalled, batch.ColdChainHold is not null).ShouldBe((true, false, true));
        (await AuditAsync(held.BatchId, "stock_batch.recall_released")).ShouldHaveSingleItem().Summary.ShouldNotBeNull().ShouldContain("still held");
    }

    [Fact]
    public async Task A_unit_taken_out_of_use_while_out_of_range_ends_its_excursion_so_its_batches_can_be_decided_and_it_comes_back_clean()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        var key = await admin.PostAsync<ColdChainLoggerKey>($"{Base}/units/{unitId}/logger-key");

        // The fridge fails at night and stays warm: the insulin is held, and no release can be asked for while it is.
        var excursionId = (await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(11m, null, null)))
            .ExcursionId.ShouldNotBeNull();
        var held = await BatchAsync(admin, store, insulin);
        var route = $"{Base}/excursions/{excursionId}/batches/{held.BatchId}/usable";
        var evidence = new ColdChainUsableRequest("Manufacturer stability data: 28 days below 30 C");
        (await StatusAsync(pharmacist, route, evidence)).ShouldBe(HttpStatusCode.UnprocessableEntity);

        // The insulin moved to a working fridge, the failed one is taken out of use, with why: at least 10 characters.
        (await PutUnitAsync(pharmacist, store, unitId, isActive: false, reason: null)).ShouldBe(HttpStatusCode.BadRequest);
        (await PutUnitAsync(pharmacist, store, unitId, isActive: false, reason: "  broken  ")).ShouldBe(HttpStatusCode.BadRequest);
        (await admin.GetAsync<List<ColdStorageUnitDto>>($"{Base}/units?storeId={store}")).ShouldHaveSingleItem().IsActive.ShouldBeTrue();
        const string why = "Compressor failed; insulin moved to the IP pharmacy fridge at 02:30";
        (await PutUnitAsync(pharmacist, store, unitId, isActive: false, reason: why)).ShouldBe(HttpStatusCode.NoContent);

        // Its excursion ends then, with who and why, audited at Critical.
        var unit = (await admin.GetAsync<List<ColdStorageUnitDto>>($"{Base}/units?storeId={store}")).ShouldHaveSingleItem();
        (unit.IsActive, unit.OpenExcursionId, unit.OutOfUseFrom is not null).ShouldBe((false, (Guid?)null, true));
        var ended = (await admin.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}&openOnly=true")).ShouldHaveSingleItem();
        (ended.Id, ended.EndedAt is not null, ended.OutOfUseReason, ended.OutOfUseBy is not null, ended.BatchesWaiting).ShouldBe((excursionId, true, why, true, 1));
        var audited = (await AuditAsync(nameof(ColdStorageUnit), unitId, "inventory.cold_chain_unit_out_of_use")).ShouldHaveSingleItem();
        audited.Severity.ShouldBe(AuditSeverity.Critical);
        audited.Summary.ShouldNotBeNull().ShouldContain(why);

        // Read while out of use, the failed fridge's 25 °C is kept, marked so: it holds nothing, opens no excursion, and is
        // alerted, critical, in case anything is still in it.
        var meanwhileByHand = await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(25m, null, null));
        (meanwhileByHand.OutOfRange, meanwhileByHand.WhileOutOfUse, meanwhileByHand.ExcursionId).ShouldBe((true, true, (Guid?)null));
        (await admin.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}")).ShouldHaveSingleItem().Id.ShouldBe(excursionId);
        OutOfUseAlerts(await QueuedAsync(suffix)).ShouldHaveSingleItem().GetProperty("severity").GetString().ShouldBe("critical");

        // Its batch is decided as for any excursion ended: asked for with the evidence, the approver told how it ended.
        var asked = await pharmacist.PostAsync<ApprovalRequestDto>(route, evidence);
        asked.Details.Single(d => d.Label == "Ended").Value.ShouldContain(why);
        await MakerChecker.ApproveAsync(admin, await admin.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}"));
        (await BatchAsync(admin, store, insulin)).IsBlocked.ShouldBeFalse();

        // Stock received into the store afterwards is not held for the failed fridge.
        await ReceiveAsync(admin, store, insulin, $"NEW{suffix}");
        (await BatchesAsync(admin, store, insulin)).Single(b => b.BatchNumber == $"NEW{suffix}").IsBlocked.ShouldBeFalse();

        // Repaired and back in use, it starts clean: what its logger kept while it was out of use is kept, marked, and holds
        // nothing (the run of readings out of range it carries on was alerted already), and its next reading out of range
        // opens a new excursion.
        await Task.Delay(TimeSpan.FromSeconds(1.2), Ct);
        var meanwhile = DateTimeOffset.UtcNow;
        await Task.Delay(TimeSpan.FromSeconds(1.2), Ct);
        (await PutUnitAsync(pharmacist, store, unitId, isActive: true, reason: null)).ShouldBe(HttpStatusCode.NoContent);
        (await UploadAsync(server.Anonymous().Http, key.Key, new LoggerUploadRequest([new LoggerReadingInput(meanwhile, 26m)]))).ShouldBe((HttpStatusCode.OK, 1, 0));
        (await admin.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}")).ShouldHaveSingleItem();
        (await BatchesAsync(admin, store, insulin)).ShouldAllBe(b => !b.IsBlocked);
        OutOfUseAlerts(await QueuedAsync(suffix)).Count.ShouldBe(1);
        var next = (await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(9m, null, null))).ExcursionId;
        next.ShouldNotBeNull().ShouldNotBe(excursionId);
    }

    [Fact]
    public async Task A_unit_out_of_use_still_takes_its_loggers_readings_and_a_worse_one_from_before_holds_the_released_batch_again()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        var key = await admin.PostAsync<ColdChainLoggerKey>($"{Base}/units/{unitId}/logger-key");

        // A power cut: the logger's gateway is down, so it keeps its readings. The day nurse reads 11 °C: the insulin is held.
        var start = DateTimeOffset.UtcNow.AddHours(-3);
        var excursionId = (await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(11m, start, null)))
            .ExcursionId.ShouldNotBeNull();
        var held = await BatchAsync(admin, store, insulin);

        // The insulin is moved and the fridge taken out of use, its excursion ending; released on the excursion as recorded.
        (await PutUnitAsync(pharmacist, store, unitId, isActive: false, reason: "Power cut; insulin moved to the IP pharmacy fridge")).ShouldBe(HttpStatusCode.NoContent);
        var asked = await pharmacist.PostAsync<ApprovalRequestDto>($"{Base}/excursions/{excursionId}/batches/{held.BatchId}/usable",
            new ColdChainUsableRequest("Manufacturer stability data: 28 days below 30 C"));
        await MakerChecker.ApproveAsync(admin, await admin.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}"));
        (await BatchAsync(admin, store, insulin)).IsBlocked.ShouldBeFalse();

        // The logger reconnects, its key still good: 27 °C from inside the excursion, before the fridge went out of use, and
        // 26 °C read since. Both are taken: the first is a reading sent late, the second is kept as read while out of use.
        var sinceOutOfUse = DateTimeOffset.UtcNow.AddMinutes(1);
        var late = new LoggerUploadRequest([new LoggerReadingInput(start.AddMinutes(10), 27m), new LoggerReadingInput(sinceOutOfUse, 26m)]);
        (await UploadAsync(server.Anonymous().Http, key.Key, late)).ShouldBe((HttpStatusCode.OK, 2, 0));

        // The excursion reads worse than when the insulin was released: it is held again for a new decision, found late.
        var again = await BatchAsync(admin, store, insulin);
        (again.IsBlocked, again.ColdChainHold).ShouldBe((true, held.ColdChainHold));
        var excursion = (await admin.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}")).ShouldHaveSingleItem("the reading taken while out of use opens none");
        (excursion.Id, excursion.HighestCelsius, excursion.Batches.Single().Status).ShouldBe((excursionId, 27m, ColdChainHoldStatus.Pending));
        var alerts = await QueuedAsync(suffix);
        alerts.Where(a => a.GetProperty("title").GetString()!.StartsWith("Temperature out of range (found late)", StringComparison.Ordinal)).ShouldHaveSingleItem()
            .GetProperty("severity").GetString().ShouldBe("critical");
        OutOfUseAlerts(alerts).ShouldHaveSingleItem().GetProperty("body").GetString().ShouldNotBeNull().ShouldContain("26 °C");

        // The register keeps the reading taken while out of use, marked so, and leaves it out of the day's high.
        var register = await admin.GetAsync<ColdChainDailyRegister>($"{Base}/units/{unitId}/register?date={HospitalClock.ToLocalDate(sinceOutOfUse):yyyy-MM-dd}");
        register.Readings.Single(r => r.Celsius == 26m).WhileOutOfUse.ShouldBeTrue();
        register.HighestCelsius.ShouldNotBe(26m);
    }

    [Fact]
    public async Task A_night_reading_entered_after_the_unit_was_taken_out_of_use_holds_its_released_batch_again()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        var held = await BatchAsync(admin, store, insulin);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            // The insulin has been in the store since yesterday.
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<StockBatch>().IgnoreQueryFilters()
                .Where(b => b.Id == held.BatchId).ExecuteUpdateAsync(u => u.SetProperty(b => b.CreatedAt, DateTimeOffset.UtcNow.AddDays(-1)), Ct);
        }

        // The day nurse reads 11 °C two hours ago; the insulin is moved, the fridge taken out of use, the insulin released.
        var start = DateTimeOffset.UtcNow.AddHours(-2);
        var excursionId = (await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(11m, start, null)))
            .ExcursionId.ShouldNotBeNull();
        (await PutUnitAsync(pharmacist, store, unitId, isActive: false, reason: "Compressor failed; insulin moved to the IP pharmacy fridge")).ShouldBe(HttpStatusCode.NoContent);
        var asked = await pharmacist.PostAsync<ApprovalRequestDto>($"{Base}/excursions/{excursionId}/batches/{held.BatchId}/usable",
            new ColdChainUsableRequest("Manufacturer stability data: 28 days below 30 C"));
        await MakerChecker.ApproveAsync(admin, await admin.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}"));
        (await BatchAsync(admin, store, insulin)).IsBlocked.ShouldBeFalse();

        // At handover the night nurse enters her reading from an hour before that: 25 °C. The fridge is out of use, but the
        // reading was taken before: it is a reading sent late, an excursion nobody knew of, which holds the insulin again.
        var night = await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(25m, start.AddHours(-1), "Night reading, entered at handover"));
        (night.OutOfRange, night.WhileOutOfUse).ShouldBe((true, false));
        var missedId = night.ExcursionId.ShouldNotBeNull();
        missedId.ShouldNotBe(excursionId);
        var again = await BatchAsync(admin, store, insulin);
        again.IsBlocked.ShouldBeTrue();
        again.ColdChainHold.ShouldNotBeNull().ShouldContain("found in readings sent late");
        var missed = (await admin.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}")).Single(e => e.Id == missedId);
        (missed.EndedAt, missed.Batches.Single().Status).ShouldBe(((DateTimeOffset?)ColdChainService.ToSecond(start), ColdChainHoldStatus.Pending));
        (await QueuedAsync(suffix)).Where(a => a.GetProperty("title").GetString()!.StartsWith("Temperature out of range (found late)", StringComparison.Ordinal))
            .ShouldHaveSingleItem().GetProperty("severity").GetString().ShouldBe("critical");
        OutOfUseAlerts(await QueuedAsync(suffix)).ShouldBeEmpty("it was not taken while the fridge was out of use");
    }

    [Fact]
    public async Task What_a_unit_reads_while_out_of_use_is_kept_marked_holds_nothing_and_is_alerted_once_a_run_out_of_range()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        var key = await admin.PostAsync<ColdChainLoggerKey>($"{Base}/units/{unitId}/logger-key");

        // In range and no excursion open, taking it out of use still needs why and where its stock went.
        (await PutUnitAsync(pharmacist, store, unitId, isActive: false, reason: null)).ShouldBe(HttpStatusCode.BadRequest);
        (await PutUnitAsync(pharmacist, store, unitId, isActive: false, reason: "  defrost  ")).ShouldBe(HttpStatusCode.BadRequest);
        const string why = "Defrosting; insulin moved to the IP pharmacy fridge";
        (await PutUnitAsync(pharmacist, store, unitId, isActive: false, reason: why)).ShouldBe(HttpStatusCode.NoContent);
        var audited = (await AuditAsync(nameof(ColdStorageUnit), unitId, "inventory.cold_chain_unit_out_of_use")).ShouldHaveSingleItem();
        (audited.Severity, audited.Summary!.Contains(why, StringComparison.Ordinal)).ShouldBe((AuditSeverity.Warning, true));

        // Read by hand meanwhile: kept, marked, nothing held, no excursion; out of range, it is alerted, critical.
        var byHand = await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(25m, null, null));
        (byHand.OutOfRange, byHand.WhileOutOfUse, byHand.ExcursionId).ShouldBe((true, true, (Guid?)null));
        (await BatchAsync(admin, store, insulin)).IsBlocked.ShouldBeFalse();
        (await admin.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}")).ShouldBeEmpty();
        var alert = OutOfUseAlerts(await QueuedAsync(suffix)).ShouldHaveSingleItem();
        alert.GetProperty("severity").GetString().ShouldBe("critical");
        alert.GetProperty("body").GetString().ShouldNotBeNull().ShouldContain("If any stock is still in it, it is exposed");
        (await AuditAsync(nameof(ColdStorageUnit), unitId, "inventory.cold_chain_out_of_use_reading")).ShouldHaveSingleItem();

        // Its logger, still reporting, carries the run on: no new alert. Back in range, then out again: alerted again.
        var now = DateTimeOffset.UtcNow;
        (await UploadAsync(server.Anonymous().Http, key.Key, new LoggerUploadRequest([new LoggerReadingInput(now.AddMinutes(1), 26m), new LoggerReadingInput(now.AddMinutes(2), 27m)])))
            .ShouldBe((HttpStatusCode.OK, 2, 0));
        OutOfUseAlerts(await QueuedAsync(suffix)).Count.ShouldBe(1);
        (await UploadAsync(server.Anonymous().Http, key.Key, new LoggerUploadRequest([new LoggerReadingInput(now.AddMinutes(3), 5m), new LoggerReadingInput(now.AddMinutes(4), 12m)])))
            .ShouldBe((HttpStatusCode.OK, 2, 0));
        OutOfUseAlerts(await QueuedAsync(suffix)).Count.ShouldBe(2);
        (await admin.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}")).ShouldBeEmpty();

        // The register keeps them all, marked, and none is a check or the day's low or high.
        var register = await admin.GetAsync<ColdChainDailyRegister>($"{Base}/units/{unitId}/register?date={HospitalClock.ToLocalDate(now):yyyy-MM-dd}");
        register.Readings.ShouldAllBe(r => r.WhileOutOfUse);
        (register.LowestCelsius, register.HighestCelsius).ShouldBe(((decimal?)null, (decimal?)null));
        register.Checks.ShouldAllBe(c => c.Status != ColdChainCheckStatus.Taken);
    }

    [Fact]
    public async Task Stock_found_by_a_count_while_an_excursion_is_open_is_held_too()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        var other = await StoreAsync(admin, $"CD{suffix}", $"Destination {suffix}");
        var batch = await BatchAsync(admin, store, insulin);

        // The batch is written off empty before the fridge fails: empty, the excursion holds nothing of it.
        await WriteOffAsync(store, batch.BatchId, 10m);
        var excursionId = (await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(11m, null, null)))
            .ExcursionId.ShouldNotBeNull();
        (await admin.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}&openOnly=true")).ShouldHaveSingleItem().Batches.ShouldBeEmpty();

        // A count finds 5 pens of it, approved by someone else: they were in the store during the excursion, and are held.
        var raiser = await server.SignInAsync(HospitalServer.Users.Admin);
        var raised = await raiser.PostAsync<Created>("/api/v1/inventory/adjustments",
            new CreateAdjustmentRequest(store, AdjustmentReason.CountVariance, "Found in the fridge at the count", [new AdjustmentLineInput(batch.BatchId, 5m)]));
        await admin.PostAsync($"/api/v1/inventory/adjustments/{raised.Id}/approve");

        var found = await BatchAsync(admin, store, insulin);
        (found.OnHand, found.IsBlocked).ShouldBe((5m, true));
        found.ColdChainHold.ShouldNotBeNull().ShouldContain($"Fridge {suffix}");
        (await DispatchAcceptedAsync(admin, store, other, insulin)).ShouldBeFalse("blocked, the pens found are not issued");
        var view = (await admin.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}&openOnly=true")).ShouldHaveSingleItem();
        var hold = view.Batches.ShouldHaveSingleItem();
        (view.Id, hold.BatchId, hold.Quantity, hold.Status).ShouldBe((excursionId, batch.BatchId, 5m, ColdChainHoldStatus.Pending));
        (await AuditAsync(batch.BatchId, "stock_batch.cold_chain_blocked")).ShouldHaveSingleItem().Summary.ShouldNotBeNull().ShouldContain("added by an adjustment");
    }

    [Fact]
    public async Task A_cold_chain_item_the_store_had_none_of_received_while_the_excursion_waits_for_a_lock_is_held_too()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        var vaccine = await InsulinAsync(admin, $"{suffix}V"); // cold chain, and none of it in the store yet
        var insulinBatch = await BatchAsync(admin, store, insulin);

        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var facilityId = await db.Set<StockBatch>().IgnoreQueryFilters().Where(b => b.Id == insulinBatch.BatchId).Select(b => b.FacilityId).SingleAsync(Ct);
            Task<TemperatureReadingRecorded> warm;
            await using (var receipt = await db.Database.BeginTransactionAsync(Ct))
            {
                // A goods receipt being posted holds the locks of both its items: the insulin the store has, and the vaccine.
                await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({StockService.LockKey(store, insulin)})", Ct);
                await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({StockService.LockKey(store, vaccine)})", Ct);
                var today = DateOnly.FromDateTime(DateTime.UtcNow);
                var arrived = new StockBatch
                {
                    FacilityId = facilityId,
                    StoreId = store,
                    ItemId = vaccine,
                    BatchNumber = $"VAC{suffix}",
                    ExpiryDate = today.AddYears(1),
                    Mrp = 600m,
                    GstRate = 5m,
                    ReceivedOn = today,
                };
                arrived.Receive(10m, 400m).IsSuccess.ShouldBeTrue();
                db.Add(arrived);
                await db.SaveChangesAsync(Ct);

                // The fridge reads 11 °C as it is posted: the excursion finds only the insulin, and waits for its lock.
                warm = nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(11m, null, null));
                (await Task.WhenAny(warm, Task.Delay(TimeSpan.FromSeconds(2), Ct))).ShouldNotBe(warm, "It waits for the receipt holding the insulin's lock.");
                await receipt.CommitAsync(Ct);
            }

            (await warm).ExcursionId.ShouldNotBeNull();
        }

        // Once it has the lock it looks again, finds the vaccine the receipt brought, and holds it with the insulin.
        var vaccineBatch = await BatchAsync(admin, store, vaccine);
        vaccineBatch.IsBlocked.ShouldBeTrue("received as the excursion began, it went into the failing cold chain");
        vaccineBatch.ColdChainHold.ShouldNotBeNull().ShouldContain($"Fridge {suffix}");
        (await BatchAsync(admin, store, insulin)).IsBlocked.ShouldBeTrue();
        (await admin.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}&openOnly=true")).ShouldHaveSingleItem().Batches.Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_units_readings_and_its_going_out_of_use_wait_for_one_another()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var suffix = Letters(6);
        var (store, unitId, _) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        var key = await admin.PostAsync<ColdChainLoggerKey>($"{Base}/units/{unitId}/logger-key");
        var unitLock = ColdChainService.UnitLockKey(unitId);

        // While a reading of the unit is being recorded (it holds the unit's lock), a reading by hand, a logger's upload and
        // the unit taken out of use each wait for it, then go through: none reads the excursion as it was before the other.
        await WaitsForLockAsync(unitLock, () => nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(5m, null, null)));
        var upload = new LoggerUploadRequest([new LoggerReadingInput(DateTimeOffset.UtcNow.AddMinutes(-1), 4.5m)]);
        await WaitsForLockAsync(unitLock, async () => (await UploadAsync(server.Anonymous().Http, key.Key, upload)).ShouldBe((HttpStatusCode.OK, 1, 0)));
        await WaitsForLockAsync(unitLock, async () => (await PutUnitAsync(pharmacist, store, unitId, isActive: false, reason: "Defrosting; stock moved to the IP fridge")).ShouldBe(HttpStatusCode.NoContent));
        (await admin.GetAsync<List<ColdStorageUnitDto>>($"{Base}/units?storeId={store}")).ShouldHaveSingleItem().IsActive.ShouldBeFalse();
    }

    [Fact]
    public async Task A_held_batch_written_off_before_it_is_discarded_takes_the_same_lot_again_unheld()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        var excursionId = await EndedExcursionAsync(unitId, DateTimeOffset.UtcNow.AddHours(-2));
        var held = await BatchAsync(admin, store, insulin);

        // The pens are found broken and written off by an ordinary adjustment while the batch waits for its decision.
        await WriteOffAsync(store, held.BatchId, 10m);
        (await BatchAsync(admin, store, insulin)).OnHand.ShouldBe(0m);

        // Then it is discarded: nothing is left to write off, and the discard is spent at once.
        (await pharmacist.PostAsync<ColdChainDiscarded>($"{Base}/excursions/{excursionId}/batches/{held.BatchId}/discard", new ColdChainDiscardRequest(null)))
            .AdjustmentId.ShouldBeNull();
        (await BatchAsync(admin, store, insulin)).IsBlocked.ShouldBeFalse();

        // The same lot arrives fresh into the same batch: it was never exposed, and a quality hold put on it is released as any.
        await ReceiveAsync(admin, store, insulin, $"INS{suffix}");
        var fresh = await BatchAsync(admin, store, insulin);
        (fresh.BatchId, fresh.OnHand, fresh.IsBlocked).ShouldBe((held.BatchId, 10m, false));
        await admin.PostAsync($"/api/v1/inventory/stock/batches/{held.BatchId}/block", new BlockBatchRequest("Quality hold: label check"));
        (await StatusAsync(admin, $"/api/v1/inventory/stock/batches/{held.BatchId}/unblock", new UnblockBatchRequest(null))).ShouldBe(HttpStatusCode.NoContent);
        (await BatchAsync(admin, store, insulin)).IsBlocked.ShouldBeFalse();
    }

    [Fact]
    public async Task Stock_received_while_the_excursion_is_open_into_a_batch_whose_discarded_stock_is_still_on_it_waits_with_it_until_written_off()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        var excursionId = (await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(11m, null, null)))
            .ExcursionId.ShouldNotBeNull();
        var held = await BatchAsync(admin, store, insulin);
        var discarded = await pharmacist.PostAsync<ColdChainDiscarded>($"{Base}/excursions/{excursionId}/batches/{held.BatchId}/discard", new ColdChainDiscardRequest("Above 25 C"));

        // The same lot arrives while the fridge is still out of range and the discard's write-off still waits: the batch stays
        // blocked under the discard with what came in, not reopened (a decision of usable would release the discarded pens too).
        await ReceiveAsync(admin, store, insulin, $"INS{suffix}");
        var batch = await BatchAsync(admin, store, insulin);
        (batch.BatchId, batch.OnHand, batch.IsBlocked).ShouldBe((held.BatchId, 20m, true));
        var hold = (await admin.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}")).ShouldHaveSingleItem().Batches.ShouldHaveSingleItem();
        (hold.Status, hold.AdjustmentId).ShouldBe((ColdChainHoldStatus.Discarded, discarded.AdjustmentId));
        (await AuditAsync(held.BatchId, "stock_batch.cold_chain_blocked")).Count(e => e.Summary?.Contains("decided discard", StringComparison.Ordinal) == true).ShouldBe(1);

        // The write-off approved takes the pens discarded; the pens received wait with the discard, never released.
        await admin.PostAsync($"/api/v1/inventory/adjustments/{discarded.AdjustmentId}/approve");
        (await BatchAsync(admin, store, insulin)).OnHand.ShouldBe(10m);
        (await UnblockCodeAsync(admin, held.BatchId)).ShouldBe("stock.cold_chain_discarded");

        // Written off in turn, the batch is empty, the discard spent, and the batch is no longer held.
        await WriteOffAsync(store, held.BatchId, 10m);
        (await StatusAsync(admin, $"/api/v1/inventory/stock/batches/{held.BatchId}/unblock", new UnblockBatchRequest(null))).ShouldBe(HttpStatusCode.NoContent);
        var empty = await BatchAsync(admin, store, insulin);
        (empty.OnHand, empty.IsBlocked).ShouldBe((0m, false));
    }

    [Fact]
    public async Task An_upload_that_shows_an_excursion_worse_with_each_reading_alerts_it_once()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var suffix = Letters(6);
        var (store, unitId, insulin) = await FridgeWithInsulinAsync(admin, pharmacist, suffix);
        var key = await admin.PostAsync<ColdChainLoggerKey>($"{Base}/units/{unitId}/logger-key");
        var start = DateTimeOffset.UtcNow.AddHours(-3);
        var excursionId = await EndedExcursionAsync(unitId, start);
        var held = await BatchAsync(admin, store, insulin);
        await pharmacist.PostAsync<ApprovalRequestDto>($"{Base}/excursions/{excursionId}/batches/{held.BatchId}/usable",
            new ColdChainUsableRequest("Manufacturer stability data: 28 days below 30 C"));

        // The logger sends what it kept, each reading worse than the one before, all inside the excursion.
        var late = new LoggerUploadRequest([
            new LoggerReadingInput(start.AddMinutes(5), 15m), new LoggerReadingInput(start.AddMinutes(10), 21m), new LoggerReadingInput(start.AddMinutes(20), 27m)]);
        (await UploadAsync(server.Anonymous().Http, key.Key, late)).ShouldBe((HttpStatusCode.OK, 3, 0));

        // One critical alert, with the extreme the whole upload shows and the release that will be refused: not one a reading.
        var alert = (await QueuedAsync(suffix))
            .Where(a => a.GetProperty("title").GetString()!.StartsWith("Temperature out of range (found late)", StringComparison.Ordinal)).ShouldHaveSingleItem();
        var body = alert.GetProperty("body").GetString().ShouldNotBeNull();
        body.ShouldContain("it was up to 27 °C");
        body.ShouldContain("1 release(s) waiting for approval will be refused");
        (await admin.GetAsync<List<ColdChainExcursionDto>>($"{Base}/excursions?storeId={store}&openOnly=true")).ShouldHaveSingleItem()
            .HighestCelsius.ShouldBe(27m);
    }

    /// <summary>The audit entries of one action about a batch.</summary>
    private Task<List<AuditEvent>> AuditAsync(Guid batchId, string action) => AuditAsync(nameof(StockBatch), batchId, action);

    /// <summary>The audit entries of one action about a record.</summary>
    private async Task<List<AuditEvent>> AuditAsync(string entityType, Guid id, string action)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var key = id.ToString();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(e => e.EntityType == entityType && e.EntityId == key && e.Action == action)
            .ToListAsync(Ct);
    }

    /// <summary>
    /// Starts <paramref name="request"/> while another transaction holds the (store, item) lock a stock movement of that item
    /// there holds (<see cref="StockService.LockAsync"/>), and shows it waits for it: not done two seconds on, done once the
    /// movement commits.
    /// </summary>
    private Task WaitsForStockLockAsync(Guid storeId, Guid itemId, Func<Task> request) =>
        WaitsForLockAsync(StockService.LockKey(storeId, itemId), request);

    /// <summary>
    /// Starts <paramref name="request"/> while another transaction holds the advisory lock <paramref name="key"/>, and shows it
    /// waits for it: not done two seconds on, done once that transaction commits.
    /// </summary>
    private async Task WaitsForLockAsync(long key, Func<Task> request)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        Task started;
        await using (var holder = await db.Database.BeginTransactionAsync(Ct))
        {
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({key})", Ct);
            started = request();
            (await Task.WhenAny(started, Task.Delay(TimeSpan.FromSeconds(2), Ct))).ShouldNotBe(started, "It waits for the transaction holding the lock.");
            await holder.CommitAsync(Ct);
        }

        await started;
    }

    /// <summary>Puts a unit in use, or takes it out of use with a reason, as the unit dialog does: the unit as it is, with its version.</summary>
    private static async Task<HttpStatusCode> PutUnitAsync(ApiClient api, Guid storeId, Guid unitId, bool isActive, string? reason)
    {
        var unit = (await api.GetAsync<List<ColdStorageUnitDto>>($"{Base}/units?storeId={storeId}")).Single(u => u.Id == unitId);
        using var response = await api.SendRawAsync(HttpMethod.Put, $"{Base}/units/{unitId}",
            new SaveColdStorageUnitRequest(unit.StoreId, unit.Code, unit.Name, unit.Kind, unit.MinCelsius, unit.MaxCelsius, isActive, unit.Version, reason));
        if (!response.IsSuccessStatusCode)
        {
            TestContext.Current.TestOutputHelper?.WriteLine($"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        }

        return response.StatusCode;
    }

    /// <summary>Writes off <paramref name="quantity"/> of a batch by an ordinary adjustment: raised by one administrator, approved by another.</summary>
    private async Task WriteOffAsync(Guid storeId, Guid batchId, decimal quantity)
    {
        var raiser = await server.SignInAsync(HospitalServer.Users.Admin);
        var approver = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var raised = await raiser.PostAsync<Created>("/api/v1/inventory/adjustments",
            new CreateAdjustmentRequest(storeId, AdjustmentReason.Damage, "Pens broken in the fridge", [new AdjustmentLineInput(batchId, -quantity)]));
        await approver.PostAsync($"/api/v1/inventory/adjustments/{raised.Id}/approve");
    }

    private async Task<(Guid Store, Guid Unit, Guid Item)> FridgeWithInsulinAsync(ApiClient admin, ApiClient pharmacist, string suffix)
    {
        var store = await StoreAsync(admin, $"CC{suffix}", $"Ward pharmacy {suffix}");
        var insulin = await InsulinAsync(admin, suffix);
        await ReceiveAsync(admin, store, insulin, $"INS{suffix}");
        return (store, await CreateUnitAsync(pharmacist, store, $"F{suffix}", $"Fridge {suffix}"), insulin);
    }

    private static async Task<Guid> StoreAsync(ApiClient admin, string code, string name) =>
        (await admin.PostAsync<JsonElement>("/api/v1/inventory/stores", new SaveStoreRequest(code, name, StoreType.Pharmacy, null, null, null, true, null))).GetProperty("id").GetGuid();

    private static async Task<BatchStock> BatchAsync(ApiClient api, Guid storeId, Guid itemId) => (await BatchesAsync(api, storeId, itemId)).ShouldHaveSingleItem();

    private static Task<List<BatchStock>> BatchesAsync(ApiClient api, Guid storeId, Guid itemId) =>
        api.GetAsync<List<BatchStock>>($"/api/v1/inventory/stock/batches?storeId={storeId}&itemId={itemId}&includeEmpty=true");

    /// <summary>An excursion by hand: 11 °C at <paramref name="start"/>, back to 5 °C half an hour later.</summary>
    private async Task<Guid> EndedExcursionAsync(Guid unitId, DateTimeOffset start)
    {
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var warm = await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(11m, start, null));
        await nurse.PostAsync<TemperatureReadingRecorded>($"{Base}/units/{unitId}/readings", new RecordTemperatureRequest(5m, start.AddMinutes(30), null));
        return warm.ExcursionId.ShouldNotBeNull();
    }

    /// <summary>The code of the refusal of a batch's release by the quality-hold route.</summary>
    private static async Task<string> UnblockCodeAsync(ApiClient api, Guid batchId)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, $"/api/v1/inventory/stock/batches/{batchId}/unblock", new UnblockBatchRequest(null));
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
        return problem.GetProperty("code").GetString().ShouldNotBeNull();
    }

    private static async Task<HttpStatusCode> StatusAsync(ApiClient api, string path, object body)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        return response.StatusCode;
    }

    /// <summary>The write-off lines raised for a batch, whatever their state.</summary>
    private async Task<int> WriteOffLinesAsync(Guid batchId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<StockAdjustmentLine>().CountAsync(l => l.BatchId == batchId, Ct);
    }

    /// <summary>A new facility of the group, out of service so it shows in no picker.</summary>
    private static async Task<Guid> AnnexeAsync(ApiClient admin) =>
        (await admin.PostAsync<Created>("/api/v1/masters/facilities", new SaveFacilityRequest(
            Letters(6).ToUpperInvariant(), "Nana Hospitals Annexe " + Letters(4), null, new Address { City = "Chennai", PinCode = "600002" },
            null, null, null, null, null, null, null, null, null, null, IsActive: false, null))).Id;

    private sealed record Created(Guid Id);

    private static async Task<bool> DispatchAcceptedAsync(ApiClient api, Guid from, Guid to, Guid itemId)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, "/api/v1/inventory/transfers", new DispatchTransferRequest(from, to, null, [new TransferLineInput(itemId, 1m, null)]));
        return response.IsSuccessStatusCode;
    }

    [Fact]
    public async Task A_logger_sends_readings_with_its_own_key_resends_are_skipped_and_a_wrong_key_is_refused()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var suffix = Letters(6);
        var store = (await admin.GetAsync<List<StoreDto>>("/api/v1/inventory/stores")).Single(s => s.Code == "IPPH").Id;
        var unitId = await CreateUnitAsync(admin, store, $"L{suffix}", $"Vaccine fridge {suffix}");
        var key = await admin.PostAsync<ColdChainLoggerKey>($"{Base}/units/{unitId}/logger-key");
        (key.Path, key.Header).ShouldBe(($"{Base}/logger/readings", "X-Device-Key"));

        var now = DateTimeOffset.UtcNow;
        var batch = new LoggerUploadRequest([new LoggerReadingInput(now.AddMinutes(-10), 4.5m), new LoggerReadingInput(now.AddMinutes(-5), 4.7m)]);
        var anonymous = server.Anonymous().Http;
        (await UploadAsync(anonymous, key.Key, batch)).ShouldBe((HttpStatusCode.OK, 2, 0));
        (await UploadAsync(anonymous, key.Key, batch)).ShouldBe((HttpStatusCode.OK, 0, 2), "a resent batch adds nothing");
        (await UploadAsync(anonymous, key.Key + "x", batch)).Status.ShouldBe(HttpStatusCode.Unauthorized);

        var unit = (await admin.GetAsync<List<ColdStorageUnitDto>>($"{Base}/units?storeId={store}")).Single(u => u.Id == unitId);
        (unit.HasLogger, unit.LastCelsius).ShouldBe((true, (decimal?)4.7m));

        // A new key stops the old one.
        await admin.PostAsync<ColdChainLoggerKey>($"{Base}/units/{unitId}/logger-key");
        (await UploadAsync(anonymous, key.Key, batch)).Status.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_twice_daily_check_not_taken_is_alerted_once()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var suffix = Letters(6);
        var store = (await admin.GetAsync<List<StoreDto>>("/api/v1/inventory/stores")).Single(s => s.Code == "OPPH").Id;
        var unitId = await CreateUnitAsync(admin, store, $"M{suffix}", $"Freezer {suffix}", ColdUnitKind.Freezer);

        // The unit was set up two days ago and nobody has read it since.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<ColdStorageUnit>().IgnoreQueryFilters()
                .Where(u => u.Id == unitId).ExecuteUpdateAsync(s => s.SetProperty(u => u.CreatedAt, DateTimeOffset.UtcNow.AddDays(-2)), Ct);
        }

        await WatchAsync();
        var missed = (await MissedAsync(suffix)).ShouldHaveSingleItem("one alert, listing every check missed");
        missed.GetProperty("body").GetString().ShouldNotBeNull().ShouldContain("temperature check was not recorded");

        await WatchAsync();
        (await MissedAsync(suffix)).Count.ShouldBe(1, "a check is alerted once");
    }

    [Fact]
    public async Task A_unit_back_in_use_is_not_alerted_for_the_checks_it_missed_while_out_of_use()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var suffix = Letters(6);
        var store = (await admin.GetAsync<List<StoreDto>>("/api/v1/inventory/stores")).Single(s => s.Code == "OPPH").Id;
        var unitId = await CreateUnitAsync(admin, store, $"O{suffix}", $"Spare fridge {suffix}");

        // Set up two days ago and taken out of use then, empty, it is put back in use now: nobody read it meanwhile.
        (await PutUnitAsync(admin, store, unitId, isActive: false, reason: "Spare fridge, empty, kept switched off")).ShouldBe(HttpStatusCode.NoContent);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var twoDaysAgo = DateTimeOffset.UtcNow.AddDays(-2);
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<ColdStorageUnit>().IgnoreQueryFilters()
                .Where(u => u.Id == unitId)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.CreatedAt, twoDaysAgo).SetProperty(u => u.OutOfUseFrom, (DateTimeOffset?)twoDaysAgo), Ct);
        }

        (await PutUnitAsync(admin, store, unitId, isActive: true, reason: null)).ShouldBe(HttpStatusCode.NoContent);
        await WatchAsync();
        (await MissedAsync(suffix)).ShouldBeEmpty("every check of those two days fell while it was out of use: back in use, it starts clean");
    }

    // ------------------------------------------------------------------ helpers

    private static async Task<Guid> CreateUnitAsync(ApiClient api, Guid store, string code, string name, ColdUnitKind kind = ColdUnitKind.Refrigerator)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, $"{Base}/units", new SaveColdStorageUnitRequest(store, code, name, kind, null, null, true));
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return await response.Content.ReadFromJsonAsync<Guid>(Ct);
    }

    private static async Task<(HttpStatusCode Status, int Accepted, int Duplicates)> UploadAsync(HttpClient http, string key, LoggerUploadRequest body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Base}/logger/readings") { Content = JsonContent.Create(body) };
        request.Headers.Add("X-Device-Key", key);
        using var response = await http.SendAsync(request, Ct);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            TestContext.Current.TestOutputHelper?.WriteLine($"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
            return (response.StatusCode, 0, 0);
        }

        var result = await response.Content.ReadFromJsonAsync<LoggerUploadResult>(Ct);
        return (response.StatusCode, result!.Accepted, result.Duplicates);
    }

    private async Task WatchAsync()
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ColdChainService>().AlertMissedAsync(Ct);
    }

    /// <summary>The cold-chain alerts queued for delivery (the test server delivers nothing) about the test's own unit.</summary>
    private async Task<List<JsonElement>> QueuedAsync(string suffix)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var queued = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<OutboxMessage>().AsNoTracking()
            .Where(m => m.Type == ColdChainService.AlertType)
            .OrderBy(m => m.CreatedAt)
            .ToListAsync(Ct);
        return queued.Select(m => JsonDocument.Parse(m.Payload).RootElement.Clone())
            .Where(a => a.GetProperty("title").GetString()!.Contains(suffix, StringComparison.Ordinal))
            .ToList();
    }

    private async Task<List<JsonElement>> AlertsAsync(Guid inCharge, string suffix) =>
        (await QueuedAsync(suffix)).Where(a => a.GetProperty("inChargeUserId").ValueKind == JsonValueKind.String
                                               && a.GetProperty("inChargeUserId").GetGuid() == inCharge
                                               && a.GetProperty("title").GetString()!.StartsWith("Temperature out of range", StringComparison.Ordinal)).ToList();

    private async Task<List<JsonElement>> MissedAsync(string suffix) =>
        (await QueuedAsync(suffix)).Where(a => a.GetProperty("title").GetString()!.StartsWith("Temperature not recorded", StringComparison.Ordinal)).ToList();

    /// <summary>The alerts of readings out of range taken while a unit was out of use, among those queued.</summary>
    private static List<JsonElement> OutOfUseAlerts(IEnumerable<JsonElement> queued) =>
        queued.Where(a => a.GetProperty("title").GetString()!.StartsWith("Temperature out of range while out of use", StringComparison.Ordinal)).ToList();

    private static async Task<Guid> InsulinAsync(ApiClient storeKeeper, string suffix) =>
        (await storeKeeper.PostAsync<JsonElement>("/api/v1/inventory/items", new SaveItemRequest(
            Code: $"IT-{Letters(10)}", Name: $"Insulin glargine 100 IU/ml pen {suffix}", GenericName: "Insulin glargine", BrandName: null, Type: ItemType.Drug,
            CategoryId: null, Strength: "100 IU/ml", DosageForm: "Injection", PackSize: "1 pen", BaseUnit: "PEN", PurchaseUnit: "PEN", PurchaseUnitFactor: 1,
            HsnCode: "300431", GstRate: 5m, Schedule: DrugSchedule.H, IsControlled: false, IsColdChain: true, VedClass: VedClass.Vital,
            ReorderLevel: 0, ReorderQuantity: 0, MinimumStock: 0, MaximumStock: 0, Manufacturer: "Test Pharma", Barcode: null, IsActive: true, Version: null)))
        .GetProperty("id").GetGuid();

    private async Task ReceiveAsync(ApiClient storeKeeper, Guid storeId, Guid itemId, string batch)
    {
        var vendor = (await storeKeeper.GetAsync<PagedResult<VendorListItem>>("/api/v1/purchase/vendors?pageSize=100")).Items.Single(v => v.Code == "VEN-SBPD");
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        await GoodsReceipts.IntoStockAsync(server, storeKeeper, new CreateGoodsReceiptRequest(
            vendor.Id, storeId, null, $"INV-{Letters(10)}", today, today, null,
            [new GoodsReceiptLineInput(itemId, null, batch, null, today.AddYears(1), 10m, 0m, 400m, 600m, 0m, null, AcceptShortExpiry: false)],
            SendForApproval: true));
    }

    private static async Task<Guid> UserIdAsync(ApiClient user) => (await user.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("id").GetGuid();

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('A' + Random.Shared.Next(26))));
}
