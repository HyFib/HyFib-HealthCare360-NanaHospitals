using System.Net;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Charges;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Canteen;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Dietary;
using HyFib.HealthCare360.Modules.SupportServices.Features.Canteen;
using HyFib.HealthCare360.Modules.SupportServices.Features.Dietary;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Food ordered from a bed's QR code (CAN-05), over the real API. The administrator makes a code for each bed; whoever holds
/// the bed's card orders from the canteen's menu on the portal, and the canteen takes the order to the bed. Delivering it
/// charges each line to the patient's in-patient account at its menu price, GST included, under the room-order service of
/// its GST rate; nothing is charged before. An empty bed takes no orders, a patient kept from food cannot be ordered for
/// (the attendant can still order), the orderer can cancel until the kitchen takes the order on, and the end of the stay
/// cancels what is still open. A renewed or retired code opens nothing.
/// </summary>
public sealed class RoomFoodOrderTests(HospitalServer server)
{
    private const string Codes = "/api/v1/canteen/room-qr";
    private const string Orders = "/api/v1/canteen/room-orders";
    private const string Room = "/api/v1/public/room-orders";
    private const string PortalBase = "https://portal.nanahospitals.test";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Food_ordered_from_the_beds_code_is_charged_to_the_stay_when_it_is_delivered()
    {
        await using var portal = await PortalAddressAsync();
        var canteen = await server.SignInAsync(HospitalServer.Users.CanteenManager);
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        await using var stay = await BillingStay.AdmitAsync(server);
        var token = await TokenForAsync(await BedOfAsync(stay.AdmissionId));
        var idli = await MenuItemAsync(canteen, "Idli", MenuCategory.Breakfast, 40m, 5m, stock: null);
        var water = await MenuItemAsync(canteen, "Packaged water", MenuCategory.Packaged, 20m, 18m, stock: 10);

        // The patient's son scans the card at the bed: the menu is open, and the order waits for the kitchen, uncharged.
        var room = server.AnonymousOnPortal();
        var menu = await room.GetAsync<PublicRoomMenuDto>($"{Room}/{token}");
        menu.Closed.ShouldBeNull();
        menu.Items.Select(i => i.Id).ShouldContain(idli.Id);
        menu.Items.Single(i => i.Id == water.Id).SoldOut.ShouldBeFalse();
        var placed = await room.PostAsync<PublicRoomOrderDto>($"{Room}/{token}/orders", new PlaceRoomOrderRequest(
            RoomOrderFor.Patient, [new RoomOrderLineRequest(idli.Id, 2), new RoomOrderLineRequest(water.Id, 1)], "Less chilli, please"));
        (placed.Status, placed.Amount, placed.CanCancel).ShouldBe((RoomOrderStatus.Placed, 100m, true));
        (await RoomChargesAsync(billing, stay.AdmissionId)).ShouldBeEmpty("nothing is charged until the food reaches the bed");

        // The canteen takes it on, sends it and hands it over at the bed.
        var order = (await canteen.GetAsync<List<RoomOrderDto>>($"{Orders}?view=Open")).Single(o => o.Id == placed.Id);
        order.AdmissionId.ShouldBe(stay.AdmissionId);
        order = await canteen.PostAsync<RoomOrderDto>($"{Orders}/{order.Id}/accept", new RoomOrderStepRequest(order.Version));
        order = await canteen.PostAsync<RoomOrderDto>($"{Orders}/{order.Id}/dispatch", new RoomOrderStepRequest(order.Version));
        order = await canteen.PostAsync<RoomOrderDto>($"{Orders}/{order.Id}/deliver", new RoomOrderStepRequest(order.Version));
        order.Status.ShouldBe(RoomOrderStatus.Delivered);
        order.ChargedAmount.ShouldBe(100m);

        // Each line is on the stay's account at its menu price, GST included, under the service of its GST rate.
        var charges = await RoomChargesAsync(billing, stay.AdmissionId);
        charges.Count.ShouldBe(2);
        var idliCharge = charges.Single(c => c.ServiceCode == RoomOrderRules.ServiceCode(5m));
        (idliCharge.Quantity, idliCharge.NetAmount, idliCharge.Status).ShouldBe((1m, 80m, ChargeStatus.Unbilled));
        idliCharge.Description.ShouldBe($"{idli.Name} × 2 (room order {order.OrderNumber})");
        idliCharge.SourceReference.ShouldBe(RoomOrderRules.ChargeReference(order.Id, order.Lines.Single(l => l.MenuItemId == idli.Id).Id));
        charges.Single(c => c.ServiceCode == RoomOrderRules.ServiceCode(18m)).NetAmount.ShouldBe(20m);
        var account = await stay.AccountAsync(billing);
        var running = await billing.GetAsync<RunningBill>($"/api/v1/billing/ip-accounts/{account.Id}/running-bill");
        foreach (var charge in charges)
        {
            running.Lines.ShouldContain(l => l.ChargeId == charge.Id, "the food is on the running in-patient bill");
        }

        // The water left the canteen's stock, and the room sees the order delivered.
        (await canteen.GetAsync<List<MenuItemDto>>("/api/v1/canteen/menu")).Single(m => m.Id == water.Id).StockOnHand.ShouldBe(9);
        var seen = await room.GetAsync<PublicRoomOrderDto>($"{Room}/{token}/orders/{placed.Id}");
        (seen.Status, seen.CanCancel).ShouldBe((RoomOrderStatus.Delivered, false));
        seen.ChargedAmount.ShouldBe(100m);

        // Placed before midnight and delivered after it: the order is among the day's delivered ones, not the day's before.
        var today = DateOnly.FromDateTime(order.DeliveredAt.ShouldNotBeNull().ToOffset(TimeSpan.FromHours(5.5)).DateTime);
        var before = today.AddDays(-1);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Database.ExecuteSqlAsync(
                $"UPDATE supportservices.room_orders SET placed_at = placed_at - interval '1 day', business_date = {before} WHERE id = {order.Id}", Ct);
        }

