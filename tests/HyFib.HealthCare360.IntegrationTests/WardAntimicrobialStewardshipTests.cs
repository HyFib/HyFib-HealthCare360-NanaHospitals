using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain.Stewardship;
using HyFib.HealthCare360.Modules.Clinical.Features.Prescriptions;
using HyFib.HealthCare360.Modules.Clinical.Features.Stewardship;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Inpatient.Features.Mar;
using HyFib.HealthCare360.Modules.Inpatient.Features.Masters;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Inpatient;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Items;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Receipts;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stores;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Vendors;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Server.Persistence.Migrations;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DoseFrequency = HyFib.HealthCare360.Modules.Clinical.Domain.DoseFrequency;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Antimicrobial stewardship for a ward medication order. A ward doctor orders meropenem on the MAR for an in-patient: the
/// same request a prescription line of it raises waits in the stewardship queue, marked as a ward order, and the order
/// shows it. Its first doses go (pharmacy issue, charting); a day on, still pending, the pharmacy issues no more and the
/// nurses chart no dose of it, with the stewardship reason, however the dose is dated (an extra dose is judged when it is
/// recorded as given, even one put on the chart for later); once the team approves it both go again, while the approval is
/// in force. A rejected one is refused at once. The refusals hold by patient and antibiotic too: an issue with no ward
/// order, a line the pharmacy made on the chart, a dose with no order. Re-ordering does not start the 24 hours again, but a
/// request withdrawn when its order stopped, its prescription was cancelled or the stay ended, or one of another stay or
/// older than 7 days, takes nothing away from a new one. A merge of duplicate records takes the requests along. Other
/// medicines (an Access antibiotic, paracetamol) are charted as they always were. Doses are read from the database and put
/// near now, and a request is aged by moving its own time back (never an order's creation, which the database keeps), so
/// none of it depends on the time of day.
/// </summary>
public sealed class WardAntimicrobialStewardshipTests(HospitalServer server)
{
    private const string Ams = "/api/v1/ams";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_ward_order_of_meropenem_raises_the_request_and_is_refused_after_24_hours_pending_and_allowed_once_approved()
    {
        var (store, storeKeeper) = await PharmacyAsync();
        var meropenem = await MeropenemAsync(storeKeeper);
        await ReceiveAsync(storeKeeper, store, meropenem, 40m);
        var (doctor, nurse, pharmacist, patientId, admission) = await WardAsync();
        var microbiologist = await server.SignInAsync(HospitalServer.Users.Pathologist);

        // The doctor's own order on the ward chart: the request is raised with it, in the stewardship queue, as a ward order.
        var order = await OrderAsync(doctor, admission.Id, meropenem);
        var request = order.Stewardship.ShouldNotBeNull();
        (request.Antimicrobial, request.Group, request.Status, request.ApprovalOverdue).ShouldBe(("Meropenem", "Watch", "Pending", false));
        var approval = (await microbiologist.GetAsync<List<AntimicrobialApprovalDto>>($"{Ams}/approvals?queue=Pending")).Single(a => a.Id == request.ApprovalId);
        (approval.WardOrder, approval.Inpatient, approval.PatientId, approval.Status).ShouldBe((true, true, patientId, ApprovalStatus.Pending));
        (await nurse.GetAsync<List<MedicationOrderDto>>($"/api/v1/nursing/admissions/{admission.Id}/medication-orders")).Single().Stewardship!.ApprovalId
            .ShouldBe(approval.Id);

        // The prescriber justifies it; the first doses go: the pharmacy issues, and a nurse charts a dose.
        approval = await doctor.PostAsync<AntimicrobialApprovalDto>($"{Ams}/approvals/{approval.Id}/justification",
            new JustifyRequest(InfectionSite.Respiratory, "Hospital-acquired pneumonia; ESBL colonisation", Empirical: true, CultureSent: true, approval.Version));
        (await IssueAsync(pharmacist, store, patientId, admission, meropenem)).ShouldBeNull("the first doses go without approval");
        var doses = await DueDosesAsync(nurse, admission.Id, order.Id);
        (await nurse.PostAsync<MarEntryDto>($"/api/v1/nursing/mar/{doses[0].Id}/record", Given(doses[0]))).Status.ShouldBe(MarStatus.Given);

        // A day on, still unapproved: no more is issued and no dose is charted, whether scheduled or an extra one.
        await BackdateAsync(approval.Id, TimeSpan.FromHours(25));
        (await IssueAsync(pharmacist, store, patientId, admission, meropenem)).ShouldBe("ams.approval_required");
        (await RecordRefusalAsync(nurse, doses[1])).ShouldBe("ams.approval_required");
        (await ExtraDoseRefusalAsync(nurse, admission.Id, order.Id)).ShouldBe("ams.approval_required");
        (await nurse.GetAsync<List<MedicationOrderDto>>($"/api/v1/nursing/admissions/{admission.Id}/medication-orders")).Single().Stewardship!.ApprovalOverdue
            .ShouldBeTrue();
        (await nurse.GetAsync<List<MarEntryDto>>($"/api/v1/nursing/admissions/{admission.Id}/mar")).Single(e => e.Id == doses[1].Id).HeldBecause
            .ShouldBe("ams.approval_required", "the chart shows the hold, so the nurse does not learn it from a refusal");

        // The microbiologist approves it: the pharmacy issues and the nurse charts again.
        var overdue = (await microbiologist.GetAsync<List<AntimicrobialApprovalDto>>($"{Ams}/approvals?queue=Pending")).Single(a => a.Id == approval.Id);
        var approved = await microbiologist.PostAsync<AntimicrobialApprovalDto>($"{Ams}/approvals/{approval.Id}/decision",
            new DecideRequest(true, 5, "Approved pending culture", overdue.Version));
        approved.Status.ShouldBe(ApprovalStatus.Approved);
        (await IssueAsync(pharmacist, store, patientId, admission, meropenem)).ShouldBeNull();
        (await nurse.PostAsync<MarEntryDto>($"/api/v1/nursing/mar/{doses[1].Id}/record", Given(doses[1]))).Status.ShouldBe(MarStatus.Given);
        (await nurse.GetAsync<List<MedicationOrderDto>>($"/api/v1/nursing/admissions/{admission.Id}/medication-orders")).Single().Stewardship!.Status
            .ShouldBe("Approved");
    }

    [Fact]
    public async Task A_rejected_ward_order_is_refused_at_issue_and_at_charting_at_once()
    {
        var (store, storeKeeper) = await PharmacyAsync();
        var meropenem = await MeropenemAsync(storeKeeper);
        await ReceiveAsync(storeKeeper, store, meropenem, 40m);
        var (doctor, nurse, pharmacist, patientId, admission) = await WardAsync();
        var microbiologist = await server.SignInAsync(HospitalServer.Users.Pathologist);

        var order = await OrderAsync(doctor, admission.Id, meropenem);
        var pending = (await microbiologist.GetAsync<List<AntimicrobialApprovalDto>>($"{Ams}/approvals?queue=Pending")).Single(a => a.Id == order.Stewardship!.ApprovalId);
        var rejected = await microbiologist.PostAsync<AntimicrobialApprovalDto>($"{Ams}/approvals/{pending.Id}/decision",
            new DecideRequest(false, null, "ESBL not suspected; ceftriaxone instead", pending.Version));
        rejected.Status.ShouldBe(ApprovalStatus.Rejected);

        (await IssueAsync(pharmacist, store, patientId, admission, meropenem)).ShouldBe("ams.approval_required");
        var dose = (await DueDosesAsync(nurse, admission.Id, order.Id))[0];
        (await RecordRefusalAsync(nurse, dose)).ShouldBe("ams.approval_required");
        (await ExtraDoseRefusalAsync(nurse, admission.Id, order.Id)).ShouldBe("ams.approval_required");
        (await nurse.GetAsync<List<MedicationOrderDto>>($"/api/v1/nursing/admissions/{admission.Id}/medication-orders")).Single().Stewardship!.Status
            .ShouldBe("Rejected");
    }

