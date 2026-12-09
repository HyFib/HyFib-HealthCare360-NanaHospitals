using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using HyFib.HealthCare360.Modules.Patients;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Localization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.ArchitectureTests;

/// <summary>
/// Review of 4 December 2026, diagnostics-03 and the pattern behind it: restricted-record checks were added endpoint by
/// endpoint, so sibling endpoints were missed (a lab result was entered, verified and reopened by a user its result sheet
/// refuses). A staff endpoint that addresses a patient's record checks that the user may open it, with one of
/// <see cref="PatientAccessGuard"/>'s <c>EnsureCanOpen…</c> checks, or is listed with why it need not
/// (<see cref="NeedsNoCheck"/>). An endpoint that does neither fails the test, and so does a listed one that now checks or
/// is gone. The 280 endpoints that did neither when the test reached main (5 December 2026) were reviewed one by one on
/// 6 December: each now checks, no longer addresses a record, or is listed with why. Those that serve a restricted patient
/// to staff who work on every patient from a list or a search, where that may be by design, are listed as left to the
/// hospital, and SECURITY.md names each (<see cref="Each_endpoint_left_to_the_hospital_is_named_in_the_security_policy"/>).
/// <para>
/// An endpoint addresses a patient's record when its route names the patient (<c>{patientId}</c>), or names a record by its
/// id, or its query string names a patient or a record by id (<c>?patientId=</c>, <c>?admissionId=</c>:
/// <see cref="QueryIds"/>), or (a change) its request names records by id, and its code reads or changes a record that is a
/// patient's: the registration (<see cref="Patient"/>) or a module's record that carries a <c>PatientId</c>. A page opened
/// by an id whose code withholds restricted patients (the guard's <c>WithheldChartsAsync</c>,
/// <c>RestrictedPatientsAsync</c>, <c>HiddenNamesAsync</c> or <c>OpenableAsync</c>) lists what that id holds, a ward's
/// patients or a bench's tubes, and keeps the lists' rule instead (SECURITY.md, Restricted records); a change made by an id
/// addresses the record all the same. The portal's and the anonymous endpoints are not staff endpoints: they answer the
/// patient, or no one, by rules of their own.
/// </para>
/// <para>
/// What an endpoint's code reads, and whether it checks, is read from the compiled code, as <see cref="PortalMessageTests"/>
/// reads messages: from the endpoint's handler, every call into HC360's code is followed (async methods, lambdas, an
/// interface call to its one implementation), and the records each module's code names are noted. An interface with
/// several implementations is not followed, nor are the records HC360's platform code names (the audit trail,
/// notifications, files), which name a patient without being their record. A check in an endpoint filter of HC360's code
/// around the handler, as the privacy requests' actions have (authz-privacy-03), is a check of the endpoint
/// (<see cref="Filters"/>): a filter given as a method or an object, or a filter class made anew for each request by
/// <c>AddEndpointFilter&lt;T&gt;()</c> or a filter factory. A filter neither reads nor withholds for it.
/// </para>
/// <para>
/// Out of its reach, and held by tests of their own: a list that names restricted patients without withholding them
/// (authz-privacy-01, the pharmacy's recall trace: StoreControlsTests), and texts sent outside an endpoint's answer
/// (diagnostics-01 and diagnostics-02, the critical-value alerts: CriticalValueNotifierTests). See
/// docs/reviews/FIXES-2026-12-05.md. Until 9 December 2026 it did not see ids in the query string either, and 28 pages read
/// a record named that way without the check or a list's withholding, the list of a patient's insurance policies
/// (<c>GET /api/v1/insurance/policies?patientId=</c>) among them; each was then decided
/// (docs/reviews/FIXES-2026-12-06-guard.md, Still open). A search by a number that is not an id (a policy's number) is
/// still out of its reach.
/// </para>
/// <para>
/// A change asked for at an endpoint and made when a second person approves it in the approvals inbox is made by the
/// approval's action (<see cref="IApprovalAction.ApplyAsync"/>), where the approver, not the one who asked, meets the record.
/// Each action is read as an endpoint's handler is. One that reads or changes a patient's record checks that the approver
/// may open it, as asking checked the one who asked, or is listed with why it need not (<see cref="ApprovalsNeedNoCheck"/>).
/// Until 9 December 2026, 28 kinds of approval did not check, approving a lab report's correction and a discharge among them,
/// and changed a restricted patient's record for an approver the record refuses (FIXES-2026-12-06-guard.md, Still open). A
/// refusal leaves the request waiting for one who may (ApprovalService.ApproveAsync).
/// </para>
/// </summary>
public sealed partial class PatientAccessGuardTests
{
    private static readonly Lazy<IReadOnlyList<Addressing>> Endpoints = new(() => Read(backwards: false));

    private static readonly Lazy<IReadOnlyList<Applying>> Approvals = new(ReadApprovals);

