using System.Text.Json;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.SpecialtyCare;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Common;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Dialysis;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.Dialysis;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Acting on a restricted (VIP) patient's dialysis opens their record, as opening it does (EHR-07): listing their dialyzers,
/// recording their infection status (HIV, HBV, HCV), saving their dialysis profile, registering a dialyzer, and recording a
/// session's pre-dialysis assessment, its start, its readings its end and its cancellation are refused to a user who may not open the record, and
/// nothing of the patient's changes; a break-the-glass grant, or the restricted-read permission, lets them through. Their
/// siblings (the dialysis profile, the session, the infection results) already checked; these nine did not when the check
/// reached main (PatientAccessGuardTests, the baseline). Booking a session is not here: the unit books it from the board, which
/// keeps a restricted patient's UHID.
/// </summary>
public sealed class DialysisActionsOnRestrictedRecordTests(HospitalServer server)
{
    private const string Dialysis = "/api/v1/dialysis";
    private const string Serial = "FX80-RR";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Actions =>
        ["dialyzers", "infection-status", "profile", "register-dialyzer", "pre-assessment", "start", "readings", "complete", "cancel"];

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task Is_refused_to_a_user_who_may_not_open_the_record_until_the_glass_is_broken_and_allowed_to_one_who_may(string action)
    {
        // Refused, with nothing of the patient's changed; let through once the user breaks the glass.
        var record = await RestrictedRecordAsync(action);
        var user = await RestrictedRecordActors.WhoMayNotOpenAsync(server, "dialysis " + action, Permission(action));
        var before = await RestrictedRecordActors.FootprintAsync(server, record.PatientId);

        await RestrictedRecordActors.ShouldBeRefusedAsync(user, Method(action), Path(action, record), Body(action, record));
        (await RestrictedRecordActors.FootprintAsync(server, record.PatientId)).ShouldBe(before, $"a refused {action} changes nothing of the patient's");

        await RestrictedRecordActors.BreakGlassAsync(user, record.PatientId);
        await SentAsync(action, user, record);
        await ShouldBeDoneAsync(action, record);

        // One who may open restricted records (patients.restricted.read) is let through at once.
        var another = await RestrictedRecordAsync(action);
        var mayOpen = await RestrictedRecordActors.WhoMayOpenAsync(server, "dialysis " + action, Permission(action));
        await SentAsync(action, mayOpen, another);
        await ShouldBeDoneAsync(action, another);
    }

