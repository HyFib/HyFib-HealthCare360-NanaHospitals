using FluentValidation;
using HyFib.HealthCare360.Platform.Http;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace HyFib.HealthCare360.Platform.Features;

/// <summary>A feature switch as the Features screen shows it; <see cref="Enabled"/> is the hospital-wide value.</summary>
/// <param name="Section">The code of the screen's section it is listed under (<see cref="FeatureSections"/>).</param>
/// <param name="SectionName">That section's heading.</param>
/// <param name="Needs">The codes of the switches it needs: it cannot be on while one of them is off.</param>
/// <param name="NeededBy">The codes of the switches that need it: it cannot be turned off while one of them is on.</param>
/// <param name="Endpoints">
/// How many of the server's endpoints answer 503 while it is off. None means the switch is not enforced by the server
/// yet (MODULE-ROLLOUT-PLAN.md, section 9, item 2): turning it off is recorded and keeps its needs, and its screens and
/// API go on working.
/// </param>
/// <param name="Version">The saved hospital-wide value's version; null while the feature is at its default.</param>
public sealed record FeatureDto(
    string Key,
    string Code,
    string Name,
    string Description,
    string WhenOff,
    bool DefaultEnabled,
    bool Enabled,
    string Section,
    string SectionName,
    IReadOnlyList<string> Needs,
    IReadOnlyList<string> NeededBy,
    int Endpoints,
    uint? Version = null);

/// <summary>Turns a feature on or off for the whole hospital.</summary>
/// <param name="Version">
/// The version the switch was shown at (<see cref="FeatureDto.Version"/>): 409 when someone changed it since (REL-04).
/// Omit it while the feature is at its default.
/// </param>
public sealed record SetFeatureRequest(bool? Enabled, uint? Version = null);

public sealed class SetFeatureRequestValidator : AbstractValidator<SetFeatureRequest>
{
    public SetFeatureRequestValidator() =>
        RuleFor(x => x.Enabled).NotNull().WithMessage("Say whether the feature should be on or off.");
}

/// <summary>/api/v1/admin/features — the feature switches for administrators (<c>admin.settings.manage</c>).</summary>
internal static class FeatureEndpoints
{
    public const string ChangedAction = FeatureSwitches.ChangedAction;

    public static void Map(IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/api/v1/admin/features").WithTags("Administration").RequirePermission(PlatformPermissions.SettingsManage);

        admin.MapGet("/", async (FeatureSwitches switches, EndpointDataSource endpoints, CancellationToken ct) =>
        {
            var board = await switches.ReadAsync(ct);
            var gated = Gated(endpoints);
            return TypedResults.Ok(board.Switches.Select(s => Dto(s, gated)).ToList());
        });

        // The hospital-wide value, saved with its audit entry in one transaction, unless it breaks what a switch needs. A
        // branch's own value, if one was set in the settings store, still overrides it for that branch.
        admin.MapPut("/{key}", async (string key, SetFeatureRequest request, FeatureSwitches switches, EndpointDataSource endpoints, CancellationToken ct) =>
                FeatureCatalog.FindByCodeOrKey(key) is not { } feature
                    ? Error.NotFound("Feature", key).ToProblem()
                    : (await switches.SetAsync(feature, request.Enabled!.Value, request.Version, ct)).ToHttpResult(state => TypedResults.Ok(Dto(state, Gated(endpoints)))))
            .WithValidation<SetFeatureRequest>().FirstSaveCreates();
    }

    /// <summary>How many endpoints each switch turns off, by its key: read from the endpoints themselves, so it is never stale.</summary>
    internal static IReadOnlyDictionary<string, int> Gated(EndpointDataSource endpoints) =>
        endpoints.Endpoints
            .SelectMany(endpoint => endpoint.Metadata.GetOrderedMetadata<RequiresFeatureMetadata>().Select(r => r.Feature).Distinct(StringComparer.Ordinal))
            .GroupBy(feature => feature, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

    private static FeatureDto Dto(FeatureState state, IReadOnlyDictionary<string, int> gated)
    {
        var feature = state.Feature;
        return new FeatureDto(
            feature.Key, feature.Code, feature.Name, feature.Description, feature.WhenOff, feature.DefaultEnabled, state.Enabled,
            feature.Section.Code, feature.Section.Name,
            [.. FeatureRules.NeedsOf(feature).Select(f => f.Code)],
            [.. FeatureRules.NeededBy(feature).Select(f => f.Code)],
            gated.GetValueOrDefault(feature.Key),
            state.Version);
    }
}
