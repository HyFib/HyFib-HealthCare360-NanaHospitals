using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Assets;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Maintenance;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Purchase;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Equipment that failed calibration stays out of use until a calibration passes it (SC-5), over the API. Before,
/// resolving any breakdown ticket on it put it back in use: a pump whose flow rate failed calibration went back to the ward
/// when an unrelated fault on it (a cracked door latch) was mended.
/// </summary>
public sealed class FailedCalibrationHoldTests(HospitalServer server)
{
    private const string Assets = "/api/v1/assets";

    [Fact]
    public async Task Resolving_a_breakdown_leaves_equipment_that_failed_calibration_out_of_use_until_it_passes()
    {
        var engineer = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var today = server.Today;
        var pump = await engineer.PostAsync<DocumentCreated>(Assets, new SaveAssetRequest(
            $"Volumetric infusion pump {SupplyStock.Letters(4)}", AssetCategory.MedicalEquipment, "Aarogya Medtech", "IP-3", $"SN{SupplyStock.Letters(8)}", null,
            "ICU bed 5", null, null, today.AddYears(-1), 85000m, null, null, null, today.AddYears(-1), null, AssetCriticality.High,
            DepreciationMethod.StraightLine, 10, 0m, null, RequiresCalibration: true, Barcode: null, Notes: null, Version: null));

        // Its flow rate fails calibration: it is taken out of use.
        await engineer.PostAsync<Guid>($"{Assets}/{pump.Id}/calibrations",
            new RecordCalibrationRequest(today, "NABL-accredited calibration lab", "CAL-1", null, today.AddDays(7), CalibrationResult.Fail, "Flow rate 12 % high"));
        (await StatusAsync(engineer, pump.Id)).ShouldBe(AssetStatus.UnderMaintenance);

        // A breakdown on it (the door latch) is reported and mended: it stays out of use, as its calibration still fails it.
        var ticket = await engineer.PostAsync<DocumentCreated>($"{Assets}/tickets",
            new ReportBreakdownRequest(pump.Id, "Door latch cracked", TicketPriority.Medium, AssetDown: true));
        await engineer.PostAsync($"{Assets}/tickets/{ticket.Id}/resolve", new ResolveTicketRequest("Latch replaced", "Wear", 450m, null));
        (await StatusAsync(engineer, pump.Id)).ShouldBe(AssetStatus.UnderMaintenance, "a repair is not a calibration");

        // Recalibrated and passed: back in use.
        await engineer.PostAsync<Guid>($"{Assets}/{pump.Id}/calibrations",
            new RecordCalibrationRequest(today, "NABL-accredited calibration lab", "CAL-2", null, today.AddDays(180), CalibrationResult.Pass, "Within 2 %"));
        (await StatusAsync(engineer, pump.Id)).ShouldBe(AssetStatus.InUse);
    }

    private static async Task<AssetStatus> StatusAsync(ApiClient api, Guid assetId) => (await api.GetAsync<AssetDetail>($"{Assets}/{assetId}")).Status;
}