    [Fact]
    public async Task A_ward_order_of_an_access_antibiotic_raises_no_request_and_its_doses_go()
    {
        // Amoxicillin from the drug master (Schedule H, neither controlled nor high-alert, so no dose of it is witnessed).
        var (doctor, nurse, _, _, admission) = await WardAsync();
        var amoxicillin = await WardDrugAsync(doctor, "DRG-AMOX500");
        var order = await OrderDrugAsync(doctor, admission.Id, amoxicillin, "500 mg", "Oral");

        order.Stewardship.ShouldBeNull("amoxicillin is an Access antibiotic, not on the restricted list");
        var doses = await DueDosesAsync(nurse, admission.Id, order.Id);
        (await nurse.PostAsync<MarEntryDto>($"/api/v1/nursing/mar/{doses[0].Id}/record", Given(doses[0]))).Status.ShouldBe(MarStatus.Given);
        // An extra dose keeps off the round's own dose just given (SRS revision 2.7), so it is charted as given ten hours before.
        (await ExtraDoseRefusalAsync(nurse, admission.Id, order.Id, DateTimeOffset.UtcNow.AddHours(-10), dose: "500 mg")).ShouldBeNull();

        // Given early in the round and charted with its true time: more than the grace period before its slot is refused, as for
        // every medicine (medication-safety-6; SRS revision 2.5); within it, the dose goes.
        var later = await MoveDoseAsync(nurse, admission.Id, doses[1].Id, DateTimeOffset.UtcNow.AddMinutes(45));
        (await RecordAsync(nurse, later, DateTimeOffset.UtcNow)).Code.ShouldBe("mar.too_early");
        var soon = await MoveDoseAsync(nurse, admission.Id, doses[1].Id, DateTimeOffset.UtcNow.AddMinutes(20));
        (await RecordAsync(nurse, soon, DateTimeOffset.UtcNow)).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_medicine_stewardship_does_not_cover_is_charted_early_only_within_the_grace_period_and_back_entered_from_paper_as_before()
    {
        var (doctor, nurse, _, _, admission) = await WardAsync();
        var paracetamol = await WardDrugAsync(doctor, "DRG-PCM650");
        var order = await OrderDrugAsync(doctor, admission.Id, paracetamol, "650 mg", "Oral");
        order.Stewardship.ShouldBeNull();

        // A dose given early in a round and charted with its true time: more than the grace period before its slot it is refused,
        // as a restricted antibiotic's is (medication-safety-6; SRS revision 2.5); within it, it is charted.
        var doses = await DueDosesAsync(nurse, admission.Id, order.Id);
        var later = await MoveDoseAsync(nurse, admission.Id, doses[0].Id, DateTimeOffset.UtcNow.AddMinutes(45));
        (await RecordAsync(nurse, later, DateTimeOffset.UtcNow)).Code.ShouldBe("mar.too_early");
        var soon = await MoveDoseAsync(nurse, admission.Id, doses[0].Id, DateTimeOffset.UtcNow.AddMinutes(20));
        (await RecordAsync(nurse, soon, DateTimeOffset.UtcNow)).Status.ShouldBe(HttpStatusCode.OK);

        // After a downtime the order is entered, then a dose given on paper eight hours ago, before the order was entered: put on
        // the chart for later at the paper's time, then recorded as given then (the staff app's "given earlier"). It is judged at
        // that time, and keeps off the round's dose just given as an extra dose does (SRS revision 2.7), as eight hours does.
        var paper = DateTimeOffset.UtcNow.AddHours(-8);
        var backEntered = await ForLaterAsync(nurse, admission.Id, order.Id, null, paper, "650 mg");
        (await RecordAsync(nurse, backEntered, paper)).Status.ShouldBe(HttpStatusCode.OK, "downtime back-entry is unchanged");
        (await DosesAsync(order.Id)).Single(d => d.Id == backEntered.Id).AdministeredAt.ShouldNotBeNull().ShouldBe(paper, TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task A_dose_cannot_be_dated_back_once_the_24_hours_are_over_not_even_through_an_extra_dose_put_on_the_chart_for_later()
    {
        var (_, storeKeeper) = await PharmacyAsync();
        var meropenem = await MeropenemAsync(storeKeeper);
        var (doctor, nurse, _, _, admission) = await WardAsync();

        // Ordered now; the nurse puts an extra dose on the chart 'for later' 20 hours back, against the order and typed in.
        var order = await OrderAsync(doctor, admission.Id, meropenem);
        var doses = await DueDosesAsync(nurse, admission.Id, order.Id);
        var twentyHoursAgo = DateTimeOffset.UtcNow.AddHours(-20);
        var forLater = await ForLaterAsync(nurse, admission.Id, order.Id, null, twentyHoursAgo);
        var typedForLater = await ForLaterAsync(nurse, admission.Id, null, "Inj. Meropenem 1 g", twentyHoursAgo);

        // A day passes for the request, still unapproved: its first 24 hours ended an hour ago.
        await BackdateAsync(order.Stewardship!.ApprovalId, TimeSpan.FromHours(25));

        // Recorded as given 20 hours ago, inside the 24 hours: judged now, when it is recorded, and refused.
        (await RecordAsync(nurse, forLater, twentyHoursAgo)).Code.ShouldBe("ams.approval_required");
        (await RecordAsync(nurse, typedForLater, twentyHoursAgo)).Code.ShouldBe("ams.approval_required");
        (await ExtraDoseRefusalAsync(nurse, admission.Id, order.Id, twentyHoursAgo)).ShouldBe("ams.approval_required");
        (await RecordAsync(nurse, doses[0], null)).Code.ShouldBe("ams.approval_required");
        (await DosesAsync(order.Id)).Single(d => d.Id == forLater.Id).Status.ShouldBe(MarStatus.Due, "nothing was charted");
    }

    [Fact]
    public async Task Once_rejected_no_dose_is_dated_before_the_decision_through_an_extra_dose_but_a_slot_given_before_it_is_recorded()
    {
        var (_, storeKeeper) = await PharmacyAsync();
        var meropenem = await MeropenemAsync(storeKeeper);
        var (doctor, nurse, _, _, admission) = await WardAsync();
        var microbiologist = await server.SignInAsync(HospitalServer.Users.Pathologist);

        var order = await OrderAsync(doctor, admission.Id, meropenem);
        var doses = await DueDosesAsync(nurse, admission.Id, order.Id);
        var twentyHoursAgo = DateTimeOffset.UtcNow.AddHours(-20);
        var forLater = await ForLaterAsync(nurse, admission.Id, order.Id, null, twentyHoursAgo);

        var pending = await ApprovalAsync(microbiologist, order.Stewardship!.ApprovalId);
        (await microbiologist.PostAsync<AntimicrobialApprovalDto>($"{Ams}/approvals/{pending.Id}/decision",
            new DecideRequest(false, null, "ESBL not suspected; ceftriaxone instead", pending.Version))).Status.ShouldBe(ApprovalStatus.Rejected);

        // The extra dose put on the chart for 20 hours ago, before the decision, is judged now: refused. So is a slot recorded now.
        (await RecordAsync(nurse, forLater, twentyHoursAgo)).Code.ShouldBe("ams.approval_required");
        (await RecordAsync(nurse, doses[1], null)).Code.ShouldBe("ams.approval_required");

        // A slot the chart made, given between the order and the decision, is still recorded with its time: the chart records
        // what was done (the slot keeps the later of the time given and its own time less the grace period).
        var (ordered, decided) = (await OrderCreatedAtAsync(order.Id), (await ApprovalAsync(microbiologist, pending.Id)).DecidedAt!.Value);
        var between = ordered + ((decided - ordered) / 2);
        var slot = await MoveDoseAsync(nurse, admission.Id, doses[0].Id, between);
        (await RecordAsync(nurse, slot, between)).Status.ShouldBe(HttpStatusCode.OK, "given before the team rejected it");
    }

    [Fact]
    public async Task A_restricted_antibiotic_is_not_issued_without_an_order_nor_after_a_rejected_order_is_stopped_and_all_goes_once_approved()
    {
        var (store, storeKeeper) = await PharmacyAsync();
        var meropenem = await MeropenemAsync(storeKeeper);
        await ReceiveAsync(storeKeeper, store, meropenem, 40m);
        var (doctor, nurse, pharmacist, patientId, admission) = await WardAsync();
        var microbiologist = await server.SignInAsync(HospitalServer.Users.Pathologist);

        // No order on the chart, and no request: a direct issue (or an indent's issue) of meropenem is refused.
        (await IssueAsync(pharmacist, store, patientId, admission, meropenem)).ShouldBe("ams.approval_required");

        // A line the pharmacy made on the chart (here as an older issue left it) gives no dose without a request: an SOS dose,
        // or a dose of the drug typed in with no order, is refused.
        var pharmacyLine = await PharmacyLineAsync(admission.Id, meropenem);
        (await ExtraDoseRefusalAsync(nurse, admission.Id, pharmacyLine)).ShouldBe("ams.approval_required");
        (await TypedDoseRefusalAsync(nurse, admission.Id, "Inj. Meropenem 1 g")).ShouldBe("ams.approval_required");
        (await nurse.GetAsync<List<MedicationOrderDto>>($"/api/v1/nursing/admissions/{admission.Id}/medication-orders")).Single(o => o.Id == pharmacyLine).Stewardship
            .ShouldBeNull("there is no request for it yet");

        // The doctor orders it and the team rejects it; then the doctor stops the order. The issue is still refused: the patient
        // has no approval for it, with no active ward order to ask about.
        var order = await OrderAsync(doctor, admission.Id, meropenem);
        var pending = (await microbiologist.GetAsync<List<AntimicrobialApprovalDto>>($"{Ams}/approvals?queue=Pending")).Single(a => a.Id == order.Stewardship!.ApprovalId);
        await microbiologist.PostAsync<AntimicrobialApprovalDto>($"{Ams}/approvals/{pending.Id}/decision",
            new DecideRequest(false, null, "ESBL not suspected; ceftriaxone instead", pending.Version));
        await doctor.PostAsync<MedicationOrderDto>($"/api/v1/nursing/medication-orders/{order.Id}/stop", new StopMedicationOrderRequest("Rejected by stewardship"));
        (await IssueAsync(pharmacist, store, patientId, admission, meropenem)).ShouldBe("ams.approval_required");
        (await ExtraDoseRefusalAsync(nurse, admission.Id, pharmacyLine)).ShouldBe("ams.approval_required");
        var covered = (await nurse.GetAsync<List<MedicationOrderDto>>($"/api/v1/nursing/admissions/{admission.Id}/medication-orders?activeOnly=false"))
            .Single(o => o.Id == pharmacyLine);
        covered.Stewardship!.Status.ShouldBe("Rejected", "the pharmacy line shows the patient's request for the antibiotic");

        // A new order and the team's approval: the issue, the SOS dose against the pharmacy line, all go.
        var again = await OrderAsync(doctor, admission.Id, meropenem);
        var second = (await microbiologist.GetAsync<List<AntimicrobialApprovalDto>>($"{Ams}/approvals?queue=Pending")).Single(a => a.Id == again.Stewardship!.ApprovalId);
        (await microbiologist.PostAsync<AntimicrobialApprovalDto>($"{Ams}/approvals/{second.Id}/decision",
            new DecideRequest(true, 5, "Approved on the new culture", second.Version))).Status.ShouldBe(ApprovalStatus.Approved);
        (await IssueAsync(pharmacist, store, patientId, admission, meropenem)).ShouldBeNull();
        (await ExtraDoseRefusalAsync(nurse, admission.Id, pharmacyLine)).ShouldBeNull();
    }

    [Fact]
    public async Task Re_ordering_after_a_rejection_has_no_first_dose_window_and_a_second_order_keeps_the_first_ones_24_hours()
    {
        var (store, storeKeeper) = await PharmacyAsync();
        var meropenem = await MeropenemAsync(storeKeeper);
        await ReceiveAsync(storeKeeper, store, meropenem, 40m);
        var (doctor, nurse, pharmacist, patientId, admission) = await WardAsync();
        var microbiologist = await server.SignInAsync(HospitalServer.Users.Pathologist);

        // Rejected and stopped, then ordered again: nothing goes before the team approves the new request.
        var first = await OrderAsync(doctor, admission.Id, meropenem);
        var pending = (await microbiologist.GetAsync<List<AntimicrobialApprovalDto>>($"{Ams}/approvals?queue=Pending")).Single(a => a.Id == first.Stewardship!.ApprovalId);
        await microbiologist.PostAsync<AntimicrobialApprovalDto>($"{Ams}/approvals/{pending.Id}/decision",
            new DecideRequest(false, null, "Use ceftriaxone", pending.Version));
        await doctor.PostAsync<MedicationOrderDto>($"/api/v1/nursing/medication-orders/{first.Id}/stop", new StopMedicationOrderRequest("Rejected by stewardship"));
        var again = await OrderAsync(doctor, admission.Id, meropenem);
        again.Stewardship!.ApprovalOverdue.ShouldBeTrue("a new request within 7 days of a rejection starts with no first-dose window");
        (await IssueAsync(pharmacist, store, patientId, admission, meropenem)).ShouldBe("ams.approval_required");
        var dose = (await DueDosesAsync(nurse, admission.Id, again.Id))[0];
        (await RecordRefusalAsync(nurse, dose)).ShouldBe("ams.approval_required");

        // A second order alongside a pending one runs from the earliest request's 24 hours, not from its own.
        var (doctor2, _, _, _, admission2) = await WardAsync();
        var one = await OrderAsync(doctor2, admission2.Id, meropenem);
        await BackdateAsync(one.Stewardship!.ApprovalId, TimeSpan.FromHours(20));
        var alongside = await OrderAsync(doctor2, admission2.Id, meropenem);
        var firstDue = (await doctor2.GetAsync<List<MedicationOrderDto>>($"/api/v1/nursing/admissions/{admission2.Id}/medication-orders")).Single(o => o.Id == one.Id)
            .Stewardship!.ApprovalDueBy;
        alongside.Stewardship!.ApprovalDueBy.ShouldBe(firstDue, "the 24 hours are not started again by writing another order");
    }

    [Fact]
    public async Task An_approval_whose_days_are_over_covers_no_more_doses_nor_issues()
    {
        var (store, storeKeeper) = await PharmacyAsync();
        var meropenem = await MeropenemAsync(storeKeeper);
        await ReceiveAsync(storeKeeper, store, meropenem, 10m);
        var (doctor, nurse, pharmacist, patientId, admission) = await WardAsync();
        var microbiologist = await server.SignInAsync(HospitalServer.Users.Pathologist);

        var order = await OrderAsync(doctor, admission.Id, meropenem);
        var pending = await ApprovalAsync(microbiologist, order.Stewardship!.ApprovalId);
        await microbiologist.PostAsync<AntimicrobialApprovalDto>($"{Ams}/approvals/{pending.Id}/decision", new DecideRequest(true, 2, "Two days, then review", pending.Version));
        var doses = await DueDosesAsync(nurse, admission.Id, order.Id);
        (await nurse.PostAsync<MarEntryDto>($"/api/v1/nursing/mar/{doses[0].Id}/record", Given(doses[0]))).Status.ShouldBe(MarStatus.Given, "approved, in force");

        // Three days on, the two days approved are over: the chart refuses a dose as the pharmacy refuses an issue, and says so.
        await AgeDecisionAsync(pending.Id, TimeSpan.FromDays(3));
        (await RecordRefusalAsync(nurse, doses[1])).ShouldBe("ams.approval_required");
        (await IssueAsync(pharmacist, store, patientId, admission, meropenem)).ShouldBe("ams.approval_required");
        var shown = (await nurse.GetAsync<List<MedicationOrderDto>>($"/api/v1/nursing/admissions/{admission.Id}/medication-orders")).Single().Stewardship!;
        shown.Status.ShouldBe("Approved");
        shown.DoseRefusal.ShouldNotBeNull().ShouldContain("they are over");
    }

    [Fact]
    public async Task An_approval_from_an_earlier_stay_covers_nothing_in_the_next_one_even_within_its_days()
    {
        var (store, storeKeeper) = await PharmacyAsync();
        var meropenem = await MeropenemAsync(storeKeeper);
        await ReceiveAsync(storeKeeper, store, meropenem, 10m);
        var (doctor, nurse, pharmacist, patientId, first) = await WardAsync();
        var microbiologist = await server.SignInAsync(HospitalServer.Users.Pathologist);

        // Approved for seven days in the first stay, which then ends within them (the approval stays approved: only pending
        // requests are withdrawn when a stay ends).
        var order = await OrderAsync(doctor, first.Id, meropenem);
        var pending = await ApprovalAsync(microbiologist, order.Stewardship!.ApprovalId);
        await microbiologist.PostAsync<AntimicrobialApprovalDto>($"{Ams}/approvals/{pending.Id}/decision", new DecideRequest(true, 7, "Seven days for HAP", pending.Version));
        (await IssueAsync(pharmacist, store, patientId, first, meropenem)).ShouldBeNull("approved, in force");
        await server.AbscondAsync(nurse, first.Id, "Not in the ward at the 6 pm round; security informed.");
        await DischargeStays.CleanBedAsync(nurse, first.Id);
        (await ApprovalAsync(microbiologist, pending.Id)).Status.ShouldBe(ApprovalStatus.Approved);

        // Readmitted within the seven days: the earlier stay's approval covers no issue, no dose typed in with no order, and no
        // dose of a line the pharmacy made on the new chart; the chart shows no request for that line.
        var second = await AdmitAsync(patientId);
        (await IssueAsync(pharmacist, store, patientId, second, meropenem)).ShouldBe("ams.approval_required");
        (await TypedDoseRefusalAsync(nurse, second.Id, "Inj. Meropenem 1 g")).ShouldBe("ams.approval_required");
        var pharmacyLine = await PharmacyLineAsync(second.Id, meropenem);
        (await ExtraDoseRefusalAsync(nurse, second.Id, pharmacyLine)).ShouldBe("ams.approval_required");
        (await nurse.GetAsync<List<MedicationOrderDto>>($"/api/v1/nursing/admissions/{second.Id}/medication-orders")).Single(o => o.Id == pharmacyLine).Stewardship
            .ShouldBeNull("the request of the earlier stay is not this stay's");

        // The doctor orders it in this stay: a request of its own, with its own first 24 hours, so the first doses go.
        var request = (await OrderAsync(doctor, second.Id, meropenem)).Stewardship.ShouldNotBeNull();
        (request.Status, request.ApprovalOverdue).ShouldBe(("Pending", false));
        request.ApprovalId.ShouldNotBe(pending.Id);
        (await IssueAsync(pharmacist, store, patientId, second, meropenem)).ShouldBeNull("the new order's first doses");
    }

    [Fact]
    public async Task A_rejection_under_way_is_waited_for_and_the_ward_issue_behind_it_is_refused()
    {
        var (store, storeKeeper) = await PharmacyAsync();
        var meropenem = await MeropenemAsync(storeKeeper);
        await ReceiveAsync(storeKeeper, store, meropenem, 10m);
        var (doctor, _, pharmacist, patientId, admission) = await WardAsync();
        var microbiologist = await server.SignInAsync(HospitalServer.Users.Pathologist);

        // Ordered and waiting for the team: its first 24 hours run, so a vial would go. The team's rejection is being saved when
        // the pharmacy issues: the issue waits for it on the request's row, then reads it, and is refused.
        var order = await OrderAsync(doctor, admission.Id, meropenem);
        var pending = await ApprovalAsync(microbiologist, order.Stewardship!.ApprovalId);
        var (rejected, issued) = await InTurnAsync(pending.Id,
            () => microbiologist.SendRawAsync(HttpMethod.Post, $"{Ams}/approvals/{pending.Id}/decision",
                new DecideRequest(false, null, "ESBL not suspected; ceftriaxone instead", pending.Version)),
            () => IssueRawAsync(pharmacist, store, patientId, admission, meropenem));

        using (rejected)
        using (issued)
        {
            rejected.StatusCode.ShouldBe(HttpStatusCode.OK, await rejected.Content.ReadAsStringAsync(Ct));
            (await ProblemCodeAsync(issued)).ShouldBe("ams.approval_required");
        }

        (await IssuedAtAsync(patientId)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_rejection_under_way_is_waited_for_and_the_dose_charted_behind_it_is_refused()
    {
        var (_, storeKeeper) = await PharmacyAsync();
        var meropenem = await MeropenemAsync(storeKeeper);
        var (doctor, nurse, _, _, admission) = await WardAsync();
        var microbiologist = await server.SignInAsync(HospitalServer.Users.Pathologist);

        // Ordered and waiting for the team: its first doses would be charted. The team's rejection is being saved when the nurse
        // charts the dose due: the MAR waits for it on the request's row, then reads it, and refuses the dose.
        var order = await OrderAsync(doctor, admission.Id, meropenem);
        var pending = await ApprovalAsync(microbiologist, order.Stewardship!.ApprovalId);
        var dose = (await DueDosesAsync(nurse, admission.Id, order.Id))[0];
        var (rejected, charted) = await InTurnAsync(pending.Id,
            () => microbiologist.SendRawAsync(HttpMethod.Post, $"{Ams}/approvals/{pending.Id}/decision",
                new DecideRequest(false, null, "ESBL not suspected; ceftriaxone instead", pending.Version)),
            () => nurse.SendRawAsync(HttpMethod.Post, $"/api/v1/nursing/mar/{dose.Id}/record", Given(dose)));

        using (rejected)
        using (charted)
        {
            rejected.StatusCode.ShouldBe(HttpStatusCode.OK, await rejected.Content.ReadAsStringAsync(Ct));
            (await ProblemCodeAsync(charted)).ShouldBe("ams.approval_required");
        }
    }

    [Fact]
    public async Task A_stop_of_the_order_under_way_is_waited_for_and_the_ward_issue_behind_it_is_refused()
    {
        var (store, storeKeeper) = await PharmacyAsync();
        var meropenem = await MeropenemAsync(storeKeeper);
        var otherPack = await MeropenemAsync(storeKeeper);
        await ReceiveAsync(storeKeeper, store, otherPack, 10m);
        var (doctor, _, pharmacist, patientId, admission) = await WardAsync();

        // Ordered and waiting for the team, inside its first 24 hours. The doctor's stop of the order, which withdraws the request,
        // is being saved when the pharmacy issues another pack of meropenem the request covers: the issue waits for the stop on
        // the request's row, then reads the request withdrawn, and is refused. (The other pack charts a line of its own, so the
        // issue leaves the stopped order's row to the stop.)
        var order = await OrderAsync(doctor, admission.Id, meropenem);
        var requestId = order.Stewardship!.ApprovalId;
        var (stopped, issued) = await InTurnAsync(requestId,
            () => doctor.SendRawAsync(HttpMethod.Post, $"/api/v1/nursing/medication-orders/{order.Id}/stop",
                new StopMedicationOrderRequest("Cultures negative; antibiotics stopped")),
            () => IssueRawAsync(pharmacist, store, patientId, admission, otherPack));

        using (stopped)
        using (issued)
        {
            stopped.StatusCode.ShouldBe(HttpStatusCode.OK, await stopped.Content.ReadAsStringAsync(Ct));
            (await ProblemCodeAsync(issued)).ShouldBe("ams.approval_required");
        }

        (await IssuedAtAsync(patientId)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_ward_issue_under_way_holds_off_the_stop_of_the_order_until_it_has_gone_and_none_goes_after()
    {
        var (store, storeKeeper) = await PharmacyAsync();
        var meropenem = await MeropenemAsync(storeKeeper);
        var otherPack = await MeropenemAsync(storeKeeper);
        await ReceiveAsync(storeKeeper, store, otherPack, 10m);
        var (doctor, _, pharmacist, patientId, admission) = await WardAsync();

        // The pharmacy is issuing on the pending request when the doctor stops the order: the stop waits for the issue on the
        // request's row, then withdraws the request. The vial went out while the request stood; none goes after it.
        var order = await OrderAsync(doctor, admission.Id, meropenem);
        var requestId = order.Stewardship!.ApprovalId;
        var (issued, stopped) = await InTurnAsync(requestId,
            () => IssueRawAsync(pharmacist, store, patientId, admission, otherPack),
            () => doctor.SendRawAsync(HttpMethod.Post, $"/api/v1/nursing/medication-orders/{order.Id}/stop",
                new StopMedicationOrderRequest("Cultures negative; antibiotics stopped")));

        using (issued)
        using (stopped)
        {
            issued.IsSuccessStatusCode.ShouldBeTrue(await issued.Content.ReadAsStringAsync(Ct));
            stopped.StatusCode.ShouldBe(HttpStatusCode.OK, await stopped.Content.ReadAsStringAsync(Ct));
        }

        (await IssuedAtAsync(patientId)).ShouldHaveSingleItem();
        await using (var scope = server.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AntimicrobialApproval>().IgnoreQueryFilters()
                .Where(a => a.Id == requestId).Select(a => a.Status).SingleAsync(Ct)).ShouldBe(ApprovalStatus.Withdrawn);
        }

        (await IssueAsync(pharmacist, store, patientId, admission, otherPack)).ShouldBe("ams.approval_required");
    }

    [Fact]
    public async Task Stopping_a_ward_order_withdraws_its_pending_request_and_the_next_order_has_its_own_24_hours()
    {
        var (_, storeKeeper) = await PharmacyAsync();
        var meropenem = await MeropenemAsync(storeKeeper);
        var (doctor, nurse, _, patientId, admission) = await WardAsync();
        var microbiologist = await server.SignInAsync(HospitalServer.Users.Pathologist);

        // Ordered and left undecided for 30 hours; then the doctor stops it.
        var first = await OrderAsync(doctor, admission.Id, meropenem);
        await BackdateAsync(first.Stewardship!.ApprovalId, TimeSpan.FromHours(30));
        await doctor.PostAsync<MedicationOrderDto>($"/api/v1/nursing/medication-orders/{first.Id}/stop", new StopMedicationOrderRequest("Changed to ceftriaxone"));

        // The request is withdrawn, out of the team's queue, and audited.
        var withdrawn = await ApprovalAsync(microbiologist, first.Stewardship!.ApprovalId);
        (withdrawn.Status, withdrawn.ApprovalOverdue, withdrawn.WithdrawnReason).ShouldBe((ApprovalStatus.Withdrawn, false, "Order stopped: Changed to ceftriaxone"));
        withdrawn.WithdrawnAt.ShouldNotBeNull();
        (await microbiologist.GetAsync<List<AntimicrobialApprovalDto>>($"{Ams}/approvals?queue=Pending")).ShouldNotContain(a => a.Id == withdrawn.Id);
        (await DischargeStays.AuditAsync(server, patientId, "ams.request_withdrawn")).ShouldContain("Changed to ceftriaxone");

        // Ordered again later in the stay: the withdrawn request carries no lapsed window over, so the first doses go.
        var again = await OrderAsync(doctor, admission.Id, meropenem);
        var request = again.Stewardship.ShouldNotBeNull();
        request.ApprovalOverdue.ShouldBeFalse();
        request.ApprovalDueBy.ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddHours(23));
        var dose = (await DueDosesAsync(nurse, admission.Id, again.Id))[0];
        (await nurse.PostAsync<MarEntryDto>($"/api/v1/nursing/mar/{dose.Id}/record", Given(dose))).Status.ShouldBe(MarStatus.Given);
    }

    [Fact]
    public async Task Cancelling_a_prescription_withdraws_its_lines_pending_request()
    {
        var (doctor, _, _, patientId, admission) = await WardAsync();
        var microbiologist = await server.SignInAsync(HospitalServer.Users.Pathologist);

        // An in-patient e-prescription of meropenem: its line asks the stewardship team for approval.
        var meropenem = (await doctor.GetAsync<List<PrescribableDrug>>("/api/v1/emr/drugs?search=Meropenem")).Single(d => d.Code == "DRG-MEROP1G");
        var draft = await doctor.PostAsync<PrescriptionDto>("/api/v1/clinical/prescriptions", new CreatePrescriptionRequest(
            patientId, EncounterId: null, VisitId: null, AdmissionId: admission.Id, IsInpatient: true, PractitionerId: null, Notes: null, Advice: null,
            RefillsAllowed: 0,
            [
                new PrescriptionItemRequest(
                    meropenem.Id, meropenem.Name, meropenem.GenericName, meropenem.Strength, meropenem.DosageForm, Route: "IV", "1 g", DoseFrequency.TDS,
                    CustomFrequency: null, DosesPerDay: null, 5, Quantity: null, Instructions: null, meropenem.IsControlled, meropenem.ControlledSchedule),
            ]));
        await doctor.PostAsync<SafetyCheckResponse>($"/api/v1/clinical/prescriptions/{draft.Id}/check");
        var signed = (await doctor.PostAsync<SignPrescriptionResult>($"/api/v1/clinical/prescriptions/{draft.Id}/sign",
            new SignPrescriptionRequest(OverrideReason: null, AcknowledgeWarnings: true, ConfirmControlledDrugs: true, draft.Version))).Prescription;
        var approval = (await microbiologist.GetAsync<List<AntimicrobialApprovalDto>>($"{Ams}/approvals?queue=Pending"))
            .Single(a => a.PrescriptionNumber == signed.PrescriptionNumber);

        await doctor.PostAsync<PrescriptionDto>($"/api/v1/clinical/prescriptions/{signed.Id}/cancel", new CancelPrescriptionRequest("Changed to oral linezolid"));

        var withdrawn = await ApprovalAsync(microbiologist, approval.Id);
        (withdrawn.Status, withdrawn.WithdrawnReason).ShouldBe((ApprovalStatus.Withdrawn, "Prescription cancelled: Changed to oral linezolid"));
    }

    [Fact]
    public async Task A_discharge_withdraws_the_stays_pending_requests()
    {
        var (_, storeKeeper) = await PharmacyAsync();
        var meropenem = await MeropenemAsync(storeKeeper);
        var (doctor, nurse, _, _, admission) = await WardAsync();
        var microbiologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var order = await OrderAsync(doctor, admission.Id, meropenem);

        // The stay ends (here the patient left the ward unseen, closed once the nurse in charge approves).
        await server.AbscondAsync(nurse, admission.Id, "Not in the ward at the 6 pm round; security informed.");

        var withdrawn = await ApprovalAsync(microbiologist, order.Stewardship!.ApprovalId);
        (withdrawn.Status, withdrawn.WithdrawnReason).ShouldBe((ApprovalStatus.Withdrawn, "Patient discharged"));
        (await microbiologist.GetAsync<List<AntimicrobialApprovalDto>>($"{Ams}/approvals?queue=Pending")).ShouldNotContain(a => a.Id == withdrawn.Id);
        await DischargeStays.CleanBedAsync(nurse, admission.Id);
    }

    [Fact]
    public async Task Requests_left_pending_by_a_prescription_cancelled_or_a_stay_ended_before_the_update_are_withdrawn_by_it()
    {
        var (_, storeKeeper) = await PharmacyAsync();
        var meropenem = await MeropenemAsync(storeKeeper);
        var microbiologist = await server.SignInAsync(HospitalServer.Users.Pathologist);

        // An in-patient e-prescription of meropenem, cancelled; and a ward order of it on a stay that then ended.
        var (doctor, _, _, patientId, admission) = await WardAsync();
        var drug = (await doctor.GetAsync<List<PrescribableDrug>>("/api/v1/emr/drugs?search=Meropenem")).Single(d => d.Code == "DRG-MEROP1G");
        var draft = await doctor.PostAsync<PrescriptionDto>("/api/v1/clinical/prescriptions", new CreatePrescriptionRequest(
            patientId, EncounterId: null, VisitId: null, AdmissionId: admission.Id, IsInpatient: true, PractitionerId: null, Notes: null, Advice: null,
            RefillsAllowed: 0,
            [
                new PrescriptionItemRequest(
                    drug.Id, drug.Name, drug.GenericName, drug.Strength, drug.DosageForm, Route: "IV", "1 g", DoseFrequency.TDS,
                    CustomFrequency: null, DosesPerDay: null, 5, Quantity: null, Instructions: null, drug.IsControlled, drug.ControlledSchedule),
            ]));
        await doctor.PostAsync<SafetyCheckResponse>($"/api/v1/clinical/prescriptions/{draft.Id}/check");
        var signed = (await doctor.PostAsync<SignPrescriptionResult>($"/api/v1/clinical/prescriptions/{draft.Id}/sign",
            new SignPrescriptionRequest(OverrideReason: null, AcknowledgeWarnings: true, ConfirmControlledDrugs: true, draft.Version))).Prescription;
        var cancelledFor = (await microbiologist.GetAsync<List<AntimicrobialApprovalDto>>($"{Ams}/approvals?queue=Pending"))
            .Single(a => a.PrescriptionNumber == signed.PrescriptionNumber).Id;
        await doctor.PostAsync<PrescriptionDto>($"/api/v1/clinical/prescriptions/{signed.Id}/cancel", new CancelPrescriptionRequest("Changed to oral linezolid"));

        var (wardDoctor, nurse, _, _, stay) = await WardAsync();
        var endedFor = (await OrderAsync(wardDoctor, stay.Id, meropenem)).Stewardship!.ApprovalId;
        await server.AbscondAsync(nurse, stay.Id, "Not in the ward at the 6 pm round; security informed.");

        // As before the update: both requests still pending, never withdrawn.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Database.ExecuteSqlAsync(
                $"UPDATE clinical.antimicrobial_approvals SET status = 'Pending', withdrawn_at = NULL, withdrawn_reason = NULL WHERE id IN ({cancelledFor}, {endedFor})", Ct);
        }

        (await microbiologist.GetAsync<List<AntimicrobialApprovalDto>>($"{Ams}/approvals?queue=Pending")).Select(a => a.Id).ShouldContain(cancelledFor);

        // The update withdraws both, saying why; run again, it changes nothing.
        for (var run = 0; run < 2; run++)
        {
            await using var scope = server.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Database.ExecuteSqlRawAsync(AddWardOrderToAntimicrobialApprovals.CloseEarlierRequestsSql, Ct);
        }

        var cancelled = await ApprovalAsync(microbiologist, cancelledFor);
        (cancelled.Status, cancelled.WithdrawnReason).ShouldBe((ApprovalStatus.Withdrawn, "Prescription cancelled before the update"));
        var ended = await ApprovalAsync(microbiologist, endedFor);
        (ended.Status, ended.WithdrawnReason).ShouldBe((ApprovalStatus.Withdrawn, "Stay ended before the update"));
        (await microbiologist.GetAsync<List<AntimicrobialApprovalDto>>($"{Ams}/approvals?queue=Pending")).Select(a => a.Id)
            .ShouldNotContain(id => id == cancelledFor || id == endedFor);
        await DischargeStays.CleanBedAsync(nurse, stay.Id);
    }

    [Fact]
    public async Task A_request_left_pending_long_ago_or_in_another_stay_leaves_a_new_order_its_24_hours()
    {
        var (store, storeKeeper) = await PharmacyAsync();
        var meropenem = await MeropenemAsync(storeKeeper);
        await ReceiveAsync(storeKeeper, store, meropenem, 10m);
        var (doctor, nurse, pharmacist, patientId, admission) = await WardAsync();

        // Undecided requests for meropenem left behind, their 24 hours long over: one 90 days old in this stay, one 30 hours old in
        // another admission.
        await StaleRequestAsync(patientId, admission.Id, DateTimeOffset.UtcNow.AddDays(-90));
        await StaleRequestAsync(patientId, Guid.NewGuid(), DateTimeOffset.UtcNow.AddHours(-30));

        // The new order keeps its own 24 hours: the empirical first doses go, issued and charted.
        var order = await OrderAsync(doctor, admission.Id, meropenem);
        var request = order.Stewardship.ShouldNotBeNull();
        (request.ApprovalOverdue, request.Status).ShouldBe((false, "Pending"));
        request.ApprovalDueBy.ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddHours(23));
        (await IssueAsync(pharmacist, store, patientId, admission, meropenem)).ShouldBeNull();
        var dose = (await DueDosesAsync(nurse, admission.Id, order.Id))[0];
        (await nurse.PostAsync<MarEntryDto>($"/api/v1/nursing/mar/{dose.Id}/record", Given(dose))).Status.ShouldBe(MarStatus.Given);
    }

    [Fact]
    public async Task A_merge_of_duplicate_records_takes_the_stewardship_requests_along()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var duplicate = await DowntimeNumberTests.RegisterAsync(frontOffice);
        var kept = await DowntimeNumberTests.RegisterAsync(frontOffice);
        var facilityId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("facilityId").GetGuid();
        var approvalId = Guid.Empty;
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var approval = AntimicrobialApproval.ForWardOrder(
                new WardAntimicrobialOrder(facilityId, duplicate.Id, Guid.NewGuid(), Guid.CreateVersion7(), null, "Inj. Meropenem 1 g", "Meropenem", "1 g", "IV", 5,
                    null, "Dr. Rao", DateTimeOffset.UtcNow),
                Aware.Find("Meropenem")!);
            db.Add(approval);
            await db.SaveChangesAsync(Ct);
            approvalId = approval.Id;
        }

        await MakerChecker.MergeAsync(
            await server.SignInAsync(HospitalServer.Users.MrdOfficer), await server.SignInAsync(HospitalServer.Users.MrdVerifier), duplicate.Id, kept.Id, "Registered twice");

        await using var check = server.Services.CreateAsyncScope();
        (await check.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AntimicrobialApproval>().IgnoreQueryFilters().SingleAsync(a => a.Id == approvalId, Ct))
            .PatientId.ShouldBe(kept.Id, "the pharmacy's issue to the surviving record is judged on its requests");
    }

