using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.SupplyChain.Services;

/// <summary>The goods receipt's facility settings.</summary>
public static class GoodsReceiptSettings
{
    /// <summary>
    /// How far above the purchase order's net unit cost (the rate less the discount, over the quantity and free quantity) a
    /// receipt line may cost, in percent, before a second person must accept it (default 0: any cost above the order's).
    /// </summary>
    public const string RateTolerancePercent = "supplychain.grn.rate_tolerance_percent";

    public static async Task<decimal> RateTolerancePercentAsync(this ISettingsService settings, Guid facilityId, CancellationToken ct) =>
        Math.Clamp(await settings.GetAsync<decimal?>(RateTolerancePercent, facilityId, ct) ?? 0m, 0m, 100m);
}