    [Fact]
    public void Every_approval_that_changes_a_patients_record_checks_that_the_approver_may_open_it()
    {
        // The approvals inbox makes a change asked for elsewhere when a second person approves it (IApprovalAction.ApplyAsync).
        // Asking checked that the maker may open the record; the action checks again that the approver may, and a refusal
        // leaves the request waiting for one who may (ApprovalService.ApproveAsync).
        var unchecked_ = Approvals.Value.Where(a => a.AddressesARecord && !a.Checks).Select(a => a.Kind).ToHashSet(StringComparer.Ordinal);
        var listed = ApprovalsNeedNoCheck.Keys.ToList();

        var notListed = unchecked_.Where(kind => !listed.Contains(kind, StringComparer.Ordinal)).Order(StringComparer.Ordinal).ToList();
        notListed.ShouldBeEmpty(
            "Approving these changes a patient's record, and does not check that the approver may open it. Check it with PatientAccessGuard "
            + "where the change is made (as approving a merge does), or add the kind to ApprovalsNeedNoCheck with why it need not:\n" + string.Join('\n', notListed));
        var stale = listed.Where(kind => !unchecked_.Contains(kind)).Order(StringComparer.Ordinal).ToList();
        stale.ShouldBeEmpty("Listed, but approving them now checks, no longer changes a record, or is gone; take them off the list:\n" + string.Join('\n', stale));
    }

    [Fact]
    public void Every_staff_endpoint_that_addresses_a_patients_record_checks_that_the_user_may_open_it()
    {
        var unchecked_ = Endpoints.Value.Where(e => e.AddressesARecord && !e.Checks).Select(e => e.Key).ToHashSet(StringComparer.Ordinal);
        var listed = NeedsNoCheck.Keys.ToList();

        var notListed = unchecked_.Where(key => !listed.Contains(key, StringComparer.Ordinal)).Order(StringComparer.Ordinal).ToList();
        notListed.ShouldBeEmpty(
            "These endpoints address a patient's record and do not check that the user may open it. Check it with PatientAccessGuard "
            + "before answering or changing anything (as the lab's result sheet and its changes do), or add the endpoint to NeedsNoCheck "
            + "with why it need not:\n" + string.Join('\n', notListed));
        var stale = listed.Where(key => !unchecked_.Contains(key)).Order(StringComparer.Ordinal).ToList();
        stale.ShouldBeEmpty("Listed, but they now check, no longer address a record, or are gone; take them off the list:\n" + string.Join('\n', stale));
    }

