using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Charges;
using HyFib.HealthCare360.Modules.Billing.Features.Payments;
using HyFib.HealthCare360.Modules.Billing.Features.Shifts;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Encounters;
using HyFib.HealthCare360.Modules.Clinical.Features.Journey;
using HyFib.HealthCare360.Modules.Clinical.Features.Prescriptions;
using HyFib.HealthCare360.Modules.Clinical.Features.Vitals;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Queue;
using HyFib.HealthCare360.Modules.Patients.Features.Visits;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Queue;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Sales;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using BillPaymentMode = HyFib.HealthCare360.Modules.Billing.Domain.PaymentMode;
using BillPaymentRequest = HyFib.HealthCare360.Modules.Billing.Features.Payments.CollectPaymentRequest;
using ChargeService = HyFib.HealthCare360.Modules.Billing.Services.ChargeService;
using PharmacyPaymentMode = HyFib.HealthCare360.Modules.Pharmacy.Domain.PaymentMode;
using PharmacyPaymentRequest = HyFib.HealthCare360.Modules.Pharmacy.Features.Sales.CollectPaymentRequest;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The out-patient journey's steps are mandatory (SRS 2.3.D, OPW-01 to OPW-09), over the real API and PostgreSQL: the
/// check-in says how the patient came, the doctor starts after the vital signs and finishes with the consultation's outcome,
/// the pharmacy dispenses or says why not, and the visit is completed only once its consultation bill and its pharmacy bill
/// are settled. Each step taken out of order is refused with every step still outstanding; the exceptions (vitals not taken,
/// an emergency token, a teleconsultation, no medicines, a free follow-up, a waived fee) let the patient through; an override
/// is the hospital administrator's alone, with a reason, audited as critical. The rule is on by default; the run's other
/// tests skip steps with it off hospital-wide (HospitalServer), so each test here turns it on for its facility.
/// </summary>
public sealed class OutpatientJourneyGateTests(HospitalServer server)
{
    private const string Visits = "/api/v1/visits";
    private const string Encounters = "/api/v1/emr/encounters";
    private const string Prescriptions = "/api/v1/clinical/prescriptions";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Each_step_is_refused_until_the_one_before_it_is_done_and_the_visit_completes_once_both_bills_are_settled()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var billing = await server.SignInAsync(Users.Billing);
        await using var on = await StepsMandatoryAsync(server, frontOffice);
        var medicineName = $"Opw Paracetamol 500 mg Tablet {Letters(6)}";
        var medicine = await OwnMedicine.OnTheShelfAsync(server, pharmacist, tablets: 10m, name: medicineName);
        var desk = await DoctorAsync(frontOffice, doctor);

        // Front office: a visit that says neither how the patient came is refused; a walk-in is registered as one.
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var noOrigin = await RefusedAsync(frontOffice, Visits, WalkIn(patient.Id, desk) with { Origin = null });
        (noOrigin.Status, noOrigin.Fields).ShouldBe((HttpStatusCode.BadRequest, "origin"));
        var visit = await frontOffice.PostAsync<VisitDetail>(Visits, WalkIn(patient.Id, desk));
        visit.Origin.ShouldBe(VisitOrigin.WalkIn);
        var token = visit.Token.ShouldNotBeNull();
        var journey = await JourneyAsync(frontOffice, visit.Id);
        (journey.Covered, journey.Mandatory, journey.CurrentStep).ShouldBe((true, true, (OutpatientStep?)OutpatientStep.Vitals));
        Step(journey, OutpatientStep.CheckIn).ShouldSatisfyAllConditions(
            s => s.Status.ShouldBe(OutpatientStepStatus.Done),
            s => s.Summary.ShouldBe("Registered as a walk-in"));

        // Doctor: the consultation does not start before the vital signs, from the queue or from the worklist.
        await doctor.PostAsync<QueueTokenDto>($"/api/v1/queue/{token.Id}/call", new CallTokenRequest("Room 4"));
        (await RefusedAsync(doctor, $"/api/v1/queue/{token.Id}/start")).ShouldBe(Held("opd.vitals_required", OutpatientStep.Vitals));
        (await RefusedAsync(doctor, Encounters, Start(visit))).ShouldBe(Held("opd.vitals_required", OutpatientStep.Vitals));
        (await frontOffice.GetAsync<VisitDetail>($"{Visits}/{visit.Id}")).Status.ShouldBe(VisitStatus.Open, "the refused starts changed nothing");

        // Nurse: takes the vital signs for the visit.
        (await nurse.PostAsync<VitalsDto>($"/api/v1/emr/patients/{patient.Id}/vitals", Vitals(visit.Id))).VisitId.ShouldBe(visit.Id);

