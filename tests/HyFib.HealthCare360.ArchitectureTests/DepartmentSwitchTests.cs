using System.Reflection;
using HyFib.HealthCare360.Platform.Features;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;

namespace HyFib.HealthCare360.ArchitectureTests;

/// <summary>
/// Every route group is under its department's switch, or is listed (MODULE-ROLLOUT-PLAN.md, section 9, item 2). A group
/// is put under its switch in one place: <c>.RequireFeature(FeatureKeys.Dialysis)</c> on its <c>MapGroup</c>, and every
/// endpoint in it, the groups inside it too, answers 503 before its handler while the switch is off, as the patient
/// portal's, video consultations' and ABDM's endpoints do. A group that stays on whatever is switched off is in
/// <see cref="AlwaysOn"/>, with why; one that waits for its switch is in <see cref="NotYetSwitched"/>, the baseline,
/// which only gets shorter. An endpoint mapped outside any group counts as a group of its own. A new group that is
/// neither under a switch nor listed fails the first test.
/// </summary>
public sealed partial class DepartmentSwitchTests
{
    /// <summary>Every route group, and every endpoint outside a group, as the server composes them.</summary>
    private static readonly Lazy<IReadOnlyList<SwitchUnit>> Units = new(() => [.. Read(EndpointAuthorizationTests.App.Value)]);

    /// <summary>The groups with an endpoint that answers whatever is switched off.</summary>
    private static IEnumerable<SwitchUnit> Unswitched => Units.Value.Where(unit => !unit.UnderASwitch);

    [Fact]
    public void Every_route_group_is_under_its_departments_switch_or_listed() =>
        Unswitched.Select(unit => unit.Key).Where(key => !AlwaysOn.ContainsKey(key) && !NotYetSwitched.ContainsKey(key))
            .Order(StringComparer.Ordinal)
            .ShouldBeEmpty("Put each under its department's switch, .RequireFeature(FeatureKeys...) on its MapGroup, or add it to "
                           + "AlwaysOn with why it stays on whatever is switched off");

    [Fact]
    public void The_lists_name_only_groups_without_a_switch()
    {
        var unswitched = Unswitched.Select(unit => unit.Key).ToHashSet(StringComparer.Ordinal);

        AlwaysOn.Keys.Concat(NotYetSwitched.Keys).Where(key => !unswitched.Contains(key)).Order(StringComparer.Ordinal)
            .ShouldBeEmpty("These are under a switch now, or gone: take them off their list (and StillToSwitch down for each "
                           + "taken off NotYetSwitched)");
        AlwaysOn.Keys.Intersect(NotYetSwitched.Keys, StringComparer.Ordinal).ShouldBeEmpty("A group stays on or waits for its switch, not both");
    }

    [Fact]
    public void Each_group_waiting_for_its_switch_names_one_the_catalogue_has() =>
        NotYetSwitched.Where(entry => FeatureCatalog.Find(entry.Value) is null).Select(entry => entry.Key).ShouldBeEmpty();

    [Fact]
    public void The_groups_waiting_for_their_switch_only_get_fewer() =>
        NotYetSwitched.Count.ShouldBe(StillToSwitch,
            "A group put under its switch comes off NotYetSwitched, and StillToSwitch goes down with it. A new group never waits: "
            + "it gets its switch, or a reason in AlwaysOn");

    [Fact]
    public void Two_groups_without_a_switch_never_share_a_name() =>
        Unswitched.GroupBy(unit => unit.Key, StringComparer.Ordinal).Where(same => same.Count() > 1).Select(same => same.Key)
            .ShouldBeEmpty("One entry would cover both: give one a prefix of its own, or map it from a class of its own");

    [Fact]
    public void The_check_reads_switches_on_groups_and_on_the_groups_inside_them()
    {
        // A switch on a group covers the groups inside it, and a group with a switched group inside is not switched itself
        // (video consultations: ending one stays open). Read on its own, a group inside another lacks the outer prefix and
        // conventions, so the walk finds its endpoints among the outer group's; were it to miss them, the group inside
        // would pass as switched with nothing in it.
        using var app = WebApplication.CreateSlimBuilder().Build();
        var switched = app.MapGroup("/switched").RequireFeature(FeatureKeys.Dialysis);
        switched.MapGet("/", Open);
        switched.MapGroup("/inside").MapGet("/{id:guid}", Open);
        var open = app.MapGroup("/open");
        open.MapGet("/", Open);
        open.MapGroup(string.Empty).RequireFeature(FeatureKeys.Dialysis).MapPost("/{id:guid}", Open);
        app.MapGet("/alone", Open);

        Read(app).Select(unit => (unit.Key, unit.Endpoints.Count, unit.UnderASwitch)).ShouldBe(
            [
                ("ArchitectureTests.DepartmentSwitchTests /switched", 2, true),
                ("ArchitectureTests.DepartmentSwitchTests /switched/inside", 1, true),
                ("ArchitectureTests.DepartmentSwitchTests /open", 2, false),
                ("ArchitectureTests.DepartmentSwitchTests /open", 1, true),
                ("ArchitectureTests.DepartmentSwitchTests GET /alone", 1, false),
            ],
            ignoreOrder: true);
    }

    private static IResult Open() => Results.NoContent();

