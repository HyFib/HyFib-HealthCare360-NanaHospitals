using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Domain.Emergency;
using HyFib.HealthCare360.Modules.Clinical.Domain.Idsp;
using HyFib.HealthCare360.Modules.Clinical.Features.Emergency;
using HyFib.HealthCare360.Modules.Clinical.Features.Idsp;
using HyFib.HealthCare360.Modules.Clinical.Features.VitalRegistration;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Services;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using static HyFib.HealthCare360.IntegrationTests.DischargeStays;
using static HyFib.HealthCare360.IntegrationTests.FrontOfficeTestKit;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;
using VitalReportStatus = HyFib.HealthCare360.Modules.Clinical.Domain.VitalReportStatus;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A casualty patient seen under a new UHID, whose record is merged into the patient's own once they are identified (review
/// platform-integrity-1), over the real API and the real merge approval. The emergency case follows its visit to the record
/// kept with its MLC register entry and its wound certificate, and the patient's IDSP notifiable case goes too. A death in
/// casualty under the duplicate leaves the record kept deceased from the time of death, with the certificate, and its bookings
/// still to come end. A sexual assault entered on the case after the merge makes the record kept confidential. A record kept
/// with its own death certificate keeps it.
/// </summary>
public sealed class CasualtyMergeTests(HospitalServer server)
{
    private const string Er = "/api/v1/emergency";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_emergency_case_its_mlc_entry_and_wound_certificate_and_the_notifiable_case_follow_the_patient_to_the_record_kept()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var mrd = await server.SignInAsync(Users.MrdOfficer);
        var (duplicateId, caseId, visitId) = await CasualtyAsync(frontOffice, doctor);
        await doctor.PutAsync<EmergencyCaseDetail>($"{Er}/cases/{caseId}/mlc", Mlc(MlcCause.Assault));
        var draft = await doctor.PutAsync<EmergencyCaseDetail>($"{Er}/cases/{caseId}/mlc/wound-certificate", WoundCertificate());
        await doctor.PostAsync<EmergencyCaseDetail>($"{Er}/cases/{caseId}/mlc/wound-certificate/sign", new CaseVersionRequest(draft.WoundCertificate!.Version));
        var cholera = await mrd.PostAsync<IdspCaseRow>("/api/v1/idsp/cases",
            new AddIdspCaseRequest(duplicateId, "CHOLERA", DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5)), null, null));
        var kept = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);

        await MergeAsync(duplicateId, kept.Id);

        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            (await db.Set<EmergencyCase>().IgnoreQueryFilters().Where(c => c.Id == caseId).Select(c => c.PatientId).SingleAsync(Ct)).ShouldBe(kept.Id, "the emergency case");
            (await db.Set<MlcRecord>().IgnoreQueryFilters().Where(m => m.VisitId == visitId).Select(m => m.PatientId).SingleAsync(Ct)).ShouldBe(kept.Id, "the MLC register entry");
            (await db.Set<WoundCertificate>().IgnoreQueryFilters().Where(w => w.VisitId == visitId).Select(w => w.PatientId).SingleAsync(Ct)).ShouldBe(kept.Id, "the wound certificate");
            (await db.Set<NotifiableCase>().IgnoreQueryFilters().Where(n => n.Id == cholera.Id).Select(n => n.PatientId).SingleAsync(Ct)).ShouldBe(kept.Id, "the IDSP case");
        }

        // The doctor opening the case sees the patient by the UHID the patient keeps.
        var opened = await doctor.GetAsync<EmergencyCaseDetail>($"{Er}/cases/{caseId}");
        (opened.PatientId, opened.Uhid, opened.Mlc.ShouldNotBeNull().Cause).ShouldBe((kept.Id, kept.Uhid, MlcCause.Assault));
        opened.WoundCertificate.ShouldNotBeNull().IsSigned.ShouldBeTrue();
    }

    [Fact]
    public async Task A_death_in_casualty_under_the_duplicate_leaves_the_record_kept_deceased_with_the_certificate_and_ends_its_bookings()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var (duplicateId, caseId, _) = await CasualtyAsync(frontOffice, doctor);
        var seen = await doctor.PostAsync<EmergencyCaseDetail>($"{Er}/cases/{caseId}/seen", new CaseVersionRequest((await doctor.GetAsync<EmergencyCaseDetail>($"{Er}/cases/{caseId}")).Version));
        var diedAt = DateTimeOffset.UtcNow.AddMinutes(-40);
        var death = await doctor.PostAsync<DeathRecordDto>("/api/v1/mrd/deaths", BirthsAndDeathsTests.Certificate(duplicateId, diedAt));
        await DeathCertificateConfirmationTests.ConfirmAsync(server, death);
        (await doctor.PostAsync<EmergencyCaseDetail>($"{Er}/cases/{caseId}/disposition", new DispositionRequest(
            EmergencyDisposition.Died, "Brought in after a road accident; no signs of life; declared by the duty doctor", null, seen.Version, DiedAt: diedAt)))
            .Disposition.ShouldBe(EmergencyDisposition.Died);

        // The patient, identified, had a booking to come under their own record.
        var (kept, _) = await RegisterAsync(frontOffice, "Selvam");
        var practitioner = await DoctorIdAsync(server);
        var booking = await BookAsync(frontOffice, kept.Id, practitioner, (await FreeSlotsAsync(frontOffice, practitioner, daysAhead: 17))[0].StartsAt);

        await MergeAsync(duplicateId, kept.Id);

        var survivor = await frontOffice.GetAsync<PatientDetail>($"/api/v1/patients/{kept.Id}");
        survivor.IsDeceased.ShouldBeTrue("the person died in casualty: the record kept says so");
        (survivor.DeceasedAt!.Value - diedAt).Duration().ShouldBeLessThan(TimeSpan.FromSeconds(1), "from the time on the certificate");
        (await doctor.GetAsync<DeathRecordDto>($"/api/v1/mrd/deaths/{death.Id}")).PatientId.ShouldBe(kept.Id, "the certificate goes with the death");
        (await AuditAsync(server, kept.Id, "patient.death_carried")).ShouldContain("merge");
        (await AppointmentAsync(server, booking.Id)).ShouldSatisfyAllConditions(
            a => a.Status.ShouldBe(AppointmentStatus.Cancelled),
            a => a.CancelledBy.ShouldBe(CancellationSource.System),
            a => a.CancelReason.ShouldBe(PatientDeceasedHandler.CancelledReason));
    }

    [Fact]
    public async Task A_sexual_assault_entered_on_the_case_after_the_merge_makes_the_record_kept_confidential()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var admin = await server.SignInAsync(Users.Admin);
        var (duplicateId, caseId, _) = await CasualtyAsync(frontOffice, doctor, Gender.Female);
        var kept = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);

        await MergeAsync(duplicateId, kept.Id);
        await doctor.PutAsync<EmergencyCaseDetail>($"{Er}/cases/{caseId}/mlc", Mlc(MlcCause.SexualAssault));

        (await admin.GetAsync<SensitiveCategoriesDto>($"/api/v1/patients/{kept.Id}/sensitive-categories")).Categories.ShouldBe([SensitiveCategory.SexualViolence]);
        using var closed = await frontOffice.SendRawAsync(HttpMethod.Get, $"{Er}/cases/{caseId}");
        closed.StatusCode.ShouldBe(HttpStatusCode.Forbidden, "the front office no longer opens the case: it is her clinical record");
        (await closed.Content.ReadAsStringAsync(Ct)).ShouldContain("patient.restricted");
    }

    [Fact]
    public async Task A_record_kept_with_its_own_death_certificate_keeps_it_and_the_duplicates_stays_for_the_medical_records_department()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var diedAt = DateTimeOffset.UtcNow.AddHours(-3);
        var (duplicateId, _, _) = await CasualtyAsync(frontOffice, doctor);
        var (keptId, _, _) = await CasualtyAsync(frontOffice, doctor);
        var duplicates = await doctor.PostAsync<DeathRecordDto>("/api/v1/mrd/deaths", BirthsAndDeathsTests.Certificate(duplicateId, diedAt));
        var own = await doctor.PostAsync<DeathRecordDto>("/api/v1/mrd/deaths", BirthsAndDeathsTests.Certificate(keptId, diedAt.AddMinutes(10)));

        await MergeAsync(duplicateId, keptId);

        // One certificate in the register per patient: the record kept keeps its own, and its own time of death.
        (await doctor.GetAsync<DeathRecordDto>($"/api/v1/mrd/deaths/{own.Id}")).PatientId.ShouldBe(keptId);
        (await doctor.GetAsync<DeathRecordDto>($"/api/v1/mrd/deaths/{duplicates.Id}")).PatientId.ShouldBe(duplicateId);
        ((await frontOffice.GetAsync<PatientDetail>($"/api/v1/patients/{keptId}")).DeceasedAt!.Value - diedAt.AddMinutes(10)).Duration()
            .ShouldBeLessThan(TimeSpan.FromSeconds(1));
        await using var scope = server.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<DeathRecord>().IgnoreQueryFilters()
            .CountAsync(d => d.PatientId == keptId && d.Status != VitalReportStatus.EnteredInError, Ct)).ShouldBe(1);
    }

    // ------------------------------------------------------------------ steps

    /// <summary>A patient brought to casualty and registered there under a new UHID, with the case on the board.</summary>
    private static async Task<(Guid PatientId, Guid CaseId, Guid VisitId)> CasualtyAsync(ApiClient frontOffice, ApiClient doctor, Gender gender = Gender.Male)
    {
        var (patientId, visit) = await EmergencyDepartmentTests.EmergencyVisitAsync(frontOffice, gender);
        return (patientId, (await doctor.GetAsync<ErBoard>($"{Er}/board")).Rows.Single(r => r.VisitId == visit.Id).CaseId, visit.Id);
    }

    /// <summary>Medical records merges the casualty record into the patient's own, and a second officer approves.</summary>
    private async Task MergeAsync(Guid duplicateId, Guid keptId) =>
        await MakerChecker.MergeAsync(await server.SignInAsync(Users.MrdOfficer), await server.SignInAsync(Users.MrdVerifier), duplicateId, keptId,
            "Casualty patient identified by the family");

    private static SaveMlcRequest Mlc(MlcCause cause) => new(
        MlcBroughtBy.Relative, "Sister, Anitha", cause, DateTimeOffset.UtcNow.AddHours(-2), "Near the bus stand, Adyar", "Abrasions over both forearms",
        true, false, "Adyar", null, null);

    private static SaveWoundCertificateRequest WoundCertificate() => new(
        DateTimeOffset.UtcNow.AddMinutes(-30), "A black mole 0.5 cm below the right ear", "Assaulted with a wooden stick at the bus stand",
        [
            new(1, InjuryKind.Laceration, "Scalp, right parietal region", "4 x 1 x 0.5 cm", "Margins irregular and bruised, bleeding",
                InjuryWeapon.Blunt, "Fresh, within 6 hours", InjuryNature.Simple, null, null),
        ],
        "X-ray of the skull done", null);
}