    // ------------------------------------------------------------------ steps

    private static Task<MedicationOrderDto> OrderAsync(ApiClient doctor, Guid admissionId, Guid itemId) =>
        doctor.PostAsync<MedicationOrderDto>($"/api/v1/nursing/admissions/{admissionId}/medication-orders", new AddMedicationOrderRequest(
            DrugItemId: itemId, DrugName: "Meropenem 1 g Injection", GenericName: "Meropenem", Strength: "1 g", Dose: "1 g", Route: "IV", Frequency: "TDS",
            DurationDays: 5, StartAt: null, Instructions: null, IsControlledDrug: false, OrderedByPractitionerId: null));

    /// <summary>A medicine of the drug master as the ward's order form finds it.</summary>
    /// <summary>
    /// A drug of the master by its code: searched by the code, as the order form finds at most 20 drugs, and the items other
    /// tests make by the same name would push a seeded drug out of a search by name.
    /// </summary>
    private static async Task<WardDrugDto> WardDrugAsync(ApiClient api, string code) =>
        (await api.GetAsync<List<WardDrugDto>>($"/api/v1/nursing/drugs?search={code}")).Single(d => d.Code == code);

    /// <summary>The doctor's own order of a medicine of the drug master, three times a day for five days.</summary>
    private static Task<MedicationOrderDto> OrderDrugAsync(ApiClient doctor, Guid admissionId, WardDrugDto drug, string dose, string route) =>
        doctor.PostAsync<MedicationOrderDto>($"/api/v1/nursing/admissions/{admissionId}/medication-orders", new AddMedicationOrderRequest(
            DrugItemId: drug.Id, DrugName: drug.Name, GenericName: drug.GenericName, Strength: drug.Strength, Dose: dose, Route: route, Frequency: "TDS",
            DurationDays: 5, StartAt: null, Instructions: null, IsControlledDrug: false, OrderedByPractitionerId: null));

