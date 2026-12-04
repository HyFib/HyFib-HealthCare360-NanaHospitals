using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Encounters;
using HyFib.HealthCare360.Modules.Clinical.Features.Prescriptions;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.FrontOffice;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Features.Visits;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Features.Appointments;
using HyFib.HealthCare360.Modules.Scheduling.Features.Availability;
using HyFib.HealthCare360.Modules.VirtualCare.Domain;
using HyFib.HealthCare360.Modules.VirtualCare.Features.Telehealth;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A video consultation over the real API (TEL-01, TEL-04): the front office books it and the booking sends the join
/// link; the doctor starts the call, which opens the telehealth visit, and signs the e-prescription during the call. The
/// patient then hears of the prescription once on each channel: on WhatsApp from Clinical, which tells every out-patient,
/// and by SMS from VirtualCare, which adds it after a video consultation — where the hospital requires the doctor's DSC
/// (ERX-04), both only once the doctor has signed it with their DSC.
/// </summary>
public sealed class TeleconsultationJourneyTests(HospitalServer server)
{
    private const string PrescriptionShared = "prescription.shared";
    private const string ParacetamolCode = "DRG-PCM500";
    private const int CourseDays = 3;

    /// <summary>India Standard Time, the hospital's calendar (no daylight saving).</summary>
    private static readonly TimeSpan IndiaOffset = TimeSpan.FromMinutes(330);

