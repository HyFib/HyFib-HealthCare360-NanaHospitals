using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Dialysis;
using HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Support;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Dialysis;

public sealed class DialysisSessionTests
{
    private static readonly Guid Patient = Guid.CreateVersion7();

    private static DialysisSession Scheduled() => new() { PatientId = Patient, SessionNumber = "NHDL26000001", Status = DialysisSessionStatus.Scheduled };

    private static DialysisMachine Machine(SeroStatus sero = SeroStatus.Negative) =>
        new() { Code = "HD-01", SeroDedication = sero, Status = DialysisMachineStatus.Available };

    /// <summary>A patient whose status was confirmed today: the re-screening is not due.</summary>
    private static SeroCheck Fresh(SeroStatus status) => SeroCheck.Current(status, TestData.Today);

    private static SeroCheck Overdue(string? reason = null, bool doctor = true, SeroStatus status = SeroStatus.Negative) =>
        new(status, TestData.Today.AddDays(-120), TestData.Today,
            reason is null ? null : new RescreeningOverride(reason, Guid.CreateVersion7(), "Dr. Meena Iyer", doctor));

    private static DialysisSession Ready()
    {
        var session = Scheduled();
        session.RecordPreAssessment(new PreDialysisAssessment(60m, 140, 80, 80, null, null), TestData.Now).IsSuccess.ShouldBeTrue();
        return session;
    }

    private static Dialyzer OwnDialyzer() => new() { PatientId = Patient, SerialNumber = "FX8-1", MaxUses = 8 };

    private static DialysisSession Running(DialysisMachine machine)
    {
        var session = Scheduled();
        session.RecordPreAssessment(new PreDialysisAssessment(64.2m, 150, 90, 82, 36.8m, 2500), TestData.Now).IsSuccess.ShouldBeTrue();
        session.Start(machine, OwnDialyzer(), Fresh(SeroStatus.Negative), 2000, 500, TestData.Staff()).IsSuccess.ShouldBeTrue();
        return session;
    }

    [Fact]
    public void Session_cannot_start_without_the_pre_dialysis_assessment() =>
        Scheduled().Start(Machine(), OwnDialyzer(), Fresh(SeroStatus.Negative), null, null, TestData.Staff()).Error!.Code
            .ShouldBe("dialysis.pre_assessment_missing");

    [Fact]
    public void Positive_patient_cannot_be_connected_to_a_negative_machine()
    {
        var session = Scheduled();
        session.RecordPreAssessment(new PreDialysisAssessment(60m, 140, 80, 80, null, null), TestData.Now).IsSuccess.ShouldBeTrue();
        var dialyzer = OwnDialyzer();

        var result = session.Start(Machine(SeroStatus.Negative), dialyzer, Fresh(SeroStatus.HCV), null, null, TestData.Staff());

        result.Error!.Code.ShouldBe("dialysis.sero_mismatch");
        session.Status.ShouldBe(DialysisSessionStatus.Scheduled);
        dialyzer.UsesCount.ShouldBe(0, "nothing is consumed when the safety check fails");
    }

    [Fact]
    public void Machine_assignment_is_sero_checked_at_scheduling() =>
        Scheduled().AssignMachine(Machine(SeroStatus.HIV), SeroStatus.Negative).Error!.Code.ShouldBe("dialysis.sero_mismatch");

    [Fact]
    public void Starting_records_machine_dialyzer_use_number_and_performer()
    {
        var machine = Machine();

        var session = Running(machine);

        session.Status.ShouldBe(DialysisSessionStatus.InProgress);
        session.DialyzerUseNumber.ShouldBe(1);
        session.MachineId.ShouldBe(machine.Id);
        session.PerformedByName.ShouldBe("Sr. Anita Joseph");
        machine.Status.ShouldBe(DialysisMachineStatus.InUse);
    }