        // Doctor: sees the patient; the token is not finished before the consultation has its outcome.
        var encounter = await doctor.PostAsync<EncounterDetail>(Encounters, Start(visit));
        (await RefusedAsync(doctor, $"/api/v1/queue/{token.Id}/complete")).ShouldBe(Held("opd.consultation_outcome_required", OutpatientStep.Consultation));

        // A prescription is written on the visit, not beside it; a draft is no outcome yet; signed, it is.
        var drug = (await doctor.GetAsync<List<PrescribableDrug>>($"/api/v1/emr/drugs?search={Uri.EscapeDataString(medicineName)}")).Single();
        var offVisit = await RefusedAsync(doctor, Prescriptions, Prescription(patient.Id, null, drug));
        (offVisit.Status, offVisit.Fields).ShouldBe((HttpStatusCode.BadRequest, "visitId"));
        var draft = await doctor.PostAsync<PrescriptionDto>(Prescriptions, Prescription(patient.Id, encounter.Id, drug));
        (await RefusedAsync(doctor, $"/api/v1/queue/{token.Id}/complete")).ShouldBe(Held("opd.consultation_outcome_required", OutpatientStep.Consultation));
        var signed = await SignAsync(doctor, draft);
        (await doctor.PostAsync<QueueTokenDto>($"/api/v1/queue/{token.Id}/complete")).Status.ShouldBe(TokenStatus.Completed);

        // The visit stays open for the medicines and the bills: the desk cannot complete it before them.
        (await frontOffice.GetAsync<VisitDetail>($"{Visits}/{visit.Id}")).Status.ShouldBe(VisitStatus.InProgress);
        (await RefusedAsync(frontOffice, $"{Visits}/{visit.Id}/complete")).ShouldBe(Held("opd.journey_incomplete",
            OutpatientStep.Pharmacy, OutpatientStep.ConsultationBill, OutpatientStep.PharmacyBill));

        // Pharmacist: dispenses the prescription; the patient pays part of the invoice now.
        var sale = await DispenseAsync(pharmacist, medicine, signed, paidNow: 50m);
        (sale.Status, sale.DueAmount).ShouldBe((SaleStatus.PartiallyPaid, sale.NetAmount - 50m));
        (await RefusedAsync(frontOffice, $"{Visits}/{visit.Id}/complete")).ShouldBe(Held("opd.journey_incomplete",
            OutpatientStep.ConsultationBill, OutpatientStep.PharmacyBill));

        // Billing: the consultation is billed and paid; the pharmacy invoice still has a balance.
        await BillAndCollectAsync(billing, visit.Id);
        (await RefusedAsync(frontOffice, $"{Visits}/{visit.Id}/complete")).ShouldBe(Held("opd.journey_incomplete", OutpatientStep.PharmacyBill));

        // Pharmacist: takes the balance. Front office: completes the visit.
        await pharmacist.PostAsync($"/api/v1/pharmacy/sales/{sale.Id}/payments", new PharmacyPaymentRequest(PharmacyPaymentMode.Cash, sale.DueAmount, null));
        await frontOffice.PostAsync($"{Visits}/{visit.Id}/complete");

        journey = await JourneyAsync(frontOffice, visit.Id);
        (journey.Status, journey.CurrentStep).ShouldBe((VisitStatus.Completed, (OutpatientStep?)null));
        journey.Outstanding.ShouldBeEmpty();
        journey.Steps.Select(s => s.Step).ShouldBe(Enum.GetValues<OutpatientStep>());
        journey.Steps.ShouldAllBe(s => s.Status == OutpatientStepStatus.Done, "every step was taken, in order");
        var nurseId = (await nurse.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("id").GetGuid();
        Step(journey, OutpatientStep.Vitals).ByUserId.ShouldBe(nurseId, "the journey shows who took each step");
        Step(journey, OutpatientStep.Consultation).Summary.ShouldBe($"Prescription {signed.PrescriptionNumber} signed");
        Step(journey, OutpatientStep.Pharmacy).Summary.ShouldBe($"Prescription {signed.PrescriptionNumber} dispensed");
        Step(journey, OutpatientStep.PharmacyBill).Summary.ShouldBe($"Invoice {sale.InvoiceNumber} paid");
    }

    [Fact]
    public async Task The_doctor_starts_without_vital_signs_when_the_nurse_records_why_or_for_an_emergency_token_or_a_teleconsultation()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        await using var on = await StepsMandatoryAsync(server, frontOffice);
        var desk = await DoctorAsync(frontOffice, doctor);