    [Fact]
    public async Task A_video_consultation_prescription_reaches_the_patient_once_on_whatsapp_and_once_by_sms()
    {
        var (patientId, _) = await PrescribeDuringVideoCallAsync();

        // The patient hears of the prescription once on WhatsApp and once by SMS.
        var notices = await PrescriptionNoticesAsync(patientId);
        notices.Count(c => c == NotificationChannel.WhatsApp).ShouldBe(1, "Clinical's WhatsApp message, which VirtualCare must not send again.");
        notices.Count(c => c == NotificationChannel.Sms).ShouldBe(1, "VirtualCare's SMS after a video consultation.");
        notices.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Where_the_dsc_is_required_the_patient_hears_of_it_on_both_channels_only_once_signed_with_it()
    {
        var ct = TestContext.Current.CancellationToken;
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var me = await doctor.GetAsync<AuthUser>("/api/v1/auth/me");
        using var pki = new DscTestPki();
        var root = await pki.InstallAsync(server, ct);
        await DscTestPki.SetPolicyAsync(server, me.FacilityId!.Value, "required", ct);
        try
        {
            var (patientId, prescriptionId) = await PrescribeDuringVideoCallAsync();
            (await PrescriptionNoticesAsync(patientId)).ShouldBeEmpty("Neither WhatsApp nor the SMS goes before the DSC signature.");

            using var certificate = pki.Doctor(await DscTestPki.CertificateNameAsync(server, me.PractitionerId!.Value, ct));
            (await pki.SignAsync(doctor, prescriptionId, certificate)).State.ShouldBe(DigitalSignatureState.Valid);

            (await PrescriptionNoticesAsync(patientId)).ShouldBe([NotificationChannel.WhatsApp, NotificationChannel.Sms], ignoreOrder: true);
        }
        finally
        {
            await DscTestPki.SetPolicyAsync(server, me.FacilityId!.Value, null, ct);
            File.Delete(root);
        }
    }

    /// <summary>
    /// Books a video consultation, starts the call, prescribes paracetamol in the encounter and signs it; the patient and
    /// the signed prescription.
    /// </summary>
    private async Task<(Guid PatientId, Guid PrescriptionId)> PrescribeDuringVideoCallAsync()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();

        // Front office: registers the patient and books a video consultation with the doctor over the phone.
        var patient = await RegisterPatientAsync(frontOffice);
        var slot = await FreeVideoSlotAsync(frontOffice, practitionerId);
        var appointment = await frontOffice.PostAsync<AppointmentDetail>("/api/v1/scheduling/appointments", new BookAppointmentRequest(
            patient.Id, practitionerId, slot.StartsAt, AppointmentChannel.Phone, AppointmentVisitType.New, IsTelehealth: true,
            "Cough and cold for a week", Notes: null));
        appointment.IsTelehealth.ShouldBeTrue();

        // The booking created the video session and sent the patient the join link.
        var day = DateOnly.FromDateTime(slot.StartsAt.ToOffset(IndiaOffset).DateTime);
        var session = (await doctor.GetAsync<List<TelehealthSessionListItem>>($"/api/v1/telehealth/sessions?date={day:O}&practitionerId={practitionerId}"))
            .Single(s => s.AppointmentId == appointment.Id);
        session.Status.ShouldBe(TelehealthStatus.Scheduled);
        session.LinkSent.ShouldBeTrue("The join link goes out with the booking.");

        // The patient agrees on the phone to be seen by video, which the front office records: no call starts without it.
        await frontOffice.PostAsync<JsonElement>($"/api/v1/patients/{patient.Id}/consents",
            new CaptureConsentRequest(ConsentType.Telehealth, null, true, null, null, null, null, "Agreed on the phone when booking"));

        // Doctor: starting the call opens the telehealth visit and puts the appointment in consultation.
        var started = await doctor.PostAsync<TelehealthSessionDetail>($"/api/v1/telehealth/sessions/{session.Id}/start");
        started.Status.ShouldBe(TelehealthStatus.InProgress);
        var visitId = started.VisitId.ShouldNotBeNull("Starting the call creates the visit the doctor documents and prescribes against.");
        (await doctor.GetAsync<VisitDetail>($"/api/v1/visits/{visitId}")).Type.ShouldBe(VisitType.Telehealth);
        (await doctor.GetAsync<AppointmentDetail>($"/api/v1/scheduling/appointments/{appointment.Id}")).Status.ShouldBe(AppointmentStatus.InConsultation);

        // The pharmacy and therapeutics committee has put paracetamol on List O of the Telemedicine Practice Guidelines, which any
        // teleconsultation prescribes; a medicine on no list is not prescribed in a first one (TelemedicineListTests).
        await PutOnListOAsync(ParacetamolCode);

        // During the call: opens the encounter from the visit, prescribes paracetamol and signs the e-prescription.
        var encounter = await doctor.PostAsync<EncounterDetail>("/api/v1/emr/encounters", new StartEncounterRequest(
            patient.Id, visitId, AdmissionId: null, Type: null, DepartmentId: null, PractitionerId: null, TemplateId: null, ChiefComplaint: null));
        encounter.Type.ShouldBe(EncounterType.Telehealth);
        var drug = (await doctor.GetAsync<List<PrescribableDrug>>("/api/v1/emr/drugs?search=Paracetamol")).Single(d => d.Code == ParacetamolCode);
        var prescription = await doctor.PostAsync<PrescriptionDto>("/api/v1/clinical/prescriptions", new CreatePrescriptionRequest(
            patient.Id, encounter.Id, VisitId: null, AdmissionId: null, IsInpatient: false, PractitionerId: null, Notes: null,
            Advice: "Steam inhalation twice a day.", RefillsAllowed: 0,
            [
                new PrescriptionItemRequest(
                    drug.Id, drug.Name, drug.GenericName, drug.Strength, drug.DosageForm, Route: "Oral", Dose: "1 tablet", DoseFrequency.TDS,
                    CustomFrequency: null, DosesPerDay: null, CourseDays, Quantity: null, Instructions: "After food", drug.IsControlled,
                    drug.ControlledSchedule),
            ]));
        prescription.VisitId.ShouldBe(visitId, "A prescription written in the encounter belongs to the telehealth visit.");
        var signed = await doctor.PostAsync<SignPrescriptionResult>($"/api/v1/clinical/prescriptions/{prescription.Id}/sign",
            new SignPrescriptionRequest(OverrideReason: null, AcknowledgeWarnings: false, ConfirmControlledDrugs: false, prescription.Version));
        signed.Prescription.Status.ShouldBe(PrescriptionStatus.Signed);

        // Morphine is Schedule X and NDPS, on the Telemedicine Practice Guidelines' Prohibited List: the doctor writes it, but
        // cannot sign it in a teleconsultation, even confirming the controlled drug.
        var morphine = (await doctor.GetAsync<List<PrescribableDrug>>("/api/v1/emr/drugs?search=Morphine")).Single(d => d.Code == "DRG-MORPH10");
        var prohibited = await doctor.PostAsync<PrescriptionDto>("/api/v1/clinical/prescriptions", new CreatePrescriptionRequest(
            patient.Id, encounter.Id, VisitId: null, AdmissionId: null, IsInpatient: false, PractitionerId: null, Notes: null, Advice: null, RefillsAllowed: 0,
            [
                new PrescriptionItemRequest(
                    morphine.Id, morphine.Name, morphine.GenericName, morphine.Strength, morphine.DosageForm, Route: "IV", Dose: "2 mg", DoseFrequency.STAT,
                    CustomFrequency: null, DosesPerDay: null, 1, Quantity: 1, Instructions: null, morphine.IsControlled, morphine.ControlledSchedule),
            ]));
        using (var refused = await doctor.SendRawAsync(HttpMethod.Post, $"/api/v1/clinical/prescriptions/{prohibited.Id}/sign",
                   new SignPrescriptionRequest(OverrideReason: null, AcknowledgeWarnings: true, ConfirmControlledDrugs: true, prohibited.Version)))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            var body = await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            body.ShouldContain("prescription.telemedicine_prohibited");
            body.ShouldContain("Morphine 10 mg/ml Injection cannot be prescribed in a teleconsultation");
        }