        order = (await canteen.GetAsync<List<RoomOrderDto>>($"{Orders}?view=Delivered&date={today:yyyy-MM-dd}")).Single(o => o.Id == placed.Id);
        order.BusinessDate.ShouldBe(before);
        (await canteen.GetAsync<List<RoomOrderDto>>($"{Orders}?view=Delivered&date={before:yyyy-MM-dd}")).ShouldNotContain(o => o.Id == placed.Id);

        // Delivering it again is refused, and charges nothing more.
        using (var again = await canteen.SendRawAsync(HttpMethod.Post, $"{Orders}/{order.Id}/deliver", new RoomOrderStepRequest(order.Version)))
        {
            again.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        }

        (await RoomChargesAsync(billing, stay.AdmissionId)).Count.ShouldBe(2);
    }

    [Fact]
    public async Task An_empty_bed_takes_no_orders_a_patient_kept_from_food_cannot_be_ordered_for_and_the_end_of_the_stay_cancels_open_orders()
    {
        await using var portal = await PortalAddressAsync();
        var canteen = await server.SignInAsync(HospitalServer.Users.CanteenManager);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var tea = await MenuItemAsync(canteen, "Masala tea", MenuCategory.Beverages, 15m, 5m, stock: null);
        var room = server.AnonymousOnPortal();

        // A bed nobody is admitted in: its menu says so, and an order from it is refused, in the language the phone asks for.
        var emptyBed = await TestBeds.AddAsync(server, "GWM");
        var emptyToken = await TokenForAsync(emptyBed.BedId);
        (await room.GetAsync<PublicRoomMenuDto>($"{Room}/{emptyToken}")).Closed.ShouldBe(RoomMenuClosed.NoPatient);
        room.Http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("hi-IN");
        using (var refused = await room.SendRawAsync(HttpMethod.Post, $"{Room}/{emptyToken}/orders", Tea(tea, RoomOrderFor.Attendant)))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            refused.Content.Headers.ContentLanguage.ShouldBe(["hi"]);
            var problem = await PatientLanguageTests.ProblemOf(refused);
            problem.GetProperty("code").GetString().ShouldBe("roomorder.no_patient");
            problem.GetProperty("detail").GetString().ShouldNotBeNull().Any(c => c is >= '\u0900' and <= '\u097F').ShouldBeTrue("the refusal is in Hindi");
        }

        room.Http.DefaultRequestHeaders.AcceptLanguage.Clear();

        // The doctor puts the patient nil by mouth: food cannot be ordered for him, but his attendant can order her own.
        await using var stay = await BillingStay.AdmitAsync(server);
        var token = await TokenForAsync(await BedOfAsync(stay.AdmissionId));
        var npo = (await doctor.GetAsync<List<DietTypeDto>>("/api/v1/dietary/diet-types")).Single(t => t.Code == "NPO");
        await doctor.PostAsync<DietOrderDto>("/api/v1/dietary/orders", new CreateDietOrderRequest(
            stay.AdmissionId, npo.Id, FoodPreference.Vegetarian, null, null, null, null, null, null, null, null));
        await ShouldBeRefusedAsync(room, $"{Room}/{token}/orders", Tea(tea, RoomOrderFor.Patient), "roomorder.patient_diet");
        var kept = await room.PostAsync<PublicRoomOrderDto>($"{Room}/{token}/orders", Tea(tea, RoomOrderFor.Attendant));
        var mistaken = await room.PostAsync<PublicRoomOrderDto>($"{Room}/{token}/orders", Tea(tea, RoomOrderFor.Attendant));

        // She cancels the second before the kitchen takes it on; once the kitchen has taken the first on, she cannot.
        (await room.PostAsync<PublicRoomOrderDto>($"{Room}/{token}/orders/{mistaken.Id}/cancel")).Status.ShouldBe(RoomOrderStatus.Cancelled);
        var first = await canteen.GetAsync<RoomOrderDto>($"{Orders}/{kept.Id}");
        await canteen.PostAsync<RoomOrderDto>($"{Orders}/{first.Id}/accept", new RoomOrderStepRequest(first.Version));
        await ShouldBeRefusedAsync(room, $"{Room}/{token}/orders/{kept.Id}/cancel", null, "roomorder.taken_on");

        // The stay ends (the admission is cancelled): the order still open is cancelled uncharged, and the bed's card no longer
        // shows it to whoever holds it next.
        await frontOffice.PostAsync($"/api/v1/inpatient/admissions/{stay.AdmissionId}/cancel", new CancelAdmissionRequest("Admitted to the wrong bed"));
        var ended = await canteen.GetAsync<RoomOrderDto>($"{Orders}/{kept.Id}");
        ended.Status.ShouldBe(RoomOrderStatus.Cancelled);
        ended.CancelledAs.ShouldBe(RoomOrderCancellation.StayEnded);
        ended.ChargedAmount.ShouldBeNull();
        (await RoomChargesAsync(billing, stay.AdmissionId)).ShouldBeEmpty();
        (await room.GetAsync<PublicRoomMenuDto>($"{Room}/{token}")).Closed.ShouldBe(RoomMenuClosed.NoPatient);
        using var gone = await room.SendRawAsync(HttpMethod.Get, $"{Room}/{token}/orders/{kept.Id}");
        gone.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_order_placed_as_the_stay_ends_waits_for_it_and_is_refused()
    {
        await using var portal = await PortalAddressAsync();
        var canteen = await server.SignInAsync(HospitalServer.Users.CanteenManager);
        var tea = await MenuItemAsync(canteen, "Masala tea", MenuCategory.Beverages, 15m, 5m, stock: null);
        await using var stay = await BillingStay.AdmitAsync(server);
        var token = await TokenForAsync(await BedOfAsync(stay.AdmissionId));
        var room = server.AnonymousOnPortal();

        // A discharge holds the stay's lock: it has read the stay's open orders (none) and closes the stay.
        await using var discharge = await HeldTransaction.HoldAsync(server, $"SELECT pg_advisory_xact_lock({EncounterLocks.Key(stay.AdmissionId)})");
        await discharge.ExecuteAsync($"UPDATE inpatient.admissions SET status = 'Discharged', discharged_at = now() WHERE id = {stay.AdmissionId}");

        // The attendant orders at that moment. The order waits for the discharge, then finds nobody admitted in the bed: none is left
        // for the kitchen to make and never be able to charge.
        var ordering = room.SendRawAsync(HttpMethod.Post, $"{Room}/{token}/orders", Tea(tea, RoomOrderFor.Attendant));
        await HeldTransaction.WaitUntilWaitedForAsync(server, EncounterLocks.Key(stay.AdmissionId), 1, "the stay's lock");
        await discharge.CommitAsync();
        using (var refused = await ordering)
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await refused.Content.ReadAsStringAsync(Ct));
            (await PatientLanguageTests.ProblemOf(refused)).GetProperty("code").GetString().ShouldBe("roomorder.no_patient");
        }

        (await canteen.GetAsync<List<RoomOrderDto>>($"{Orders}?view=Open")).ShouldNotContain(o => o.AdmissionId == stay.AdmissionId);

        // Open again, so the stay's own clean-up can cancel it and free the bed.
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Database.ExecuteSqlAsync(
            $"UPDATE inpatient.admissions SET status = 'Admitted', discharged_at = NULL WHERE id = {stay.AdmissionId}", Ct);
    }

    [Fact]
    public async Task A_bed_keeps_its_code_until_it_is_renewed_or_retired_after_which_the_old_card_opens_nothing()
    {
        await using var portal = await PortalAddressAsync();
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var bed = await TestBeds.AddAsync(server, "GWM");
        var room = server.AnonymousOnPortal();

        var made = await admin.PostAsync<RoomQrListDto>($"{Codes}/generate", new GenerateRoomQrRequest([bed.BedId]));
        made.PortalReady.ShouldBeTrue();
        var code = made.Beds.Single(b => b.BedId == bed.BedId).Code.ShouldNotBeNull();
        code.Url.ShouldNotBeNull().ShouldStartWith($"{PortalBase}/portal/room-order/");
        (await room.GetAsync<PublicRoomMenuDto>($"{Room}/{TokenOf(code)}")).Bed.ShouldBe(bed.Label);

        // Making the ward's codes again keeps the bed's code, so the cards already at the beds still work.
        var again = (await admin.PostAsync<RoomQrListDto>($"{Codes}/generate", new GenerateRoomQrRequest([bed.BedId])))
            .Beds.Single(b => b.BedId == bed.BedId).Code.ShouldNotBeNull();
        TokenOf(again).ShouldBe(TokenOf(code));

        // Renewed after the card went missing: the old card opens nothing, the new one opens the bed's menu.
        var renewed = await admin.PostAsync<RoomQrCodeDto>($"{Codes}/{code.Id}/rotate", new RoomQrChangeRequest(again.Version));
        TokenOf(renewed).ShouldNotBe(TokenOf(code));
        await ShouldNotOpenAsync(room, TokenOf(code));
        (await room.GetAsync<PublicRoomMenuDto>($"{Room}/{TokenOf(renewed)}")).Bed.ShouldBe(bed.Label);

        // Retired, the card opens nothing until the code is put back in use.
        var retired = await admin.PostAsync<RoomQrCodeDto>($"{Codes}/{code.Id}/deactivate", new RoomQrChangeRequest(renewed.Version));
        retired.IsActive.ShouldBeFalse();
        await ShouldNotOpenAsync(room, TokenOf(renewed));
        (await admin.PostAsync<RoomQrCodeDto>($"{Codes}/{code.Id}/activate", new RoomQrChangeRequest(retired.Version))).IsActive.ShouldBeTrue();
        (await room.GetAsync<PublicRoomMenuDto>($"{Room}/{TokenOf(renewed)}")).Bed.ShouldBe(bed.Label);

        // A code never made gets the same answer as a retired one, so codes cannot be guessed at.
        await ShouldNotOpenAsync(room, "AAAAAAAAAAAAAAAAAAAAAA");
    }

    /// <summary>Makes the bed's QR code (or finds the one it has) and answers the token its card holds.</summary>
    private async Task<string> TokenForAsync(Guid bedId)
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var made = await admin.PostAsync<RoomQrListDto>($"{Codes}/generate", new GenerateRoomQrRequest([bedId]));
        return TokenOf(made.Beds.Single(b => b.BedId == bedId).Code.ShouldNotBeNull());
    }

    private static string TokenOf(RoomQrCodeDto code)
    {
        var url = code.Url.ShouldNotBeNull();
        return url[(url.LastIndexOf('/') + 1)..];
    }

    private async Task<Guid> BedOfAsync(Guid admissionId)
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        return (await frontOffice.GetAsync<AdmissionDetail>($"/api/v1/inpatient/admissions/{admissionId}")).BedId.ShouldNotBeNull();
    }

    /// <summary>A new item on the canteen's menu, offered to the rooms; <paramref name="stock"/> received when it keeps stock.</summary>
    private static async Task<MenuItemDto> MenuItemAsync(ApiClient canteen, string name, MenuCategory category, decimal price, decimal gstRate, int? stock)
    {
        var item = await canteen.PostAsync<MenuItemDto>("/api/v1/canteen/menu", new SaveMenuItemRequest(
            $"RO{Random.Shared.Next(10_000_000, 99_999_999)}", $"{name} {Random.Shared.Next(1000, 9999)}", category, price, gstRate, null,
            PriceIncludesGst: true, IsVeg: true, IsAvailable: true, TrackStock: stock is not null, DisplayOrder: 0, Description: null, Version: null,
            OfferedToRooms: true));
        if (stock is { } quantity)
        {
            item = await canteen.PostAsync<MenuItemDto>($"/api/v1/canteen/menu/{item.Id}/stock", new StockMovementRequest(StockMovementKind.Receipt, quantity, "Morning delivery"));
        }

        return item;
    }

    private static PlaceRoomOrderRequest Tea(MenuItemDto tea, RoomOrderFor orderFor) => new(orderFor, [new RoomOrderLineRequest(tea.Id, 1)], null);

    /// <summary>The admission's charges for food ordered to the room, as the billing desk sees them.</summary>
    private static async Task<List<ChargeDto>> RoomChargesAsync(ApiClient billing, Guid admissionId) =>
        (await billing.GetAsync<PagedResult<ChargeDto>>($"/api/v1/billing/charges?admissionId={admissionId}&pageSize=200")).Items
            .Where(c => c.SourceModule == RoomOrderRules.ChargeSource)
            .ToList();

    private static async Task ShouldBeRefusedAsync(ApiClient room, string path, object? body, string code)
    {
        using var response = await room.SendRawAsync(HttpMethod.Post, path, body);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await PatientLanguageTests.ProblemOf(response)).GetProperty("code").GetString().ShouldBe(code);
    }

    private static async Task ShouldNotOpenAsync(ApiClient room, string token)
    {
        using var response = await room.SendRawAsync(HttpMethod.Get, $"{Room}/{token}");
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PatientLanguageTests.ProblemOf(response)).GetProperty("detail").GetString().ShouldBe("This link is not valid.");
    }

    /// <summary>The portal's address (the hospital's setting the codes' links are made from), set until disposed.</summary>
    private async Task<IAsyncDisposable> PortalAddressAsync()
    {
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ISettingsService>().SetAsync(PortalAddress.BaseUrlSetting, PortalBase, cancellationToken: Ct);
        }

        return new PortalAddressSet(server);
    }

    private sealed class PortalAddressSet(HospitalServer server) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await using var scope = server.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ISettingsService>().RemoveAsync(PortalAddress.BaseUrlSetting, null, CancellationToken.None);
        }
    }
}
