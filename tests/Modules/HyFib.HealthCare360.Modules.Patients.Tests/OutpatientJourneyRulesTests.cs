using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Visits;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Modules.Patients.Tests;

/// <summary>
/// The out-patient journey as Patients puts it together (SRS 2.3.D, OPW-01, OPW-07, OPW-08): the steps in order with the
/// overrides applied, the steps each gate needs, the refusal that lists every step outstanding, the check-in in words, and
/// the override kept with what was pending and why.
/// </summary>
public sealed class OutpatientJourneyRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 10, 0, 0, TimeSpan.FromHours(5.5));
    private static readonly Guid Nurse = Guid.CreateVersion7();

    private static Visit NewVisit(VisitOrigin? origin = VisitOrigin.WalkIn, Guid? appointmentId = null) => new()
    {
        FacilityId = Guid.CreateVersion7(),
        PatientId = Guid.CreateVersion7(),
        VisitNumber = "OP-2026-000123",
        Type = VisitType.OutPatient,
        AppointmentId = appointmentId,
        Origin = origin,
        VisitedAt = Now,
    };

    private static OutpatientStepReport PendingVitals() =>
        OutpatientStepReport.Pending(OutpatientStep.Vitals, "opd.vitals_pending", "Vital signs are not recorded for this visit.");

    private static OutpatientStepReport PendingOutcome() =>
        OutpatientStepReport.Pending(OutpatientStep.Consultation, "opd.consultation_outcome_pending", "The consultation has no outcome.");

    /// <summary>The modules' reports for a visit whose vitals are taken and whose consultation and consultation bill are awaited.</summary>
    private static List<OutpatientStepReport> Reports(Visit visit) =>
    [
        OutpatientJourneyService.CheckIn(visit),
        OutpatientStepReport.Done(OutpatientStep.Vitals, "Vital signs recorded", Nurse, Now),
        PendingOutcome(),
        OutpatientStepReport.NotApplicable(OutpatientStep.Pharmacy, "No medicines were sent to the pharmacy for this visit."),
        OutpatientStepReport.Pending(OutpatientStep.ConsultationBill, "opd.consultation_bill_pending", "The consultation is not billed yet."),
        OutpatientStepReport.NotApplicable(OutpatientStep.PharmacyBill, "Nothing was dispensed: there is no pharmacy bill."),
    ];

    [Fact]
    public void The_steps_come_in_the_hospitals_order_whatever_order_the_modules_report_them_in()
    {
        var steps = OutpatientJourneyService.Assemble(Enumerable.Reverse(Reports(NewVisit())), []);

        steps.Select(s => s.Step).ShouldBe(Enum.GetValues<OutpatientStep>());
        steps.Select(s => s.Status).ShouldBe(
        [
            OutpatientStepStatus.Done, OutpatientStepStatus.Done, OutpatientStepStatus.Pending, OutpatientStepStatus.NotApplicable,
            OutpatientStepStatus.Pending, OutpatientStepStatus.NotApplicable,
        ]);
    }

    [Fact]
    public void A_step_no_module_reports_is_not_applicable()
    {
        var steps = OutpatientJourneyService.Assemble(Reports(NewVisit()).Where(r => r.Step != OutpatientStep.PharmacyBill), []);

        var bill = steps.Single(s => s.Step == OutpatientStep.PharmacyBill);
        (bill.Status, bill.Report.Summary).ShouldBe((OutpatientStepStatus.NotApplicable, "Not recorded at this hospital."));
    }

    [Fact]
    public void An_override_lets_a_pending_step_go_and_leaves_a_done_one_done()
    {
        var visit = NewVisit();
        var outcome = VisitJourneyOverride.Record(visit, PendingOutcome(), "The advice is on paper while the screen is down", Guid.CreateVersion7(), Now);
        var vitals = VisitJourneyOverride.Record(visit, PendingVitals(), "Taken late, after the override was asked", Guid.CreateVersion7(), Now);

        var steps = OutpatientJourneyService.Assemble(Reports(visit), [outcome, vitals]);

        var consultation = steps.Single(s => s.Step == OutpatientStep.Consultation);
        (consultation.Status, consultation.Override).ShouldBe((OutpatientStepStatus.Overridden, outcome));
        steps.Single(s => s.Step == OutpatientStep.Vitals).Status.ShouldBe(OutpatientStepStatus.Done, "the vitals were taken after all");
    }

    [Theory]
    [InlineData(OutpatientGate.StartConsultation, "")]
    [InlineData(OutpatientGate.ConcludeConsultation, "Consultation")]
    [InlineData(OutpatientGate.CompleteVisit, "Consultation, ConsultationBill")]
    public void Each_gate_is_held_only_by_the_pending_steps_it_needs(OutpatientGate gate, string outstanding)
    {
        var steps = OutpatientJourneyService.Assemble(Reports(NewVisit()), []);

        string.Join(", ", OutpatientJourneyService.Outstanding(steps, gate).Select(o => o.Step)).ShouldBe(outstanding);
    }

    [Fact]
    public void The_refusal_lists_every_step_outstanding_in_its_message_and_in_its_data()
    {
        var visit = NewVisit();
        var steps = OutpatientJourneyService.Assemble(Reports(visit), []);

        var refusal = OutpatientJourneyService.Refusal(visit, steps, OutpatientGate.CompleteVisit).ShouldNotBeNull();

        (refusal.Code, refusal.Type).ShouldBe(("opd.journey_incomplete", ErrorType.BusinessRule));
        refusal.Message.ShouldBe(
            "Visit OP-2026-000123 cannot be completed yet. Consultation: The consultation has no outcome. Consultation bill: The consultation is not billed yet.");
        var data = refusal.Data.ShouldNotBeNull();
        var outstanding = (IEnumerable<VisitJourneyHoldDto>)data.GetType().GetProperty("outstanding")!.GetValue(data)!;
        outstanding.Select(o => (o.Step, o.Code)).ShouldBe(
            [(OutpatientStep.Consultation, "opd.consultation_outcome_pending"), (OutpatientStep.ConsultationBill, "opd.consultation_bill_pending")]);
        data.GetType().GetProperty("visitId")!.GetValue(data).ShouldBe(visit.Id);
    }

    [Fact]
    public void The_doctors_start_and_finish_are_refused_with_their_own_codes_and_let_through_once_their_steps_are_done()
    {
        var visit = NewVisit();
        var reports = Reports(visit);
        reports[1] = PendingVitals();
        var steps = OutpatientJourneyService.Assemble(reports, []);

        OutpatientJourneyService.Refusal(visit, steps, OutpatientGate.StartConsultation).ShouldNotBeNull().Code.ShouldBe("opd.vitals_required");
        OutpatientJourneyService.Refusal(visit, steps, OutpatientGate.ConcludeConsultation).ShouldNotBeNull().Code.ShouldBe("opd.consultation_outcome_required");

        var done = OutpatientJourneyService.Assemble(Reports(visit), []);
        OutpatientJourneyService.Refusal(visit, done, OutpatientGate.StartConsultation).ShouldBeNull();
    }

    [Theory]
    [InlineData(VisitOrigin.Appointment, false, "Checked in from the appointment")]
    [InlineData(VisitOrigin.WalkIn, false, "Registered as a walk-in")]
    [InlineData(null, true, "Checked in from the appointment")]
    [InlineData(null, false, "Checked in (whether booked or a walk-in was not recorded)")]
    public void The_check_in_says_how_the_patient_came(VisitOrigin? origin, bool fromAppointment, string summary)
    {
        var checkIn = OutpatientJourneyService.CheckIn(NewVisit(origin, fromAppointment ? Guid.CreateVersion7() : null));

        (checkIn.Step, checkIn.Status, checkIn.Summary, checkIn.At).ShouldBe((OutpatientStep.CheckIn, OutpatientStepStatus.Done, summary, (DateTimeOffset?)Now));
    }

    [Fact]
    public void An_override_keeps_what_was_pending_and_why_and_tells_the_other_modules()
    {
        var visit = NewVisit();
        var userId = Guid.CreateVersion7();
        var pending = OutpatientStepReport.Pending(OutpatientStep.PharmacyBill, "opd.pharmacy_bill_pending", "Invoice PH-1: Rs.46 due: collect it at the pharmacy counter.");

        var record = VisitJourneyOverride.Record(visit, pending, "  The patient pays tomorrow, on the superintendent's word  ", userId, Now);

        (record.VisitId, record.PatientId, record.FacilityId, record.Step, record.HoldCode, record.Pending, record.Reason).ShouldBe(
            (visit.Id, visit.PatientId, visit.FacilityId, OutpatientStep.PharmacyBill, "opd.pharmacy_bill_pending", pending.Summary,
                "The patient pays tomorrow, on the superintendent's word"));
        var raised = record.DomainEvents.OfType<VisitJourneyHoldOverridden>().ShouldHaveSingleItem();
        raised.ShouldBe(new VisitJourneyHoldOverridden(
            visit.Id, visit.PatientId, visit.FacilityId, OutpatientStep.PharmacyBill, "opd.pharmacy_bill_pending", record.Reason, userId, Now) with
        {
            OccurredAt = raised.OccurredAt,
        });
    }

    [Fact]
    public void An_override_names_a_step_other_than_the_check_in_and_gives_its_reason_in_a_sentence()
    {
        var validator = new OverrideJourneyStepRequestValidator();

        validator.Validate(new OverrideJourneyStepRequest(OutpatientStep.Vitals, "The BP apparatus is broken today")).IsValid.ShouldBeTrue();
        validator.Validate(new OverrideJourneyStepRequest(OutpatientStep.CheckIn, "The BP apparatus is broken today")).IsValid.ShouldBeFalse();
        validator.Validate(new OverrideJourneyStepRequest(OutpatientStep.Vitals, "Broken")).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void A_walk_in_is_never_checked_in_from_an_appointment_and_an_appointment_is_never_a_walk_in()
    {
        var validator = new CreateVisitRequestValidator(new FixedTime(Now));
        CreateVisitRequest Visit(Guid? appointmentId, VisitOrigin? origin) => new(
            Guid.CreateVersion7(), VisitType.OutPatient, Guid.CreateVersion7(), null, appointmentId, PayerType.Self, null, ReferralSource.Self, null, "Fever", false, null, null,
            TokenPriority.Normal, Origin: origin);

        validator.Validate(Visit(null, VisitOrigin.WalkIn)).IsValid.ShouldBeTrue();
        validator.Validate(Visit(Guid.CreateVersion7(), VisitOrigin.Appointment)).IsValid.ShouldBeTrue();
        validator.Validate(Visit(Guid.CreateVersion7(), null)).IsValid.ShouldBeTrue("an appointment says how the patient came");
        validator.Validate(Visit(null, VisitOrigin.Appointment)).IsValid.ShouldBeFalse();
        validator.Validate(Visit(Guid.CreateVersion7(), VisitOrigin.WalkIn)).IsValid.ShouldBeFalse();
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