        // Not taken: the nurse says why, once; it is kept on the visit and audited, and the doctor starts.
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var visit = await frontOffice.PostAsync<VisitDetail>(Visits, WalkIn(patient.Id, desk));
        var vague = await RefusedAsync(nurse, $"/api/v1/emr/visits/{visit.Id}/vitals-not-taken", new VitalsNotTakenRequest("No"));
        (vague.Status, vague.Fields).ShouldBe((HttpStatusCode.BadRequest, "reason"));
        const string reason = "The patient declined the BP cuff and the thermometer";
        (await nurse.PostAsync<VitalsNotTakenDto>($"/api/v1/emr/visits/{visit.Id}/vitals-not-taken", new VitalsNotTakenRequest(reason))).Reason.ShouldBe(reason);
        var again = await RefusedAsync(nurse, $"/api/v1/emr/visits/{visit.Id}/vitals-not-taken", new VitalsNotTakenRequest("Asked once more"));
        (again.Status, again.Code).ShouldBe((HttpStatusCode.Conflict, "vitals.not_taken_recorded"));
        (await AuditAsync(patient.Id, "vitals.not_taken")).ShouldSatisfyAllConditions(
            a => a.Severity.ShouldBe(AuditSeverity.Warning),
            a => a.Summary.ShouldNotBeNull().ShouldContain(reason));
        (await doctor.PostAsync<EncounterDetail>(Encounters, Start(visit))).Status.ShouldBe(EncounterStatus.InProgress);
        Step(await JourneyAsync(frontOffice, visit.Id), OutpatientStep.Vitals).ShouldSatisfyAllConditions(
            s => s.Status.ShouldBe(OutpatientStepStatus.Done),
            s => s.Summary.ShouldBe($"Not taken: {reason}"));

        // An emergency token: the doctor sees the patient first.
        var urgent = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var emergency = await frontOffice.PostAsync<VisitDetail>(Visits, WalkIn(urgent.Id, desk, TokenPriority.Emergency));
        (await doctor.PostAsync<EncounterDetail>(Encounters, Start(emergency))).Status.ShouldBe(EncounterStatus.InProgress);
        Step(await JourneyAsync(frontOffice, emergency.Id), OutpatientStep.Vitals).Status.ShouldBe(OutpatientStepStatus.NotApplicable);

