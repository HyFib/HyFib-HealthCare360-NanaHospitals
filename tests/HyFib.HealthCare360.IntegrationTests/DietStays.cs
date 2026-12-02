using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Dietary;
using HyFib.HealthCare360.Modules.SupportServices.Features.Dietary;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A new patient admitted for a dietary test, on a bed added for the stay in the ward asked for, and the meal plan as the
/// ward's pantry reads it: the dietary tests check the meals of their own patient among the hospital's.
/// </summary>
internal static class DietStays
{
    public const string Orders = "/api/v1/dietary/orders";

    /// <summary>Front office registers a new patient and admits him, self-paying, to a new bed of the ward, under the doctor.</summary>
    public static async Task<(Guid AdmissionId, TestBed Bed)> AdmitAsync(HospitalServer server, string wardCode)
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var consultantId = (await doctor.GetAsync<AuthUser>("/api/v1/auth/me")).PractitionerId
                           ?? throw new InvalidOperationException("The doctor's account is not linked to a practitioner.");
        var patient = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mr.", FirstName: TestPatients.FirstName("Suresh"), MiddleName: null, LastName: "Pantry" + Letters(8), Gender: Gender.Male,
            DateOfBirth: new DateOnly(1958, 1, 1).AddDays(Random.Shared.Next(3650)), AgeYears: null, AgeMonths: null,
            Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
            ConfirmedNotDuplicate: false));
        var bed = await TestBeds.AddAsync(server, wardCode);
        var admission = await frontOffice.PostAsync<AdmissionCreated>("/api/v1/inpatient/admissions", new AdmitPatientRequest(
            PatientId: patient.Id, BedId: bed.BedId, Type: AdmissionType.Elective, Source: AdmissionSource.OutPatient, SourceVisitId: null,
            DepartmentId: null, AdmittingPractitionerId: consultantId, ConsultantPractitionerId: consultantId,
            ProvisionalDiagnosis: "Elective hernia repair", ReferredBy: null, PayerType: PayerType.Self, PayerId: null, PolicyNumber: null,
            IsMlc: false, MlcNumber: null, ExpectedDischargeDate: null, AttendantName: null, AttendantRelation: null, AttendantPhone: null,
            AdmittedAt: null, Notes: null));
        return (admission.Id, bed);
    }

    /// <summary>A diet order for the stay, from <paramref name="start"/> (today when null), with the diet's usual rounds.</summary>
    public static CreateDietOrderRequest Order(Guid admissionId, DietTypeDto diet, DateOnly? start = null) =>
        new(admissionId, diet.Id, FoodPreference.Vegetarian, ["Low salt"], "Peanuts", Instructions: null, FluidRestrictionMl: null,
            CalorieTargetKcal: null, MealSlots: null, StartDate: start, OrderedByPractitionerId: null);

    public static async Task<DietTypeDto> DietAsync(ApiClient client, string code) =>
        (await client.GetAsync<List<DietTypeDto>>("/api/v1/dietary/diet-types")).Single(t => t.Code == code);

    /// <summary>The day's plan brought up to date with the diet orders, as the hourly job does it.</summary>
    public static Task<MealPlanResult> GenerateAsync(ApiClient pantry, DateOnly date) =>
        pantry.PostAsync<MealPlanResult>("/api/v1/dietary/meal-plans/generate", new GenerateMealPlanRequest(date));

    /// <summary>The stay's meals on the day's ward-wise plan (cancelled meals are not on it), in service order.</summary>
    public static async Task<List<PlannedMealDto>> MealsAsync(ApiClient pantry, DateOnly date, Guid admissionId, Guid? wardId = null)
    {
        var plan = await pantry.GetAsync<List<WardMealPlan>>(
            $"/api/v1/dietary/meal-plans?date={date:yyyy-MM-dd}" + (wardId is { } ward ? $"&wardId={ward}" : string.Empty));
        return [.. plan.SelectMany(w => w.Items).Where(m => m.AdmissionId == admissionId).OrderBy(m => m.ServiceTime)];
    }

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
