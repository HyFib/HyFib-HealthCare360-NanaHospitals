using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Encounters;
using HyFib.HealthCare360.Modules.Clinical.Features.Journey;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Visits;
using HyFib.HealthCare360.Modules.Tasks.Domain;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The records of a visit's out-patient journey and its tasks go with the visit when the duplicate it was made under is
/// merged into the record kept (found by the coverage test PatientMergeCoverageTests when the journey and task tracking
/// were joined with the merge map): why the vital signs were not taken, the consultation that ended without medicines, a
/// step let go by an override, and every task the journey opened. Left on the merged-away UHID, the kept record's journey
/// would lose them, and a task would be worked under a UHID nobody opens.
/// </summary>
public sealed class PatientMergeJourneyRecordsTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_duplicates_journey_records_and_tasks_move_to_the_record_kept()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var nurse = await server.SignInAsync(Users.Nurse);
        var doctor = await server.SignInAsync(Users.Doctor);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        await using var enforced = await OutpatientJourneyGateTests.StepsMandatoryAsync(server, frontOffice);
        var desk = await OutpatientJourneyGateTests.DoctorAsync(frontOffice, doctor);
        var kept = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var duplicate = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);

        // A visit under the duplicate: no vital signs (with why), a consultation with no medicines, and the fee let go.
        var visit = await frontOffice.PostAsync<VisitDetail>("/api/v1/visits", OutpatientJourneyGateTests.WalkIn(duplicate.Id, desk));
        var notTaken = await nurse.PostAsync<VitalsNotTakenDto>($"/api/v1/emr/visits/{visit.Id}/vitals-not-taken",
            new VitalsNotTakenRequest("The patient is in a wheelchair and the weighing scale cannot take it"));
        await doctor.PostAsync<EncounterDetail>("/api/v1/emr/encounters", OutpatientJourneyGateTests.Start(visit));
        var noMedicines = await doctor.PostAsync<NoMedicinesPrescribedDto>($"/api/v1/emr/visits/{visit.Id}/no-medicines",
            new NoMedicinesPrescribedRequest("Reassured; review in a week"));
        await admin.PostAsync<VisitJourneyDto>($"/api/v1/visits/{visit.Id}/journey/overrides",
            new OverrideJourneyStepRequest(OutpatientStep.ConsultationBill, "A member of staff: the consultation is free by policy"));

        await using (var before = server.Services.CreateAsyncScope())
        {
            var db = before.ServiceProvider.GetRequiredService<HospitalDbContext>();
            (await db.Set<WorkItem>().IgnoreQueryFilters().CountAsync(t => t.PatientId == duplicate.Id, Ct))
                .ShouldBeGreaterThan(0, "the journey opened its tasks under the duplicate");
        }

        await MakerChecker.MergeAsync(await server.SignInAsync(Users.MrdOfficer), await server.SignInAsync(Users.MrdVerifier), duplicate.Id, kept.Id,
            "Registered twice at the front desk");

        await using var scope = server.Services.CreateAsyncScope();
        var after = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        (await after.Set<VitalsNotTaken>().IgnoreQueryFilters().SingleAsync(n => n.Id == notTaken.Id, Ct)).PatientId.ShouldBe(kept.Id);
        (await after.Set<NoMedicinesPrescribed>().IgnoreQueryFilters().SingleAsync(n => n.Id == noMedicines.Id, Ct)).PatientId.ShouldBe(kept.Id);
        (await after.Set<VisitJourneyOverride>().IgnoreQueryFilters().SingleAsync(o => o.VisitId == visit.Id, Ct)).PatientId.ShouldBe(kept.Id);
        var reference = visit.Id.ToString("D");
        var tasks = await after.Set<WorkItem>().IgnoreQueryFilters().Where(t => t.SourceReference == reference).ToListAsync(Ct);
        tasks.ShouldNotBeEmpty();
        tasks.ShouldAllBe(t => t.PatientId == kept.Id);
        (await after.Set<WorkItem>().IgnoreQueryFilters().AnyAsync(t => t.PatientId == duplicate.Id, Ct)).ShouldBeFalse();
    }
}
