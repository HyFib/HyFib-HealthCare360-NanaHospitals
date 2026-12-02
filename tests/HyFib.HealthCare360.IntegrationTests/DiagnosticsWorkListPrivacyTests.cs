using HyFib.HealthCare360.Modules.Diagnostics.Domain;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Cardiology;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Imaging;
using HyFib.HealthCare360.Modules.Diagnostics.Features.Cardiology;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabOrders;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabResults;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabSamples;
using HyFib.HealthCare360.Modules.Diagnostics.Features.Radiology;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The diagnostics departments' work lists (EHR-07, added at the user's request after the review of 2 December 2026): they
/// named restricted (VIP) patients to everyone in the department, as the bed board, the doctor's worklist, the ward round and
/// the OPD queue do not. A restricted patient the user may not open now reads "Restricted patient", the UHID, the numbers
/// and the test or study kept so the bench still matches the sample; a patient in a sensitive category the user does not
/// hold keeps the name and loses the clinical text; whoever may open the record sees it all; and every list is recorded.
/// </summary>
public sealed class DiagnosticsWorkListPrivacyTests(HospitalServer server)
{
    private const string RestrictedName = "Restricted patient";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_restricted_patient_is_not_named_on_the_department_lists_to_those_who_may_not_open_the_record()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var radiographer = await server.SignInAsync(HospitalServer.Users.Radiographer);
        var cardiologyTechnician = await server.SignInAsync(HospitalServer.Users.CardiologyTechnician);
        var (vip, name) = await RegisterAsync(admin, vip: true);
        var tube = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-FBS", vip.Id);

        // The bench: the tube on the lab worklist, its order on the accession list, and the tube found by its barcode.
        var onBench = (await lab.GetAsync<PagedResult<WorklistItem>>($"/api/v1/lab/worklist?search={tube.Barcode}")).Items.ShouldHaveSingleItem();
        (onBench.PatientName, onBench.IsRestricted, onBench.IsConfidential).ShouldBe((RestrictedName, true, false));
        (onBench.Uhid, onBench.Barcode, onBench.Tests.Count).ShouldBe((vip.Uhid, tube.Barcode, 1), "the bench still matches the sample and the patient by UHID and barcode");

        // The list is recorded as a search of patients is: what was searched for, and whom it showed.
        var listed = await AuditAsync("lab.worklist.searched", $"Searched the lab worklist for \"{tube.Barcode}\"");
        listed.Category.ShouldBe(AuditCategories.PhiAccess);
        listed.Details.ShouldNotBeNull().ShouldContain(vip.Id.ToString());
        var ordered = (await lab.GetAsync<PagedResult<LabOrderListItem>>($"/api/v1/lab/orders?patientId={vip.Id}")).Items.ShouldHaveSingleItem();
        (ordered.PatientName, ordered.IsRestricted, ordered.Uhid).ShouldBe((RestrictedName, true, vip.Uhid));
        var scanned = await lab.GetAsync<SampleLookup>($"/api/v1/lab/samples/by-barcode/{tube.Barcode}");
        (scanned.PatientName, scanned.IsRestricted, scanned.Uhid).ShouldBe((RestrictedName, true, vip.Uhid));

        // Imaging and cardiology lists the same way.
        var xray = await AddStudyAsync(admin, vip.Id);
        var onImaging = (await radiographer.GetAsync<PagedResult<ImagingStudyListItem>>($"/api/v1/radiology/studies?search={xray.Accession}"))
            .Items.ShouldHaveSingleItem();
        (onImaging.PatientName, onImaging.IsRestricted, onImaging.Uhid, onImaging.StudyName).ShouldBe((RestrictedName, true, vip.Uhid, "X-ray chest PA"));
        var ecg = await AddEcgAsync(admin, vip.Id);
        var onCardiology = (await cardiologyTechnician.GetAsync<PagedResult<CardiologyStudyListItem>>($"/api/v1/cardiology/studies?search={ecg}"))
            .Items.ShouldHaveSingleItem();
        (onCardiology.PatientName, onCardiology.IsRestricted, onCardiology.Uhid).ShouldBe((RestrictedName, true, vip.Uhid));