    private static IEnumerable<SwitchUnit> Read(IEndpointRouteBuilder app)
    {
        foreach (var source in app.DataSources)
        {
            var endpoints = source.Endpoints.OfType<RouteEndpoint>().ToList();
            if (RouteGroup.Of(source) is { } group)
            {
                foreach (var unit in group.Units(string.Empty, endpoints))
                {
                    yield return unit;
                }
            }
            else
            {
                foreach (var endpoint in endpoints)
                {
                    yield return new SwitchUnit($"{Owner([endpoint])} {Methods(endpoint)} {Route(endpoint)}", [endpoint]);
                }
            }
        }
    }

    /// <summary>"Clinical.NoteEndpoints": the module and class whose handlers these are; "-" for endpoints without one (hubs, health checks).</summary>
    private static string Owner(IEnumerable<RouteEndpoint> endpoints)
    {
        var owners = endpoints
            .Select(e => e.Metadata.GetMetadata<MethodInfo>()?.DeclaringType)
            .Where(type => type is not null)
            .Select(type =>
            {
                while (type!.DeclaringType is not null)
                {
                    type = type.DeclaringType;
                }

                var module = type.Assembly.GetName().Name!.Replace("HyFib.HealthCare360.", string.Empty, StringComparison.Ordinal)
                    .Replace("Modules.", string.Empty, StringComparison.Ordinal);
                return $"{module}.{type.Name}";
            })
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
        return owners.Count == 0 ? "-" : string.Join('+', owners);
    }

    private static string Methods(RouteEndpoint endpoint) =>
        endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods is { Count: > 0 } methods ? string.Join(',', methods) : "ANY";

    private static string Route(RouteEndpoint endpoint) => Join(string.Empty, endpoint.RoutePattern.RawText);

    private static string Join(string outer, string? inner)
    {
        var segments = $"{outer}/{inner}".Split('/', StringSplitOptions.RemoveEmptyEntries);
        return "/" + string.Join('/', segments);
    }

    /// <summary>
    /// A route group (one <c>MapGroup</c>; a group inside another is one of its own) or an endpoint mapped outside any
    /// group, by the class that maps it and its prefix or route, with the endpoints the server makes of it.
    /// </summary>
    private sealed record SwitchUnit(string Key, IReadOnlyList<RouteEndpoint> Endpoints)
    {
        /// <summary>Every endpoint of it answers 503 while a switch is off, whatever the request.</summary>
        public bool UnderASwitch => Endpoints.All(e => e.Metadata.GetOrderedMetadata<RequiresFeatureMetadata>().Any(r => r.AppliesTo is null));
    }

    /// <summary>What ASP.NET Core keeps of a <c>MapGroup</c>: its prefix, and what is mapped in it (endpoints and groups).</summary>
    private sealed class RouteGroup(RoutePattern prefix, IReadOnlyList<EndpointDataSource> sources)
    {
        private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

        public static RouteGroup? Of(EndpointDataSource source)
        {
            var type = source.GetType();
            if (type.DeclaringType != typeof(RouteGroupBuilder) || type.Name != "GroupEndpointDataSource")
            {
                return null;
            }

            var builder = (RouteGroupBuilder)Field(type, "_routeGroupBuilder").GetValue(source)!;
            return new RouteGroup(
                (RoutePattern)Field(typeof(RouteGroupBuilder), "_partialPrefix").GetValue(builder)!,
                (List<EndpointDataSource>)Field(typeof(RouteGroupBuilder), "_dataSources").GetValue(builder)!);
        }

        /// <summary>
        /// This group and the groups inside it, each with its endpoints out of <paramref name="endpoints"/>: this group's,
        /// as the server makes them, with every outer group's prefix and conventions.
        /// </summary>
        public IEnumerable<SwitchUnit> Units(string outer, IReadOnlyList<RouteEndpoint> endpoints)
        {
            var path = Join(outer, prefix.RawText);
            var inside = new List<SwitchUnit>();
            var theirs = new HashSet<RouteEndpoint>();
            foreach (var source in sources)
            {
                if (Of(source) is not { } group)
                {
                    continue;
                }

                // Read on its own, a group inside this one lacks this group's prefix and the outer conventions: its endpoints
                // are found among this group's by their handler, methods and route.
                var alone = source.Endpoints.OfType<RouteEndpoint>().ToList();
                var its = endpoints.Where(e => alone.Any(a => Same(path, a, e))).ToList();
                theirs.UnionWith(its);
                inside.AddRange(group.Units(path, its));
            }

            var own = endpoints.Where(e => !theirs.Contains(e)).ToList();
            yield return new SwitchUnit($"{Owner(own.Count > 0 ? own : endpoints)} {path}", endpoints);
            foreach (var unit in inside)
            {
                yield return unit;
            }
        }

        private static bool Same(string path, RouteEndpoint alone, RouteEndpoint composed) =>
            Equals(alone.Metadata.GetMetadata<MethodInfo>(), composed.Metadata.GetMetadata<MethodInfo>())
            && Methods(alone) == Methods(composed)
            && Route(composed) == Join(path, Route(alone));

        private static FieldInfo Field(Type type, string name) =>
            type.GetField(name, Private) ?? throw new InvalidOperationException($"{type.Name}.{name} is not there: ASP.NET Core's route groups have changed.");
    }
}
