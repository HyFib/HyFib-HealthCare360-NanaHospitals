using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.Pharmacy.Features.GstRegistration;

/// <summary>
/// The pharmacy's own GST registration (<see cref="PharmacyGstRegistration"/>) at /api/v1/pharmacy/gst-registration, for
/// the signed-in facility: read by anyone at the counter (their invoices print it) and set by those who keep the hospital's
/// GST setup. Nothing is set until the hospital enters it: there is no made-up default.
/// </summary>
internal static class GstRegistrationEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/pharmacy/gst-registration").WithTags("Pharmacy").RequireFeature(FeatureKeys.Pharmacy);
        group.MapGet("/", Get).RequireAnyPermission([.. PharmacyPermissions.CounterStaff, PharmacyPermissions.GstConfigure]);
        group.MapPut("/", Save).RequirePermission(PharmacyPermissions.GstConfigure).WithValidation<PharmacyGstRegistration>().FirstSaveCreates();
    }

    private static async Task<IResult> Get(ISettingsService settings, HospitalDbContext db, ICurrentUser currentUser, TimeProvider time, CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facilityId)
        {
            return PharmacyGstRules.FacilityRequired.ToProblem();
        }

        var saved = await PharmacyGstRegistrations.GetAsync(settings, facilityId, ct);
        var version = await SettingVersions.OfAsync(db, PharmacyGstRegistrations.SettingKey, facilityId, ct);
        var registration = (saved ?? new PharmacyGstRegistration(null, null, null, null)) with { Version = version };
        return TypedResults.Ok(new PharmacyGstRegistrationDto(registration, registration.AppliesOn(HospitalClock.Today(time))));
    }

    private static async Task<IResult> Save(
        PharmacyGstRegistration request, ISettingsService settings, HospitalDbContext db, ICurrentUser currentUser, IAuditLogger audit, TimeProvider time,
        CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facilityId)
        {
            return PharmacyGstRules.FacilityRequired.ToProblem();
        }

        var asked = PharmacyGstRules.Clean(request);
        var inForce = await PharmacyGstRegistrations.GetAsync(settings, facilityId, ct);
        var hospitalGstin = await db.Set<Facility>().AsNoTracking().Where(f => f.Id == facilityId).Select(f => f.Gstin).FirstOrDefaultAsync(ct);
        if (PharmacyGstRules.Refusal(inForce, asked, hospitalGstin, HospitalClock.Today(time)) is { } refusal)
        {
            return refusal.ToProblem();
        }

        await settings.SetAsync(PharmacyGstRegistrations.SettingKey, asked with { Version = null }, facilityId, false, request.Version, ct);
        await audit.WriteAsync(new AuditEntry(AuditCategories.Admin, "pharmacy.gst.registration",
            asked.IsComplete
                ? $"Set the pharmacy's GSTIN to {asked.Gstin} ({asked.LegalName}) from {DocumentFormat.Date(asked.EffectiveFrom)}"
                : "Changed the pharmacy's GST registration")
        {
            EntityType = "Setting",
            EntityId = PharmacyGstRegistrations.SettingKey,
            Details = new { from = inForce, to = asked with { Version = null } },
        }, ct);
        return TypedResults.NoContent();
    }
}

/// <summary>The pharmacy's registration as saved, and whether its invoices are already issued under it today.</summary>
public sealed record PharmacyGstRegistrationDto(PharmacyGstRegistration Registration, bool InForce);

/// <summary>
/// What a change to the pharmacy's GST registration must respect (pure, unit-tested). The GSTIN is checked as GSTN issues
/// it, differs from the hospital's own, and is of the hospital's state: the pharmacy sells on the hospital's premises, so
/// an invoice handed over at its counter is supplied in that state. The day it applies from is not in the past when it is
/// set or moved, so no invoice already issued under the hospital's GSTIN falls on the pharmacy's side. Once it applies,
/// its GSTIN and that day stay as they are, since invoices were issued under them; the names can still be corrected.
/// </summary>
public static class PharmacyGstRules
{
    public static readonly Error FacilityRequired = Error.Rule("facility.required", "Sign in to a facility to set its pharmacy's GST registration.");

