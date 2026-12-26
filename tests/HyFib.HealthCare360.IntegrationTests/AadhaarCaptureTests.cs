using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Patients.Features.FrontOffice;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Patient = HyFib.HealthCare360.Modules.Patients.Domain.Patient;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Aadhaar numbers at registration, OP check-in, admission and the lab counter, and of an in-patient's attendant: asked for once
/// and never needed, taken only with the person's agreement, kept encrypted, shown as the last four digits, and opened in full
/// by the hospital administrator alone, with a reason that stays in the audit trail. A medical camp's are
/// <see cref="CampVisitorTests"/>'.
/// </summary>
public sealed class AadhaarCaptureTests(HospitalServer server)
{
    private const string Patients = "/api/v1/patients";
    private const string Passes = "/api/v1/front-office/visitor-passes";
    private const string Admissions = "/api/v1/inpatient/admissions";
    private const string Reason = "Tracing the person for a legal notice";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_number_given_at_registration_is_kept_encrypted_and_every_desk_finds_it()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var aadhaar = NewAadhaar();

        // Without the tick that they agreed, the number is not taken; without a number, nobody is asked for one.
        var registration = Registration() with { AadhaarNumber = Grouped(aadhaar) };
        using (var refused = await frontOffice.SendRawAsync(HttpMethod.Post, Patients, registration))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await ErrorAsync(refused, "aadhaarConsent")).ShouldBe(AadhaarCustody.ConsentMessage);
        }

        var patient = await TestPatients.RegisterAsync(frontOffice, registration with { AadhaarConsent = true });

        var detail = await frontOffice.GetAsync<PatientDetail>($"{Patients}/{patient.Id}");
        (detail.AadhaarLast4, detail.AadhaarInFull).ShouldBe((aadhaar[^4..], true));
        foreach (var desk in new[] { Users.FrontOffice, Users.Nurse, Users.Lab, Users.Billing })
        {
            var found = await (await server.SignInAsync(desk)).GetAsync<PatientAadhaarDto>(AadhaarOf(patient.Id));
            (found.Last4, found.InFull).ShouldBe((aadhaar[^4..], true), desk);
        }

        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();

        // Who ticked that they agreed, and when.
        var kept = await db.Set<Patient>().AsNoTracking().SingleAsync(p => p.Id == patient.Id, Ct);
        kept.AadhaarConsentBy.ShouldBe((await frontOffice.GetAsync<AuthUser>("/api/v1/auth/me")).Id);
        kept.AadhaarConsentAt.ShouldNotBeNull().ShouldBeInRange(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(1));
        var row = await db.Database.SqlQuery<string>($"SELECT row_to_json(p)::text AS \"Value\" FROM patients.patients p WHERE id = {patient.Id}").SingleAsync(Ct);
        row.ShouldNotContain(aadhaar);
        (await TrailAsync(patient.Id)).ShouldNotContain(aadhaar);
    }

    [Theory]
    [InlineData(Users.FrontOffice)]
    [InlineData(Users.Nurse)]
    [InlineData(Users.Lab)]
    [InlineData(Users.Billing)]
    public async Task A_desk_that_meets_a_patient_without_a_number_adds_it_once(string userName)
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var desk = await server.SignInAsync(userName);
        var patient = await TestPatients.RegisterAsync(frontOffice, Registration());
        var aadhaar = NewAadhaar();
        (await desk.GetAsync<PatientAadhaarDto>(AadhaarOf(patient.Id))).ShouldBe(new PatientAadhaarDto(null, false));

        (await RefusedAsync(desk, AadhaarOf(patient.Id), new RecordPatientAadhaarRequest(aadhaar, Consent: false), HttpStatusCode.BadRequest)).ShouldBeNull();
        (await RefusedAsync(desk, AadhaarOf(patient.Id), new RecordPatientAadhaarRequest("2345 6789 0123", Consent: true), HttpStatusCode.BadRequest)).ShouldBeNull();
        (await desk.PostAsync<PatientAadhaarDto>(AadhaarOf(patient.Id), new RecordPatientAadhaarRequest(Grouped(aadhaar), Consent: true)))
            .ShouldBe(new PatientAadhaarDto(aadhaar[^4..], true));

        // The same number again changes nothing; another is a correction, which is made on the patient's form.
        (await desk.PostAsync<PatientAadhaarDto>(AadhaarOf(patient.Id), new RecordPatientAadhaarRequest(aadhaar, Consent: true))).InFull.ShouldBeTrue();
        (await RefusedAsync(desk, AadhaarOf(patient.Id), new RecordPatientAadhaarRequest(NewAadhaar(), Consent: true), HttpStatusCode.UnprocessableEntity))
            .ShouldBe(PatientAadhaarService.OtherNumberCode);

        // Nor does it go on somebody else's record.
        var other = await TestPatients.RegisterAsync(frontOffice, Registration());
        (await RefusedAsync(desk, AadhaarOf(other.Id), new RecordPatientAadhaarRequest(aadhaar, Consent: true), HttpStatusCode.Conflict)).ShouldBe("patient.aadhaar_in_use");

        var trail = await TrailAsync(patient.Id);
        trail.ShouldContain(PatientAadhaarService.RecordedAction);
        trail.ShouldNotContain(aadhaar);
    }

    [Fact]
    public async Task A_record_with_only_the_last_four_digits_is_completed_with_the_same_number_and_no_other()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var aadhaar = NewAadhaar();
        var patient = await TestPatients.RegisterAsync(frontOffice, Registration() with { AadhaarNumber = aadhaar, AadhaarConsent = true });

        // As HC360 kept it before: the last four digits and the index.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Database
                .ExecuteSqlAsync($"UPDATE patients.patients SET aadhaar_cipher = NULL, aadhaar_consent_at = NULL, aadhaar_consent_by = NULL WHERE id = {patient.Id}", Ct);
        }

        (await frontOffice.GetAsync<PatientAadhaarDto>(AadhaarOf(patient.Id))).ShouldBe(new PatientAadhaarDto(aadhaar[^4..], false));
        (await RefusedAsync(admin, AadhaarOf(patient.Id) + "/open", new OpenAadhaarRequest(Reason), HttpStatusCode.UnprocessableEntity)).ShouldBe(AadhaarOpening.NotKeptCode);
        (await RefusedAsync(frontOffice, AadhaarOf(patient.Id), new RecordPatientAadhaarRequest(NewAadhaar(), Consent: true), HttpStatusCode.UnprocessableEntity))
            .ShouldBe(PatientAadhaarService.OtherNumberCode);

        (await frontOffice.PostAsync<PatientAadhaarDto>(AadhaarOf(patient.Id), new RecordPatientAadhaarRequest(aadhaar, Consent: true))).InFull.ShouldBeTrue();
        (await admin.PostAsync<OpenedAadhaar>(AadhaarOf(patient.Id) + "/open", new OpenAadhaarRequest(Reason))).Number.ShouldBe(Grouped(aadhaar));
    }

    [Fact]
    public async Task Only_the_hospital_administrator_opens_a_number_in_full_and_each_opening_is_recorded_with_its_reason()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var aadhaar = NewAadhaar();
        var patient = await TestPatients.RegisterAsync(frontOffice, Registration() with { AadhaarNumber = aadhaar, AadhaarConsent = true });
        var open = AadhaarOf(patient.Id) + "/open";

        foreach (var userName in new[] { Users.FrontOffice, Users.Nurse, Users.Lab, Users.Billing, Users.Doctor, Users.Pharmacist })
        {
            using var refused = await (await server.SignInAsync(userName)).SendRawAsync(HttpMethod.Post, open, new OpenAadhaarRequest(Reason));
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden, userName);
        }

        await RefusedAsync(admin, open, new OpenAadhaarRequest("Legal"), HttpStatusCode.BadRequest);
        (await TrailAsync(patient.Id)).ShouldNotContain(AadhaarOpening.Action);

        using (var opened = await admin.SendRawAsync(HttpMethod.Post, open, new OpenAadhaarRequest(Reason)))
        {
            opened.StatusCode.ShouldBe(HttpStatusCode.OK);
            opened.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
            (await opened.Content.ReadAsStringAsync(Ct)).ShouldContain(Grouped(aadhaar));
        }

        await using var scope = server.Services.CreateAsyncScope();
        var entry = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .SingleAsync(e => e.PatientId == patient.Id && e.Action == AadhaarOpening.Action, Ct);
        entry.Category.ShouldBe(AuditCategories.PhiAccess);
        entry.Summary.ShouldNotBeNull().ShouldContain(Reason);
        JsonSerializer.Serialize(entry).ShouldNotContain(aadhaar);
        JsonSerializer.Serialize(entry).ShouldNotContain(Grouped(aadhaar));
    }

    [Fact]
    public async Task A_patient_is_found_by_the_number_and_the_search_is_recorded_without_it()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var aadhaar = NewAadhaar();
        var patient = await TestPatients.RegisterAsync(frontOffice, Registration() with { AadhaarNumber = aadhaar, AadhaarConsent = true });

        foreach (var term in new[] { aadhaar, Grouped(aadhaar) })
        {
            var search = Uri.EscapeDataString(term);
            (await frontOffice.GetAsync<PagedResult<PatientListItem>>($"{Patients}?search={search}")).Items.ShouldHaveSingleItem().Id.ShouldBe(patient.Id);
            using var admissions = await frontOffice.SendRawAsync(HttpMethod.Get, $"{Admissions}?search={search}");
            admissions.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await using var scope = server.Services.CreateAsyncScope();
        var grouped = Grouped(aadhaar);
        (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .AnyAsync(e => e.Summary != null && (e.Summary.Contains(aadhaar) || e.Summary.Contains(grouped)), Ct)).ShouldBeFalse();
    }

    [Fact]
    public async Task An_attendants_number_goes_with_the_attendant_on_the_admission()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var consultantId = (await doctor.GetAsync<AuthUser>("/api/v1/auth/me")).PractitionerId
                           ?? throw new InvalidOperationException("The doctor's account is not linked to a practitioner.");
        var patient = await TestPatients.RegisterAsync(frontOffice, Registration());
        var bed = await TestBeds.AddAsync(server, "GWM");
        var aadhaar = NewAadhaar();
        var admit = new AdmitPatientRequest(
            PatientId: patient.Id, BedId: bed.BedId, Type: AdmissionType.Elective, Source: AdmissionSource.OutPatient, SourceVisitId: null,
            DepartmentId: null, AdmittingPractitionerId: consultantId, ConsultantPractitionerId: consultantId,
            ProvisionalDiagnosis: "Elective hernia repair", ReferredBy: null, PayerType: PayerType.Self, PayerId: null, PolicyNumber: null,
            IsMlc: false, MlcNumber: null, ExpectedDischargeDate: null, AttendantName: "Lakshmi", AttendantRelation: "Wife", AttendantPhone: null,
            AdmittedAt: null, Notes: null, AttendantAadhaarNumber: Grouped(aadhaar));

        await RefusedAsync(frontOffice, Admissions, admit, HttpStatusCode.BadRequest);
        await RefusedAsync(frontOffice, Admissions, admit with { AttendantName = null, AttendantAadhaarConsent = true }, HttpStatusCode.BadRequest);
        var admission = await frontOffice.PostAsync<AdmissionCreated>(Admissions, admit with { AttendantAadhaarConsent = true });

        (await StayAsync()).AttendantAadhaarLast4.ShouldBe(aadhaar[^4..]);
        (await frontOffice.GetAsync<PagedResult<AdmissionListItem>>($"{Admissions}?search={aadhaar}")).Items.ShouldHaveSingleItem().Id.ShouldBe(admission.Id);
        (await admin.PostAsync<OpenedAadhaar>($"{Admissions}/{admission.Id}/attendant-aadhaar/open", new OpenAadhaarRequest(Reason))).Number.ShouldBe(Grouped(aadhaar));
        using (var refused = await frontOffice.SendRawAsync(HttpMethod.Post, $"{Admissions}/{admission.Id}/attendant-aadhaar/open", new OpenAadhaarRequest(Reason)))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        await using (var scope = server.Services.CreateAsyncScope())
        {
            var stay = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Admission>().AsNoTracking().SingleAsync(a => a.Id == admission.Id, Ct);
            stay.AttendantAadhaarConsentBy.ShouldBe((await frontOffice.GetAsync<AuthUser>("/api/v1/auth/me")).Id);
            stay.AttendantAadhaarConsentAt.ShouldNotBeNull();
        }

        // An edit that says nothing of it leaves it. With another attendant's name it goes: the number was not theirs.
        await EditAsync(r => r with { Notes = "Wife stays at night" });
        (await StayAsync()).AttendantAadhaarLast4.ShouldBe(aadhaar[^4..]);
        await EditAsync(r => r with { AttendantName = "Senthil", AttendantRelation = "Brother" });
        (await StayAsync()).AttendantAadhaarLast4.ShouldBeNull();

        var brothers = NewAadhaar();
        await EditAsync(r => r with { AttendantAadhaarNumber = brothers, AttendantAadhaarConsent = true });
        (await StayAsync()).AttendantAadhaarLast4.ShouldBe(brothers[^4..]);
        await EditAsync(r => r with { AttendantAadhaarNumber = string.Empty });
        (await StayAsync()).AttendantAadhaarLast4.ShouldBeNull("they asked for it to be taken off");

        var trail = await TrailAsync(patient.Id);
        trail.ShouldNotContain(aadhaar);
        trail.ShouldNotContain(brothers);

        Task<AdmissionDetail> StayAsync() => frontOffice.GetAsync<AdmissionDetail>($"{Admissions}/{admission.Id}");

        async Task EditAsync(Func<UpdateAdmissionRequest, UpdateAdmissionRequest> change)
        {
            var stay = await StayAsync();
            await frontOffice.PutAsync($"{Admissions}/{admission.Id}", change(new UpdateAdmissionRequest(
                DepartmentId: null, ConsultantPractitionerId: consultantId, ProvisionalDiagnosis: "Elective hernia repair", ExpectedDischargeDate: null,
                PolicyNumber: null, IsMlc: false, MlcNumber: null, stay.AttendantName, stay.AttendantRelation, AttendantPhone: null, stay.Notes, stay.Version)));
        }
    }

    [Fact]
    public async Task An_attendants_pass_keeps_the_aadhaar_number_shown_and_a_visitors_only_its_last_four_digits()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var patient = await TestPatients.RegisterAsync(frontOffice, Registration());
        var (attendants, visitors) = (NewAadhaar(), NewAadhaar());
        var attendant = Pass(attendants) with { IsAttendant = true };

        await RefusedAsync(frontOffice, Passes, attendant, HttpStatusCode.BadRequest);
        await RefusedAsync(frontOffice, Passes, attendant with { IdProofNumber = "2345 6789 0123", AadhaarConsent = true }, HttpStatusCode.BadRequest);
        var kept = await frontOffice.PostAsync<JsonElement>(Passes, attendant with { AadhaarConsent = true });
        var visitor = await frontOffice.PostAsync<JsonElement>(Passes, Pass(visitors));

        var found = (await PassesAsync(attendants)).ShouldHaveSingleItem();
        (found.Id, found.IdProofLast4, found.AadhaarInFull).ShouldBe((IdOf(kept), attendants[^4..], true));
        (await admin.PostAsync<OpenedAadhaar>($"{Passes}/{found.Id}/aadhaar/open", new OpenAadhaarRequest(Reason))).Number.ShouldBe(Grouped(attendants));

        (await PassesAsync(visitors)).ShouldBeEmpty("a visitor's ID number is not kept, so nobody is found by it");
        (await RefusedAsync(admin, $"{Passes}/{IdOf(visitor)}/aadhaar/open", new OpenAadhaarRequest(Reason), HttpStatusCode.UnprocessableEntity)).ShouldBe(AadhaarOpening.NotKeptCode);

        IssueVisitorPassRequest Pass(string aadhaar) => new(
            patient.Id, "Ramesh " + Letters(8), "9" + Digits(9), "Son", IssueVisitorPassRequest.AadhaarIdType, Grouped(aadhaar), "With the patient", "Ward 3, bed 12",
            IsAttendant: false, ValidHours: 12);

        async Task<IReadOnlyList<VisitorPassDto>> PassesAsync(string term) =>
            [.. (await frontOffice.GetAsync<PagedResult<VisitorPassDto>>($"{Passes}?search={term}")).Items];
    }

    private static Guid IdOf(JsonElement created) => created.GetProperty("id").GetGuid();

    private static string AadhaarOf(Guid patientId) => $"{Patients}/{patientId}/aadhaar";

    /// <summary>The refusal's code (null for a refusal of a field), after checking its status.</summary>
    private static async Task<string?> RefusedAsync(ApiClient api, string path, object body, HttpStatusCode status)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        var answer = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(status, answer);
        var problem = JsonDocument.Parse(answer).RootElement;
        return problem.TryGetProperty("errors", out _) || !problem.TryGetProperty("code", out var code) ? null : code.GetString();
    }

    private static async Task<string?> ErrorAsync(HttpResponseMessage refused, string field) =>
        JsonDocument.Parse(await refused.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("errors").GetProperty(field)[0].GetString();

    /// <summary>Everything the audit trail holds about the patient, as text.</summary>
    private async Task<string> TrailAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return JsonSerializer.Serialize(await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(e => e.PatientId == patientId).ToListAsync(Ct));
    }

    private static RegisterPatientRequest Registration() => new(
        Title: "Mr.", FirstName: TestPatients.FirstName("Ravi"), MiddleName: null, LastName: "Idproof" + Letters(8), Gender: Gender.Male,
        DateOfBirth: new DateOnly(1970, 1, 1).AddDays(Random.Shared.Next(9000)), AgeYears: null, AgeMonths: null,
        Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
        GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
        EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
        Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
        ConfirmedNotDuplicate: false);

    // Made up: a valid number no other test has used (all the tests of a run share one database), with the first digit 2 to 9 and
    // the one Verhoeff check digit that fits.
    private static string NewAadhaar()
    {
        var start = (char)('2' + Random.Shared.Next(8)) + Digits(10);
        return Enumerable.Range(0, 10).Select(d => start + d).Single(AadhaarNumber.IsAadhaar);
    }

    private static string Grouped(string aadhaar) => $"{aadhaar[..4]} {aadhaar[4..8]} {aadhaar[8..]}";

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
