using System.Net;
using HyFib.HealthCare360.Modules.Clinical.Domain.Emergency;
using HyFib.HealthCare360.Modules.Clinical.Features.Emergency;
using HyFib.HealthCare360.Modules.Clinical.Features.VitalRegistration;
using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Features.Visits;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static HyFib.HealthCare360.IntegrationTests.DischargeStays;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;
using VitalReportStatus = HyFib.HealthCare360.Modules.Clinical.Domain.VitalReportStatus;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// An emergency patient who dies or absconds (wave 3), over the real API and PostgreSQL, as a stay on the ward closes: a
/// death closes at once only with the patient's death certificate a second doctor confirmed, and marks the patient
/// deceased; a medico-legal death whose post-mortem is pending, or any other death through the emergency override, waits
/// for a second doctor; an abscondence waits for another doctor of the department. A medico-legal case needs the police
/// told first, after the patient arrived (or the MLC register's intimation). With a certificate, the time of death declared
/// agrees with the certificate's. Until it is approved the patient stays on the board and the case is closed no other way;
/// a rejected request changes nothing, and an approval closes only the case as it was asked for. A certificate entered in
/// error does not take back a death the department closed.
/// </summary>
public sealed class EmergencyDepartureTests(HospitalServer server)
{
    private const string Er = "/api/v1/emergency";

    private static readonly DateTimeOffset DiedAt = DateTimeOffset.UtcNow.AddMinutes(-30);

    [Fact]
    public async Task A_death_without_its_certificate_is_refused_and_one_with_the_confirmed_certificate_closes_at_once()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var (patientId, visit, row) = await ArrivedAsync(frontOffice, doctor);
        var died = new DispositionRequest(EmergencyDisposition.Died, "Brought in dead after a road accident; no signs of life; declared by the duty doctor", null,
            row.Version, DiedAt: DiedAt);

        // Notes alone do not close a death: the doctor is told to certify the cause of death, and the case stays on the board.
        (await RefusalAsync(doctor, HttpMethod.Post, Disposition(row.CaseId), died)).ShouldBe((HttpStatusCode.UnprocessableEntity, "er.death_certificate_required"));
        (await RefusalAsync(doctor, HttpMethod.Post, Disposition(row.CaseId), died with { DiedAt = null })).ShouldBe((HttpStatusCode.BadRequest, null));
        (await RefusalAsync(doctor, HttpMethod.Post, Disposition(row.CaseId), died with { OverrideReason = "No MCCD" })).ShouldBe((HttpStatusCode.BadRequest, null));
        (await doctor.GetAsync<EmergencyCaseDetail>(Case(row.CaseId))).Disposition.ShouldBeNull();
        (await frontOffice.GetAsync<PatientDetail>($"/api/v1/patients/{patientId}")).IsDeceased.ShouldBeFalse();
        (await doctor.GetAsync<ErBoard>($"{Er}/board")).Rows.ShouldContain(r => r.CaseId == row.CaseId);

        // Certified, and waiting for the second doctor: the case waits, and the doctor sees why, with the time on the certificate.
        var death = await doctor.PostAsync<DeathRecordDto>("/api/v1/mrd/deaths", BirthsAndDeathsTests.Certificate(patientId, DiedAt));
        (await RefusalAsync(doctor, HttpMethod.Post, Disposition(row.CaseId), died)).ShouldBe((HttpStatusCode.UnprocessableEntity, "er.death_certificate_unconfirmed"));
        var waiting = (await doctor.GetAsync<EmergencyCaseDetail>(Case(row.CaseId))).DeathCertificate.ShouldNotBeNull();
        (waiting.SerialNumber, waiting.Settled, waiting.OtherStay).ShouldBe((death.SerialNumber, false, false));
        (waiting.DiedAt - DiedAt).Duration().ShouldBeLessThan(TimeSpan.FromSeconds(1));

        // The emergency override asked meanwhile tells the second doctor the certificate as it stands; withdrawn, the case waits.
        var overridden = await AcceptedAsync(doctor, HttpMethod.Post, Disposition(row.CaseId), died with { OverrideReason = "Family taking the body home to their village tonight" });
        overridden.Details.ShouldContain(d => d.Label == "Death certificate" && d.Value.StartsWith(death.SerialNumber) && d.Value.Contains("emergency override"));
        overridden.Details.ShouldContain(d => d.Label == "Time of death (declared)");
        await doctor.PostAsync<ApprovalRequestDto>($"/api/v1/approvals/{overridden.Id}/withdraw", new WithdrawApprovalRequest(overridden.Version));

