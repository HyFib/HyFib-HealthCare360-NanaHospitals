using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Attendance;
using HyFib.HealthCare360.Modules.HR.Features.Leave;
using HyFib.HealthCare360.Modules.HR.Features.Rostering;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Features.Appointments;
using HyFib.HealthCare360.Modules.Scheduling.Features.Availability;
using HyFib.HealthCare360.Modules.Scheduling.Features.Schedules;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static HyFib.HealthCare360.IntegrationTests.RosterSteps;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// ROS-07: a doctor's OPD slots follow HR. Once a published roster has the doctor in it, their slots on its days are only
/// within duty that allows OPD (a draft changes nothing); approved leave takes their slots away on any day; a doctor HR does
/// not roster keeps their weekly sessions. A booking a published roster or an approved leave leaves outside duty has its
/// patient told, as a leave's would, and the notice goes once the leave is cancelled; a slot outside duty is refused even
/// when the client sends it.
/// </summary>
public sealed class RosterDoctorDutyTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_doctors_slots_follow_the_published_roster_and_approved_leave_while_an_unrostered_doctor_keeps_their_sessions()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var hr = await server.SignInAsync(HospitalServer.Users.HrManager);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var department = await DepartmentAsync(server);
        var shifts = await ShiftsAsync(hr);
        shifts["NGT"].AllowsOpd.ShouldBeFalse("a night on duty is casualty and the wards, not outpatients");

        // Two consultants with the same morning sessions every day; only Dr. Arun is on HR's rolls and rostered.
        var arun = await DoctorAsync(admin, department, "Arun");
        var bala = await DoctorAsync(admin, department, "Bala");
        var designations = await DesignationsAsync(hr);
        var employee = await EmployeeAsync(hr, department, "Arun", designations["CONS"], arun);
        var period = await PeriodAsync(hr, department, days: 7);
        var day = period.FromDate;
        await hr.PutAsync<RosterSaveResult>(Roster, new SaveRosterRequest(
            [Duty(employee.Id, day, shifts["EVE"]), Duty(employee.Id, day.AddDays(1), shifts["MOR"]), Off(employee.Id, day.AddDays(2))]));

        // A draft changes nothing: the morning's 16 slots are there, and a patient books the first.
        (await SlotsAsync(frontOffice, arun, day)).Count.ShouldBe(16);
        var early = await BookAsync(frontOffice, await PatientAsync(frontOffice), arun, (await SlotsAsync(frontOffice, arun, day))[0].StartsAt);
        var leaveDay = day.AddDays(9);
        var later = await BookAsync(frontOffice, await PatientAsync(frontOffice), arun, (await SlotsAsync(frontOffice, arun, leaveDay))[2].StartsAt);
        Guid? leaveId = null;
        try
        {
            // Published: an evening duty leaves no morning OPD, a morning duty all of it, a week off none; Dr. Bala keeps his.
            period = await hr.GetAsync<RosterPeriodDto>($"{Periods}/{period.Id}");
            await hr.PostAsync<RosterPeriodDto>($"{Periods}/{period.Id}/publish", new PublishRosterPeriodRequest(period.Version, null));
            (await SlotsAsync(frontOffice, arun, day)).ShouldBeEmpty();
            (await SlotsAsync(frontOffice, arun, day.AddDays(1))).Count.ShouldBe(16);
            (await SlotsAsync(frontOffice, arun, day.AddDays(2))).ShouldBeEmpty();
            (await SlotsAsync(frontOffice, bala, day)).Count.ShouldBe(16);

            // ROS-09: who is on duty now in the department, of a staff category, as the published roster has it.
            var evening = shifts["EVE"];
            var duringEvening = new DateTimeOffset(day.ToDateTime(evening.StartTime.AddHours(1)), TimeSpan.FromHours(5.5));
            (await OnDutyAsync(employee.Id, department, "Medical", duringEvening)).ShouldNotBeNull().ShiftCode.ShouldBe("EVE");
            (await OnDutyAsync(employee.Id, department, "Nursing", duringEvening)).ShouldBeNull();
            (await OnDutyAsync(employee.Id, department, null, duringEvening.AddDays(2))).ShouldBeNull("a week off is no duty");

            // The booking the evening duty leaves without the doctor: its patient is told, and a slot outside duty is refused.
            (await NoticedAsync(early.Id)).ShouldBeTrue();
            await RefusedAsync(frontOffice, HttpMethod.Post, "/api/v1/scheduling/appointments",
                Booking(await PatientAsync(frontOffice), arun, early.StartsAt.AddMinutes(30)), HttpStatusCode.UnprocessableEntity, "appointment.slot_unavailable");

            // Approved leave takes a day's slots away, rostered or not, and tells the patient booked then; cancelled, it gives them back.
            // The administrator applies for him and HR approves: nobody decides a request they made.
            var lop = await HrReviewSteps.LeaveTypeAsync(hr, "LOP");
            leaveId = await HrReviewSteps.ApplyAsync(admin, employee.Id, lop, leaveDay);
            (await NoticedAsync(later.Id)).ShouldBeFalse();
            await hr.PostAsync($"/api/v1/hr/leave/requests/{leaveId}/approve", new DecisionRequest("Approved for the test"));
            (await SlotsAsync(frontOffice, arun, leaveDay)).ShouldBeEmpty();
            (await NoticedAsync(later.Id)).ShouldBeTrue();
            (await SlotsAsync(frontOffice, bala, leaveDay)).Count.ShouldBe(16);

            await hr.PostAsync($"/api/v1/hr/leave/requests/{leaveId}/cancel", new CancelLeaveRequest("Leave not needed after all"));
            leaveId = null;
            (await SlotsAsync(frontOffice, arun, leaveDay)).Count.ShouldBe(16);
            (await NoticedAsync(later.Id)).ShouldBeFalse();
        }
        finally
        {
            if (leaveId is { } open)
            {
                using var _ = await hr.SendRawAsync(HttpMethod.Post, $"/api/v1/hr/leave/requests/{open}/cancel", new CancelLeaveRequest("Test over"));
            }

            await CancelAsync(frontOffice, early.Id);
            await CancelAsync(frontOffice, later.Id);
        }
    }

    private static async Task<Guid> DoctorAsync(ApiClient admin, Guid department, string firstName)
    {
        var created = await admin.PostAsync<JsonElement>("/api/v1/masters/practitioners", new SavePractitionerRequest(
            Code: $"RD{HrReviewSteps.Letters(8)}", Title: "Dr.", FirstName: firstName, LastName: "Duty" + HrReviewSteps.Letters(6), Gender: Gender.Male,
            Qualification: "MD (General Medicine)", RegistrationCouncil: "Tamil Nadu Medical Council", RegistrationNumber: Random.Shared.Next(100000, 999999).ToString(System.Globalization.CultureInfo.InvariantCulture),
            HprId: null, SpecialtyId: null, DepartmentId: department, Kind: PractitionerKind.Consultant, Phone: null, Email: null, ConsultationFeeNew: 0m,
            ConsultationFeeFollowUp: 0m, FollowUpValidityDays: 7, Languages: null, Bio: null, PhotoFileId: null, SignatureFileId: null,
            AvailableForOnlineBooking: false, AvailableForTelehealth: false, FacilityIds: null, IsActive: true, Version: null));
        var id = created.GetProperty("id").GetGuid();
        await admin.PostAsync<SchedulesCreated>("/api/v1/scheduling/schedules", new CreateSchedulesRequest(
            id, department, Enum.GetValues<Weekday>(), new TimeOnly(9, 0), new TimeOnly(13, 0), SlotMinutes: 15, CapacityPerSlot: 1,
            ConsultationMode.InPerson, Room: "OPD-RS", EffectiveFrom: Today, EffectiveTo: null, Notes: "Morning OPD of a roster test"));
        return id;
    }

    private static async Task<List<SlotDto>> SlotsAsync(ApiClient frontOffice, Guid practitionerId, DateOnly day) =>
        [.. (await frontOffice.GetAsync<List<PractitionerAvailability>>(
                $"/api/v1/scheduling/slots?practitionerId={practitionerId}&from={day:O}&to={day:O}&mode=InPerson&includeFull=true"))
            .SelectMany(a => a.Slots).OrderBy(s => s.StartsAt)];

    private static async Task<Guid> PatientAsync(ApiClient frontOffice) =>
        (await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Ms.", FirstName: TestPatients.FirstName("Revathi"), MiddleName: null, LastName: "Duty" + HrReviewSteps.Letters(8), Gender: Gender.Female,
            DateOfBirth: new DateOnly(1980, 1, 1).AddDays(Random.Shared.Next(3650)), AgeYears: null, AgeMonths: null,
            Phone: "8" + string.Concat(Enumerable.Range(0, 9).Select(_ => Random.Shared.Next(10))), AlternatePhone: null, Email: null, Address: null,
            BloodGroup: null, MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null, Category: null, AbhaNumber: null,
            AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null, ConfirmedNotDuplicate: false))).Id;

    private static BookAppointmentRequest Booking(Guid patientId, Guid practitionerId, DateTimeOffset startsAt) =>
        new(patientId, practitionerId, startsAt, AppointmentChannel.Phone, AppointmentVisitType.New, IsTelehealth: false, "Fever", Notes: null);

    private static Task<AppointmentDetail> BookAsync(ApiClient frontOffice, Guid patientId, Guid practitionerId, DateTimeOffset startsAt) =>
        frontOffice.PostAsync<AppointmentDetail>("/api/v1/scheduling/appointments", Booking(patientId, practitionerId, startsAt));

    private static async Task CancelAsync(ApiClient frontOffice, Guid appointmentId)
    {
        using var _ = await frontOffice.SendRawAsync(HttpMethod.Post, $"/api/v1/scheduling/appointments/{appointmentId}/cancel",
            new CancelAppointmentRequest(CancellationReason.Other, "Booked for a roster test", NotifyPatient: false));
    }

    /// <summary>The employee's duty at <paramref name="at"/> if the roster has them on duty in the department then.</summary>
    private async Task<OnDutyStaff?> OnDutyAsync(Guid employeeId, Guid department, string? category, DateTimeOffset at)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var facilityId = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Employee>().IgnoreQueryFilters()
            .Where(e => e.Id == employeeId).Select(e => e.FacilityId).SingleAsync(Ct);
        var onDuty = await scope.ServiceProvider.GetRequiredService<IDoctorDutySource>().OnDutyAsync(facilityId, department, category, at, Ct);
        return onDuty.SingleOrDefault(s => s.EmployeeId == employeeId);
    }

    /// <summary>Whether the booking's patient is (to be) told that the doctor is not available.</summary>
    private async Task<bool> NoticedAsync(Guid appointmentId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AppointmentReminderSent>().AsNoTracking()
            .AnyAsync(r => r.AppointmentId == appointmentId && r.Kind == AppointmentReminder.DoctorUnavailable, Ct);
    }
}