    /// <summary>The request tidied: the GSTIN upper-cased without spaces, names trimmed, blanks as nothing.</summary>
    public static PharmacyGstRegistration Clean(PharmacyGstRegistration request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request with
        {
            Gstin = SharedKernel.Gstin.Normalize(request.Gstin),
            LegalName = string.IsNullOrWhiteSpace(request.LegalName) ? null : request.LegalName.Trim(),
            TradeName = string.IsNullOrWhiteSpace(request.TradeName) ? null : request.TradeName.Trim(),
        };
    }

    /// <summary>Why <paramref name="asked"/> may not replace <paramref name="inForce"/>; null when it may.</summary>
    public static Error? Refusal(PharmacyGstRegistration? inForce, PharmacyGstRegistration asked, string? hospitalGstin, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(asked);
        var hospital = SharedKernel.Gstin.Normalize(hospitalGstin);
        if (inForce is not null && inForce.AppliesOn(today))
        {
            if (!string.Equals(SharedKernel.Gstin.Normalize(inForce.Gstin), asked.Gstin, StringComparison.Ordinal) || inForce.EffectiveFrom != asked.EffectiveFrom)
            {
                return Error.Rule("pharmacy.gst.in_force",
                    $"The pharmacy has issued invoices under GSTIN {inForce.Gstin} since {DocumentFormat.Date(inForce.EffectiveFrom)}: its GSTIN and that day cannot change. Only the names can be corrected.");
            }

            return asked.IsComplete ? null : Error.Field("legalName", "Enter the legal name the pharmacy's registration is in.");
        }

        if (asked.Gstin is null && asked.EffectiveFrom is null)
        {
            // Nothing set, or a registration not yet in force taken back: the pharmacy keeps selling under the hospital's GSTIN.
            return null;
        }

        if (!asked.IsComplete)
        {
            return asked.Gstin is null ? Error.Field("gstin", "Enter the pharmacy's GSTIN.")
                : asked.LegalName is null ? Error.Field("legalName", "Enter the legal name the pharmacy's registration is in.")
                : Error.Field("effectiveFrom", "Enter the first day the pharmacy sells under its own GSTIN.");
        }

        if (!SharedKernel.Gstin.IsValid(asked.Gstin))
        {
            return Error.Field("gstin", "This GSTIN does not check: look at it again on the registration certificate.");
        }

        if (hospital is null)
        {
            return Error.Rule("gst.facility_gstin", "Enter the hospital's own GSTIN under Hospital setup first: the pharmacy's is set beside it.");
        }

        if (string.Equals(hospital, asked.Gstin, StringComparison.Ordinal))
        {
            return Error.Field("gstin", "This is the hospital's own GSTIN. Enter the pharmacy's new GSTIN.");
        }

        if (!string.Equals(SharedKernel.Gstin.StateCode(hospital), SharedKernel.Gstin.StateCode(asked.Gstin), StringComparison.Ordinal))
        {
            return Error.Field("gstin",
                $"This GSTIN is registered in {SharedKernel.Gstin.States.GetValueOrDefault(SharedKernel.Gstin.StateCode(asked.Gstin) ?? string.Empty, "another state")}, and the hospital in {SharedKernel.Gstin.States.GetValueOrDefault(SharedKernel.Gstin.StateCode(hospital) ?? string.Empty, "its state")}: the pharmacy on its premises registers in the same state.");
        }

        var moved = inForce?.EffectiveFrom != asked.EffectiveFrom || inForce?.Gstin is null;
        if (moved && asked.EffectiveFrom < today)
        {
            return Error.Field("effectiveFrom",
                "Choose today or a later day: invoices before it were issued under the hospital's GSTIN and stay so.");
        }

        return null;
    }
}

public sealed class PharmacyGstRegistrationValidator : AbstractValidator<PharmacyGstRegistration>
{
    public PharmacyGstRegistrationValidator()
    {
        RuleFor(x => x.Gstin).SafeText(20);
        RuleFor(x => x.LegalName).SafeText(100);
        RuleFor(x => x.TradeName).SafeText(100);
    }
}
