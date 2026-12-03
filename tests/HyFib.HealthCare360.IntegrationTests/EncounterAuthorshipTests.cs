using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Diagnoses;
using HyFib.HealthCare360.Modules.Clinical.Features.Emr;
using HyFib.HealthCare360.Modules.Clinical.Features.Encounters;
using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Visits;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// An encounter is its author's (maker-checker, slice 15): a doctor starts one in their own name; another doctor writes or
/// signs it, and its diagnoses, only while covering for its author (a handover, the same stay's care team, or for a
/// resident's note the consultant the patient is under), and then signs as themselves, which the note shows; an account
/// not linked to a doctor, or a nurse's, writes the note it was given but never signs it. The note says what the signed-in
/// user may do with it, and the worklist opens each doctor's own note on a visit, so a colleague's open note is left to its
/// author. The follow-up date is checked only where it is set or moved, so an old note is corrected without moving the
/// follow-up it booked; an open note is not signed with one that has passed, which would book no follow-up.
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

        (written.MayWrite, written.MaySign).ShouldBe((true, true));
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
        (written.MayWrite, written.MaySign).ShouldBe((true, false));
        var refused = await ClinicalRecordTestData.RefusalAsync(admin, HttpMethod.Post, $"{Encounters}/{started.Id}/sign", new SignEncounterRequest(written.Version));
        (refused.Status, refused.Code).ShouldBe((HttpStatusCode.Forbidden, "encounter.doctor_required"));

        var signed = await doctor.PostAsync<EncounterDetail>($"{Encounters}/{started.Id}/sign", new SignEncounterRequest(written.Version));
        signed.SignedByPractitionerId.ShouldBe(author);
    }

    [Fact]
    public async Task A_nurse_with_a_practitioner_record_writes_for_the_treating_doctor_whose_doctor_signs()
    {
        var doctor = await server.SignInAsync(Users.Doctor);
        var third = await server.SignInAsync(Users.ThirdDoctor);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var author = await ClinicalSignOffTests.PractitionerAsync(doctor);
        var nurse = await ClinicalSignOffTests.PractitionerAsync(third);
        var kind = await KindAsync(nurse);
        await SetKindAsync(nurse, PractitionerKind.Nurse);
        try
        {
            // A nurse names the treating doctor, as a scribe does: the note is the doctor's.
            var started = await third.PostAsync<EncounterDetail>(Encounters, Start(patient.Id, author));
            started.PractitionerId.ShouldBe(author);
            var written = await third.PutAsync<EncounterDetail>($"{Encounters}/{started.Id}", Note(started.Version, null));
            (written.MayWrite, written.MaySign).ShouldBe((true, false));
            var refused = await ClinicalRecordTestData.RefusalAsync(third, HttpMethod.Post, $"{Encounters}/{started.Id}/sign", new SignEncounterRequest(written.Version));
            (refused.Status, refused.Code).ShouldBe((HttpStatusCode.Forbidden, "encounter.doctor_required"));

            (await doctor.PostAsync<EncounterDetail>($"{Encounters}/{started.Id}/sign", new SignEncounterRequest(written.Version))).SignedByPractitionerId
                .ShouldBe(author);
        }
        finally
        {
            await SetKindAsync(nurse, kind);
        }
    }

    [Fact]
    public async Task A_residents_open_note_is_completed_by_the_consultant_the_patient_came_to_see_and_another_doctor_starts_their_own()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var second = await server.SignInAsync(Users.SecondDoctor);
        var third = await server.SignInAsync(Users.ThirdDoctor);
        var consultant = await ClinicalSignOffTests.PractitionerAsync(doctor);
        var resident = await ClinicalSignOffTests.PractitionerAsync(third);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var visit = await VisitAsync(frontOffice, patient.Id, await DepartmentAsync(frontOffice, consultant), consultant, issueToken: false);
        var kind = await KindAsync(resident);
        await SetKindAsync(resident, PractitionerKind.Resident);
        try
        {
            // The resident sees the patient who came to see the consultant, and writes the note.
            var open = await third.PostAsync<EncounterDetail>(Encounters, ForVisit(patient.Id, visit.Id));
            (open.PractitionerId, open.MayWrite, open.MaySign).ShouldBe((resident, true, true));

            // Another consultant reads it, neither writes nor signs it, and starts a note of their own for the visit.
            var read = await second.GetAsync<EncounterDetail>($"{Encounters}/{open.Id}");
            (read.MayWrite, read.MaySign).ShouldBe((false, false));
            (await ClinicalRecordTestData.RefusalAsync(second, HttpMethod.Put, $"{Encounters}/{open.Id}", Note(open.Version, null)))
                .Code.ShouldBe("encounter.not_author");
            var own = await second.PostAsync<EncounterDetail>(Encounters, ForVisit(patient.Id, visit.Id));
            (own.Id == open.Id, own.PractitionerId).ShouldBe((false, await ClinicalSignOffTests.PractitionerAsync(second)));

            // The consultant the patient came to see completes the resident's note and signs it as themselves.
            var supervised = await doctor.GetAsync<EncounterDetail>($"{Encounters}/{open.Id}");
            (supervised.MayWrite, supervised.MaySign).ShouldBe((true, true));
            var written = await doctor.PutAsync<EncounterDetail>($"{Encounters}/{open.Id}", Note(open.Version, null));
            var signed = await doctor.PostAsync<EncounterDetail>($"{Encounters}/{open.Id}/sign", new SignEncounterRequest(written.Version));
            (signed.PractitionerId, signed.SignedByPractitionerId).ShouldBe((resident, consultant));
        }
        finally
        {
            await SetKindAsync(resident, kind);
        }
    }

    [Fact]
    public async Task The_consultant_supervising_a_resident_continues_the_residents_open_note_from_the_worklist()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var second = await server.SignInAsync(Users.SecondDoctor);
        var third = await server.SignInAsync(Users.ThirdDoctor);
        var consultant = await ClinicalSignOffTests.PractitionerAsync(doctor);
        var resident = await ClinicalSignOffTests.PractitionerAsync(third);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var clinic = await ClinicAsync(admin);
        var visit = await VisitAsync(frontOffice, patient.Id, clinic, consultant, issueToken: true);
        var kind = await KindAsync(resident);
        await SetKindAsync(resident, PractitionerKind.Resident);
        try
        {
            var open = await third.PostAsync<EncounterDetail>(Encounters, ForVisit(patient.Id, visit.Id));

            // The consultant the patient came to see continues the resident's note rather than start a second one.
            (await QueueEntryAsync(doctor, clinic, visit.Id)).ConsultEncounterId.ShouldBe(open.Id);
            (await QueueEntryAsync(second, clinic, visit.Id, consultant)).ConsultEncounterId.ShouldBeNull("another consultant, opening that doctor's queue, starts their own note");
        }
        finally
        {
            await SetKindAsync(resident, kind);
        }
    }

    [Fact]
    public async Task An_in_patient_note_whose_follow_up_date_has_passed_is_signed_as_it_books_no_follow_up()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var doctor = await server.SignInAsync(Users.Doctor);
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));
        var (patient, stay) = await ClinicalSignOffTests.AdmitAsync(admin, await ClinicalSignOffTests.PractitionerAsync(doctor));
        var started = await doctor.PostAsync<EncounterDetail>(Encounters,
            new StartEncounterRequest(patient.Id, null, stay.Id, EncounterType.InPatient, null, null, null, "Fever and cough"));
        var written = await doctor.PutAsync<EncounterDetail>($"{Encounters}/{started.Id}", Note(started.Version, today.AddDays(2)));
        await BackdateFollowUpAsync(written.Id, today.AddDays(-2));
        var current = await doctor.GetAsync<EncounterDetail>($"{Encounters}/{written.Id}");

        (await doctor.PostAsync<EncounterDetail>($"{Encounters}/{current.Id}/sign", new SignEncounterRequest(current.Version))).Status
            .ShouldBe(EncounterStatus.Signed);
    }

    [Fact]
    public async Task On_a_shared_queue_each_doctor_continues_their_own_note_on_the_visit()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var second = await server.SignInAsync(Users.SecondDoctor);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);

        // The department's queue, a clinic of the test's own: the token is the department's, no doctor's.
        var clinic = await ClinicAsync(admin);
        var visit = await VisitAsync(frontOffice, patient.Id, clinic, null, issueToken: true);
        var first = await doctor.PostAsync<EncounterDetail>(Encounters, ForVisit(patient.Id, visit.Id));

        // The second doctor sees the visit's note open, and Start opens no note: they start their own.
        var entry = await QueueEntryAsync(second, clinic, visit.Id);
        (entry.EncounterId, entry.EncounterStatus, entry.ConsultEncounterId).ShouldBe((first.Id, EncounterStatus.InProgress, null));
        var own = await second.PostAsync<EncounterDetail>(Encounters, ForVisit(patient.Id, visit.Id));

        (await QueueEntryAsync(second, clinic, visit.Id)).ConsultEncounterId.ShouldBe(own.Id);
        (await QueueEntryAsync(doctor, clinic, visit.Id)).ConsultEncounterId.ShouldBe(first.Id);
    }

    [Fact]
    public async Task Another_doctor_neither_adds_nor_changes_a_diagnosis_on_a_colleagues_open_note()
    {
        var doctor = await server.SignInAsync(Users.Doctor);
        var second = await server.SignInAsync(Users.SecondDoctor);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var open = await doctor.PostAsync<EncounterDetail>(Encounters, Start(patient.Id, null));
        var added = await doctor.PostAsync<DiagnosisDto>($"{Encounters}/{open.Id}/diagnoses", Diagnosis("Sinus tachycardia"));

        (await ClinicalRecordTestData.RefusalAsync(second, HttpMethod.Post, $"{Encounters}/{open.Id}/diagnoses", Diagnosis("Thyrotoxicosis")))
            .Code.ShouldBe("encounter.not_author");
        (await ClinicalRecordTestData.RefusalAsync(second, HttpMethod.Put, $"/api/v1/emr/diagnoses/{added.Id}",
                new UpdateDiagnosisRequest(DiagnosisType.Final, false, DiagnosisStatus.Active, null, null, added.Version)))
            .Code.ShouldBe("encounter.not_author");
        (await doctor.GetAsync<List<DiagnosisDto>>($"/api/v1/emr/patients/{patient.Id}/diagnoses?encounterId={open.Id}")).ShouldHaveSingleItem()
            .Title.ShouldBe("Sinus tachycardia");

        // Signed, the note's diagnoses are the patient's problem list, which any doctor keeps up to date.
        await doctor.PostAsync<EncounterDetail>($"{Encounters}/{open.Id}/sign", new SignEncounterRequest(open.Version));
        (await second.PutAsync<DiagnosisDto>($"/api/v1/emr/diagnoses/{added.Id}",
                new UpdateDiagnosisRequest(DiagnosisType.Final, true, DiagnosisStatus.Resolved, null, null, added.Version)))
            .Status.ShouldBe(DiagnosisStatus.Resolved);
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
    public async Task An_open_note_whose_follow_up_date_has_passed_is_signed_only_once_the_date_is_moved_or_taken_off()
    {
        var doctor = await server.SignInAsync(Users.Doctor);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));
        var started = await doctor.PostAsync<EncounterDetail>(Encounters, Start(patient.Id, null));
        var written = await doctor.PutAsync<EncounterDetail>($"{Encounters}/{started.Id}", Note(started.Version, today.AddDays(2)));
        await BackdateFollowUpAsync(written.Id, today.AddDays(-2));
        var current = await doctor.GetAsync<EncounterDetail>($"{Encounters}/{written.Id}");

        // Signed as it is, the note would book no follow-up, and no one would know: the doctor is asked for a new date.
        var refused = await ClinicalRecordTestData.RefusalAsync(doctor, HttpMethod.Post, $"{Encounters}/{current.Id}/sign", new SignEncounterRequest(current.Version));
        (refused.Status, refused.Code).ShouldBe((HttpStatusCode.UnprocessableEntity, "encounter.follow_up_passed"));

        var moved = await doctor.PutAsync<EncounterDetail>($"{Encounters}/{current.Id}", Note(current.Version, today.AddDays(7)));
        (await doctor.PostAsync<EncounterDetail>($"{Encounters}/{moved.Id}/sign", new SignEncounterRequest(moved.Version))).FollowUpDate
            .ShouldBe(today.AddDays(7));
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

    private static StartEncounterRequest ForVisit(Guid patientId, Guid visitId) =>
        new(patientId, visitId, null, EncounterType.OutPatient, null, null, null, "Palpitations");

    private static AddDiagnosisRequest Diagnosis(string title) =>
        new(null, title, DiagnosisType.Provisional, true, null, DiagnosisStatus.Active, null);

    private static async Task<Guid> DepartmentAsync(ApiClient frontOffice, Guid practitionerId) =>
        (await frontOffice.GetAsync<JsonElement>($"/api/v1/masters/practitioners/{practitionerId}")).GetProperty("departmentId").GetGuid();

    /// <summary>Front office: checks the patient in, to see <paramref name="practitionerId"/> or the department's next doctor.</summary>
    private static Task<VisitDetail> VisitAsync(ApiClient frontOffice, Guid patientId, Guid departmentId, Guid? practitionerId, bool issueToken) =>
        frontOffice.PostAsync<VisitDetail>("/api/v1/visits", new CreateVisitRequest(
            patientId, VisitType.OutPatient, departmentId, practitionerId, null, PayerType.Self, null, ReferralSource.Self, null, "Palpitations",
            false, null, null, TokenPriority.Normal, IssueToken: issueToken, NotifyPatient: false));

    /// <summary>A clinic of the test's own, whose queue no other test fills.</summary>
    private static async Task<Guid> ClinicAsync(ApiClient admin)
    {
        var code = "WQ" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        return (await admin.PostAsync<JsonElement>("/api/v1/masters/departments", new SaveDepartmentRequest(
            code, $"Shared clinic {code}", DepartmentKind.Clinical, null, null, null, null, null, 900, true, null))).GetProperty("id").GetGuid();
    }

    /// <summary>The visit's entry on the queue <paramref name="doctor"/> sees: their own, or <paramref name="ofPractitioner"/>'s.</summary>
    private static async Task<WorklistQueueEntry> QueueEntryAsync(ApiClient doctor, Guid departmentId, Guid visitId, Guid? ofPractitioner = null) =>
        (await doctor.GetAsync<EmrWorklist>($"/api/v1/emr/worklist?departmentId={departmentId}{(ofPractitioner is { } p ? $"&practitionerId={p}" : "")}"))
            .Queue.Single(q => q.VisitId == visitId);

    private async Task<PractitionerKind> KindAsync(Guid practitionerId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Practitioner>().IgnoreQueryFilters()
            .Where(p => p.Id == practitionerId).Select(p => p.Kind).SingleAsync(Ct);
    }

    /// <summary>Makes a doctor's practitioner record a resident's or a nurse's for a test, and back again after it.</summary>
    private async Task SetKindAsync(Guid practitionerId, PractitionerKind kind)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Practitioner>().IgnoreQueryFilters()
            .Where(p => p.Id == practitionerId).ExecuteUpdateAsync(s => s.SetProperty(p => p.Kind, kind), Ct);
    }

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
