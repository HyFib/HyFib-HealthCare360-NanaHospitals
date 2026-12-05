using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Clinical.Tests;

/// <summary>
/// Clinical's steps of an out-patient visit's journey (SRS 2.3.D): the vitals a visit needs before the doctor and the
/// exceptions that need none (OPW-02, OPW-03), and the consultation's outcome (OPW-04), each telling the other modules when
/// it is resolved.
/// </summary>
public sealed class OutpatientJourneyStepsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 4, 30, 0, TimeSpan.Zero);
    private static readonly Guid Facility = Guid.CreateVersion7();
    private static readonly Guid Visit = Guid.CreateVersion7();
    private static readonly Guid Patient = Guid.CreateVersion7();
    private static readonly Guid Nurse = Guid.CreateVersion7();

    private static OutpatientVisitFacts Facts(bool urgent = false, bool teleconsultation = false) =>
        new(Visit, Patient, Facility, "OP-2026-000042", urgent, teleconsultation, FreeFollowUp: false, PayerCovers: false);

    [Fact]
    public void A_visit_without_vital_signs_waits_for_the_nurse()
    {
        var vitals = ClinicalJourneySource.Vitals(Facts());

        (vitals.Step, vitals.Status, vitals.HoldCode).ShouldBe((OutpatientStep.Vitals, OutpatientStepStatus.Pending, "opd.vitals_pending"));
        vitals.Summary.ShouldContain("records why they were not taken");
    }

    [Fact]
    public void An_emergency_or_priority_token_and_a_teleconsultation_need_no_vital_signs_before_the_doctor()
    {
        var urgent = ClinicalJourneySource.Vitals(Facts(urgent: true));
        var remote = ClinicalJourneySource.Vitals(Facts(teleconsultation: true));

        (urgent.Status, urgent.HoldCode).ShouldBe((OutpatientStepStatus.NotApplicable, (string?)null));
        urgent.Summary.ShouldContain("emergency or priority token");
        (remote.Status, remote.HoldCode).ShouldBe((OutpatientStepStatus.NotApplicable, (string?)null));
        remote.Summary.ShouldContain("teleconsultation");
    }

    [Fact]
    public void A_set_of_vital_signs_taken_for_a_visit_resolves_its_vitals_and_one_taken_outside_a_visit_does_not()
    {
        var forVisit = new VitalSigns { PatientId = Patient, FacilityId = Facility, VisitId = Visit, RecordedAt = Now, RecordedByUserId = Nurse, Pulse = 88 };
        var outside = new VitalSigns { PatientId = Patient, FacilityId = Facility, RecordedAt = Now, RecordedByUserId = Nurse, Pulse = 88 };

        forVisit.MarkRecorded(null);
        outside.MarkRecorded(null);

        var resolved = forVisit.DomainEvents.OfType<VisitVitalsResolved>().ShouldHaveSingleItem();
        resolved.ShouldBe(new VisitVitalsResolved(Visit, Patient, Facility, forVisit.Id, null, Nurse, Now) with { OccurredAt = resolved.OccurredAt });
        outside.DomainEvents.OfType<VisitVitalsResolved>().ShouldBeEmpty();
        outside.DomainEvents.OfType<VitalSignsRecorded>().ShouldHaveSingleItem();
    }

    [Fact]
    public void Why_the_vital_signs_were_not_taken_is_kept_trimmed_and_resolves_the_visits_vitals()
    {
        var record = VitalsNotTaken.Record(Facility, Visit, Patient, "  The patient refused the BP cuff  ", Nurse, Now);

        (record.FacilityId, record.VisitId, record.PatientId, record.Reason, record.RecordedByUserId, record.RecordedAt).ShouldBe(
            (Facility, Visit, Patient, "The patient refused the BP cuff", Nurse, Now));
        var resolved = record.DomainEvents.OfType<VisitVitalsResolved>().ShouldHaveSingleItem();
        resolved.ShouldBe(new VisitVitalsResolved(Visit, Patient, Facility, null, "The patient refused the BP cuff", Nurse, Now) with
        {
            OccurredAt = resolved.OccurredAt,
        });
    }

    [Fact]
    public void A_consultation_ending_without_medicines_concludes_it_and_keeps_the_doctors_advice_if_any()
    {
        var doctor = Guid.CreateVersion7();
        var practitioner = Guid.CreateVersion7();

        var advised = NoMedicinesPrescribed.Record(Facility, Visit, Patient, practitioner, "  Advice and review in a week  ", doctor, Now);
        var silent = NoMedicinesPrescribed.Record(Facility, Visit, Patient, null, "   ", doctor, Now);

        (advised.Note, advised.PractitionerId).ShouldBe(("Advice and review in a week", (Guid?)practitioner));
        silent.Note.ShouldBeNull();
        var concluded = advised.DomainEvents.OfType<VisitConsultationConcluded>().ShouldHaveSingleItem();
        concluded.ShouldBe(new VisitConsultationConcluded(Visit, Patient, Facility, null, NoMedicinesPrescribed: true, doctor, Now) with
        {
            OccurredAt = concluded.OccurredAt,
        });
    }

    [Fact]
    public void Signing_a_visits_out_patient_prescription_concludes_the_consultation_and_an_in_patient_or_refill_one_does_not()
    {
        var signature = new PrescriptionSignature(Guid.CreateVersion7(), "token-abcdefghijklmnop", null, "[]", false);
        Prescription Draft(Action<Prescription> shape)
        {
            var prescription = new Prescription
            {
                FacilityId = Facility,
                PrescriptionNumber = "NHRX260000042",
                PatientId = Patient,
                PractitionerId = Guid.CreateVersion7(),
                VisitId = Visit,
            };
            shape(prescription);
            prescription.ReplaceItems(
            [
                new PrescriptionItem
                {
                    DrugName = "Dolo 650", GenericName = "Paracetamol", Strength = "650 mg", Dose = "1 tab", Frequency = DoseFrequency.TDS, DurationDays = 3,
                    Quantity = 9,
                },
            ]);
            return prescription;
        }

        var visits = Draft(_ => { });
        var inpatient = Draft(p => (p.IsInpatient, p.AdmissionId) = (true, Guid.CreateVersion7()));
        var refill = Draft(p => p.RefillOfPrescriptionId = Guid.CreateVersion7());

        visits.Sign(signature, Now).IsSuccess.ShouldBeTrue();
        inpatient.Sign(signature, Now).IsSuccess.ShouldBeTrue();
        refill.Sign(signature, Now).IsSuccess.ShouldBeTrue();

        var concluded = visits.DomainEvents.OfType<VisitConsultationConcluded>().ShouldHaveSingleItem();
        concluded.ShouldBe(new VisitConsultationConcluded(Visit, Patient, Facility, visits.Id, NoMedicinesPrescribed: false, signature.UserId, Now) with
        {
            OccurredAt = concluded.OccurredAt,
        });
        inpatient.DomainEvents.OfType<VisitConsultationConcluded>().ShouldBeEmpty();
        refill.DomainEvents.OfType<VisitConsultationConcluded>().ShouldBeEmpty();
    }
}
