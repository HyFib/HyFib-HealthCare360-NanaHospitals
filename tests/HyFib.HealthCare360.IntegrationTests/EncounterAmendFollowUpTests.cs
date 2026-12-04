using System.Net;
using System.Net.Http.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Encounters;
using HyFib.HealthCare360.Platform.Approvals;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// An amendment another doctor asks for may move a signed note's follow-up date to a day still to come; by the time its
/// author approves it, that day may have passed. The approval then changes nothing and says why (422
/// <c>encounter.follow_up_passed</c>), so no note is left asking for a follow-up on a day gone by. The night passes on a
/// server of its own whose clock the test turns (<see cref="MidnightInIndiaServer"/>).
/// </summary>
[Collection(MidnightInIndiaCollection.Name)]
[OnTestClock]
public sealed class EncounterAmendFollowUpTests(MidnightInIndiaServer midnight)
{
    private const string Encounters = "/api/v1/emr/encounters";

    private HospitalServer Server => midnight.Server;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_asked_amendment_whose_follow_up_date_passed_before_it_was_approved_changes_nothing()
    {
        // An evening and the morning after, neither of them New Year's Eve, which MidnightInIndiaTests keeps for the year's turn.
        var evening = midnight.NextEvening(day => day is not { Month: 12, Day: 31 } && day.AddDays(1) is not { Month: 12, Day: 31 });
        var doctor = await Server.SignInAsync(Users.Doctor);
        var second = await Server.SignInAsync(Users.SecondDoctor);
        var patient = await LabVerificationTests.RegisterPatientAsync(Server);
        var started = await doctor.PostAsync<EncounterDetail>(Encounters,
            new StartEncounterRequest(patient.Id, null, null, EncounterType.OutPatient, null, null, null, "Palpitations"));
        var signed = await doctor.PostAsync<EncounterDetail>($"{Encounters}/{started.Id}/sign", new SignEncounterRequest(started.Version));

        // That evening another doctor asks to see the patient back the same day, with the ECG.
        var asked = await AskedAsync(second, $"{Encounters}/{signed.Id}/amend", new AmendEncounterRequest(
            "Review tonight with the ECG", signed.ChiefComplaint, null, null, null, "Review with the ECG", evening, null, null, null, null, null,
            signed.Version));

        // By the morning that day has passed: the author's approval changes nothing, and says why.
        midnight.At(evening.AddDays(1), new TimeOnly(9, 0));
        Server.ForgetSignIns();
        doctor = await Server.SignInAsync(Users.Doctor);
        var waiting = await doctor.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}");
        var refused = await ClinicalRecordTestData.RefusalAsync(doctor, HttpMethod.Post, $"/api/v1/approvals/{asked.Id}/approve",
            new ApproveRequest(null, waiting.Version));
        (refused.Status, refused.Code).ShouldBe((HttpStatusCode.UnprocessableEntity, "encounter.follow_up_passed"));

        var note = await doctor.GetAsync<EncounterDetail>($"{Encounters}/{signed.Id}");
        (note.Plan, note.FollowUpDate, note.Amendments.Count).ShouldBe((null, null, 0));
    }

    private static async Task<ApprovalRequestDto> AskedAsync(ApiClient client, string path, object body)
    {
        using var response = await client.SendRawAsync(HttpMethod.Post, path, body);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<ApprovalRequestDto>(ApiClient.Json, Ct))!;
    }
}
