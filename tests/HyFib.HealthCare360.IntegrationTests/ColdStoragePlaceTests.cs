using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.ColdChain;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// In which refrigerator, and on which rack, a store keeps each cold-chain medicine: every one in stock is listed, with a
/// place or without, the pharmacist sets and changes it, and a nurse who records the temperature reads it.
/// </summary>
public sealed class ColdStoragePlaceTests(HospitalServer server)
{
    private const string Base = "/api/v1/inventory/cold-chain";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_cold_chain_medicine_in_stock_is_listed_and_given_its_refrigerator_and_rack()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var store = await SupplyStock.NewStoreAsync(admin, "Cold pharmacy");
        var other = await SupplyStock.NewStoreAsync(admin, "Other pharmacy");
        var vendor = await SupplyStock.VendorAsync(admin, "VEN-SBPD");
        var insulin = await SupplyStock.NewMedicineAsync(admin, "Insulin", coldChain: true);
        var tablet = await SupplyStock.NewMedicineAsync(admin, "Tablet");
        await SupplyStock.ReceiveAsync(server, admin, store, insulin, vendor, $"IN{SupplyStock.Letters(6)}", 10m);
        await SupplyStock.ReceiveAsync(server, admin, store, tablet, vendor, $"TB{SupplyStock.Letters(6)}", 10m);

        // Listed once the store has a refrigerator, with no place yet; a medicine kept at room temperature is not.
        (await PlacesAsync(pharmacist, store)).ShouldBeEmpty();
        var fridge = await UnitAsync(pharmacist, store);
        var elsewhere = await UnitAsync(pharmacist, other);
        var listed = (await PlacesAsync(nurse, store)).ShouldHaveSingleItem();
        (listed.ItemId, listed.OnHand, listed.UnitId, listed.Rack, listed.Version).ShouldBe((insulin, 10m, (Guid?)null, (string?)null, (uint?)null));

        // The pharmacist sets it, then moves it to another rack; whoever saves over a change made meanwhile is refused.
        var path = $"{Base}/places/{store}/{insulin}";
        (await PutAsync(pharmacist, path, new SaveColdStoragePlaceRequest(fridge, " Rack 2 ", null))).Status.ShouldBe(HttpStatusCode.Created);
        var placed = (await PlacesAsync(nurse, store)).ShouldHaveSingleItem();
        (placed.UnitId, placed.UnitInUse, placed.Rack).ShouldBe(((Guid?)fridge, true, "Rack 2"));
        (await PutAsync(pharmacist, path, new SaveColdStoragePlaceRequest(fridge, "Racks 2 and 3", placed.Version))).Status.ShouldBe(HttpStatusCode.NoContent);
        (await PutAsync(admin, path, new SaveColdStoragePlaceRequest(fridge, "Rack 1", placed.Version))).Status.ShouldBe(HttpStatusCode.Conflict);
        (await PlacesAsync(nurse, store)).ShouldHaveSingleItem().Rack.ShouldBe("Racks 2 and 3");

        // Not in another store's refrigerator, not a medicine kept at room temperature, not with no rack, and not by a nurse.
        (await PutAsync(pharmacist, $"{Base}/places/{store}/{insulin}", new SaveColdStoragePlaceRequest(elsewhere, "Rack 1", placed.Version))).Status.ShouldBe(HttpStatusCode.BadRequest);
        (await PutAsync(pharmacist, $"{Base}/places/{store}/{tablet}", new SaveColdStoragePlaceRequest(fridge, "Rack 1", null)))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "cold_chain.not_cold_chain"));
        (await PutAsync(pharmacist, path, new SaveColdStoragePlaceRequest(fridge, "", placed.Version))).Status.ShouldBe(HttpStatusCode.BadRequest);
        (await PutAsync(nurse, path, new SaveColdStoragePlaceRequest(fridge, "Rack 1", placed.Version))).Status.ShouldBe(HttpStatusCode.Forbidden);
    }

    private static Task<List<ColdStoragePlaceDto>> PlacesAsync(ApiClient api, Guid store) => api.GetAsync<List<ColdStoragePlaceDto>>($"{Base}/places?storeId={store}");

    private static async Task<Guid> UnitAsync(ApiClient pharmacist, Guid store) =>
        await pharmacist.PostAsync<Guid>($"{Base}/units",
            new SaveColdStorageUnitRequest(store, $"F{SupplyStock.Letters(7)}", $"Fridge {SupplyStock.Letters(4)}", ColdUnitKind.Refrigerator, null, null, IsActive: true));

    private static async Task<(HttpStatusCode Status, string? Code)> PutAsync(ApiClient api, string path, SaveColdStoragePlaceRequest request)
    {
        using var response = await api.SendRawAsync(HttpMethod.Put, path, request);
        var text = await response.Content.ReadAsStringAsync(Ct);
        if (text.Length == 0)
        {
            return (response.StatusCode, null);
        }

        using var body = JsonDocument.Parse(text);
        return (response.StatusCode, body.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null);
    }
}
