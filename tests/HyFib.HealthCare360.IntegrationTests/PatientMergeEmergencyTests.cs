using HyFib.HealthCare360.Modules.Clinical.Domain.Emergency;
using HyFib.HealthCare360.Modules.Clinical.Features.Emergency;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A merge moves the duplicate's emergency department and medico-legal records to the record kept, and the duplicate's death
/// with them (review finding platform-integrity-1, 4 December 2026). Before, the case, its MLC register entry and the death
/// stayed on the merged-away UHID: the survivor stayed "alive" for bookings and dispensing, and the medico-legal record lost
/// its intimation.
/// </summary>
public sealed class PatientMergeEmergencyTests(HospitalServer server)
{
    private const string Er = "/api/v1/emergency";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_duplicates_emergency_case_its_mlc_entry_and_its_death_move_to_the_record_kept()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var kept = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);

        // The same person, brought in to the emergency department under a new UHID: seen, recorded as a medico-legal case.
        var (duplicateId, visit) = await EmergencyDepartmentTests.EmergencyVisitAsync(frontOffice);
        var row = (await doctor.GetAsync<ErBoard>($"{Er}/board")).Rows.Single(r => r.VisitId == visit.Id);
        await doctor.PostAsync<EmergencyCaseDetail>($"{Er}/cases/{row.CaseId}/seen", new CaseVersionRequest(row.Version));
        await doctor.PutAsync<EmergencyCaseDetail>($"{Er}/cases/{row.CaseId}/mlc", new SaveMlcRequest(
            MlcBroughtBy.Ambulance, "108 ambulance, EMT Priya", MlcCause.RoadTrafficAccident, DateTimeOffset.UtcNow.AddHours(-1), "OMR, Thoraipakkam",
            "Crush injury of the chest", false, false, "Adyar", "TNMC 45678", null));

        // The patient died under that UHID.
        var diedAt = DateTimeOffset.UtcNow.AddMinutes(-20);
        await ChangeAsync(duplicateId, diedAt);

        await MakerChecker.MergeAsync(await server.SignInAsync(Users.MrdOfficer), await server.SignInAsync(Users.MrdVerifier), duplicateId, kept.Id,
            "Registered twice: emergency registration of a known patient");

        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        (await db.Set<EmergencyCase>().IgnoreQueryFilters().SingleAsync(c => c.Id == row.CaseId, Ct)).PatientId.ShouldBe(kept.Id);
        (await db.Set<MlcRecord>().IgnoreQueryFilters().Where(m => m.PatientId == duplicateId).CountAsync(Ct)).ShouldBe(0);
        (await db.Set<MlcRecord>().IgnoreQueryFilters().Where(m => m.PatientId == kept.Id).CountAsync(Ct)).ShouldBe(1);

        var survivor = await frontOffice.GetAsync<PatientDetail>($"/api/v1/patients/{kept.Id}");
        survivor.IsDeceased.ShouldBeTrue();
        var carried = await db.Set<AuditEvent>().AsNoTracking().SingleAsync(a => a.Action == "patient.death_carried" && a.PatientId == kept.Id, Ct);
        carried.Severity.ShouldBe(AuditSeverity.Warning);
    }

    /// <summary>The patient's death, as recording it marks the record.</summary>
    private async Task ChangeAsync(Guid patientId, DateTimeOffset diedAt)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Patient>().Where(p => p.Id == patientId)
            .ExecuteUpdateAsync(u => u.SetProperty(p => p.IsDeceased, true).SetProperty(p => p.DeceasedAt, diedAt), Ct);
    }
}
