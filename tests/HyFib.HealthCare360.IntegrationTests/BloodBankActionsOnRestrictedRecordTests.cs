using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.SpecialtyCare;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.BloodBank;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.BloodBank;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Acting on a restricted (VIP) patient's blood opens their record, as opening it does (EHR-07): starting a transfusion at the
/// bedside, recording its observations, ending it (it answers with the vitals), grouping the patient's sample, recording a
/// cross-match, the doctor's one-sample authorisation, cancelling the request and closing one partly issued are refused to a
/// user who may not open the record, and nothing of the patient's changes; a break-the-glass grant, or the restricted-read
/// permission, lets them through. Their siblings (the request, the ward's list of the patient's units) already checked; these
/// did not when the check reached main (PatientAccessGuardTests, the baseline), all but the closing, which came later. The
/// requests, the doctor's emergency release, the issue, a reaction and taking an issued unit back are not here: the doctor and
/// the blood bank act on a restricted patient without opening the record (SpecialtyCareListPrivacyTests,
/// BloodCrossMatchWindowAndReactionHoldTests).
/// </summary>
public sealed class BloodBankActionsOnRestrictedRecordTests(HospitalServer server)
{
    private const string Bank = "/api/v1/blood-bank";
    private const string OverrideReason = "Massive haemorrhage after a road accident; group-specific blood on the one sample";

    private static readonly TransfusionObservationValues Vitals = new(36.8m, 84, 118, 76, 16, 98);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Actions => ["start", "observations", "end", "grouping", "crossmatches", "single-sample-override", "cancel", "close"];

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task Is_refused_to_a_user_who_may_not_open_the_record_until_the_glass_is_broken_and_allowed_to_one_who_may(string action)
    {
        // Refused, with nothing of the patient's changed; let through once the user breaks the glass.
        var record = await RestrictedRecordAsync(action);
        var user = await ActorAsync(action, server.FromOwnAddress(await RestrictedRecordActors.WhoMayNotOpenAsync(server, "blood bank " + action, Permission(action))));
        var body = await BodyAsync(action, record, user);
        var before = await RestrictedRecordActors.FootprintAsync(server, record.PatientId);

        await RestrictedRecordActors.ShouldBeRefusedAsync(user, HttpMethod.Post, Path(action, record), body);
        (await RestrictedRecordActors.FootprintAsync(server, record.PatientId)).ShouldBe(before, $"a refused {action} changes nothing of the patient's");

        await RestrictedRecordActors.BreakGlassAsync(user, record.PatientId);
        await user.PostAsync(Path(action, record), body);
        await ShouldBeDoneAsync(action, record);

        // One who may open restricted records (patients.restricted.read) is let through at once.
        var another = await RestrictedRecordAsync(action);
        var mayOpen = await ActorAsync(action, server.FromOwnAddress(await RestrictedRecordActors.WhoMayOpenAsync(server, "blood bank " + action, Permission(action))));
        await mayOpen.PostAsync(Path(action, another), await BodyAsync(action, another, mayOpen));
        await ShouldBeDoneAsync(action, another);
    }

