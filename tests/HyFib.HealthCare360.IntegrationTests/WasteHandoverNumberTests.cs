using System.Net;
using System.Text.RegularExpressions;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Waste;
using HyFib.HealthCare360.Modules.SupportServices.Features.Waste;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The bio-medical waste handover register has no gaps (SC-9, T4): its number is taken in the handover's own transaction,
/// so a handover refused after the number was drawn (a bag already handed over) gives it back. Before, the number series
/// committed on its own, and every refused handover left a hole in the register the pollution control board reads.
/// </summary>
public sealed partial class WasteHandoverNumberTests(HospitalServer server)
{
    private const string Handovers = "/api/v1/bmw/handovers";

    [Fact]
    public async Task A_refused_handover_leaves_no_gap_in_the_register()
    {
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var first = await BagAsync(nurse);
        var second = await BagAsync(nurse);
        var handedOver = await admin.PostAsync<WasteHandoverDto>(Handovers, Handover(first));

        // The same bag again: refused once the number is drawn.
        using (var twice = await admin.SendRawAsync(HttpMethod.Post, Handovers, Handover(first)))
        {
            twice.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        }

        var next = await admin.PostAsync<WasteHandoverDto>(Handovers, Handover(second));
        Sequence(next.Number).ShouldBe(Sequence(handedOver.Number) + 1, $"{handedOver.Number} is followed by {next.Number}");
    }

    private static async Task<WasteBagDto> BagAsync(ApiClient nurse) =>
        await nurse.PostAsync<WasteBagDto>("/api/v1/bmw/bags",
            new RecordWasteBagRequest(WasteCategory.Yellow, null, "Ward 4 dressing room", 1.25m, null, WasteYellowSubCategory.SoiledWaste));

    private static HandOverWasteRequest Handover(WasteBagDto bag) =>
        new([new HandoverBag(bag.Barcode, bag.WeightKg)], "Ramky CBWTF, Kumbakonam", "TN 49 AX 2071", "S. Raman", null);

    /// <summary>The number's digits at its end (the year and the sequence), which go up by one from one handover to the next.</summary>
    private static long Sequence(string number) => long.Parse(TrailingDigits().Match(number).Value, System.Globalization.CultureInfo.InvariantCulture);

    [GeneratedRegex(@"\d+$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex TrailingDigits();
}
