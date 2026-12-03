using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Dialysis;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.OperationTheatre;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Physiotherapy;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.BloodBank;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.Dialysis;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.Ot;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.Physio;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.BloodBank;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The theatre's, the blood bank's, the dialysis unit's and the physiotherapists' work lists follow the restricted-record rule
/// as the bed board does (SECURITY.md): to a user who may not open the chart, a restricted (VIP) patient is "Restricted
/// patient", and a patient in a sensitive category (here HIV) keeps the name; for either the clinical text of the row (the
/// operation, the referral's reason, the dialysis diagnosis) is left out, while the UHID stays. A user who holds the
/// category sees that record in full, and one who may open restricted records sees everything.
/// </summary>
public sealed class SpecialtyCareListPrivacyTests(HospitalServer server)
{
    private const string Operation = "Wide local excision of breast lump";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Specialty_work_lists_name_no_restricted_patient_and_leave_out_a_closed_charts_clinical_text()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var vip = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Vikram", "Vip" + Letters(8), isVip: true);
        var hiv = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Hari", "Sensitive" + Letters(8), isVip: false);
        var categories = $"/api/v1/patients/{hiv.Id}/sensitive-categories";
        var before = await admin.GetAsync<SensitiveCategoriesDto>(categories);
        await admin.PutAsync<SensitiveCategoriesDto>(categories, new SetSensitiveCategoriesRequest([SensitiveCategory.Hiv], "HIV reactive at the ICTC", before.Version));

        // The OT list and the calendar, to the OT coordinator, who holds neither restricted records nor the HIV category.
        var surgeonId = (await doctor.GetAsync<AuthUser>("/api/v1/auth/me")).PractitionerId.ShouldNotBeNull();
        var vipCase = await BookAsync(doctor, vip.Id, surgeonId);
        var hivCase = await BookAsync(doctor, hiv.Id, surgeonId);
        var coordinator = await AccountAsync("it-otc-", SystemRoles.OtCoordinator);
        var otVip = await BookingAsync(coordinator, vipCase.BookingNumber);
        (otVip.PatientName, otVip.Uhid, otVip.ProcedureName).ShouldBe(("Restricted patient", vip.Uhid, "Restricted record"));
        var otHiv = await BookingAsync(coordinator, hivCase.BookingNumber);
        (otHiv.PatientName, otHiv.Uhid, otHiv.ProcedureName).ShouldBe((hiv.FullName, hiv.Uhid, "Confidential record"));
        var calendar = await coordinator.GetAsync<OtCalendar>("/api/v1/ot/calendar");
        var waitingVip = calendar.AwaitingSlot.Single(b => b.Id == vipCase.Id);
        (waitingVip.PatientName, waitingVip.ProcedureName).ShouldBe(("Restricted patient", "Restricted record"));
        var waitingHiv = calendar.AwaitingSlot.Single(b => b.Id == hivCase.Id);
        (waitingHiv.PatientName, waitingHiv.ProcedureName).ShouldBe((hiv.FullName, "Confidential record"));

        // The doctor holds the HIV category but not restricted records; the administrator holds both.
        (await BookingAsync(doctor, hivCase.BookingNumber)).ProcedureName.ShouldBe(Operation);
        (await BookingAsync(doctor, vipCase.BookingNumber)).PatientName.ShouldBe("Restricted patient");
        var opened = await BookingAsync(admin, vipCase.BookingNumber);
        (opened.PatientName, opened.ProcedureName).ShouldBe((vip.FullName, Operation));

        // The blood bank's requests, to a blood bank officer: the restricted patient is not named; the component and group stay.
        var officer = await AccountAsync("it-bbl-", SystemRoles.BloodBankOfficer);
        var vipBlood = await AskBloodAsync(doctor, vip.Id);
        var hivBlood = await AskBloodAsync(doctor, hiv.Id);
        var bloodVip = await BloodRequestAsync(officer, vipBlood.RequestNumber);
        (bloodVip.PatientName, bloodVip.Uhid, bloodVip.ComponentType).ShouldBe(("Restricted patient", vip.Uhid, BloodComponentType.PRBC));
        (await BloodRequestAsync(officer, hivBlood.RequestNumber)).PatientName.ShouldBe(hiv.FullName);
        (await BloodRequestAsync(admin, vipBlood.RequestNumber)).PatientName.ShouldBe(vip.FullName);

