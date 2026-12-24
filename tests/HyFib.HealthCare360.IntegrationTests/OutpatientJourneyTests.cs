using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Integrations.Domain;
using HyFib.HealthCare360.Integrations.Features.Admin;
using HyFib.HealthCare360.Modules.Analytics.Domain.Journeys;
using HyFib.HealthCare360.Modules.Analytics.Features.Journeys;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Charges;
using HyFib.HealthCare360.Modules.Billing.Features.Payments;
using HyFib.HealthCare360.Modules.Billing.Features.Shifts;
using HyFib.HealthCare360.Modules.Billing.Features.Tariffs;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Diagnoses;
using HyFib.HealthCare360.Modules.Clinical.Features.Emr;
using HyFib.HealthCare360.Modules.Clinical.Features.Encounters;
using HyFib.HealthCare360.Modules.Clinical.Features.Orders;
using HyFib.HealthCare360.Modules.Clinical.Features.Prescriptions;
using HyFib.HealthCare360.Modules.Clinical.Features.Vitals;
using HyFib.HealthCare360.Modules.Diagnostics.Domain;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabOrders;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabReports;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabResults;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabSamples;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Features.Queue;
using HyFib.HealthCare360.Modules.Patients.Features.Visits;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Queue;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Sales;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Features.Appointments;
using HyFib.HealthCare360.Modules.Scheduling.Features.Availability;
using HyFib.HealthCare360.Modules.Scheduling.Features.Portal;
using HyFib.HealthCare360.Modules.Scheduling.Features.Schedules;
using HyFib.HealthCare360.Modules.Scheduling.Features.Waitlist;
using HyFib.HealthCare360.Modules.Scheduling.Services;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stores;
using HyFib.HealthCare360.Modules.SupplyChain.Services;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using BillPaymentMode = HyFib.HealthCare360.Modules.Billing.Domain.PaymentMode;
using BillPaymentRequest = HyFib.HealthCare360.Modules.Billing.Features.Payments.CollectPaymentRequest;
using PharmacyPaymentMode = HyFib.HealthCare360.Modules.Pharmacy.Domain.PaymentMode;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The out-patient journey that SRS §9 makes a release condition: register → appointment → consult → lab → pharmacy →
/// bill. Every step goes through the real HTTP API, signed in as the member of staff who does it in the hospital, and
/// checks what the step changed: statuses, the report, the stock, the bill and the payments. Two product rules set the
/// order: an out-patient test is paid before its sample is drawn, so the OP bill (registration, consultation, lab test)
/// is settled before the lab collects; and the pharmacy sells the medicines on its own GST invoice, paid at its counter.
/// The journeys run with the out-patient steps mandatory, as the hospital runs them (SRS 2.3.D): the nurse takes the vital
/// signs before the doctor starts, and the visit is completed only once its consultation bill and its medicines are settled.
/// </summary>
public sealed class OutpatientJourneyTests(HospitalServer server)
{
    private const string Complaint = "Fever and body ache for three days";
    private const string CrpCode = "LAB-CRP";
    private const string CrpValue = "3.2";
    private const string ParacetamolCode = "DRG-PCM500";
    private const int CourseDays = 3;

    /// <summary>India Standard Time, the hospital's calendar (no daylight saving).</summary>
    private static readonly TimeSpan IndiaOffset = TimeSpan.FromMinutes(330);

    [Fact]
    public async Task A_new_patient_is_registered_seen_tested_treated_and_billed()
    {
        // Messages to the patient go to the integrations simulator, so the journey can see what the patient receives.
        await using var email = await EmailToSimulatorAsync();
        await using var steps = await StepsMandatoryAsync();

        // Front office: registers a new patient, books today's slot with the doctor and checks the patient in.
        var patient = await FrontOfficeRegistersBooksAndChecksInAsync();

        // Nurse: takes the patient's vital signs for the visit before the doctor sees the patient.
        await NurseTakesTheVitalsAsync(patient);

        // Doctor: sees the patient, writes the notes and a diagnosis, orders a CRP and signs an e-prescription; the
        // consultation over, the visit waits for the bill and the medicines.
        var consultation = await DoctorConsultsAsync(patient);

        // Lab: the sample is waiting to be drawn, but an out-patient test is drawn only once it is paid.
        var labWork = await LabFindsTheUnpaidSampleAsync(patient);

        // Billing: the OP bill of the visit (registration, consultation, lab test) is finalized and paid in full.
        var bill = await BillingCollectsTheOpBillAsync(patient, consultation, labWork);

        // Lab: draws, receives and results the sample; the pathologist verifies it and releases the report.
        var reportId = await LabReportsTheTestAsync(patient, labWork);

        // Doctor: the released report is on the patient's record.
        await DoctorSeesTheReportAsync(patient, consultation, reportId);

        // The patient gets the report: the copy printed at the counter, the PDF on the portal, and by e-mail.
        await ThePatientGetsTheReportAsync(patient, reportId);

        // Pharmacist: dispenses the e-prescription from the queue, FEFO, on the pharmacy's GST invoice, paid at the counter.
        var sale = await PharmacistDispensesAsync(patient, consultation);

        // The patient leaves owing nothing: every service of the visit is on the paid OP bill, and the medicines, which
        // the pharmacy sells on its own GST invoice (SRS MB-06, PH-01/02) rather than on the OP bill, are paid too.
        await NothingIsLeftToPayAsync(patient, bill, sale);

        // Front office: completes the visit, every step of its journey done; the booking is completed with it.
        await TheDeskCompletesTheVisitAsync(patient);
    }

    /// <summary>
    /// The same journey started by the patient on the portal, paid online, and followed to the visit's closing: at every
    /// hand-off the module that takes over has the work (the desk the paid booking, the queue the token, the lab the order,
    /// billing the charges, the pharmacy the prescription), and the patient's pipeline, read only from those records,
    /// moves to the stage the hand-off proves.
    /// </summary>
    [Fact]
    public async Task A_patient_who_booked_and_paid_on_the_portal_is_followed_through_every_hand_off_to_the_visit_closing()
    {
        await using var gateway = await BookingPaidTwiceTests.PaymentsToSimulatorAsync(server);
        await using var steps = await StepsMandatoryAsync();
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);

        // Booking: the patient books on the portal and pays online; the desk sees the booking paid.
        var patient = await PatientBooksAndPaysOnThePortalThenChecksInAsync(frontOffice);
        var op = await OutpatientAsync(frontOffice, patient.PatientId);
        (op.Id, op.Status).ShouldBe((patient.VisitId, JourneyStatus.Active));
        op.Current.ShouldNotBeNull().Key.ShouldBe("checked-in", "check-in hands the patient to the queue");

        // Queue → consultation: the nurse takes the vital signs; the doctor calls the token, sees the patient, orders a CRP
        // and prescribes; the visit stays open for the tests and the medicines.
        await NurseTakesTheVitalsAsync(patient);
        var consultation = await DoctorConsultsAsync(patient, endsVisit: false);
        op = await OutpatientAsync(frontOffice, patient.PatientId);
        op.Current.ShouldNotBeNull().Key.ShouldBe("consultation-signed");
        Stage(op, "called").State.ShouldBe(StageState.Done, "the queue handed the patient to the doctor");
        Stage(op, "investigations-done").Detail.ShouldBe("0 of 1 resulted", "the order reached the lab");
        Stage(op, "dispensed").Detail.ShouldBe("Waiting at the pharmacy", "the prescription reached the pharmacy");

        // Lab: the tube waits, not drawn until the test is paid.
        var labWork = await LabFindsTheUnpaidSampleAsync(patient);

        // Payment: billing finds every charge of the visit, and the bill paid clears the lab's payment gate.
        var bill = await BillingSettlesTheVisitAsync(patient);
        op = await OutpatientAsync(frontOffice, patient.PatientId);
        Reached(Stage(op, "billed")).ShouldBeTrue();
        Reached(Stage(op, "paid")).ShouldBeTrue();
        var lab = (await frontOffice.GetAsync<PatientJourneys>($"/api/v1/patients/{patient.PatientId}/journey")).LabOrders.ShouldHaveSingleItem();
        Reached(lab.Stages.Single(s => s.Key == "payment-cleared")).ShouldBeTrue();

        // Sample → result: collected, received, resulted and verified; the report released completes the investigation.
        await LabReportsTheTestAsync(patient, labWork);
        Reached(Stage(await OutpatientAsync(frontOffice, patient.PatientId), "investigations-done")).ShouldBeTrue();

        // Pharmacy: the prescription is dispensed.
        var sale = await PharmacistDispensesAsync(patient, consultation);
        Reached(Stage(await OutpatientAsync(frontOffice, patient.PatientId), "dispensed")).ShouldBeTrue();