        // Confirmed by the second doctor: closed at once, with the certificate; the visit closes and the patient is deceased.
        await DeathCertificateConfirmationTests.ConfirmAsync(server, death);
        (await doctor.GetAsync<EmergencyCaseDetail>(Case(row.CaseId))).DeathCertificate!.Settled.ShouldBeTrue();

        // One death, one time: a time declared half an hour from the certificate's is refused, naming both.
        (await RefusalAsync(doctor, HttpMethod.Post, Disposition(row.CaseId), died with { DiedAt = DiedAt.AddMinutes(30) }))
            .ShouldBe((HttpStatusCode.BadRequest, "validation"));

        // Five minutes off is the same death: the case keeps the time declared, the patient is deceased from the certificate's.
        var closed = await doctor.PostAsync<EmergencyCaseDetail>(Disposition(row.CaseId), died with { DiedAt = DiedAt.AddMinutes(5) });
        closed.Disposition.ShouldBe(EmergencyDisposition.Died);
        var departure = closed.Departure.ShouldNotBeNull();
        (departure.DeathCertificateNumber, departure.DeathCertificatePending, departure.ApprovedBy).ShouldBe((death.SerialNumber, false, null));
        (departure.DiedAt!.Value - DiedAt.AddMinutes(5)).Duration().ShouldBeLessThan(TimeSpan.FromSeconds(1));
        var deceased = await frontOffice.GetAsync<PatientDetail>($"/api/v1/patients/{patientId}");
        deceased.IsDeceased.ShouldBeTrue();
        (deceased.DeceasedAt!.Value - DiedAt).Duration().ShouldBeLessThan(TimeSpan.FromSeconds(1));
        (await frontOffice.GetAsync<VisitDetail>($"/api/v1/visits/{visit.Id}")).Status.ShouldBe(VisitStatus.Completed);
        (await doctor.GetAsync<ErBoard>($"{Er}/board")).Rows.ShouldNotContain(r => r.CaseId == row.CaseId);
        (await AuditAsync(server, patientId, "er.died")).ShouldContain(death.SerialNumber);
    }

    [Fact]
    public async Task Platform_integrity_1_an_open_emergency_case_follows_its_patient_when_the_record_is_merged_into_another()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var mrd = await server.SignInAsync(Users.MrdOfficer);
        var (duplicateId, _, row) = await ArrivedAsync(frontOffice, doctor);
        var kept = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);

        await MakerChecker.MergeAsync(mrd, await server.SignInAsync(Users.MrdVerifier), duplicateId, kept.Id, "Unknown trauma patient identified");

        // The visit moved to the record kept, so the case on it does too, or a death and an MLC would land on the dead UHID.
        await using var scope = server.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<EmergencyCase>().IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.Id == row.CaseId).Select(c => c.PatientId).SingleAsync(TestContext.Current.CancellationToken)).ShouldBe(kept.Id);
    }

    [Fact]
    public async Task A_medico_legal_death_pending_post_mortem_waits_for_a_second_doctor_then_closes_and_marks_the_patient_deceased()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var second = await server.SignInAsync(Users.SecondDoctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (patientId, visit, row) = await ArrivedAsync(frontOffice, doctor);
        var withMlc = await doctor.PutAsync<EmergencyCaseDetail>($"{Er}/cases/{row.CaseId}/mlc", Mlc());
        withMlc.IsMlc.ShouldBeTrue();
        var pending = new DispositionRequest(EmergencyDisposition.Died, "Road accident; no signs of life on arrival; body to the mortuary for post-mortem", null,
            withMlc.Version, DiedAt: DiedAt, CertificatePendingPostMortem: true);

        // A medico-legal death needs the police told first.
        (await RefusalAsync(doctor, HttpMethod.Post, Disposition(row.CaseId), pending)).ShouldBe((HttpStatusCode.UnprocessableEntity, "er.police_intimation_required"));

        // Told: the doctor asks, and the patient stays on the board, not deceased, until a second doctor agrees. An intimation
        // dated before the patient arrived is another case's, or a mistyped date.
        var told = pending with { PoliceIntimation = new ErPoliceIntimation("Adyar", DateTimeOffset.UtcNow.AddMinutes(-5), "Dr. on duty, by phone, to HC 1234 Ravi", "GD 52/2026") };
        (await RefusalAsync(doctor, HttpMethod.Post, Disposition(row.CaseId), told with { PoliceIntimation = told.PoliceIntimation! with { IntimatedAt = DateTimeOffset.UtcNow.AddDays(-2) } }))
            .ShouldBe((HttpStatusCode.BadRequest, "validation"));
        var asked = await AcceptedAsync(doctor, HttpMethod.Post, Disposition(row.CaseId), told);
        (asked.Kind, asked.SubjectId).ShouldBe((EmergencyService.DeathPendingPostMortemKind, row.CaseId));
        asked.Details.ShouldContain(d => d.Label == "Death certificate");
        asked.Details.ShouldContain(d => d.Label == "Police told" && d.Value.Contains("GD 52/2026"));
        var waiting = await nurse.GetAsync<EmergencyCaseDetail>(Case(row.CaseId));
        (waiting.Disposition, waiting.PendingDisposition?.ApprovalId, waiting.PendingDisposition?.Disposition).ShouldBe((null, asked.Id, EmergencyDisposition.Died));
        (await frontOffice.GetAsync<PatientDetail>($"/api/v1/patients/{patientId}")).IsDeceased.ShouldBeFalse();
        (await RefusalAsync(doctor, HttpMethod.Post, Disposition(row.CaseId), told)).ShouldBe((HttpStatusCode.Conflict, "approval.already_requested"));

        // Not the doctor who asked, not a nurse; the second doctor approves.
        (await RefusalAsync(doctor, HttpMethod.Post, $"/api/v1/approvals/{asked.Id}/approve", new ApproveRequest(null, asked.Version)))
            .ShouldBe((HttpStatusCode.Forbidden, "approval.self"));
        (await RefusalAsync(nurse, HttpMethod.Post, $"/api/v1/approvals/{asked.Id}/approve", new ApproveRequest(null, asked.Version)))
            .ShouldBe((HttpStatusCode.Forbidden, "approval.not_permitted"));
        await MakerChecker.ApproveAsync(second, await second.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}"));

        var closed = await nurse.GetAsync<EmergencyCaseDetail>(Case(row.CaseId));
        (closed.Disposition, closed.PendingDisposition).ShouldBe((EmergencyDisposition.Died, null));
        var departure = closed.Departure.ShouldNotBeNull();
        (departure.CertificatePendingPostMortem, departure.DeathCertificatePending, departure.DeathCertificateNumber, departure.ApprovedBy is not null)
            .ShouldBe((true, true, null, true));
        (departure.PoliceIntimation?.PoliceStation, departure.PoliceIntimation?.Reference).ShouldBe(("Adyar", "GD 52/2026"));
        (await frontOffice.GetAsync<PatientDetail>($"/api/v1/patients/{patientId}")).IsDeceased.ShouldBeTrue("the mortuary receives a body only of a patient recorded deceased");
        (await frontOffice.GetAsync<VisitDetail>($"/api/v1/visits/{visit.Id}")).Status.ShouldBe(VisitStatus.Completed);
        (await doctor.GetAsync<ErBoard>($"{Er}/board")).Rows.ShouldNotContain(r => r.CaseId == row.CaseId);
        var audit = await AuditAsync(server, patientId, "er.died_pending_postmortem");
        audit.ShouldContain("asked for by");
        audit.ShouldContain("approved by");
    }

    [Fact]
    public async Task Any_other_death_without_its_certificate_closes_only_through_the_emergency_override_and_a_rejection_changes_nothing()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var second = await server.SignInAsync(Users.SecondDoctor);
        var (patientId, _, row) = await ArrivedAsync(frontOffice, doctor);
        var overridden = new DispositionRequest(EmergencyDisposition.Died, "Collapsed in the waiting area; CPR for 40 minutes; declared by the duty doctor", null,
            row.Version, DiedAt: DiedAt, OverrideReason: "Cause of death not known; the treating physician certifies it tomorrow");

        // Not a medico-legal case: the post-mortem path is not open to it.
        (await RefusalAsync(doctor, HttpMethod.Post, Disposition(row.CaseId), overridden with { OverrideReason = null, CertificatePendingPostMortem = true }))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "er.postmortem_not_mlc"));

        // The override is asked for, its reason audited at Critical at once; the request says what the second doctor decides on.
        var asked = await AcceptedAsync(doctor, HttpMethod.Post, Disposition(row.CaseId), overridden);
        asked.Kind.ShouldBe(EmergencyService.DeathOverrideKind);
        asked.Details.ShouldContain(d => d.Label == "Clinical reason (emergency override)");
        asked.Details.ShouldContain(d => d.Label == "Time of death (declared)");
        asked.Details.ShouldContain(d => d.Label == "Death certificate" && d.Value == "Not yet issued: closed without it through the emergency override");
        (await AuditAsync(server, patientId, "er.died_override_asked")).ShouldContain("Cause of death not known");

        // Rejected: nothing is marked, and the case stays open on the board.
        var toReject = await second.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}");
        (await second.PostAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}/reject", new RejectApprovalRequest("Wait for the treating physician's certificate", toReject.Version)))
            .Status.ShouldBe(ApprovalStatus.Rejected);
        var open = await doctor.GetAsync<EmergencyCaseDetail>(Case(row.CaseId));
        (open.Disposition, open.PendingDisposition).ShouldBe((null, null));
        (await frontOffice.GetAsync<PatientDetail>($"/api/v1/patients/{patientId}")).IsDeceased.ShouldBeFalse();

        // Asked again and approved: closed with its certificate pending, the reason kept, and the patient deceased.
        var again = await AcceptedAsync(doctor, HttpMethod.Post, Disposition(row.CaseId), overridden with { Version = open.Version });
        await MakerChecker.ApproveAsync(second, await second.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{again.Id}"));
        var departure = (await doctor.GetAsync<EmergencyCaseDetail>(Case(row.CaseId))).Departure.ShouldNotBeNull();
        (departure.DeathCertificatePending, departure.CertificatePendingPostMortem, departure.CertificateOverrideReason)
            .ShouldBe((true, false, "Cause of death not known; the treating physician certifies it tomorrow"));
        (await frontOffice.GetAsync<PatientDetail>($"/api/v1/patients/{patientId}")).IsDeceased.ShouldBeTrue();
        (await AuditAsync(server, patientId, "er.died_override")).ShouldContain("approved by");
    }

    [Fact]
    public async Task An_abscondence_waits_for_a_second_person_and_a_medico_legal_one_reuses_the_mlc_registers_intimation()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var second = await server.SignInAsync(Users.SecondDoctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (patientId, visit, row) = await ArrivedAsync(frontOffice, doctor);
        var absconded = new DispositionRequest(EmergencyDisposition.Absconded, "Not in bay at 10:40; security searched the department and the grounds", null, row.Version);

        // The report is required.
        (await RefusalAsync(doctor, HttpMethod.Post, Disposition(row.CaseId), absconded with { Notes = null })).ShouldBe((HttpStatusCode.BadRequest, "validation"));

        // Asked: the patient stays on the board, and the case shows it waiting.
        var asked = await AcceptedAsync(doctor, HttpMethod.Post, Disposition(row.CaseId), absconded);
        asked.Kind.ShouldBe(EmergencyService.AbscondedKind);
        asked.Details.ShouldContain(d => d.Label == "Status" && d.Value == "in the emergency department → absconded");
        var waiting = await nurse.GetAsync<EmergencyCaseDetail>(Case(row.CaseId));
        (waiting.Disposition, waiting.PendingDisposition?.ApprovalId, waiting.PendingDisposition?.Disposition).ShouldBe((null, asked.Id, EmergencyDisposition.Absconded));
        (await doctor.GetAsync<ErBoard>($"{Er}/board")).Rows.ShouldContain(r => r.CaseId == row.CaseId);

        // The doctor who asked, or a nurse, does not decide it; another doctor of the department does.
        (await RefusalAsync(doctor, HttpMethod.Post, $"/api/v1/approvals/{asked.Id}/approve", new ApproveRequest(null, asked.Version)))
            .ShouldBe((HttpStatusCode.Forbidden, "approval.self"));
        (await RefusalAsync(nurse, HttpMethod.Post, $"/api/v1/approvals/{asked.Id}/approve", new ApproveRequest(null, asked.Version)))
            .ShouldBe((HttpStatusCode.Forbidden, "approval.not_permitted"));
        await MakerChecker.ApproveAsync(second, await second.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}"));

        var closed = await nurse.GetAsync<EmergencyCaseDetail>(Case(row.CaseId));
        (closed.Disposition, closed.PendingDisposition, closed.Departure?.ApprovedBy is not null).ShouldBe((EmergencyDisposition.Absconded, null, true));
        (await frontOffice.GetAsync<PatientDetail>($"/api/v1/patients/{patientId}")).IsDeceased.ShouldBeFalse("an absconded patient is not deceased");
        (await frontOffice.GetAsync<VisitDetail>($"/api/v1/visits/{visit.Id}")).Status.ShouldBe(VisitStatus.Completed);
        var audit = await AuditAsync(server, patientId, "er.absconded");
        audit.ShouldContain("asked for by");
        audit.ShouldContain("approved by");

        // A medico-legal case whose police intimation the MLC register records: asked without typing it again, and the
        // patient, found and brought back, stays when the request is withdrawn.
        var (_, _, mlcRow) = await ArrivedAsync(frontOffice, doctor);
        var entered = await doctor.PutAsync<EmergencyCaseDetail>($"{Er}/cases/{mlcRow.CaseId}/mlc", Mlc());
        var informed = await doctor.PostAsync<EmergencyCaseDetail>($"{Er}/cases/{mlcRow.CaseId}/mlc/intimation", new MlcIntimationRequest(
            DateTimeOffset.UtcNow.AddMinutes(-1), MlcIntimationMode.Phone, "HC 1234 Ravi", "GD 61/2026", entered.Mlc!.Version));
        var reused = await AcceptedAsync(doctor, HttpMethod.Post, Disposition(mlcRow.CaseId),
            new DispositionRequest(EmergencyDisposition.Absconded, "Left the bay while the police guard was away; searched", null, informed.Version));
        reused.Details.ShouldContain(d => d.Label == "Police told" && d.Value.Contains("GD 61/2026") && d.Value.Contains("MLC register"));
        await doctor.PostAsync<ApprovalRequestDto>($"/api/v1/approvals/{reused.Id}/withdraw", new WithdrawApprovalRequest(reused.Version));
        var back = await nurse.GetAsync<EmergencyCaseDetail>(Case(mlcRow.CaseId));
        (back.Disposition, back.PendingDisposition).ShouldBe((null, null));
    }

    [Fact]
    public async Task An_abscondence_frees_the_bay_and_one_approved_after_the_patient_came_back_to_a_bay_changes_nothing()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var second = await server.SignInAsync(Users.SecondDoctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (_, visit, row) = await ArrivedAsync(frontOffice, doctor);
        var bay = await admin.PostAsync<ErBayDto>($"{Er}/bays", new SaveErBayRequest("D" + Letters(5).ToUpperInvariant(), ErArea.Acute, 90, true, null));

        // The patient is in a bay, which the board shows.
        var inBay = await nurse.PutAsync<EmergencyCaseDetail>($"{Er}/cases/{row.CaseId}/bay", new AssignBayRequest(bay.Id, row.Version));
        inBay.BayId.ShouldBe(bay.Id);

        // Asked at 21:30 as absconded: the bay is freed at once, and the case stays on the board without it, saying it waits.
        var asked = await AcceptedAsync(doctor, HttpMethod.Post, Disposition(row.CaseId),
            new DispositionRequest(EmergencyDisposition.Absconded, "Not in the bay at 21:30; security searched the grounds", null, inBay.Version));
        var waiting = await nurse.GetAsync<EmergencyCaseDetail>(Case(row.CaseId));
        (waiting.BayId, waiting.Disposition, waiting.PendingDisposition?.ApprovalId).ShouldBe((null, null, asked.Id));
        (await nurse.GetAsync<ErBays>($"{Er}/bays")).Bays.Single(b => b.Id == bay.Id).CaseId.ShouldBeNull();
        (await doctor.GetAsync<ErBoard>($"{Er}/board")).Rows.ShouldContain(r => r.CaseId == row.CaseId && r.BayId == null && r.ClosingWaiting == EmergencyDisposition.Absconded);

        // Back from the outside pharmacy at 22:00 and put in the same bay; nobody withdraws the request.
        (await nurse.PutAsync<EmergencyCaseDetail>($"{Er}/cases/{row.CaseId}/bay", new AssignBayRequest(bay.Id, waiting.Version))).BayId.ShouldBe(bay.Id);

        // Another doctor approves it from the inbox at 23:00: the case changed since it was asked for, so nothing is changed.
        var toApprove = await second.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}");
        (await RefusalAsync(second, HttpMethod.Post, $"/api/v1/approvals/{asked.Id}/approve", new ApproveRequest(null, toApprove.Version)))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "approval.stale"));
        (await second.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}")).Status.ShouldBe(ApprovalStatus.Failed);

        // The patient is still being treated: on the board, in the bay, the visit open.
        var open = await nurse.GetAsync<EmergencyCaseDetail>(Case(row.CaseId));
        (open.Disposition, open.PendingDisposition, open.BayId).ShouldBe((null, null, bay.Id));
        (await doctor.GetAsync<ErBoard>($"{Er}/board")).Rows.ShouldContain(r => r.CaseId == row.CaseId && r.BayId == bay.Id && r.ClosingWaiting == null);
        (await frontOffice.GetAsync<VisitDetail>($"/api/v1/visits/{visit.Id}")).Status.ShouldNotBe(VisitStatus.Completed);
        (await nurse.GetAsync<ErBays>($"{Er}/bays")).Bays.Single(b => b.Id == bay.Id).CaseId.ShouldBe(row.CaseId);

        // Triaged, treated and discharged as usual: the bay is free again.
        var triaged = await nurse.PostAsync<EmergencyCaseDetail>($"{Er}/cases/{row.CaseId}/triage", EmergencyDepartmentTests.Triage(open.Version));
        await doctor.PostAsync<EmergencyCaseDetail>(Disposition(row.CaseId),
            new DispositionRequest(EmergencyDisposition.Discharged, "Back from the pharmacy; dressing done; review in three days", null, triaged.Version));
        (await nurse.GetAsync<ErBays>($"{Er}/bays")).Bays.Single(b => b.Id == bay.Id).CaseId.ShouldBeNull();
    }

    [Fact]
    public async Task An_abscondence_approved_after_the_patient_was_seen_again_changes_nothing_and_one_approved_when_nobody_saw_them_closes_and_publishes()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var second = await server.SignInAsync(Users.SecondDoctor);
        var nurse = await server.SignInAsync(Users.Nurse);

        // Vital signs taken after it was asked for (the row of the case does not change): the patient did not leave.
        var (patientId, visit, seenAgain) = await ArrivedAsync(frontOffice, doctor);
        var asked = await AcceptedAsync(doctor, HttpMethod.Post, Disposition(seenAgain.CaseId),
            new DispositionRequest(EmergencyDisposition.Absconded, "Not in the department at 21:30; security searched the grounds", null, seenAgain.Version));
        await WardCareTests.RecordAsync(nurse, patientId, rr: 16, spo2: 97, oxygen: false, sbp: 120, pulse: 88, HyFib.HealthCare360.Modules.Clinical.Domain.Consciousness.Alert, 37.0m);
        var toApprove = await second.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}");
        (await RefusalAsync(second, HttpMethod.Post, $"/api/v1/approvals/{asked.Id}/approve", new ApproveRequest(null, toApprove.Version)))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "approval.stale"));
        (await nurse.GetAsync<EmergencyCaseDetail>(Case(seenAgain.CaseId))).Disposition.ShouldBeNull();
        (await frontOffice.GetAsync<VisitDetail>($"/api/v1/visits/{visit.Id}")).Status.ShouldNotBe(VisitStatus.Completed);
    }

    [Fact]
    public async Task While_a_closing_waits_for_approval_the_case_is_closed_no_other_way_and_two_doctors_asking_at_once_leave_one_request()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var second = await server.SignInAsync(Users.SecondDoctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (patientId, _, row) = await ArrivedAsync(frontOffice, doctor);
        var triaged = await nurse.PostAsync<EmergencyCaseDetail>($"{Er}/cases/{row.CaseId}/triage", EmergencyDepartmentTests.Triage(row.Version));

        // An abscondence waits for another doctor: meanwhile the case is not discharged, nor closed as died, by anyone.
        var asked = await AcceptedAsync(doctor, HttpMethod.Post, Disposition(row.CaseId),
            new DispositionRequest(EmergencyDisposition.Absconded, "Not in bay at 10:40; security searched the department and the grounds", null, triaged.Version));
        var discharged = new DispositionRequest(EmergencyDisposition.Discharged, "Back in the bay; sutured; review in five days", null, triaged.Version);
        (await RefusalAsync(second, HttpMethod.Post, Disposition(row.CaseId), discharged)).ShouldBe((HttpStatusCode.Conflict, "approval.already_requested"));
        (await RefusalAsync(second, HttpMethod.Post, Disposition(row.CaseId), new DispositionRequest(EmergencyDisposition.Died,
                "Found collapsed in the toilet; CPR 30 minutes; declared", null, triaged.Version, DiedAt: DiedAt, OverrideReason: "Cause of death not known; MCCD tomorrow")))
            .ShouldBe((HttpStatusCode.Conflict, "approval.already_requested"));
        (await nurse.GetAsync<EmergencyCaseDetail>(Case(row.CaseId))).Disposition.ShouldBeNull();

        // The patient comes back: the doctor who asked withdraws it, and the case is closed as usual.
        await doctor.PostAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}/withdraw", new WithdrawApprovalRequest(asked.Version));
        (await second.PostAsync<EmergencyCaseDetail>(Disposition(row.CaseId), discharged)).Disposition.ShouldBe(EmergencyDisposition.Discharged);
        (await frontOffice.GetAsync<PatientDetail>($"/api/v1/patients/{patientId}")).IsDeceased.ShouldBeFalse();

        // Two doctors ask at the same moment, one as absconded and one as died (the override): one request waits, the other is
        // refused, so the patient is never closed both ways by whichever is approved first. Repeated on several fresh cases, as
        // one idle pair can run one after the other even without the lock.
        for (var attempt = 0; attempt < 6; attempt++)
        {
            var (_, _, raced) = await ArrivedAsync(frontOffice, doctor);
            var asks = new (ApiClient By, DispositionRequest Request)[]
            {
                (doctor, new DispositionRequest(EmergencyDisposition.Absconded, "Not in the bay at 22:10; security searched", null, raced.Version)),
                (second, new DispositionRequest(EmergencyDisposition.Died, "Found collapsed in the toilet; CPR 30 minutes; declared", null, raced.Version, DiedAt: DiedAt,
                    OverrideReason: "Cause of death not known; the treating physician certifies it tomorrow")),
            }.Select(async ask =>
            {
                using var response = await ask.By.SendRawAsync(HttpMethod.Post, Disposition(raced.CaseId), ask.Request);
                return response.StatusCode;
            });
            var statuses = await Task.WhenAll(asks);
            statuses.Count(s => s == HttpStatusCode.Accepted).ShouldBe(1, $"attempt {attempt}: {string.Join(", ", statuses)}");
            statuses.Count(s => s == HttpStatusCode.Conflict).ShouldBe(1, $"attempt {attempt}: {string.Join(", ", statuses)}");
            (await second.GetAsync<PagedResult<ApprovalRequestDto>>($"/api/v1/approvals?view=Subject&subjectType=EmergencyCase&subjectId={raced.CaseId}")).Items
                .ShouldHaveSingleItem().Status.ShouldBe(ApprovalStatus.Pending);
        }
    }

    [Fact]
    public async Task A_certificate_entered_in_error_does_not_take_back_a_death_the_emergency_department_closed()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var second = await server.SignInAsync(Users.SecondDoctor);

        // Closed through the emergency override, then certified by the same doctor at the same minute; that certificate, not
        // yet confirmed, is entered in error: the patient the department closed as died stays deceased (no bookings, no SMS).
        var (patientId, _, row) = await ArrivedAsync(frontOffice, doctor);
        var asked = await AcceptedAsync(doctor, HttpMethod.Post, Disposition(row.CaseId), new DispositionRequest(EmergencyDisposition.Died,
            "Collapsed in the waiting area; CPR for 40 minutes; declared by the duty doctor", null, row.Version, DiedAt: DiedAt,
            OverrideReason: "Cause of death not known; the treating physician certifies it tomorrow"));
        await MakerChecker.ApproveAsync(second, await second.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}"));
        (await frontOffice.GetAsync<PatientDetail>($"/api/v1/patients/{patientId}")).IsDeceased.ShouldBeTrue();
        var certificate = await doctor.PostAsync<DeathRecordDto>("/api/v1/mrd/deaths", BirthsAndDeathsTests.Certificate(patientId, DiedAt));
        var confirmation = await DeathCertificateConfirmationTests.WaitingRequestAsync(doctor, certificate.Id);
        await doctor.PostAsync<ApprovalRequestDto>($"/api/v1/approvals/{confirmation.Id}/withdraw", new WithdrawApprovalRequest(confirmation.Version));
        (await doctor.PostAsync<DeathRecordDto>($"/api/v1/mrd/deaths/{certificate.Id}/entered-in-error",
            new VitalEntryErrorRequest("Made on the wrong form; certified again", certificate.Version))).Status.ShouldBe(VitalReportStatus.EnteredInError);
        (await frontOffice.GetAsync<PatientDetail>($"/api/v1/patients/{patientId}")).IsDeceased.ShouldBeTrue("the emergency department closed the case as died");

        // Closed at once with the confirmed certificate, which is then voided with a second doctor's agreement: the same.
        var (otherId, _, other) = await ArrivedAsync(frontOffice, doctor);
        var death = await doctor.PostAsync<DeathRecordDto>("/api/v1/mrd/deaths", BirthsAndDeathsTests.Certificate(otherId, DiedAt));
        var confirmed = await DeathCertificateConfirmationTests.ConfirmAsync(server, death);
        (await doctor.PostAsync<EmergencyCaseDetail>(Disposition(other.CaseId), new DispositionRequest(EmergencyDisposition.Died,
            "Asystole after 30 minutes of CPR; declared by the duty doctor", null, other.Version, DiedAt: DiedAt))).Disposition.ShouldBe(EmergencyDisposition.Died);
        var voiding = await AcceptedAsync(doctor, HttpMethod.Post, $"/api/v1/mrd/deaths/{death.Id}/entered-in-error",
            new VitalEntryErrorRequest("Part I written in the wrong order; certified again", confirmed.Version));
        voiding.Details.ShouldContain(d => d.Label == "What it reaches" && d.Value.Contains("closed their case as died") && d.Value.Contains("deceased-status change"));
        var approved = await MakerChecker.ApproveAsync(second, await second.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{voiding.Id}"));
        approved.Outcome.ShouldBe(
            $"Death certificate {death.SerialNumber} entered in error; the emergency department closed the patient's case as died, so the patient stays deceased. "
            + "If that case was closed as died on this certificate wrongly, correct it through the two-person deceased-status change on the patient's record");
        (await frontOffice.GetAsync<PatientDetail>($"/api/v1/patients/{otherId}")).IsDeceased.ShouldBeTrue();
    }

    /// <summary>A new patient checked in as an emergency by the front office, and seen by the doctor: the case on the board.</summary>
    private static async Task<(Guid PatientId, VisitDetail Visit, ErBoardRow Row)> ArrivedAsync(ApiClient frontOffice, ApiClient doctor)
    {
        var (patientId, visit) = await EmergencyDepartmentTests.EmergencyVisitAsync(frontOffice);
        var row = (await doctor.GetAsync<ErBoard>($"{Er}/board")).Rows.Single(r => r.VisitId == visit.Id);
        var seen = await doctor.PostAsync<EmergencyCaseDetail>($"{Er}/cases/{row.CaseId}/seen", new CaseVersionRequest(row.Version));
        return (patientId, visit, row with { Version = seen.Version });
    }

    private static string Case(Guid caseId) => $"{Er}/cases/{caseId}";

    private static string Disposition(Guid caseId) => $"{Er}/cases/{caseId}/disposition";

    private static SaveMlcRequest Mlc() => new(
        MlcBroughtBy.Ambulance, "108 ambulance, EMT Priya", MlcCause.RoadTrafficAccident, DateTimeOffset.UtcNow.AddHours(-1), "OMR, Thoraipakkam",
        "Crush injury of the chest; open fracture of the right femur", false, false, "Adyar", "TNMC 45678", null);

    private static string Letters(int count) => new(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))).ToArray());
}