    private static string Permission(string action) => action switch
    {
        "start" or "observations" or "end" => SpecialtyCarePermissions.BloodBankTransfuse,
        "grouping" or "crossmatches" => SpecialtyCarePermissions.BloodBankCrossmatch,
        "single-sample-override" or "cancel" => SpecialtyCarePermissions.BloodBankRequests,
        "close" => SpecialtyCarePermissions.BloodBankIssue,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    private static string Path(string action, Record record) => action switch
    {
        "start" => $"{Bank}/issues/{record.Id}/transfusion",
        "observations" => $"{Bank}/transfusions/{record.Id}/observations",
        "end" => $"{Bank}/transfusions/{record.Id}/end",
        "grouping" => $"{Bank}/requests/{record.Id}/grouping",
        "crossmatches" => $"{Bank}/requests/{record.Id}/crossmatches",
        "single-sample-override" => $"{Bank}/requests/{record.Id}/single-sample-override",
        "cancel" => $"{Bank}/requests/{record.Id}/cancel",
        "close" => $"{Bank}/requests/{record.Id}/close",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    /// <summary>The body of the request, and for the start the confirmation of a second member of staff, given at the user's own screen.</summary>
    private async Task<object> BodyAsync(string action, Record record, ApiClient user)
    {
        switch (action)
        {
            case "start":
                await server.SignInAsync(HospitalServer.Users.SecondNurse);
                var witness = await user.PostAsync<WitnessConfirmed>("/api/v1/auth/witness",
                    new { userName = HospitalServer.Users.SecondNurse, password = server.Password, code = (string?)null, purpose = "blood.bedside_check", patientId = record.PatientId });
                return new StartTransfusionRequest(record.Uhid, record.UnitNumber, witness.ConfirmationId, Vitals, "Unconscious after the accident, no relative present yet");
            case "observations":
                return new RecordTransfusionObservationRequest(TransfusionObservationKind.FifteenMinutes, null, Vitals, record.Version);
            case "end":
                return new EndTransfusionRequest(null, Stopped: false, StopReason: null, VolumeMl: 280, Vitals, record.Version);
            case "grouping":
                return HospitalServer.BloodSample(BloodGroup.BPositive);
            case "crossmatches":
                return new RecordCrossMatchRequest(record.UnitId, CrossmatchMethod.GelCard, CrossmatchResult.Compatible, null);
            case "single-sample-override":
                return new SingleSampleOverrideRequest(OverrideReason);
            case "cancel":
                return new BloodReasonRequest("Transfusion no longer needed after the haemoglobin recovered");
            case "close":
                return new BloodReasonRequest("Bleeding stopped after the first unit: the second is not needed");
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }
    }

    private async Task ShouldBeDoneAsync(string action, Record record)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        switch (action)
        {
            case "start":
                (await db.Set<Transfusion>().AsNoTracking().SingleAsync(t => t.IssueId == record.Id, Ct)).Status.ShouldBe(TransfusionStatus.InProgress);
                break;
            case "observations":
                (await db.Set<Transfusion>().AsNoTracking().Include(t => t.Observations).SingleAsync(t => t.Id == record.Id, Ct)).Observations
                    .Select(o => o.Kind).ShouldBe([TransfusionObservationKind.Baseline, TransfusionObservationKind.FifteenMinutes], ignoreOrder: true);
                break;
            case "end":
                (await db.Set<Transfusion>().AsNoTracking().SingleAsync(t => t.Id == record.Id, Ct)).Status.ShouldBe(TransfusionStatus.Completed);
                break;
            case "grouping":
                (await db.Set<BloodRequest>().AsNoTracking().SingleAsync(r => r.Id == record.Id, Ct)).GroupedAt.ShouldNotBeNull();
                break;
            case "crossmatches":
                (await db.Set<CrossMatch>().AsNoTracking().SingleAsync(c => c.RequestId == record.Id && c.ComponentId == record.UnitId, Ct)).Result
                    .ShouldBe(CrossmatchResult.Compatible);
                break;
            case "cancel":
                (await db.Set<BloodRequest>().AsNoTracking().SingleAsync(r => r.Id == record.Id, Ct)).Status.ShouldBe(BloodRequestStatus.Cancelled);
                break;
            case "close":
                (await db.Set<BloodRequest>().AsNoTracking().SingleAsync(r => r.Id == record.Id, Ct)).Status.ShouldBe(BloodRequestStatus.Closed);
                break;
            case "single-sample-override":
                (await db.Set<BloodRequest>().AsNoTracking().SingleAsync(r => r.Id == record.Id, Ct)).SingleSampleOverrideAt.ShouldNotBeNull();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }
    }

    /// <summary>
    /// A patient with the blood the action works on, made restricted (VIP) after the blood was written: a unit issued to the
    /// ward (the start), a transfusion running (observations, the end), a request waiting for its grouping, a
    /// request grouped and a unit to cross-match, an emergency request grouped on its first sample, or one of two units with
    /// the first issued (the closing).
    /// </summary>
    private async Task<Record> RestrictedRecordAsync(string action)
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        Record record;
        switch (action)
        {
            case "start":
            case "observations":
            case "end":
                var admission = await BloodBedsideCheckTests.AdmitAsync(server, frontOffice, doctor, patient.Id);
                var issue = await BloodBedsideCheckTests.IssueUnitAsync(
                    server, await BloodBankOfficerAsync(), doctor, patient.Id, admission.Id, BloodGroup.ONegative, emergency: true);
                record = new Record(patient.Id, issue.Id, patient.Uhid, issue.UnitNumber);
                if (action is "observations" or "end")
                {
                    var transfusion = await StartedAsync(patient.Id, issue, patient.Uhid);
                    record = record with { Id = transfusion.Id, Version = transfusion.Version };
                }

                break;
            case "grouping":
            case "cancel":
                record = new Record(patient.Id, (await AskAsync(doctor, patient.Id, BloodRequestUrgency.Routine)).Id, patient.Uhid, string.Empty);
                break;
            case "crossmatches":
                var routine = await AskAsync(doctor, patient.Id, BloodRequestUrgency.Routine);
                var officer = await BloodBankOfficerAsync();
                await officer.PostAsync($"{Bank}/requests/{routine.Id}/grouping", HospitalServer.BloodSample(BloodGroup.BPositive));
                await server.ConfirmGroupOnSecondSampleAsync(routine.Id, BloodGroup.BPositive);
                record = new Record(patient.Id, routine.Id, patient.Uhid, string.Empty, UnitId: await SpecialtyCareStayTests.UnitAsync(server, officer, BloodGroup.BPositive));
                break;
            case "single-sample-override":
                var emergency = await AskAsync(doctor, patient.Id, BloodRequestUrgency.Emergency);
                await (await BloodBankOfficerAsync()).PostAsync($"{Bank}/requests/{emergency.Id}/grouping", HospitalServer.BloodSample(BloodGroup.APositive));
                record = new Record(patient.Id, emergency.Id, patient.Uhid, string.Empty);
                break;
            case "close":
                var partly = await AskAsync(doctor, patient.Id, BloodRequestUrgency.Emergency, units: 2);
                await server.AuthoriseEmergencyReleaseAsync(partly.Id, "Haemorrhagic shock, no time to group and cross-match");
                var issuer = await BloodBankOfficerAsync();
                await issuer.PostAsync<BloodIssueDto>($"{Bank}/requests/{partly.Id}/issues",
                    new IssueBloodRequest(await SpecialtyCareStayTests.UnitAsync(server, issuer, BloodGroup.ONegative), "Staff nurse Asha"));
                record = new Record(patient.Id, partly.Id, patient.Uhid, string.Empty);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }

        await RestrictedRecords.MakeVipAsync(server, patient.Id);
        return record;
    }

