using System.Net;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Emr;
using HyFib.HealthCare360.Modules.Clinical.Features.Encounters;
using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// An encounter is its author's (maker-checker, slice 15): a doctor starts one in their own name; another doctor writes or
/// signs it only while covering for its author (a handover, or the same stay's care team), and then signs as themselves,
/// which the note shows; an account not linked to a doctor writes the note it was given but never signs it. The follow-up
/// date is checked only where it is set or moved, so an old note is corrected without moving the follow-up it booked.
/// </summary>
public sealed class EncounterAuthorshipTests(HospitalServer server)
{
    private const string Encounters = "/api/v1/emr/encounters";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Another_doctor_writes_and_signs_a_colleagues_open_note_only_on_a_handover_and_as_themselves()
    {
        var doctor = await server.SignInAsync(Users.Doctor);
        var second = await server.SignInAsync(Users.SecondDoctor);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var open = await doctor.PostAsync<EncounterDetail>(Encounters, Start(patient.Id, null));

        (await ClinicalRecordTestData.RefusalAsync(second, HttpMethod.Put, $"{Encounters}/{open.Id}", Note(open.Version, null)))
            .Code.ShouldBe("encounter.not_author");
        (await ClinicalRecordTestData.RefusalAsync(second, HttpMethod.Post, $"{Encounters}/{open.Id}/sign", new SignEncounterRequest(open.Version)))
            .Code.ShouldBe("encounter.not_author");

        // The author hands this patient over for the night: the covering doctor finishes the note and signs it as themselves.
        await doctor.PostAsync<DoctorHandoverDto>("/api/v1/emr/handovers",
            new RecordHandoverRequest(await ClinicalSignOffTests.PractitionerAsync(second), DateTimeOffset.UtcNow.AddHours(12), patient.Id, "Night cover"));
        var written = await second.PutAsync<EncounterDetail>($"{Encounters}/{open.Id}", Note(open.Version, null));
        var signed = await second.PostAsync<EncounterDetail>($"{Encounters}/{open.Id}/sign", new SignEncounterRequest(written.Version));

        signed.Status.ShouldBe(EncounterStatus.Signed);
        signed.PractitionerId.ShouldBe(open.PractitionerId, "the note stays the author's");
        signed.SignedByPractitionerId.ShouldBe(await ClinicalSignOffTests.PractitionerAsync(second));
        signed.SignedByName.ShouldNotBeNullOrWhiteSpace();
        signed.SignedByName.ShouldNotBe(signed.PractitionerName);
    }

    [Fact]
    public async Task A_doctor_starts_an_encounter_in_their_own_name_only()
    {
        var doctor = await server.SignInAsync(Users.Doctor);
        var second = await server.SignInAsync(Users.SecondDoctor);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);

        var refused = await ClinicalRecordTestData.RefusalAsync(second, HttpMethod.Post, Encounters, Start(patient.Id, await ClinicalSignOffTests.PractitionerAsync(doctor)));
        (refused.Status, refused.Code).ShouldBe((HttpStatusCode.Forbidden, "encounter.own_name"));