        // Whoever may open restricted records sees the name, as before.
        var seen = (await admin.GetAsync<PagedResult<WorklistItem>>($"/api/v1/lab/worklist?search={tube.Barcode}")).Items.ShouldHaveSingleItem();
        seen.PatientName.ShouldContain(name);
        seen.IsRestricted.ShouldBeFalse();
        (await admin.GetAsync<PagedResult<ImagingStudyListItem>>($"/api/v1/radiology/studies?search={xray.Accession}")).Items.ShouldHaveSingleItem()
            .PatientName.ShouldContain(name);
        (await admin.GetAsync<PagedResult<CardiologyStudyListItem>>($"/api/v1/cardiology/studies?search={ecg}")).Items.ShouldHaveSingleItem()
            .PatientName.ShouldContain(name);
    }

    [Fact]
    public async Task A_patient_in_a_sensitive_category_keeps_the_name_and_loses_the_clinical_text_for_those_who_do_not_hold_it()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var (patient, name) = await RegisterAsync(admin, vip: false);
        await PutInCategoryAsync(patient.Id, SensitiveCategory.Hiv);
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-2));
        var call = await AddCriticalCallAsync(admin, patient.Id, day, "CD4 count 45 cells/µL (CriticalLow)", "Told the ART centre's doctor.");

        // The lab technician holds no HIV permission: the register names the patient, without the finding or the notes.
        var shown = await CallAsync(lab, call, day);
        shown.PatientName.ShouldContain(name);
        (shown.Uhid, shown.IsRestricted, shown.IsConfidential).ShouldBe((patient.Uhid, false, true));
        (shown.Finding, shown.Notes).ShouldBe(("Confidential record", (string?)null));
        (shown.InformedPersonName, shown.ReadBackConfirmed).ShouldBe(("Dr. Meena", true), "who was told, and that it was read back, stay");

        // Whoever may open the record reads the call as before.
        var opened = await CallAsync(admin, call, day);
        (opened.Finding, opened.Notes, opened.IsConfidential).ShouldBe(("CD4 count 45 cells/µL (CriticalLow)", "Told the ART centre's doctor.", false));
    }

    /// <summary>A critical call of the register for the day, as <paramref name="api"/> is shown it.</summary>
    private static async Task<CriticalCallDto> CallAsync(ApiClient api, Guid id, DateOnly day) =>
        (await api.GetAsync<PagedResult<CriticalCallDto>>($"/api/v1/lab/critical-calls?from={day:yyyy-MM-dd}&to={day:yyyy-MM-dd}&pageSize=200"))
            .Items.Single(c => c.Id == id);

    private async Task<AuditEvent> AuditAsync(string action, string summary)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(e => e.Action == action && e.Summary == summary)
            .OrderByDescending(e => e.Id)
            .FirstAsync(Ct);
    }

    /// <summary>Puts the patient's record in the category, as a released reactive HIV result would.</summary>
    private async Task PutInCategoryAsync(Guid patientId, SensitiveCategory category)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        (await db.Set<Patient>().IgnoreQueryFilters().Where(p => p.Id == patientId)
            .ExecuteUpdateAsync(p => p.SetProperty(x => x.SensitiveCategories, category), Ct)).ShouldBe(1);
    }

    /// <summary>A critical call documented for the patient on <paramref name="day"/>, at the admin's facility.</summary>
    private async Task<Guid> AddCriticalCallAsync(ApiClient admin, Guid patientId, DateOnly day, string finding, string notes)
    {
        var facilityId = await FacilityAsync(admin);
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var call = new CriticalCallLog
        {
            FacilityId = facilityId,
            Kind = DiagnosticKind.Laboratory,
            PatientId = patientId,
            Finding = finding,
            InformedPersonName = "Dr. Meena",
            InformedPersonRole = "Medical officer",
            Method = CommunicationMethod.Phone,
            InformedAt = new DateTimeOffset(day.ToDateTime(new TimeOnly(6, 30)), TimeSpan.Zero),
            ReadBackConfirmed = true,
            Notes = notes,
        };
        db.Add(call);
        await db.SaveChangesAsync(Ct);
        return call.Id;
    }

    /// <summary>An X-ray chest of the patient at the admin's facility, ordered moments ago, so today's list holds it at any hour.</summary>
    private async Task<(Guid Id, string Accession)> AddStudyAsync(ApiClient admin, Guid patientId)
    {
        var facilityId = await FacilityAsync(admin);
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var study = new ImagingStudy
        {
            FacilityId = facilityId,
            PatientId = patientId,
            AccessionNumber = "NHRDG" + Digits(7),
            ServiceCode = "RAD-XR-CHEST",
            StudyName = "X-ray chest PA",
            Modality = Modality.XR,
            BodyPart = "Chest",
            Priority = OrderPriority.Routine,
            OrderedAt = DateTimeOffset.UtcNow.AddSeconds(-5),
            Status = ImagingStudyStatus.Ordered,
            StudyInstanceUid = DicomConventions.NewUid(),
        };
        db.Add(study);
        await db.SaveChangesAsync(Ct);
        return (study.Id, study.AccessionNumber);
    }

    /// <summary>A 12-lead ECG of the patient at the admin's facility, ordered moments ago. Returns its accession number.</summary>
    private async Task<string> AddEcgAsync(ApiClient admin, Guid patientId)
    {
        var facilityId = await FacilityAsync(admin);
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var study = new CardiologyStudy
        {
            FacilityId = facilityId,
            PatientId = patientId,
            AccessionNumber = "NHCDG" + Digits(7),
            ServiceCode = "CARD-ECG",
            StudyName = "ECG (12-lead)",
            StudyType = CardiologyStudyType.Ecg,
            Priority = OrderPriority.Routine,
            OrderedAt = DateTimeOffset.UtcNow.AddSeconds(-5),
            Status = CardiologyStudyStatus.Ordered,
        };
        db.Add(study);
        await db.SaveChangesAsync(Ct);
        return study.AccessionNumber;
    }

    private static async Task<Guid> FacilityAsync(ApiClient admin) =>
        (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId ?? throw new InvalidOperationException("The administrator has no facility.");

    /// <summary>A new patient, VIP or not, and the last name, which no other patient of the run has.</summary>
    private static async Task<(PatientCreated Patient, string Name)> RegisterAsync(ApiClient admin, bool vip)
    {
        var first = TestPatients.FirstName("Gopal");
        var last = "Worklist" + Letters(8);
        var created = await TestPatients.RegisterAsync(admin, new RegisterPatientRequest(
            Title: null, FirstName: first, MiddleName: null, LastName: last, Gender: Gender.Male,
            DateOfBirth: new DateOnly(1962, 1, 1).AddDays(Random.Shared.Next(7300)), AgeYears: null, AgeMonths: null,
            Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: vip, Notes: null,
            ConfirmedNotDuplicate: true, NotDuplicateReason: TestPatients.NotDuplicateReason));
        return (created, last);
    }

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));
}
