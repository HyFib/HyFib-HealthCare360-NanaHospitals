using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.Billing.Services;

/// <summary>Whose GST returns are asked for: the hospital's GSTIN, or the pharmacy's own (<see cref="PharmacyGstRegistration"/>).</summary>
public enum GstRegistrationKind
{
    Hospital = 0,
    Pharmacy,
}

/// <summary>
/// The GSTIN a return is filed for and the facilities registered under it: GSTR-1 is filed per GSTIN, not per facility.
/// The pharmacy's are the facilities whose pharmacy registration names the same GSTIN.
/// </summary>
public sealed record GstScope(string Gstin, IReadOnlyCollection<Guid> Facilities, GstRegistrationKind Kind)
{
    /// <summary>
    /// Whether a document issued under <paramref name="sellerGstin"/> (null: the facility's own) belongs in this GSTIN's
    /// returns. The hospital's take the documents of its own GSTIN; the pharmacy's, those issued under the pharmacy's.
    /// </summary>
    public bool Holds(string? sellerGstin) => Kind == GstRegistrationKind.Hospital
        ? sellerGstin is null || string.Equals(SharedKernel.Gstin.Normalize(sellerGstin), Gstin, StringComparison.Ordinal)
        : string.Equals(SharedKernel.Gstin.Normalize(sellerGstin), Gstin, StringComparison.Ordinal);
}

internal static class GstScopes
{
    public static async Task<Result<GstScope>> ResolveAsync(
        HospitalDbContext db, ISettingsService settings, Guid? facilityId, GstRegistrationKind kind, CancellationToken ct)
    {
        if (facilityId is not { } facility)
        {
            return Error.Rule("facility.required", "Select a facility: GST returns are of its GSTIN.");
        }

        var all = await db.Set<Facility>().AsNoTracking().IgnoreQueryFilters().Select(f => new { f.Id, f.Gstin }).ToListAsync(ct);
        if (kind == GstRegistrationKind.Hospital)
        {
            var own = all.FirstOrDefault(f => f.Id == facility)?.Gstin;
            if (SharedKernel.Gstin.Normalize(own) is not { } gstin || !SharedKernel.Gstin.IsWellFormed(gstin))
            {
                return Error.Rule("gst.no_gstin", "Enter the facility's GSTIN under Hospital setup: returns are filed per GSTIN.");
            }

            return new GstScope(gstin, all.Where(f => SharedKernel.Gstin.Normalize(f.Gstin) == gstin).Select(f => f.Id).ToList(), kind);
        }

        var registration = await PharmacyGstRegistrations.GetAsync(settings, facility, ct);
        if (registration is not { IsComplete: true } || SharedKernel.Gstin.Normalize(registration.Gstin) is not { } pharmacy)
        {
            return Error.Rule("gst.no_pharmacy_gstin", "The pharmacy has no GSTIN of its own here: set it under Pharmacy → GST registration.");
        }

        var facilities = new List<Guid>();
        foreach (var f in all)
        {
            var other = f.Id == facility ? registration : await PharmacyGstRegistrations.GetAsync(settings, f.Id, ct);
            if (string.Equals(SharedKernel.Gstin.Normalize(other?.Gstin), pharmacy, StringComparison.Ordinal))
            {
                facilities.Add(f.Id);
            }
        }

        return new GstScope(pharmacy, facilities, kind);
    }
}