    [Fact]
    public void Each_endpoint_left_to_the_hospital_is_named_in_the_security_policy()
    {
        // Whether these should check is the hospital's to decide (SECURITY.md, section 3), so the policy names each of them in
        // its list of those left to the hospital, and names no other there.
        var policy = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "security", "SECURITY.md")).ReplaceLineEndings("\n");
        var start = policy.IndexOf("  - **Left to the hospital.**", StringComparison.Ordinal);
        start.ShouldBeGreaterThan(0, "SECURITY.md, Restricted records, has no list of the endpoints left to the hospital");
        // The list ends where the next point of Restricted records, the next topic or the next section begins.
        var end = new[] { "\n  - ", "\n- ", "\n#" }.Select(next => policy.IndexOf(next, start + 1, StringComparison.Ordinal))
            .Where(at => at > 0).DefaultIfEmpty(policy.Length).Min();
        var named = Route().Matches(policy[start..end]).Select(match => match.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        var left = NeedsNoCheck.Where(entry => entry.Value.EndsWith(Undecided, StringComparison.Ordinal)).Select(entry => entry.Key).ToHashSet(StringComparer.Ordinal);

        left.ShouldNotBeEmpty();
        left.Except(named).Order(StringComparer.Ordinal).ShouldBeEmpty("Left to the hospital (Undecided), but SECURITY.md does not name them in its list");
        named.Except(left).Order(StringComparer.Ordinal).ShouldBeEmpty("Named in SECURITY.md's list of those left to the hospital, but not listed so here");
    }

    [Fact]
    public void The_check_finds_the_guard_of_the_lab_results_and_the_records_their_endpoints_address()
    {
        // The result sheet checked before; entering, verifying, reopening and documenting a call check since diagnostics-03.
        // Were the walk to miss either the records or the check, the test above would check nothing.
        string[] results =
        [
            "GET /api/v1/lab/samples/{id:guid}/results",
            "POST /api/v1/lab/results",
            "POST /api/v1/lab/results/verify",
            "POST /api/v1/lab/results/{id:guid}/reopen",
            "POST /api/v1/lab/results/{id:guid}/critical-calls",
        ];
        foreach (var key in results)
        {
            var endpoint = Endpoints.Value.Single(e => e.Key == key);
            (endpoint.AddressesARecord, endpoint.Checks).ShouldBe((true, true), key);
        }

        // The worklist withholds restricted patients: the lists' rule.
        Endpoints.Value.Single(e => e.Key == "GET /api/v1/lab/worklist").Withholds.ShouldBeTrue();
        Endpoints.Value.Count(e => e.AddressesARecord && e.Checks).ShouldBeGreaterThan(300, "the guard was not found where it is");
    }

    [Fact]
    public void The_check_finds_the_guard_where_approving_a_merge_or_a_death_certificate_checks()
    {
        // Approving a merge and a death certificate checked before this test was written; a lab report's correction checks
        // since. Were the walk to miss the actions' records or their checks, the approvals' test above would check nothing.
        foreach (var kind in (string[])["patients.merge", "mrd.death_certificate", "clinical.er_absconded", "diagnostics.lab_amendment"])
        {
            var approval = Approvals.Value.First(a => a.Kind == kind);
            (approval.AddressesARecord, approval.Checks).ShouldBe((true, true), kind);
        }

        // A setting changed with a second administrator's approval is nobody's record.
        Approvals.Value.First(a => a.Kind == "settings.change").AddressesARecord.ShouldBeFalse();
        Approvals.Value.Count(a => a.AddressesARecord && a.Checks).ShouldBeGreaterThan(30, "the guard was not found where it is");
    }

    [Fact]
    public void The_check_finds_a_guard_in_a_filter_around_the_handler()
    {
        // The privacy requests' actions check in a filter, ForThoseWhoMayOpen (authz-privacy-03, review of 4 December 2026),
        // not in their handlers. Were the walk to miss it, they would be taken for endpoints that do not check.
        foreach (var action in (string[])["start", "verify", "assign", "notes", "corrections", "close"])
        {
            var key = $"POST /api/v1/privacy/requests/{{id:guid}}/{action}";
            var endpoint = Endpoints.Value.Single(e => e.Key == key);
            (endpoint.AddressesARecord, endpoint.Checks).ShouldBe((true, true), key);
        }
    }

    [Fact]
    public void The_check_finds_a_guard_in_a_filter_class_made_for_each_request()
    {
        // No endpoint checks in a filter class today, so the test makes its own: one handler, which does not check, behind a
        // filter class that checks and behind one that does not, each made anew for each request, by AddEndpointFilter<T>()
        // or by a filter factory's delegate (which calls it through IEndpointFilter). Were the walk to miss the class, an
        // endpoint checked this way would be taken for one that does not check; were it to take any filter for a check, one
        // that does not check would pass.
        using var app = WebApplication.CreateSlimBuilder().Build();
        app.MapPost("/class/checks/{id:guid}", Open).AddEndpointFilter<CheckingFilter>();
        app.MapPost("/class/passes/{id:guid}", Open).AddEndpointFilter<PassingFilter>();
        app.MapPost("/factory/checks/{id:guid}", Open).AddEndpointFilterFactory((_, next) => invocation =>
            ((IEndpointFilter)ActivatorUtilities.CreateInstance<CheckingFilter>(invocation.HttpContext.RequestServices)).InvokeAsync(invocation, next));
        app.MapPost("/factory/passes/{id:guid}", Open).AddEndpointFilterFactory((_, next) => invocation =>
            ((IEndpointFilter)ActivatorUtilities.CreateInstance<PassingFilter>(invocation.HttpContext.RequestServices)).InvokeAsync(invocation, next));

        // The checking filter is made with the guard, as HC360's services give it to a request.
        var code = new Code([], OursOrThisTests);
        using var scope = EndpointAuthorizationTests.App.Value.Services.CreateScope();
        var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>().ToList();
        endpoints.Count.ShouldBe(4);
        foreach (var endpoint in endpoints)
        {
            var route = endpoint.RoutePattern.RawText!;
            var handler = endpoint.Metadata.GetMetadata<MethodInfo>()!;
            code.Reach(handler).Checks.ShouldBeFalse(route);
            Filters(endpoint.RequestDelegate, handler, scope.ServiceProvider, OursOrThisTests).Any(filter => code.Reach(filter).Checks)
                .ShouldBe(route.Contains("/checks/", StringComparison.Ordinal), route);
        }
    }

    [Fact]
    public void The_check_reads_each_endpoint_alike_whichever_it_reads_first()
    {
        // What the walk learns of a method serves every endpoint that calls it. A generic method made with another type is not
        // the same method (the list a collection expression makes of ids, and the one it makes of a patient's vitals), or the
        // endpoint read first would decide what the others are found to read: the beds' actions and the report schedules were
        // taken to read a patient's vitals or visits, because a list of those made elsewhere in their module was read before.
        var differ = Read(backwards: true).ToHashSet();
        differ.SymmetricExceptWith(Endpoints.Value);
        differ.Select(e => e.Key).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ShouldBeEmpty(
            "read differently when the endpoints are read the other way round");
    }

    [Fact]
    public void The_check_sees_a_patient_or_a_record_named_by_id_in_the_query_string()
    {
        // Until 9 December 2026 the walk saw a record named in the route or in a change's body, not in the query string, so the
        // list of a patient's policies (?patientId=) went unseen (FIXES-2026-12-06-guard.md, Still open). An id the query string
        // gives, alone, in an array or in an [AsParameters] object, names a record; one the route or a header gives does not,
        // nor does a number that is not an id.
        using var app = WebApplication.CreateSlimBuilder().Build();
        app.MapGet("/one", (Guid patientId, string? search) => Results.NoContent());
        app.MapGet("/many", (Guid[] admissionIds, Guid? wardId) => Results.NoContent());
        app.MapGet("/object", ([AsParameters] ByVisit query) => Results.NoContent());
        app.MapGet("/route/{id:guid}", (Guid id, [Microsoft.AspNetCore.Mvc.FromHeader(Name = "X-Key")] Guid key) => Results.NoContent());
        app.MapGet("/number", (string policyNumber, int page) => Results.NoContent());
        var found = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>().ToDictionary(
            endpoint => endpoint.RoutePattern.RawText!,
            endpoint => QueryIds(endpoint.Metadata.GetMetadata<MethodInfo>()!, endpoint.RoutePattern.Parameters.Select(p => p.Name)));
        found["/one"].ShouldBe(["patientId"]);
        found["/many"].ShouldBe(["admissionIds", "wardId"]);
        found["/object"].ShouldBe(["VisitId"]);
        found["/route/{id:guid}"].ShouldBeEmpty();
        found["/number"].ShouldBeEmpty();

        // In the app: the list of a patient's policies addresses the patient; the pharmacy's issues to the wards, opened by
        // ?patientId= too, withhold restricted patients and keep the lists' rule.
        Endpoints.Value.Single(e => e.Key == "GET /api/v1/insurance/policies/").AddressesARecord.ShouldBeTrue();
        var issues = Endpoints.Value.Single(e => e.Key == "GET /api/v1/pharmacy/ip-issues");
        (issues.AddressesARecord, issues.Withholds).ShouldBe((false, true));
    }

    private static IResult Open(Guid id) => Results.NoContent();

    private sealed record ByVisit(Guid VisitId, string? Search);

    /// <summary>An endpoint as SECURITY.md names it, in code: <c>`POST /api/v1/visits/`</c>.</summary>
    [GeneratedRegex(@"`((?:GET|POST|PUT|PATCH|DELETE) /api/[^`\s]+)`")]
    private static partial Regex Route();

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "HyFib.HealthCare360.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The repository root (HyFib.HealthCare360.slnx) was not found above the test's folder.");
    }

    /// <summary>HC360's code, and this test's own handler and filters, which stand for it in the self-test.</summary>
    private static bool OursOrThisTests(Type? type)
    {
        for (var outer = type; outer is not null; outer = outer.DeclaringType)
        {
            if (outer == typeof(PatientAccessGuardTests))
            {
                return true;
            }
        }

        return Code.IsOurs(type);
    }

    /// <summary>A filter class that checks, as one around a patient's endpoint would: the record it names opened with the guard.</summary>
    private sealed class CheckingFilter(PatientAccessGuard guard) : IEndpointFilter
    {
        async ValueTask<object?> IEndpointFilter.InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
            (await guard.EnsureCanOpenAsync(context.GetArgument<Guid>(0), context.HttpContext.RequestAborted)).IsSuccess
                ? await next(context)
                : Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    /// <summary>A filter class that checks nothing.</summary>
    private sealed class PassingFilter : IEndpointFilter
    {
        ValueTask<object?> IEndpointFilter.InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) => next(context);
    }

    /// <summary>An endpoint (one HTTP method of it), whether it addresses a patient's record, checks, or withholds.</summary>
    private sealed record Addressing(string Key, bool AddressesARecord, bool Checks, bool Withholds);

    /// <summary>An approval's kind of change, whether making it addresses a patient's record, and whether it checks.</summary>
    private sealed record Applying(string Kind, bool AddressesARecord, bool Checks);

    /// <summary>The types of a patient's record: the registration (<see cref="Patient"/>) and a module's record that carries a <c>PatientId</c>.</summary>
    private static HashSet<Type> Records(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        return
        [
            .. scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Model.GetEntityTypes()
                .Where(e => e.ClrType == typeof(Patient) || (e.FindProperty("PatientId") is not null && Code.IsModule(e.ClrType)))
                .Select(e => e.ClrType),
        ];
    }

    /// <summary>
    /// Each approval action's change, read from its <see cref="IApprovalAction.ApplyAsync"/> as an endpoint's handler is read. A
    /// request names its record by id (in its payload and its subject), so a change that reads a patient's record addresses it.
    /// </summary>
    private static IReadOnlyList<Applying> ReadApprovals()
    {
        var app = EndpointAuthorizationTests.App.Value;
        var code = new Code(Records(app.Services), Code.IsOurs);
        var apply = typeof(IApprovalAction).GetMethod(nameof(IApprovalAction.ApplyAsync))!;
        var found = new List<Applying>();
        using var scope = app.Services.CreateScope();
        foreach (var action in scope.ServiceProvider.GetServices<IApprovalAction>())
        {
            var map = action.GetType().GetInterfaceMap(typeof(IApprovalAction));
            var reach = code.Reach(map.TargetMethods[Array.IndexOf(map.InterfaceMethods, apply)]);
            found.Add(new Applying(action.Kind, reach.Reads, reach.Checks));
        }

        return found;
    }

    /// <param name="backwards">Read the endpoints in the reverse order: what is found must not depend on it.</param>
    private static IReadOnlyList<Addressing> Read(bool backwards)
    {
        var app = EndpointAuthorizationTests.App.Value;
        var code = new Code(Records(app.Services), Code.IsOurs);
        var portalPolicy = PermissionPolicyProvider.Prefix + PatientsPermissions.Portal;
        var found = new List<Addressing>();
        using var filters = app.Services.CreateScope();
        var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>().ToList();
        if (backwards)
        {
            endpoints.Reverse();
        }

        foreach (var endpoint in endpoints)
        {
            var route = "/" + (endpoint.RoutePattern.RawText ?? string.Empty).TrimStart('/');
            if (endpoint.Metadata.GetMetadata<MethodInfo>() is not { } handler
                || endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null
                || RequestLanguageMiddleware.PatientPathPrefixes.Any(prefix => route.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                || endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(a => a.Policy == portalPolicy))
            {
                continue;
            }

            var reach = code.Reach(handler);
            var checks = reach.Checks || Filters(endpoint.RequestDelegate, handler, filters.ServiceProvider, Code.IsOurs).Any(filter => code.Reach(filter).Checks);
            var guids = handler.GetParameters().Where(p => (Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType) == typeof(Guid))
                .Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var namesPatient = endpoint.RoutePattern.Parameters.Any(p => p.Name.Equals("patientId", StringComparison.OrdinalIgnoreCase));
            var namesRecord = endpoint.RoutePattern.Parameters.Any(p => guids.Contains(p.Name) || p.ParameterPolicies.Any(policy => policy.Content == "guid"))
                || QueryIds(handler, endpoint.RoutePattern.Parameters.Select(p => p.Name)).Count > 0;
            var body = endpoint.Metadata.GetMetadata<IAcceptsMetadata>()?.RequestType;
            var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods is { Count: > 0 } named ? named : ["ANY"];
            foreach (var method in methods)
            {
                // A change made to a record by its id addresses it, whatever names its answer or its messages withhold; a page
                // opened by an id that withholds restricted patients is a list of what that id holds (a ward's, a bench's).
                var addresses = namesPatient || (reach.Reads && (method is "GET" or "HEAD"
                    ? namesRecord && !reach.Withholds
                    : namesRecord || (body is not null && NamesRecords(body, 0))));
                found.Add(new Addressing($"{method} {route}", addresses, checks, reach.Withholds));
            }
        }

        return found;
    }

    /// <summary>
    /// The endpoint filters of HC360's code around <paramref name="handler"/>, as methods: a filter given as a method or a
    /// lambda (<c>AddEndpointFilter(ForThoseWhoMayOpen)</c>), and the <c>InvokeAsync</c> of one given as an object. ASP.NET Core
    /// composes an endpoint's filters into its request delegate, so they are found in what that delegate holds: the delegates
    /// and closures it captures, and theirs. A filter class made anew for each request is found too. By
    /// <c>AddEndpointFilter&lt;T&gt;()</c>, the delegate holds only the factory that makes it, which is asked here to make
    /// one, with <paramref name="services"/>, to learn its class. By a filter factory's own delegate, the class is named in
    /// that delegate's code, where <see cref="Code"/> follows it.
    /// </summary>
    /// <param name="ours">Whether a type is HC360's code: <see cref="Code.IsOurs"/>, but for the self-test's own filters.</param>
    private static List<MethodBase> Filters(RequestDelegate? requestDelegate, MethodInfo handler, IServiceProvider services, Func<Type?, bool> ours)
    {
        var found = new List<MethodBase>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var held = new Stack<(object? Value, int Depth)>([(requestDelegate, 0)]);
        while (held.TryPop(out var next))
        {
            if (next.Value is not { } value || next.Depth > 32 || !seen.Add(value))
            {
                continue;
            }

            switch (value)
            {
                case Delegate factory when factory is ObjectFactory
                    || (factory.GetType() is { IsGenericType: true } made && made.GetGenericTypeDefinition() == typeof(ObjectFactory<>)):
                    // The factory AddEndpointFilter<T>() made: its code is generated at run time and cannot be read, so it
                    // makes a filter here, as it would for a request, and the filter is read as one held.
                    held.Push((Make(factory, handler, services), next.Depth + 1));
                    break;
                case Delegate call:
                    if (call.Method != handler && ours(call.Method.DeclaringType))
                    {
                        found.Add(call.Method);
                    }

                    held.Push((call.Target, next.Depth + 1));
                    foreach (var part in call.GetInvocationList().Where(part => !ReferenceEquals(part, call)))
                    {
                        held.Push((part, next.Depth + 1));
                    }

                    break;
                case IEndpointFilter filter when ours(filter.GetType()):
                    var map = filter.GetType().GetInterfaceMap(typeof(IEndpointFilter));
                    found.AddRange(map.TargetMethods);
                    break;
                case Array items:
                    foreach (var item in items)
                    {
                        held.Push((item, next.Depth + 1));
                    }

                    break;
                default:
                    var type = value.GetType();
                    if (!type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) && type.FullName != "System.Runtime.CompilerServices.Closure")
                    {
                        break;
                    }

                    for (var declaring = type; declaring is not null && declaring != typeof(object); declaring = declaring.BaseType)
                    {
                        foreach (var field in declaring.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                        {
                            if (!field.FieldType.IsPrimitive && field.FieldType != typeof(string))
                            {
                                held.Push((field.GetValue(value), next.Depth + 1));
                            }
                        }
                    }

                    break;
            }
        }

        return found;
    }

    /// <summary>
    /// The filter a factory of <c>AddEndpointFilter&lt;T&gt;()</c> makes for a request, made with the services a request would
    /// have and the endpoint's context (which a filter may take in its constructor). A filter that cannot be made here fails
    /// the test rather than being passed over, as it might be the endpoint's check.
    /// </summary>
    private static object? Make(Delegate factory, MethodInfo handler, IServiceProvider services)
    {
        var context = new EndpointFilterFactoryContext { MethodInfo = handler, ApplicationServices = services };
        try
        {
            return factory.DynamicInvoke(services, new object?[] { context });
        }
        catch (TargetInvocationException e)
        {
            throw new InvalidOperationException(
                $"The filter made for each request around {handler.DeclaringType}.{handler.Name} could not be made, so whether it checks is unknown.",
                e.InnerException ?? e);
        }
    }

    /// <summary>
    /// The ids <paramref name="handler"/> takes from the query string, by name: each <see cref="Guid"/>, or array of them, that
    /// the route does not name and nothing else gives (a body, a form, a header, the services), as minimal APIs bind such a
    /// parameter from the query string; and those of an <c>[AsParameters]</c> object alike. A patient's id there
    /// (<c>?patientId=</c>) names the patient as a record's id names the record: a page that withholds restricted patients
    /// keeps the lists' rule, as one opened by an id in its route does.
    /// </summary>
    private static List<string> QueryIds(MethodInfo handler, IEnumerable<string> route)
    {
        var named = route.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = new List<string>();
        foreach (var parameter in handler.GetParameters())
        {
            if (parameter.IsDefined(typeof(AsParametersAttribute), inherit: false))
            {
                found.AddRange(parameter.ParameterType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(property => IsQueryId(property.Name, property.PropertyType, property, named)).Select(property => property.Name));
            }
            else if (parameter.Name is { } name && IsQueryId(name, parameter.ParameterType, parameter, named))
            {
                found.Add(name);
            }
        }

        return found;
    }

    private static bool IsQueryId(string name, Type type, ICustomAttributeProvider member, HashSet<string> route)
    {
        var value = Nullable.GetUnderlyingType(type) ?? type;
        if (value.IsArray)
        {
            value = value.GetElementType()!;
            value = Nullable.GetUnderlyingType(value) ?? value;
        }

        return value == typeof(Guid) && !route.Contains(name) && !member.GetCustomAttributes(inherit: true).Any(attribute =>
            attribute is IFromRouteMetadata or IFromBodyMetadata or IFromFormMetadata or IFromHeaderMetadata or IFromServiceMetadata or FromKeyedServicesAttribute);
    }

    /// <summary>Whether a request names records by id: a <see cref="Guid"/> "…Id", a list of "…Ids", or items that do.</summary>
    private static bool NamesRecords(Type type, int depth)
    {
        if (depth > 3 || type == typeof(string) || type.Namespace?.StartsWith("HyFib.", StringComparison.Ordinal) != true)
        {
            return false;
        }

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var value = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (value == typeof(Guid) && property.Name.EndsWith("Id", StringComparison.Ordinal))
            {
                return true;
            }

            if (value.IsGenericType && typeof(System.Collections.IEnumerable).IsAssignableFrom(value) && value.GetGenericArguments() is [var item]
                && ((item == typeof(Guid) && property.Name.EndsWith("Ids", StringComparison.Ordinal)) || NamesRecords(item, depth + 1)))
            {
                return true;
            }

            if (value.IsClass && NamesRecords(value, depth + 1))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// HC360's compiled code, each method read once: the methods it calls, and whether it names a patient's record, checks
    /// that the user may open one, or withholds restricted patients from a list. A method that names a filter class
    /// (<see cref="IEndpointFilter"/>) of HC360's code, by making one or by its type, is taken to call its <c>InvokeAsync</c>:
    /// that is how a filter factory's delegate makes a filter for each request, and it may call it through the interface.
    /// </summary>
    /// <param name="records">The types of a patient's record.</param>
    /// <param name="ours">Whether a type is HC360's code, whose calls are followed: <see cref="IsOurs"/>, but for the self-test's own filters.</param>
    private sealed class Code(HashSet<Type> records, Func<Type?, bool> ours)
    {
        private const int Depth = 12;
        private static readonly OpCode[] OneByte = new OpCode[0x100];
        private static readonly OpCode[] TwoByte = new OpCode[0x100];
        private static readonly string[] Withholding = ["WithheldChartsAsync", "RestrictedPatientsAsync", "HiddenNamesAsync", "OpenableAsync"];
        private readonly Dictionary<Made, Facts> _facts = [];
        private readonly Lazy<ILookup<Type, Type>> _implementations = new(Implementations);

        static Code()
        {
            foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                var code = (OpCode)field.GetValue(null)!;
                var value = unchecked((ushort)code.Value);
                if (code.Size == 1)
                {
                    OneByte[value] = code;
                }
                else
                {
                    TwoByte[value & 0xFF] = code;
                }
            }
        }

        public static bool IsModule(Type type) => type.Assembly.GetName().Name?.StartsWith("HyFib.HealthCare360.Modules.", StringComparison.Ordinal) == true;

        public static bool IsOurs(Type? type) =>
            type?.Assembly.GetName().Name is { } name && name.StartsWith("HyFib.HealthCare360.", StringComparison.Ordinal) && !name.EndsWith("Tests", StringComparison.Ordinal);

        public (bool Reads, bool Checks, bool Withholds) Reach(MethodBase handler)
        {
            var (reads, checks, withholds) = (false, false, false);
            var seen = new HashSet<Made>();
            var queue = new Queue<(MethodBase Method, int Depth)>([(handler, 0)]);
            while (queue.TryDequeue(out var next))
            {
                if (next.Depth > Depth || !seen.Add(Made.Of(next.Method)))
                {
                    continue;
                }

                var facts = FactsOf(next.Method);
                (reads, checks, withholds) = (reads || facts.Reads, checks || facts.Checks, withholds || facts.Withholds);
                foreach (var callee in facts.Calls)
                {
                    queue.Enqueue((callee, next.Depth + 1));
                }
            }

            return (reads, checks, withholds);
        }

        private Facts FactsOf(MethodBase method)
        {
            if (_facts.TryGetValue(Made.Of(method), out var known))
            {
                return known;
            }

            var facts = method.DeclaringType == typeof(PatientAccessGuard) && method.Name.Contains("EnsureCanOpen", StringComparison.Ordinal) ? new Facts([], false, true, false)
                : method.DeclaringType == typeof(PatientAccessGuard) && Withholding.Contains(method.Name) ? new Facts([], false, false, true)
                : Read(method);
            _facts[Made.Of(method)] = facts;
            return facts;
        }

        private Facts Read(MethodBase method)
        {
            var calls = new List<MethodBase>();
            if (method.GetCustomAttribute<StateMachineAttribute>() is { } machine
                && machine.StateMachineType.GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) is { } moveNext)
            {
                calls.Add(moveNext);
            }

            byte[]? il;
            try
            {
                il = method.GetMethodBody()?.GetILAsByteArray();
            }
            catch (InvalidOperationException)
            {
                il = null;
            }

            var reads = false;
            var notes = method.DeclaringType is { } declaring && IsModule(declaring);
            var typeArguments = method.DeclaringType is { IsGenericType: true } generic ? generic.GetGenericArguments() : null;
            var methodArguments = method.IsGenericMethod ? method.GetGenericArguments() : null;
            for (var at = 0; il is not null && at < il.Length;)
            {
                var code = il[at] == 0xFE ? TwoByte[il[at + 1]] : OneByte[il[at]];
                at += code.Size;
                switch (code.OperandType)
                {
                    case OperandType.InlineMethod or OperandType.InlineTok or OperandType.InlineType or OperandType.InlineField:
                        MemberInfo? member;
                        try
                        {
                            member = method.Module.ResolveMember(BitConverter.ToInt32(il, at), typeArguments, methodArguments);
                        }
                        catch (Exception e) when (e is ArgumentException or BadImageFormatException)
                        {
                            // A member of a generic instantiation this reading cannot resolve: framework code here.
                            member = null;
                        }

                        reads |= notes && Names(member);
                        if (member is MethodBase callee && ours(callee.DeclaringType))
                        {
                            calls.Add(callee);
                            calls.AddRange(ImplementationOf(callee));
                        }

                        calls.AddRange(FiltersNamed(member));

                        at += 4;
                        break;
                    case OperandType.InlineSwitch:
                        at += 4 + (4 * BitConverter.ToInt32(il, at));
                        break;
                    case OperandType.InlineNone:
                        break;
                    case OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar:
                        at += 1;
                        break;
                    case OperandType.InlineVar:
                        at += 2;
                        break;
                    case OperandType.InlineI8 or OperandType.InlineR:
                        at += 8;
                        break;
                    default:
                        at += 4;
                        break;
                }
            }

            return new Facts(calls, reads, false, false);
        }

        /// <summary>Whether a member the code uses names a patient's record: the type, a member of it, or a generic over it.</summary>
        private bool Names(MemberInfo? member) => member switch
        {
            Type type => NamesType(type),
            MethodBase method => (method.DeclaringType is { } declaring && NamesType(declaring)) || (method.IsGenericMethod && method.GetGenericArguments().Any(NamesType)),
            FieldInfo field => field.DeclaringType is { } declaring && NamesType(declaring),
            _ => false,
        };

        private bool NamesType(Type type) =>
            records.Contains(type)
            || (type.IsGenericType && type.GetGenericArguments().Any(NamesType))
            || (type.HasElementType && NamesType(type.GetElementType()!));

        /// <summary>
        /// The <c>InvokeAsync</c> of each filter class of HC360's code a member names: a constructor's class (<c>new</c>), a
        /// generic method's type arguments (<c>ActivatorUtilities.CreateInstance&lt;T&gt;</c>), or a type (<c>typeof</c>).
        /// </summary>
        private IEnumerable<MethodBase> FiltersNamed(MemberInfo? member)
        {
            var named = new List<Type>();
            if (member is Type type)
            {
                named.Add(type);
            }
            else if (member is MethodBase method)
            {
                if (method.DeclaringType is { } declaring)
                {
                    named.Add(declaring);
                }

                if (method.IsGenericMethod)
                {
                    named.AddRange(method.GetGenericArguments());
                }
            }

            foreach (var filter in named.Where(t => t is { IsInterface: false, IsAbstract: false } && typeof(IEndpointFilter).IsAssignableFrom(t) && ours(t)))
            {
                InterfaceMapping map;
                try
                {
                    map = filter.GetInterfaceMap(typeof(IEndpointFilter));
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or NotSupportedException)
                {
                    continue;
                }

                foreach (var invoke in map.TargetMethods)
                {
                    yield return invoke;
                }
            }
        }

        /// <summary>For a call of an interface method: the method of its one implementation in HC360 (the guard's own, always).</summary>
        private IEnumerable<MethodBase> ImplementationOf(MethodBase callee)
        {
            if (callee is not MethodInfo { IsVirtual: true } method || method.DeclaringType is not { IsInterface: true } contract)
            {
                return [];
            }

            var definition = contract.IsGenericType ? contract.GetGenericTypeDefinition() : contract;
            var types = _implementations.Value[definition].ToList();
            if (types.Count != 1 && !types.Contains(typeof(PatientAccessGuard)))
            {
                return [];
            }

            var targets = new List<MethodBase>();
            foreach (var type in types.Where(t => types.Count == 1 || t == typeof(PatientAccessGuard)))
            {
                foreach (var implemented in type.GetInterfaces().Where(i => (i.IsGenericType ? i.GetGenericTypeDefinition() : i) == definition))
                {
                    InterfaceMapping map;
                    try
                    {
                        map = type.GetInterfaceMap(implemented);
                    }
                    catch (ArgumentException)
                    {
                        continue;
                    }

                    targets.AddRange(map.InterfaceMethods.Select((m, i) => (m, i))
                        .Where(pair => pair.m.MetadataToken == method.MetadataToken && map.TargetMethods[pair.i].DeclaringType == type)
                        .Select(pair => (MethodBase)map.TargetMethods[pair.i]));
                }
            }

            return targets;
        }

        /// <summary>HC360's classes by the interfaces they implement (generic interfaces by their definition).</summary>
        private static ILookup<Type, Type> Implementations()
        {
            var types = new List<Type>();
            foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory, "HyFib.HealthCare360.*.dll"))
            {
                if (Path.GetFileNameWithoutExtension(file).EndsWith("Tests", StringComparison.Ordinal))
                {
                    continue;
                }

                try
                {
                    types.AddRange(Assembly.Load(AssemblyName.GetAssemblyName(file)).GetTypes());
                }
                catch (ReflectionTypeLoadException partial)
                {
                    types.AddRange(partial.Types.OfType<Type>());
                }
                catch (BadImageFormatException)
                {
                    // Not a .NET assembly.
                }
            }

            return types.Where(t => t is { IsInterface: false, IsAbstract: false })
                .SelectMany(t => t.GetInterfaces().Select(i => (Contract: i.IsGenericType ? i.GetGenericTypeDefinition() : i, Type: t)))
                .Distinct()
                .ToLookup(pair => pair.Contract, pair => pair.Type);
        }

        private sealed record Facts(List<MethodBase> Calls, bool Reads, bool Checks, bool Withholds);

        /// <summary>
        /// A method as the walk tells methods apart: its definition and the generic arguments it is made with. What a generic
        /// method's code names depends on them (a list made of a patient's records, or of ids), so one made with another type
        /// is read anew rather than taken for the one met first.
        /// </summary>
        private readonly record struct Made(Module Module, int Token, string Arguments)
        {
            public static Made Of(MethodBase method) => new(method.Module, method.MetadataToken, string.Join(',',
                (method.DeclaringType is { IsGenericType: true } type ? type.GetGenericArguments() : Type.EmptyTypes)
                .Concat(method.IsGenericMethod ? method.GetGenericArguments() : Type.EmptyTypes)
                .Select(argument => argument.AssemblyQualifiedName ?? argument.ToString())));
        }
    }
}
