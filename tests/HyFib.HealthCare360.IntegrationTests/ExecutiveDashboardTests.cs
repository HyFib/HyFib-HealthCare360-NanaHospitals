using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Analytics;
using HyFib.HealthCare360.Modules.Analytics.Features.Executive;
using HyFib.HealthCare360.Modules.Analytics.Features.Reports;
using HyFib.HealthCare360.Modules.Analytics.Reports;
using HyFib.HealthCare360.Modules.Analytics.Services;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Http;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OtpNet;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The executive dashboard from outside the hospital, over the real API and database. Its address is published to the
/// internet, so it signs in only accounts given the dashboard, with an authenticator code every time, and answers with the
/// hospital's headline figures, the reports that name no patient and the monthly report, each to whom it was given, and
/// nothing else. Its sessions and the staff app's do not work in each other's place, and
/// nobody outside can try, or lock, the account of someone who is not given it. Each test uses accounts of its own, and its
/// visitors' addresses are named in the tunnel's header, as cloudflared names them.
/// </summary>
public sealed class ExecutiveDashboardTests(HospitalServer server)
{
    private const string Login = "/api/v1/auth/login";
    private const string Mfa = "/api/v1/auth/mfa";
    private const string Refresh = "/api/v1/auth/refresh";
    private const string Me = "/api/v1/auth/me";
    private const string Kpis = "/api/v1/executive/kpis?from=2019-02-01&to=2019-02-28";
    private const string StaffKpis = "/api/v1/analytics/kpis?from=2019-02-01&to=2019-02-28";

