using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.Pharmacy.Services;

/// <summary>
/// Downtime pharmacy sale numbers are reserved from the series the counter's invoices take that day: the pharmacy's own tax
/// invoices once it sells under its own GSTIN.
/// </summary>
internal sealed class PharmacyDowntimeSeries(ISettingsService settings) : IDowntimeSeriesChoice
{
    public DowntimeNumberKind Kind => DowntimeNumberKind.PharmacySale;

    public async Task<NumberSeriesDefinition> SeriesAsync(Guid facilityId, DateOnly date, CancellationToken cancellationToken) =>
        PharmacyNumberSeries.InvoiceOf(await PharmacyGstRegistrations.SellerOnAsync(settings, facilityId, date, cancellationToken));
}
