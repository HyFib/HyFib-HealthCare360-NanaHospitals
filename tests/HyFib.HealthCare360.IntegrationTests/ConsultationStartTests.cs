using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Features.Encounters;
using HyFib.HealthCare360.Modules.Clinical.Persistence;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Queue;
using HyFib.HealthCare360.Modules.Patients.Features.Visits;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The doctor starts the consultation from the worklist with one call: starting the encounter for a visit starts the visit
/// and puts its queue token in service in the same transaction, so the waiting-area board and the worklist show the patient
/// with the doctor. A token start that races it (the front desk's queue screen, or a staff app still open from before the
/// upgrade, which sent both calls at once) fails neither the encounter nor the token. Two starts of the doctor's note on a
/// visit at the same moment make one note: the second is told it is open, and which.
/// </summary>
public sealed class ConsultationStartTests(HospitalServer server)
{
    private const string Encounters = "/api/v1/emr/encounters";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(TokenStatus.Waiting)]
    [InlineData(TokenStatus.Called)]
    public async Task Starting_the_encounter_starts_the_visit_and_puts_its_token_in_service(TokenStatus before)
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var visit = await CheckInAsync(frontOffice, doctor);
        var token = visit.Token.ShouldNotBeNull();
        if (before == TokenStatus.Called)
        {
            (await doctor.PostAsync<QueueTokenDto>($"/api/v1/queue/{token.Id}/call", new CallTokenRequest("Room 4"))).Status.ShouldBe(TokenStatus.Called);
        }

        using var started = await doctor.SendRawAsync(HttpMethod.Post, Encounters, Start(visit));

        started.StatusCode.ShouldBe(HttpStatusCode.Created, await started.Content.ReadAsStringAsync(Ct));
        var seen = await doctor.GetAsync<VisitDetail>($"/api/v1/visits/{visit.Id}");
        seen.Status.ShouldBe(VisitStatus.InProgress);
        var inService = seen.Token.ShouldNotBeNull();
        inService.Status.ShouldBe(TokenStatus.InService);
        inService.ServiceStartedAt.ShouldNotBeNull();
        (await EncountersOfAsync(visit.Id)).ShouldBe(1);
    }

    [Fact]
    public async Task A_token_start_racing_the_encounter_start_fails_neither()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var visit = await CheckInAsync(frontOffice, doctor);
        var token = visit.Token.ShouldNotBeNull();

        // Both calls are caught between their reads and their writes, as the worklist's two calls were when they went
        // together: a transaction of the test holds the visit's row, which both write. The token start comes first.
        await using var hold = await HeldTransaction.HoldAsync(server, $"SELECT 1 FROM patients.visits WHERE id = {visit.Id} FOR UPDATE");
        var tokenStart = doctor.SendRawAsync(HttpMethod.Post, $"/api/v1/queue/{token.Id}/start");
        await HeldTransaction.WaitUntilWaitedOnAsync(server, 1);
        var encounterStart = doctor.SendRawAsync(HttpMethod.Post, Encounters, Start(visit));
        await HeldTransaction.WaitUntilWaitedOnAsync(server, 2);
        await hold.ReleaseAsync();

        // The token start is saved first; the encounter start then finds the visit and the token started, and opens the note.
        using var startedToken = await tokenStart;
        startedToken.StatusCode.ShouldBe(HttpStatusCode.OK, await startedToken.Content.ReadAsStringAsync(Ct));
        using var startedEncounter = await encounterStart;
        startedEncounter.StatusCode.ShouldBe(HttpStatusCode.Created, await startedEncounter.Content.ReadAsStringAsync(Ct));
        var seen = await doctor.GetAsync<VisitDetail>($"/api/v1/visits/{visit.Id}");
        seen.Status.ShouldBe(VisitStatus.InProgress);
        seen.Token.ShouldNotBeNull().Status.ShouldBe(TokenStatus.InService);
        (await EncountersOfAsync(visit.Id)).ShouldBe(1);
    }

    [Fact]
    public async Task Two_starts_at_the_same_moment_on_a_started_visit_make_one_encounter_and_the_second_continues_it()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var visit = await CheckInAsync(frontOffice, doctor);
        await doctor.PostAsync<QueueTokenDto>($"/api/v1/queue/{visit.Token.ShouldNotBeNull().Id}/start");

        // The visit is started already, so neither start writes the visit or its token: only the encounters they insert can
        // meet. A transaction of the test holds the patient's row, which an encounter's insert reads for its foreign key, so
        // both starts are caught after their look for the doctor's open encounter and before their save.
        await using var hold = await HeldTransaction.HoldAsync(server, $"SELECT 1 FROM patients.patients WHERE id = {visit.PatientId} FOR UPDATE");
        var first = doctor.SendRawAsync(HttpMethod.Post, Encounters, Start(visit));
        var second = doctor.SendRawAsync(HttpMethod.Post, Encounters, Start(visit));
        await HeldTransaction.WaitUntilWaitedOnAsync(server, 2);
        await hold.ReleaseAsync();

        // One opens the note; the other is told the doctor's note on the visit is open, and which, so the worklist continues it.
        var answers = new List<(HttpStatusCode Status, JsonElement Body)>();
        foreach (var started in new[] { first, second })
        {
            using var response = await started;
            answers.Add((response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct)));
        }

        answers.Select(a => a.Status).Order().ToArray().ShouldBe([HttpStatusCode.Created, HttpStatusCode.Conflict], string.Join(" | ", answers.Select(a => a.Body)));
        var opened = answers.Single(a => a.Status == HttpStatusCode.Created).Body.GetProperty("id").GetGuid();
        var refused = answers.Single(a => a.Status == HttpStatusCode.Conflict).Body;
        refused.GetProperty("code").GetString().ShouldBe("encounter.already_open");
        refused.GetProperty("data").GetProperty("encounterId").GetGuid().ShouldBe(opened);
        (await EncountersOfAsync(visit.Id)).ShouldBe(1);
    }

    /// <summary>
    /// The upgrade's check before it builds the index (<see cref="OpenEncounterDuplicates"/>), on a database as it was before
    /// the upgrade, without the index: it finds nothing in encounters the rule allows (one of a pair signed, another doctor's, a
    /// deleted one, two started before the rule's first day, a stay's two); once two unsigned encounters of the doctor's on the
    /// visit started from that day are open, it finds them, named by UHID, visit number, doctor and the times they were
    /// started, and two of a doctor whose row is gone, named by the id; and the migration's first step stops the upgrade on
    /// them, naming them and pointing to DEPLOYMENT.md. All of it is rolled back: the index stays as it is for every other test.
    /// </summary>
    [Fact]
    public async Task The_upgrade_check_finds_the_unsigned_encounters_the_rule_would_refuse_and_nothing_else()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var visit = await CheckInAsync(frontOffice, doctor);
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var day = EncounterConfiguration.OneOpenPerVisitFrom.AddDays(1);
        var at = new DateTimeOffset(day.ToDateTime(new TimeOnly(10, 0)), India);
        var before = new DateTimeOffset(EncounterConfiguration.OneOpenPerVisitFrom.AddDays(-1).ToDateTime(new TimeOnly(10, 0)), India);

        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var uhid = await db.Database.SqlQuery<string>($"""SELECT uhid AS "Value" FROM patients.patients WHERE id = {visit.PatientId}""").SingleAsync(Ct);
        var facilityId = await db.Database.SqlQuery<Guid>($"""SELECT facility_id AS "Value" FROM patients.visits WHERE id = {visit.Id}""").SingleAsync(Ct);
        var doctorName = await db.Database.SqlQuery<string>($"""SELECT display_name AS "Value" FROM org.practitioners WHERE id = {practitionerId}""").SingleAsync(Ct);

        await WithoutTheIndexAsync(db, async () =>
        {
            Task<Guid> Encounter(Guid? visitId, Guid doctorId, DateTimeOffset startedAt, string status = "InProgress", bool deleted = false) =>
                InsertEncounterAsync(db, facilityId, visit.PatientId, visitId, doctorId, startedAt, status, deleted);

            await Encounter(visit.Id, practitionerId, at);
            var signed = await Encounter(visit.Id, practitionerId, at.AddMinutes(5), status: "Signed");
            await Encounter(visit.Id, practitionerId, at.AddMinutes(10), deleted: true);
            await Encounter(visit.Id, Guid.CreateVersion7(), at.AddMinutes(15));
            await Encounter(visit.Id, practitionerId, before);
            await Encounter(visit.Id, practitionerId, before.AddMinutes(5));
            await Encounter(null, practitionerId, at.AddMinutes(20));
            await Encounter(null, practitionerId, at.AddMinutes(25));
            (await FindAsync(db, uhid)).ShouldBeEmpty("every encounter of the patient's is one the rule allows");

            // The signed one unsigned again, as two starts at the same moment could have left it before the upgrade.
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE clinical.encounters SET status = 'InProgress' WHERE id = {signed}", Ct);
            var found = (await FindAsync(db, uhid)).ShouldHaveSingleItem();
            (found.Visit, found.Doctor, found.Started).ShouldBe((visit.VisitNumber, doctorName, $"{AsListed(at)}, {AsListed(at.AddMinutes(5))}"));

            // Two unsigned encounters on the visit of a doctor whose row is gone (an encounter's doctor has no foreign key): the
            // index would refuse them as well, so the check finds them too, naming the doctor by the id.
            var gone = Guid.CreateVersion7();
            await Encounter(visit.Id, gone, at.AddMinutes(30));
            await Encounter(visit.Id, gone, at.AddMinutes(35));
            var withOrphans = await FindAsync(db, uhid);
            withOrphans.Count.ShouldBe(2);
            withOrphans.Single(d => d.Doctor == gone.ToString()).Started.ShouldBe($"{AsListed(at.AddMinutes(30))}, {AsListed(at.AddMinutes(35))}");

            var stopped = await Should.ThrowAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(OpenEncounterDuplicates.StopUpgradeSql, Ct));
            stopped.MessageText.ShouldContain(uhid);
            stopped.MessageText.ShouldContain($"visit {visit.VisitNumber}, {doctorName} (encounters started {AsListed(at)}, {AsListed(at.AddMinutes(5))})");
            stopped.MessageText.ShouldContain("DEPLOYMENT.md");
        });

        (await EncountersOfAsync(visit.Id)).ShouldBe(0, "the check's encounters were rolled back with it");
    }

    private static StartEncounterRequest Start(VisitDetail visit) =>
        new(visit.PatientId, visit.Id, AdmissionId: null, Type: null, DepartmentId: null, PractitionerId: null, TemplateId: null, ChiefComplaint: null);

    private static readonly TimeSpan India = TimeSpan.FromHours(5.5);

    /// <summary>When an encounter was started, as the upgrade's check lists it (India).</summary>
    private static string AsListed(DateTimeOffset startedAt) =>
        startedAt.ToOffset(India).ToString("dd MMM yyyy HH:mm", CultureInfo.InvariantCulture);

    /// <summary>An encounter written straight into its table, as one left from before the upgrade: no rule or event runs.</summary>
    private static async Task<Guid> InsertEncounterAsync(
        HospitalDbContext db, Guid facilityId, Guid patientId, Guid? visitId, Guid practitionerId, DateTimeOffset startedAt, string status, bool deleted)
    {
        var id = Guid.CreateVersion7();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO clinical.encounters (id, facility_id, patient_id, visit_id, practitioner_id, type, status, started_at, created_at, is_deleted)
            VALUES ({id}, {facilityId}, {patientId}, {visitId}, {practitionerId}, 'OutPatient', {status}, {startedAt.ToUniversalTime()}, {DateTimeOffset.UtcNow}, {deleted})
            """, Ct);
        return id;
    }

    /// <summary>
    /// Runs <paramref name="check"/> in a transaction that drops the index first, as the database was before the upgrade, and
    /// rolls it all back after, the index with it. The drop waits for no one: a test of the run still reading the table is
    /// waited out a little at a time.
    /// </summary>
    private static async Task WithoutTheIndexAsync(HospitalDbContext db, Func<Task> check)
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            try
            {
                await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '1s'", Ct);
                await db.Database.ExecuteSqlRawAsync($"DROP INDEX clinical.{EncounterConfiguration.OneOpenPerVisitAndDoctor}", Ct);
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

    /// <summary>The upgrade check's rows of the patient's (<see cref="OpenEncounterDuplicates.FindSql"/>).</summary>
    private static async Task<List<OpenEncounterDuplicate>> FindAsync(HospitalDbContext db, string uhid) =>
        [.. (await db.Database.SqlQueryRaw<OpenEncounterDuplicate>(OpenEncounterDuplicates.FindSql).ToListAsync(Ct)).Where(d => d.Uhid == uhid)];

    /// <summary>The encounters saved for the visit, as the database has them.</summary>
    private async Task<int> EncountersOfAsync(Guid visitId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        return await db.Database.SqlQuery<int>($"""SELECT count(*)::int AS "Value" FROM clinical.encounters WHERE visit_id = {visitId}""").SingleAsync(Ct);
    }

    /// <summary>Front office: checks a new patient in to see the doctor, with a queue token (waiting).</summary>
    private static async Task<VisitDetail> CheckInAsync(ApiClient frontOffice, ApiClient doctor)
    {
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var departmentId = (await frontOffice.GetAsync<JsonElement>($"/api/v1/masters/practitioners/{practitionerId}")).GetProperty("departmentId").GetGuid();
        var visit = await frontOffice.PostAsync<VisitDetail>("/api/v1/visits", new CreateVisitRequest(
            patient.Id, VisitType.OutPatient, departmentId, practitionerId, null, PayerType.Self, null, ReferralSource.Self, null, "Fever",
            false, null, null, TokenPriority.Normal, IssueToken: true, NotifyPatient: false));
        visit.Token.ShouldNotBeNull().Status.ShouldBe(TokenStatus.Waiting);
        return visit;
    }
}