    /// <summary>The unit started at the bedside by a nurse, with the second nurse's confirmation, before the patient is restricted.</summary>
    private async Task<TransfusionDto> StartedAsync(Guid patientId, BloodIssueDto issue, string uhid)
    {
        await server.SignInAsync(HospitalServer.Users.SecondNurse);
        var nurse = server.FromOwnAddress(await server.SignInAsync(HospitalServer.Users.Nurse));
        var witness = await nurse.PostAsync<WitnessConfirmed>("/api/v1/auth/witness",
            new { userName = HospitalServer.Users.SecondNurse, password = server.Password, code = (string?)null, purpose = "blood.bedside_check", patientId });
        return await nurse.PostAsync<TransfusionDto>($"{Bank}/issues/{issue.Id}/transfusion",
            new StartTransfusionRequest(uhid, issue.UnitNumber, witness.ConfirmationId, Vitals, "Unconscious after the accident, no relative present yet"));
    }

    /// <summary>
    /// The account the action is sent from. The doctor's one-sample authorisation is the treating doctor's, from their own
    /// sign-in: the account is linked to a doctor of the practitioner list and signed in again, so that its sign-in names them.
    /// </summary>
    private async Task<ApiClient> ActorAsync(string action, ApiClient account)
    {
        if (action != "single-sample-override")
        {
            return account;
        }

        var me = await account.GetAsync<AuthUser>("/api/v1/auth/me");
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var doctor = new Practitioner
            {
                Code = "BBRR" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(),
                Title = "Dr.",
                FirstName = "Kiran",
                LastName = "Rao",
                DisplayName = "Dr. Kiran Rao",
                Kind = PractitionerKind.Consultant,
            };
            db.Add(doctor);
            await db.SaveChangesAsync(Ct);
            await db.Set<User>().IgnoreQueryFilters().Where(u => u.Id == me.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.PractitionerId, doctor.Id), Ct);
        }

        return server.FromOwnAddress((await server.SignInNewSessionAsync(me.UserName)).Client);
    }

    private static Task<Created> AskAsync(ApiClient doctor, Guid patientId, BloodRequestUrgency urgency, int units = 1) =>
        doctor.PostAsync<Created>($"{Bank}/requests", new CreateBloodRequestRequest(
            patientId, AdmissionId: null, VisitId: null, BloodComponentType.PRBC, units, urgency, "Symptomatic anaemia, Hb 6.8 g/dl",
            RequiredBy: null, HaemoglobinGdl: 6.8m, PlateletCount: null));

    // The blood bank officer who readies the test's two records: one account for both, made only where the action needs one.
    // With the test's two users (RestrictedRecordActors) and the two witnesses or second sign-ins some actions have, it
    // takes at most eight of the ten sign-in attempts the test's own address has a minute.
    private Task<ApiClient>? _officer;

    private Task<ApiClient> BloodBankOfficerAsync() => _officer ??= server.CreateStaffAccountAsync("it-bbrr-" + Guid.NewGuid().ToString("N")[..8], SystemRoles.BloodBankOfficer);

    private sealed record Record(Guid PatientId, Guid Id, string Uhid, string UnitNumber, uint Version = 0, Guid UnitId = default);

    private sealed record Created(Guid Id);
}
