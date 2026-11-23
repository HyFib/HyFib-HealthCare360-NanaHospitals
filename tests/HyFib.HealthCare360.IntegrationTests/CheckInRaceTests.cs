using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Features.Visits;
using HyFib.HealthCare360.Modules.Patients.Persistence;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// PMS-03, two desks checking in the same patient at the same moment (the front office, and a nurse at the OPD counter):
/// one visit and one queue token are made, and the other desk is told of them (409 <c>visit.already_open</c>, naming the
/// visit and its token), never a second visit or token. The check and the save take turns on the patient's lock, and the
/// database holds the rule too (one open out-patient visit per patient, facility, department and hospital day, from the
/// update's day), for a path that takes no lock. The check looks on the hospital day of the very instant it saves, even
/// at midnight. A merge that would give one patient two open visits there that day waits, still asked for, until one of
/// them is closed, rather than failing on the rule, even when the second check-in happens at the moment it is approved.
/// Before the upgrade builds the rule, a check finds the open visits it would refuse and stops the upgrade, naming them.
/// </summary>
public sealed class CheckInRaceTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Two_desks_checking_in_the_same_patient_at_once_make_one_visit_and_one_token()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var nurse = await server.SignInAsync(Users.Nurse);
        var patientId = await RegisterPatientAsync(frontOffice);
        var (practitionerId, departmentId) = await DoctorAsync(frontOffice);
        var request = new CreateVisitRequest(
            patientId, VisitType.OutPatient, departmentId, practitionerId, null, PayerType.Self, null, ReferralSource.Self, null, "Cough for a week",
            false, null, null, TokenPriority.Normal, IssueToken: true, NotifyPatient: false);

        var answers = await Task.WhenAll(
            frontOffice.SendRawAsync(HttpMethod.Post, "/api/v1/visits", request),
            nurse.SendRawAsync(HttpMethod.Post, "/api/v1/visits", request));
        try
        {
            answers.Select(a => a.StatusCode).ShouldBe([HttpStatusCode.Created, HttpStatusCode.Conflict], ignoreOrder: true,
                string.Join(" | ", await Task.WhenAll(answers.Select(a => a.Content.ReadAsStringAsync(Ct)))));
            var visit = (await answers.Single(a => a.StatusCode == HttpStatusCode.Created).Content.ReadFromJsonAsync<VisitDetail>(ApiClient.Json, Ct)).ShouldNotBeNull();
            var token = visit.Token.ShouldNotBeNull("the desk that checked the patient in issued the token");

            // The other desk is told of the visit and the token the patient already holds.
            var refused = JsonDocument.Parse(await answers.Single(a => a.StatusCode == HttpStatusCode.Conflict).Content.ReadAsStringAsync(Ct)).RootElement;
            refused.GetProperty("code").GetString().ShouldBe("visit.already_open");
            refused.GetProperty("detail").GetString().ShouldNotBeNull().ShouldContain(visit.VisitNumber);
            refused.GetProperty("detail").GetString().ShouldNotBeNull().ShouldContain(token.Label);

            await using var scope = server.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            (await db.Set<Visit>().IgnoreQueryFilters().AsNoTracking()
                    .CountAsync(v => v.PatientId == patientId && (v.Status == VisitStatus.Open || v.Status == VisitStatus.InProgress), Ct))
                .ShouldBe(1, "one open visit");
            (await db.Set<QueueToken>().IgnoreQueryFilters().AsNoTracking().CountAsync(t => t.PatientId == patientId, Ct)).ShouldBe(1, "one token");
        }
        finally
        {
            foreach (var answer in answers)
            {
                answer.Dispose();
            }
        }
    }

    [Fact]
    public async Task The_database_refuses_a_second_open_visit_saved_by_a_path_that_took_no_lock()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var patientId = await RegisterPatientAsync(frontOffice);
        var (practitionerId, departmentId) = await DoctorAsync(frontOffice);
        var first = await frontOffice.PostAsync<VisitDetail>("/api/v1/visits", new CreateVisitRequest(
            patientId, VisitType.OutPatient, departmentId, practitionerId, null, PayerType.Self, null, ReferralSource.Self, null, "Fever",
            false, null, null, TokenPriority.Normal, IssueToken: false, NotifyPatient: false));

        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var facilityId = await db.Set<Visit>().IgnoreQueryFilters().Where(v => v.Id == first.Id).Select(v => v.FacilityId).SingleAsync(Ct);

        // Saved straight to the database, as a path without the check-in's lock and look would: refused by the index.
        db.Add(SameVisit(patientId, facilityId, departmentId, first.VisitedAt));
        var refused = await Should.ThrowAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        VisitConfiguration.SecondOpenVisit(refused).ShouldBeTrue(refused.InnerException?.Message);
        db.ChangeTracker.Clear();

        // Once the first visit is over, the patient may be seen again in the department that day.
        await frontOffice.PostAsync($"/api/v1/visits/{first.Id}/complete");
        db.Add(SameVisit(patientId, facilityId, departmentId, first.VisitedAt));
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>
    /// The patient was registered twice and checked in under both UHIDs, in the same department, today. Merging the two
    /// would give one patient two open visits and two tokens there, which the database refuses: the approval is refused
    /// with the reason (409, the visits named), nothing is moved, and the request waits; once the desk closes one of the two
    /// visits, the same request is approved and both visits move to the record kept.
    /// </summary>
    [Fact]
    public async Task A_merge_that_would_give_the_patient_two_open_visits_that_day_waits_until_one_is_closed()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var mrd = await server.SignInAsync(Users.MrdOfficer);
        var verifier = await server.SignInAsync(Users.MrdVerifier);
        var (practitionerId, departmentId) = await DoctorAsync(frontOffice);
        var kept = await RegisterPatientAsync(frontOffice);
        var duplicate = await RegisterPatientAsync(frontOffice);
        var keptVisit = await frontOffice.PostAsync<VisitDetail>("/api/v1/visits", CheckIn(kept, practitionerId, departmentId));
        var duplicateVisit = await frontOffice.PostAsync<VisitDetail>("/api/v1/visits", CheckIn(duplicate, practitionerId, departmentId));
        try
        {
            var asked = await mrd.PostAsync<ApprovalRequestDto>($"/api/v1/patients/{duplicate}/merge", new MergePatientRequest(kept, "Registered twice at the counter"));

            using (var refused = await verifier.SendRawAsync(HttpMethod.Post, $"/api/v1/approvals/{asked.Id}/approve", new ApproveRequest(null, asked.Version)))
            {
                var body = await refused.Content.ReadAsStringAsync(Ct);
                refused.StatusCode.ShouldBe(HttpStatusCode.Conflict, body);
                var problem = JsonDocument.Parse(body).RootElement;
                problem.GetProperty("code").GetString().ShouldBe(PatientRegistrationService.MergeOpenVisitsCode);
                var detail = problem.GetProperty("detail").GetString().ShouldNotBeNull();
                detail.ShouldContain(duplicateVisit.VisitNumber);
                detail.ShouldContain(keptVisit.VisitNumber);
                detail.ShouldContain("Close one of the two open visits first");
            }

            // Nothing moved, and the request is still there to approve.
            (await mrd.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}")).Status.ShouldBe(ApprovalStatus.Pending);
            (await frontOffice.GetAsync<PatientDetail>($"/api/v1/patients/{duplicate}")).MergedIntoPatientId.ShouldBeNull();
            (await VisitPatientAsync(duplicateVisit.Id)).ShouldBe(duplicate);

            // The desk completes the duplicate's visit: the same request is approved, and both visits are the kept record's.
            await frontOffice.PostAsync($"/api/v1/visits/{duplicateVisit.Id}/complete");
            await MakerChecker.ApproveAsync(verifier, asked);
            (await frontOffice.GetAsync<PatientDetail>($"/api/v1/patients/{duplicate}")).MergedIntoPatientId.ShouldBe(kept);
            (await VisitPatientAsync(duplicateVisit.Id)).ShouldBe(kept);
            (await VisitPatientAsync(keptVisit.Id)).ShouldBe(kept);
        }
        finally
        {
            using var _ = await frontOffice.SendRawAsync(HttpMethod.Post, $"/api/v1/visits/{keptVisit.Id}/complete");
        }
    }

    /// <summary>
    /// The duplicate is checked in at the very moment the merge is approved: the approval takes both records' check-in locks
    /// before it looks for open visits, so it waits for the check-in, then finds its visit beside the kept record's and
    /// waits with the reason (409 <c>patient.merge_open_visits</c>), still asked for and nothing moved, rather than failing on
    /// the database's rule with a conflict that says nothing.
    /// </summary>
    [Fact]
    public async Task A_check_in_at_the_moment_a_merge_is_approved_is_seen_and_the_merge_waits_with_the_reason()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var mrd = await server.SignInAsync(Users.MrdOfficer);
        var verifier = await server.SignInAsync(Users.MrdVerifier);
        var desk = await frontOffice.GetAsync<AuthUser>("/api/v1/auth/me");
        var (practitionerId, departmentId) = await DoctorAsync(frontOffice);
        var kept = await RegisterPatientAsync(frontOffice);
        var duplicate = await RegisterPatientAsync(frontOffice);
        var keptVisit = await frontOffice.PostAsync<VisitDetail>("/api/v1/visits", CheckIn(kept, practitionerId, departmentId));
        var asked = await mrd.PostAsync<ApprovalRequestDto>($"/api/v1/patients/{duplicate}/merge", new MergePatientRequest(kept, "Registered twice at the counter"));
        var duplicateVisitId = Guid.CreateVersion7();
        var duplicateVisitNumber = "RACE" + Random.Shared.NextInt64(1_000_000_000_000, 9_999_999_999_999);
        try
        {
            // The duplicate's check-in under way: its transaction holds the duplicate's check-in lock and has saved the visit,
            // not yet committed. The approval, asked for meanwhile, waits for it.
            Task<HttpResponseMessage> approving;
            var checkIn = await HeldTransaction.HoldAsync(server, $"SELECT pg_advisory_xact_lock({FrontDeskLocks.KeyOf(FrontDeskLocks.CheckIn(duplicate))})");
            await using (checkIn)
            {
                await checkIn.ExecuteAsync($"""
                    INSERT INTO patients.visits (id, facility_id, visit_number, patient_id, type, status, department_id, visited_at, payer_type,
                                                 referral_source, is_follow_up, is_free_follow_up, is_mlc, created_at, is_deleted)
                    VALUES ({duplicateVisitId}, {desk.FacilityId!.Value}, {duplicateVisitNumber}, {duplicate}, 'OutPatient', 'Open', {departmentId},
                            {keptVisit.VisitedAt}, 'Self', 'Self', false, false, false, {DateTimeOffset.UtcNow}, false)
                    """);
                approving = verifier.SendRawAsync(HttpMethod.Post, $"/api/v1/approvals/{asked.Id}/approve", new ApproveRequest(null, asked.Version));
                await HeldTransaction.WaitUntilWaitedForAsync(server, FrontDeskLocks.KeyOf(FrontDeskLocks.CheckIn(duplicate)), 1, "the duplicate's check-in lock");
                await checkIn.CommitAsync();
            }

            using (var refused = await approving)
            {
                var body = await refused.Content.ReadAsStringAsync(Ct);
                refused.StatusCode.ShouldBe(HttpStatusCode.Conflict, body);
                var problem = JsonDocument.Parse(body).RootElement;
                problem.GetProperty("code").GetString().ShouldBe(PatientRegistrationService.MergeOpenVisitsCode);
                problem.GetProperty("detail").GetString().ShouldNotBeNull().ShouldContain(duplicateVisitNumber);
            }

            (await mrd.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}")).Status.ShouldBe(ApprovalStatus.Pending);
            (await frontOffice.GetAsync<PatientDetail>($"/api/v1/patients/{duplicate}")).MergedIntoPatientId.ShouldBeNull();
            (await VisitPatientAsync(duplicateVisitId)).ShouldBe(duplicate);
        }
        finally
        {
            await using var scope = server.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Visit>().IgnoreQueryFilters()
                .Where(v => v.PatientId == kept || v.PatientId == duplicate)
                .ExecuteUpdateAsync(v => v.SetProperty(x => x.Status, VisitStatus.Completed), Ct);
        }
    }

    /// <summary>
    /// The upgrade's check before it builds the index (<see cref="OpenVisitDuplicates"/>), on a database as it was before the
    /// upgrade, without the index: it finds nothing in visits the rule allows (one of a pair closed, another department, a day
    /// before the rule's first day); once two of a patient's visits that day in that department are open, it finds them, named
    /// by UHID, day, facility, department and visit number, and two at a facility whose row is gone, named by its id; and the
    /// migration's first step stops the upgrade on them, naming them and pointing to DEPLOYMENT.md. All of it is rolled back:
    /// the index stays as it is for every other test.
    /// </summary>
    [Fact]
    public async Task The_upgrade_check_finds_the_open_visits_the_rule_would_refuse_and_nothing_else()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var desk = await frontOffice.GetAsync<AuthUser>("/api/v1/auth/me");
        var (_, departmentId) = await DoctorAsync(frontOffice);
        var patient = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", Registration());
        var facilityId = desk.FacilityId!.Value;
        var day = VisitConfiguration.OneOpenVisitPerDayFrom.AddDays(3);
        var at = new DateTimeOffset(day.ToDateTime(new TimeOnly(10, 0)), Ist).ToUniversalTime();
        var before = new DateTimeOffset(VisitConfiguration.OneOpenVisitPerDayFrom.AddDays(-2).ToDateTime(new TimeOnly(10, 0)), Ist).ToUniversalTime();
        var open = SameVisit(patient.Id, facilityId, departmentId, at);
        var closed = SameVisit(patient.Id, facilityId, departmentId, at.AddMinutes(5));
        closed.Status = VisitStatus.Completed;
        var elsewhere = SameVisit(patient.Id, facilityId, departmentId, at.AddMinutes(10));
        elsewhere.DepartmentId = null;

        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        db.AddRange(open, closed, elsewhere, SameVisit(patient.Id, facilityId, departmentId, before), SameVisit(patient.Id, facilityId, departmentId, before.AddMinutes(5)));
        await db.SaveChangesAsync(Ct);
        var facilityCode = await db.Set<Facility>().Where(f => f.Id == facilityId).Select(f => f.Code).SingleAsync(Ct);
        var departmentName = await db.Set<Department>().Where(d => d.Id == departmentId).Select(d => d.Name).SingleAsync(Ct);
        try
        {
            await WithoutTheIndexAsync(db, async () =>
            {
                (await FindAsync(db, patient.Uhid)).ShouldBeEmpty("every visit of the patient's is one the rule allows");

                // The closed one opened again, as two desks could have left it before the upgrade.
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE patients.visits SET status = 'Open' WHERE id = {closed.Id}", Ct);
                var found = (await FindAsync(db, patient.Uhid)).ShouldHaveSingleItem();
                (found.Day, found.Facility, found.Department, found.Visits).ShouldBe((day, facilityCode, departmentName, $"{open.VisitNumber}, {closed.VisitNumber}"));

                // Two open visits that day at a facility whose row is gone (a visit's facility has no foreign key): the index
                // would refuse them as well, so the check finds them too, naming the facility by its id.
                var gone = Guid.CreateVersion7();
                var orphans = new[] { "RACE" + Random.Shared.NextInt64(1_000_000_000_000, 9_999_999_999_999), "RACE" + Random.Shared.NextInt64(1_000_000_000_000, 9_999_999_999_999) };
                for (var i = 0; i < orphans.Length; i++)
                {
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO patients.visits (id, facility_id, visit_number, patient_id, type, status, department_id, visited_at, payer_type,
                                                     referral_source, is_follow_up, is_free_follow_up, is_mlc, created_at, is_deleted)
                        VALUES ({Guid.CreateVersion7()}, {gone}, {orphans[i]}, {patient.Id}, 'OutPatient', 'Open', {departmentId},
                                {at.AddMinutes(20 + i)}, 'Self', 'Self', false, false, false, {DateTimeOffset.UtcNow}, false)
                        """, Ct);
                }

                var withOrphans = await FindAsync(db, patient.Uhid);
                withOrphans.Count.ShouldBe(2);
                withOrphans.Single(d => d.Facility == gone.ToString()).Visits.ShouldBe($"{orphans[0]}, {orphans[1]}");

                var stopped = await Should.ThrowAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(OpenVisitDuplicates.StopUpgradeSql, Ct));
                stopped.MessageText.ShouldContain(patient.Uhid);
                stopped.MessageText.ShouldContain($"{open.VisitNumber}, {closed.VisitNumber}");
                stopped.MessageText.ShouldContain(departmentName);
                stopped.MessageText.ShouldContain("DEPLOYMENT.md");
            });

            (await db.Set<Visit>().IgnoreQueryFilters().AsNoTracking().SingleAsync(v => v.Id == closed.Id, Ct)).Status.ShouldBe(VisitStatus.Completed);
        }
        finally
        {
            // Closed, as the desk would, so no other test finds them open.
            await db.Set<Visit>().IgnoreQueryFilters().Where(v => v.PatientId == patient.Id)
                .ExecuteUpdateAsync(v => v.SetProperty(x => x.Status, VisitStatus.Completed), Ct);
        }
    }

    /// <summary>
    /// A check-in at the stroke of midnight in India: the clock reads half a millisecond before midnight for the visit's
    /// time, and after it for anything read later. The check looks for the open visit on the day of the same instant it
    /// saves the visit on, so the second desk is told of the first desk's visit and token, rather than of nothing.
    /// </summary>
    [Fact]
    public async Task A_check_in_at_midnight_looks_for_the_open_visit_on_the_day_of_the_instant_it_saves()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var desk = await frontOffice.GetAsync<AuthUser>("/api/v1/auth/me");
        var patientId = await RegisterPatientAsync(frontOffice);
        var (practitionerId, departmentId) = await DoctorAsync(frontOffice);
        var request = CheckIn(patientId, practitionerId, departmentId) with { IssueToken = true };

        // A midnight two days on, a day the database's rule holds.
        var midnight = new DateTimeOffset(
            DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(Ist).DateTime).AddDays(2).ToDateTime(TimeOnly.MinValue), Ist);
        var first = await CheckInAtAsync(desk, request, new MidnightClock(midnight));
        var visit = first.IsSuccess ? first.Value : throw new ShouldAssertException(first.Error!.Message);
        try
        {
            var second = await CheckInAtAsync(desk, request, new MidnightClock(midnight));

            var refused = second.Error.ShouldNotBeNull("the patient already has the visit");
            refused.Code.ShouldBe("visit.already_open");
            refused.Message.ShouldContain(visit.VisitNumber, Case.Sensitive, "the desk is told of the visit the patient has");
            refused.Message.ShouldContain(visit.Token.ShouldNotBeNull().Label);
        }
        finally
        {
            using var _ = await frontOffice.SendRawAsync(HttpMethod.Post, $"/api/v1/visits/{visit.Id}/complete");
        }
    }

    /// <summary>
    /// The race the rule closes could already have left a patient two open visits on a day before the update brought it:
    /// the rule does not reach back, so the index is built over them (and the server starts), and they stay for the desk to close.
    /// </summary>
    [Fact]
    public async Task Two_open_visits_of_a_patient_from_before_the_update_stay_for_the_desk_to_close()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var desk = await frontOffice.GetAsync<AuthUser>("/api/v1/auth/me");
        var patientId = await RegisterPatientAsync(frontOffice);
        var (_, departmentId) = await DoctorAsync(frontOffice);
        var before = new DateTimeOffset(VisitConfiguration.OneOpenVisitPerDayFrom.AddDays(-2).ToDateTime(new TimeOnly(10, 0)), Ist).ToUniversalTime();

        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        db.Add(SameVisit(patientId, desk.FacilityId!.Value, departmentId, before));
        db.Add(SameVisit(patientId, desk.FacilityId.Value, departmentId, before.AddMinutes(5)));
        await db.SaveChangesAsync(Ct);

        (await db.Set<Visit>().IgnoreQueryFilters().AsNoTracking()
                .CountAsync(v => v.PatientId == patientId && v.Status == VisitStatus.Open, Ct))
            .ShouldBe(2, "both kept, for the desk to close one");

        // Closed, as the desk would, so no other test finds them open.
        await db.Set<Visit>().IgnoreQueryFilters().Where(v => v.PatientId == patientId)
            .ExecuteUpdateAsync(v => v.SetProperty(x => x.Status, VisitStatus.Completed), Ct);
    }

    private static readonly TimeSpan Ist = TimeSpan.FromMinutes(330);

    /// <summary>
    /// Runs <paramref name="check"/> in a transaction that has dropped the one-open-visit index, as the database was before the
    /// upgrade, then rolls it all back. The drop waits at most a second for other tests' transactions on visits, so none of
    /// them waits longer than that behind it, and is tried again until it has its turn.
    /// </summary>
    private static async Task WithoutTheIndexAsync(HospitalDbContext db, Func<Task> check)
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            try
            {
                await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '1s'", Ct);
                await db.Database.ExecuteSqlRawAsync($"DROP INDEX patients.{VisitConfiguration.OneOpenVisitPerDay}", Ct);
            }
            catch (PostgresException refused) when (refused.SqlState == PostgresErrorCodes.LockNotAvailable && attempt < 30)
            {
                await transaction.RollbackAsync(Ct);
                await Task.Delay(300, Ct);
                continue;
            }

            await check();
            await transaction.RollbackAsync(Ct);
            return;
        }
    }

    /// <summary>The upgrade check's rows of the patient's (<see cref="OpenVisitDuplicates.FindSql"/>).</summary>
    private static async Task<List<OpenVisitDuplicate>> FindAsync(HospitalDbContext db, string uhid) =>
        [.. (await db.Database.SqlQueryRaw<OpenVisitDuplicate>(OpenVisitDuplicates.FindSql).ToListAsync(Ct)).Where(d => d.Uhid == uhid)];

    private static CreateVisitRequest CheckIn(Guid patientId, Guid practitionerId, Guid departmentId) => new(
        patientId, VisitType.OutPatient, departmentId, practitionerId, null, PayerType.Self, null, ReferralSource.Self, null, "Fever since yesterday",
        false, null, null, TokenPriority.Normal, IssueToken: false, NotifyPatient: false);

    private async Task<Guid> VisitPatientAsync(Guid visitId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Visit>().IgnoreQueryFilters().AsNoTracking()
            .Where(v => v.Id == visitId).Select(v => v.PatientId).SingleAsync(Ct);
    }

    /// <summary>
    /// The visit service of a desk signed in as <paramref name="desk"/>, on <paramref name="clock"/>: the check-in as the
    /// endpoint makes it, with the time it reads under the test's control.
    /// </summary>
    private async Task<Result<VisitDetail>> CheckInAtAsync(AuthUser desk, CreateVisitRequest request, TimeProvider clock)
    {
        var accessor = server.Services.GetRequiredService<IHttpContextAccessor>();
        var previous = accessor.HttpContext;
        accessor.HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(HcClaims.UserId, desk.Id.ToString()),
                    new Claim(HcClaims.UserName, desk.UserName),
                    new Claim(HcClaims.DisplayName, desk.DisplayName),
                    new Claim(HcClaims.UserType, HcClaims.StaffType),
                    new Claim(HcClaims.Facility, desk.FacilityId!.Value.ToString()),
                    .. desk.Roles.Select(role => new Claim(HcClaims.Role, role)),
                ],
                authenticationType: "Test")),
        };
        try
        {
            await using var scope = server.Services.CreateAsyncScope();
            return await ActivatorUtilities.CreateInstance<VisitService>(scope.ServiceProvider, clock).CreateAsync(request, Ct);
        }
        finally
        {
            accessor.HttpContext = previous;
        }
    }

    /// <summary>Half a millisecond before <paramref name="midnight"/> at its first reading, and half a millisecond after it from then on.</summary>
    private sealed class MidnightClock(DateTimeOffset midnight) : TimeProvider
    {
        private int _reads;

        public override DateTimeOffset GetUtcNow() =>
            (Interlocked.Increment(ref _reads) == 1 ? midnight.AddTicks(-5_000) : midnight.AddTicks(5_000)).ToUniversalTime();
    }

    private static Visit SameVisit(Guid patientId, Guid facilityId, Guid departmentId, DateTimeOffset at) => new()
    {
        FacilityId = facilityId,
        VisitNumber = "RACE" + Random.Shared.NextInt64(1_000_000_000_000, 9_999_999_999_999),
        PatientId = patientId,
        Type = VisitType.OutPatient,
        Status = VisitStatus.Open,
        DepartmentId = departmentId,
        VisitedAt = at,
        PayerType = PayerType.Self,
        ReferralSource = ReferralSource.Self,
    };

    private async Task<(Guid PractitionerId, Guid DepartmentId)> DoctorAsync(ApiClient frontOffice)
    {
        var doctor = await server.SignInAsync(Users.Doctor);
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var departmentId = (await frontOffice.GetAsync<JsonElement>($"/api/v1/masters/practitioners/{practitionerId}")).GetProperty("departmentId").GetGuid();
        return (practitionerId, departmentId);
    }

    private static async Task<Guid> RegisterPatientAsync(ApiClient frontOffice) =>
        (await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", Registration())).Id;

    private static RegisterPatientRequest Registration() => new RegisterPatientRequest(
        Title: "Mr.", FirstName: TestPatients.FirstName("Murugan"), MiddleName: null, LastName: "Race" + Letters(8), Gender: Gender.Male,
        DateOfBirth: new DateOnly(1960, 1, 1).AddDays(Random.Shared.Next(365 * 30)), AgeYears: null, AgeMonths: null,
        Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null, GuardianName: null,
        GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null, EmergencyContactRelation: null, Occupation: null,
        Religion: null, Nationality: null, PreferredLanguage: null, Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null,
        PhotoFileId: null, IsVip: false, Notes: null, ConfirmedNotDuplicate: false);

    private static string Letters(int length) => new([.. Enumerable.Range(0, length).Select(_ => (char)('a' + Random.Shared.Next(26)))]);

    private static string Digits(int length) => new([.. Enumerable.Range(0, length).Select(_ => (char)('0' + Random.Shared.Next(10)))]);
}
