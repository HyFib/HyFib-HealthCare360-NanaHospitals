using System.Text.Json;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Features.Appointments;
using HyFib.HealthCare360.Modules.Scheduling.Features.Availability;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// What the front-office review tests share (FO-2 to FO-6): patients registered for one test, the demonstration doctor's free
/// clinic slots on days other tests leave alone, bookings made through the staff API, and the rows as stored.
/// </summary>
internal static class FrontOfficeTestKit
{
    private static readonly TimeSpan IndiaOffset = TimeSpan.FromMinutes(330);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The practitioner the demonstration doctor's account is linked to.</summary>
    public static async Task<Guid> DoctorIdAsync(HospitalServer server)
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        return (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
    }

    /// <summary>
    /// The doctor's free clinic slots, earliest first, from <paramref name="daysAhead"/> days on (a week of them), at least
    /// <paramref name="count"/> of them.
    /// </summary>
    public static async Task<IReadOnlyList<SlotDto>> FreeSlotsAsync(ApiClient desk, Guid practitionerId, int daysAhead, int count = 1)
    {
        var from = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(IndiaOffset).DateTime).AddDays(daysAhead);
        var availability = await desk.GetAsync<List<PractitionerAvailability>>(
            $"/api/v1/scheduling/slots?practitionerId={practitionerId}&from={from:O}&to={from.AddDays(6):O}&mode=InPerson&includeFull=false");
        var free = availability.SelectMany(a => a.Slots).Where(s => s.Available > 0).OrderBy(s => s.StartsAt).Take(count).ToList();
        return free.Count == count ? free : throw new InvalidOperationException($"The doctor has fewer than {count} free slots that week.");
    }

    /// <summary>The doctor's first free video slot in the coming week that starts late enough to book online.</summary>
    public static async Task<SlotDto> FreeVideoSlotAsync(ApiClient desk, Guid practitionerId)
    {
        var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(IndiaOffset).DateTime);
        var availability = await desk.GetAsync<List<PractitionerAvailability>>(
            $"/api/v1/scheduling/slots?practitionerId={practitionerId}&from={today:O}&to={today.AddDays(6):O}&mode=Telehealth&includeFull=false");
        var earliest = DateTimeOffset.UtcNow.AddHours(3);
        return availability.SelectMany(a => a.Slots).Where(s => s.Available > 0 && s.StartsAt > earliest).MinBy(s => s.StartsAt)
               ?? throw new InvalidOperationException("The doctor has no free video slot in the coming week.");
    }

    public static Task<AppointmentDetail> BookAsync(
        ApiClient desk, Guid patientId, Guid practitionerId, DateTimeOffset startsAt, string? reason = "Review", string? notes = null, bool overbook = false) =>
        desk.PostAsync<AppointmentDetail>("/api/v1/scheduling/appointments", new BookAppointmentRequest(
            patientId, practitionerId, startsAt, AppointmentChannel.Phone, AppointmentVisitType.New, IsTelehealth: false, reason, notes, overbook,
            NotifyPatient: false));

    /// <summary>A new patient, on a number of their own unless one is given; restricted (VIP) when asked.</summary>
    public static async Task<(PatientCreated Patient, string Phone)> RegisterAsync(ApiClient desk, string firstName, bool vip = false, string? phone = null)
    {
        var number = phone ?? NewMobile();
        var patient = await TestPatients.RegisterAsync(desk, new RegisterPatientRequest(
            Title: null, FirstName: firstName, MiddleName: null, LastName: "Desk" + Letters(8), Gender: Gender.Female,
            DateOfBirth: new DateOnly(1960, 1, 1).AddDays(Random.Shared.Next(9000)), AgeYears: null, AgeMonths: null,
            Phone: number, AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: vip, Notes: null,
            ConfirmedNotDuplicate: true, NotDuplicateReason: TestPatients.NotDuplicateReason));
        return (patient, number);
    }

    /// <summary>Puts the record in a sensitive category, as a diagnosis would.</summary>
    public static async Task PutInCategoryAsync(HospitalServer server, Guid patientId, SensitiveCategory category)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var patient = await db.Set<Patient>().SingleAsync(p => p.Id == patientId, Ct);
        patient.SensitiveCategories |= category;
        await db.SaveChangesAsync(Ct);
    }

    public static async Task<Appointment> AppointmentAsync(HospitalServer server, Guid id)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Appointment>()
            .IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == id, Ct);
    }

    public static async Task<WaitlistEntry> WaitlistEntryAsync(HospitalServer server, Guid id)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<WaitlistEntry>()
            .IgnoreQueryFilters().AsNoTracking().SingleAsync(w => w.Id == id, Ct);
    }

    public static string NewMobile() => "9" + string.Concat(Enumerable.Range(0, 9).Select(_ => (char)('0' + Random.Shared.Next(10))));

    public static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
