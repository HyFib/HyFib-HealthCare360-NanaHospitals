using HyFib.HealthCare360.Modules.Diagnostics;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Imaging;
using HyFib.HealthCare360.Modules.Diagnostics.Features.Radiology;
using HyFib.HealthCare360.Modules.Diagnostics.Services;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The PCPNDT Form F register the Appropriate Authority inspects numbers its forms without a gap (review of 2 December
/// 2026, T4): the form's number is taken in the same transaction as the form is saved, so a declaration whose save fails
/// gives its number back, and the next form takes it.
/// </summary>
public sealed class FormFNumberTests(HospitalServer server)
{
    private const string Registration = "PNDT/TN/2026/0077";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_declaration_whose_save_fails_takes_no_number_from_the_form_f_register()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var radiographer = await server.SignInAsync(HospitalServer.Users.Radiographer);
        var facilityId = (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId.ShouldNotBeNull();
        var woman = await RegisterWomanAsync(admin);
        var studyId = await AddPregnancyScanAsync(facilityId, woman);
        await using var settingScope = server.Services.CreateAsyncScope();
        var settings = settingScope.ServiceProvider.GetRequiredService<ISettingsService>();
        await settings.SetAsync(FormFService.RegistrationSetting, Registration, facilityId, false, Ct);
        try
        {
            var before = await CounterAsync(facilityId);

            // Something else in the same unit of work fails the save (here a Form F of no study): the declaration is not saved.
            await using (var scope = server.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
                db.Add(new FormF { FacilityId = facilityId, ImagingStudyId = Guid.CreateVersion7(), PatientId = woman, FormNumber = "IT-FF-" + Digits(8), RegistrationNumber = Registration });
                await Should.ThrowAsync<DbUpdateException>(() => scope.ServiceProvider.GetRequiredService<FormFService>().DeclareAsync(studyId, Declaration(), Ct));
            }

            (await CounterAsync(facilityId)).ShouldBe(before, "the number went back with the failed save");

            // Declared again, the form takes the register's next number.
            var declared = await radiographer.PutAsync<FormFDto>($"/api/v1/radiology/studies/{studyId}/form-f", Declaration());
            var after = (await CounterAsync(facilityId)).ShouldNotBeNull();
            after.ShouldBe((before ?? 0) + 1);
            declared.FormNumber.ShouldEndWith(after.ToString("D6", System.Globalization.CultureInfo.InvariantCulture));
        }
        finally
        {
            await settings.RemoveAsync(FormFService.RegistrationSetting, facilityId, Ct);
        }
    }

    /// <summary>The facility's Form F counter: the last number the register gave, or null before its first form.</summary>
    private async Task<long?> CounterAsync(Guid facilityId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<NumberSeries>().IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.Key == DiagnosticsNumberSeries.FormF.Key && s.FacilityId == facilityId)
            .Select(s => (long?)s.CurrentValue)
            .FirstOrDefaultAsync(Ct);
    }

    /// <summary>An ultrasound in pregnancy, ordered for the woman at the facility: its Form F is declared before the scan.</summary>
    private async Task<Guid> AddPregnancyScanAsync(Guid facilityId, Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var study = new ImagingStudy
        {
            FacilityId = facilityId,
            PatientId = patientId,
            AccessionNumber = "NHRDF" + Digits(7),
            ServiceCode = "RAD-USG-OBS",
            StudyName = "USG obstetric",
            Modality = Modality.US,
            BodyPart = "Abdomen",
            Priority = OrderPriority.Routine,
            OrderedAt = DateTimeOffset.UtcNow.AddHours(-1),
            Status = ImagingStudyStatus.Ordered,
            RequiresFormF = true,
            StudyInstanceUid = DicomConventions.NewUid(),
        };
        db.Add(study);
        await db.SaveChangesAsync(Ct);
        return study.Id;
    }

    private static SaveFormFDeclarationRequest Declaration() => new(
        AgeYears: 26, HusbandOrFatherName: "Ravi Shankar", Address: "4, Temple Street, Madurai 625001", Phone: "9876543210",
        LivingSons: 1, LivingDaughters: 0, LastMenstrualPeriod: null, WeeksOfPregnancy: 9, FormFReferral.Doctor,
        ReferringDoctorName: "Dr. Kavitha Raman", ReferringDoctorAddress: "Raman Clinic, Anna Nagar, Madurai",
        [FormFIndication.GestationalAge], OtherIndication: null, SignedFormFileId: null, WomanDeclared: true);

    private static async Task<Guid> RegisterWomanAsync(ApiClient api) =>
        (await TestPatients.RegisterAsync(api, new RegisterPatientRequest(
            Title: "Mrs.", FirstName: TestPatients.FirstName("Divya"), MiddleName: null, LastName: "Register" + Letters(8), Gender: Gender.Female,
            DateOfBirth: new DateOnly(1999, 3, 1).AddDays(Random.Shared.Next(300)), AgeYears: null, AgeMonths: null,
            Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null, GuardianName: null,
            GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null, EmergencyContactRelation: null, Occupation: null,
            Religion: null, Nationality: null, PreferredLanguage: null, Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null,
            PhotoFileId: null, IsVip: false, Notes: null, ConfirmedNotDuplicate: true, NotDuplicateReason: TestPatients.NotDuplicateReason))).Id;

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