        var own = await second.PostAsync<EncounterDetail>(Encounters, Start(patient.Id, await ClinicalSignOffTests.PractitionerAsync(second)));
        own.PractitionerId.ShouldBe(await ClinicalSignOffTests.PractitionerAsync(second));
    }

    [Fact]
    public async Task An_account_not_linked_to_a_doctor_writes_the_note_it_was_given_but_its_doctor_signs_it()
    {
        var admin = await server.SignInAsync(Users.Admin);
        var doctor = await server.SignInAsync(Users.Doctor);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var author = await ClinicalSignOffTests.PractitionerAsync(doctor);

        var started = await admin.PostAsync<EncounterDetail>(Encounters, Start(patient.Id, author));
        var written = await admin.PutAsync<EncounterDetail>($"{Encounters}/{started.Id}", Note(started.Version, null));
        var refused = await ClinicalRecordTestData.RefusalAsync(admin, HttpMethod.Post, $"{Encounters}/{started.Id}/sign", new SignEncounterRequest(written.Version));
        (refused.Status, refused.Code).ShouldBe((HttpStatusCode.Forbidden, "encounter.doctor_required"));

        var signed = await doctor.PostAsync<EncounterDetail>($"{Encounters}/{started.Id}/sign", new SignEncounterRequest(written.Version));
        signed.SignedByPractitionerId.ShouldBe(author);
    }

    [Fact]
    public async Task Where_the_hospital_lets_any_doctor_amend_any_doctor_signs_a_colleagues_open_note()
    {
        var doctor = await server.SignInAsync(Users.Doctor);
        var third = await server.SignInAsync(Users.ThirdDoctor);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var facility = await ClinicalRecordTestData.FacilityAsync(doctor);
        var open = await doctor.PostAsync<EncounterDetail>(Encounters, Start(patient.Id, null));
        await ClinicalRecordTestData.SetAsync(server, ClinicalSignOff.EncounterAmendByAuthorSetting, false, facility);
        try
        {
            (await third.PostAsync<EncounterDetail>($"{Encounters}/{open.Id}/sign", new SignEncounterRequest(open.Version))).SignedByPractitionerId
                .ShouldBe(await ClinicalSignOffTests.PractitionerAsync(third));
        }
        finally
        {
            await ClinicalRecordTestData.RemoveAsync(server, ClinicalSignOff.EncounterAmendByAuthorSetting, facility);
        }
    }

    [Fact]
    public async Task An_old_note_is_corrected_with_its_follow_up_date_as_it_was_but_a_date_moved_into_the_past_is_refused()
    {
        var doctor = await server.SignInAsync(Users.Doctor);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));
        var started = await doctor.PostAsync<EncounterDetail>(Encounters, Start(patient.Id, null));
        var written = await doctor.PutAsync<EncounterDetail>($"{Encounters}/{started.Id}", Note(started.Version, today.AddDays(7)));
        var signed = await doctor.PostAsync<EncounterDetail>($"{Encounters}/{written.Id}/sign", new SignEncounterRequest(written.Version));

        // Weeks later: the review date has passed, and the doctor corrects the plan.
        var passed = today.AddDays(-10);
        await BackdateFollowUpAsync(signed.Id, passed);
        var old = await doctor.GetAsync<EncounterDetail>($"{Encounters}/{signed.Id}");
        var amended = await doctor.PostAsync<EncounterDetail>($"{Encounters}/{old.Id}/amend", Amend(old, "ECG report added to the plan", passed));
        amended.FollowUpDate.ShouldBe(passed);
        amended.Plan.ShouldBe("Review with the ECG");

        // A date set or moved is still between today and two years ahead.
        (await ClinicalRecordTestData.FieldsAsync(doctor, HttpMethod.Post, $"{Encounters}/{old.Id}/amend", Amend(amended, "Follow-up date corrected", today.AddDays(-1))))
            .ShouldBe(["followUpDate"]);
        (await doctor.PostAsync<EncounterDetail>($"{Encounters}/{old.Id}/amend", Amend(amended, "Follow-up date corrected", today.AddDays(3)))).FollowUpDate
            .ShouldBe(today.AddDays(3));
    }

    [Fact]
    public async Task An_open_note_whose_follow_up_date_has_passed_is_saved_without_moving_it()
    {
        var doctor = await server.SignInAsync(Users.Doctor);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));
        var started = await doctor.PostAsync<EncounterDetail>(Encounters, Start(patient.Id, null));
        var written = await doctor.PutAsync<EncounterDetail>($"{Encounters}/{started.Id}", Note(started.Version, today.AddDays(2)));

        await BackdateFollowUpAsync(written.Id, today.AddDays(-2));
        var current = await doctor.GetAsync<EncounterDetail>($"{Encounters}/{written.Id}");
        (await doctor.PutAsync<EncounterDetail>($"{Encounters}/{current.Id}", Note(current.Version, today.AddDays(-2)))).FollowUpDate.ShouldBe(today.AddDays(-2));
    }

    private static StartEncounterRequest Start(Guid patientId, Guid? practitionerId) =>
        new(patientId, null, null, EncounterType.OutPatient, null, practitionerId, null, "Palpitations");

    private static UpdateEncounterRequest Note(uint version, DateOnly? followUp) => new(
        "Palpitations", "Two days", "Pulse 112/min", "Sinus tachycardia, ?anxiety", "Reassure; review", followUp, null, null, null, null, null, version);

    private static AmendEncounterRequest Amend(EncounterDetail note, string reason, DateOnly? followUp) => new(
        reason, note.ChiefComplaint, note.HistoryOfPresentIllness, note.Examination, note.Assessment, "Review with the ECG", followUp, note.FollowUpAdvice,
        note.ReferralDepartmentId, note.ReferralPractitionerId, note.ReferralExternal, note.ReferralReason, note.Version);

    /// <summary>The note's follow-up date as it would be weeks after the visit: in the past.</summary>
    private async Task BackdateFollowUpAsync(Guid encounterId, DateOnly date)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        await db.Database.ExecuteSqlAsync($"UPDATE clinical.encounters SET follow_up_date = {date} WHERE id = {encounterId}", Ct);
    }
}