        // A teleconsultation: no vital signs are taken at the hospital.
        var remote = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var video = await frontOffice.PostAsync<VisitDetail>(Visits, WalkIn(remote.Id, desk) with
        {
            Type = VisitType.Telehealth,
            IssueToken = false,
            Origin = null,
        });
        (await doctor.PostAsync<EncounterDetail>(Encounters, Start(video))).Status.ShouldBe(EncounterStatus.InProgress);
        Step(await JourneyAsync(frontOffice, video.Id), OutpatientStep.Vitals).ShouldSatisfyAllConditions(
            s => s.Status.ShouldBe(OutpatientStepStatus.NotApplicable),
            s => s.Summary.ShouldContain("teleconsultation"));
    }

    [Fact]
    public async Task A_consultation_ending_without_medicines_needs_no_pharmacy_and_a_waived_consultation_fee_settles_its_bill()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var billing = await server.SignInAsync(Users.Billing);
        await using var on = await StepsMandatoryAsync(server, frontOffice);
        var desk = await DoctorAsync(frontOffice, doctor);
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var visit = await frontOffice.PostAsync<VisitDetail>(Visits, WalkIn(patient.Id, desk));
        await nurse.PostAsync<VitalsDto>($"/api/v1/emr/patients/{patient.Id}/vitals", Vitals(visit.Id));
        await doctor.PostAsync<EncounterDetail>(Encounters, Start(visit));

        // Doctor: no medicines, with what was advised instead, once; then the token is finished.
        const string advice = "Rest and oral fluids; come back if the fever lasts beyond three days";
        (await doctor.PostAsync<NoMedicinesPrescribedDto>($"/api/v1/emr/visits/{visit.Id}/no-medicines", new NoMedicinesPrescribedRequest(advice)))
            .Note.ShouldBe(advice);
        var twice = await RefusedAsync(doctor, $"/api/v1/emr/visits/{visit.Id}/no-medicines", new NoMedicinesPrescribedRequest(null));
        (twice.Status, twice.Code).ShouldBe((HttpStatusCode.Conflict, "prescription.no_medicines_recorded"));
        (await doctor.PostAsync<QueueTokenDto>($"/api/v1/queue/{visit.Token.ShouldNotBeNull().Id}/complete")).Status.ShouldBe(TokenStatus.Completed);

        // Nothing waits at the pharmacy; the consultation bill does.
        var journey = await JourneyAsync(frontOffice, visit.Id);
        (journey.Status, journey.CurrentStep).ShouldBe((VisitStatus.InProgress, (OutpatientStep?)OutpatientStep.ConsultationBill));
        Step(journey, OutpatientStep.Consultation).Summary.ShouldBe($"No medicines prescribed: {advice}");
        Step(journey, OutpatientStep.Pharmacy).Status.ShouldBe(OutpatientStepStatus.NotApplicable);
        Step(journey, OutpatientStep.PharmacyBill).Status.ShouldBe(OutpatientStepStatus.NotApplicable);
        (await RefusedAsync(frontOffice, $"{Visits}/{visit.Id}/complete")).ShouldBe(Held("opd.journey_incomplete", OutpatientStep.ConsultationBill));

        // Billing: waives the consultation fee with the reason (at once: the test lifts the amount a second person approves).
        var consultation = (await billing.GetAsync<PagedResult<ChargeDto>>($"/api/v1/billing/charges?visitId={visit.Id}")).Items
            .Single(c => c.SourceModule == ChargeService.ConsultationSource);
        const string waiver = "Fee waived by the medical superintendent for a member of staff";
        await using (await SettingAsync(server, frontOffice, ChargeService.CancelApprovalAboveSetting, 1_000_000m))
        {
            using var cancelled = await billing.SendRawAsync(HttpMethod.Post, $"/api/v1/billing/charges/{consultation.Id}/cancel", new CancelChargeRequest(waiver));
            cancelled.StatusCode.ShouldBe(HttpStatusCode.NoContent, await cancelled.Content.ReadAsStringAsync(Ct));
        }

        Step(await JourneyAsync(frontOffice, visit.Id), OutpatientStep.ConsultationBill).ShouldSatisfyAllConditions(
            s => s.Status.ShouldBe(OutpatientStepStatus.Done),
            s => s.Summary.ShouldBe($"Consultation charge waived: {waiver}"));
        await frontOffice.PostAsync($"{Visits}/{visit.Id}/complete");
        (await JourneyAsync(frontOffice, visit.Id)).Status.ShouldBe(VisitStatus.Completed);
    }

    [Fact]
    public async Task A_free_follow_up_needs_no_consultation_bill_and_closes_with_the_doctors_token()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var desk = await DoctorAsync(frontOffice, doctor);
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);

        // The doctor saw the patient earlier (closed at the desk, before the rule is on for the test).
        var first = await frontOffice.PostAsync<VisitDetail>(Visits, WalkIn(patient.Id, desk) with { IssueToken = false });
        await frontOffice.PostAsync($"{Visits}/{first.Id}/complete");

        // Back within the doctor's follow-up days: the follow-up is free, so there is no consultation bill to settle.
        await using var on = await StepsMandatoryAsync(server, frontOffice);
        var visit = await frontOffice.PostAsync<VisitDetail>(Visits, WalkIn(patient.Id, desk));
        visit.IsFreeFollowUp.ShouldBeTrue("the doctor's follow-up days have not run out");
        Step(await JourneyAsync(frontOffice, visit.Id), OutpatientStep.ConsultationBill).ShouldSatisfyAllConditions(
            s => s.Status.ShouldBe(OutpatientStepStatus.NotApplicable),
            s => s.Summary.ShouldBe("A free follow-up: no consultation fee."));

        // Vitals, the doctor's outcome, and nothing else outstanding: the visit closes with the doctor's token.
        await nurse.PostAsync<VitalsDto>($"/api/v1/emr/patients/{patient.Id}/vitals", Vitals(visit.Id));
        await doctor.PostAsync<EncounterDetail>(Encounters, Start(visit));
        await doctor.PostAsync<NoMedicinesPrescribedDto>($"/api/v1/emr/visits/{visit.Id}/no-medicines", new NoMedicinesPrescribedRequest(null));
        (await doctor.PostAsync<QueueTokenDto>($"/api/v1/queue/{visit.Token.ShouldNotBeNull().Id}/complete")).Status.ShouldBe(TokenStatus.Completed);
        var journey = await JourneyAsync(frontOffice, visit.Id);
        (journey.Status, journey.Outstanding.Count).ShouldBe((VisitStatus.Completed, 0));
    }

    [Fact]
    public async Task A_visits_prescription_closed_at_the_pharmacy_says_why_the_rest_was_not_dispensed()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var billing = await server.SignInAsync(Users.Billing);
        await using var on = await StepsMandatoryAsync(server, frontOffice);
        var medicineName = $"Opw Paracetamol 500 mg Tablet {Letters(6)}";
        var medicine = await OwnMedicine.OnTheShelfAsync(server, pharmacist, tablets: 10m, name: medicineName);
        var desk = await DoctorAsync(frontOffice, doctor);
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var visit = await frontOffice.PostAsync<VisitDetail>(Visits, WalkIn(patient.Id, desk));
        await nurse.PostAsync<VitalsDto>($"/api/v1/emr/patients/{patient.Id}/vitals", Vitals(visit.Id));
        var encounter = await doctor.PostAsync<EncounterDetail>(Encounters, Start(visit));
        var drug = (await doctor.GetAsync<List<PrescribableDrug>>($"/api/v1/emr/drugs?search={Uri.EscapeDataString(medicineName)}")).Single();
        var signed = await SignAsync(doctor, await doctor.PostAsync<PrescriptionDto>(Prescriptions, Prescription(patient.Id, encounter.Id, drug)));
        await doctor.PostAsync<QueueTokenDto>($"/api/v1/queue/{visit.Token.ShouldNotBeNull().Id}/complete");

        // Pharmacist: the patient has the tablets at home. Closing the prescription says so, not only in words.
        var entry = await QueueEntryAsync(pharmacist, signed.PrescriptionNumber);
        var unsaid = await RefusedAsync(pharmacist, $"/api/v1/pharmacy/queue/{entry.Id}/close", new CloseQueueEntryRequest("Patient does not want them"));
        (unsaid.Status, unsaid.Fields).ShouldBe((HttpStatusCode.BadRequest, "remainder"));
        await pharmacist.PostAsync($"/api/v1/pharmacy/queue/{entry.Id}/close",
            new CloseQueueEntryRequest("Has the same tablets at home", PharmacyRemainder.BoughtOutside));
        var closed = await pharmacist.GetAsync<QueueEntryDetail>($"/api/v1/pharmacy/queue/{entry.Id}");
        (closed.Status, closed.Remainder).ShouldBe((QueueEntryStatus.Cancelled, (PharmacyRemainder?)PharmacyRemainder.BoughtOutside));

        // The pharmacy step is done, with nothing to bill; the consultation bill is all that is left.
        var journey = await JourneyAsync(frontOffice, visit.Id);
        Step(journey, OutpatientStep.Pharmacy).ShouldSatisfyAllConditions(
            s => s.Status.ShouldBe(OutpatientStepStatus.Done),
            s => s.Summary.ShouldBe($"Prescription {signed.PrescriptionNumber} not dispensed: bought outside"));
        Step(journey, OutpatientStep.PharmacyBill).Status.ShouldBe(OutpatientStepStatus.NotApplicable);
        (await RefusedAsync(frontOffice, $"{Visits}/{visit.Id}/complete")).ShouldBe(Held("opd.journey_incomplete", OutpatientStep.ConsultationBill));
        await BillAndCollectAsync(billing, visit.Id);
        await frontOffice.PostAsync($"{Visits}/{visit.Id}/complete");
        (await JourneyAsync(frontOffice, visit.Id)).Status.ShouldBe(VisitStatus.Completed);
    }

    [Fact]
    public async Task Only_the_hospital_administrator_lets_a_pending_step_go_with_a_reason_audited_as_critical_and_shown_in_the_journey()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var administrator = await server.SignInAsync(Users.HospitalAdmin);
        await using var on = await StepsMandatoryAsync(server, frontOffice);
        var desk = await DoctorAsync(frontOffice, doctor);
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var visit = await frontOffice.PostAsync<VisitDetail>(Visits, WalkIn(patient.Id, desk));
        var overrides = $"{Visits}/{visit.Id}/journey/overrides";
        var vitals = new OverrideJourneyStepRequest(OutpatientStep.Vitals, "The BP apparatus is broken; the doctor examines the patient first");

        // No one else lets a step go: not the desk, the nurse or the doctor.
        foreach (var staff in new[] { frontOffice, nurse, doctor })
        {
            (await RefusedAsync(staff, overrides, vitals)).Status.ShouldBe(HttpStatusCode.Forbidden);
        }

        // The administrator gives a reason, for a step that is pending: not the check-in, nor one not needed.
        (await RefusedAsync(administrator, overrides, vitals with { Reason = "Broken" })).Fields.ShouldBe("reason");
        (await RefusedAsync(administrator, overrides, vitals with { Step = OutpatientStep.CheckIn })).Fields.ShouldBe("step");
        var notNeeded = await RefusedAsync(administrator, overrides, vitals with { Step = OutpatientStep.Pharmacy });
        (notNeeded.Status, notNeeded.Code).ShouldBe((HttpStatusCode.UnprocessableEntity, "opd.nothing_to_override"));

        // Let go: kept on the visit with who, when and why, shown in the journey, and audited as critical.
        var journey = await administrator.PostAsync<VisitJourneyDto>(overrides, vitals);
        var administratorName = (await administrator.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("displayName").GetString();
        var overridden = Step(journey, OutpatientStep.Vitals);
        overridden.Status.ShouldBe(OutpatientStepStatus.Overridden);
        var record = overridden.Override.ShouldNotBeNull();
        (record.HoldCode, record.Reason, record.ByName).ShouldBe(("opd.vitals_pending", vitals.Reason, administratorName));
        journey.CurrentStep.ShouldBe(OutpatientStep.Consultation);
        (await AuditAsync(patient.Id, "visit.journey_overridden")).ShouldSatisfyAllConditions(
            a => a.Severity.ShouldBe(AuditSeverity.Critical),
            a => a.Summary.ShouldNotBeNull().ShouldContain(vitals.Reason));
        var twice = await RefusedAsync(administrator, overrides, vitals);
        (twice.Status, twice.Code).ShouldBe((HttpStatusCode.Conflict, "opd.already_overridden"));

        // The override lets the doctor start; with the outcome and the fee let go too, the visit closes with the token.
        (await doctor.PostAsync<EncounterDetail>(Encounters, Start(visit))).Status.ShouldBe(EncounterStatus.InProgress);
        await administrator.PostAsync<VisitJourneyDto>(overrides,
            new OverrideJourneyStepRequest(OutpatientStep.Consultation, "The e-prescribing screen was down; the advice is on paper"));
        await administrator.PostAsync<VisitJourneyDto>(overrides,
            new OverrideJourneyStepRequest(OutpatientStep.ConsultationBill, "A member of staff: the consultation is free by policy"));
        (await doctor.PostAsync<QueueTokenDto>($"/api/v1/queue/{visit.Token.ShouldNotBeNull().Id}/complete")).Status.ShouldBe(TokenStatus.Completed);
        journey = await JourneyAsync(frontOffice, visit.Id);
        journey.Status.ShouldBe(VisitStatus.Completed);
        journey.Steps.Count(s => s.Status == OutpatientStepStatus.Overridden).ShouldBe(3);

        // A closed visit has nothing left to let go.
        var closed = await RefusedAsync(administrator, overrides, new OverrideJourneyStepRequest(OutpatientStep.PharmacyBill, "Nothing to settle here at all"));
        (closed.Status, closed.Code).ShouldBe((HttpStatusCode.UnprocessableEntity, "visit.closed"));
    }

    [Fact]
    public async Task With_the_rule_off_the_journey_is_shown_but_holds_nothing_and_the_rule_ships_on()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var administrator = await server.SignInAsync(Users.HospitalAdmin);
        var desk = await DoctorAsync(frontOffice, doctor);
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);

        // Off (as this run has it hospital-wide): a visit that does not say how the patient came is taken, and the doctor
        // starts without vital signs. The journey still shows where the visit stands.
        var visit = await frontOffice.PostAsync<VisitDetail>(Visits, WalkIn(patient.Id, desk) with { Origin = null });
        var journey = await JourneyAsync(frontOffice, visit.Id);
        (journey.Covered, journey.Mandatory, journey.CurrentStep).ShouldBe((true, false, (OutpatientStep?)OutpatientStep.Vitals));
        Step(journey, OutpatientStep.CheckIn).Summary.ShouldBe("Checked in (whether booked or a walk-in was not recorded)");
        (await doctor.PostAsync<EncounterDetail>(Encounters, Start(visit))).Status.ShouldBe(EncounterStatus.InProgress);
        var nothingHeld = await RefusedAsync(administrator, $"{Visits}/{visit.Id}/journey/overrides",
            new OverrideJourneyStepRequest(OutpatientStep.Consultation, "No outcome is needed at this hospital"));
        (nothingHeld.Status, nothingHeld.Code).ShouldBe((HttpStatusCode.UnprocessableEntity, "opd.journey_not_mandatory"));

        // With no setting saved anywhere the rule is on, as it ships.
        await using var scope = server.Services.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
        await settings.RemoveAsync(OutpatientJourneyRules.Setting, null, Ct);
        try
        {
            (await JourneyAsync(frontOffice, visit.Id)).Mandatory.ShouldBeTrue();
        }
        finally
        {
            await settings.SetAsync(OutpatientJourneyRules.Setting, false, cancellationToken: Ct);
        }
    }

    [Fact]
    public async Task A_schedule_H_medicine_is_not_sold_over_the_counter_without_a_prescription_and_an_OTC_one_is_sold_outside_any_visit()
    {
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        await using var on = await StepsMandatoryAsync(server, pharmacist);
        var antibiotic = await OwnMedicine.OnTheShelfAsync(server, pharmacist, name: $"Opw Amoxicillin 500 mg Capsule {Letters(6)}",
            schedule: DrugSchedule.H, genericName: "Amoxicillin");

        var refused = await RefusedAsync(pharmacist, "/api/v1/pharmacy/sales/counter", CounterSale(antibiotic));
        (refused.Status, refused.Code).ShouldBe((HttpStatusCode.UnprocessableEntity, "pharmacy.prescription_required"));

        var overTheCounter = await OwnMedicine.OnTheShelfAsync(server, pharmacist);
        (await pharmacist.PostAsync<PharmacySaleCreated>("/api/v1/pharmacy/sales/counter", CounterSale(overTheCounter))).Status.ShouldBe(SaleStatus.Paid);
    }

    /// <summary>
    /// The out-patient steps made mandatory at <paramref name="api"/>'s facility, as they ship (the run turns them off
    /// hospital-wide), and the facility's setting removed afterwards.
    /// </summary>
    internal static Task<IAsyncDisposable> StepsMandatoryAsync(HospitalServer server, ApiClient api) =>
        SettingAsync(server, api, OutpatientJourneyRules.Setting, true);

    /// <summary>A setting saved for <paramref name="api"/>'s facility, removed afterwards.</summary>
    private static async Task<IAsyncDisposable> SettingAsync<T>(HospitalServer server, ApiClient api, string key, T value)
    {
        var facilityId = (await api.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("facilityId").GetGuid();
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ISettingsService>().SetAsync(key, value, facilityId, cancellationToken: Ct);
        }

        return new Restore(async () =>
        {
            await using var scope = server.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ISettingsService>().RemoveAsync(key, facilityId, Ct);
        });
    }

    /// <summary>The consultant the doctor account belongs to, and their department: whom the desk checks walk-ins in to.</summary>
    internal static async Task<Consultant> DoctorAsync(ApiClient frontOffice, ApiClient doctor)
    {
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var departmentId = (await frontOffice.GetAsync<JsonElement>($"/api/v1/masters/practitioners/{practitionerId}")).GetProperty("departmentId").GetGuid();
        return new Consultant(practitionerId, departmentId);
    }

    /// <summary>A walk-in the front desk registers as one, to the consultant, with a queue token.</summary>
    internal static CreateVisitRequest WalkIn(Guid patientId, Consultant consultant, TokenPriority priority = TokenPriority.Normal) => new(
        patientId, VisitType.OutPatient, consultant.DepartmentId, consultant.PractitionerId, null, PayerType.Self, null, ReferralSource.Self, null,
        "Fever and body ache", false, null, null, priority, IssueToken: true, NotifyPatient: false, Origin: VisitOrigin.WalkIn);

    internal static StartEncounterRequest Start(VisitDetail visit) =>
        new(visit.PatientId, visit.Id, AdmissionId: null, Type: null, DepartmentId: null, PractitionerId: null, TemplateId: null, ChiefComplaint: null);

    /// <summary>A normal set of vital signs, taken for the visit.</summary>
    internal static RecordVitalsRequest Vitals(Guid visitId) => new(
        null, null, 37.8m, TemperatureUnit.Celsius, 92, 18, 124, 80, 98, false, null, null, null, null, GlucoseTiming.Random, null, null,
        Consciousness.Alert, SpO2Scale.Scale1, VisitId: visitId);

    /// <summary>One tablet a day for three days, from an encounter (or, with none, off any visit).</summary>
    internal static CreatePrescriptionRequest Prescription(Guid patientId, Guid? encounterId, PrescribableDrug drug) => new(
        patientId, encounterId, VisitId: null, AdmissionId: null, IsInpatient: false, PractitionerId: null, Notes: null, Advice: "Plenty of fluids", RefillsAllowed: 0,
        [
            new PrescriptionItemRequest(
                drug.Id, drug.Name, drug.GenericName, drug.Strength, drug.DosageForm, Route: "Oral", Dose: "1 tablet", DoseFrequency.OD,
                CustomFrequency: null, DosesPerDay: null, 3, Quantity: null, Instructions: "After food", drug.IsControlled, drug.ControlledSchedule),
        ]);

    internal static async Task<PrescriptionDto> SignAsync(ApiClient doctor, PrescriptionDto draft)
    {
        var signed = await doctor.PostAsync<SignPrescriptionResult>($"{Prescriptions}/{draft.Id}/sign",
            new SignPrescriptionRequest(OverrideReason: null, AcknowledgeWarnings: false, ConfirmControlledDrugs: false, draft.Version));
        signed.Prescription.Status.ShouldBe(PrescriptionStatus.Signed);
        return signed.Prescription;
    }

    private static async Task<QueueListItem> QueueEntryAsync(ApiClient pharmacist, string prescriptionNumber) =>
        (await pharmacist.GetAsync<PagedResult<QueueListItem>>($"/api/v1/pharmacy/queue?search={prescriptionNumber}")).Items.ShouldHaveSingleItem();

    /// <summary>
    /// The pharmacist dispenses the whole prescription from the test's own batch; the patient pays <paramref name="paidNow"/>
    /// in cash and the rest is left due on the invoice.
    /// </summary>
    internal static async Task<PharmacySaleCreated> DispenseAsync(ApiClient pharmacist, OwnMedicine medicine, PrescriptionDto prescription, decimal paidNow)
    {
        var waiting = await QueueEntryAsync(pharmacist, prescription.PrescriptionNumber);
        var entry = await pharmacist.GetAsync<QueueEntryDetail>($"/api/v1/pharmacy/queue/{waiting.Id}?storeId={medicine.StoreId}");
        var line = entry.Lines.ShouldHaveSingleItem();
        var price = Math.Round(line.RequestedQuantity * medicine.Batch.Mrp, MidpointRounding.AwayFromZero);
        price.ShouldBeGreaterThan(paidNow);
        return await pharmacist.PostAsync<PharmacySaleCreated>($"/api/v1/pharmacy/queue/{entry.Id}/dispense", new DispenseRequest(
            medicine.StoreId,
            [new DispenseLineRequest(line.Id, medicine.ItemId, line.RequestedQuantity, medicine.Batch.BatchId, SubstitutionReason: null, PrescriberConsent: false)],
            CounsellingNotes: null,
            DiscountPercent: 0m,
            [new SalePayment(PharmacyPaymentMode.Cash, paidNow, null), new SalePayment(PharmacyPaymentMode.Credit, price - paidNow, null)],
            ConfirmControlledDrugs: false));
    }

    /// <summary>Billing bills the visit's charges (the registration fee and the consultation), finalizes the bill and takes it in cash.</summary>
    internal static async Task BillAndCollectAsync(ApiClient billing, Guid visitId)
    {
        var draft = await billing.PostAsync<BillDetail>("/api/v1/billing/bills", new CreateBillRequest(visitId, PatientId: null, ChargeIds: null));
        var bill = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}/finalize", new BillVersionRequest(draft.Version));
        using (var current = await billing.SendRawAsync(HttpMethod.Get, "/api/v1/billing/shifts/current"))
        {
            if (current.StatusCode == HttpStatusCode.NoContent)
            {
                await billing.PostAsync<ShiftDto>("/api/v1/billing/shifts/open", new OpenShiftRequest("OP counter 1", OpeningFloat: 0m));
            }
        }

        await billing.PostAsync<ReceiptDto>("/api/v1/billing/receipts", new BillPaymentRequest(
            bill.Id, [new PaymentLineInput(BillPaymentMode.Cash, bill.DueAmount, null, null, null, null, null, null)], Notes: null));
        (await billing.GetAsync<BillDetail>($"/api/v1/billing/bills/{bill.Id}")).Status.ShouldBe(BillStatus.Paid);
    }

    /// <summary>One unit sold over the counter to a walk-in customer, paid in cash, with no prescription.</summary>
    private static CounterSaleRequest CounterSale(OwnMedicine medicine) =>
        new(medicine.StoreId, null, "Walk-in customer", null, null, [new CounterSaleLine(medicine.ItemId, 1m, medicine.Batch.BatchId)], 0m,
            [new SalePayment(PharmacyPaymentMode.Cash, Math.Round(medicine.Batch.Mrp, MidpointRounding.AwayFromZero), null)], false);

    private static Task<VisitJourneyDto> JourneyAsync(ApiClient api, Guid visitId) => api.GetAsync<VisitJourneyDto>($"{Visits}/{visitId}/journey");

    private static VisitJourneyStepDto Step(VisitJourneyDto journey, OutpatientStep step) => journey.Steps.Single(s => s.Step == step);

    /// <summary>The refusal of a step held for the steps before it: 422 with its code and the steps it lists as outstanding.</summary>
    private static Refusal Held(string code, params OutpatientStep[] outstanding) =>
        new(HttpStatusCode.UnprocessableEntity, code, string.Join(", ", outstanding), string.Empty);

    /// <summary>The refusal of a request: its status, its code, the steps it lists as outstanding and the fields it names.</summary>
    private static async Task<Refusal> RefusedAsync(ApiClient api, string path, object? body = null)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.IsSuccessStatusCode.ShouldBeFalse(text);
        if (string.IsNullOrWhiteSpace(text))
        {
            return new Refusal(response.StatusCode, null, string.Empty, string.Empty);
        }

        var problem = JsonSerializer.Deserialize<JsonElement>(text, ApiClient.Json);
        var outstanding = problem.TryGetProperty("data", out var data) && data.TryGetProperty("outstanding", out var listed)
            ? listed.Deserialize<List<VisitJourneyHoldDto>>(ApiClient.Json) ?? []
            : [];
        var fields = problem.TryGetProperty("errors", out var errors) ? errors.EnumerateObject().Select(e => e.Name) : [];
        return new Refusal(
            response.StatusCode,
            problem.TryGetProperty("code", out var code) ? code.GetString() : null,
            string.Join(", ", outstanding.Select(o => o.Step)),
            string.Join(", ", fields));
    }

    /// <summary>The latest audit entry of <paramref name="action"/> about the patient.</summary>
    private async Task<AuditEvent> AuditAsync(Guid patientId, string action)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(e => e.PatientId == patientId && e.Action == action)
            .OrderByDescending(e => e.OccurredAt)
            .FirstAsync(Ct);
    }

    internal static string Letters(int count) => new(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))).ToArray());

    internal sealed record Consultant(Guid PractitionerId, Guid DepartmentId);

    private sealed record Refusal(HttpStatusCode Status, string? Code, string Outstanding, string Fields);

    private sealed class Restore(Func<Task> restore) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await restore();
    }
}