    private static int _addresses;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Someone_given_the_dashboard_signs_in_with_a_code_and_reads_the_figures_they_see_at_the_hospital()
    {
        var (name, atHospital, _) = await LeaderAsync();

        // Two-step verification is set up at the hospital: out here the password alone gets no further.
        var visitor = Visitor();
        using (var refused = await LogInAsync(visitor, name, server.Password))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await CodeOfAsync(refused)).ShouldBe("auth.executive_mfa_required");
            refused.Headers.Contains("Set-Cookie").ShouldBeFalse();
        }

        var secret = await SetUpCodesAsync(atHospital);
        using (var signedIn = await SignInAsync(visitor, name, secret))
        {
            var result = await ApiClient.ReadAsync<AuthResult>(signedIn, HttpMethod.Post, Mfa);
            result.Restriction.ShouldBeNull();
            result.IdleMinutes.ShouldBe(15);
            result.DraftKey.ShouldBeNull("the dashboard keeps no drafts, and its computers and phones are outside the hospital");
            var cookie = signedIn.Headers.GetValues("Set-Cookie").ShouldHaveSingleItem();
            cookie.ShouldStartWith("hc360_ert=");
            foreach (var attribute in new[] { "httponly", "secure", "samesite=strict", "path=/api/v1/auth" })
            {
                cookie.ShouldContain(attribute, Case.Insensitive);
            }

            Use(visitor, result.AccessToken);
        }

        (await visitor.GetAsync<AuthUser>(Me)).UserName.ShouldBe(name);
        var facilities = await visitor.GetAsync<ExecutiveFacilitiesDto>("/api/v1/executive/facilities");
        facilities.Facilities.ShouldContain(f => f.Id == facilities.CurrentFacilityId);

        // The figures the staff app shows the same person, and no more: this one reads no finance reports.
        var outside = await visitor.GetAsync<KpiSet>(Kpis);
        var inside = await atHospital.GetAsync<KpiSet>(StaffKpis);
        outside.Kpis.Select(k => (k.Key, k.Value)).ShouldBe(inside.Kpis.Select(k => (k.Key, k.Value)));
        outside.Kpis.Select(k => k.Key).ShouldContain("opVisits");
        outside.Kpis.Select(k => k.Key).ShouldNotContain("revenue");
    }

    [Fact]
    public async Task Its_sessions_and_the_staff_apps_do_not_work_in_each_others_place()
    {
        // The session that turns codes on is the one that stays: turning them on ends the account's others.
        var (name, _, _) = await LeaderAsync();
        var (atHospital, staffCookie) = await server.SignInNewSessionAsync(name);
        var secret = await SetUpCodesAsync(atHospital);
        var visitor = Visitor();
        var staffApp = server.Anonymous(ownAddress: true);

        // A sign-in begun on one address is not finished on the other, whatever the code.
        var begunOutside = await StartAsync(visitor, name);
        var begunAtHospital = await StartAsync(staffApp, name);
        foreach (var (client, challenge) in new[] { (staffApp, begunOutside), (visitor, begunAtHospital) })
        {
            using var crossed = await client.SendRawAsync(HttpMethod.Post, Mfa, new MfaVerifyRequest(challenge, NextCode(secret)));
            crossed.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await CodeOfAsync(crossed)).ShouldBe("auth.challenge_expired");
        }

        string executiveCookie;
        using (var signedIn = await visitor.SendRawAsync(HttpMethod.Post, Mfa, new MfaVerifyRequest(begunOutside, NextCode(secret))))
        {
            Use(visitor, (await ApiClient.ReadAsync<AuthResult>(signedIn, HttpMethod.Post, Mfa)).AccessToken);
            executiveCookie = HospitalServer.ExecutiveRefreshCookieOf(signedIn).ShouldNotBeNull();
            HospitalServer.RefreshCookieOf(signedIn).ShouldBeNull();
        }

        // The dashboard's token reaches nothing on the hospital network, and a staff token nothing from the internet.
        await ShowsAsync(visitor, Kpis, HttpStatusCode.OK);
        foreach (var path in new[] { Me, StaffKpis })
        {
            await ShowsAsync(server.OnStaffAddress(visitor), path, HttpStatusCode.Unauthorized);
        }

        var staffTokenOutside = Visitor();
        staffTokenOutside.Http.DefaultRequestHeaders.Authorization = atHospital.Http.DefaultRequestHeaders.Authorization;
        await ShowsAsync(atHospital, Me, HttpStatusCode.OK);
        foreach (var path in new[] { Me, Kpis })
        {
            await ShowsAsync(staffTokenOutside, path, HttpStatusCode.Unauthorized);
        }

        // Browsers send a host's cookies to every port of it: each address reads its own app's and leaves the other's alone.
        await RenewsAsync(staffApp, executiveCookie, HttpStatusCode.Unauthorized);
        await RenewsAsync(Visitor(), staffCookie, HttpStatusCode.Unauthorized);
        using (var signOut = await PostWithCookieAsync(Visitor(), "/api/v1/auth/logout", staffCookie))
        {
            signOut.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        await RenewsAsync(staffApp, staffCookie, HttpStatusCode.OK);
        await RenewsAsync(Visitor(), executiveCookie, HttpStatusCode.OK);
    }

    [Fact]
    public async Task An_account_not_given_the_dashboard_can_be_neither_tried_nor_locked_from_outside()
    {
        var name = "it-exec-nurse-" + Suffix();
        await server.CreateStaffAccountAsync(name, SystemRoles.Nurse);

        // The right password, a wrong one and a name nobody has are answered alike: no answer says which. A Super Admin may do
        // everything at the hospital, and still signs in out here only if given the dashboard by name.
        var answers = new List<string>();
        foreach (var (userName, password) in new[]
                 {
                     (name, server.Password), (name, "not-the-password"), ("it-nobody-" + Suffix(), server.Password),
                     (HospitalServer.Users.Admin, server.Password),
                 })
        {
            using var refused = await LogInAsync(Visitor(), userName, password);
            refused.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            refused.Headers.Contains("Set-Cookie").ShouldBeFalse();
            var problem = await ProblemAsync(refused);
            answers.Add($"{problem.GetProperty("code")} {problem.GetProperty("title")} {(problem.TryGetProperty("detail", out var detail) ? detail : default)}");
        }

        answers.Distinct().ShouldHaveSingleItem().ShouldStartWith("auth.invalid_credentials");

        // More wrong passwords than would lock an account at the hospital: the nurse goes on working there.
        for (var i = 0; i < 8; i++)
        {
            using var refused = await LogInAsync(Visitor(), name, "not-the-password");
            refused.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        var nurse = await UserAsync(name);
        (nurse.FailedLoginCount, nurse.LockoutEndsAt).ShouldBe((0, null));
        (await server.SignInNewSessionAsync(name)).RefreshCookie.ShouldNotBeNullOrEmpty();
        (await AuditAsync(nurse.Id, "auth.login_failed")).ShouldBeEmpty();
        var refusals = await AuditAsync(nurse.Id, "auth.executive_refused");
        refusals.Count.ShouldBe(10);
        refusals.ShouldAllBe(e => e.Severity == AuditSeverity.Warning);
        refusals.Select(e => e.IpAddress).Distinct().Count().ShouldBe(10, "the audit trail names each visitor's address, not the tunnel's");
    }

    [Fact]
    public async Task Wrong_passwords_from_outside_lock_the_account_of_someone_given_the_dashboard()
    {
        var (name, atHospital, _) = await LeaderAsync();
        await SetUpCodesAsync(atHospital);

        for (var i = 0; i < 5; i++)
        {
            using var wrong = await LogInAsync(Visitor(), name, "not-the-password");
            wrong.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        var user = await UserAsync(name);
        user.FailedLoginCount.ShouldBe(5);
        user.LockoutEndsAt.ShouldNotBeNull().ShouldBeGreaterThan(DateTimeOffset.UtcNow);
        using var locked = await LogInAsync(Visitor(), name, server.Password);
        locked.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Each_visitor_has_sign_in_attempts_of_their_own_though_all_come_through_the_tunnel()
    {
        // Every request reaches the server from the tunnel agent beside it. One visitor uses up the minute's attempts;
        // another still signs in.
        var guesser = Visitor();
        var answers = new List<HttpStatusCode>();
        for (var i = 0; i < 11; i++)
        {
            using var answer = await LogInAsync(guesser, "it-nobody-" + Suffix(), "not-the-password");
            answers.Add(answer.StatusCode);
        }

        answers.Count(a => a == HttpStatusCode.TooManyRequests).ShouldBeGreaterThanOrEqualTo(1);
        using var other = await LogInAsync(Visitor(), "it-nobody-" + Suffix(), "not-the-password");
        other.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_session_ends_once_the_dashboard_is_taken_away()
    {
        var (name, atHospital, role) = await LeaderAsync();
        var secret = await SetUpCodesAsync(atHospital);
        var visitor = Visitor();
        string cookie;
        using (var signedIn = await SignInAsync(visitor, name, secret))
        {
            Use(visitor, (await ApiClient.ReadAsync<AuthResult>(signedIn, HttpMethod.Post, Mfa)).AccessToken);
            cookie = HospitalServer.ExecutiveRefreshCookieOf(signedIn).ShouldNotBeNull();
        }

        await ShowsAsync(visitor, Kpis, HttpStatusCode.OK);
        cookie = await RenewsAsync(visitor, cookie, HttpStatusCode.OK);

        // Their role keeps its reports and gives the dashboard no more: the figures stop at once, and the session ends when
        // it is next renewed. At the hospital they carry on.
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var shown = await admin.GetAsync<RoleDetail>($"/api/v1/admin/roles/{role.Id}");
        await server.UpdateAndApproveAsync(admin, $"/api/v1/admin/roles/{role.Id}",
            new SaveRoleRequest(shown.Name, shown.Description, [AnalyticsPermissions.ExecutiveReports, AnalyticsPermissions.MisRead], shown.Version));

        await ShowsAsync(visitor, Kpis, HttpStatusCode.Forbidden);
        await RenewsAsync(visitor, cookie, HttpStatusCode.Unauthorized);
        await ShowsAsync(visitor, Me, HttpStatusCode.Unauthorized);
        await ShowsAsync(atHospital, StaffKpis, HttpStatusCode.OK);

        var user = await UserAsync(name);
        (await AuditAsync(user.Id, "auth.executive_session_ended")).ShouldHaveSingleItem();
        await using var scope = server.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<UserSession>().AsNoTracking()
                .Where(s => s.UserId == user.Id && s.ClientType == AuthService.ExecutiveClient).Select(s => s.RevokedReason).ToListAsync(Ct))
            .ShouldBe(["executive_not_allowed"]);
    }

    [Fact]
    public async Task A_session_nobody_uses_ends_though_its_page_goes_on_reading_the_figures()
    {
        var (name, visitor, cookie) = await LeaderAtDashboardAsync();

        // A page left open reads the figures again every five minutes and renews its session for them, and says each time
        // how long nobody has used it. A staff screen would have locked by now; this one does not lock.
        cookie = await RenewsAsync(visitor, cookie, HttpStatusCode.OK, unused: await UnusedForAsync(name, minutes: 14));
        await ShowsAsync(visitor, Kpis, HttpStatusCode.OK);

        // It ends instead, and the token the page still holds shows nothing more.
        await RenewsAsync(visitor, cookie, HttpStatusCode.Unauthorized, unused: await UnusedForAsync(name, minutes: 16));
        await ShowsAsync(visitor, Kpis, HttpStatusCode.Unauthorized);
        (await AuditAsync((await UserAsync(name)).Id, "auth.session_idle_ended")).ShouldHaveSingleItem()
            .Summary.ShouldBe("Session ended after 15 minutes without use (executive)");
    }

    [Fact]
    public async Task A_page_that_slept_does_not_bring_its_session_back_whatever_use_it_reports()
    {
        var (name, visitor, cookie) = await LeaderAtDashboardAsync();
        var settings = server.Services.GetRequiredService<IOptions<PlatformOptions>>().Value;

        // A page in use renews its session before its access token runs out. So a phone put away and picked up within that
        // and the idle limit may have been in use until now, as its page says.
        var longest = settings.ExecutiveDashboard.SessionIdleMinutes + settings.Security.AccessTokenMinutes;
        cookie = await RenewsAsync(visitor, cookie, HttpStatusCode.OK, unused: await UnusedForAsync(name, longest - 1, asleep: true));

        // Past it nobody can have been using it, and the touch that woke the page is whoever picked the phone up.
        await RenewsAsync(visitor, cookie, HttpStatusCode.Unauthorized, unused: await UnusedForAsync(name, longest + 1, asleep: true));
        await ShowsAsync(visitor, Kpis, HttpStatusCode.Unauthorized);
        (await AuditAsync((await UserAsync(name)).Id, "auth.session_idle_ended")).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Someone_given_the_monthly_report_sees_that_alone_whatever_they_read_at_the_hospital()
    {
        // At the hospital this account opens every report, patients' lists included.
        var (_, visitor, _) = await LeaderAtDashboardAsync(
            AnalyticsPermissions.ExecutiveMonthly, AnalyticsPermissions.MisRead, AnalyticsPermissions.FinanceRead, AnalyticsPermissions.ClinicalRead);

        (await visitor.GetAsync<ExecutiveAccess>("/api/v1/executive/access")).ShouldBe(new ExecutiveAccess(Reports: false, Monthly: true));
        foreach (var path in new[]
                 {
                     Kpis, "/api/v1/executive/reports", "/api/v1/executive/reports/op-census/run", "/api/v1/executive/reports/daily-revenue/run",
                     "/api/v1/executive/lookups/practitioners", "/api/v1/executive/lookups/payers",
                 })
        {
            await ShowsAsync(visitor, path, HttpStatusCode.Forbidden);
        }

        // Its own filters: the month, the facility and the department.
        var departments = await visitor.GetAsync<List<LookupItem>>("/api/v1/executive/lookups/departments");
        departments.ShouldNotBeEmpty();
        var month = await visitor.GetAsync<MonthlyReportDto>("/api/v1/executive/monthly");
        (month.Month.Day, month.To).ShouldBe((1, server.Today));
        month.Figures.Select(f => f.Key).ShouldBe(["opVisits", "admissions", "discharges", "alos"]);
        month.Figures.ShouldAllBe(f => f.ReportId == null);
        month.Sections.Select(s => s.Key).ShouldBe(["opd", "ipd", "discharges", "stay"]);
        month.Sections.ShouldAllBe(s => s.Report.DrillDown == null && !s.Report.ContainsPatientIdentifiers && s.Report.Columns.All(c => c.Type != ReportValueType.Money));

        var one = await visitor.GetAsync<MonthlyReportDto>($"/api/v1/executive/monthly?departmentId={departments[0].Id}");
        one.DepartmentName.ShouldBe(departments[0].Name);
        one.Sections[0].Report.Rows.Count.ShouldBeLessThanOrEqualTo(1);

        var next = server.Today.AddMonths(1);
        await ShowsAsync(visitor, $"/api/v1/executive/monthly?month={next:yyyy-MM-dd}", HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_monthly_report_counts_what_the_hospitals_own_reports_count()
    {
        var (_, atHospital, _) = await LeaderAsync();
        var (_, visitor, _) = await LeaderAtDashboardAsync(AnalyticsPermissions.ExecutiveMonthly);
        var from = new DateOnly(server.Today.Year, server.Today.Month, 1);
        var dates = $"period=custom&from={from:yyyy-MM-dd}&to={server.Today:yyyy-MM-dd}";

        var month = await visitor.GetAsync<MonthlyReportDto>($"/api/v1/executive/monthly?month={server.Today:yyyy-MM-dd}");
        var kpis = await atHospital.GetAsync<KpiSet>($"/api/v1/analytics/kpis?from={from:yyyy-MM-dd}&to={server.Today:yyyy-MM-dd}");
        var inside = await atHospital.GetAsync<ReportResultDto>($"/api/v1/analytics/reports/ip-admissions-discharges/run?{dates}");

        decimal? Of(string key) => month.Figures.Single(f => f.Key == key).Value;
        decimal? Kpi(string key) => kpis.Kpis.Single(k => k.Key == key).Value;
        (Of("opVisits"), Of("admissions"), Of("alos")).ShouldBe((Kpi("opVisits"), Kpi("admissions"), Kpi("alos")));
        Of("discharges").ShouldBe(((JsonElement)inside.Summary.Single(f => f.Key == "discharges").Value!).GetDecimal());
        month.Figures.Single(f => f.Key == "opVisits").Trend.ShouldNotBeNull().Sum(p => p.Value).ShouldBe(Of("opVisits") ?? 0m);
        month.Sections.Single(s => s.Key == "ipd").Report.TotalRows.ShouldBe(inside.TotalRows);
    }

    [Fact]
    public async Task Someone_given_the_reports_opens_those_they_may_at_the_hospital_except_the_ones_that_name_patients()
    {
        var (_, visitor, _) = await LeaderAtDashboardAsync(
            AnalyticsPermissions.ExecutiveReports, AnalyticsPermissions.MisRead, AnalyticsPermissions.FinanceRead, AnalyticsPermissions.ClinicalRead,
            AnalyticsPermissions.PharmacyRead, AnalyticsPermissions.PharmacyPatientsRead);

        (await visitor.GetAsync<ExecutiveAccess>("/api/v1/executive/access")).ShouldBe(new ExecutiveAccess(Reports: true, Monthly: true));
        var catalogue = await visitor.GetAsync<ExecutiveCatalogueDto>("/api/v1/executive/reports");
        catalogue.Reports.Select(r => r.Id).ShouldBe(new ReportCatalog().All.Select(r => r.Descriptor).Where(ExecutiveReports.IsShown).Select(r => r.Id));
        catalogue.Reports.ShouldAllBe(r => !r.ContainsPatientIdentifiers && !r.CanSchedule);

        // Every one of them runs, with nothing in it that stays at the hospital.
        foreach (var report in catalogue.Reports)
        {
            var result = await visitor.GetAsync<ReportResultDto>($"/api/v1/executive/reports/{report.Id}/run");
            result.Columns.ShouldAllBe(c => !c.IsNote && !c.IsPatientIdentifier, report.Id);
            result.Rows.ShouldAllBe(row => row.Length == result.Columns.Count, report.Id);
            result.DrillDown?.ReportId.ShouldBeOneOf([.. catalogue.Reports.Select(r => r.Id)]);
        }

        foreach (var id in new[] { "adverse-discharges", "critical-values", "ot-register", "pharmacy-sales-report", "schedule-h-register", "sales-patient-wise", "claims-deductions", "nothing-like-it" })
        {
            await ShowsAsync(visitor, $"/api/v1/executive/reports/{id}/run", HttpStatusCode.NotFound);
        }

        // The filters work as at the hospital: one department, and a period in the future refused.
        var department = (await visitor.GetAsync<List<LookupItem>>("/api/v1/executive/lookups/departments"))[0];
        var one = await visitor.GetAsync<ReportResultDto>($"/api/v1/executive/reports/op-census/run?period=last30Days&departmentId={department.Id}");
        one.Filters.ShouldContain(new ReportFilterDto("Department", department.Name));
        await ShowsAsync(visitor, "/api/v1/executive/reports/op-census/run?from=2999-01-01&to=2999-01-31", HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_reports_are_no_wider_than_the_persons_own_and_the_sign_in_alone_shows_nothing()
    {
        // Given the dashboard's reports and MIS: no money, as at the hospital.
        var (_, mis, _) = await LeaderAtDashboardAsync();
        var catalogue = await mis.GetAsync<ExecutiveCatalogueDto>("/api/v1/executive/reports");
        catalogue.Reports.ShouldContain(r => r.Id == "op-census");
        catalogue.Reports.ShouldNotContain(r => r.Category == ReportCategory.Revenue);
        await ShowsAsync(mis, "/api/v1/executive/reports/daily-revenue/run", HttpStatusCode.Forbidden);

        // Given the sign-in alone, though the account reads MIS at the hospital.
        var (_, neither, _) = await LeaderAtDashboardAsync(AnalyticsPermissions.MisRead);
        (await neither.GetAsync<ExecutiveAccess>("/api/v1/executive/access")).ShouldBe(new ExecutiveAccess(Reports: false, Monthly: false));
        foreach (var path in new[] { Kpis, "/api/v1/executive/reports", "/api/v1/executive/monthly", "/api/v1/executive/facilities", "/api/v1/executive/lookups/departments" })
        {
            await ShowsAsync(neither, path, HttpStatusCode.Forbidden);
        }
    }

    [Fact]
    public async Task Its_address_answers_nothing_else_of_the_server()
    {
        var visitor = Visitor();
        using (var home = await visitor.SendRawAsync(HttpMethod.Get, "/"))
        {
            home.StatusCode.ShouldBe(HttpStatusCode.Found);
            home.Headers.Location.ShouldBe(new Uri("/executive/", UriKind.Relative));
        }

        // Neither the staff app's pages, API and hubs, nor changes to an account, nor what the portal's address shares.
        foreach (var path in new[]
                 {
                     "/api/v1/patients", StaffKpis, "/api/v1/admin/users", "/api/v1/settings/public", "/api/v1/auth/sessions", "/api/v1/auth/mfa/setup",
                     "/api/v1/auth/change-password", "/api/v1/auth/otp/request", "/api/v1/system/info", "/api/v1/public/privacy", "/health/live", "/health/ready",
                     "/hubs/events/negotiate", "/fhir/r4/metadata", "/oauth2/authorize", "/openapi/v1.json", "/docs", "/portal/", "/assets/index.js",
                 })
        {
            await ShowsAsync(visitor, path, HttpStatusCode.NotFound);
        }

        // The dashboard's API needs a sign-in, and does not answer on the other addresses, where nothing asked for a code.
        await ShowsAsync(visitor, Kpis, HttpStatusCode.Unauthorized);
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        await ShowsAsync(admin, Kpis, HttpStatusCode.NotFound);
        await ShowsAsync(server.AnonymousOnPortal(ownAddress: true), Kpis, HttpStatusCode.NotFound);
    }

    /// <summary>
    /// One of the hospital's leaders, signed in at the hospital: an account whose role gives the dashboard with its reports
    /// and the MIS reports, as a hospital sets it up, and no finance reports; or the dashboard and what the test names.
    /// </summary>
    private async Task<(string Name, ApiClient AtHospital, RoleDetail Role)> LeaderAsync(params string[] permissions)
    {
        string[] given = permissions.Length > 0 ? permissions : [AnalyticsPermissions.ExecutiveReports, AnalyticsPermissions.MisRead];
        var suffix = Suffix();
        var role = await server.CreateRoleAsync(await server.SignInAsync(HospitalServer.Users.Admin), new SaveRoleRequest(
            "IT leaders " + suffix, "Read the hospital's figures from outside it (tests)",
            [PlatformPermissions.ExecutiveDashboard, .. given], Version: null));
        var name = "it-leader-" + suffix;
        return (name, await server.CreateStaffAccountAsync(name, role.Name), role);
    }

    /// <summary>A leader signed in to the dashboard, as a visitor whose requests carry the token, and the session's cookie.</summary>
    private async Task<(string Name, ApiClient Visitor, string Cookie)> LeaderAtDashboardAsync(params string[] permissions)
    {
        var (name, atHospital, _) = await LeaderAsync(permissions);
        var secret = await SetUpCodesAsync(atHospital);
        var visitor = Visitor();
        using var signedIn = await SignInAsync(visitor, name, secret);
        Use(visitor, (await ApiClient.ReadAsync<AuthResult>(signedIn, HttpMethod.Post, Mfa)).AccessToken);
        return (name, visitor, HospitalServer.ExecutiveRefreshCookieOf(signedIn).ShouldNotBeNull());
    }

    /// <summary>Two-step verification turned on at the hospital: the secret their authenticator app makes codes from.</summary>
    private async Task<string> SetUpCodesAsync(ApiClient atHospital)
    {
        var setup = await atHospital.PostAsync<MfaSetupResponse>("/api/v1/auth/mfa/setup", new MfaSetupRequest(server.Password));
        await atHospital.PostAsync<AuthResult>("/api/v1/auth/mfa/enable", new MfaEnableRequest(CodeAt(setup.Secret, DateTime.UtcNow)));
        return setup.Secret;
    }

    /// <summary>A visitor to the dashboard's address, from an address of their own (one of RFC 2544's) in the tunnel's header.</summary>
    private ApiClient Visitor()
    {
        var client = server.AnonymousAt(server.ExecutiveAddress);
        var n = Interlocked.Increment(ref _addresses);
        client.Http.DefaultRequestHeaders.Add(ExecutiveDashboardOptions.CloudflareClientAddressHeader, $"198.18.{n / 250}.{(n % 250) + 1}");
        return client;
    }

    private static Task<HttpResponseMessage> LogInAsync(ApiClient client, string name, string password) =>
        client.SendRawAsync(HttpMethod.Post, Login, new LoginRequest(name, password));

    /// <summary>The password given and accepted: the sign-in that now waits for a code.</summary>
    private async Task<Guid> StartAsync(ApiClient client, string name)
    {
        using var response = await LogInAsync(client, name, server.Password);
        var result = await ApiClient.ReadAsync<AuthResult>(response, HttpMethod.Post, Login);
        (result.MfaRequired, result.AccessToken).ShouldBe((true, null));
        return result.ChallengeId.ShouldNotBeNull();
    }

    private async Task<HttpResponseMessage> SignInAsync(ApiClient client, string name, string secret) =>
        await client.SendRawAsync(HttpMethod.Post, Mfa, new MfaVerifyRequest(await StartAsync(client, name), NextCode(secret)));

    private static void Use(ApiClient client, string? token) =>
        client.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.ShouldNotBeNull());

    private static async Task ShowsAsync(ApiClient client, string path, HttpStatusCode expected)
    {
        using var response = await client.SendRawAsync(HttpMethod.Get, path);
        response.StatusCode.ShouldBe(expected, path);
    }

    /// <summary>
    /// As if nobody had used the account's session at the dashboard for so many minutes: what its page then reports as it
    /// renews the session. With <paramref name="asleep"/> the page did not run either: it renewed nothing meanwhile, and
    /// reports only the touch that woke it.
    /// </summary>
    private async Task<string> UnusedForAsync(string name, int minutes, bool asleep = false)
    {
        var user = await UserAsync(name);
        var at = DateTimeOffset.UtcNow.AddMinutes(-minutes);
        await using var scope = server.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<UserSession>()
                .Where(s => s.UserId == user.Id && s.ClientType == AuthService.ExecutiveClient)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastActiveAt, at).SetProperty(x => x.LastSeenAt, x => asleep ? at : x.LastSeenAt), Ct))
            .ShouldBe(1);
        return asleep ? "0" : (minutes * 60).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Renews a session with its cookie, on the client's address, with the page's report of how long nobody has used it
    /// when given; the next cookie when it is renewed.
    /// </summary>
    private static async Task<string> RenewsAsync(ApiClient client, string cookie, HttpStatusCode expected, string? unused = null)
    {
        using var response = await PostWithCookieAsync(client, Refresh, cookie, unused);
        response.StatusCode.ShouldBe(expected);
        return HospitalServer.ExecutiveRefreshCookieOf(response) ?? HospitalServer.RefreshCookieOf(response) ?? string.Empty;
    }

    private static async Task<HttpResponseMessage> PostWithCookieAsync(ApiClient client, string path, string cookie, string? unused = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Add("Cookie", cookie);
        if (unused is not null)
        {
            request.Headers.Add(AuthService.IdleHeader, unused);
        }

        return await client.Http.SendAsync(request, Ct);
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response) =>
        JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(Ct));

    private static async Task<string?> CodeOfAsync(HttpResponseMessage response) => (await ProblemAsync(response)).GetProperty("code").GetString();

    private static string CodeAt(string secret, DateTime at) => new Totp(Base32Encoding.ToBytes(secret)).ComputeTotp(at);

    // The code after the one two-step verification was turned on with: a code is good once.
    private static string NextCode(string secret) => CodeAt(secret, DateTime.UtcNow.AddSeconds(30));

    private static string Suffix() => Guid.NewGuid().ToString("N")[..8];

    private async Task<User> UserAsync(string name)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<User>().AsNoTracking().SingleAsync(u => u.NormalizedUserName == name, Ct);
    }

    private async Task<List<AuditEvent>> AuditAsync(Guid userId, string action)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(e => e.UserId == userId && e.Action == action)
            .ToListAsync(Ct);
    }
}
