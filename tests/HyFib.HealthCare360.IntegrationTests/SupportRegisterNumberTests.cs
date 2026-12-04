using System.Text.RegularExpressions;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Ambulance;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Linen;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Mortuary;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Waste;
using HyFib.HealthCare360.Modules.SupportServices.Features.Ambulance;
using HyFib.HealthCare360.Modules.SupportServices.Features.Linen;
using HyFib.HealthCare360.Modules.SupportServices.Features.Mortuary;
using HyFib.HealthCare360.Modules.SupportServices.Features.Waste;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The support services' registers have no gaps (SC-9, T4): the ambulance trip register, the linen register, the mortuary
/// register and the bio-medical waste bags' bar codes take their number in the transaction of the save that uses it, so a
/// save that fails after the number was drawn (the database refuses the row here, as a lost connection or a count changed
/// meanwhile would) gives the number back. Before, the number series committed on its own, and every failed save left a
/// hole in a register an inspector reads.
/// </summary>
public sealed partial class SupportRegisterNumberTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_ambulance_trip_whose_save_fails_leaves_no_gap_in_the_trip_register()
    {
        const string Trips = "/api/v1/ambulance/trips";
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var failing = $"Failing caller {Tag()}";
        RequestTripRequest Trip(string caller) => new(
            TripPurpose.EmergencyPickup, null, "Unknown, about 60", caller, "98" + Digits(8), $"{Random.Shared.Next(1, 99)} Gandhi Road, Kumbakonam", null, "Fell at home");

        var first = await frontOffice.PostAsync<AmbulanceTripDto>(Trips, Trip("Lakshmi (wife)"));
        await WhileInsertsFailAsync("ambulance_trips", "caller_name", failing, async () =>
        {
            using var failed = await frontOffice.SendRawAsync(HttpMethod.Post, Trips, Trip(failing));
            failed.IsSuccessStatusCode.ShouldBeFalse();
        });
        var next = await frontOffice.PostAsync<AmbulanceTripDto>(Trips, Trip("Ravi (son)"));

        Sequence(next.Number).ShouldBe(Sequence(first.Number) + 1, $"{first.Number} is followed by {next.Number}");
    }

    [Fact]
    public async Task A_linen_movement_whose_save_fails_leaves_no_gap_in_the_linen_register()
    {
        const string Movements = "/api/v1/linen/movements";
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var code = $"SHEET{Random.Shared.Next(10000, 99999)}";
        var sheet = (await admin.PostAsync<List<LinenItemDto>>("/api/v1/linen/items", new SaveLinenItemRequest(null, code, $"Test sheet {code}", 150, true, null)))
            .Single(i => i.Code == code);
        var failing = $"Failing delivery {Tag()}";
        RecordLinenRequest Received(string? notes) =>
            new(LinenMovementKind.Received, null, false, null, null, null, null, null, notes, [new LinenLineInput(sheet.Id, 10)]);

        var first = await admin.PostAsync<LinenMovementDto>(Movements, Received(null));
        await WhileInsertsFailAsync("linen_movements", "notes", failing, async () =>
        {
            using var failed = await admin.SendRawAsync(HttpMethod.Post, Movements, Received(failing));
            failed.IsSuccessStatusCode.ShouldBeFalse();
        });
        var next = await admin.PostAsync<LinenMovementDto>(Movements, Received("Second delivery"));

        Sequence(next.Number).ShouldBe(Sequence(first.Number) + 1, $"{first.Number} is followed by {next.Number}");
    }

    [Fact]
    public async Task A_body_whose_save_fails_leaves_no_gap_in_the_mortuary_register()
    {
        const string Bodies = "/api/v1/mortuary/bodies";
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var tag = Tag();
        var slots = await admin.PutAsync<List<MortuarySlotDto>>("/api/v1/mortuary/slots",
            new SaveSlotsRequest([new SlotInput(null, $"G1{tag}", "Chamber G", true, null), new SlotInput(null, $"G2{tag}", "Chamber G", true, null)]));
        var (one, two) = (slots.Single(s => s.Code == $"G1{tag}").Id, slots.Single(s => s.Code == $"G2{tag}").Id);
        var failing = $"Failing body {tag}";
        ReceiveBodyRequest Body(string name, Guid slot) => new(
            BodySource.Police, null, name, false, "Male", 40, null, "HC 1123, B2 police station", true, $"MLC {tag}", "B2 Ashok Nagar", null, null, slot);

        var first = await nurse.PostAsync<BodyDto>(Bodies, Body("Unknown male, about 40", one));
        await WhileInsertsFailAsync("body_records", "name", failing, async () =>
        {
            using var failed = await nurse.SendRawAsync(HttpMethod.Post, Bodies, Body(failing, two));
            failed.IsSuccessStatusCode.ShouldBeFalse();
        });
        var next = await nurse.PostAsync<BodyDto>(Bodies, Body("Unknown male, about 50", two));

        Sequence(next.Number).ShouldBe(Sequence(first.Number) + 1, $"{first.Number} is followed by {next.Number}");
    }

    [Fact]
    public async Task A_waste_bag_whose_save_fails_leaves_no_gap_in_the_bar_codes()
    {
        const string Bags = "/api/v1/bmw/bags";
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var failing = $"Failing ward {Tag()}";
        static RecordWasteBagRequest Bag(string source) => new(WasteCategory.Yellow, null, source, 1.25m, null, WasteYellowSubCategory.SoiledWaste);

        var first = await nurse.PostAsync<WasteBagDto>(Bags, Bag("Ward 4 dressing room"));
        await WhileInsertsFailAsync("waste_bags", "source", failing, async () =>
        {
            using var failed = await nurse.SendRawAsync(HttpMethod.Post, Bags, Bag(failing));
            failed.IsSuccessStatusCode.ShouldBeFalse();
        });
        var next = await nurse.PostAsync<WasteBagDto>(Bags, Bag("Ward 5 dressing room"));

        Sequence(next.Barcode).ShouldBe(Sequence(first.Barcode) + 1, $"{first.Barcode} is followed by {next.Barcode}");
    }

    /// <summary>
    /// Runs <paramref name="act"/> while the database refuses a new row of <paramref name="table"/> whose
    /// <paramref name="column"/> is <paramref name="value"/>: the save fails after the service drew its number.
    /// </summary>
    private async Task WhileInsertsFailAsync(string table, string column, string value, Func<Task> act)
    {
        var name = "it_fail_" + Guid.NewGuid().ToString("N")[..12];
        await ExecuteAsync($"CREATE FUNCTION public.{name}() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'The save fails after the number was drawn.'; END $$");
        await ExecuteAsync($"CREATE TRIGGER {name} BEFORE INSERT ON supportservices.{table} FOR EACH ROW WHEN (NEW.{column} = '{value}') EXECUTE FUNCTION public.{name}()");
        try
        {
            await act();
        }
        finally
        {
            await ExecuteAsync($"DROP TRIGGER IF EXISTS {name} ON supportservices.{table}");
            await ExecuteAsync($"DROP FUNCTION IF EXISTS public.{name}()");
        }
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Database.ExecuteSqlRawAsync(sql, CancellationToken.None);
    }

    private static string Tag() => Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));

    /// <summary>The number's digits at its end (the year and the sequence), which go up by one from one record to the next.</summary>
    private static long Sequence(string number) => long.Parse(TrailingDigits().Match(number).Value, System.Globalization.CultureInfo.InvariantCulture);

    [GeneratedRegex(@"\d+$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex TrailingDigits();
}