    private static string Permission(string action) => action switch
    {
        "dialyzers" => SpecialtyCarePermissions.DialysisRead,
        "infection-status" or "profile" => SpecialtyCarePermissions.DialysisPatients,
        "register-dialyzer" or "pre-assessment" or "start" or "readings" or "complete" or "cancel" => SpecialtyCarePermissions.DialysisSessions,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    private static HttpMethod Method(string action) => action switch
    {
        "dialyzers" => HttpMethod.Get,
        "profile" => HttpMethod.Put,
        _ => HttpMethod.Post,
    };

    private static string Path(string action, Record record) => action switch
    {
        "dialyzers" or "register-dialyzer" => $"{Dialysis}/patients/{record.PatientId}/dialyzers",
        "infection-status" => $"{Dialysis}/patients/{record.PatientId}/infection-status",
        "profile" => $"{Dialysis}/patients/{record.PatientId}",
        "pre-assessment" => $"{Dialysis}/sessions/{record.SessionId}/pre-assessment",
        "start" => $"{Dialysis}/sessions/{record.SessionId}/start",
        "readings" => $"{Dialysis}/sessions/{record.SessionId}/readings",
        "complete" => $"{Dialysis}/sessions/{record.SessionId}/complete",
        "cancel" => $"{Dialysis}/sessions/{record.SessionId}/cancel",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    private static object? Body(string action, Record record) => action switch
    {
        "dialyzers" => null,
        "infection-status" => new ChangeInfectionStatusRequest(SeroStatus.HBsAg, record.LabResultId, "Screening reactive on the verified result", record.Version),
        "profile" => DialysisInfectionStatusTests.Profile(null),
        "register-dialyzer" => new RegisterDialyzerRequest(record.Serial, "Fresenius", "FX80", 1.8m),
        "pre-assessment" => new PreDialysisRequest(64.5m, 150, 90, 82, 36.8m, 2500),
        "start" => new StartDialysisRequest(record.MachineId, null, new RegisterDialyzerRequest(record.Serial, "Fresenius", "FX80", 1.8m), 2000, 500),
        "readings" => new AddDialysisReadingsRequest([new DialysisReading(DateTimeOffset.UtcNow, 140, 85, 80, 300, 500, 120, -150, 90, "Comfortable")]),
        "complete" => new CompleteDialysisRequest(62.1m, 130, 80, 78, null, [], null),
        "cancel" => new CancelDialysisRequest("The patient is unwell and asked to come another day", false),
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    /// <summary>Sends the request and, for the list, checks that the dialyzer is in it.</summary>
    private async Task SentAsync(string action, ApiClient user, Record record)
    {
        if (action == "dialyzers")
        {
            (await user.GetAsync<List<DialyzerDto>>(Path(action, record))).ShouldContain(d => d.SerialNumber == record.Serial);
        }
        else
        {
            using var response = await user.SendRawAsync(Method(action), Path(action, record), Body(action, record));
            response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync(Ct));
        }
    }

    private async Task ShouldBeDoneAsync(string action, Record record)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        switch (action)
        {
            case "dialyzers":
                break;
            case "infection-status":
                (await db.Set<DialysisPatientProfile>().AsNoTracking().SingleAsync(p => p.PatientId == record.PatientId, Ct)).SeroStatus.ShouldBe(SeroStatus.HBsAg);
                break;
            case "profile":
                (await db.Set<DialysisPatientProfile>().AsNoTracking().SingleAsync(p => p.PatientId == record.PatientId, Ct)).DryWeightKg.ShouldBe(58m);
                break;
            case "register-dialyzer":
                (await db.Set<Dialyzer>().AsNoTracking().SingleAsync(d => d.PatientId == record.PatientId, Ct)).SerialNumber.ShouldBe(record.Serial);
                break;
            case "pre-assessment":
                (await db.Set<DialysisSession>().AsNoTracking().SingleAsync(s => s.Id == record.SessionId, Ct)).PreAssessedAt.ShouldNotBeNull();
                break;
            case "start":
                (await db.Set<DialysisSession>().AsNoTracking().SingleAsync(s => s.Id == record.SessionId, Ct)).Status.ShouldBe(DialysisSessionStatus.InProgress);
                break;
            case "readings":
                (await db.Set<DialysisSession>().AsNoTracking().SingleAsync(s => s.Id == record.SessionId, Ct)).Readings.ShouldHaveSingleItem();
                break;
            case "cancel":
                (await db.Set<DialysisSession>().AsNoTracking().SingleAsync(s => s.Id == record.SessionId, Ct)).Status.ShouldBe(DialysisSessionStatus.Cancelled);
                break;
            case "complete":
                (await db.Set<DialysisSession>().AsNoTracking().SingleAsync(s => s.Id == record.SessionId, Ct)).Status.ShouldBe(DialysisSessionStatus.Completed);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }
    }

    /// <summary>
    /// A patient enrolled in the dialysis unit, with what the action works on, then made restricted (VIP): a dialyzer, a verified
    /// reactive HBsAg result, or a session on a machine of its own, taken as far as the action's step (the machine disinfected, the
    /// patient assessed, connected). The unit's staff do it before the patient is restricted.
    /// </summary>
    private async Task<Record> RestrictedRecordAsync(string action)
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var serial = Serial + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var record = new Record(patient.Id, serial);
        if (action == "profile")
        {
            await RestrictedRecords.MakeVipAsync(server, patient.Id);
            return record;
        }

        await doctor.PutAsync<JsonElement>($"{Dialysis}/patients/{patient.Id}", DialysisInfectionStatusTests.Profile(null));
        if (action == "infection-status")
        {
            var enrolled = await DialysisInfectionStatusTests.ProfileAsync(doctor, patient.Id);
            record = record with
            {
                Version = enrolled.Version,
                LabResultId = await DialysisInfectionStatusTests.ResultAsync(server, patient.Id, "LAB-HBSAG", "Reactive", verify: true),
            };
        }
        else if (action == "dialyzers")
        {
            await nurse.PostAsync<DialyzerDto>($"{Dialysis}/patients/{patient.Id}/dialyzers", new RegisterDialyzerRequest(serial, "Fresenius", "FX80", 1.8m));
        }
        else if (action != "register-dialyzer")
        {
            // A sero-negative patient on a machine of its own: the infection status is not changed through the API here.
            await SeroNegativeAsync(patient.Id);
            var machineId = await MachineAsync();
            var today = server.Services.GetRequiredService<TimeProvider>().Today();
            var sessionId = (await nurse.PostAsync<JsonElement>($"{Dialysis}/sessions",
                new ScheduleDialysisRequest(patient.Id, today, DialysisShift.Morning, machineId, null, null))).GetProperty("id").GetGuid();
            record = record with { SessionId = sessionId, MachineId = machineId };
            if (action is not ("pre-assessment" or "cancel"))
            {
                await nurse.PostAsync($"{Dialysis}/machines/{machineId}/disinfection", new RecordDisinfectionRequest("Heat disinfection with citric acid"));
                await nurse.PostAsync($"{Dialysis}/sessions/{sessionId}/pre-assessment", new PreDialysisRequest(64.5m, 150, 90, 82, 36.8m, 2500));
            }

            if (action is "readings" or "complete")
            {
                await nurse.PostAsync($"{Dialysis}/sessions/{sessionId}/start", Body("start", record));
            }
        }

        await RestrictedRecords.MakeVipAsync(server, patient.Id);
        return record;
    }

    private async Task SeroNegativeAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        await db.Set<DialysisPatientProfile>().Where(p => p.PatientId == patientId).ExecuteUpdateAsync(
            s => s.SetProperty(p => p.SeroStatus, SeroStatus.Negative).SetProperty(p => p.SeroTestedOn, DateOnly.FromDateTime(DateTime.UtcNow)), Ct);
    }

    /// <summary>A new sero-negative machine, so that the cases that run together never share one.</summary>
    private async Task<Guid> MachineAsync()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var created = await admin.PostAsync<JsonElement>($"{Dialysis}/machines", new SaveDialysisMachineRequest(
            "RR" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), "4008S", null, null, null, SeroStatus.Negative, DialysisMachineStatus.Available, true, null));
        return created.GetProperty("id").GetGuid();
    }

    private sealed record Record(
        Guid PatientId, string Serial, Guid SessionId = default, Guid MachineId = default, uint Version = 0, Guid LabResultId = default);
}