        // Visit closed: by the desk, once all of it is done; the booking is completed with it.
        await TheDeskCompletesTheVisitAsync(patient);
        op = await OutpatientAsync(frontOffice, patient.PatientId);
        (op.Status, op.Current).ShouldBe((JourneyStatus.Completed, (JourneyStage?)null));
        op.Stages.ShouldAllBe(s => s.State == StageState.Done, "every hand-off of the visit happened");
        (await AppointmentAsync(frontOffice, patient.AppointmentId)).Status.ShouldBe(AppointmentStatus.Completed);
        await NothingIsLeftToPayAsync(patient, bill, sale);
    }

    [Fact]
    public async Task One_portal_account_holds_only_so_many_upcoming_bookings_and_a_cancelled_one_frees_its_place()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var phone = "6" + RandomDigits(9);
        var registered = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Ms.", FirstName: TestPatients.FirstName("Revathi"), MiddleName: null, LastName: "Limit" + RandomLetters(8), Gender: Gender.Female,
            DateOfBirth: new DateOnly(1985, 1, 1).AddDays(Random.Shared.Next(365 * 15)), AgeYears: null, AgeMonths: null,
            Phone: phone, AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
            ConfirmedNotDuplicate: false));
        var doctorAccount = await server.SignInAsync(HospitalServer.Users.Doctor);
        var practitionerId = (await doctorAccount.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var doctor = await frontOffice.GetAsync<PractitionerDto>($"/api/v1/masters/practitioners/{practitionerId}");
        var slot = await FreeSlotAheadAsync(frontOffice, doctor);
        var portal = await server.SignInToPortalAsync(phone);
        PortalBookAppointmentRequest Request(DateTimeOffset at) =>
            new(registered.Id, doctor.Id, at, AppointmentVisitType.New, IsTelehealth: false, Complaint, PayOnline: false);

        // The limit is the administrator's (1 here, for the test; 5 by default), for every booking the account holds.
        await LimitAsync(1);
        try
        {
            var first = await portal.PostAsync<PortalBookingResult>("/api/v1/portal/appointments", Request(slot.StartsAt));
            using (var second = await portal.SendRawAsync(HttpMethod.Post, "/api/v1/portal/appointments", Request(slot.StartsAt.AddHours(1))))
            {
                second.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
                (await second.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldContain(PortalAppointmentEndpoints.UpcomingLimitCode);
            }

            // Cancelled, the booking no longer counts: the account books again.
            await portal.PostAsync($"/api/v1/portal/appointments/{first.Appointment.Id}/cancel", new PortalCancelAppointmentRequest("Changed my plans"));
            var again = await portal.PostAsync<PortalBookingResult>("/api/v1/portal/appointments", Request(slot.StartsAt));
            again.Appointment.Status.ShouldBe(AppointmentStatus.Booked);

            // Moved by the desk to another time, it is still the account's booking: the account is still at its limit.
            var later = await FirstFreeSlotAsync(frontOffice, doctor.Id, IndiaDay(slot.StartsAt), after: slot.StartsAt);
            later.ShouldNotBeNull("the doctor has a later free slot");
            await frontOffice.PostAsync<JsonElement>($"/api/v1/scheduling/appointments/{again.Appointment.Id}/reschedule",
                new RescheduleAppointmentRequest(later.StartsAt, null, null, "Doctor's clinic moved", NotifyPatient: false));
            using (var afterMove = await portal.SendRawAsync(HttpMethod.Post, "/api/v1/portal/appointments", Request(slot.StartsAt)))
            {
                afterMove.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
                (await afterMove.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldContain(PortalAppointmentEndpoints.UpcomingLimitCode);
            }
        }
        finally
        {
            await LimitAsync(null);
        }
    }

    [Fact]
    public async Task A_portal_waitlist_entry_booked_at_the_desk_counts_towards_the_accounts_limit()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var phone = "6" + RandomDigits(9);
        var registered = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Ms.", FirstName: TestPatients.FirstName("Revathi"), MiddleName: null, LastName: "Waits" + RandomLetters(8), Gender: Gender.Female,
            DateOfBirth: new DateOnly(1985, 1, 1).AddDays(Random.Shared.Next(365 * 15)), AgeYears: null, AgeMonths: null,
            Phone: phone, AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
            ConfirmedNotDuplicate: false));
        var doctorAccount = await server.SignInAsync(HospitalServer.Users.Doctor);
        var practitionerId = (await doctorAccount.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var doctor = await frontOffice.GetAsync<PractitionerDto>($"/api/v1/masters/practitioners/{practitionerId}");
        var slot = await FreeSlotAheadAsync(frontOffice, doctor);
        var portal = await server.SignInToPortalAsync(phone);
        var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(IndiaOffset).DateTime);

        // The account joins the waitlist; the desk books the slot freed for it.
        var entry = await portal.PostAsync<JsonElement>("/api/v1/portal/waitlist", new PortalJoinWaitlistRequest(
            registered.Id, doctor.Id, today, today.AddDays(7), PreferredSession.Any, IsTelehealth: false, Notes: null));
        await LimitAsync(1);
        try
        {
            await frontOffice.PostAsync<JsonElement>($"/api/v1/scheduling/waitlist/{entry.GetProperty("id").GetGuid()}/book",
                new BookFromWaitlistRequest(slot.StartsAt, AppointmentVisitType.New, "Freed slot"));

            // That booking is the account's: at a limit of 1, it books no other.
            using var another = await portal.SendRawAsync(HttpMethod.Post, "/api/v1/portal/appointments", new PortalBookAppointmentRequest(
                registered.Id, doctor.Id, slot.StartsAt.AddHours(1), AppointmentVisitType.New, IsTelehealth: false, Complaint, PayOnline: false));
            another.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await another.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldContain(PortalAppointmentEndpoints.UpcomingLimitCode);

            // Nor does the desk book another of its waitlist entries past the limit.
            var secondAccount = await server.SignInAsync(HospitalServer.Users.SecondDoctor);
            var secondId = (await secondAccount.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
            var second = await frontOffice.GetAsync<PractitionerDto>($"/api/v1/masters/practitioners/{secondId}");
            var secondSlot = await FreeSlotAheadAsync(frontOffice, second);
            var secondEntry = await portal.PostAsync<JsonElement>("/api/v1/portal/waitlist", new PortalJoinWaitlistRequest(
                registered.Id, second.Id, today, today.AddDays(7), PreferredSession.Any, IsTelehealth: false, Notes: null));
            using var overLimit = await frontOffice.SendRawAsync(HttpMethod.Post, $"/api/v1/scheduling/waitlist/{secondEntry.GetProperty("id").GetGuid()}/book",
                new BookFromWaitlistRequest(secondSlot.StartsAt, AppointmentVisitType.New, "Freed slot"));
            overLimit.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await overLimit.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldContain(PortalAppointmentEndpoints.UpcomingLimitCode);
        }
        finally
        {
            await LimitAsync(null);
        }
    }

    [Fact]
    public async Task A_portal_booking_whose_time_passed_moved_ahead_at_the_desk_is_held_to_the_accounts_limit()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var phone = "6" + RandomDigits(9);
        var registered = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Ms.", FirstName: TestPatients.FirstName("Revathi"), MiddleName: null, LastName: "Late" + RandomLetters(8), Gender: Gender.Female,
            DateOfBirth: new DateOnly(1985, 1, 1).AddDays(Random.Shared.Next(365 * 15)), AgeYears: null, AgeMonths: null,
            Phone: phone, AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
            ConfirmedNotDuplicate: false));
        var doctors = new List<PractitionerDto>();
        foreach (var user in new[] { HospitalServer.Users.Doctor, HospitalServer.Users.SecondDoctor })
        {
            var account = await server.SignInAsync(user);
            var id = (await account.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
            doctors.Add(await frontOffice.GetAsync<PractitionerDto>($"/api/v1/masters/practitioners/{id}"));
        }

        var first = await FreeSlotAheadAsync(frontOffice, doctors[0]);
        var second = await FreeSlotAheadAsync(frontOffice, doctors[1]);
        var portal = await server.SignInToPortalAsync(phone);
        await LimitAsync(1);
        try
        {
            // Booked online, then its time passed (moved into the past here, past the week a slot ahead is found in): it no
            // longer counts, so the account books another.
            var missed = await portal.PostAsync<PortalBookingResult>("/api/v1/portal/appointments", new PortalBookAppointmentRequest(
                registered.Id, doctors[0].Id, first.StartsAt, AppointmentVisitType.New, IsTelehealth: false, Complaint, PayOnline: false));
            await using (var scope = server.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Appointment>().IgnoreQueryFilters()
                    .Where(a => a.Id == missed.Appointment.Id)
                    .ExecuteUpdateAsync(u => u.SetProperty(a => a.StartsAt, a => a.StartsAt.AddDays(-9)).SetProperty(a => a.EndsAt, a => a.EndsAt.AddDays(-9)),
                        TestContext.Current.CancellationToken);
            }

            await portal.PostAsync<PortalBookingResult>("/api/v1/portal/appointments", new PortalBookAppointmentRequest(
                registered.Id, doctors[1].Id, second.StartsAt, AppointmentVisitType.New, IsTelehealth: false, Complaint, PayOnline: false));

            // The desk moving the missed one ahead would give the account a second upcoming booking: refused at a limit of 1.
            using var moved = await frontOffice.SendRawAsync(HttpMethod.Post, $"/api/v1/scheduling/appointments/{missed.Appointment.Id}/reschedule",
                new RescheduleAppointmentRequest(first.StartsAt, null, null, "Missed; booked again", NotifyPatient: false));
            moved.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await moved.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldContain(PortalAppointmentEndpoints.UpcomingLimitCode);
        }
        finally
        {
            await LimitAsync(null);
        }
    }

    [Fact]
    public async Task Two_portal_bookings_made_at_once_cannot_both_pass_the_limit()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var phone = "6" + RandomDigits(9);
        var registered = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Ms.", FirstName: TestPatients.FirstName("Revathi"), MiddleName: null, LastName: "Race" + RandomLetters(8), Gender: Gender.Female,
            DateOfBirth: new DateOnly(1985, 1, 1).AddDays(Random.Shared.Next(365 * 15)), AgeYears: null, AgeMonths: null,
            Phone: phone, AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
            ConfirmedNotDuplicate: false));
        // A free slot ahead with each of two doctors (one patient books one appointment a day with a doctor).
        var slots = new List<(Guid PractitionerId, DateTimeOffset StartsAt)>();
        foreach (var user in new[] { HospitalServer.Users.Doctor, HospitalServer.Users.SecondDoctor })
        {
            var account = await server.SignInAsync(user);
            var id = (await account.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
            var doctor = await frontOffice.GetAsync<PractitionerDto>($"/api/v1/masters/practitioners/{id}");
            slots.Add((id, (await FreeSlotAheadAsync(frontOffice, doctor)).StartsAt));
        }

        var portal = await server.SignInToPortalAsync(phone);

        // The limit is 1: of two bookings sent at once, from two tabs, one is made and the other refused.
        await LimitAsync(1);
        try
        {
            var answers = await Task.WhenAll(slots.Select(async slot =>
            {
                using var response = await portal.SendRawAsync(HttpMethod.Post, "/api/v1/portal/appointments", new PortalBookAppointmentRequest(
                    registered.Id, slot.PractitionerId, slot.StartsAt, AppointmentVisitType.New, IsTelehealth: false, Complaint, PayOnline: false));
                return (response.StatusCode, Body: await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            }));
            answers.Count(a => a.StatusCode == HttpStatusCode.Created).ShouldBe(1, string.Join(" | ", answers.Select(a => a.Body)));
            answers.Single(a => a.StatusCode != HttpStatusCode.Created).Body.ShouldContain(PortalAppointmentEndpoints.UpcomingLimitCode);
        }
        finally
        {
            await LimitAsync(null);
        }
    }

    private Task LimitAsync(int? limit) => SettingAsync(SchedulingSettings.PortalUpcomingLimitKey, limit);

    /// <summary>Sets a scheduling setting hospital-wide, or with null removes it, so that its default applies again.</summary>
    private async Task SettingAsync(string key, int? value)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
        if (value is { } set)
        {
            await settings.SetAsync(key, set, cancellationToken: TestContext.Current.CancellationToken);
        }
        else
        {
            await settings.RemoveAsync(key, null, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>
    /// The patient, registered at the desk once, books today's slot on the portal and pays online (the training gateway);
    /// on arrival the desk checks the paid booking in, which opens the visit and its queue token.
    /// </summary>
    private async Task<CheckedInPatient> PatientBooksAndPaysOnThePortalThenChecksInAsync(ApiClient frontOffice)
    {
        var surname = "Portal" + RandomLetters(8);
        var phone = "6" + RandomDigits(9);
        var registered = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Ms.", FirstName: TestPatients.FirstName("Divya"), MiddleName: null, LastName: surname, Gender: Gender.Female,
            DateOfBirth: new DateOnly(1985, 1, 1).AddDays(Random.Shared.Next(365 * 15)), AgeYears: null, AgeMonths: null,
            Phone: phone, AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
            ConfirmedNotDuplicate: false));
        var doctorAccount = await server.SignInAsync(HospitalServer.Users.Doctor);
        var practitionerId = (await doctorAccount.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var doctor = await frontOffice.GetAsync<PractitionerDto>($"/api/v1/masters/practitioners/{practitionerId}");
        // Only today's booking can be checked in, and online booking closes 30 minutes before the slot: from about 23:14 IST
        // no slot that far ahead is left before midnight, and waiting for the next day took CI past its timeout. So for this
        // booking the portal closes when the slot starts, and the slot needs only the desk's lead.
        var slot = await FreeSlotTodayAsync(frontOffice, doctor);

        var portal = await server.SignInToPortalAsync(phone);
        PortalBookingResult booked;
        await SettingAsync(SchedulingSettings.OnlineCutoffKey, 0);
        try
        {
            booked = await portal.PostAsync<PortalBookingResult>("/api/v1/portal/appointments", new PortalBookAppointmentRequest(
                registered.Id, doctor.Id, slot.StartsAt, AppointmentVisitType.New, IsTelehealth: false, Complaint, PayOnline: true));
        }
        finally
        {
            await SettingAsync(SchedulingSettings.OnlineCutoffKey, null);
        }
        var order = booked.Payment.ShouldNotBeNull("The training gateway takes the payment.").OrderId;
        await BookingPaidTwiceTests.SetSimulatorAsync(server, order, SimulatorTransactionStatus.Captured);
        (await portal.PostAsync<PortalAppointment>($"/api/v1/portal/appointments/{booked.Appointment.Id}/payment/verify")).PaymentStatus
            .ShouldBe(AppointmentPaymentStatus.PaidOnline);

        // The desk sees the booking as the portal made it, paid and so confirmed; checking it in opens the visit with a waiting token.
        var appointment = await AppointmentAsync(frontOffice, booked.Appointment.Id);
        (appointment.Channel, appointment.PaymentStatus, appointment.Status).ShouldBe(
            (AppointmentChannel.Portal, AppointmentPaymentStatus.PaidOnline, AppointmentStatus.Confirmed));
        var checkIn = await frontOffice.PostAsync<CheckInResult>(
            $"/api/v1/scheduling/appointments/{appointment.Id}/check-in", new CheckInAppointmentRequest());
        var visit = await frontOffice.GetAsync<VisitDetail>($"/api/v1/visits/{checkIn.VisitId}");
        (visit.Status, visit.Type, visit.AppointmentId).ShouldBe((VisitStatus.Open, VisitType.OutPatient, appointment.Id));
        visit.Origin.ShouldBe(VisitOrigin.Appointment, "The visit came from the booking.");
        var token = visit.Token.ShouldNotBeNull("The desk's check-in hands the patient to the department queue.");
        token.Status.ShouldBe(TokenStatus.Waiting);
        return new CheckedInPatient(registered.Id, registered.Uhid, phone, doctor, appointment.Id, appointment.FeeAmount, appointment.Room, visit.Id, token.Id);
    }

    /// <summary>
    /// Billing drafts the visit's bills from every charge the modules posted: one for the consultation charged at check-in, one
    /// for the test the doctor ordered. The test's is finalized first and paid at the counter, and leaves the money paid online
    /// for the consultation it was paid for. Returns the consultation's bill.
    /// </summary>
    private async Task<BillDetail> BillingSettlesTheVisitAsync(CheckedInPatient patient)
    {
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);

        // The money paid online is receipted as an advance in the background.
        for (var tries = 0; (await billing.GetAsync<PatientDues>($"/api/v1/billing/patients/{patient.PatientId}/dues")).AdvanceBalance == 0m; tries++)
        {
            tries.ShouldBeLessThan(60, "The online prepayment was never receipted.");
            await Task.Delay(500, TestContext.Current.CancellationToken);
        }

        var draft = await billing.PostAsync<BillDetail>("/api/v1/billing/bills", new CreateBillRequest(patient.VisitId, PatientId: null, ChargeIds: null));
        draft.OpKind.ShouldBe(OpBillKind.Consultation);
        draft.Lines.ShouldNotContain(l => l.ServiceCode == CrpCode, "Investigations are billed apart from the consultation.");
        var tests = await billing.GetAsync<BillDetail>($"/api/v1/billing/bills/{draft.VisitBills.ShouldNotBeNull().ShouldHaveSingleItem().Id}");
        tests.OpKind.ShouldBe(OpBillKind.Investigation);
        tests.Lines.ShouldHaveSingleItem("The test the doctor ordered was charged to the visit.").ServiceCode.ShouldBe(CrpCode);

        tests = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{tests.Id}/finalize", new BillVersionRequest(tests.Version));
        tests.PaidAmount.ShouldBe(0m, "The money paid online was for the consultation, which is not billed yet.");
        await PayAsync(tests);

        var bill = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}/finalize", new BillVersionRequest(draft.Version));
        bill.PaidAmount.ShouldBeGreaterThan(0m, "The consultation was paid online.");
        return await PayAsync(bill);

        async Task<BillDetail> PayAsync(BillDetail due)
        {
            if (due.DueAmount > 0)
            {
                await OpenCounterShiftAsync(billing);
                await billing.PostAsync<ReceiptDto>("/api/v1/billing/receipts", new BillPaymentRequest(
                    due.Id, [new PaymentLineInput(BillPaymentMode.Cash, due.DueAmount, null, null, null, null, null, null)], Notes: null));
            }

            var paid = await billing.GetAsync<BillDetail>($"/api/v1/billing/bills/{due.Id}");
            (paid.Status, paid.DueAmount).ShouldBe((BillStatus.Paid, 0m));
            return paid;
        }
    }

    private static async Task<JourneyDto> OutpatientAsync(ApiClient api, Guid patientId) =>
        (await api.GetAsync<PatientJourneys>($"/api/v1/patients/{patientId}/journey")).Outpatient.ShouldNotBeNull();

    private static JourneyStage Stage(JourneyDto journey, string key) => journey.Stages.Single(s => s.Key == key);

    /// <summary>The stage happened: done, or, the one reached last, where the patient is now.</summary>
    private static bool Reached(JourneyStage stage) => stage.State is StageState.Done or StageState.Current && stage.At is not null;

    private async Task<CheckedInPatient> FrontOfficeRegistersBooksAndChecksInAsync()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);

        // A patient of this test alone: a first name no other patient has keeps the duplicate check quiet.
        var firstName = TestPatients.FirstName("Ravi");
        var surname = "Journey" + RandomLetters(8);
        var phone = "9" + RandomDigits(9);
        var registered = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mr.", FirstName: firstName, MiddleName: null, LastName: surname, Gender: Gender.Male,
            DateOfBirth: new DateOnly(1970, 1, 1).AddDays(Random.Shared.Next(365 * 30)), AgeYears: null, AgeMonths: null,
            Phone: phone, AlternatePhone: null, Email: $"ravi.{surname}@example.org", Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
            ConfirmedNotDuplicate: false));
        var record = await frontOffice.GetAsync<PatientDetail>($"/api/v1/patients/{registered.Id}");
        record.Uhid.ShouldBe(registered.Uhid, "Registration allocates the UHID.");
        record.FullName.ShouldBe($"{firstName} {surname}");

        // The consultant the doctor account belongs to, and a free slot with them today.
        var doctorAccount = await server.SignInAsync(HospitalServer.Users.Doctor);
        var practitionerId = (await doctorAccount.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var doctor = await frontOffice.GetAsync<PractitionerDto>($"/api/v1/masters/practitioners/{practitionerId}");
        var slot = await FreeSlotTodayAsync(frontOffice, doctor);

        var appointment = await frontOffice.PostAsync<AppointmentDetail>("/api/v1/scheduling/appointments", new BookAppointmentRequest(
            registered.Id, doctor.Id, slot.StartsAt, AppointmentChannel.Phone, AppointmentVisitType.New, IsTelehealth: false, Complaint, Notes: null));
        appointment.Status.ShouldBe(AppointmentStatus.Booked);
        appointment.StartsAt.ShouldBe(slot.StartsAt);
        appointment.FeeAmount.ShouldBe(doctor.ConsultationFeeNew, "The fee quoted at booking is the doctor's fee for a new visit.");

        // The patient arrives: check-in starts the visit and issues a queue token.
        var checkIn = await frontOffice.PostAsync<CheckInResult>(
            $"/api/v1/scheduling/appointments/{appointment.Id}/check-in", new CheckInAppointmentRequest());
        checkIn.LinkedExistingVisit.ShouldBeFalse("A new patient has no earlier visit today.");
        var visit = await frontOffice.GetAsync<VisitDetail>($"/api/v1/visits/{checkIn.VisitId}");
        visit.Status.ShouldBe(VisitStatus.Open, "A checked-in patient waits in an open visit.");
        visit.Type.ShouldBe(VisitType.OutPatient);
        visit.AppointmentId.ShouldBe(appointment.Id);
        visit.Origin.ShouldBe(VisitOrigin.Appointment, "The patient was checked in from the appointment.");
        visit.PractitionerId.ShouldBe(doctor.Id);
        var token = visit.Token.ShouldNotBeNull("Check-in issues a queue token.");
        token.Label.ShouldBe(checkIn.TokenLabel);
        token.Status.ShouldBe(TokenStatus.Waiting);
        (await AppointmentAsync(frontOffice, appointment.Id)).Status.ShouldBe(AppointmentStatus.CheckedIn);

        return new CheckedInPatient(registered.Id, registered.Uhid, phone, doctor, appointment.Id, appointment.FeeAmount, appointment.Room, visit.Id, token.Id);
    }

    /// <summary>
    /// The out-patient steps mandatory at the hospital's facility for the journey, as they ship: the run turns them off
    /// hospital-wide for the tests that skip steps.
    /// </summary>
    private async Task<IAsyncDisposable> StepsMandatoryAsync() =>
        await OutpatientJourneyGateTests.StepsMandatoryAsync(server, await server.SignInAsync(HospitalServer.Users.FrontOffice));

    /// <summary>The nurse takes the patient's vital signs for the visit, which lets the doctor start (SRS OPW-02, OPW-03).</summary>
    private async Task NurseTakesTheVitalsAsync(CheckedInPatient patient)
    {
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var vitals = await nurse.PostAsync<VitalsDto>($"/api/v1/emr/patients/{patient.PatientId}/vitals", new RecordVitalsRequest(
            null, null, 38.0m, TemperatureUnit.Celsius, 96, 18, 122, 78, 98, false, null, null, null, null, GlucoseTiming.Random, null, null,
            Consciousness.Alert, SpO2Scale.Scale1, VisitId: patient.VisitId));
        vitals.VisitId.ShouldBe(patient.VisitId);
        var journey = await nurse.GetAsync<VisitJourneyDto>($"/api/v1/visits/{patient.VisitId}/journey");
        (journey.Mandatory, journey.CurrentStep).ShouldBe((true, (OutpatientStep?)OutpatientStep.Consultation), "the doctor is next");
    }

    /// <summary>
    /// The front office completes the visit once every step of its journey is done (SRS OPW-07): checked in, vitals, the
    /// signed prescription, the medicines dispensed, the consultation bill and the pharmacy invoice paid.
    /// </summary>
    private async Task TheDeskCompletesTheVisitAsync(CheckedInPatient patient)
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        await frontOffice.PostAsync($"/api/v1/visits/{patient.VisitId}/complete");
        var journey = await frontOffice.GetAsync<VisitJourneyDto>($"/api/v1/visits/{patient.VisitId}/journey");
        (journey.Status, journey.CurrentStep).ShouldBe((VisitStatus.Completed, (OutpatientStep?)null));
        journey.Steps.ShouldAllBe(s => s.Status == OutpatientStepStatus.Done, "every step of the journey was taken");
        (await AppointmentAsync(frontOffice, patient.AppointmentId)).Status.ShouldBe(AppointmentStatus.Completed);
    }

    /// <param name="endsVisit">
    /// The doctor ends the consultation with the token; the visit stays open for the bill and the medicines, and the desk
    /// completes it once they are settled. Otherwise the token is left for the desk to close with the visit.
    /// </param>
    private async Task<Consultation> DoctorConsultsAsync(CheckedInPatient patient, bool endsVisit = true)
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);

        // Calls the patient in from the department queue.
        (await doctor.PostAsync<QueueTokenDto>($"/api/v1/queue/{patient.TokenId}/call", new CallTokenRequest(patient.Room)))
            .Status.ShouldBe(TokenStatus.Called);

        // The worklist shows the booking among the doctor's appointments: checked in, with its visit and queue token.
        var booked = (await doctor.GetAsync<EmrWorklist>("/api/v1/emr/worklist")).Appointments.Single(a => a.Id == patient.AppointmentId);
        booked.Status.ShouldBe(AppointmentStatus.CheckedIn);
        booked.PatientId.ShouldBe(patient.PatientId);
        booked.VisitId.ShouldBe(patient.VisitId);
        booked.TokenLabel.ShouldNotBeNullOrWhiteSpace();
        booked.EncounterId.ShouldBeNull("No note has been started yet.");

        // Opens the encounter from the visit: the visit and the appointment are now in consultation.
        var encounter = await doctor.PostAsync<EncounterDetail>("/api/v1/emr/encounters", new StartEncounterRequest(
            patient.PatientId, patient.VisitId, AdmissionId: null, Type: null, DepartmentId: null, PractitionerId: null, TemplateId: null,
            ChiefComplaint: null));
        encounter.Status.ShouldBe(EncounterStatus.InProgress);
        encounter.Type.ShouldBe(EncounterType.OutPatient);
        encounter.PractitionerId.ShouldBe(patient.Doctor.Id);
        encounter.ChiefComplaint.ShouldBe(Complaint, "The encounter starts from the complaint given when booking.");
        (await doctor.GetAsync<VisitDetail>($"/api/v1/visits/{patient.VisitId}")).Status.ShouldBe(VisitStatus.InProgress);
        (await AppointmentAsync(doctor, patient.AppointmentId)).Status.ShouldBe(AppointmentStatus.InConsultation);

        // Writes the notes and a provisional diagnosis.
        encounter = await doctor.PutAsync<EncounterDetail>($"/api/v1/emr/encounters/{encounter.Id}", new UpdateEncounterRequest(
            ChiefComplaint: Complaint,
            HistoryOfPresentIllness: "Intermittent fever up to 101 F for three days with body ache. No cough, rash or bleeding.",
            Examination: "Temperature 100.4 F, pulse 96/min, BP 122/78 mmHg. Throat mildly congested, chest clear.",
            Assessment: "Acute febrile illness, probably viral.",
            Plan: "CRP today. Paracetamol for the fever, oral fluids. Review with the report.",
            FollowUpDate: null, FollowUpAdvice: "Come back if the fever lasts beyond two more days.",
            ReferralDepartmentId: null, ReferralPractitionerId: null, ReferralExternal: null, ReferralReason: null,
            encounter.Version));
        encounter.Assessment.ShouldBe("Acute febrile illness, probably viral.");
        var diagnosis = await doctor.PostAsync<DiagnosisDto>($"/api/v1/emr/encounters/{encounter.Id}/diagnoses",
            new AddDiagnosisRequest("R50.9", Title: null, DiagnosisType.Provisional, IsPrimary: true, OnsetDate: null, DiagnosisStatus.Active, Notes: null));
        diagnosis.Title.ShouldBe("Fever, unspecified", "The title comes from the ICD-10 catalogue.");

        // Orders a CRP from the seeded lab catalogue.
        var crp = (await doctor.GetAsync<List<ServiceItemDto>>($"/api/v1/masters/lookups/services?category=Laboratory&search={CrpCode}"))
            .Single(s => s.Code == CrpCode);
        var order = await doctor.PostAsync<OrderDto>("/api/v1/clinical/orders", new PlaceOrderRequest(
            patient.PatientId, encounter.Id, VisitId: null, AdmissionId: null, OrderPriority.Routine, "Fever for three days",
            [new OrderLineRequest(crp.Id, Notes: null)], OrderSetId: null, ConfirmDuplicates: false));
        order.VisitId.ShouldBe(patient.VisitId, "An order from the encounter belongs to its visit.");
        order.Status.ShouldBe(ClinicalOrderStatus.Active);
        order.Items.ShouldHaveSingleItem().Status.ShouldBe(OrderItemStatus.Ordered);

        // Prescribes paracetamol, which the pharmacy has in stock, and signs the e-prescription.
        var drug = (await doctor.GetAsync<List<PrescribableDrug>>("/api/v1/emr/drugs?search=Paracetamol")).Single(d => d.Code == ParacetamolCode);
        drug.Available.ShouldNotBeNull("The facility has a pharmacy store.").ShouldBeGreaterThan(0m, "The pharmacy has paracetamol in stock.");
        var prescription = await doctor.PostAsync<PrescriptionDto>("/api/v1/clinical/prescriptions", new CreatePrescriptionRequest(
            patient.PatientId, encounter.Id, VisitId: null, AdmissionId: null, IsInpatient: false, PractitionerId: null, Notes: null,
            Advice: "Drink plenty of fluids and rest.", RefillsAllowed: 0,
            [
                new PrescriptionItemRequest(
                    drug.Id, drug.Name, drug.GenericName, drug.Strength, drug.DosageForm, Route: "Oral", Dose: "1 tablet", DoseFrequency.TDS,
                    CustomFrequency: null, DosesPerDay: null, CourseDays, Quantity: null, Instructions: "After food", drug.IsControlled,
                    drug.ControlledSchedule),
            ]));
        prescription.Status.ShouldBe(PrescriptionStatus.Draft);
        prescription.Items.ShouldHaveSingleItem().Quantity.ShouldBe(3m * CourseDays, "One tablet three times a day is calculated for the course.");

        var check = await doctor.PostAsync<SafetyCheckResponse>($"/api/v1/clinical/prescriptions/{prescription.Id}/check");
        check.IsBlocked.ShouldBeFalse("Nothing should block paracetamol for a patient with no allergies or other medicines.");
        check.RequiresAcknowledgement.ShouldBeFalse("A standard paracetamol dose raises no warning.");
        var signed = await doctor.PostAsync<SignPrescriptionResult>($"/api/v1/clinical/prescriptions/{prescription.Id}/sign",
            new SignPrescriptionRequest(OverrideReason: null, AcknowledgeWarnings: false, ConfirmControlledDrugs: false, prescription.Version));
        signed.Prescription.Status.ShouldBe(PrescriptionStatus.Signed);

        // Signs the note and ends the consultation, which the signed prescription concluded. The visit stays open: its bill
        // and its medicines are still to be settled (SRS OPW-07).
        (await doctor.PostAsync<EncounterDetail>($"/api/v1/emr/encounters/{encounter.Id}/sign", new SignEncounterRequest(encounter.Version)))
            .Status.ShouldBe(EncounterStatus.Signed);
        if (!endsVisit)
        {
            (await doctor.GetAsync<VisitDetail>($"/api/v1/visits/{patient.VisitId}")).Status.ShouldBe(VisitStatus.InProgress);
            return new Consultation(order.Id, crp, signed.Prescription, drug);
        }

        (await doctor.PostAsync<QueueTokenDto>($"/api/v1/queue/{patient.TokenId}/complete")).Status.ShouldBe(TokenStatus.Completed);
        var journey = await doctor.GetAsync<VisitJourneyDto>($"/api/v1/visits/{patient.VisitId}/journey");
        (journey.Status, journey.CurrentStep).ShouldBe((VisitStatus.InProgress, (OutpatientStep?)OutpatientStep.Pharmacy));
        journey.Outstanding.Select(o => o.Step).ShouldBe([OutpatientStep.Pharmacy, OutpatientStep.ConsultationBill, OutpatientStep.PharmacyBill]);
        (await AppointmentAsync(doctor, patient.AppointmentId)).Status.ShouldBe(AppointmentStatus.InConsultation);

        return new Consultation(order.Id, crp, signed.Prescription, drug);
    }

    private async Task<LabWork> LabFindsTheUnpaidSampleAsync(CheckedInPatient patient)
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);

        // The doctor's order reached the lab in the same transaction: an accession whose tube waits on the collection list.
        var waiting = await lab.GetAsync<PagedResult<PendingCollectionItem>>($"/api/v1/lab/samples/pending-collection?search={patient.Uhid}");
        var tube = waiting.Items.ShouldHaveSingleItem("The CRP needs one tube.");
        tube.PatientId.ShouldBe(patient.PatientId);
        tube.PatientClass.ShouldBe(PatientClass.OutPatient);
        var order = await lab.GetAsync<LabOrderDetail>($"/api/v1/lab/orders/{tube.LabOrderId}");
        order.VisitId.ShouldBe(patient.VisitId);
        var test = order.Items.ShouldHaveSingleItem();
        test.TestCode.ShouldBe(CrpCode);
        test.Status.ShouldBe(LabOrderItemStatus.Ordered);
        test.ChargeError.ShouldBeNull();
        var chargeId = test.ChargeId.ShouldNotBeNull("Diagnostics charges the test to Billing when it is ordered.");

        // The payment gate (lab.requirePaymentBeforeCollection, on by default): an unpaid out-patient test is not drawn.
        using var refused = await lab.SendRawAsync(HttpMethod.Post, $"/api/v1/lab/orders/{tube.LabOrderId}/collect", new CollectSamplesRequest(null, null, null));
        refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ProblemCodeAsync(refused)).ShouldBe("lab.payment_pending");

        return new LabWork(tube.LabOrderId, tube.SampleId, tube.Barcode, test.Id, chargeId);
    }

    private async Task<BillDetail> BillingCollectsTheOpBillAsync(CheckedInPatient patient, Consultation consultation, LabWork labWork)
    {
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);

        // The bills are drafted from the visit's charges, as the modules posted them: the registration fee and the
        // consultation when the patient checked in (Billing), the test when it was ordered (Diagnostics), on a bill of its own.
        var draft = await billing.PostAsync<BillDetail>("/api/v1/billing/bills", new CreateBillRequest(patient.VisitId, PatientId: null, ChargeIds: null));
        draft.Status.ShouldBe(BillStatus.Draft);
        draft.Type.ShouldBe(BillType.OutPatient);
        draft.OpKind.ShouldBe(OpBillKind.Consultation);
        draft.Lines.Select(l => l.ServiceCode).ShouldBe(new[] { "REG-NEW", "CONS-NEW" }, ignoreOrder: true);
        var tests = await billing.GetAsync<BillDetail>($"/api/v1/billing/bills/{draft.VisitBills.ShouldNotBeNull().ShouldHaveSingleItem().Id}");
        tests.OpKind.ShouldBe(OpBillKind.Investigation);

        var registration = draft.Lines.Single(l => l.ServiceCode == "REG-NEW");
        registration.UnitPrice.ShouldBe(await TariffPriceAsync(billing, registration.ServiceItemId, patient.VisitId), "Registration is charged at the tariff.");
        var consultationLine = draft.Lines.Single(l => l.ServiceCode == "CONS-NEW");
        consultationLine.UnitPrice.ShouldBe(patient.ConsultationFee, "The consultation is charged at the doctor's fee quoted at booking.");
        consultationLine.PractitionerId.ShouldBe(patient.Doctor.Id);
        var labTest = tests.Lines.ShouldHaveSingleItem();
        labTest.ServiceCode.ShouldBe(CrpCode);
        labTest.ChargeId.ShouldBe(labWork.ChargeId, "The test on the bill is the charge Diagnostics posted.");
        labTest.UnitPrice.ShouldBe(await TariffPriceAsync(billing, consultation.LabTest.Id, patient.VisitId), "The test is charged at the tariff.");

        var total = registration.UnitPrice + consultationLine.UnitPrice;
        draft.Lines.Concat(tests.Lines).ShouldAllBe(l => l.Quantity == 1m && l.NetAmount == l.UnitPrice, "One of each service, with no discount or tax.");
        draft.TaxAmount.ShouldBe(0m, "Healthcare services are exempt from GST.");
        draft.NetAmount.ShouldBe(total);
        draft.PatientAmount.ShouldBe(total, "A self-paying patient pays the whole bill.");

        tests.PatientAmount.ShouldBe(labTest.UnitPrice);

        var bill = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}/finalize", new BillVersionRequest(draft.Version));
        bill.Status.ShouldBe(BillStatus.Finalized);
        bill.BillNumber.ShouldNotBeNullOrWhiteSpace("Finalizing allocates the bill number.");
        bill.DueAmount.ShouldBe(total);

        // The patient pays both bills in cash at the counter, in the cashier's open shift.
        await OpenCounterShiftAsync(billing);
        tests = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{tests.Id}/finalize", new BillVersionRequest(tests.Version));
        tests.BillNumber.ShouldNotBe(bill.BillNumber, "Each bill has its own number.");
        await billing.PostAsync<ReceiptDto>("/api/v1/billing/receipts", new BillPaymentRequest(
            tests.Id, [new PaymentLineInput(BillPaymentMode.Cash, tests.DueAmount, null, null, null, null, null, null)], Notes: null));
        var receipt = await billing.PostAsync<ReceiptDto>("/api/v1/billing/receipts", new BillPaymentRequest(
            bill.Id, [new PaymentLineInput(BillPaymentMode.Cash, bill.DueAmount, null, null, null, null, null, null)], Notes: null));
        receipt.Purpose.ShouldBe(ReceiptPurpose.BillPayment);
        receipt.BillId.ShouldBe(bill.Id);
        receipt.Amount.ShouldBe(total);
        receipt.ReceiptNumber.ShouldNotBeNullOrWhiteSpace();

        bill = await billing.GetAsync<BillDetail>($"/api/v1/billing/bills/{bill.Id}");
        bill.Status.ShouldBe(BillStatus.Paid);
        bill.PaidAmount.ShouldBe(total);
        bill.DueAmount.ShouldBe(0m);
        bill.Receipts.ShouldHaveSingleItem().ReceiptNumber.ShouldBe(receipt.ReceiptNumber);
        return bill;
    }

    private async Task<Guid> LabReportsTheTestAsync(CheckedInPatient patient, LabWork labWork)
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);

        // Paid: the technician draws the sample and prints its barcode label.
        var label = (await lab.PostAsync<List<SampleLabel>>($"/api/v1/lab/orders/{labWork.OrderId}/collect",
            new CollectSamplesRequest(null, null, "OP sample collection"))).ShouldHaveSingleItem();
        label.SampleId.ShouldBe(labWork.SampleId);
        label.Barcode.ShouldBe(labWork.Barcode);
        label.Uhid.ShouldBe(patient.Uhid);
        label.CollectedAt.ShouldNotBeNull();

        // The lab receives the tube by scanning its barcode.
        var received = (await lab.PostAsync<List<ReceiveOutcome>>("/api/v1/lab/samples/receive", new ReceiveSamplesRequest([label.Barcode])))
            .ShouldHaveSingleItem();
        received.Received.ShouldBeTrue(received.Message);

        // Enters the result, which is flagged against the reference interval.
        var sheet = await lab.GetAsync<ResultSheet>($"/api/v1/lab/samples/{labWork.SampleId}/results");
        sheet.SampleStatus.ShouldBe(SampleStatus.Received);
        var line = sheet.Lines.ShouldHaveSingleItem();
        line.Status.ShouldBe(LabResultStatus.Pending);
        var entered = (await lab.PostAsync<List<ResultSheetLine>>("/api/v1/lab/results",
            new EnterResultsRequest([new ResultEntry(line.ResultId, CrpValue, null, null, null, null)]))).ShouldHaveSingleItem();
        entered.Status.ShouldBe(LabResultStatus.Entered);
        entered.Flag.ShouldBe(ResultFlag.Normal, "3.2 mg/L is within the CRP reference interval.");

        // Pathologist: verifies the result and releases the report in one step.
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var verified = await pathologist.PostAsync<VerificationOutcome>("/api/v1/lab/results/verify",
            new VerifyResultsRequest([entered.AsSeen()], QcOverrideReason: null, CriticalCall: null, Release: true));
        verified.Verified.ShouldBe(1);
        verified.ReleasedItemIds.ShouldHaveSingleItem().ShouldBe(labWork.TestItemId);

        var order = await lab.GetAsync<LabOrderDetail>($"/api/v1/lab/orders/{labWork.OrderId}");
        order.Status.ShouldBe(LabOrderStatus.Completed);
        order.Items.ShouldHaveSingleItem().Status.ShouldBe(LabOrderItemStatus.Released);
        order.ReportStatus.ShouldBe(LabReportStatus.Released);
        return order.ReportId.ShouldNotBeNull("A released test has a report.");
    }

    private async Task DoctorSeesTheReportAsync(CheckedInPatient patient, Consultation consultation, Guid reportId)
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var pathologistId = (await pathologist.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("id").GetGuid();

        // The report carries the value, the flag and the pathologist's signature.
        var report = await doctor.GetAsync<LabReportView>($"/api/v1/lab/reports/{reportId}");
        report.Status.ShouldBe(LabReportStatus.Released);
        report.IsPartial.ShouldBeFalse();
        report.Patient.Uhid.ShouldBe(patient.Uhid);
        var result = report.Sections.SelectMany(s => s.Tests).ShouldHaveSingleItem().Results.ShouldHaveSingleItem();
        result.Value.ShouldBe(CrpValue);
        result.Unit.ShouldBe("mg/L");
        result.Flag.ShouldBe(ResultFlag.Normal);
        result.Status.ShouldBe(LabResultStatus.Verified);
        report.Signatories.ShouldContain(s => s.UserId == pathologistId, "The verifying pathologist signs the report.");
        report.VerificationCode.ShouldNotBeNullOrWhiteSpace("A released report carries its QR verification code.");

        // The EMR: the result waits on the patient's timeline for the doctor's review, and the order line is complete.
        var timeline = await doctor.GetAsync<PagedResult<TimelineEntry>>($"/api/v1/emr/patients/{patient.PatientId}/timeline?types=Result");
        var entry = timeline.Items.ShouldHaveSingleItem();
        entry.Id.ShouldBe(reportId);
        entry.ReportKind.ShouldBe(DiagnosticKind.Laboratory, "The chart opens the result as a lab report.");
        entry.Status.ShouldBe("Awaiting review");
        var order = await doctor.GetAsync<OrderDto>($"/api/v1/clinical/orders/{consultation.OrderId}");
        order.Status.ShouldBe(ClinicalOrderStatus.Completed);
        var line = order.Items.ShouldHaveSingleItem();
        line.Status.ShouldBe(OrderItemStatus.Completed);
        line.ResultReference.ShouldBe(reportId.ToString(), "The completed line names its report, which the chart's orders open.");
    }

    private async Task ThePatientGetsTheReportAsync(CheckedInPatient patient, Guid reportId)
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var report = await doctor.GetAsync<LabReportView>($"/api/v1/lab/reports/{reportId}");
        var fileName = $"lab-report-{report.ReportNumber}.pdf";

        // At the counter the server's document is printed: the same one that becomes the PDF and the patient's copy.
        var printable = await doctor.GetAsync<PrintableDocumentDto>($"/api/v1/lab/reports/{reportId}/document");
        printable.Title.ShouldBe($"Lab report {report.ReportNumber}");
        printable.PageSize.ShouldBe("A4");
        printable.Html.ShouldContain(patient.Uhid);
        printable.Html.ShouldContain(CrpValue);
        printable.Html.ShouldContain($"Verification code {report.VerificationCode}");

        var portal = await server.SignInToPortalAsync(patient.Phone);

        // The portal's PDF is made in the language chosen there (PP-06); this patient's record names none.
        (await PortalPdf.LanguageAsync(server, portal, $"/api/v1/portal/reports/lab/{reportId}/pdf", chosen: "hi")).ShouldBe("hi");
        (await PortalPdf.LanguageAsync(server, portal, $"/api/v1/portal/reports/lab/{reportId}/pdf", chosen: "en")).ShouldBe("en");
        (await PortalPdf.LanguageAsync(server, portal, $"/api/v1/portal/reports/lab/{reportId}/pdf", chosen: null)).ShouldBe("en");

        if (!server.Services.GetRequiredService<IPdfRenderer>().Status.Available)
        {
            // A machine without Microsoft Edge can't make PDFs: the download says why, and the screen offers to print.
            using var unavailable = await doctor.SendRawAsync(HttpMethod.Get, $"/api/v1/lab/reports/{reportId}/pdf");
            unavailable.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
            (await ProblemCodeAsync(unavailable)).ShouldBe("pdf.unavailable");
            return;
        }

        // Staff save it as a PDF, and the patient downloads the same PDF from the portal.
        (await PdfAsync(doctor, $"/api/v1/lab/reports/{reportId}/pdf")).ShouldBe(fileName);
        (await PdfAsync(portal, $"/api/v1/portal/reports/lab/{reportId}/pdf")).ShouldBe(fileName);

        // The "report ready" e-mail carries the report's PDF.
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var accession = (await lab.GetAsync<LabOrderDetail>($"/api/v1/lab/orders/{report.LabOrderId}")).AccessionNumber;
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var sent = await EventuallyAsync(async () => (await admin.GetAsync<PagedResult<SimulatorMessageDto>>(
                $"/api/v1/admin/integrations/simulator/messages?channel=Email&search={Uri.EscapeDataString(accession)}")).Items.FirstOrDefault(),
            "The report-ready e-mail was not sent.");
        sent.Details.ShouldNotBeNull().ShouldContain($"attachments: {fileName}");
    }

    private async Task<PharmacySaleDetail> PharmacistDispensesAsync(CheckedInPatient patient, Consultation consultation)
    {
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var store = (await pharmacist.GetAsync<List<StoreDto>>("/api/v1/inventory/stores?type=Pharmacy")).Single(s => s.Code == "OPPH");

        // The signed prescription waits in the e-prescription queue.
        var queue = await pharmacist.GetAsync<PagedResult<QueueListItem>>($"/api/v1/pharmacy/queue?search={consultation.Prescription.PrescriptionNumber}");
        var waiting = queue.Items.ShouldHaveSingleItem();
        waiting.PatientId.ShouldBe(patient.PatientId);
        waiting.Status.ShouldBe(QueueEntryStatus.Pending);
        waiting.IsInpatient.ShouldBeFalse();
        var entry = await pharmacist.GetAsync<QueueEntryDetail>($"/api/v1/pharmacy/queue/{waiting.Id}?storeId={store.Id}");
        var line = entry.Lines.ShouldHaveSingleItem();
        line.DrugItemId.ShouldBe(consultation.Drug.Id);
        var quantity = consultation.Prescription.Items.Single().Quantity;
        line.RequestedQuantity.ShouldBe(quantity);

        // FEFO past the short-dated stock: the batch that expires first after 90 days is handed over at its MRP (GST included).
        var before = await BatchesAsync(pharmacist, store.Id, consultation.Drug.Id);
        var shortDatedUntil = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(IndiaOffset).DateTime).AddDays(90);
        var fefo = before
            .Where(b => !b.IsExpired && !b.IsBlocked && b.Available >= quantity && b.ExpiryDate > shortDatedUntil)
            .OrderBy(b => b.ExpiryDate)
            .First();
        before.ShouldContain(
            b => !b.IsExpired && !b.IsBlocked && b.Available > 0m && b.ExpiryDate <= shortDatedUntil,
            "The OP pharmacy also holds a batch that expires within 90 days, which the counter passes over.");
        var price = Math.Round(quantity * fefo.Mrp, MidpointRounding.AwayFromZero);

        var created = await pharmacist.PostAsync<PharmacySaleCreated>($"/api/v1/pharmacy/queue/{entry.Id}/dispense", new DispenseRequest(
            store.Id,
            [new DispenseLineRequest(line.Id, consultation.Drug.Id, quantity, BatchId: null, SubstitutionReason: null, PrescriberConsent: false)],
            CounsellingNotes: "One tablet three times a day after food, for three days.",
            DiscountPercent: 0m,
            [new SalePayment(PharmacyPaymentMode.Cash, price, Reference: null)],
            ConfirmControlledDrugs: false));
        created.NetAmount.ShouldBe(price, "Medicines are sold at MRP, rounded to the rupee.");
        created.PaidAmount.ShouldBe(price);
        created.DueAmount.ShouldBe(0m);
        created.Status.ShouldBe(SaleStatus.Paid);

        var sale = await pharmacist.GetAsync<PharmacySaleDetail>($"/api/v1/pharmacy/sales/{created.Id}");
        sale.PatientId.ShouldBe(patient.PatientId);
        sale.CustomerPhone.ShouldBe(Phone.Mask(Phone.Normalize(patient.Phone)), "A pharmacist neither contacts nor bills patients (SRS PRV-03).");
        sale.PrescriptionNumber.ShouldBe(consultation.Prescription.PrescriptionNumber);
        var sold = sale.Items.ShouldHaveSingleItem();
        sold.BatchNumber.ShouldBe(fefo.BatchNumber, "The counter hands over the batch that expires first after 90 days.");
        sold.ExpiryDate.ShouldBe(fefo.ExpiryDate);
        sold.Quantity.ShouldBe(quantity);
        sold.UnitMrp.ShouldBe(fefo.Mrp);
        sold.NetAmount.ShouldBe(Math.Round(quantity * fefo.Mrp, 2, MidpointRounding.AwayFromZero));
        sold.GstRate.ShouldBeGreaterThan(0m, "Medicines carry GST.");
        (sold.TaxableAmount + sold.CgstAmount + sold.SgstAmount).ShouldBe(sold.NetAmount, "GST is carved out of the MRP.");

        // The stock went down on the FEFO batch only, and the prescription is fully dispensed.
        var after = await BatchesAsync(pharmacist, store.Id, consultation.Drug.Id);
        after.Single(b => b.BatchId == fefo.BatchId).Available.ShouldBe(fefo.Available - quantity);
        foreach (var other in before.Where(b => b.BatchId != fefo.BatchId))
        {
            after.Single(b => b.BatchId == other.BatchId).Available.ShouldBe(other.Available, $"Batch {other.BatchNumber} is not touched.");
        }

        (await pharmacist.GetAsync<QueueEntryDetail>($"/api/v1/pharmacy/queue/{entry.Id}")).Status.ShouldBe(QueueEntryStatus.Dispensed);
        return sale;
    }

    private async Task NothingIsLeftToPayAsync(CheckedInPatient patient, BillDetail bill, PharmacySaleDetail sale)
    {
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);

        var charges = await billing.GetAsync<PagedResult<ChargeDto>>($"/api/v1/billing/charges?visitId={patient.VisitId}");
        var tests = bill.VisitBills.ShouldNotBeNull().ShouldHaveSingleItem();
        charges.Items.Count.ShouldBe(bill.Lines.Count + tests.Services);
        charges.Items.ShouldAllBe(c => c.Status == ChargeStatus.Billed && (c.BillId == bill.Id || c.BillId == tests.Id), "Every service of the visit is on one of its OP bills.");

        var dues = await billing.GetAsync<PatientDues>($"/api/v1/billing/patients/{patient.PatientId}/dues");
        dues.TotalDue.ShouldBe(0m, "Both OP bills are paid.");
        dues.Bills.ShouldBeEmpty();
        sale.DueAmount.ShouldBe(0m, "The pharmacy invoice is paid.");
    }

    /// <summary>
    /// The doctor's first free in-person slot today. When the seeded sessions have none left (evening, Sunday, or all
    /// booked), the hospital administrator adds an extra OPD session for the rest of the day.
    /// </summary>
    /// <param name="leadMinutes">How long before it the slot must still start: the desk books up to it, the portal 30 minutes before.</param>
    private async Task<SlotDto> FreeSlotTodayAsync(ApiClient frontOffice, PractitionerDto doctor, int leadMinutes = 2)
    {
        if (await FirstFreeSlotAsync(frontOffice, doctor.Id, leadMinutes) is { } slot)
        {
            return slot;
        }

        // Only today's appointments can be checked in, so a run too close to midnight waits for the next day: the extra
        // session below starts leadMinutes (rounded up to 5) from now and must still hold one 5-minute slot before 23:59.
        var now = DateTimeOffset.UtcNow.ToOffset(IndiaOffset);
        if (now.TimeOfDay + TimeSpan.FromMinutes(leadMinutes + 10) > new TimeSpan(23, 59, 0))
        {
            await Task.Delay(TimeSpan.FromDays(1) - now.TimeOfDay + TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            if (await FirstFreeSlotAsync(frontOffice, doctor.Id, leadMinutes) is { } morning)
            {
                return morning;
            }

            now = DateTimeOffset.UtcNow.ToOffset(IndiaOffset);
        }

        var startMinute = (int)Math.Ceiling((now.TimeOfDay.TotalMinutes + leadMinutes + 1) / 5) * 5;
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        await admin.PostAsync<ScheduleSaved>("/api/v1/scheduling/exceptions", new SaveScheduleExceptionRequest(
            doctor.Id, ScheduleExceptionType.ExtraSession, DateOnly.FromDateTime(now.DateTime), DateOnly.FromDateTime(now.DateTime),
            new TimeOnly(startMinute / 60, startMinute % 60), new TimeOnly(23, 59), "Extra OPD session", AllFacilities: false,
            doctor.DepartmentId, SlotMinutes: 5, CapacityPerSlot: 1, ConsultationMode.InPerson, Room: null, Version: null));
        return await FirstFreeSlotAsync(frontOffice, doctor.Id, leadMinutes)
               ?? throw new InvalidOperationException($"{doctor.DisplayName} has no free slot even after the extra session.");
    }

    /// <summary>Today's first free slot that starts late enough to book (the booking refuses a slot already started).</summary>
    private static async Task<SlotDto?> FirstFreeSlotAsync(ApiClient frontOffice, Guid practitionerId, int leadMinutes)
    {
        var availability = await frontOffice.GetAsync<List<PractitionerAvailability>>(
            $"/api/v1/scheduling/slots?practitionerId={practitionerId}&mode=InPerson&includeFull=false");
        var earliest = DateTimeOffset.UtcNow.AddMinutes(leadMinutes);
        return availability.SelectMany(a => a.Slots).Where(s => s.Available > 0 && s.StartsAt > earliest).MinBy(s => s.StartsAt);
    }

    /// <summary>
    /// A free slot with <paramref name="doctor"/> on a coming day: the first in the week from tomorrow (IST). For a test that
    /// books ahead on the portal and never checks the patient in. A slot today runs out in the evening, and one 35 minutes
    /// ahead (the portal's cutoff) cannot be had in the half hour before midnight without waiting for the next day.
    /// </summary>
    private static async Task<SlotDto> FreeSlotAheadAsync(ApiClient frontOffice, PractitionerDto doctor)
    {
        var tomorrow = IndiaDay(DateTimeOffset.UtcNow).AddDays(1);
        return await FirstFreeSlotAsync(frontOffice, doctor.Id, tomorrow, after: DateTimeOffset.MinValue)
               ?? throw new InvalidOperationException($"{doctor.DisplayName} has no free slot in the week from {tomorrow:d MMMM}.");
    }

    /// <summary>The earliest free slot with the doctor after <paramref name="after"/>, in the week from <paramref name="from"/>.</summary>
    private static async Task<SlotDto?> FirstFreeSlotAsync(ApiClient frontOffice, Guid practitionerId, DateOnly from, DateTimeOffset after)
    {
        var availability = await frontOffice.GetAsync<List<PractitionerAvailability>>(
            $"/api/v1/scheduling/slots?practitionerId={practitionerId}&mode=InPerson&includeFull=false&from={from:yyyy-MM-dd}&to={from.AddDays(6):yyyy-MM-dd}");
        return availability.SelectMany(a => a.Slots).Where(s => s.Available > 0 && s.StartsAt > after).MinBy(s => s.StartsAt);
    }

    private static DateOnly IndiaDay(DateTimeOffset instant) => DateOnly.FromDateTime(instant.ToOffset(IndiaOffset).DateTime);

    private static Task<AppointmentDetail> AppointmentAsync(ApiClient api, Guid appointmentId) =>
        api.GetAsync<AppointmentDetail>($"/api/v1/scheduling/appointments/{appointmentId}");

    private static async Task<decimal> TariffPriceAsync(ApiClient billing, Guid serviceItemId, Guid visitId) =>
        (await billing.GetAsync<PriceQuoteDto>($"/api/v1/billing/tariffs/quote?serviceItemId={serviceItemId}&visitId={visitId}")).UnitPrice;

    /// <summary>Money is collected only in an open cashier shift; the billing desk opens one unless it already has.</summary>
    private static async Task OpenCounterShiftAsync(ApiClient billing)
    {
        using var current = await billing.SendRawAsync(HttpMethod.Get, "/api/v1/billing/shifts/current");
        if (current.StatusCode == HttpStatusCode.NoContent)
        {
            await billing.PostAsync<ShiftDto>("/api/v1/billing/shifts/open", new OpenShiftRequest("OP counter 1", OpeningFloat: 0m));
        }
    }

    private static Task<List<BatchStock>> BatchesAsync(ApiClient pharmacist, Guid storeId, Guid itemId) =>
        pharmacist.GetAsync<List<BatchStock>>($"/api/v1/pharmacy/stock/batches?storeId={storeId}&itemId={itemId}");

    /// <summary>Downloads a PDF and returns the file name the server gave it.</summary>
    private static async Task<string?> PdfAsync(ApiClient api, string path)
    {
        using var response = await api.SendRawAsync(HttpMethod.Get, path);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, $"GET {path}: {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/pdf");
        var pdf = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        Encoding.ASCII.GetString(pdf, 0, 5).ShouldBe("%PDF-");
        var disposition = response.Content.Headers.ContentDisposition.ShouldNotBeNull();
        disposition.DispositionType.ShouldBe("attachment");
        return disposition.FileNameStar ?? disposition.FileName?.Trim('"');
    }

    /// <summary>Polls until the outbox has delivered (it runs every two seconds), for at most a minute.</summary>
    private static async Task<T> EventuallyAsync<T>(Func<Task<T?>> read, string failure)
        where T : class
    {
        for (var waited = TimeSpan.Zero; waited < TimeSpan.FromMinutes(1); waited += TimeSpan.FromSeconds(1))
        {
            if (await read() is { } value)
            {
                return value;
            }

            await Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        }

        throw new ShouldAssertException(failure);
    }

    /// <summary>
    /// Sends e-mail to the integrations simulator for the rest of the test, then puts the setting back: the server is
    /// shared by every test of the run.
    /// </summary>
    private async Task<IAsyncDisposable> EmailToSimulatorAsync()
    {
        const string key = "integrations.email";
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var before = (await admin.GetAsync<List<SettingDto>>($"/api/v1/admin/settings?prefix={key}"))
            .FirstOrDefault(s => s.Key == key && s.FacilityId is null)?.Value;
        await server.SaveSettingAsync(admin, key, new SaveSettingRequest(
            new JsonObject { ["enabled"] = true, ["provider"] = "simulator", ["fromAddress"] = "reports@hospital.example" }, null, false, null));
        return new Restore(() => server.SaveSettingAsync(admin, key,
            new SaveSettingRequest(before?.DeepClone() ?? new JsonObject { ["enabled"] = false }, null, false, null)));
    }

    private sealed class Restore(Func<Task> restore) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await restore();
    }

    private static async Task<string?> ProblemCodeAsync(HttpResponseMessage response)
    {
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, TestContext.Current.CancellationToken);
        return problem.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private static string RandomLetters(int count) => new(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))).ToArray());

    private static string RandomDigits(int count) => new(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))).ToArray());

    /// <summary>What the front office hands on: the patient, the doctor and the checked-in visit.</summary>
    private sealed record CheckedInPatient(
        Guid PatientId, string Uhid, string Phone, PractitionerDto Doctor, Guid AppointmentId, decimal ConsultationFee, string? Room, Guid VisitId, Guid TokenId);

    /// <summary>What the doctor ordered: the clinical order of the lab test and the signed e-prescription.</summary>
    private sealed record Consultation(Guid OrderId, ServiceItemDto LabTest, PrescriptionDto Prescription, PrescribableDrug Drug);

    /// <summary>The lab's accession for the ordered test: its tube and the charge Diagnostics posted.</summary>
    private sealed record LabWork(Guid OrderId, Guid SampleId, string Barcode, Guid TestItemId, Guid ChargeId);
}