        // A reaction to a unit given to the restricted patient: on the officer's list without the name or what it was in words;
        // its type, severity and state stay, so the investigation is followed.
        var unitId = await SpecialtyCareStayTests.UnitAsync(server, officer, BloodGroup.ONegative);
        var emergency = await doctor.PostAsync<BloodAsked>("/api/v1/blood-bank/requests", new CreateBloodRequestRequest(
            vip.Id, null, null, BloodComponentType.PRBC, 1, BloodRequestUrgency.Emergency, "Bleeding duodenal ulcer", null, 6.1m, null));
        await server.AuthoriseEmergencyReleaseAsync(emergency.Id, "Bleeding duodenal ulcer, no time to group and cross-match");
        var issue = await officer.PostAsync<BloodIssueDto>($"/api/v1/blood-bank/requests/{emergency.Id}/issues", new IssueBloodRequest(unitId, "Staff nurse Asha"));
        var reported = await doctor.PostAsync<Created>($"/api/v1/blood-bank/issues/{issue.Id}/reactions", new ReportReactionRequest(
            DateTimeOffset.UtcNow, [ReactionSymptom.Fever, ReactionSymptom.ChillsRigors], "Temp 38.9 C, pulse 118", true, 60,
            "Transfusion stopped, paracetamol given", ReactionSeverity.Moderate));
        var reactions = await officer.GetAsync<PagedResult<TransfusionReactionDto>>("/api/v1/blood-bank/reactions?pageSize=100");
        var reaction = reactions.Items.Single(r => r.Id == reported.Id);
        (reaction.PatientName, reaction.Uhid, reaction.Symptoms.Count, reaction.Vitals, reaction.ActionsTaken, reaction.Severity)
            .ShouldBe(("Restricted patient", vip.Uhid, 0, null, null, ReactionSeverity.Moderate));
        var seen = (await admin.GetAsync<PagedResult<TransfusionReactionDto>>("/api/v1/blood-bank/reactions?pageSize=100")).Items.Single(r => r.Id == reported.Id);
        (seen.PatientName, seen.Symptoms.Count, seen.ActionsTaken).ShouldBe((vip.FullName, 2, "Transfusion stopped, paracetamol given"));

        // Physiotherapy referrals and the day's worklist, to a physiotherapist.
        var vipReferral = await ReferAsync(doctor, vip.Id);
        var hivReferral = await ReferAsync(doctor, hiv.Id);
        await SessionTodayAsync(vipReferral, vip.Id);
        var physio = await AccountAsync("it-pt-", SystemRoles.Physiotherapist);
        var referredVip = await ReferralAsync(physio, vip.Uhid, vipReferral);
        (referredVip.PatientName, referredVip.ServiceName, referredVip.Reason).ShouldBe(("Restricted patient", "Restricted record", null));
        var referredHiv = await ReferralAsync(physio, hiv.Uhid, hivReferral);
        (referredHiv.PatientName, referredHiv.ServiceName, referredHiv.Reason).ShouldBe((hiv.FullName, "Confidential record", null));
        (await ReferralAsync(admin, vip.Uhid, vipReferral)).Reason.ShouldBe("Frozen shoulder after the operation");
        var worklist = await physio.GetAsync<List<PhysioWorklistItem>>("/api/v1/physio/sessions");
        worklist.Single(w => w.ReferralId == vipReferral).PatientName.ShouldBe("Restricted patient");

        // The dialysis unit's sessions and patients, to a dialysis technician: the diagnosis is left out of a closed chart.
        await DialysisAsync(vip.Id, vipCase.Id);
        var technician = await AccountAsync("it-dt-", SystemRoles.DialysisTechnician);
        (await technician.GetAsync<PagedResult<DialysisSessionListItem>>($"/api/v1/dialysis/sessions?patientId={vip.Id}")).Items.ShouldHaveSingleItem()
            .PatientName.ShouldBe("Restricted patient");
        var profile = (await technician.GetAsync<PagedResult<DialysisProfileDto>>($"/api/v1/dialysis/patients?search={vip.Uhid}")).Items.ShouldHaveSingleItem();
        (profile.PatientName, profile.Uhid, profile.PrimaryDiagnosis, profile.SeroStatus).ShouldBe(("Restricted patient", vip.Uhid, null, SeroStatus.Negative));
        (await admin.GetAsync<PagedResult<DialysisProfileDto>>($"/api/v1/dialysis/patients?search={vip.Uhid}")).Items.ShouldHaveSingleItem()
            .PrimaryDiagnosis.ShouldBe("CKD stage 5");