    /// <summary>
    /// Holds the request's row in a transaction of the test, sends <paramref name="first"/> and, once it waits for the row,
    /// <paramref name="second"/>; then lets them go, in that order (a row's waiters are served in turn): their answers.
    /// </summary>
    private async Task<(HttpResponseMessage First, HttpResponseMessage Second)> InTurnAsync(
        Guid requestId, Func<Task<HttpResponseMessage>> first, Func<Task<HttpResponseMessage>> second)
    {
        string table;
        await using (var scope = server.Services.CreateAsyncScope())
        {
            table = scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Model.FindEntityType(typeof(AntimicrobialApproval))!.GetSchemaQualifiedTableName()!;
        }

        await using var held = await HeldTransaction.HoldAsync(server,
            System.Runtime.CompilerServices.FormattableStringFactory.Create("SELECT 1 FROM " + table + " WHERE id = {0} FOR UPDATE", requestId));
        var one = first();
        await HeldTransaction.WaitUntilWaitedOnAsync(server, 1);
        var two = second();
        await HeldTransaction.WaitUntilWaitedOnAsync(server, 2);
        await held.ReleaseAsync();
        return (await one, await two);
    }

    /// <summary>The pharmacy issues one vial straight to the ward: the answer as it came.</summary>
    private static Task<HttpResponseMessage> IssueRawAsync(ApiClient pharmacist, Guid store, Guid patientId, AdmissionCreated admission, Guid itemId) =>
        pharmacist.SendRawAsync(HttpMethod.Post, "/api/v1/pharmacy/ip-issues", new IpIssueRequest(
            store, null, null, patientId, admission.Id, admission.VisitId, [new IpIssueLineInput(itemId, 1m, null, null, null, null, false)],
            ConfirmControlledDrugs: false));