    [Fact]
    public void Another_patients_dialyzer_blocks_the_start()
    {
        var session = Scheduled();
        session.RecordPreAssessment(new PreDialysisAssessment(60m, 140, 80, 80, null, null), TestData.Now).IsSuccess.ShouldBeTrue();
        var foreign = new Dialyzer { PatientId = Guid.CreateVersion7(), SerialNumber = "X", MaxUses = 8 };

        session.Start(Machine(), foreign, Fresh(SeroStatus.Negative), null, null, TestData.Staff()).Error!.Code.ShouldBe("dialyzer.other_patient");
    }

    [Fact]
    public void Completion_derives_ultrafiltration_from_weight_loss_and_frees_the_machine_for_disinfection()
    {
        var machine = Machine();
        var session = Running(machine);
        session.AddReadings([new DialysisReading(TestData.Now.AddHours(1), 130, 80, 84, 300, 600, 150, -120, 80, null)]).IsSuccess.ShouldBeTrue();

        session.Complete(new PostDialysisAssessment(61.7m, 128, 78, 80, null), [DialysisComplication.MuscleCramps], null, machine, TestData.Now.AddHours(4))
            .IsSuccess.ShouldBeTrue();

        session.Status.ShouldBe(DialysisSessionStatus.Completed);
        session.UfAchievedMl.ShouldBe(2500);
        session.DurationMinutes.ShouldBe(240);
        session.Readings.ShouldHaveSingleItem();
        machine.Status.ShouldBe(DialysisMachineStatus.Available);
        machine.NeedsDisinfection.ShouldBeTrue();
    }

    [Fact]
    public void Complication_other_needs_a_description()
    {
        var machine = Machine();
        var session = Running(machine);

        session.Complete(new PostDialysisAssessment(62m, 120, 80, null, 2000), [DialysisComplication.Other], " ", machine, TestData.Now.AddHours(4))
            .Error!.Fields!.ShouldContainKey("complicationNotes");
    }

    [Fact]
    public void Readings_are_only_taken_while_running() =>
        Scheduled().AddReadings([new DialysisReading(TestData.Now, 120, 80, 80, 300, 500, null, null, null, null)]).IsFailure.ShouldBeTrue();

    [Fact]
    public void Missed_and_cancelled_sessions_are_distinguished()
    {
        var missed = Scheduled();
        missed.Cancel("Did not come", patientDidNotCome: true).IsSuccess.ShouldBeTrue();
        missed.Status.ShouldBe(DialysisSessionStatus.Missed);

        var cancelled = Scheduled();
        cancelled.Cancel("Admitted to ICU", patientDidNotCome: false).IsSuccess.ShouldBeTrue();
        cancelled.Status.ShouldBe(DialysisSessionStatus.Cancelled);
    }

    [Fact]
    public void Running_session_cannot_be_cancelled() =>
        Running(Machine()).Cancel("Too late", false).IsFailure.ShouldBeTrue();

    [Fact]
    public void Overdue_rescreening_of_a_sero_negative_patient_refuses_the_start_and_consumes_nothing()
    {
        var session = Ready();
        var dialyzer = OwnDialyzer();
        var machine = Machine();

        var result = session.Start(machine, dialyzer, Overdue(), null, null, TestData.Staff());

        result.Error!.Code.ShouldBe("dialysis.rescreening_overdue");
        session.Status.ShouldBe(DialysisSessionStatus.Scheduled);
        session.RescreeningOverdue.ShouldBeFalse();
        dialyzer.UsesCount.ShouldBe(0);
        machine.Status.ShouldBe(DialysisMachineStatus.Available);
    }

    [Fact]
    public void A_patient_never_tested_is_overdue_too() =>
        Ready().Start(Machine(), OwnDialyzer(), new SeroCheck(SeroStatus.Negative, null, TestData.Today), null, null, TestData.Staff()).Error!.Code
            .ShouldBe("dialysis.rescreening_overdue");