        // Written on the telehealth visit without the encounter, and typed in rather than chosen from the drug master: a
        // controlled medicine is still refused, as the line cannot tell an NDPS drug from a Schedule H1 one.
        var typedIn = await doctor.PostAsync<PrescriptionDto>("/api/v1/clinical/prescriptions", new CreatePrescriptionRequest(
            patient.Id, EncounterId: null, visitId, AdmissionId: null, IsInpatient: false, PractitionerId: null, Notes: null, Advice: null, RefillsAllowed: 0,
            [
                new PrescriptionItemRequest(
                    DrugItemId: null, "Tramadol 50 mg", "Tramadol", "50 mg", "Tablet", Route: "Oral", Dose: "1 tablet", DoseFrequency.STAT,
                    CustomFrequency: null, DosesPerDay: null, 1, Quantity: 1, Instructions: null, IsControlledDrug: true, ControlledSchedule: "H1"),
            ]));
        using (var refused = await doctor.SendRawAsync(HttpMethod.Post, $"/api/v1/clinical/prescriptions/{typedIn.Id}/sign",
                   new SignPrescriptionRequest(OverrideReason: null, AcknowledgeWarnings: true, ConfirmControlledDrugs: true, typedIn.Version)))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldContain("Tramadol 50 mg cannot be prescribed in a teleconsultation");
        }

        // Ends the call.
        (await doctor.PostAsync<TelehealthSessionDetail>($"/api/v1/telehealth/sessions/{session.Id}/end", new EndTelehealthSessionRequest(QualityNotes: null)))
            .Status.ShouldBe(TelehealthStatus.Completed);
        return (patient.Id, prescription.Id);
    }

    internal static Task<PatientCreated> RegisterPatientAsync(ApiClient frontOffice) =>
        frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Ms.", FirstName: TestPatients.FirstName("Lakshmi"), MiddleName: null, LastName: "Video" + Letters(8), Gender: Gender.Female,
            DateOfBirth: new DateOnly(1980, 1, 1).AddDays(Random.Shared.Next(3650)), AgeYears: null, AgeMonths: null,
            Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
            ConfirmedNotDuplicate: false));

    /// <summary>
    /// The doctor's first free video slot in the coming week that starts more than <paramref name="leadMinutes"/> from now:
    /// by default late enough for the desk to book, while the portal, which closes 30 minutes before, needs more. Any day
    /// will do: unlike a clinic visit, which is checked in on its day, a video consultation can be started at any time.
    /// </summary>
    internal static async Task<SlotDto> FreeVideoSlotAsync(ApiClient frontOffice, Guid practitionerId, int leadMinutes = 2)
    {
        var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(IndiaOffset).DateTime);
        var availability = await frontOffice.GetAsync<List<PractitionerAvailability>>(
            $"/api/v1/scheduling/slots?practitionerId={practitionerId}&from={today:O}&to={today.AddDays(6):O}&mode=Telehealth&includeFull=false");
        var earliest = DateTimeOffset.UtcNow.AddMinutes(leadMinutes);
        return availability.SelectMany(a => a.Slots).Where(s => s.Available > 0 && s.StartsAt > earliest).MinBy(s => s.StartsAt)
               ?? throw new InvalidOperationException("The doctor has no free video slot in the coming week.");
    }

    /// <summary>Puts a seeded medicine on List O, as the committee would through the item master and a pharmacist's approval.</summary>
    private async Task PutOnListOAsync(string code)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Modules.SupplyChain.Domain.Item>()
            .Where(i => i.Code == code)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.TelemedicineList, Modules.SupplyChain.Domain.TelemedicineList.O), TestContext.Current.CancellationToken);
    }

    /// <summary>The channel of each <c>prescription.shared</c> message queued for the patient.</summary>
    private async Task<List<NotificationChannel>> PrescriptionNoticesAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        return await db.Set<NotificationLog>().AsNoTracking()
            .Where(l => l.PatientId == patientId && l.TemplateKey == PrescriptionShared)
            .Select(l => l.Channel)
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
