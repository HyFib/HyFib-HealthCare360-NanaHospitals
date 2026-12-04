using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Engagement.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Privacy.Features.Portal;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Features.Portal;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static HyFib.HealthCare360.IntegrationTests.FrontOfficeTestKit;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Consent is the patient's own to give (FO-5). From the portal it is given only by the patient: signed in with a verified
/// number that is theirs alone. A number the family shares, or a family link, says only that someone in the family holds
/// the phone: from such an account marketing and update messages can be switched off, not on, the DPDP nominee is not named
/// or changed, and a video consultation is booked without recording the patient's consent to be seen by video.
/// </summary>
public sealed class PortalConsentGrantTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_number_the_family_shares_switches_messages_off_but_not_on_and_names_no_nominee()
    {
        var desk = await server.SignInAsync(Users.FrontOffice);
        var (mother, phone) = await RegisterAsync(desk, "Annapoorani");
        await RegisterAsync(desk, "Ilango", phone: phone);
        var shared = await server.SignInToPortalAsync(phone);

        await RefusedAsync(shared, HttpMethod.Put, "/api/v1/portal/communication-preferences", new { patientId = mother.Id, marketing = true },
            CommunicationConsentService.PatientOnlyCode);
        (await shared.GetAsync<CommunicationPreferences>($"/api/v1/portal/communication-preferences?patientId={mother.Id}")).Marketing
            .ShouldBeFalse("nothing was recorded");
        await RefusedAsync(shared, HttpMethod.Put, "/api/v1/portal/privacy/nominee",
            new PortalNomineeRequest(mother.Id, "Ravi Rao", "Son", "98" + Digits(8), null), PortalPrivacyEndpoints.NomineePatientOnlyCode);

        // Withdrawing stays as easy as giving: updates switch off from the shared number.
        await shared.PutAsync("/api/v1/portal/communication-preferences", new { patientId = mother.Id, updates = false });
        (await shared.GetAsync<CommunicationPreferences>($"/api/v1/portal/communication-preferences?patientId={mother.Id}")).Updates.ShouldBeFalse();
        await RefusedAsync(shared, HttpMethod.Put, "/api/v1/portal/communication-preferences", new { patientId = mother.Id, updates = true },
            CommunicationConsentService.PatientOnlyCode);
    }

    [Fact]
    public async Task A_family_link_account_gives_no_consent_and_names_no_nominee_for_the_patient()
    {
        var desk = await server.SignInAsync(Users.FrontOffice);
        var (father, _) = await RegisterAsync(desk, "Sundaram");
        var sonPhone = NewMobile();
        await FamilyDeskLinks.LinkAsync(server, desk, father.Id, new LinkFamilyMemberRequest(sonPhone, FamilyRelation.Parent, "Patient", true));
        var son = await server.SignInToPortalAsync(sonPhone);

        await RefusedAsync(son, HttpMethod.Put, "/api/v1/portal/communication-preferences", new { patientId = father.Id, marketing = true },
            CommunicationConsentService.PatientOnlyCode);
        await RefusedAsync(son, HttpMethod.Put, "/api/v1/portal/privacy/nominee",
            new PortalNomineeRequest(father.Id, "Meena Sundaram", "Daughter", "97" + Digits(8), null), PortalPrivacyEndpoints.NomineePatientOnlyCode);
        await RefusedAsync(son, HttpMethod.Delete, $"/api/v1/portal/privacy/nominee?patientId={father.Id}", null, PortalPrivacyEndpoints.NomineePatientOnlyCode);
    }

    [Fact]
    public async Task The_patient_on_a_number_of_their_own_gives_consent_and_names_the_nominee()
    {
        var desk = await server.SignInAsync(Users.FrontOffice);
        var (patient, phone) = await RegisterAsync(desk, "Thilaga");
        var own = await server.SignInToPortalAsync(phone);

        await own.PutAsync("/api/v1/portal/communication-preferences", new { patientId = patient.Id, marketing = true });
        (await own.GetAsync<CommunicationPreferences>($"/api/v1/portal/communication-preferences?patientId={patient.Id}")).Marketing.ShouldBeTrue();
        await own.PutAsync("/api/v1/portal/privacy/nominee", new PortalNomineeRequest(patient.Id, "Ravi Rao", "Husband", "98" + Digits(8), null));
        var nominee = await own.GetAsync<JsonElement>($"/api/v1/portal/privacy/nominee?patientId={patient.Id}");
        nominee.GetProperty("nominee").GetProperty("name").GetString().ShouldBe("Ravi Rao");
    }

    [Fact]
    public async Task A_video_consultation_booked_through_a_family_link_records_no_consent_in_the_patients_name()
    {
        var desk = await server.SignInAsync(Users.FrontOffice);
        var doctor = await DoctorIdAsync(server);
        var (mother, _) = await RegisterAsync(desk, "Saradha");
        var daughterPhone = NewMobile();
        await FamilyDeskLinks.LinkAsync(server, desk, mother.Id, new LinkFamilyMemberRequest(daughterPhone, FamilyRelation.Parent, "Patient", true));
        var daughter = await server.SignInToPortalAsync(daughterPhone);
        var slot = await FreeVideoSlotAsync(desk, doctor);

        var request = new PortalBookAppointmentRequest(
            mother.Id, doctor, slot.StartsAt, AppointmentVisitType.New, IsTelehealth: true, "Knee pain", PayOnline: false, TelehealthConsent: true);
        var booked = await daughter.PostAsync<PortalBookingResult>("/api/v1/portal/appointments", request);

        booked.Appointment.Id.ShouldNotBe(Guid.Empty, "the consultation is booked as asked");
        (await TelehealthConsentsAsync(mother.Id)).ShouldBeEmpty("the doctor takes the patient's own consent at the start of the call");
    }

    private async Task<List<PatientConsent>> TelehealthConsentsAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<PatientConsent>().AsNoTracking()
            .Where(c => c.PatientId == patientId && c.Type == ConsentType.Telehealth)
            .ToListAsync(Ct);
    }

    private static async Task RefusedAsync(ApiClient portal, HttpMethod method, string path, object? body, string code)
    {
        using var response = await portal.SendRawAsync(method, path, body);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync(Ct));
        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        problem.GetProperty("code").GetString().ShouldBe(code);
    }

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));
}