    [Fact]
    public void A_doctors_clinical_reason_starts_the_session_and_the_session_records_it()
    {
        var session = Ready();

        session.Start(Machine(), OwnDialyzer(), Overdue("  Sample drawn this morning, result pending  "), null, null, TestData.Staff()).IsSuccess.ShouldBeTrue();

        session.Status.ShouldBe(DialysisSessionStatus.InProgress);
        session.RescreeningOverdue.ShouldBeTrue();
        session.RescreeningOverrideReason.ShouldBe("Sample drawn this morning, result pending");
        session.RescreeningOverrideByName.ShouldBe("Dr. Meena Iyer");
        session.RescreeningOverrideByUserId.ShouldNotBeNull();
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("         ")]
    public void A_reason_under_ten_characters_does_not_start_the_session(string reason)
    {
        var result = Ready().Start(Machine(), OwnDialyzer(), Overdue(reason), null, null, TestData.Staff());

        result.IsFailure.ShouldBeTrue();
        result.Error!.Code.ShouldBeOneOf("dialysis.rescreening_overdue", "validation");
    }

    [Fact]
    public void Only_a_doctor_goes_ahead_on_a_reason()
    {
        var session = Ready();

        session.Start(Machine(), OwnDialyzer(), Overdue("Sample drawn, result pending", doctor: false), null, null, TestData.Staff()).Error!.Code
            .ShouldBe("dialysis.rescreening_override_doctor");
        session.Status.ShouldBe(DialysisSessionStatus.Scheduled);
    }

    [Fact]
    public void A_current_rescreening_needs_no_reason_and_a_stale_override_is_cleared()
    {
        var session = Ready();
        session.RescreeningOverdue = true;
        session.RescreeningOverrideReason = "earlier";

        session.Start(Machine(), OwnDialyzer(), Fresh(SeroStatus.Negative), null, null, TestData.Staff()).IsSuccess.ShouldBeTrue();

        session.RescreeningOverdue.ShouldBeFalse();
        session.RescreeningOverrideReason.ShouldBeNull();
    }

    [Fact]
    public void A_positive_patient_with_an_old_result_is_not_blocked_by_the_rescreening()
    {
        var session = Ready();

        session.Start(Machine(SeroStatus.HCV), OwnDialyzer(), Overdue(status: SeroStatus.HCV), null, null, TestData.Staff()).IsSuccess.ShouldBeTrue();
        session.RescreeningOverdue.ShouldBeFalse();
    }

    [Fact]
    public void Scheduling_checks_the_rescreening_and_records_the_override()
    {
        Scheduled().CheckRescreening(Overdue()).Error!.Code.ShouldBe("dialysis.rescreening_overdue");

        var session = Scheduled();
        session.CheckRescreening(Overdue("Sample drawn, result pending")).IsSuccess.ShouldBeTrue();
        session.RescreeningOverdue.ShouldBeTrue();
        session.RescreeningOverrideReason.ShouldBe("Sample drawn, result pending");
    }

    [Fact]
    public void A_patient_awaiting_serology_is_scheduled_and_started_only_on_an_awaiting_serology_machine()
    {
        foreach (var dedication in new[] { SeroStatus.Negative, SeroStatus.HBsAg, SeroStatus.HCV, SeroStatus.HIV })
        {
            Scheduled().AssignMachine(Machine(dedication), SeroStatus.AwaitingSerology).Error!.Code.ShouldBe("dialysis.sero_mismatch");
            Ready().Start(Machine(dedication), OwnDialyzer(), new SeroCheck(SeroStatus.AwaitingSerology, null, TestData.Today), null, null, TestData.Staff())
                .Error!.Code.ShouldBe("dialysis.sero_mismatch");
        }

        var awaiting = Machine(SeroStatus.AwaitingSerology);
        Scheduled().AssignMachine(awaiting, SeroStatus.AwaitingSerology).IsSuccess.ShouldBeTrue();
        var session = Ready();
        session.Start(awaiting, OwnDialyzer(), new SeroCheck(SeroStatus.AwaitingSerology, null, TestData.Today), null, null, TestData.Staff()).IsSuccess.ShouldBeTrue();
        session.RescreeningOverdue.ShouldBeFalse("a patient awaiting their first result has nothing to rescreen");
    }

    [Fact]
    public void A_negative_patient_never_takes_the_awaiting_serology_machine() =>
        Scheduled().AssignMachine(Machine(SeroStatus.AwaitingSerology), SeroStatus.Negative).Error!.Code.ShouldBe("dialysis.sero_mismatch");
}