        foreach (var c in new[] { vipCase, hivCase })
        {
            await doctor.PostAsync($"/api/v1/ot/bookings/{c.Id}/cancel", new SurgeryReasonRequest("Booked only for a test of the lists"));
        }
    }

    private static Task<SurgeryCreated> BookAsync(ApiClient doctor, Guid patientId, Guid surgeonId) =>
        doctor.PostAsync<SurgeryCreated>("/api/v1/ot/bookings", new CreateSurgeryBookingRequest(
            PatientId: patientId, AdmissionId: null, VisitId: null, ProcedureServiceItemId: null, ProcedureCode: null, ProcedureName: Operation,
            Laterality: Laterality.Left, Diagnosis: "Lump in the left breast", SurgeonId: surgeonId, AssistantIds: null, AnaesthetistId: null,
            AnaesthesiaType: AnaesthesiaType.Local, Priority: SurgeryPriority.Elective, PreferredDate: null, TheatreId: null, ScheduledStart: null,
            ScheduledEnd: null, Notes: null));

    private static async Task<SurgeryListItem> BookingAsync(ApiClient api, string bookingNumber) =>
        (await api.GetAsync<PagedResult<SurgeryListItem>>($"/api/v1/ot/bookings?search={bookingNumber}")).Items.ShouldHaveSingleItem();

    private static Task<BloodAsked> AskBloodAsync(ApiClient doctor, Guid patientId) =>
        doctor.PostAsync<BloodAsked>("/api/v1/blood-bank/requests", new CreateBloodRequestRequest(
            patientId, null, null, BloodComponentType.PRBC, 1, BloodRequestUrgency.Routine, "Pre-operative anaemia", null, 8.2m, null));

    private static async Task<BloodRequestListItem> BloodRequestAsync(ApiClient api, string requestNumber) =>
        (await api.GetAsync<PagedResult<BloodRequestListItem>>($"/api/v1/blood-bank/requests?search={requestNumber}")).Items.ShouldHaveSingleItem();

    private static async Task<Guid> ReferAsync(ApiClient doctor, Guid patientId) =>
        (await doctor.PostAsync<Created>("/api/v1/physio/referrals", new CreatePhysioReferralRequest(
            patientId, null, null, null, OrderPriority.Routine, "Frozen shoulder after the operation", 6))).Id;

    private static async Task<PhysioReferralListItem> ReferralAsync(ApiClient api, string uhid, Guid referralId) =>
        (await api.GetAsync<PagedResult<PhysioReferralListItem>>($"/api/v1/physio/referrals?search={uhid}&pageSize=50")).Items.Single(r => r.Id == referralId);

    /// <summary>The referral's first session, booked for now, today (the session's booking is covered by its own tests).</summary>
    private async Task SessionTodayAsync(Guid referralId, Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var referral = await db.Set<PhysioReferral>().IgnoreQueryFilters().SingleAsync(r => r.Id == referralId, Ct);
        db.Add(new PhysioSession
        {
            FacilityId = referral.FacilityId,
            ReferralId = referralId,
            PatientId = patientId,
            SessionNumber = 1,
            ScheduledAt = DateTimeOffset.UtcNow,
            Status = PhysioSessionStatus.Scheduled,
        });
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>The patient enrolled in the dialysis unit, sero-negative, with a session booked for tomorrow (the enrolment's checks are covered by their tests).</summary>
    private async Task DialysisAsync(Guid patientId, Guid sameFacilityBookingId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var facilityId = await db.Set<SurgeryBooking>().IgnoreQueryFilters().Where(b => b.Id == sameFacilityBookingId).Select(b => b.FacilityId).SingleAsync(Ct);
        var profile = new DialysisPatientProfile
        {
            FacilityId = facilityId,
            PatientId = patientId,
            DryWeightKg = 64m,
            VascularAccess = VascularAccessType.AVF,
            AccessSite = "Left brachiocephalic",
            ScheduleDays = [Weekday.Tuesday, Weekday.Saturday],
            Shift = DialysisShift.Evening,
            SeroStatus = SeroStatus.Negative,
            SeroTestedOn = DateOnly.FromDateTime(DateTime.UtcNow),
            PrimaryDiagnosis = "CKD stage 5",
            EnrolledOn = DateOnly.FromDateTime(DateTime.UtcNow),
        };
        db.Add(profile);
        db.Add(new DialysisSession
        {
            FacilityId = facilityId,
            SessionNumber = "IT-DS-" + Letters(8).ToUpperInvariant(),
            PatientId = patientId,
            ProfileId = profile.Id,
            ScheduledDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1),
            Shift = DialysisShift.Evening,
            Status = DialysisSessionStatus.Scheduled,
        });
        await db.SaveChangesAsync(Ct);
    }

    private async Task<ApiClient> AccountAsync(string prefix, string role)
    {
        var userName = prefix + Letters(8);
        await server.CreateStaffAccountAsync(userName, role);
        return await server.SignInAsync(userName);
    }

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));

    private sealed record BloodAsked(Guid Id, string RequestNumber);

    private sealed record Created(Guid Id);
}
