using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Platform.Networking;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>
/// System health names the attendance terminals that push their punches with no address set for them (R-5): registered
/// before the address was required, their punches are refused until HR sets it, since a serial number printed on the device
/// is no proof that the terminal is calling. The refusal log has the address each one called from.
/// </summary>
internal sealed class BiometricAddressWarnings(HospitalDbContext db) : IHealthWarningSource
{
    public const string Code = "hr.biometric_address_missing";

    public async Task<IReadOnlyList<HealthWarning>> WarningsAsync(CancellationToken cancellationToken)
    {
        var names = await db.Set<BiometricDevice>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(d => d.IsActive && d.Connection == BiometricConnection.Push && d.AllowedIpAddress == null)
            .OrderBy(d => d.Name).Select(d => d.Name).ToListAsync(cancellationToken);
        return names.Count == 0
            ? []
            : [new HealthWarning(Code, "warning",
                $"{(names.Count == 1 ? "An attendance terminal has" : $"{names.Count} attendance terminals have")} no address set, so "
                + $"{(names.Count == 1 ? "its" : "their")} punches are refused: {string.Join(", ", names.Take(10))}{(names.Count > 10 ? " and more" : string.Empty)}. "
                + "Set the address each calls from under HR, Attendance terminals (the integration log has the address of each refused call).")];
    }
}
