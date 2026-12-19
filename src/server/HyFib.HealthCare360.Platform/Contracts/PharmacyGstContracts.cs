using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Platform.Contracts;

/// <summary>
/// The pharmacy's own GST registration (setting <see cref="PharmacyGstRegistrations.SettingKey"/>, per facility): from
/// <see cref="EffectiveFrom"/> the pharmacy supplies under this GSTIN, not the hospital's. Its counter and out-patient
/// prescription invoices, and its in-patient issues to the wards, are its own tax invoices; their returns are its credit
/// notes; they go into its GST returns and its accounts, apart from the hospital's. Documents dated before the day keep the
/// hospital's GSTIN they were issued under: nothing already issued is rewritten.
/// </summary>
/// <param name="Gstin">The pharmacy's GSTIN, as GSTN issued it.</param>
/// <param name="LegalName">The legal name the registration is in, as the tax invoice must print it.</param>
/// <param name="TradeName">The name the pharmacy trades under, when it differs from the legal name.</param>
/// <param name="EffectiveFrom">The first day (IST) the pharmacy supplies under its own GSTIN.</param>
public sealed record PharmacyGstRegistration(string? Gstin, string? LegalName, string? TradeName, DateOnly? EffectiveFrom)
{
    /// <summary>The stored value's version, which an edit sends back (REL-04); not stored.</summary>
    public uint? Version { get; init; }

    /// <summary>Everything a tax invoice needs is set: the GSTIN, the legal name and the day it applies from.</summary>
    public bool IsComplete => !string.IsNullOrWhiteSpace(Gstin) && !string.IsNullOrWhiteSpace(LegalName) && EffectiveFrom is not null;

    /// <summary>Whether the pharmacy supplies under its own GSTIN on <paramref name="date"/> (an IST calendar day).</summary>
    public bool AppliesOn(DateOnly date) => IsComplete && date >= EffectiveFrom!.Value;

    /// <summary>The seller a document of <paramref name="date"/> is issued by, or null when the hospital's GSTIN still applies.</summary>
    public PharmacySeller? SellerOn(DateOnly date) =>
        AppliesOn(date) ? new PharmacySeller(SharedKernel.Gstin.Normalize(Gstin)!, LegalName!.Trim(), string.IsNullOrWhiteSpace(TradeName) ? null : TradeName.Trim()) : null;
}

/// <summary>The registration a pharmacy document is issued under, stamped on the document when it is made.</summary>
public sealed record PharmacySeller(string Gstin, string LegalName, string? TradeName)
{
    /// <summary>The GST state code of the seller's GSTIN ("33").</summary>
    public string? StateCode => SharedKernel.Gstin.StateCode(Gstin);
}

/// <summary>Reads the pharmacy's GST registration (<see cref="PharmacyGstRegistration"/>).</summary>
public static class PharmacyGstRegistrations
{
    public const string SettingKey = "pharmacy.gst.registration";

    /// <summary>The facility's pharmacy registration as set, or null when none is.</summary>
    public static Task<PharmacyGstRegistration?> GetAsync(ISettingsService settings, Guid facilityId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.GetAsync<PharmacyGstRegistration>(SettingKey, facilityId, cancellationToken);
    }

    /// <summary>
    /// The seller of a pharmacy document dated <paramref name="date"/> (IST): the pharmacy's own registration once it
    /// applies, else null, which means the hospital's GSTIN, as before the pharmacy registered.
    /// </summary>
    public static async Task<PharmacySeller?> SellerOnAsync(ISettingsService settings, Guid facilityId, DateOnly date, CancellationToken cancellationToken) =>
        (await GetAsync(settings, facilityId, cancellationToken))?.SellerOn(date);
}
