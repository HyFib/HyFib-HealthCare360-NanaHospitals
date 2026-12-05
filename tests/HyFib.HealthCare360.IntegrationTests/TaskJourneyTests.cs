using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Payments;
using HyFib.HealthCare360.Modules.Billing.Features.Shifts;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Emr;
using HyFib.HealthCare360.Modules.Clinical.Features.Encounters;
using HyFib.HealthCare360.Modules.Clinical.Features.Journey;
using HyFib.HealthCare360.Modules.Clinical.Features.Prescriptions;
using HyFib.HealthCare360.Modules.Clinical.Features.Vitals;
using HyFib.HealthCare360.Modules.Inpatient.Features.Discharge;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Features.Visits;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Queue;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Sales;
using HyFib.HealthCare360.Modules.Tasks.Domain;
using HyFib.HealthCare360.Modules.Tasks.Features.Tasks;
using HyFib.HealthCare360.Modules.Tasks.Services;
using HyFib.HealthCare360.Modules.Tasks.Services.Handlers;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using BillPaymentMode = HyFib.HealthCare360.Modules.Billing.Domain.PaymentMode;
using BillPaymentRequest = HyFib.HealthCare360.Modules.Billing.Features.Payments.CollectPaymentRequest;
using PharmacyPaymentMode = HyFib.HealthCare360.Modules.Pharmacy.Domain.PaymentMode;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Task assignment and tracking (TSK): the out-patient journey opens and closes the tasks of each step from the events the
/// modules raise, in order, and a replayed event changes nothing; manual tasks run their life cycle; a late task escalates
/// once per level; and nobody reads or works another's tasks without supervising.
/// </summary>
public sealed class TaskJourneyTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_outpatient_journey_opens_and_closes_each_step_in_order_and_a_replayed_event_changes_nothing()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var nurse = await server.SignInAsync(Users.Nurse);
        var doctor = await server.SignInAsync(Users.Doctor);
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var billing = await server.SignInAsync(Users.Billing);
        var admin = await server.SignInAsync(Users.HospitalAdmin);

        // Check-in: the nurses' queue gets "Record vitals" for the visit.
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var departmentId = (await frontOffice.GetAsync<JsonElement>($"/api/v1/masters/practitioners/{practitionerId}")).GetProperty("departmentId").GetGuid();
        var patient = await RegisterAsync(frontOffice);
        var visit = await frontOffice.PostAsync<VisitDetail>("/api/v1/visits", new CreateVisitRequest(
            patient.Id, VisitType.OutPatient, departmentId, practitionerId, null, PayerType.Self, null, ReferralSource.Self, null, "Fever and body ache",
            false, null, null, TokenPriority.Normal, IssueToken: true, NotifyPatient: false));
        var reference = visit.Id.ToString("D");
        var facility = (await nurse.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("facilityId").GetGuid();

        var vitals = await StepAsync(admin, reference, TaskTypes.OpdVitals);
        vitals.Status.ShouldBe(WorkItemStatus.Open);
        vitals.AssigneeRole.ShouldBe("Nurse");
        vitals.DueAt.ShouldNotBeNull();
        (await AllAsync(nurse, "/api/v1/tasks/queues")).ShouldContain(t => t.Id == vitals.Id);
        (await Journey(admin, reference)).Steps.Select(s => s.TypeCode).ShouldBe([TaskTypes.OpdVitals]);

        // The check-in event delivered again opens nothing.
        await ReplayAsync(new VisitCreated(visit.Id, patient.Id, facility, VisitType.OutPatient, departmentId, practitionerId, null));
        (await Journey(admin, reference)).Steps.Count.ShouldBe(1);

        // Vitals recorded: that step closes and the visit's doctor is given the consultation.
        await nurse.PostAsync<VitalsDto>($"/api/v1/emr/patients/{patient.Id}/vitals", new RecordVitalsRequest(
            null, null, 37.2m, TemperatureUnit.Celsius, 82, 16, 118, 76, 98, false, null, null, null, null, GlucoseTiming.Random, null, null));
        var steps = (await Journey(admin, reference)).Steps;
        steps.Select(s => (s.TypeCode, s.Status)).ShouldBe([(TaskTypes.OpdVitals, WorkItemStatus.Done), (TaskTypes.OpdConsultation, WorkItemStatus.Open)]);
        var consultation = await StepAsync(admin, reference, TaskTypes.OpdConsultation);
        (await AllAsync(doctor, "/api/v1/tasks/mine")).ShouldContain(t => t.Id == consultation.Id,
            "the consultation is the visit's doctor's own");

        // Consultation: the prescription signed and the note signed close it; the pharmacists' queue gets the dispensing, and no bill yet.
        // The doctor prescribes a medicine of the test's own: the seeded paracetamol's few tablets are counted on by the other
        // journeys (OwnMedicine).
        var medicineName = $"Tsk Paracetamol 500 mg Tablet {Letters(6)}";
        var medicine = await OwnMedicine.OnTheShelfAsync(server, pharmacist, tablets: 10m, name: medicineName);
        var encounter = await doctor.PostAsync<EncounterDetail>("/api/v1/emr/encounters", new StartEncounterRequest(
            patient.Id, visit.Id, AdmissionId: null, Type: null, DepartmentId: null, PractitionerId: null, TemplateId: null, ChiefComplaint: null));
        var drug = (await doctor.GetAsync<List<PrescribableDrug>>($"/api/v1/emr/drugs?search={Uri.EscapeDataString(medicineName)}")).Single();
        var prescription = await doctor.PostAsync<PrescriptionDto>("/api/v1/clinical/prescriptions", new CreatePrescriptionRequest(
            patient.Id, encounter.Id, VisitId: null, AdmissionId: null, IsInpatient: false, PractitionerId: null, Notes: null, Advice: null, RefillsAllowed: 0,
            [
                new PrescriptionItemRequest(
                    drug.Id, drug.Name, drug.GenericName, drug.Strength, drug.DosageForm, Route: "Oral", Dose: "1 tablet", DoseFrequency.TDS,
                    CustomFrequency: null, DosesPerDay: null, 3, Quantity: null, Instructions: "After food", drug.IsControlled, drug.ControlledSchedule),
            ]));
        var signed = await doctor.PostAsync<SignPrescriptionResult>($"/api/v1/clinical/prescriptions/{prescription.Id}/sign",
            new SignPrescriptionRequest(OverrideReason: null, AcknowledgeWarnings: false, ConfirmControlledDrugs: false, prescription.Version));
        (await doctor.PostAsync<EncounterDetail>($"/api/v1/emr/encounters/{encounter.Id}/sign", new SignEncounterRequest(encounter.Version)))
            .Status.ShouldBe(EncounterStatus.Signed);
        steps = (await Journey(admin, reference)).Steps;
        steps.Select(s => (s.TypeCode, s.Status)).ShouldBe(
            [(TaskTypes.OpdVitals, WorkItemStatus.Done), (TaskTypes.OpdConsultation, WorkItemStatus.Done), (TaskTypes.PharmacyDispense, WorkItemStatus.Open)]);
        var dispense = await StepAsync(admin, reference, TaskTypes.PharmacyDispense);
        dispense.AssigneeRole.ShouldBe("Pharmacist");
        (await AllAsync(pharmacist, "/api/v1/tasks/queues")).ShouldContain(t => t.Id == dispense.Id);

        // Dispensing closes it and gives the billing queue "Settle bill".
        var entry = (await pharmacist.GetAsync<PagedResult<QueueListItem>>($"/api/v1/pharmacy/queue?search={signed.Prescription.PrescriptionNumber}")).Items.Single();
        var detail = await pharmacist.GetAsync<QueueEntryDetail>($"/api/v1/pharmacy/queue/{entry.Id}?storeId={medicine.StoreId}");
        var line = detail.Lines.Single();
        var quantity = signed.Prescription.Items.Single().Quantity;
        await pharmacist.PostAsync<PharmacySaleCreated>($"/api/v1/pharmacy/queue/{entry.Id}/dispense", new DispenseRequest(
            medicine.StoreId, [new DispenseLineRequest(line.Id, medicine.ItemId, quantity, medicine.Batch.BatchId, SubstitutionReason: null, PrescriberConsent: false)],
            CounsellingNotes: null, DiscountPercent: 0m,
            [new SalePayment(PharmacyPaymentMode.Cash, Math.Round(quantity * medicine.Batch.Mrp, MidpointRounding.AwayFromZero), Reference: null)],
            ConfirmControlledDrugs: false));
        steps = (await Journey(admin, reference)).Steps;
        steps.Select(s => (s.TypeCode, s.Status)).ShouldBe(
        [
            (TaskTypes.OpdVitals, WorkItemStatus.Done), (TaskTypes.OpdConsultation, WorkItemStatus.Done),
            (TaskTypes.PharmacyDispense, WorkItemStatus.Done), (TaskTypes.BillingSettle, WorkItemStatus.Open),
        ]);
        (await StepAsync(admin, reference, TaskTypes.BillingSettle)).AssigneeRole.ShouldBe("Cashier");

        // Settling the visit's bill closes the last step; the whole journey is timed.
        var draft = await billing.PostAsync<BillDetail>("/api/v1/billing/bills", new CreateBillRequest(visit.Id, PatientId: null, ChargeIds: null));
        var bill = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}/finalize", new BillVersionRequest(draft.Version));
        using (var shift = await billing.SendRawAsync(HttpMethod.Get, "/api/v1/billing/shifts/current"))
        {
            if (shift.StatusCode == HttpStatusCode.NoContent)
            {
                await billing.PostAsync<ShiftDto>("/api/v1/billing/shifts/open", new OpenShiftRequest("OP counter 1", OpeningFloat: 0m));
            }
        }

        await billing.PostAsync<ReceiptDto>("/api/v1/billing/receipts", new BillPaymentRequest(
            bill.Id, [new PaymentLineInput(BillPaymentMode.Cash, bill.DueAmount, null, null, null, null, null, null)], Notes: null));
        var journey = await Journey(admin, reference);
        journey.Steps.ShouldAllBe(s => s.Status == WorkItemStatus.Done);
        journey.Steps.Select(s => s.TypeCode).ShouldBe([TaskTypes.OpdVitals, TaskTypes.OpdConsultation, TaskTypes.PharmacyDispense, TaskTypes.BillingSettle]);
        journey.Steps.ShouldAllBe(s => s.TurnaroundMinutes != null && s.WaitMinutes != null);
        journey.TotalMinutes.ShouldNotBeNull();
        journey.PatientId.ShouldBe(patient.Id);

        // Every step has its history: opened by the event, closed by the event, with who and when.
        var settle = await admin.GetAsync<TaskDetail>($"/api/v1/tasks/{(await StepAsync(admin, reference, TaskTypes.BillingSettle)).Id}");
        settle.History.Select(h => h.Action).ShouldBe([WorkItemAction.Created, WorkItemAction.Completed]);

        // Events replayed, in any order, change nothing: no task is opened twice or reopened.
        await ReplayAsync(new VisitCreated(visit.Id, patient.Id, facility, VisitType.OutPatient, departmentId, practitionerId, null));
        await ReplayAsync(new VisitVitalsResolved(visit.Id, patient.Id, facility, Guid.NewGuid(), null, null, DateTimeOffset.UtcNow));
        await ReplayAsync(new VisitConsultationConcluded(visit.Id, patient.Id, facility, prescription.Id, false, null, DateTimeOffset.UtcNow));
        await ReplayAsync(new VisitPharmacyResolved(visit.Id, patient.Id, facility, [entry.Id], null, DateTimeOffset.UtcNow));
        await ReplayAsync(new BillPaid(bill.Id, facility));
        await ReplayAsync(new EncounterSigned(
            encounter.Id, patient.Id, facility, visit.Id, null, practitionerId, EncounterType.OutPatient, null, null, null, DateTimeOffset.UtcNow));
        var after = await Journey(admin, reference);
        after.Steps.Count.ShouldBe(4);
        after.Steps.ShouldAllBe(s => s.Status == WorkItemStatus.Done);
    }

    [Fact]
    public async Task Where_the_steps_are_enforced_a_step_let_go_cancels_its_task_and_a_consultation_without_medicines_goes_to_the_bill()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        await using var enforced = await OutpatientJourneyGateTests.StepsMandatoryAsync(server, frontOffice);

        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var departmentId = (await frontOffice.GetAsync<JsonElement>($"/api/v1/masters/practitioners/{practitionerId}")).GetProperty("departmentId").GetGuid();
        var patient = await RegisterAsync(frontOffice);
        var visit = await frontOffice.PostAsync<VisitDetail>("/api/v1/visits", new CreateVisitRequest(
            patient.Id, VisitType.OutPatient, departmentId, practitionerId, null, PayerType.Self, null, ReferralSource.Self, null, "Fever and body ache",
            false, null, null, TokenPriority.Normal, IssueToken: true, NotifyPatient: false, Origin: VisitOrigin.WalkIn));
        var reference = visit.Id.ToString("D");
        var overrides = $"/api/v1/visits/{visit.Id}/journey/overrides";

        // The vitals let go: their task is cancelled with the reason, and the doctor is given the consultation.
        const string noApparatus = "The BP apparatus is broken; the doctor examines the patient first";
        await admin.PostAsync<VisitJourneyDto>(overrides, new OverrideJourneyStepRequest(OutpatientStep.Vitals, noApparatus));
        var vitals = await admin.GetAsync<TaskDetail>($"/api/v1/tasks/{(await StepAsync(admin, reference, TaskTypes.OpdVitals)).Id}");
        (vitals.Task.Status, vitals.CancelReason).ShouldBe((WorkItemStatus.Cancelled, $"Let go by an override: {noApparatus}"));
        (await StepAsync(admin, reference, TaskTypes.OpdConsultation)).Status.ShouldBe(WorkItemStatus.Open);

        // Where the steps are enforced, the consultation note signed does not conclude the consultation: its outcome does.
        var encounter = await doctor.PostAsync<EncounterDetail>("/api/v1/emr/encounters", new StartEncounterRequest(
            patient.Id, visit.Id, AdmissionId: null, Type: null, DepartmentId: null, PractitionerId: null, TemplateId: null, ChiefComplaint: null));
        (await doctor.PostAsync<EncounterDetail>($"/api/v1/emr/encounters/{encounter.Id}/sign", new SignEncounterRequest(encounter.Version)))
            .Status.ShouldBe(EncounterStatus.Signed);
        (await StepAsync(admin, reference, TaskTypes.OpdConsultation)).Status.ShouldBe(WorkItemStatus.Open, "the consultation has no outcome yet");

        // "No medicines prescribed" concludes it: nothing for the pharmacy, and the consultation fee still due opens "Settle bill".
        await doctor.PostAsync<NoMedicinesPrescribedDto>($"/api/v1/emr/visits/{visit.Id}/no-medicines", new NoMedicinesPrescribedRequest(null));
        (await Journey(admin, reference)).Steps.Select(s => (s.TypeCode, s.Status)).ShouldBe(
        [
            (TaskTypes.OpdVitals, WorkItemStatus.Cancelled), (TaskTypes.OpdConsultation, WorkItemStatus.Done), (TaskTypes.BillingSettle, WorkItemStatus.Open),
        ]);

        // The fee let go too: "Settle bill" is cancelled, and the doctor's finish completes the visit with nothing left open.
        const string staffPolicy = "A member of staff: the consultation is free by policy";
        await admin.PostAsync<VisitJourneyDto>(overrides, new OverrideJourneyStepRequest(OutpatientStep.ConsultationBill, staffPolicy));
        var settle = await admin.GetAsync<TaskDetail>($"/api/v1/tasks/{(await StepAsync(admin, reference, TaskTypes.BillingSettle)).Id}");
        (settle.Task.Status, settle.CancelReason).ShouldBe((WorkItemStatus.Cancelled, $"Let go by an override: {staffPolicy}"));
        (await doctor.PostAsync<QueueTokenDto>($"/api/v1/queue/{visit.Token.ShouldNotBeNull().Id}/complete")).Status.ShouldBe(TokenStatus.Completed);
        (await frontOffice.GetAsync<VisitDetail>($"/api/v1/visits/{visit.Id}")).Status.ShouldBe(VisitStatus.Completed);
        (await Journey(admin, reference)).Steps.ShouldAllBe(s => s.Status == WorkItemStatus.Done || s.Status == WorkItemStatus.Cancelled);
    }

    [Fact]
    public async Task A_cancelled_visit_cancels_the_tasks_still_open()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var doctor = await server.SignInAsync(Users.Doctor);
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var departmentId = (await frontOffice.GetAsync<JsonElement>($"/api/v1/masters/practitioners/{practitionerId}")).GetProperty("departmentId").GetGuid();
        var patient = await RegisterAsync(frontOffice);
        var visit = await frontOffice.PostAsync<VisitDetail>("/api/v1/visits", new CreateVisitRequest(
            patient.Id, VisitType.OutPatient, departmentId, practitionerId, null, PayerType.Self, null, ReferralSource.Self, null, null,
            false, null, null, TokenPriority.Normal, IssueToken: true, NotifyPatient: false));
        var reference = visit.Id.ToString("D");
        (await StepAsync(admin, reference, TaskTypes.OpdVitals)).Status.ShouldBe(WorkItemStatus.Open);

        await frontOffice.PostAsync($"/api/v1/visits/{visit.Id}/cancel", new CancelVisitRequest("Patient left before vitals"));

        var vitals = await StepAsync(admin, reference, TaskTypes.OpdVitals);
        vitals.Status.ShouldBe(WorkItemStatus.Cancelled);
        (await admin.GetAsync<TaskDetail>($"/api/v1/tasks/{vitals.Id}")).CancelReason.ShouldBe("The visit was cancelled.");
    }

    [Fact]
    public async Task A_task_the_system_opened_is_cancelled_or_reopened_by_a_supervisor_only()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var nurse = await server.SignInAsync(Users.Nurse);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var doctor = await server.SignInAsync(Users.Doctor);
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var departmentId = (await frontOffice.GetAsync<JsonElement>($"/api/v1/masters/practitioners/{practitionerId}")).GetProperty("departmentId").GetGuid();
        var patient = await RegisterAsync(frontOffice);
        var visit = await frontOffice.PostAsync<VisitDetail>("/api/v1/visits", new CreateVisitRequest(
            patient.Id, VisitType.OutPatient, departmentId, practitionerId, null, PayerType.Self, null, ReferralSource.Self, null, null,
            false, null, null, TokenPriority.Normal, IssueToken: true, NotifyPatient: false));
        var vitals = await StepAsync(admin, visit.Id.ToString("D"), TaskTypes.OpdVitals);

        // The nurses may work it, as it waits in their queue, but not cancel it: it closes by itself when the vitals are recorded.
        var seen = await nurse.GetAsync<TaskDetail>($"/api/v1/tasks/{vitals.Id}");
        (seen.CanWork, seen.CanCancel, seen.CanReopen).ShouldBe((true, false, false));
        using (var refused = await nurse.SendRawAsync(HttpMethod.Post, $"/api/v1/tasks/{vitals.Id}/cancel", new CancelTaskRequest("Looks like a duplicate")))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        // The supervisor may cancel it and reopen it; the nurse still may not reopen it.
        (await admin.GetAsync<TaskDetail>($"/api/v1/tasks/{vitals.Id}")).CanCancel.ShouldBeTrue();
        await admin.PostAsync($"/api/v1/tasks/{vitals.Id}/cancel", new CancelTaskRequest("Vitals taken on paper during the network outage"));
        var cancelled = await admin.GetAsync<TaskDetail>($"/api/v1/tasks/{vitals.Id}");
        (cancelled.Task.Status, cancelled.CanCancel, cancelled.CanReopen).ShouldBe((WorkItemStatus.Cancelled, false, true));
        using (var reopenRefused = await nurse.SendRawAsync(HttpMethod.Post, $"/api/v1/tasks/{vitals.Id}/reopen", new ReopenTaskRequest("Not taken yet", null)))
        {
            reopenRefused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        await admin.PostAsync($"/api/v1/tasks/{vitals.Id}/reopen", new ReopenTaskRequest("Vitals still to be entered", null));
        (await admin.GetAsync<TaskDetail>($"/api/v1/tasks/{vitals.Id}")).Task.Status.ShouldBe(WorkItemStatus.Open);
    }

    [Fact]
    public async Task A_manual_task_runs_from_creation_to_completion_with_history_and_comments()
    {
        var nurse = await server.SignInAsync(Users.Nurse);
        var doctor = await server.SignInAsync(Users.Doctor);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var doctorId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("id").GetGuid();

        // Created for the nurses' queue with a due time; any member of staff may create (tasks.create).
        var id = await nurse.PostAsync<Guid>("/api/v1/tasks", new CreateTaskRequest(
            "Restock the dressing trolley", "Ward 2", WorkItemPriority.High, null, "Nurse", null, null, DateTimeOffset.UtcNow.AddHours(2)));
        var created = await nurse.GetAsync<TaskDetail>($"/api/v1/tasks/{id}");
        created.Task.Status.ShouldBe(WorkItemStatus.Open);
        created.Origin.ShouldBe(WorkItemOrigin.Manual);
        created.CanWork.ShouldBeTrue();
        (await AllAsync(nurse, "/api/v1/tasks/queues")).ShouldContain(t => t.Id == id);

        // A nurse takes it, blocks it with a reason, and the reason is needed.
        await nurse.PostAsync($"/api/v1/tasks/{id}/claim");
        (await AllAsync(nurse, "/api/v1/tasks/mine")).ShouldContain(t => t.Id == id);
        await nurse.PostAsync($"/api/v1/tasks/{id}/start");
        using (var noReason = await nurse.SendRawAsync(HttpMethod.Post, $"/api/v1/tasks/{id}/block", new BlockTaskRequest(" ")))
        {
            noReason.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        await nurse.PostAsync($"/api/v1/tasks/{id}/block", new BlockTaskRequest("Waiting for the store to issue gauze"));
        (await nurse.GetAsync<TaskDetail>($"/api/v1/tasks/{id}")).Task.Status.ShouldBe(WorkItemStatus.Blocked);
        using (var blockedComplete = await nurse.SendRawAsync(HttpMethod.Post, $"/api/v1/tasks/{id}/complete", new CompleteTaskRequest(null)))
        {
            blockedComplete.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        }

        await nurse.PostAsync($"/api/v1/tasks/{id}/comments", new CommentTaskRequest("Gauze received at 3 pm"));
        await nurse.PostAsync($"/api/v1/tasks/{id}/start");
        await nurse.PostAsync($"/api/v1/tasks/{id}/complete", new CompleteTaskRequest("Restocked"));
        using (var again = await nurse.SendRawAsync(HttpMethod.Post, $"/api/v1/tasks/{id}/complete", new CompleteTaskRequest(null)))
        {
            again.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        }

        // Reopened, reassigned to the doctor by the supervisor, cancelled.
        await nurse.PostAsync($"/api/v1/tasks/{id}/reopen", new ReopenTaskRequest("Count was wrong", DateTimeOffset.UtcNow.AddHours(1)));
        await admin.PostAsync($"/api/v1/tasks/{id}/assign", new AssignTaskRequest(doctorId, null, null));
        (await AllAsync(doctor, "/api/v1/tasks/mine")).ShouldContain(t => t.Id == id);
        await doctor.PostAsync($"/api/v1/tasks/{id}/cancel", new CancelTaskRequest("Not needed after all"));

        var final = await admin.GetAsync<TaskDetail>($"/api/v1/tasks/{id}");
        final.Task.Status.ShouldBe(WorkItemStatus.Cancelled);
        final.Comments.Single().Text.ShouldBe("Gauze received at 3 pm");
        final.History.Select(h => h.Action).ShouldBe(
        [
            WorkItemAction.Created, WorkItemAction.Assigned, WorkItemAction.Started, WorkItemAction.Blocked, WorkItemAction.Resumed,
            WorkItemAction.Completed, WorkItemAction.Reopened, WorkItemAction.Assigned, WorkItemAction.Cancelled,
        ]);
        final.History.ShouldAllBe(h => h.At != default);
        final.History.First().ByUserId.ShouldNotBeNull();
    }

    [Fact]
    public async Task Nobody_reads_or_works_another_s_tasks_without_the_supervisor_permission()
    {
        var nurse = await server.SignInAsync(Users.Nurse);
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var nurseId = (await nurse.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("id").GetGuid();

        var id = await admin.PostAsync<Guid>("/api/v1/tasks", new CreateTaskRequest(
            "Check the crash cart", null, WorkItemPriority.Normal, nurseId, null, null, null, null));

        // The assignee sees it; another member of staff does not (not found, not even its existence), nor lists it.
        (await nurse.GetAsync<TaskDetail>($"/api/v1/tasks/{id}")).Task.Id.ShouldBe(id);
        foreach (var path in new[] { $"/api/v1/tasks/{id}" })
        {
            using var read = await pharmacist.SendRawAsync(HttpMethod.Get, path);
            read.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        (await AllAsync(pharmacist, "/api/v1/tasks/mine")).ShouldNotContain(t => t.Id == id);
        (await AllAsync(pharmacist, "/api/v1/tasks/queues")).ShouldNotContain(t => t.Id == id);
        using (var start = await pharmacist.SendRawAsync(HttpMethod.Post, $"/api/v1/tasks/{id}/start"))
        {
            start.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        using (var comment = await pharmacist.SendRawAsync(HttpMethod.Post, $"/api/v1/tasks/{id}/comments", new CommentTaskRequest("hello")))
        {
            comment.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        // The supervisor views are refused without tasks.manage, and so is assigning.
        foreach (var path in new[] { "/api/v1/tasks", $"/api/v1/tasks/tat?from=2026-01-01&to=2026-12-31", "/api/v1/tasks/source/patients.visit/x" })
        {
            using var response = await nurse.SendRawAsync(HttpMethod.Get, path);
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, path);
        }

        using (var assign = await nurse.SendRawAsync(HttpMethod.Post, $"/api/v1/tasks/{id}/assign", new AssignTaskRequest(nurseId, null, null)))
        {
            assign.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        // The supervisor sees it among everyone's.
        (await AllAsync(admin, "/api/v1/tasks")).ShouldContain(t => t.Id == id);

        // The assignee acts on their own task.
        await nurse.PostAsync($"/api/v1/tasks/{id}/complete", new CompleteTaskRequest(null));
    }

    [Fact]
    public async Task A_late_task_escalates_once_per_level_and_tells_the_right_people()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var nurse = await server.SignInAsync(Users.Nurse);
        var nurseId = (await nurse.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("id").GetGuid();
        var adminId = (await admin.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("id").GetGuid();
        var id = await admin.PostAsync<Guid>("/api/v1/tasks", new CreateTaskRequest(
            "Escalation probe", null, WorkItemPriority.Urgent, nurseId, null, null, null, DateTimeOffset.UtcNow.AddHours(1)));
        var nurseBefore = await NotificationsAsync(nurseId, id);
        var adminBefore = await NotificationsAsync(adminId, id);

        // Not late yet: nothing happens.
        await EscalateAsync();
        (await LevelAsync(id)).ShouldBe(0);

        // Late by a few minutes: level 1 tells the assignee and the supervisors, once however often the job runs.
        await SetDueAsync(id, DateTimeOffset.UtcNow.AddMinutes(-5));
        await EscalateAsync();
        await EscalateAsync();
        (await LevelAsync(id)).ShouldBe(1);
        (await NotificationsAsync(nurseId, id)).ShouldBe(nurseBefore + 1);
        (await NotificationsAsync(adminId, id)).ShouldBe(adminBefore + 1);

        // Late by more than the grace: level 2 tells the administrators, once.
        await SetDueAsync(id, DateTimeOffset.UtcNow.AddHours(-3));
        await EscalateAsync();
        await EscalateAsync();
        await EscalateAsync();
        (await LevelAsync(id)).ShouldBe(2);
        (await NotificationsAsync(adminId, id)).ShouldBe(adminBefore + 2);
        (await NotificationsAsync(nurseId, id)).ShouldBe(nurseBefore + 1);
        (await admin.GetAsync<TaskDetail>($"/api/v1/tasks/{id}")).History.Count(h => h.Action == WorkItemAction.Escalated).ShouldBe(2);

        // A finished task is never escalated.
        await nurse.PostAsync($"/api/v1/tasks/{id}/complete", new CompleteTaskRequest(null));
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));
        var summary = await admin.GetAsync<TatSummary>($"/api/v1/tasks/tat?from={today.AddDays(-1):yyyy-MM-dd}&to={today.AddDays(1):yyyy-MM-dd}&type=manual");
        var row = summary.Types.Single(t => t.TypeCode == TaskTypes.Manual);
        row.Count.ShouldBeGreaterThanOrEqualTo(1);
        row.Late.ShouldBeGreaterThanOrEqualTo(1);
        row.P90Minutes.ShouldBeGreaterThanOrEqualTo(row.MedianMinutes);
    }

    [Fact]
    public async Task Late_tasks_still_within_their_grace_do_not_hold_back_a_newer_late_task()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var nurse = await server.SignInAsync(Users.Nurse);
        var nurseId = (await nurse.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("id").GetGuid();
        var facilityId = (await admin.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("facilityId").GetGuid();
        await using var dayOfGrace = await GraceAsync(facilityId, minutes: 24 * 60);

        // A full batch of tasks told about at level 1, late by ten minutes and so a day from level 2; and, later than all of
        // them, a task late by a minute that nobody has been told about yet.
        var backlog = await LateTasksAsync(facilityId, TaskEscalationMonitor.BatchSize, late: TimeSpan.FromMinutes(10), level: 1);
        try
        {
            var id = await admin.PostAsync<Guid>("/api/v1/tasks", new CreateTaskRequest(
                "Escalation probe behind a backlog", null, WorkItemPriority.Urgent, nurseId, null, null, null, DateTimeOffset.UtcNow.AddHours(1)));
            await SetDueAsync(id, DateTimeOffset.UtcNow.AddMinutes(-1));

            // The newer task is raised (within a few runs, should other tests have left older late tasks due a level), and the
            // backlog waits out its grace at level 1.
            for (var run = 0; run < 3 && await LevelAsync(id) == 0; run++)
            {
                await EscalateAsync();
            }

            (await LevelAsync(id)).ShouldBe(1, "a backlog waiting for level 2 must not keep a late task from level 1");
            await using var scope = server.Services.CreateAsyncScope();
            (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<WorkItem>().IgnoreQueryFilters()
                .CountAsync(t => backlog.Contains(t.Id) && t.EscalationLevel == 1, Ct)).ShouldBe(backlog.Count);
            await nurse.PostAsync($"/api/v1/tasks/{id}/complete", new CompleteTaskRequest(null));
        }
        finally
        {
            await CloseAsync(backlog);
        }
    }

    [Fact]
    public async Task A_discharge_revoked_and_initiated_again_reopens_its_task_and_a_late_copy_of_an_initiation_changes_nothing()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var nurse = await server.SignInAsync(Users.Nurse);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var patient = await RegisterAsync(frontOffice);
        var admission = await AbdmExportTests.AdmitAsync(server, patient.Id);
        var discharge = $"/api/v1/inpatient/admissions/{admission.Id}/discharge";
        var reference = admission.Id.ToString("D");

        // Initiated: "Complete the discharge" waits in the nurses' queue. Revoked: it is cancelled, and a late copy of the
        // initiation opens nothing while the patient stays.
        var first = await nurse.PostAsync<DischargeResult>($"{discharge}/initiate", new InitiateDischargeRequest(server.Today, "Discharge advised on the ward round"));
        var firstAt = first.DischargeInitiatedAt.ShouldNotBeNull();
        var task = await DischargeTaskAsync(admin, reference);
        task.Status.ShouldBe(WorkItemStatus.Open);
        await nurse.PostAsync<DischargeResult>($"{discharge}/revoke", new RevokeDischargeRequest("Fever spiked on the evening round"));
        await ReplayAsync(new DischargeInitiated(admission.Id, patient.Id, firstAt));
        (await DischargeTaskAsync(admin, reference)).Status.ShouldBe(WorkItemStatus.Cancelled);

        // Initiated again: the same task reopens, due afresh and not escalated, back in the nurses' queue. It stays one task per admission.
        var again = await nurse.PostAsync<DischargeResult>($"{discharge}/initiate", new InitiateDischargeRequest(server.Today, "Fever settled"));
        var againAt = again.DischargeInitiatedAt.ShouldNotBeNull();
        var reopened = await admin.GetAsync<TaskDetail>($"/api/v1/tasks/{task.Id}");
        (reopened.Task.Status, reopened.Task.EscalationLevel, reopened.CancelReason).ShouldBe((WorkItemStatus.Open, 0, null));
        reopened.Task.DueAt.ShouldNotBeNull().ShouldBeGreaterThan(againAt);
        reopened.History.Where(h => h.Action == WorkItemAction.Reopened).ShouldHaveSingleItem().Detail.ShouldBe(DischargeInitiatedTaskHandler.InitiatedAgain);
        (await AdmissionJourney(admin, reference)).Steps.Count(s => s.TypeCode == TaskTypes.IpDischarge).ShouldBe(1);
        (await AllAsync(nurse, "/api/v1/tasks/queues")).ShouldContain(t => t.Id == task.Id);

        // Late copies of either initiation change nothing: not while the task is open, nor once the nurse has done it.
        await ReplayAsync(new DischargeInitiated(admission.Id, patient.Id, firstAt));
        await nurse.PostAsync($"/api/v1/tasks/{task.Id}/complete", new CompleteTaskRequest(null));
        await ReplayAsync(new DischargeInitiated(admission.Id, patient.Id, againAt));
        var done = await admin.GetAsync<TaskDetail>($"/api/v1/tasks/{task.Id}");
        done.Task.Status.ShouldBe(WorkItemStatus.Done);
        done.History.Count(h => h.Action == WorkItemAction.Reopened).ShouldBe(1);

        // The bed goes back for the tests that follow.
        await nurse.PostAsync<DischargeResult>($"{discharge}/revoke", new RevokeDischargeRequest("The test is over"));
        await AbdmExportTests.CancelAdmissionAsync(server, admission);
    }

    // ---------------------------------------------------------------- helpers

    private async Task<PatientCreated> RegisterAsync(ApiClient frontOffice) =>
        (await FrontOfficeTestKit.RegisterAsync(frontOffice, TestPatients.FirstName("Task"))).Patient;

    /// <summary>
    /// Every task a list holds, read page by page. The integration tests share one database, so a role's queue also holds
    /// the open tasks the other tests left: each out-patient visit opens its vital signs for the nurses. A task opened
    /// just now, and due last, can be several pages past the first. A list that changes while it is read is read again.
    /// </summary>
    private static async Task<List<TaskListItem>> AllAsync(ApiClient api, string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            List<TaskListItem> all = [];
            long? total = null;
            var unchanged = true;
            for (var page = 1; ; page++)
            {
                var result = await api.GetAsync<PagedResult<TaskListItem>>($"{path}?page={page}&pageSize={PageRequest.MaxPageSize}");
                unchanged &= (total ??= result.TotalCount) == result.TotalCount;
                all.AddRange(result.Items);
                if (page >= result.TotalPages)
                {
                    break;
                }
            }

            if (unchanged || attempt == 3)
            {
                return all;
            }
        }
    }

    private static Task<SourceJourney> Journey(ApiClient admin, string reference) =>
        admin.GetAsync<SourceJourney>($"/api/v1/tasks/source/{TaskTypes.VisitSource}/{reference}");

    private static async Task<JourneyStep> StepAsync(ApiClient admin, string reference, string typeCode) =>
        (await Journey(admin, reference)).Steps.Single(s => s.TypeCode == typeCode);

    private static Task<SourceJourney> AdmissionJourney(ApiClient admin, string reference) =>
        admin.GetAsync<SourceJourney>($"/api/v1/tasks/source/{TaskTypes.AdmissionSource}/{reference}");

    private static async Task<JourneyStep> DischargeTaskAsync(ApiClient admin, string reference) =>
        (await AdmissionJourney(admin, reference)).Steps.Single(s => s.TypeCode == TaskTypes.IpDischarge);

    /// <summary>Open tasks of the facility's, late by <paramref name="late"/> and raised to <paramref name="level"/>, written straight to the database.</summary>
    private async Task<List<Guid>> LateTasksAsync(Guid facilityId, int count, TimeSpan late, int level)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var now = DateTimeOffset.UtcNow;
        var items = Enumerable.Range(0, count).Select(i => new WorkItem
        {
            FacilityId = facilityId,
            Title = "Escalation backlog",
            Status = WorkItemStatus.Open,
            Origin = WorkItemOrigin.Manual,
            AssigneeRole = "Nurse",
            OpenedAt = now - late - TimeSpan.FromHours(1),
            DueAt = now - late - TimeSpan.FromSeconds(i),
            EscalationLevel = level,
            EscalatedAt = level > 0 ? now - late : null,
        }).ToList();
        db.AddRange(items);
        await db.SaveChangesAsync(Ct);
        return [.. items.Select(t => t.Id)];
    }

    /// <summary>Tasks written for a test closed, so no later run of the escalation finds them.</summary>
    private async Task CloseAsync(List<Guid> ids)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var now = DateTimeOffset.UtcNow;
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<WorkItem>().IgnoreQueryFilters()
            .Where(t => ids.Contains(t.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, WorkItemStatus.Done).SetProperty(t => t.CompletedAt, now), Ct);
    }

    /// <summary>The facility's grace before level 2 set to <paramref name="minutes"/>, and removed afterwards.</summary>
    private async Task<IAsyncDisposable> GraceAsync(Guid facilityId, int minutes)
    {
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ISettingsService>().SetAsync(TaskSettings.Level2Key, minutes, facilityId, cancellationToken: Ct);
        }

        return new Restore(async () =>
        {
            await using var scope = server.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ISettingsService>().RemoveAsync(TaskSettings.Level2Key, facilityId, Ct);
        });
    }

    private static string Letters(int count) => new(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))).ToArray());

    /// <summary>An event delivered to the handlers a second time, as a retry or a restore would.</summary>
    private async Task ReplayAsync(IDomainEvent domainEvent)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<DomainEventDispatcher>().DispatchAsync(domainEvent, Ct);
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().SaveChangesAsync(Ct);
    }

    private async Task EscalateAsync()
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TaskEscalationMonitor>().EscalateOverdueAsync(Ct);
    }

    private async Task SetDueAsync(Guid id, DateTimeOffset due)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var item = await db.Set<WorkItem>().IgnoreQueryFilters().SingleAsync(t => t.Id == id, Ct);
        item.DueAt = due;
        await db.SaveChangesAsync(Ct);
    }

    private async Task<int> LevelAsync(Guid id)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<WorkItem>().IgnoreQueryFilters()
            .Where(t => t.Id == id).Select(t => t.EscalationLevel).SingleAsync(Ct);
    }

    private async Task<int> NotificationsAsync(Guid userId, Guid taskId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<UserNotification>().IgnoreQueryFilters()
            .CountAsync(n => n.UserId == userId && n.Category == "tasks" && n.Link!.Contains(taskId.ToString()), Ct);
    }

    private sealed class Restore(Func<Task> restore) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await restore();
    }
}
