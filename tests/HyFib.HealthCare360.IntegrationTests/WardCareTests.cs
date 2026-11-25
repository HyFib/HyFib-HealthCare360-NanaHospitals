using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Emergency;
using HyFib.HealthCare360.Modules.Clinical.Features.Flags;
using HyFib.HealthCare360.Modules.Clinical.Features.VitalRegistration;
using HyFib.HealthCare360.Modules.Clinical.Features.Vitals;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Inpatient.Features.Beds;
using HyFib.HealthCare360.Modules.Inpatient.Features.CarePlan;
using HyFib.HealthCare360.Modules.Inpatient.Features.DowntimePrint;
using HyFib.HealthCare360.Modules.Inpatient.Features.EarlyWarning;
using HyFib.HealthCare360.Modules.Inpatient.Features.Mar;
using HyFib.HealthCare360.Modules.Inpatient.Features.Masters;
using HyFib.HealthCare360.Modules.Inpatient.Features.Nursing;
using HyFib.HealthCare360.Modules.Inpatient.Features.Rounds;
using HyFib.HealthCare360.Modules.Inpatient.Features.Transfers;
using HyFib.HealthCare360.Modules.Inpatient.Services;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using EarlyWarningSettings = HyFib.HealthCare360.Modules.Clinical.Services.EarlyWarningSettings;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The ward's safety work around a stay: early-warning escalation to the ward's doctor and nurses in charge (NEWS2 for
/// adults, PEWS for a child where the hospital has switched it on, MEWS in pregnancy and for six weeks after a delivery),
/// transfers between wards as a request the receiving ward accepts, the sheet the wards print before a downtime, and the
/// basic nursing care plan shown at handover. A test that needs PEWS switches it on for the staff's facility and puts the
/// setting back (off by default: the chart awaits the paediatricians' sign-off).
/// </summary>
public sealed class WardCareTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---------------------------------------------------------------------- NEWS2

    [Fact]
    public async Task Vital_signs_scoring_news2_five_or_more_escalate_and_a_second_clinician_records_the_response()
    {
        var (frontOffice, doctor, nurse) = await StaffAsync();
        var admission = await AdmitAsync(frontOffice, doctor, "GWF");

        // Normal observations: NEWS2 0, nothing raised.
        var calm = await RecordAsync(nurse, admission.PatientId, rr: 16, spo2: 97, oxygen: false, sbp: 122, pulse: 78, Consciousness.Alert, 37.0m);
        calm.News2.ShouldNotBeNull().Total.ShouldBe(0);
        calm.News2.Response.ShouldBe(News2Response.Routine);
        calm.News2.IsComplete.ShouldBeTrue();
        (await EscalationsAsync(nurse, admission.Id)).ShouldBeEmpty();

        // Respiration 22 (2), SpO₂ 95 (1), on oxygen (2): 5, an urgent review. An adult not pregnant is scored on NEWS2, as before.
        var urgent = await RecordAsync(nurse, admission.PatientId, rr: 22, spo2: 95, oxygen: true, sbp: 118, pulse: 88, Consciousness.Alert, 37.4m);
        urgent.News2.ShouldNotBeNull().Total.ShouldBe(5);
        urgent.News2.Response.ShouldBe(News2Response.Urgent);
        urgent.ObstetricStage.ShouldBeNull();
        (urgent.EarlyWarning.ShouldNotBeNull().Chart, urgent.EarlyWarning.Total, urgent.EarlyWarning.Summary).ShouldBe((EarlyWarningChart.News2, 5, "NEWS2 5"));
        var first = (await EscalationsAsync(nurse, admission.Id)).ShouldHaveSingleItem();
        (first.Level, first.Status, first.Score, first.VitalSignsId).ShouldBe((EscalationLevel.Urgent, EscalationStatus.Open, 5, urgent.Id));
        (first.Chart, first.Summary).ShouldBe((EarlyWarningChart.News2, "NEWS2 5"));
        (await AuditAsync(admission.PatientId)).ShouldContain(a => a.Action == "inpatient.news2_escalated");

        // The stay's consultant and the nurses in charge (the hospital administrator holds nursing.in_charge) are told,
        // by UHID and bed, never by name.
        var doctorUser = await UserIdAsync(HospitalServer.Users.Doctor);
        var inCharge = await UserIdAsync(HospitalServer.Users.HospitalAdmin);
        var told = await NotificationsAsync($"/inpatient/admissions/{admission.Id}");
        told.ShouldContain(n => n.UserId == doctorUser && n.Title == "NEWS2 urgent review");
        told.ShouldContain(n => n.UserId == inCharge && n.Title == "NEWS2 urgent review");
        told.ShouldAllBe(n => n.Body!.Contains(admission.Uhid) && !n.Body.Contains(admission.PatientName));

        // Another urgent score while the first is open raises nothing more.
        await RecordAsync(nurse, admission.PatientId, rr: 23, spo2: 94, oxygen: true, sbp: 115, pulse: 92, Consciousness.Alert, 37.6m);
        (await EscalationsAsync(nurse, admission.Id)).Count.ShouldBe(1);

        // A single parameter scoring 3 is urgent whatever the total: a systolic of 88 alone.
        var single = News2.Score(new News2Reading(16, 97, SpO2Scale.Scale1, false, 88, 80, Consciousness.Alert, 37m), null, server.Today).ShouldNotBeNull();
        (single.Total, single.Response).ShouldBe((3, News2Response.Urgent));

        // A rise to 7 or more is an emergency, raised although the urgent one is open.
        var worse = await RecordAsync(nurse, admission.PatientId, rr: 26, spo2: 91, oxygen: true, sbp: 95, pulse: 115, Consciousness.Voice, 38.5m);
        worse.News2.ShouldNotBeNull().Total.ShouldBe(16);
        worse.News2.Response.ShouldBe(News2Response.Emergency);
        var open = await EscalationsAsync(nurse, admission.Id);
        open.Select(e => e.Level).Order().ToArray().ShouldBe([EscalationLevel.Urgent, EscalationLevel.Emergency]);
        (await NotificationsAsync($"/inpatient/admissions/{admission.Id}")).ShouldContain(n => n.UserId == inCharge && n.Title == "NEWS2 emergency: respond now");

        // The bed board and the doctor's round show the latest score and the open escalation.
        var bed = await BedAsync(nurse, admission);
        (bed.Occupant!.News2Score, bed.Occupant.News2Response).ShouldBe((16, News2Response.Emergency));
        (bed.Occupant.EarlyWarning.ShouldNotBeNull().Chart, bed.Occupant.EarlyWarning.Name, bed.Occupant.EarlyWarning.Score)
            .ShouldBe((EarlyWarningChart.News2, "NEWS2", 16));
        bed.Alerts.ShouldContain(BedAlert.News2Emergency);
        bed.Alerts.ShouldContain(BedAlert.EscalationOpen);
        var onRound = (await doctor.GetAsync<WardRound>("/api/v1/inpatient/rounds")).Patients.Single(p => p.AdmissionId == admission.Id);
        (onRound.News2Score, onRound.News2Response, onRound.HasOpenEscalation).ShouldBe((16, News2Response.Emergency, true));
        onRound.EarlyWarning.ShouldNotBeNull().Chart.ShouldBe(EarlyWarningChart.News2);

        // Whoever took the observations does not record the response; the doctor does.
        var emergency = open.Single(e => e.Level == EscalationLevel.Emergency);
        var respond = $"/api/v1/nursing/escalations/{emergency.Id}/respond";
        (await RefusalAsync(nurse, respond, new RespondToEscalationRequest(EscalationOutcome.RapidResponseCalled, "Called the RRT", emergency.Version)))
            .ShouldBe("escalation.self");
        var answered = await doctor.PostAsync<EscalationDto>(respond,
            new RespondToEscalationRequest(EscalationOutcome.RapidResponseCalled, "Seen at the bedside; RRT called, fluids and antibiotics started", emergency.Version));
        answered.Status.ShouldBe(EscalationStatus.Responded);
        answered.RespondedByDoctor.ShouldBeTrue();
        answered.MinutesToRespond.ShouldNotBeNull().ShouldBeGreaterThanOrEqualTo(0);
        answered.RespondedByName.ShouldNotBeNullOrWhiteSpace();
        (await RefusalAsync(doctor, respond, new RespondToEscalationRequest(EscalationOutcome.TreatmentChanged, "Again", answered.Version)))
            .ShouldBe("escalation.responded");
        (await AuditAsync(admission.PatientId)).ShouldContain(a => a.Action == "inpatient.news2_responded");

        // The ward's open list keeps the urgent one only.
        var wardOpen = await nurse.GetAsync<List<EscalationDto>>($"/api/v1/nursing/escalations?wardId={admission.WardId}");
        wardOpen.Where(e => e.AdmissionId == admission.Id).Select(e => e.Level).ShouldBe([EscalationLevel.Urgent]);
    }

    [Fact]
    public async Task News2_is_not_scored_for_a_child_nor_escalated_for_a_patient_not_in_a_bed()
    {
        var (frontOffice, _, nurse) = await StaffAsync();
        var outpatient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var reading = await RecordAsync(nurse, outpatient.Id, rr: 30, spo2: 88, oxygen: true, sbp: 85, pulse: 140, Consciousness.Pain, 39.5m);
        reading.News2.ShouldNotBeNull().Response.ShouldBe(News2Response.Emergency, "scored, but there is no stay to escalate on");
        await using var scope = server.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<EarlyWarningEscalation>().IgnoreQueryFilters()
            .AnyAsync(e => e.PatientId == outpatient.Id, Ct)).ShouldBeFalse();

        News2.Score(new News2Reading(30, 88, SpO2Scale.Scale1, true, 85, 140, Consciousness.Pain, 39.5m), server.Today.AddYears(-10), server.Today)
            .ShouldBeNull("NEWS2 is for adults of 16 and over");
    }

    [Fact]
    public async Task Where_pews_is_switched_on_a_childs_vital_signs_at_an_escalation_level_raise_an_escalation_with_the_paediatric_score()
    {
        var (frontOffice, doctor, nurse) = await StaffAsync();
        await using var pews = await PewsAsync(nurse, enabled: true);
        var child = await AdmitAsync(frontOffice, doctor, "GWF", await RegisterGirlAsync(frontOffice, years: 3));

        // A three-year-old: respiration 45 (2), moderate distress (2), SpO₂ 93 (1), on oxygen (2), heart rate 155 (2), alert:
        // PEWS 9 on the 1–4 years chart, high, an urgent review. NEWS2 does not score a child.
        var observations = await RecordAsync(nurse, child.PatientId, rr: 45, spo2: 93, oxygen: true, sbp: 92, pulse: 155, Consciousness.Alert, 38.4m,
            RespiratoryDistress.Moderate);
        observations.News2.ShouldBeNull("a child is not scored on NEWS2");
        observations.RespiratoryDistress.ShouldBe(RespiratoryDistress.Moderate);
        var score = observations.EarlyWarning.ShouldNotBeNull("a child's vital signs are scored on the paediatric chart");
        (score.Chart, score.Name, score.Band, score.Total, score.Level, score.Call, score.IsComplete)
            .ShouldBe((EarlyWarningChart.Pews, "PEWS", "1–4 years", 9, "high", EarlyWarningCall.Urgent, true));

        // The escalation goes the way NEWS2's goes, naming the paediatric score.
        var first = (await EscalationsAsync(nurse, child.Id)).ShouldHaveSingleItem();
        (first.Chart, first.Level, first.Status, first.Score, first.Summary, first.VitalSignsId)
            .ShouldBe((EarlyWarningChart.Pews, EscalationLevel.Urgent, EscalationStatus.Open, 9, "PEWS 9 (high)", observations.Id));
        var doctorUser = await UserIdAsync(HospitalServer.Users.Doctor);
        var inCharge = await UserIdAsync(HospitalServer.Users.HospitalAdmin);
        var told = await NotificationsAsync($"/inpatient/admissions/{child.Id}");
        told.ShouldContain(n => n.UserId == doctorUser && n.Title == "PEWS urgent review");
        told.ShouldContain(n => n.UserId == inCharge && n.Title == "PEWS urgent review");
        told.ShouldAllBe(n => n.Body!.Contains("PEWS 9 (high)") && n.Body.Contains(child.Uhid) && !n.Body.Contains(child.PatientName));
        (await AuditAsync(child.PatientId)).ShouldContain(a => a.Action == "inpatient.pews_escalated");

        // The bed board, the doctor's round and the downtime sheet show the paediatric score by its name, not NEWS2.
        var bed = await BedAsync(nurse, child);
        bed.Occupant!.News2Score.ShouldBeNull();
        var latest = bed.Occupant.EarlyWarning.ShouldNotBeNull();
        (latest.Chart, latest.Name, latest.Score, latest.Level, latest.Summary).ShouldBe((EarlyWarningChart.Pews, "PEWS", 9, "high", "PEWS 9 (high)"));
        bed.Alerts.ShouldContain(BedAlert.PewsUrgent);
        bed.Alerts.ShouldContain(BedAlert.EscalationOpen);
        bed.Alerts.ShouldNotContain(BedAlert.News2Urgent);
        var onRound = (await doctor.GetAsync<WardRound>("/api/v1/inpatient/rounds")).Patients.Single(p => p.AdmissionId == child.Id);
        (onRound.News2Score, onRound.EarlyWarning.ShouldNotBeNull().Summary, onRound.HasOpenEscalation).ShouldBe((null, "PEWS 9 (high)", true));
        var sheet = (await nurse.GetAsync<DowntimeWardPack>($"/api/v1/inpatient/downtime-print?wardId={child.WardId}"))
            .Wards.ShouldHaveSingleItem().Patients.Single(p => p.AdmissionId == child.Id);
        sheet.News2.ShouldBeNull();
        sheet.EarlyWarning.ShouldNotBeNull().Summary.ShouldBe("PEWS 9 (high)");
        sheet.PendingTasks.ShouldContain(t => t.StartsWith("PEWS 9 (high)") && t.Contains("waiting for a response"));

        // Worse: respiration 55 (4), severe distress (4), SpO₂ 89 (4), oxygen (2), heart rate 175 (4), responds to pain (4):
        // 22, the emergency response, raised although the urgent one is open.
        var worse = await RecordAsync(nurse, child.PatientId, rr: 55, spo2: 89, oxygen: true, sbp: 80, pulse: 175, Consciousness.Pain, 39.0m,
            RespiratoryDistress.Severe);
        (worse.EarlyWarning.ShouldNotBeNull().Total, worse.EarlyWarning.Call).ShouldBe((22, EarlyWarningCall.Emergency));
        var open = await EscalationsAsync(nurse, child.Id);
        open.Select(e => e.Level).Order().ToArray().ShouldBe([EscalationLevel.Urgent, EscalationLevel.Emergency]);
        open.ShouldAllBe(e => e.Chart == EarlyWarningChart.Pews);
        (await NotificationsAsync($"/inpatient/admissions/{child.Id}")).ShouldContain(n => n.UserId == inCharge && n.Title == "PEWS emergency: respond now");
        (await BedAsync(nurse, child)).Alerts.ShouldContain(BedAlert.PewsEmergency);

        // A clinician other than whoever took the observations records the response, as for NEWS2.
        var emergency = open.Single(e => e.Level == EscalationLevel.Emergency);
        var answered = await doctor.PostAsync<EscalationDto>($"/api/v1/nursing/escalations/{emergency.Id}/respond",
            new RespondToEscalationRequest(EscalationOutcome.TransferToCriticalCare, "Seen at the bedside; high-flow started, moving to the PICU", emergency.Version));
        (answered.Status, answered.Chart).ShouldBe((EscalationStatus.Responded, EarlyWarningChart.Pews));
        (await AuditAsync(child.PatientId)).ShouldContain(a => a.Action == "inpatient.pews_responded");

        // A fever check afterwards (temperature and pressure, nothing PEWS scores) has no score of its own. The bed board, the
        // round and the downtime sheet keep the PEWS 22, with its time, and say why the check has none: never "no observations".
        var fever = await nurse.PostAsync<VitalsDto>($"/api/v1/emr/patients/{child.PatientId}/vitals", Measured(temperature: 39.4m, sbp: 84, dbp: 50));
        (fever.EarlyWarning, fever.EarlyWarningNote).ShouldBe((null, "None of the PEWS parameters were taken"));
        var why = $"The observations at {IndiaTime(fever.RecordedAt)} have none of the PEWS parameters";
        var afterFever = await BedAsync(nurse, child);
        var kept = afterFever.Occupant!.EarlyWarning.ShouldNotBeNull("the score does not vanish");
        (kept.Score, kept.Call, afterFever.Occupant.EarlyWarningNote).ShouldBe((22, EarlyWarningCall.Emergency, why));
        kept.RecordedAt.ShouldBe(worse.RecordedAt, TimeSpan.FromMilliseconds(1), "shown with the time of the set that scored it");
        afterFever.Alerts.ShouldContain(BedAlert.PewsEmergency);
        var roundAfterFever = (await doctor.GetAsync<WardRound>("/api/v1/inpatient/rounds")).Patients.Single(p => p.AdmissionId == child.Id);
        (roundAfterFever.EarlyWarning.ShouldNotBeNull().Score, roundAfterFever.EarlyWarningNote).ShouldBe((22, why));
        roundAfterFever.VitalsAt.ShouldNotBeNull().ShouldBe(fever.RecordedAt, TimeSpan.FromMilliseconds(1), "the fever check is the latest set of the stay");
        var sheetAfterFever = (await nurse.GetAsync<DowntimeWardPack>($"/api/v1/inpatient/downtime-print?wardId={child.WardId}"))
            .Wards.ShouldHaveSingleItem().Patients.Single(p => p.AdmissionId == child.Id);
        (sheetAfterFever.EarlyWarning.ShouldNotBeNull().Score, sheetAfterFever.EarlyWarningNote).ShouldBe((22, why));
    }

    [Fact]
    public async Task While_pews_is_not_switched_on_a_childs_vital_signs_get_no_score_raise_nothing_and_every_screen_says_why()
    {
        var (frontOffice, doctor, nurse) = await StaffAsync();
        await using var pews = await PewsAsync(nurse, enabled: false);
        var child = await AdmitAsync(frontOffice, doctor, "GWF", await RegisterGirlAsync(frontOffice, years: 3));

        // The observations that score PEWS 22, an emergency, where PEWS is on: nothing scores them while it is off.
        var observations = await RecordAsync(nurse, child.PatientId, rr: 55, spo2: 89, oxygen: true, sbp: 80, pulse: 175, Consciousness.Pain, 39.0m,
            RespiratoryDistress.Severe);
        (observations.EarlyWarning, observations.News2).ShouldBe((null, null));
        observations.EarlyWarningNote.ShouldBe("PEWS is not switched on at this hospital (the chart awaits clinical sign-off)");
        var listed = (await nurse.GetAsync<PagedResult<VitalsDto>>($"/api/v1/emr/patients/{child.PatientId}/vitals")).Items.Single(v => v.Id == observations.Id);
        (listed.EarlyWarning, listed.EarlyWarningNote).ShouldBe((null, EarlyWarning.PewsNotSwitchedOn));

        // Nothing raises a PEWS escalation.
        (await EscalationsAsync(nurse, child.Id)).ShouldBeEmpty();
        (await NotificationsAsync($"/inpatient/admissions/{child.Id}")).ShouldBeEmpty();
        (await AuditAsync(child.PatientId)).ShouldNotContain(a => a.Action == "inpatient.pews_escalated");

        // The bed board, the round and the downtime sheet say why there is no score.
        var bed = await BedAsync(nurse, child);
        (bed.Occupant!.EarlyWarning, bed.Occupant.News2Score, bed.Occupant.EarlyWarningNote).ShouldBe((null, null, EarlyWarning.PewsNotSwitchedOn));
        bed.Alerts.ShouldNotContain(BedAlert.PewsEmergency);
        bed.Alerts.ShouldNotContain(BedAlert.EscalationOpen);
        var onRound = (await doctor.GetAsync<WardRound>("/api/v1/inpatient/rounds")).Patients.Single(p => p.AdmissionId == child.Id);
        (onRound.EarlyWarning, onRound.EarlyWarningNote, onRound.HasOpenEscalation).ShouldBe((null, EarlyWarning.PewsNotSwitchedOn, false));
        onRound.VitalsAt.ShouldNotBeNull("the observations are there; only their score is not");
        var sheet = (await nurse.GetAsync<DowntimeWardPack>($"/api/v1/inpatient/downtime-print?wardId={child.WardId}"))
            .Wards.ShouldHaveSingleItem().Patients.Single(p => p.AdmissionId == child.Id);
        (sheet.EarlyWarning, sheet.EarlyWarningNote).ShouldBe((null, EarlyWarning.PewsNotSwitchedOn));
    }

    [Fact]
    public async Task A_pregnant_or_recently_delivered_womans_vital_signs_are_scored_on_mews_and_escalate_with_it()
    {
        var (frontOffice, doctor, nurse) = await StaffAsync();
        var mother = await AdmitAsync(frontOffice, doctor, "GWF");

        // The nurse puts the pregnancy flag on her, with the expected delivery date.
        var flag = await nurse.PostAsync<PatientAlertDto>($"/api/v1/emr/patients/{mother.PatientId}/alerts",
            new RaiseAlertRequest(PatientAlertType.Pregnancy, null, "34 weeks", null, server.Today.AddDays(42)));
        (flag.Title, flag.DeliveredOn).ShouldBe(("Pregnant", null));

        // Respiration 18, SpO₂ 97, 37.0 °C, pulse 105 (normal in pregnancy), BP 150/110 (2 + 2): MEWS 4, low-medium, which
        // asks for the doctor. On NEWS2 the same set is 1, routine: the raised pressure of pregnancy would go unescalated.
        var observations = await RecordAsync(nurse, mother.PatientId, rr: 18, spo2: 97, oxygen: false, sbp: 150, pulse: 105, Consciousness.Alert, 37.0m);
        News2.Score(new News2Reading(18, 97, SpO2Scale.Scale1, false, 150, 105, Consciousness.Alert, 37.0m), null, server.Today).ShouldNotBeNull()
            .Response.ShouldBe(News2Response.Routine);
        observations.News2.ShouldBeNull("she is scored on the maternity chart, never on NEWS2");
        observations.ObstetricStage.ShouldBe(ObstetricStage.Pregnant);
        var score = observations.EarlyWarning.ShouldNotBeNull();
        (score.Chart, score.Name, score.Band, score.Total, score.Level, score.Call, score.Summary)
            .ShouldBe((EarlyWarningChart.Mews, "MEWS", "pregnant", 4, "low-medium", EarlyWarningCall.Urgent, "MEWS 4 (low-medium)"));

        var escalation = (await EscalationsAsync(nurse, mother.Id)).ShouldHaveSingleItem();
        (escalation.Chart, escalation.Level, escalation.Score, escalation.Summary).ShouldBe((EarlyWarningChart.Mews, EscalationLevel.Urgent, 4, "MEWS 4 (low-medium)"));
        var inCharge = await UserIdAsync(HospitalServer.Users.HospitalAdmin);
        (await NotificationsAsync($"/inpatient/admissions/{mother.Id}")).ShouldContain(n => n.UserId == inCharge && n.Title == "MEWS urgent review");
        (await AuditAsync(mother.PatientId)).ShouldContain(a => a.Action == "inpatient.mews_escalated");
        var bed = await BedAsync(nurse, mother);
        (bed.Occupant!.News2Score, bed.Occupant.EarlyWarning.ShouldNotBeNull().Name).ShouldBe((null, "MEWS"));
        bed.Alerts.ShouldContain(BedAlert.MewsUrgent);

        // A woman who delivered at a health centre three days ago: the nurse records the day on her pregnancy flag, and she is
        // scored on the postnatal bands for six weeks (a pulse of 110 scores 2 after a delivery, 0 in pregnancy).
        var delivered = await AdmitAsync(frontOffice, doctor, "GWF");
        var postnatalFlag = await nurse.PostAsync<PatientAlertDto>($"/api/v1/emr/patients/{delivered.PatientId}/alerts",
            new RaiseAlertRequest(PatientAlertType.Pregnancy, null, "Delivered at the primary health centre", null, null, server.Today.AddDays(-3)));
        (postnatalFlag.DeliveredOn, postnatalFlag.ExpiresOn).ShouldBe((server.Today.AddDays(-3), server.Today.AddDays(39)));
        postnatalFlag.Title.ShouldStartWith("Postnatal: delivered");
        var postnatal = await RecordAsync(nurse, delivered.PatientId, rr: 18, spo2: 97, oxygen: false, sbp: 118, pulse: 110, Consciousness.Alert, 37.0m);
        postnatal.ObstetricStage.ShouldBe(ObstetricStage.Postnatal);
        (postnatal.EarlyWarning.ShouldNotBeNull().Chart, postnatal.EarlyWarning.Band, postnatal.EarlyWarning.Total, postnatal.EarlyWarning.Call)
            .ShouldBe((EarlyWarningChart.Mews, "postnatal", 2, EarlyWarningCall.Urgent));
        (await EscalationsAsync(nurse, delivered.Id)).ShouldHaveSingleItem().Chart.ShouldBe(EarlyWarningChart.Mews);

        // The delivery date belongs to a pregnancy flag, and only within six weeks.
        using (var notPregnancy = await nurse.SendRawAsync(HttpMethod.Post, $"/api/v1/emr/patients/{delivered.PatientId}/alerts",
                   new RaiseAlertRequest(PatientAlertType.FallRisk, null, null, null, null, server.Today)))
        {
            notPregnancy.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        using var tooOld = await nurse.SendRawAsync(HttpMethod.Post, $"/api/v1/emr/patients/{delivered.PatientId}/alerts",
            new RaiseAlertRequest(PatientAlertType.Pregnancy, null, null, null, null, server.Today.AddDays(-43)));
        tooOld.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_mews_score_on_supplemental_oxygen_alone_stays_on_the_bed_board_after_a_weight_taken_since()
    {
        var (frontOffice, doctor, nurse) = await StaffAsync();
        var mother = await AdmitAsync(frontOffice, doctor, "GWF");
        await nurse.PostAsync<PatientAlertDto>($"/api/v1/emr/patients/{mother.PatientId}/alerts",
            new RaiseAlertRequest(PatientAlertType.Pregnancy, null, "34 weeks", null, server.Today.AddDays(42)));

        // The nurse puts her on oxygen and records it with her pain score: MEWS escalates on the oxygen, with nothing else to score.
        var onOxygen = await nurse.PostAsync<VitalsDto>($"/api/v1/emr/patients/{mother.PatientId}/vitals",
            Measured() with { OnSupplementalOxygen = true, PainScore = 4 });
        var score = onOxygen.EarlyWarning.ShouldNotBeNull();
        (score.Chart, score.Call).ShouldBe((EarlyWarningChart.Mews, EarlyWarningCall.Urgent));

        // A weight taken afterwards has nothing MEWS scores: the bed board still shows the score on oxygen.
        await nurse.PostAsync<VitalsDto>($"/api/v1/emr/patients/{mother.PatientId}/vitals", Measured(weightKg: 68.0m));
        var shown = (await BedAsync(nurse, mother)).Occupant!.EarlyWarning.ShouldNotBeNull();
        (shown.Name, shown.Call).ShouldBe(("MEWS", EarlyWarningCall.Urgent));
    }

    [Fact]
    public async Task A_mews_escalation_closed_because_its_vital_signs_were_entered_in_error_is_audited_as_mews()
    {
        var (frontOffice, doctor, nurse) = await StaffAsync();
        var mother = await AdmitAsync(frontOffice, doctor, "GWF");
        await nurse.PostAsync<PatientAlertDto>($"/api/v1/emr/patients/{mother.PatientId}/alerts",
            new RaiseAlertRequest(PatientAlertType.Pregnancy, null, "34 weeks", null, server.Today.AddDays(42)));
        var observations = await RecordAsync(nurse, mother.PatientId, rr: 18, spo2: 97, oxygen: false, sbp: 150, pulse: 105, Consciousness.Alert, 37.0m);
        (await EscalationsAsync(nurse, mother.Id)).ShouldHaveSingleItem().Chart.ShouldBe(EarlyWarningChart.Mews);

        // Taken at the wrong bed: the MEWS escalation they raised is closed, and audited under its own chart.
        await nurse.PostAsync<VitalsDto>($"/api/v1/emr/vitals/{observations.Id}/entered-in-error", new EnteredInErrorRequest("Taken at the wrong bed"));
        var audited = await AuditAsync(mother.PatientId);
        audited.ShouldContain(a => a.Action == "inpatient.mews_closed_entered_in_error");
        audited.ShouldNotContain(a => a.Action == "inpatient.news2_closed_entered_in_error");
    }

    [Fact]
    public async Task A_maternity_admission_with_no_pregnancy_flag_is_scored_on_mews_and_escalates_with_it()
    {
        var (frontOffice, doctor, nurse) = await StaffAsync();
        var mother = await AdmitAsync(frontOffice, doctor, "GWF", type: AdmissionType.Maternity);
        (await nurse.GetAsync<List<PatientAlertDto>>($"/api/v1/emr/patients/{mother.PatientId}/alerts")).ShouldBeEmpty("nobody put a pregnancy flag on her");

        // BP 150/110 (2 + 2) and a pulse of 105, normal in pregnancy: MEWS 4, low-medium, the doctor's urgent review. NEWS2
        // would have scored the same set 1.
        var observations = await RecordAsync(nurse, mother.PatientId, rr: 18, spo2: 97, oxygen: false, sbp: 150, pulse: 105, Consciousness.Alert, 37.0m);
        observations.ObstetricStage.ShouldBe(ObstetricStage.Pregnant, "her maternity stay says so");
        (observations.News2, observations.EarlyWarningNote).ShouldBe((null, null));
        var score = observations.EarlyWarning.ShouldNotBeNull();
        (score.Chart, score.Band, score.Total, score.Call, score.Summary).ShouldBe((EarlyWarningChart.Mews, "pregnant", 4, EarlyWarningCall.Urgent, "MEWS 4 (low-medium)"));
        var escalation = (await EscalationsAsync(nurse, mother.Id)).ShouldHaveSingleItem();
        (escalation.Chart, escalation.Level, escalation.Summary).ShouldBe((EarlyWarningChart.Mews, EscalationLevel.Urgent, "MEWS 4 (low-medium)"));
        (await AuditAsync(mother.PatientId)).ShouldContain(a => a.Action == "inpatient.mews_escalated");
        (await BedAsync(nurse, mother)).Alerts.ShouldContain(BedAlert.MewsUrgent);

        // Once her baby's birth is registered during the stay, her next observations are on the postnatal bands.
        await nurse.PostAsync<BirthRecordDto>("/api/v1/mrd/births", Birth(mother.PatientId, DateTimeOffset.UtcNow.AddHours(-1)) with { AdmissionId = mother.Id });
        var postnatal = await RecordAsync(nurse, mother.PatientId, rr: 18, spo2: 97, oxygen: false, sbp: 118, pulse: 110, Consciousness.Alert, 37.0m);
        postnatal.ObstetricStage.ShouldBe(ObstetricStage.Postnatal);
        (postnatal.EarlyWarning.ShouldNotBeNull().Band, postnatal.EarlyWarning.Total).ShouldBe(("postnatal", 2), "a pulse of 110 scores 2 after a delivery");
    }

    [Fact]
    public async Task A_birth_registered_at_another_facility_puts_the_mothers_set_on_postnatal_mews_and_one_entered_in_error_does_not()
    {
        var (frontOffice, _, nurse) = await StaffAsync();
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var annexe = await admin.PostAsync<Created>("/api/v1/masters/facilities", new SaveFacilityRequest(
            Letters(6).ToUpperInvariant(), "Nana Hospitals Annexe " + Letters(4), null, new Address { City = "Theni", PinCode = "625531" },
            null, null, null, null, null, null, null, null, null, null, IsActive: false, null));

        // The annexe registered her baby's birth five days ago (straight into its register, as its own staff would).
        var mother = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var birth = new BirthRecord { FacilityId = annexe.Id, MotherPatientId = mother.Id, SerialNumber = "ANX" + Letters(12).ToUpperInvariant() };
            birth.Record(new BirthDetails(DateTimeOffset.UtcNow.AddDays(-5), BirthOutcome.LiveBirth, BirthSex.Male, 2950, 38, DeliveryMethod.Natural,
                BirthAttendant.Doctor, null, "Raja", 36, 1, "Labour room sister, annexe", null), DateTimeOffset.UtcNow, null).IsSuccess.ShouldBeTrue();
            db.Add(birth);
            await db.SaveChangesAsync(Ct);
        }

        // A pulse of 110 scores 2 on the postnatal bands (1 on NEWS2): MEWS 2, low-medium.
        var postnatal = await RecordAsync(nurse, mother.Id, rr: 18, spo2: 97, oxygen: false, sbp: 118, pulse: 110, Consciousness.Alert, 37.0m);
        postnatal.ObstetricStage.ShouldBe(ObstetricStage.Postnatal, "a delivery at another of the hospital's facilities counts");
        (postnatal.EarlyWarning.ShouldNotBeNull().Chart, postnatal.EarlyWarning.Band, postnatal.EarlyWarning.Total).ShouldBe((EarlyWarningChart.Mews, "postnatal", 2));

        // A birth recorded here against another woman by mistake, and marked entered in error: she stays on NEWS2.
        var notAMother = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var mistaken = await nurse.PostAsync<BirthRecordDto>("/api/v1/mrd/births", Birth(notAMother.Id, DateTimeOffset.UtcNow.AddDays(-3)));
        (await nurse.PostAsync<BirthRecordDto>($"/api/v1/mrd/births/{mistaken.Id}/entered-in-error",
            new VitalEntryErrorRequest("Recorded against the wrong mother", mistaken.Version))).Status.ShouldBe(VitalReportStatus.EnteredInError);
        var notPostnatal = await RecordAsync(nurse, notAMother.Id, rr: 18, spo2: 97, oxygen: false, sbp: 118, pulse: 110, Consciousness.Alert, 37.0m);
        notPostnatal.ObstetricStage.ShouldBeNull();
        (notPostnatal.EarlyWarning.ShouldNotBeNull().Chart, notPostnatal.EarlyWarning.Total, notPostnatal.News2.ShouldNotBeNull().Total)
            .ShouldBe((EarlyWarningChart.News2, 1, 1));
    }

    [Fact]
    public async Task A_childs_set_keeps_the_score_pews_gave_it_when_it_was_taken_whatever_the_switch_says_later()
    {
        var (frontOffice, _, nurse) = await StaffAsync();
        var child = await RegisterGirlAsync(frontOffice, years: 3);
        VitalsDto scored, unscored;

        // Taken while PEWS is on: scored on PEWS. Taken while it is off: no score, and nothing escalated.
        await using (await PewsAsync(nurse, enabled: true))
        {
            scored = await RecordAsync(nurse, child.Id, rr: 55, spo2: 89, oxygen: true, sbp: 80, pulse: 175, Consciousness.Pain, 39.0m, RespiratoryDistress.Severe);
            scored.EarlyWarning.ShouldNotBeNull().Chart.ShouldBe(EarlyWarningChart.Pews);
        }

        await using (await PewsAsync(nurse, enabled: false))
        {
            unscored = await RecordAsync(nurse, child.Id, rr: 55, spo2: 89, oxygen: true, sbp: 80, pulse: 175, Consciousness.Pain, 39.0m, RespiratoryDistress.Severe);
            unscored.EarlyWarning.ShouldBeNull();

            // Read while PEWS is off, the set taken while it was on keeps its score.
            (await ListedAsync(nurse, child.Id, scored.Id)).EarlyWarning.ShouldNotBeNull("it was scored, and may have raised an escalation, when it was taken")
                .Chart.ShouldBe(EarlyWarningChart.Pews);
        }

        // Read once PEWS is on, the set taken while it was off is not given a score it never had.
        await using (await PewsAsync(nurse, enabled: true))
        {
            var listed = await ListedAsync(nurse, child.Id, unscored.Id);
            (listed.EarlyWarning, listed.EarlyWarningNote).ShouldBe((null, "PEWS is not switched on at this hospital (the chart awaits clinical sign-off)"),
                "it was taken while PEWS was off, and raised nothing");
            (await ListedAsync(nurse, child.Id, scored.Id)).EarlyWarning.ShouldNotBeNull();
        }
    }

    [Fact]
    public async Task A_childs_er_triage_vitals_keep_the_pews_switch_as_it_was_at_triage()
    {
        var (frontOffice, _, nurse) = await StaffAsync();
        VitalsDto triageSet;
        await using (await PewsAsync(nurse, enabled: true))
        {
            // A three-year-old triaged in the ER while PEWS is on: the triage vitals go to her chart scored on PEWS.
            var (childId, visit) = await EmergencyDepartmentTests.EmergencyVisitAsync(frontOffice, Gender.Female, server.Today.AddYears(-3));
            var row = (await nurse.GetAsync<ErBoard>("/api/v1/emergency/board")).Rows.Single(r => r.VisitId == visit.Id);
            await nurse.PostAsync<EmergencyCaseDetail>($"/api/v1/emergency/cases/{row.CaseId}/triage", EmergencyDepartmentTests.Triage(row.Version));
            triageSet = (await nurse.GetAsync<PagedResult<VitalsDto>>($"/api/v1/emr/patients/{childId}/vitals")).Items.ShouldHaveSingleItem();
            triageSet.EarlyWarning.ShouldNotBeNull("PEWS was on at triage").Chart.ShouldBe(EarlyWarningChart.Pews);
        }
    }

    private static async Task<VitalsDto> ListedAsync(ApiClient api, Guid patientId, Guid vitalsId) =>
        (await api.GetAsync<PagedResult<VitalsDto>>($"/api/v1/emr/patients/{patientId}/vitals")).Items.Single(v => v.Id == vitalsId);

    [Fact]
    public async Task Observations_entered_late_are_scored_on_the_pregnancy_flags_on_her_when_they_were_taken()
    {
        var (frontOffice, _, nurse) = await StaffAsync();
        var taken = await BirthsAndDeathsTests.RegisterAsync(frontOffice, Gender.Female, new DateOnly(1994, 3, 1));
        var raised = await BirthsAndDeathsTests.RegisterAsync(frontOffice, Gender.Female, new DateOnly(1995, 6, 1));
        var now = DateTimeOffset.UtcNow;
        Task<VitalsDto> LateAsync(Guid patientId, DateTimeOffset at) =>
            nurse.PostAsync<VitalsDto>($"/api/v1/emr/patients/{patientId}/vitals", new RecordVitalsRequest(
                EncounterId: null, RecordedAt: at, Temperature: 37.0m, TemperatureUnit: TemperatureUnit.Celsius, Pulse: 105, RespiratoryRate: 18,
                SystolicBp: 118, DiastolicBp: 78, SpO2: 97, OnSupplementalOxygen: false, HeightCm: null, WeightKg: null, PainScore: null,
                BloodGlucose: null, GlucoseTiming: GlucoseTiming.Random, Gcs: null, Notes: null, Consciousness: Consciousness.Alert, SpO2Scale: SpO2Scale.Scale1));

        // A pregnancy flag put on ten days ago and taken off this morning; another put on only today.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var off = new PatientAlert
            {
                PatientId = taken.Id,
                Type = PatientAlertType.Pregnancy,
                Title = "Pregnant",
                Severity = AlertSeverity.Warning,
                EffectiveFrom = now.AddDays(-10),
                ExpiresOn = server.Today.AddDays(90),
            };
            off.Deactivate("Miscarriage confirmed on the scan", null, now.AddHours(-1)).IsSuccess.ShouldBeTrue();
            db.Add(off);
            db.Add(new PatientAlert
            {
                PatientId = raised.Id,
                Type = PatientAlertType.Pregnancy,
                Title = "Pregnant",
                Severity = AlertSeverity.Warning,
                EffectiveFrom = now,
                ExpiresOn = server.Today.AddDays(150),
            });
            await db.SaveChangesAsync(Ct);
        }

        // Taken two days ago, entered now: the flag was on her then, so the maternity chart; a set taken now is on NEWS2.
        var whileOn = await LateAsync(taken.Id, now.AddDays(-2));
        (whileOn.ObstetricStage, whileOn.EarlyWarning.ShouldNotBeNull().Chart).ShouldBe((ObstetricStage.Pregnant, EarlyWarningChart.Mews));
        var afterOff = await LateAsync(taken.Id, now.AddMinutes(-5));
        (afterOff.ObstetricStage, afterOff.EarlyWarning.ShouldNotBeNull().Chart).ShouldBe(((ObstetricStage?)null, EarlyWarningChart.News2));

        // A flag put on today moves nothing entered for three days ago, and does move a set taken now.
        var beforeFlag = await LateAsync(raised.Id, now.AddDays(-3));
        (beforeFlag.ObstetricStage, beforeFlag.EarlyWarning.ShouldNotBeNull().Chart).ShouldBe(((ObstetricStage?)null, EarlyWarningChart.News2));
        var withFlag = await RecordAsync(nurse, raised.Id, rr: 18, spo2: 97, oxygen: false, sbp: 118, pulse: 105, Consciousness.Alert, 37.0m);
        (withFlag.ObstetricStage, withFlag.EarlyWarning.ShouldNotBeNull().Chart).ShouldBe((ObstetricStage.Pregnant, EarlyWarningChart.Mews));
    }

    [Fact]
    public async Task Observations_entered_late_are_read_against_the_ward_she_was_in_when_they_were_taken()
    {
        var (frontOffice, doctor, nurse) = await StaffAsync();
        var woman = await BirthsAndDeathsTests.RegisterAsync(frontOffice, Gender.Female, new DateOnly(1996, 4, 1));
        var stay = await AdmitAsync(frontOffice, doctor, "GWF", woman);
        var now = DateTimeOffset.UtcNow;

        // Stand for a stay that began four days ago in a maternity ward and moved to the general ward two days ago: the stay's
        // bed history says so, while the admission names only the ward she is in now.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var inForce = await db.Set<BedAssignment>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).SingleAsync(b => b.AdmissionId == stay.Id, Ct);
            var maternity = new Ward
            {
                FacilityId = inForce.FacilityId,
                Code = "MT" + Letters(6),
                Name = "Labour ward (test)",
                Type = WardType.Maternity,
                IsActive = false,
            };
            db.Add(maternity);
            db.Add(new BedAssignment
            {
                FacilityId = inForce.FacilityId,
                AdmissionId = stay.Id,
                BedId = inForce.BedId,
                WardId = maternity.Id,
                Reason = BedAssignmentReason.Admission,
                FromAt = now.AddDays(-4),
                ToAt = now.AddDays(-2),
            });
            inForce.FromAt = now.AddDays(-2);
            inForce.Reason = BedAssignmentReason.Transfer;
            await db.SaveChangesAsync(Ct);
            (await db.Set<Admission>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Where(a => a.Id == stay.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.AdmittedAt, now.AddDays(-4)), Ct)).ShouldBe(1);
        }

        // Taken three days ago, in the maternity ward, entered now: the maternity chart. Taken now, in the general ward: NEWS2.
        var then = await nurse.PostAsync<VitalsDto>($"/api/v1/emr/patients/{woman.Id}/vitals", new RecordVitalsRequest(
            EncounterId: null, RecordedAt: now.AddDays(-3), Temperature: 37.0m, TemperatureUnit: TemperatureUnit.Celsius, Pulse: 105, RespiratoryRate: 18,
            SystolicBp: 118, DiastolicBp: 78, SpO2: 97, OnSupplementalOxygen: false, HeightCm: null, WeightKg: null, PainScore: null,
            BloodGlucose: null, GlucoseTiming: GlucoseTiming.Random, Gcs: null, Notes: null, Consciousness: Consciousness.Alert, SpO2Scale: SpO2Scale.Scale1));
        (then.ObstetricStage, then.EarlyWarning.ShouldNotBeNull().Chart).ShouldBe((ObstetricStage.Pregnant, EarlyWarningChart.Mews));
        var current = await RecordAsync(nurse, woman.Id, rr: 18, spo2: 97, oxygen: false, sbp: 118, pulse: 105, Consciousness.Alert, 37.0m);
        (current.ObstetricStage, current.EarlyWarning.ShouldNotBeNull().Chart).ShouldBe(((ObstetricStage?)null, EarlyWarningChart.News2));
    }

    [Fact]
    public async Task A_maternity_bed_left_at_midnight_does_not_put_that_days_observations_on_mews()
    {
        var (frontOffice, doctor, nurse) = await StaffAsync();
        var woman = await BirthsAndDeathsTests.RegisterAsync(frontOffice, Gender.Female, new DateOnly(1996, 4, 1));
        var stay = await AdmitAsync(frontOffice, doctor, "GWF", woman);

        // Stand for a stay that began in a maternity ward and moved to the general ward at 00:00 India time two days ago: the
        // maternity bed was hers up to the very start of that day, and no part of it.
        var dayOfMove = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, HospitalTimeZone.Zone).DateTime).AddDays(-2);
        var midnight = IndiaClock.StartOfDayUtc(dayOfMove);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var inForce = await db.Set<BedAssignment>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).SingleAsync(b => b.AdmissionId == stay.Id, Ct);
            var maternity = new Ward
            {
                FacilityId = inForce.FacilityId,
                Code = "MT" + Letters(6),
                Name = "Labour ward (test)",
                Type = WardType.Maternity,
                IsActive = false,
            };
            db.Add(maternity);
            db.Add(new BedAssignment
            {
                FacilityId = inForce.FacilityId,
                AdmissionId = stay.Id,
                BedId = inForce.BedId,
                WardId = maternity.Id,
                Reason = BedAssignmentReason.Admission,
                FromAt = midnight.AddDays(-2),
                ToAt = midnight,
            });
            inForce.FromAt = midnight;
            inForce.Reason = BedAssignmentReason.Transfer;
            await db.SaveChangesAsync(Ct);
            (await db.Set<Admission>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Where(a => a.Id == stay.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.AdmittedAt, midnight.AddDays(-2)), Ct)).ShouldBe(1);
        }

        // Taken at noon that day, in the general ward all day, entered now: NEWS2. Taken the day before, in the maternity ward: MEWS.
        (await LateSetAsync(nurse, woman.Id, midnight.AddHours(12))).ObstetricStage.ShouldBeNull("she spent no part of that day in the maternity ward");
        (await LateSetAsync(nurse, woman.Id, midnight.AddHours(-12))).ObstetricStage.ShouldBe(ObstetricStage.Pregnant);
    }

    private static Task<VitalsDto> LateSetAsync(ApiClient nurse, Guid patientId, DateTimeOffset takenAt) =>
        nurse.PostAsync<VitalsDto>($"/api/v1/emr/patients/{patientId}/vitals", new RecordVitalsRequest(
            EncounterId: null, RecordedAt: takenAt, Temperature: 37.0m, TemperatureUnit: TemperatureUnit.Celsius, Pulse: 105, RespiratoryRate: 18,
            SystolicBp: 118, DiastolicBp: 78, SpO2: 97, OnSupplementalOxygen: false, HeightCm: null, WeightKg: null, PainScore: null,
            BloodGlucose: null, GlucoseTiming: GlucoseTiming.Random, Gcs: null, Notes: null, Consciousness: Consciousness.Alert, SpO2Scale: SpO2Scale.Scale1));

    [Fact]
    public async Task An_escalation_raised_while_the_stay_is_being_discharged_waits_for_it_and_is_not_raised_on_the_closed_stay()
    {
        var (frontOffice, doctor, nurse) = await StaffAsync();
        var stay = await AdmitAsync(frontOffice, doctor, "GWF");

        // A discharge holds the stay's lock while it decides on the holds, and closes the stay.
        await using var discharge = await HeldTransaction.HoldAsync(server, $"SELECT pg_advisory_xact_lock({EncounterLocks.Key(stay.Id)})");
        await discharge.ExecuteAsync($"UPDATE inpatient.admissions SET status = 'Discharged', discharged_at = now() WHERE id = {stay.Id}");

        // Meanwhile the nurse saves a set that scores an emergency: its escalation waits for the stay's lock.
        var recording = RecordAsync(nurse, stay.PatientId, rr: 26, spo2: 90, oxygen: true, sbp: 88, pulse: 132, Consciousness.Alert, 39.2m);
        await HeldTransaction.WaitUntilWaitedForAsync(server, EncounterLocks.Key(stay.Id), 1, "the escalation should wait for the stay's lock");
        await discharge.CommitAsync();

        // The set is saved and scored, but no escalation is raised on the stay the discharge closed.
        (await recording).EarlyWarning.ShouldNotBeNull().Call.ShouldBe(EarlyWarningCall.Emergency);
        await using var scope = server.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<EarlyWarningEscalation>().IgnoreQueryFilters()
            .AnyAsync(e => e.AdmissionId == stay.Id, Ct)).ShouldBeFalse();
    }

    [Fact]
    public async Task A_pregnancy_flag_is_refused_on_a_mans_record_and_one_already_there_changes_nothing()
    {
        var (frontOffice, _, nurse) = await StaffAsync();
        var man = await BirthsAndDeathsTests.RegisterAsync(frontOffice, Gender.Male, new DateOnly(1984, 3, 1));

        using (var pregnant = await nurse.SendRawAsync(HttpMethod.Post, $"/api/v1/emr/patients/{man.Id}/alerts",
                   new RaiseAlertRequest(PatientAlertType.Pregnancy, null, "Clicked by mistake", null, server.Today.AddDays(60))))
        {
            pregnant.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await pregnant.Content.ReadAsStringAsync(Ct)).ShouldContain("registered as male");
        }

        using (var delivered = await nurse.SendRawAsync(HttpMethod.Post, $"/api/v1/emr/patients/{man.Id}/alerts",
                   new RaiseAlertRequest(PatientAlertType.Pregnancy, null, null, null, null, server.Today.AddDays(-3))))
        {
            delivered.StatusCode.ShouldBe(HttpStatusCode.BadRequest, "nor the day of a delivery");
        }

        (await nurse.GetAsync<List<PatientAlertDto>>($"/api/v1/emr/patients/{man.Id}/alerts")).ShouldBeEmpty();

        // A pregnancy flag put on his record before this rule (straight into the database here) does not move him off NEWS2.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            db.Add(new PatientAlert
            {
                PatientId = man.Id,
                Type = PatientAlertType.Pregnancy,
                Title = "Pregnant",
                Severity = AlertSeverity.Warning,
                EffectiveFrom = DateTimeOffset.UtcNow.AddDays(-10),
                ExpiresOn = server.Today.AddDays(60),
            });
            await db.SaveChangesAsync(Ct);
        }

        var observations = await RecordAsync(nurse, man.Id, rr: 18, spo2: 97, oxygen: false, sbp: 118, pulse: 105, Consciousness.Alert, 37.0m);
        observations.ObstetricStage.ShouldBeNull();
        (observations.EarlyWarning.ShouldNotBeNull().Chart, observations.News2.ShouldNotBeNull().Total).ShouldBe((EarlyWarningChart.News2, 1));
    }

    [Fact]
    public async Task For_a_restricted_patient_the_round_and_the_bed_board_send_the_score_without_its_summary()
    {
        // The hospital administrator may open restricted records, so registers and admits the patient; the doctor and the
        // nurse may not. The second nurse, at the bedside, breaks the glass to chart her observations.
        var (_, doctor, nurse) = await StaffAsync();
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var bedside = await server.SignInAsync(HospitalServer.Users.SecondNurse);
        var vip = await BirthsAndDeathsTests.RegisterAsync(admin, Gender.Female, new DateOnly(1971, 2, 1), vip: true);
        var stay = await AdmitAsync(admin, doctor, "GWF", vip);
        try
        {
            await bedside.PostAsync<BreakGlassGrant>($"/api/v1/patients/{stay.PatientId}/break-glass",
                new BreakGlassRequest("Hypotensive on the ward, her observations need charting"));

            // A systolic of 88 alone scores 3: NEWS2 3, an urgent review, whose summary names the systolic pressure.
            var observations = await RecordAsync(bedside, stay.PatientId, rr: 16, spo2: 97, oxygen: false, sbp: 88, pulse: 80, Consciousness.Alert, 37.0m);
            observations.EarlyWarning.ShouldNotBeNull().Summary.ShouldBe(observations.News2.ShouldNotBeNull().Summary);
            observations.News2.Summary.ShouldContain("scored 3");

            var onRound = (await doctor.GetAsync<WardRound>("/api/v1/inpatient/rounds")).Patients.Single(p => p.AdmissionId == stay.Id);
            onRound.IsRestricted.ShouldBeTrue();
            var roundScore = onRound.EarlyWarning.ShouldNotBeNull();
            (roundScore.Chart, roundScore.Name, roundScore.Score, roundScore.Level, roundScore.Call, roundScore.Summary)
                .ShouldBe((EarlyWarningChart.News2, "NEWS2", 3, "low-medium", EarlyWarningCall.Urgent, null));
            onRound.VitalsFlags.ShouldBeEmpty();

            var bed = await BoardBedAsync(nurse, stay);
            bed.Occupant!.PatientName.ShouldBe("Restricted patient");
            var boardScore = bed.Occupant.EarlyWarning.ShouldNotBeNull();
            (boardScore.Chart, boardScore.Name, boardScore.Score, boardScore.Level, boardScore.Call, boardScore.Summary)
                .ShouldBe((EarlyWarningChart.News2, "NEWS2", 3, "low-medium", EarlyWarningCall.Urgent, null));
            bed.Alerts.ShouldContain(BedAlert.News2Urgent);

            // Whoever may open restricted records sees the summary.
            (await BoardBedAsync(admin, stay)).Occupant!.EarlyWarning.ShouldNotBeNull().Summary.ShouldBe(observations.News2.Summary);

            // A weight taken afterwards has nothing NEWS2 scores: the NEWS2 3 stays, and the note on what the latest
            // observations held goes only to whoever may open the record.
            var weighed = await bedside.PostAsync<VitalsDto>($"/api/v1/emr/patients/{stay.PatientId}/vitals", Measured(weightKg: 61.5m));
            weighed.EarlyWarningNote.ShouldBe("None of the NEWS2 parameters were taken");
            var withheldRound = (await doctor.GetAsync<WardRound>("/api/v1/inpatient/rounds")).Patients.Single(p => p.AdmissionId == stay.Id);
            (withheldRound.EarlyWarning.ShouldNotBeNull().Score, withheldRound.EarlyWarning.Summary, withheldRound.EarlyWarningNote).ShouldBe((3, null, null));
            var withheldBed = await BoardBedAsync(nurse, stay);
            (withheldBed.Occupant!.EarlyWarning.ShouldNotBeNull().Score, withheldBed.Occupant.EarlyWarningNote).ShouldBe((3, null));
            var openBed = await BoardBedAsync(admin, stay);
            (openBed.Occupant!.EarlyWarning.ShouldNotBeNull().Score, openBed.Occupant.EarlyWarningNote)
                .ShouldBe((3, $"The observations at {IndiaTime(weighed.RecordedAt)} have none of the NEWS2 parameters"));
        }
        finally
        {
            await admin.PostAsync($"/api/v1/inpatient/admissions/{stay.Id}/cancel", new CancelAdmissionRequest("Admitted for a test of the early warning score"));
        }
    }

    [Fact]
    public async Task An_escalation_nobody_answers_is_reminded_once_after_its_time_and_one_answered_is_not()
    {
        var (frontOffice, doctor, nurse) = await StaffAsync();
        var unanswered = await AdmitAsync(frontOffice, doctor, "GWF");
        var answered = await AdmitAsync(frontOffice, doctor, "GWF");
        await RecordAsync(nurse, unanswered.PatientId, rr: 22, spo2: 95, oxygen: true, sbp: 118, pulse: 88, Consciousness.Alert, 37.4m);
        await RecordAsync(nurse, answered.PatientId, rr: 22, spo2: 95, oxygen: true, sbp: 118, pulse: 88, Consciousness.Alert, 37.4m);
        var waiting = (await EscalationsAsync(nurse, unanswered.Id)).ShouldHaveSingleItem();
        var seen = (await EscalationsAsync(nurse, answered.Id)).ShouldHaveSingleItem();
        await doctor.PostAsync<EscalationDto>($"/api/v1/nursing/escalations/{seen.Id}/respond",
            new RespondToEscalationRequest(EscalationOutcome.ReviewedContinueObservation, "Reviewed; hourly observations", seen.Version));

        // Not before its 30 minutes are up.
        await RemindAsync();
        (await EscalationsAsync(nurse, unanswered.Id)).Single().ReminderSentAt.ShouldBeNull();

        // Raised 31 minutes ago: the consultant and the nurses in charge are told again, marked as a reminder, once.
        await BackdateRaisedAsync(waiting.Id, TimeSpan.FromMinutes(31));
        await BackdateRaisedAsync(seen.Id, TimeSpan.FromMinutes(31));
        await RemindAsync();
        await RemindAsync();
        (await EscalationsAsync(nurse, unanswered.Id)).Single().ReminderSentAt.ShouldNotBeNull();
        (await EscalationsAsync(nurse, answered.Id)).Single().ReminderSentAt.ShouldBeNull("it was answered before its time");

        var doctorUser = await UserIdAsync(HospitalServer.Users.Doctor);
        var inCharge = await UserIdAsync(HospitalServer.Users.HospitalAdmin);
        var reminders = (await NotificationsAsync($"/inpatient/admissions/{unanswered.Id}")).Where(n => n.Title.StartsWith("Reminder:")).ToList();
        reminders.Count(n => n.UserId == doctorUser).ShouldBe(1, "reminded once");
        reminders.Count(n => n.UserId == inCharge).ShouldBe(1);
        reminders.ShouldAllBe(n => n.Body!.Contains(unanswered.Uhid) && !n.Body.Contains(unanswered.PatientName));
        (await NotificationsAsync($"/inpatient/admissions/{answered.Id}")).ShouldNotContain(n => n.Title.StartsWith("Reminder:"));
        (await AuditAsync(unanswered.PatientId)).Count(a => a.Action == "inpatient.news2_reminder").ShouldBe(1);
    }

    [Fact]
    public async Task A_reminder_names_the_bed_the_patient_is_in_now_and_a_stay_that_has_ended_is_not_reminded_of()
    {
        var (frontOffice, doctor, nurse) = await StaffAsync();
        var moved = await AdmitAsync(frontOffice, doctor, "GWF");
        var ended = await AdmitAsync(frontOffice, doctor, "GWF");
        foreach (var stay in new[] { moved, ended })
        {
            await RecordAsync(nurse, stay.PatientId, rr: 22, spo2: 95, oxygen: true, sbp: 118, pulse: 88, Consciousness.Alert, 37.4m);
            await BackdateRaisedAsync((await EscalationsAsync(nurse, stay.Id)).ShouldHaveSingleItem().Id, TimeSpan.FromMinutes(31));
        }

        // The first patient moved to a bed in another ward since the escalation was raised; the second's stay ended (straight in
        // the database: a discharge overriding the open escalation, recorded with its reason).
        var oldBed = (await BedAsync(nurse, moved)).Label;
        var newBed = await TestBeds.AddAsync(server, "GWM");
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var newWard = await db.Set<Bed>().IgnoreQueryFilters().Where(b => b.Id == newBed.BedId).Select(b => b.WardId).SingleAsync(Ct);
            (await db.Set<Admission>().IgnoreQueryFilters().Where(a => a.Id == moved.Id)
                .ExecuteUpdateAsync(a => a.SetProperty(x => x.WardId, newWard).SetProperty(x => x.BedId, newBed.BedId), Ct)).ShouldBe(1);
            (await db.Set<Admission>().IgnoreQueryFilters().Where(a => a.Id == ended.Id)
                .ExecuteUpdateAsync(a => a.SetProperty(x => x.Status, AdmissionStatus.Discharged), Ct)).ShouldBe(1);
        }

        await RemindAsync();

        // The reminder sends the nurses to the bed the patient is in now, not the one the escalation was raised in.
        var reminder = (await NotificationsAsync($"/inpatient/admissions/{moved.Id}")).First(n => n.Title.StartsWith("Reminder:"));
        reminder.Body.ShouldNotBeNull().ShouldContain($"bed {newBed.Label}:");
        reminder.Body.ShouldNotContain($"bed {oldBed}:");

        // Nobody is sent to a bed the patient has left: the ended stay is not reminded of.
        (await EscalationsAsync(nurse, ended.Id)).Single().ReminderSentAt.ShouldBeNull();
        (await NotificationsAsync($"/inpatient/admissions/{ended.Id}")).ShouldNotContain(n => n.Title.StartsWith("Reminder:"));
    }

    // ---------------------------------------------------------------------- transfers

    [Fact]
    public async Task A_move_to_another_ward_is_requested_with_the_bed_held_and_made_when_the_receiving_ward_accepts()
    {
        var (frontOffice, doctor, nurse) = await StaffAsync();
        var inCharge = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var admission = await AdmitAsync(frontOffice, doctor, "GWF");
        var target = await TestBeds.AddAsync(server, "SPW");

        // Not as a direct transfer.
        using (var direct = await nurse.SendRawAsync(HttpMethod.Post, $"/api/v1/inpatient/admissions/{admission.Id}/transfer",
                   new TransferPatientRequest(target.BedId, "Room change", null, null, null)))
        {
            direct.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await CodeAsync(direct)).ShouldBe("transfer.request_required");
        }

        // The sending ward asks, with the reason and a summary; the bed is held for the patient.
        var asked = await nurse.PostAsync<TransferRequestDto>($"/api/v1/inpatient/admissions/{admission.Id}/transfer-requests",
            new RequestTransferRequest(target.BedId, "Family asked for a semi-private room", "Cellulitis left leg day 2, afebrile, IV ceftriaxone 12-hourly; cannula right hand.", null, null, false));
        (asked.Status, asked.IsUrgent, asked.ToBedId).ShouldBe((TransferRequestStatus.Pending, false, target.BedId));
        asked.HoldUntil.ShouldNotBeNull();
        var held = await frontOffice.GetAsync<BedDto>($"/api/v1/beds/{target.BedId}");
        (held.Status, held.ReservedForPatientId).ShouldBe((BedStatus.Reserved, admission.PatientId));
        (await BedAsync(nurse, admission)).Alerts.ShouldContain(BedAlert.TransferPending);
        var inChargeId = await UserIdAsync(HospitalServer.Users.HospitalAdmin);
        var nurseId = await UserIdAsync(HospitalServer.Users.Nurse);
        (await NotificationsAsync("/inpatient/transfers")).ShouldContain(n => n.UserId == inChargeId && n.Title.StartsWith("Transfer requested to"));

        // One request at a time; never accepted by whoever asked; nor by someone who is neither a nurse in charge nor a doctor.
        using (var again = await nurse.SendRawAsync(HttpMethod.Post, $"/api/v1/inpatient/admissions/{admission.Id}/transfer-requests",
                   new RequestTransferRequest((await TestBeds.AddAsync(server, "SPW")).BedId, "Again", "Again", null, null, false)))
        {
            again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        }

        var accept = $"/api/v1/inpatient/transfer-requests/{asked.Id}/accept";
        (await RefusalAsync(nurse, accept, new AcceptTransferRequest(null, null, asked.Version))).ShouldBe("transfer.self_accept");
        using (var frontDesk = await frontOffice.SendRawAsync(HttpMethod.Post, accept, new AcceptTransferRequest(null, null, asked.Version)))
        {
            frontDesk.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await CodeAsync(frontDesk)).ShouldBe("transfer.not_receiving_ward");
        }

        // The receiving ward's nurse in charge accepts: the patient moves as any transfer moves them.
        var accepted = await inCharge.PostAsync<TransferRequestDto>(accept, new AcceptTransferRequest("Bed ready, received", null, asked.Version));
        (accepted.Status, accepted.DecidedByName).ShouldBe((TransferRequestStatus.Completed, (await inCharge.GetAsync<AuthUser>("/api/v1/auth/me")).DisplayName));
        var stay = await nurse.GetAsync<AdmissionDetail>($"/api/v1/inpatient/admissions/{admission.Id}");
        stay.BedId.ShouldBe(target.BedId);
        var history = await nurse.GetAsync<List<BedAssignmentDto>>($"/api/v1/inpatient/admissions/{admission.Id}/bed-history");
        history.Last().ShouldSatisfyAllConditions(h => h.BedId.ShouldBe(target.BedId), h => h.Reason.ShouldBe(BedAssignmentReason.Transfer));
        (await frontOffice.GetAsync<BedDto>($"/api/v1/beds/{admission.BedId}")).Status.ShouldBe(BedStatus.Cleaning);
        (await NotificationsAsync("/inpatient/transfers")).ShouldContain(n => n.UserId == nurseId && n.Title == "Transfer accepted");
    }

    [Fact]
    public async Task A_declined_or_cancelled_request_releases_the_held_bed()
    {
        var (frontOffice, doctor, nurse) = await StaffAsync();
        var admission = await AdmitAsync(frontOffice, doctor, "GWF");

        var first = await TestBeds.AddAsync(server, "SPW");
        var declined = await RequestAsync(nurse, admission.Id, first.BedId);
        var decision = await doctor.PostAsync<TransferRequestDto>($"/api/v1/inpatient/transfer-requests/{declined.Id}/decline",
            new DecideTransferRequest("No isolation room free today", declined.Version));
        (decision.Status, decision.DecisionNote).ShouldBe((TransferRequestStatus.Declined, "No isolation room free today"));
        (await frontOffice.GetAsync<BedDto>($"/api/v1/beds/{first.BedId}")).Status.ShouldBe(BedStatus.Vacant);
        var nurseId = await UserIdAsync(HospitalServer.Users.Nurse);
        (await NotificationsAsync("/inpatient/transfers")).ShouldContain(n => n.UserId == nurseId && n.Title == "Transfer declined");

        var second = await TestBeds.AddAsync(server, "SPW");
        var cancelled = await RequestAsync(nurse, admission.Id, second.BedId);
        (await nurse.PostAsync<TransferRequestDto>($"/api/v1/inpatient/transfer-requests/{cancelled.Id}/cancel",
            new DecideTransferRequest("Family changed their mind", cancelled.Version))).Status.ShouldBe(TransferRequestStatus.Cancelled);
        (await frontOffice.GetAsync<BedDto>($"/api/v1/beds/{second.BedId}")).Status.ShouldBe(BedStatus.Vacant);
        (await nurse.GetAsync<AdmissionDetail>($"/api/v1/inpatient/admissions/{admission.Id}")).BedId.ShouldBe(admission.BedId, "the patient never moved");
    }

    [Fact]
    public async Task An_urgent_step_up_to_icu_moves_at_once_and_the_acceptance_is_recorded_afterwards_or_flagged_after_the_hour()
    {
        var (frontOffice, doctor, nurse) = await StaffAsync();
        var admission = await AdmitAsync(frontOffice, doctor, "GWF");

        // Urgent only to or from critical care.
        (await RefusalAsync(nurse, $"/api/v1/inpatient/admissions/{admission.Id}/transfer-requests",
                new RequestTransferRequest((await TestBeds.AddAsync(server, "SPW")).BedId, "Quick move", "Stable", null, null, true)))
            .ShouldBe("transfer.urgent_not_critical_care");

        var icu = await TestBeds.AddAsync(server, "ICU");
        var urgent = await nurse.PostAsync<TransferRequestDto>($"/api/v1/inpatient/admissions/{admission.Id}/transfer-requests",
            new RequestTransferRequest(icu.BedId, "NEWS2 9: septic shock", "Hypotensive despite 2 L fluids; noradrenaline needed.", null, null, true));
        (urgent.Status, urgent.IsUrgent).ShouldBe((TransferRequestStatus.MovedAwaitingAcceptance, true));
        urgent.AcceptanceDueAt.ShouldBe(urgent.TransferredAt!.Value.AddHours(1));
        (await nurse.GetAsync<AdmissionDetail>($"/api/v1/inpatient/admissions/{admission.Id}")).BedId.ShouldBe(icu.BedId, "moved at once");

        // The patient has moved: the receiving ward records its acceptance, it does not decline.
        (await RefusalAsync(doctor, $"/api/v1/inpatient/transfer-requests/{urgent.Id}/decline", new DecideTransferRequest("No", urgent.Version)))
            .ShouldBe("transfer.not_pending");

        // Not accepted within the hour: flagged, and the nurses in charge are told once.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var row = await db.Set<TransferRequest>().IgnoreQueryFilters().SingleAsync(t => t.Id == urgent.Id, Ct);
            row.TransferredAt = row.TransferredAt!.Value.AddHours(-2);
            await db.SaveChangesAsync(Ct);
        }

        (await NotifyOverdueAsync()).ShouldBeGreaterThanOrEqualTo(1);
        (await NotifyOverdueAsync()).ShouldBe(0, "told once");
        var listed = (await nurse.GetAsync<List<TransferRequestDto>>($"/api/v1/inpatient/admissions/{admission.Id}/transfer-requests")).Single();
        listed.IsAcceptanceOverdue.ShouldBeTrue();

        var accepted = await doctor.PostAsync<TransferRequestDto>($"/api/v1/inpatient/transfer-requests/{urgent.Id}/accept",
            new AcceptTransferRequest("Received in ICU", null, listed.Version));
        (accepted.Status, accepted.WasAcceptedLate, accepted.IsAcceptanceOverdue).ShouldBe((TransferRequestStatus.Completed, true, false));
        (await AuditAsync(admission.PatientId)).ShouldContain(a => a.Action == "inpatient.transfer_acceptance_overdue");
    }

    // ---------------------------------------------------------------------- downtime print

    [Fact]
    public async Task The_downtime_sheet_lists_each_patient_with_allergies_medicines_due_tasks_and_news2()
    {
        var (frontOffice, doctor, nurse) = await StaffAsync();
        var admission = await AdmitAsync(frontOffice, doctor, "GWF");
        await nurse.PostAsync<JsonElement>($"/api/v1/emr/patients/{admission.PatientId}/allergies",
            new RecordAllergyRequest("Penicillin", AllergyType.Drug, "Urticaria", AllergySeverity.Severe, null, null));
        var order = await doctor.PostAsync<MedicationOrderDto>($"/api/v1/nursing/admissions/{admission.Id}/medication-orders", new AddMedicationOrderRequest(
            DrugItemId: null, DrugName: "Paracetamol 1 g IV", GenericName: "Paracetamol", Strength: "1 g", Dose: "1 g", Route: "IV", Frequency: "Q4H",
            DurationDays: 3, StartAt: null, Instructions: null, IsControlledDrug: false, OrderedByPractitionerId: null));
        await RecordAsync(nurse, admission.PatientId, rr: 22, spo2: 95, oxygen: true, sbp: 118, pulse: 88, Consciousness.Alert, 37.4m);

        var pack = await nurse.GetAsync<DowntimeWardPack>($"/api/v1/inpatient/downtime-print?wardId={admission.WardId}");
        (pack.WindowEndsAt - pack.GeneratedAt).ShouldBe(TimeSpan.FromHours(DowntimePrintService.WindowHours));
        var ward = pack.Wards.ShouldHaveSingleItem();
        ward.Counts.Occupied.ShouldBeGreaterThanOrEqualTo(1);
        var sheet = ward.Patients.Single(p => p.AdmissionId == admission.Id);
        sheet.AllergyStatus.ShouldBe(AllergyRecordingStatus.Recorded);
        sheet.Allergies.ShouldHaveSingleItem().ShouldSatisfyAllConditions(a => a.Allergen.ShouldBe("Penicillin"), a => a.Severity.ShouldBe(AllergySeverity.Severe));
        var paracetamol = sheet.Medications.Single(m => m.OrderId == order.Id);
        paracetamol.DueTimes.ShouldNotBeEmpty();
        paracetamol.DueTimes.ShouldAllBe(t => t <= pack.WindowEndsAt);
        sheet.News2.ShouldNotBeNull().Score.ShouldBe(5);
        sheet.PendingTasks.ShouldContain(t => t.StartsWith("NEWS2 5") && t.Contains("waiting for a response"));

        // The whole hospital's pack has every ward in service, and the print is audited.
        var hospital = await nurse.GetAsync<DowntimeWardPack>("/api/v1/inpatient/downtime-print");
        hospital.Wards.Count.ShouldBeGreaterThan(1);
        hospital.Wards.SelectMany(w => w.Patients).ShouldContain(p => p.AdmissionId == admission.Id);
        var nurseUser = await UserIdAsync(HospitalServer.Users.Nurse);
        await using var scope = server.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .AnyAsync(e => e.Action == "inpatient.downtime_print" && e.UserId == nurseUser, Ct)).ShouldBeTrue();

        // Not for staff outside the ward team.
        using var billing = await (await server.SignInAsync(HospitalServer.Users.Billing)).SendRawAsync(HttpMethod.Get, "/api/v1/inpatient/downtime-print");
        billing.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // ---------------------------------------------------------------------- care plan

    [Fact]
    public async Task A_care_plan_problem_is_evaluated_once_a_shift_and_shown_on_the_handover_sheet()
    {
        var (frontOffice, doctor, nurse) = await StaffAsync();
        var admission = await AdmitAsync(frontOffice, doctor, "GWF");
        var path = $"/api/v1/nursing/admissions/{admission.Id}/care-plan";

        var falls = await nurse.PostAsync<CarePlanProblemDto>(path, new AddCarePlanProblemRequest("FALL_RISK", null, null, null));
        (falls.Title, falls.Status, falls.EvaluatedThisShift).ShouldBe(("Risk of falls", CarePlanStatus.Active, false));
        falls.Interventions.ShouldNotBeEmpty("the list's interventions are the starting point");
        using (var twice = await nurse.SendRawAsync(HttpMethod.Post, path, new AddCarePlanProblemRequest("FALL_RISK", null, null, null)))
        {
            twice.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        }

        using (var unnamed = await nurse.SendRawAsync(HttpMethod.Post, path, new AddCarePlanProblemRequest("OTHER", null, null, null)))
        {
            unnamed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        var other = await nurse.PostAsync<CarePlanProblemDto>(path, new AddCarePlanProblemRequest("OTHER", "Language barrier", "Patient understands the plan",
            [new CarePlanIntervention("Use the interpreter line", "Each shift")]));
        other.ProblemCode.ShouldBe("OTHER");

        var evaluated = await nurse.PostAsync<CarePlanProblemDto>($"/api/v1/nursing/care-plan/{falls.Id}/evaluate",
            new EvaluateCarePlanProblemRequest(CarePlanProgress.Unchanged, "Walks with a frame; rails up"));
        evaluated.EvaluatedThisShift.ShouldBeTrue();
        evaluated.LastEvaluation.ShouldNotBeNull().Progress.ShouldBe(CarePlanProgress.Unchanged);
        using (var again = await nurse.SendRawAsync(HttpMethod.Post, $"/api/v1/nursing/care-plan/{falls.Id}/evaluate",
                   new EvaluateCarePlanProblemRequest(CarePlanProgress.Improving, null)))
        {
            again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await CodeAsync(again)).ShouldBe("care_plan.evaluated");
        }

        // The handover sheet carries the active problems for the receiving shift.
        await nurse.PostAsync<HandoverDto>($"/api/v1/nursing/admissions/{admission.Id}/handovers",
            new AddHandoverRequest("Stable", null, null, null, "Recheck Morse score"));
        var sheet = await nurse.GetAsync<List<WardHandoverItem>>($"/api/v1/nursing/wards/{admission.WardId}/handovers");
        var item = sheet.Single(h => h.Handover.AdmissionId == admission.Id);
        item.CarePlan.ShouldNotBeNull().Select(p => p.Title).Order().ShouldBe(["Language barrier", "Risk of falls"]);

        var resolved = await nurse.PostAsync<CarePlanProblemDto>($"/api/v1/nursing/care-plan/{other.Id}/resolve",
            new ResolveCarePlanProblemRequest("Family interprets", other.Version));
        resolved.Status.ShouldBe(CarePlanStatus.Resolved);
        (await nurse.GetAsync<List<WardHandoverItem>>($"/api/v1/nursing/wards/{admission.WardId}/handovers"))
            .Single(h => h.Handover.AdmissionId == admission.Id).CarePlan!.Select(p => p.Title).ShouldBe(["Risk of falls"]);
    }

    // ---------------------------------------------------------------------- steps

    private async Task<(ApiClient FrontOffice, ApiClient Doctor, ApiClient Nurse)> StaffAsync() => (
        await server.SignInAsync(HospitalServer.Users.FrontOffice),
        await server.SignInAsync(HospitalServer.Users.Doctor),
        await server.SignInAsync(HospitalServer.Users.Nurse));

    /// <summary>
    /// A new patient (an adult woman unless <paramref name="registered"/> names another) admitted under the doctor to a bed
    /// added to the ward for the test, as an emergency admission unless <paramref name="type"/> says otherwise.
    /// </summary>
    internal async Task<Stay> AdmitAsync(
        ApiClient frontOffice, ApiClient doctor, string wardCode, PatientCreated? registered = null, AdmissionType type = AdmissionType.Emergency)
    {
        var patient = registered ?? await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var consultantId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var bed = await TestBeds.AddAsync(server, wardCode);
        var created = await frontOffice.PostAsync<AdmissionCreated>("/api/v1/inpatient/admissions", new AdmitPatientRequest(
            PatientId: patient.Id, BedId: bed.BedId, Type: type, Source: AdmissionSource.Direct, SourceVisitId: null,
            DepartmentId: null, AdmittingPractitionerId: consultantId, ConsultantPractitionerId: consultantId,
            ProvisionalDiagnosis: "Sepsis, source to be found", ReferredBy: null, PayerType: PayerType.Self, PayerId: null, PolicyNumber: null,
            IsMlc: false, MlcNumber: null, ExpectedDischargeDate: null, AttendantName: null, AttendantRelation: null, AttendantPhone: null,
            AdmittedAt: null, Notes: null));
        var detail = await frontOffice.GetAsync<AdmissionDetail>($"/api/v1/inpatient/admissions/{created.Id}");
        return new Stay(created.Id, patient.Id, patient.Uhid, detail.PatientName, detail.WardId!.Value, bed.BedId);
    }

    internal static Task<VitalsDto> RecordAsync(
        ApiClient nurse, Guid patientId, int rr, int spo2, bool oxygen, int sbp, int pulse, Consciousness consciousness, decimal temperature,
        RespiratoryDistress? distress = null) =>
        nurse.PostAsync<VitalsDto>($"/api/v1/emr/patients/{patientId}/vitals", new RecordVitalsRequest(
            EncounterId: null, RecordedAt: null, Temperature: temperature, TemperatureUnit: TemperatureUnit.Celsius, Pulse: pulse, RespiratoryRate: rr,
            SystolicBp: sbp, DiastolicBp: sbp - 40, SpO2: spo2, OnSupplementalOxygen: oxygen, HeightCm: null, WeightKg: null, PainScore: null,
            BloodGlucose: null, GlucoseTiming: GlucoseTiming.Random, Gcs: null, Notes: null, Consciousness: consciousness, SpO2Scale: SpO2Scale.Scale1,
            RespiratoryDistress: distress));

    /// <summary>
    /// A set with only what is given: a child's temperature and pressure check (nothing PEWS scores), or a weight (nothing
    /// any chart scores).
    /// </summary>
    private static RecordVitalsRequest Measured(decimal? temperature = null, int? sbp = null, int? dbp = null, decimal? weightKg = null) => new(
        EncounterId: null, RecordedAt: null, Temperature: temperature, TemperatureUnit: TemperatureUnit.Celsius, Pulse: null, RespiratoryRate: null,
        SystolicBp: sbp, DiastolicBp: dbp, SpO2: null, OnSupplementalOxygen: false, HeightCm: null, WeightKg: weightKg, PainScore: null, BloodGlucose: null,
        GlucoseTiming: GlucoseTiming.Random, Gcs: null, Notes: null);

    /// <summary>The hospital's clock time (India) of an instant, as the screens' notes give it ("11:30").</summary>
    private static string IndiaTime(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, HospitalTimeZone.Zone).ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>A live birth of the mother, recorded at the hospital by the nurse.</summary>
    private static SaveBirthRequest Birth(Guid motherId, DateTimeOffset bornAt) => new(
        motherId, BabyPatientId: null, AdmissionId: null, bornAt, BirthOutcome.LiveBirth, BirthSex.Female, 3050, 39, DeliveryMethod.Natural,
        BirthAttendant.Doctor, ChildName: null, FatherName: "Suresh Kumar", MotherAgeYears: 36, LiveChildren: 1, "Labour room sister", StillBirthCause: null);

    /// <summary>
    /// PEWS switched on (or off) for the facility the staff work in, as an administrator does once the paediatricians have
    /// signed the chart off; disposing removes the facility's value (off by default).
    /// </summary>
    private async Task<IAsyncDisposable> PewsAsync(ApiClient staff, bool enabled)
    {
        var facilityId = (await staff.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("facilityId").GetGuid();
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ISettingsService>().SetAsync(EarlyWarningSettings.PewsEnabled, enabled, facilityId, cancellationToken: Ct);
        }

        return new Restore(async () =>
        {
            await using var scope = server.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ISettingsService>().RemoveAsync(EarlyWarningSettings.PewsEnabled, facilityId, CancellationToken.None);
        });
    }

    private sealed class Restore(Func<Task> restore) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await restore();
    }

    private sealed record Created(Guid Id);

    /// <summary>A girl of <paramref name="years"/> (and a month), registered at the desk with her mother as guardian.</summary>
    private async Task<PatientCreated> RegisterGirlAsync(ApiClient frontOffice, int years) =>
        await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Baby", FirstName: TestPatients.FirstName("Kavya"), MiddleName: null, LastName: "Ward" + Letters(8), Gender: Gender.Female,
            DateOfBirth: server.Today.AddYears(-years).AddDays(-40), AgeYears: null, AgeMonths: null,
            Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: "Lakshmi Ward", GuardianRelation: Modules.Patients.Domain.GuardianRelation.DaughterOf, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
            ConfirmedNotDuplicate: false));

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));

    private static Task<List<EscalationDto>> EscalationsAsync(ApiClient api, Guid admissionId) =>
        api.GetAsync<List<EscalationDto>>($"/api/v1/nursing/admissions/{admissionId}/escalations");

    private static Task<TransferRequestDto> RequestAsync(ApiClient nurse, Guid admissionId, Guid bedId) =>
        nurse.PostAsync<TransferRequestDto>($"/api/v1/inpatient/admissions/{admissionId}/transfer-requests",
            new RequestTransferRequest(bedId, "Needs a quieter room", "Stable, day 1 of IV antibiotics.", null, null, false));

    private static async Task<BedBoardItem> BedAsync(ApiClient api, Stay stay)
    {
        var current = await api.GetAsync<AdmissionDetail>($"/api/v1/inpatient/admissions/{stay.Id}");
        var board = await api.GetAsync<List<BedBoardWard>>($"/api/v1/beds/board?wardId={current.WardId}");
        return board.ShouldHaveSingleItem().Beds.Single(b => b.BedId == current.BedId);
    }

    /// <summary>The stay's bed on the board, found by the ward and bed it was admitted to (for a user who may not open the patient's admission).</summary>
    private static async Task<BedBoardItem> BoardBedAsync(ApiClient api, Stay stay) =>
        (await api.GetAsync<List<BedBoardWard>>($"/api/v1/beds/board?wardId={stay.WardId}")).ShouldHaveSingleItem().Beds.Single(b => b.BedId == stay.BedId);

    /// <summary>Runs what the 5-minute reminder job runs.</summary>
    private async Task RemindAsync()
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<EarlyWarningService>().RemindUnansweredAsync(Ct);
    }

    private async Task BackdateRaisedAsync(Guid escalationId, TimeSpan by)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var row = await db.Set<EarlyWarningEscalation>().IgnoreQueryFilters().SingleAsync(e => e.Id == escalationId, Ct);
        row.RaisedAt -= by;
        await db.SaveChangesAsync(Ct);
    }

    private async Task<int> NotifyOverdueAsync()
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TransferService>().NotifyOverdueAcceptancesAsync(Ct);
    }

    private async Task<Guid> UserIdAsync(string userName)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<User>().IgnoreQueryFilters()
            .Where(u => u.UserName == userName).Select(u => u.Id).SingleAsync(Ct);
    }

    private async Task<List<UserNotification>> NotificationsAsync(string link)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<UserNotification>().AsNoTracking()
            .Where(n => n.Link == link).ToListAsync(Ct);
    }

    private async Task<List<AuditEvent>> AuditAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(e => e.PatientId == patientId).ToListAsync(Ct);
    }

    private static async Task<string?> RefusalAsync(ApiClient api, string path, object body)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync(Ct));
        return await CodeAsync(response);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct)).TryGetProperty("code", out var code) ? code.GetString() : null;

    /// <summary>A stay made for a test: its admission, patient (UHID and name), ward and first bed.</summary>
    internal sealed record Stay(Guid Id, Guid PatientId, string Uhid, string PatientName, Guid WardId, Guid BedId);
}
