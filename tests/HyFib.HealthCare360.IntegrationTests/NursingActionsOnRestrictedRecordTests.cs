using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Inpatient;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.EarlyWarning;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Answering an early-warning escalation of a restricted (VIP) patient opens their chart, as listing the stay's escalations
/// does (EHR-07): the answer carries the escalation's summary, which names the vital signs, and the ward's list withholds it
/// for such a patient. It is refused to a user who may not open the chart, and nothing of the patient's changes; a
/// break-the-glass grant, or the restricted-read permission, lets them through.
/// </summary>
public sealed class NursingActionsOnRestrictedRecordTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Answering_an_escalation_is_refused_to_a_user_who_may_not_open_the_chart_until_the_glass_is_broken_and_allowed_to_one_who_may()
    {
        // Refused, with nothing of the patient's changed; let through once the user breaks the glass.
        var escalation = await RestrictedEscalationAsync();
        var user = await RestrictedRecordActors.WhoMayNotOpenAsync(server, "nursing respond", InpatientPermissions.NursingChart);
        var before = await RestrictedRecordActors.FootprintAsync(server, escalation.PatientId);

        await RestrictedRecordActors.ShouldBeRefusedAsync(user, HttpMethod.Post, Path(escalation), Body(escalation));
        (await RestrictedRecordActors.FootprintAsync(server, escalation.PatientId)).ShouldBe(before, "a refused answer changes nothing of the patient's");

        await RestrictedRecordActors.BreakGlassAsync(user, escalation.PatientId);
        await user.PostAsync(Path(escalation), Body(escalation));
        await ShouldBeAnsweredAsync(escalation);

        // One who may open restricted records (patients.restricted.read) is let through at once.
        var another = await RestrictedEscalationAsync();
        var mayOpen = await RestrictedRecordActors.WhoMayOpenAsync(server, "nursing respond", InpatientPermissions.NursingChart);
        await mayOpen.PostAsync(Path(another), Body(another));
        await ShouldBeAnsweredAsync(another);
    }

    private static string Path(Escalation escalation) => $"/api/v1/nursing/escalations/{escalation.Id}/respond";

    private static RespondToEscalationRequest Body(Escalation escalation) =>
        new(EscalationOutcome.TreatmentChanged, "Reviewed at the bedside; fluids started", escalation.Version);

    private async Task ShouldBeAnsweredAsync(Escalation escalation)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        (await db.Set<EarlyWarningEscalation>().AsNoTracking().SingleAsync(e => e.Id == escalation.Id, Ct)).Status.ShouldBe(EscalationStatus.Responded);
    }

    /// <summary>
    /// A new patient admitted to a bed, whose observations a nurse took and raised an escalation (an urgent NEWS2), then made
    /// restricted (VIP). The nurse took them, so someone else answers.
    /// </summary>
    private async Task<Escalation> RestrictedEscalationAsync()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var (patient, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        await WardCareTests.RecordAsync(nurse, patient.Id, rr: 22, spo2: 95, oxygen: true, sbp: 118, pulse: 88, Consciousness.Alert, 37.4m);
        var raised = (await nurse.GetAsync<List<EscalationDto>>($"/api/v1/nursing/admissions/{stay.Id}/escalations")).ShouldHaveSingleItem();
        await RestrictedRecords.MakeVipAsync(server, patient.Id);
        return new Escalation(raised.Id, patient.Id, raised.Version);
    }

    private sealed record Escalation(Guid Id, Guid PatientId, uint Version);
}