    /// <summary>When each of the patient's issues to the ward was made.</summary>
    private async Task<List<DateTimeOffset>> IssuedAtAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<IpIssue>().IgnoreQueryFilters()
            .Where(i => i.PatientId == patientId).Select(i => i.IssuedAt).ToListAsync(Ct);
    }

    /// <summary>The pharmacy issues one vial straight to the ward; null when it did, else the code it refused with.</summary>
    private static async Task<string?> IssueAsync(ApiClient pharmacist, Guid store, Guid patientId, AdmissionCreated admission, Guid itemId)
    {
        using var response = await pharmacist.SendRawAsync(HttpMethod.Post, "/api/v1/pharmacy/ip-issues", new IpIssueRequest(
            store, null, null, patientId, admission.Id, admission.VisitId, [new IpIssueLineInput(itemId, 1m, null, null, null, null, false)],
            ConfirmControlledDrugs: false));
        return response.IsSuccessStatusCode ? null : await ProblemCodeAsync(response);
    }

    /// <summary>
    /// The first two doses of the order, read from the database and put just before now (so it does not depend on the time of day),
    /// as the ward's chart lists them: due, oldest first.
    /// </summary>
    private async Task<List<MarEntryDto>> DueDosesAsync(ApiClient nurse, Guid admissionId, Guid orderId)
    {
        List<Guid> ids;
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var doses = await db.Set<MedicationAdministration>().Where(d => d.MedicationOrderId == orderId).OrderBy(d => d.ScheduledAt).Take(2).ToListAsync(Ct);
            doses.Count.ShouldBe(2, "a TDS order has at least two doses in its first 24 hours");
            for (var i = 0; i < doses.Count; i++)
            {
                doses[i].ScheduledAt = DateTimeOffset.UtcNow.AddMinutes(-10 + i);
            }

            await db.SaveChangesAsync(Ct);
            ids = [.. doses.Select(d => d.Id)];
        }

        var chart = await nurse.GetAsync<List<MarEntryDto>>($"/api/v1/nursing/admissions/{admissionId}/mar");
        return [.. ids.Select(id => chart.Single(e => e.Id == id && e.Status == MarStatus.Due))];
    }

    private static RecordAdministrationRequest Given(MarEntryDto dose) =>
        new(MarStatus.Given, AdministeredAt: null, Reason: null, BatchNumber: null, WitnessConfirmationId: null, Notes: null, dose.Version);

    private static async Task<string?> RecordRefusalAsync(ApiClient nurse, MarEntryDto dose)
    {
        using var response = await nurse.SendRawAsync(HttpMethod.Post, $"/api/v1/nursing/mar/{dose.Id}/record", Given(dose));
        return response.IsSuccessStatusCode ? null : await ProblemCodeAsync(response);
    }

    private static async Task<string?> ExtraDoseRefusalAsync(ApiClient nurse, Guid admissionId, Guid orderId, DateTimeOffset? scheduledAt = null, string dose = "1 g")
    {
        using var response = await nurse.SendRawAsync(HttpMethod.Post, $"/api/v1/nursing/admissions/{admissionId}/mar", new AddAdHocDoseRequest(
            MedicationOrderId: orderId, DrugName: null, Dose: dose, Route: null, ScheduledAt: scheduledAt, GivenNow: true, Reason: null, BatchNumber: null,
            WitnessConfirmationId: null, Notes: null));
        return response.IsSuccessStatusCode ? null : await ProblemCodeAsync(response);
    }

    /// <summary>An extra dose put on the chart for later at <paramref name="at"/> (not given now), of the order or of a drug typed in: due, to record.</summary>
    private static Task<MarEntryDto> ForLaterAsync(ApiClient nurse, Guid admissionId, Guid? orderId, string? drugName, DateTimeOffset at, string dose = "1 g") =>
        nurse.PostAsync<MarEntryDto>($"/api/v1/nursing/admissions/{admissionId}/mar", new AddAdHocDoseRequest(
            MedicationOrderId: orderId, DrugName: drugName, Dose: dose, Route: null, ScheduledAt: at, GivenNow: false, Reason: null, BatchNumber: null,
            WitnessConfirmationId: null, Notes: null));

    /// <summary>A dose of a drug typed in, with no order behind it.</summary>
    private static async Task<string?> TypedDoseRefusalAsync(ApiClient nurse, Guid admissionId, string drugName)
    {
        using var response = await nurse.SendRawAsync(HttpMethod.Post, $"/api/v1/nursing/admissions/{admissionId}/mar", new AddAdHocDoseRequest(
            MedicationOrderId: null, DrugName: drugName, Dose: "1 g", Route: "IV", ScheduledAt: null, GivenNow: true, Reason: null, BatchNumber: null,
            WitnessConfirmationId: null, Notes: null));
        return response.IsSuccessStatusCode ? null : await ProblemCodeAsync(response);
    }

    /// <summary>Records the dose as given at the time named (the form's "given earlier"); what came back.</summary>
    private static async Task<(HttpStatusCode Status, string? Code)> RecordAsync(ApiClient nurse, MarEntryDto dose, DateTimeOffset? administeredAt)
    {
        using var response = await nurse.SendRawAsync(HttpMethod.Post, $"/api/v1/nursing/mar/{dose.Id}/record", Given(dose) with { AdministeredAt = administeredAt });
        return (response.StatusCode, response.IsSuccessStatusCode ? null : await ProblemCodeAsync(response));
    }

    /// <summary>A line the pharmacy made on the chart for a medicine it issued with no order ("As directed"), as an older issue left it.</summary>
    private async Task<Guid> PharmacyLineAsync(Guid admissionId, Guid itemId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var admission = await db.Set<Admission>().IgnoreQueryFilters().SingleAsync(a => a.Id == admissionId, Ct);
        var line = new MedicationOrder
        {
            FacilityId = admission.FacilityId,
            AdmissionId = admissionId,
            PatientId = admission.PatientId,
            DrugItemId = itemId,
            DrugName = "Meropenem 1 g Injection",
            Dose = "As directed",
            Frequency = "As directed",
            StartAt = DateTimeOffset.UtcNow,
            Source = MedicationOrderSource.Pharmacy,
            Status = MedicationOrderStatus.Active,
            LastDispensedAt = DateTimeOffset.UtcNow,
        };
        db.Add(line);
        await db.SaveChangesAsync(Ct);
        return line.Id;
    }

    /// <summary>
    /// Moves the request's own time back, as if the hours had passed for it (the existing AntimicrobialStewardshipTests do the
    /// same). The order's creation is not moved: the database keeps it as written.
    /// </summary>
    private async Task BackdateAsync(Guid approvalId, TimeSpan by)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var approval = await db.Set<AntimicrobialApproval>().IgnoreQueryFilters().SingleAsync(a => a.Id == approvalId, Ct);
        approval.PrescribedAt -= by;
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>Moves the team's decision back, as if the days had passed since it.</summary>
    private async Task AgeDecisionAsync(Guid approvalId, TimeSpan by)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var approval = await db.Set<AntimicrobialApproval>().IgnoreQueryFilters().SingleAsync(a => a.Id == approvalId, Ct);
        approval.PrescribedAt -= by;
        db.Entry(approval).Property(a => a.DecidedAt).CurrentValue = approval.DecidedAt!.Value - by;
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>A request for meropenem left undecided, raised at <paramref name="at"/> in the admission named.</summary>
    private async Task StaleRequestAsync(Guid patientId, Guid admissionId, DateTimeOffset at)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var facilityId = (await db.Set<Admission>().IgnoreQueryFilters().Where(a => a.PatientId == patientId).Select(a => a.FacilityId).FirstAsync(Ct));
        db.Add(AntimicrobialApproval.ForWardOrder(
            new WardAntimicrobialOrder(facilityId, patientId, admissionId, Guid.CreateVersion7(), null, "Inj. Meropenem 1 g", "Meropenem", "1 g", "IV", 5,
                null, "Dr. Rao", at),
            Aware.Find("Meropenem")!));
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>The request as the stewardship queue's last 30 days list it.</summary>
    private static async Task<AntimicrobialApprovalDto> ApprovalAsync(ApiClient reader, Guid approvalId) =>
        (await reader.GetAsync<List<AntimicrobialApprovalDto>>($"{Ams}/approvals?queue=All")).Single(a => a.Id == approvalId);

    /// <summary>When the order was written, as the database keeps it.</summary>
    private async Task<DateTimeOffset> OrderCreatedAtAsync(Guid orderId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<MedicationOrder>().IgnoreQueryFilters()
            .Where(o => o.Id == orderId).Select(o => o.CreatedAt).SingleAsync(Ct);
    }

    /// <summary>The order's doses on the MAR, as the database keeps them.</summary>
    private async Task<List<MedicationAdministration>> DosesAsync(Guid orderId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<MedicationAdministration>().AsNoTracking()
            .Where(d => d.MedicationOrderId == orderId).OrderBy(d => d.ScheduledAt).ToListAsync(Ct);
    }

    /// <summary>
    /// Puts a slot the chart made at <paramref name="at"/>; the dose as the chart of that day in India lists it (late in the
    /// evening, a slot a little ahead of now is on tomorrow's chart, not on today's).
    /// </summary>
    private async Task<MarEntryDto> MoveDoseAsync(ApiClient nurse, Guid admissionId, Guid doseId, DateTimeOffset at)
    {
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            (await db.Set<MedicationAdministration>().SingleAsync(d => d.Id == doseId, Ct)).ScheduledAt = at;
            await db.SaveChangesAsync(Ct);
        }

        var day = IndiaClock.LocalDate(at);
        return (await nurse.GetAsync<List<MarEntryDto>>($"/api/v1/nursing/admissions/{admissionId}/mar?date={day:yyyy-MM-dd}")).Single(e => e.Id == doseId);
    }

    private static async Task<string?> ProblemCodeAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var problem = JsonDocument.Parse(text).RootElement;
        return problem.ValueKind == JsonValueKind.Object && problem.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    /// <summary>A new patient admitted under the doctor to a bed of the semi-private ward, with the ward's nurse and the pharmacist.</summary>
    private async Task<(ApiClient Doctor, ApiClient Nurse, ApiClient Pharmacist, Guid PatientId, AdmissionCreated Admission)> WardAsync()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        return (doctor, nurse, pharmacist, patient.Id, await AdmitAsync(patient.Id));
    }

    /// <summary>Admits the patient to a bed of their own in the special ward, under the seeded doctor.</summary>
    private async Task<AdmissionCreated> AdmitAsync(Guid patientId)
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var ward = (await frontOffice.GetAsync<List<WardDto>>("/api/v1/inpatient/wards")).Single(w => w.Code == "SPW");
        var consultantId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var bed = await TestBeds.AddAsync(server, ward.Id);
        return await frontOffice.PostAsync<AdmissionCreated>("/api/v1/inpatient/admissions", new AdmitPatientRequest(
            PatientId: patientId, BedId: bed.BedId, Type: AdmissionType.Emergency, Source: AdmissionSource.Direct, SourceVisitId: null,
            DepartmentId: null, AdmittingPractitionerId: consultantId, ConsultantPractitionerId: consultantId,
            ProvisionalDiagnosis: "Hospital-acquired pneumonia", ReferredBy: null, PayerType: PayerType.Self, PayerId: null, PolicyNumber: null,
            IsMlc: false, MlcNumber: null, ExpectedDischargeDate: null, AttendantName: null, AttendantRelation: null, AttendantPhone: null,
            AdmittedAt: null, Notes: null));
    }

    private async Task<(Guid Store, ApiClient StoreKeeper)> PharmacyAsync()
    {
        var storeKeeper = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        return ((await storeKeeper.GetAsync<List<StoreDto>>("/api/v1/inventory/stores")).Single(s => s.Code == "IPPH").Id, storeKeeper);
    }

    /// <summary>Meropenem 1 g injection in the drug master: Schedule H, neither controlled nor high-alert.</summary>
    private static async Task<Guid> MeropenemAsync(ApiClient storeKeeper) =>
        (await storeKeeper.PostAsync<JsonElement>("/api/v1/inventory/items", new SaveItemRequest(
            Code: $"IT-{Letters(10)}", Name: $"Meropenem 1 g Injection {Letters(6)}", GenericName: "Meropenem", BrandName: null, Type: ItemType.Drug, CategoryId: null,
            Strength: null, DosageForm: "Injection", PackSize: null, BaseUnit: "VIAL", PurchaseUnit: "VIAL", PurchaseUnitFactor: 1, HsnCode: "300490", GstRate: 5m,
            Schedule: DrugSchedule.H, IsControlled: false, IsColdChain: false, VedClass: VedClass.Essential, ReorderLevel: 0, ReorderQuantity: 0, MinimumStock: 0,
            MaximumStock: 0, Manufacturer: "Test Pharma", Barcode: null, IsActive: true, Version: null)))
        .GetProperty("id").GetGuid();

    private async Task ReceiveAsync(ApiClient storeKeeper, Guid storeId, Guid itemId, decimal units)
    {
        var vendor = (await storeKeeper.GetAsync<PagedResult<VendorListItem>>("/api/v1/purchase/vendors?pageSize=100")).Items.Single(v => v.Code == "VEN-SBPD");
        var today = server.Today;
        await GoodsReceipts.IntoStockAsync(server, storeKeeper, new CreateGoodsReceiptRequest(
            vendor.Id, storeId, null, $"INV-{Letters(10)}", today, today, null,
            [new GoodsReceiptLineInput(itemId, null, $"B{Letters(8)}", null, today.AddYears(2), units, 0m, 20m, 40m, 0m, null, AcceptShortExpiry: false)],
            SendForApproval: true));
    }

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('A' + Random.Shared.Next(26))));
}
