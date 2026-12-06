using System.Globalization;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Services;

namespace HyFib.HealthCare360.Modules.Inpatient.Tests;

public sealed class MedicationTests
{
    private static DateTimeOffset At(int day, int hour, int minute = 0) => IndiaClock.AtLocal(new DateOnly(2026, 9, day), new TimeOnly(hour, minute));

    /// <summary>The ward's grace period when the hospital sets none (<c>inpatient.marGraceMinutes</c>).</summary>
    private static readonly TimeSpan Grace = MarRules.DefaultGrace;

    [Theory]
    [InlineData("OD", "09:00")]
    [InlineData("BD", "09:00,21:00")]
    [InlineData("b.d.", "09:00,21:00")]
    [InlineData("TDS", "08:00,14:00,20:00")]
    [InlineData("tid", "08:00,14:00,20:00")]
    [InlineData("QID", "06:00,12:00,18:00,22:00")]
    [InlineData("HS", "22:00")]
    [InlineData("Once daily", "09:00")]
    [InlineData("1-0-1", "08:00,20:00")]
    [InlineData("0-0-1", "20:00")]
    [InlineData("1-1-1", "08:00,14:00,20:00")]
    [InlineData("½-0-½", "08:00,20:00")]
    [InlineData("1-1-1-1", "06:00,12:00,18:00,22:00")]
    [InlineData("Q8H", "06:00,14:00,22:00")]
    [InlineData("q6h", "00:00,06:00,12:00,18:00")]
    [InlineData("Q4H", "02:00,06:00,10:00,14:00,18:00,22:00")]
    [InlineData("12 hourly", "08:00,20:00")]
    [InlineData("SOS", "")]
    [InlineData("PRN", "")]
    [InlineData("As directed", "")]
    [InlineData("STAT", "")]
    [InlineData("weekly", "")]
    [InlineData("", "")]
    public void Frequencies_map_to_ward_medication_rounds(string frequency, string expected) =>
        string.Join(',', DoseSchedule.TimesOfDay(frequency).Select(t => t.ToString("HH:mm", CultureInfo.InvariantCulture))).ShouldBe(expected);

    [Fact]
    public void A_schedule_runs_across_midnight()
    {
        var doses = DoseSchedule.Between("BD", At(25, 10), At(26, 10));

        doses.ShouldBe([At(25, 21), At(26, 9)]);
    }

    [Fact]
    public void A_schedule_stops_at_the_end_of_the_order() =>
        DoseSchedule.Between("TDS", At(25, 7), At(26, 7), orderEnd: At(25, 15)).ShouldBe([At(25, 8), At(25, 14)]);

    [Fact]
    public void A_schedule_never_starts_before_the_order() =>
        DoseSchedule.Between("QID", At(25, 0), At(26, 0), orderStart: At(25, 13)).ShouldBe([At(25, 18), At(25, 22)]);

    [Fact]
    public void Stat_is_a_single_dose_now()
    {
        DoseSchedule.IsImmediate("stat").ShouldBeTrue();
        DoseSchedule.Between("STAT", At(25, 10, 17), At(26, 10, 17)).ShouldBe([At(25, 10, 17)]);
    }

    [Fact]
    public void As_needed_medicines_are_never_scheduled()
    {
        DoseSchedule.IsAsNeeded("s.o.s").ShouldBeTrue();
        DoseSchedule.Between("SOS", At(25, 10), At(26, 10)).ShouldBeEmpty();
        new MedicationOrder { Frequency = "PRN" }.IsAsNeeded.ShouldBeTrue();
    }

    [Fact]
    public void A_given_dose_records_the_time_and_the_nurse()
    {
        var dose = Due(At(25, 9));
        var nurse = Guid.NewGuid();

        dose.Record(Given(), nurse, "Sr. Anitha", requiresWitness: false, At(25, 9, 10), Grace).IsSuccess.ShouldBeTrue();

        dose.Status.ShouldBe(MarStatus.Given);
        dose.AdministeredAt.ShouldBe(At(25, 9, 10));
        dose.RecordedBy.ShouldBe(nurse);
        dose.RecordedByName.ShouldBe("Sr. Anitha");
    }

    [Fact]
    public void A_dose_on_the_round_is_not_charted_as_given_more_than_the_grace_period_before_it_is_due()
    {
        // A 21:00 dose charted as given at 14:00 was accepted, hours before its round (medication-safety-6).
        var early = Due(At(25, 21)).Record(Given(), null, null, requiresWitness: false, At(25, 14), Grace);
        early.Error!.Code.ShouldBe("mar.too_early");
        early.Error.Message.ShouldContain("it can be charted as given from 25-09-2026 20:30");

        // Nor by a time written as given hours before it, whenever it is recorded.
        Due(At(25, 21)).Record(Given() with { AdministeredAt = At(25, 15) }, null, null, false, At(25, 22), Grace).Error!.Code.ShouldBe("mar.too_early");

        // The bound is the ward's grace period, 30 minutes unless the hospital sets another (SRS revision 2.5): 45 minutes early
        // is refused, 30 is charted, and a ward with an hour's grace charts it 45 minutes early.
        Due(At(25, 21)).Record(Given(), null, null, false, At(25, 20, 15), Grace).Error!.Code.ShouldBe("mar.too_early");
        Due(At(25, 21)).Record(Given(), null, null, false, At(25, 20, 30), Grace).IsSuccess.ShouldBeTrue();
        Due(At(25, 21)).Record(Given(), null, null, false, At(25, 20, 15), TimeSpan.FromHours(1)).IsSuccess.ShouldBeTrue();
        Due(At(25, 21)).Record(Given(), null, null, false, At(26, 1), Grace).IsSuccess.ShouldBeTrue("a late dose is charted as given");
    }

    [Fact]
    public void A_dose_on_the_round_may_be_held_ahead_and_an_extra_dose_is_not_judged_by_a_round()
    {
        Due(At(25, 21)).Record(new MarOutcome(MarStatus.Held, null, "NPO from midnight for surgery", null, null, null), null, null, false, At(25, 14), Grace)
            .IsSuccess.ShouldBeTrue();

        var extra = Due(At(25, 21));
        extra.IsAdHoc = true;
        extra.Record(Given(), null, null, false, At(25, 14), Grace).IsSuccess.ShouldBeTrue();
    }

    [Theory]
    [InlineData(MarStatus.Held)]
    [InlineData(MarStatus.Refused)]
    [InlineData(MarStatus.Missed)]
    public void A_dose_not_given_needs_a_reason(MarStatus outcome)
    {
        var dose = Due(At(25, 9));

        dose.Record(new MarOutcome(outcome, null, " ", null, null, null), null, null, false, At(25, 9), Grace).Error!.Code.ShouldBe("mar.reason_required");
        dose.Record(new MarOutcome(outcome, null, "NPO for surgery", null, null, null), null, null, false, At(25, 9), Grace).IsSuccess.ShouldBeTrue();
        dose.AdministeredAt.ShouldBeNull();
        dose.Reason.ShouldBe("NPO for surgery");
    }

    [Fact]
    public void Controlled_drugs_need_a_witness()
    {
        var dose = Due(At(25, 9));

        dose.Record(Given(), null, null, requiresWitness: true, At(25, 9), Grace).Error!.Code.ShouldBe("mar.witness_required");
        var witness = new MarWitness(Guid.Parse("01923a4b-0000-7000-8000-0000000000a7"), "Sr. Mary");
        dose.Record(Given() with { Witness = witness }, null, null, requiresWitness: true, At(25, 9), Grace).IsSuccess.ShouldBeTrue();
        (dose.WitnessUserId, dose.WitnessName).ShouldBe((witness.UserId, "Sr. Mary"));
    }

    [Fact]
    public void A_dose_is_recorded_only_once()
    {
        var dose = Due(At(25, 9));
        dose.Record(Given(), null, null, false, At(25, 9), Grace);

        dose.Record(Given(), null, null, false, At(25, 9, 5), Grace).Error!.Code.ShouldBe("mar.already_recorded");
    }

    [Fact]
    public void Administration_cannot_be_documented_in_the_future() =>
        Due(At(25, 9)).Record(Given() with { AdministeredAt = At(25, 11) }, null, null, false, At(25, 9), Grace).Error!.Code.ShouldBe("mar.future");

    [Fact]
    public void Due_and_cancelled_are_not_outcomes() =>
        Due(At(25, 9)).Record(new MarOutcome(MarStatus.Cancelled, null, "x", null, null, null), null, null, false, At(25, 9), Grace).Error!.Code.ShouldBe("mar.invalid_outcome");

    [Fact]
    public void A_due_dose_is_overdue_after_the_grace_period()
    {
        var dose = Due(At(25, 9));
        var grace = TimeSpan.FromMinutes(30);

        dose.IsOverdue(At(25, 9, 30), grace).ShouldBeFalse();
        dose.IsOverdue(At(25, 9, 31), grace).ShouldBeTrue();
        dose.Record(Given(), null, null, false, At(25, 9, 45), Grace);
        dose.IsOverdue(At(25, 12), grace).ShouldBeFalse();
    }

    [Fact]
    public void Stopping_an_order_cancels_only_doses_still_due()
    {
        var order = new MedicationOrder { Status = MedicationOrderStatus.Active, Frequency = "BD" };
        var given = Due(At(25, 9));
        given.Record(Given(), null, null, false, At(25, 9), Grace);
        var pending = Due(At(25, 21));

        order.Stop(null, "Course completed", At(25, 12)).IsSuccess.ShouldBeTrue();
        given.CancelIfDue("Medication order stopped");
        pending.CancelIfDue("Medication order stopped");

        given.Status.ShouldBe(MarStatus.Given);
        pending.Status.ShouldBe(MarStatus.Cancelled);
        order.Stop(null, "again", At(25, 13)).Error!.Code.ShouldBe("medication.not_active");
    }

    [Theory]
    [InlineData(8, 0, NursingShift.Morning)]
    [InlineData(13, 59, NursingShift.Morning)]
    [InlineData(14, 0, NursingShift.Evening)]
    [InlineData(19, 59, NursingShift.Evening)]
    [InlineData(20, 0, NursingShift.Night)]
    [InlineData(2, 0, NursingShift.Night)]
    [InlineData(7, 59, NursingShift.Night)]
    public void Nursing_shifts_follow_ist_wall_clock(int hour, int minute, NursingShift expected) =>
        NursingShifts.At(At(25, hour, minute)).ShouldBe(expected);

    [Fact]
    public void Work_after_midnight_belongs_to_the_previous_night_shift()
    {
        NursingShifts.DutyDate(At(26, 2)).ShouldBe(new DateOnly(2026, 9, 25));
        NursingShifts.DutyDate(At(26, 8)).ShouldBe(new DateOnly(2026, 9, 26));
    }

    [Fact]
    public void A_note_written_in_a_later_shift_is_a_late_entry()
    {
        NursingNote.IsLate(At(25, 10), At(25, 11)).ShouldBeFalse();
        NursingNote.IsLate(At(25, 10), At(25, 15)).ShouldBeTrue();
        NursingNote.IsLate(At(25, 23), At(26, 3)).ShouldBeFalse();
    }

    [Fact]
    public void A_handover_is_acknowledged_by_the_receiving_nurse_only_once()
    {
        var outgoing = Guid.NewGuid();
        var handover = new ShiftHandover { HandedOverBy = outgoing, Situation = "Post-op day 1, stable" };

        handover.Acknowledge(outgoing, "Sr. A", At(25, 14)).Error!.Code.ShouldBe("handover.self");
        handover.Acknowledge(Guid.NewGuid(), "Sr. B", At(25, 14)).IsSuccess.ShouldBeTrue();
        handover.Acknowledge(Guid.NewGuid(), "Sr. C", At(25, 14, 5)).Error!.Code.ShouldBe("handover.acknowledged");
    }

    [Fact]
    public void A_dose_with_no_order_or_of_a_high_risk_order_is_witnessed()
    {
        MarRules.RequiresWitness(null).ShouldBeTrue("nobody prescribed it: the second nurse is the only other check");
        MarRules.RequiresWitness(Order()).ShouldBeFalse();
        MarRules.RequiresWitness(Order(highAlert: true)).ShouldBeTrue();
        MarRules.RequiresWitness(Order(controlled: true)).ShouldBeTrue();
    }

    [Fact]
    public void A_high_risk_verbal_order_gives_no_dose_until_countersigned_unless_it_is_an_emergency()
    {
        var doctor = Guid.NewGuid();
        var order = Order(highAlert: true, mode: MedicationOrderMode.Telephone);

        order.AwaitingCountersignature.ShouldBeTrue();
        order.CanGiveDose().Error!.Code.ShouldBe("medication.awaiting_countersignature");
        order.DosesHeld.ShouldBeTrue();
        Order(highAlert: true, mode: MedicationOrderMode.Verbal, emergency: true).CanGiveDose().IsSuccess.ShouldBeTrue();
        Order(mode: MedicationOrderMode.Verbal).CanGiveDose().IsSuccess.ShouldBeTrue("an ordinary medicine is given before the doctor countersigns");

        order.Countersign(doctor, "Dr. Rao", At(25, 11)).IsSuccess.ShouldBeTrue();
        (order.AwaitingCountersignature, order.CountersignedBy, order.CountersignedByName).ShouldBe((false, (Guid?)doctor, "Dr. Rao"));
        order.CanGiveDose().IsSuccess.ShouldBeTrue();
        order.Countersign(doctor, "Dr. Rao", At(25, 12)).Error!.Code.ShouldBe("medication.already_countersigned");
        Order().Countersign(doctor, "Dr. Rao", At(25, 11)).Error!.Code.ShouldBe("medication.not_verbal");
    }

    [Fact]
    public void A_verbal_order_past_its_time_is_overdue_until_countersigned()
    {
        var order = Order(mode: MedicationOrderMode.Verbal);
        order.CountersignDueAt = At(26, 10);

        order.CountersignOverdue(At(26, 10)).ShouldBeFalse();
        order.CountersignOverdue(At(26, 10, 1)).ShouldBeTrue();
        order.Countersign(Guid.NewGuid(), "Dr. Rao", At(26, 12)).IsSuccess.ShouldBeTrue();
        order.CountersignOverdue(At(26, 12)).ShouldBeFalse();
    }

    [Fact]
    public void A_nurses_stop_holds_the_doses_until_the_doctor_confirms_or_declines_it()
    {
        var nurse = Guid.NewGuid();
        var order = Order();

        order.RequestStop(nurse, "Sr. Anitha", " Rash after the second dose ", At(25, 10), At(26, 10)).IsSuccess.ShouldBeTrue();
        (order.StopPending, order.Status, order.StopRequestReason).ShouldBe((true, MedicationOrderStatus.Active, "Rash after the second dose"));
        order.CanGiveDose().Error!.Code.ShouldBe("medication.stop_pending");
        order.StopCountersignOverdue(At(26, 11)).ShouldBeTrue();
        order.RequestStop(nurse, "Sr. Anitha", "again", At(25, 11), At(26, 11)).Error!.Code.ShouldBe("medication.stop_pending");

        order.DeclineStop().IsSuccess.ShouldBeTrue();
        (order.StopPending, order.StopRequestedAt, order.CanGiveDose().IsSuccess).ShouldBe((false, (DateTimeOffset?)null, true));
        order.DeclineStop().Error!.Code.ShouldBe("medication.no_stop_pending");

        var doctor = Guid.NewGuid();
        order.RequestStop(nurse, "Sr. Anitha", "Rash", At(25, 12), At(26, 12)).IsSuccess.ShouldBeTrue();
        order.ConfirmStop(doctor, At(25, 13)).IsSuccess.ShouldBeTrue();
        (order.Status, order.StoppedBy, order.StopReason, order.StopRequestedBy).ShouldBe((MedicationOrderStatus.Stopped, (Guid?)doctor, "Rash", (Guid?)nurse));
        order.StopPending.ShouldBeFalse();
        order.ConfirmStop(doctor, At(25, 14)).Error!.Code.ShouldBe("medication.no_stop_pending");
    }

    [Fact]
    public void A_stopped_order_gives_no_dose_and_a_dose_cancelled_with_it_is_not_recorded()
    {
        // Ceftriaxone BD: the 09:00 dose is not given yet when the doctor stops the order at 09:20, for a rash.
        var order = Order();
        var dose = Due(At(25, 9));
        dose.MedicationOrderId = order.Id;
        order.Stop(Guid.NewGuid(), "Rash, ?allergy", At(25, 9, 20)).IsSuccess.ShouldBeTrue();

        var refused = order.CanGiveDose();
        refused.IsSuccess.ShouldBeFalse("the doctor stopped the medicine: no dose of it is given");
        refused.Error!.Code.ShouldBe("medication.not_active");
        refused.Error.Message.ShouldContain("Rash, ?allergy");

        // At 09:40 the ward sees the dose, 40 minutes late, as one not to give, and once the stop has cancelled it, it is not
        // recorded as given.
        MarService.ToDto(dose, At(25, 9, 40), MarRules.DefaultGrace, order).HeldBecause.ShouldBe("medication.not_active");
        dose.CancelIfDue("Medication order stopped");
        dose.Record(Given(), Guid.NewGuid(), "Sr. Anitha", requiresWitness: false, At(25, 9, 40), Grace).Error!.Code.ShouldBe("mar.cancelled");
        (dose.Status, dose.Reason, dose.AdministeredAt).ShouldBe((MarStatus.Cancelled, "Medication order stopped", (DateTimeOffset?)null));
    }

    [Fact]
    public void An_order_is_kept_charted_ahead_once_it_is_on_the_chart_and_while_its_doses_may_be_given()
    {
        var now = At(26, 10);

        // A ward order whose start has come, or one with a dose charted; one starting tomorrow waits for its start.
        Order().KeptChartedAhead(hasDoses: false, now).ShouldBeTrue();
        Changed(Order(), o => o.StartAt = At(27, 8)).KeptChartedAhead(hasDoses: false, now).ShouldBeFalse();
        Changed(Order(), o => o.StartAt = At(27, 8)).KeptChartedAhead(hasDoses: true, now).ShouldBeTrue();

        // An e-prescription line waits for the pharmacy's first supply.
        var prescribed = Changed(Order(), o => o.Source = MedicationOrderSource.Prescription);
        prescribed.KeptChartedAhead(hasDoses: false, now).ShouldBeFalse();
        Changed(prescribed, o => o.LastDispensedAt = At(25, 11)).KeptChartedAhead(hasDoses: false, now).ShouldBeTrue();

        // Not once it is stopped or has ended, nor while its doses are held.
        Changed(Order(), o => o.Stop(null, "Course completed", At(26, 9))).KeptChartedAhead(true, now).ShouldBeFalse();
        Changed(Order(), o => o.EndAt = At(26, 9)).KeptChartedAhead(true, now).ShouldBeFalse();
        Changed(Order(), o => o.RequestStop(Guid.NewGuid(), "Sr. Anitha", "Rash", At(26, 9), At(27, 9))).KeptChartedAhead(true, now).ShouldBeFalse();
        Order(highAlert: true, mode: MedicationOrderMode.Telephone).KeptChartedAhead(true, now).ShouldBeFalse();
        Order(highAlert: true, mode: MedicationOrderMode.Telephone, emergency: true).KeptChartedAhead(true, now).ShouldBeTrue();

        // Never on the rounds: only when needed, on the doctor's direction, or once.
        foreach (var frequency in new[] { "SOS", "As directed", "STAT" })
        {
            Changed(Order(), o => o.Frequency = frequency).KeptChartedAhead(true, now).ShouldBeFalse(frequency);
        }
    }

    [Fact]
    public void The_doses_to_chart_are_the_days_rounds_not_on_it_yet_and_none_past_the_end()
    {
        var order = Changed(Order(), o => o.EndAt = At(26, 15));

        order.DosesToChart(At(25, 10), []).ShouldBe([At(25, 21), At(26, 9)]);
        order.DosesToChart(At(25, 10), [At(25, 21)]).ShouldBe([At(26, 9)]);
        order.DosesToChart(At(26, 10), []).ShouldBeEmpty("the order ends at 15:00, before the 21:00 round");
    }

    private static MedicationOrder Changed(MedicationOrder order, Action<MedicationOrder> change)
    {
        change(order);
        return order;
    }

    private static MedicationOrder Order(bool highAlert = false, bool controlled = false, MedicationOrderMode mode = MedicationOrderMode.Written, bool emergency = false) =>
        new()
        {
            DrugName = "Inj. Heparin",
            Dose = "5000 IU",
            Route = "SC",
            Frequency = "BD",
            StartAt = At(25, 9),
            Status = MedicationOrderStatus.Active,
            Source = MedicationOrderSource.Manual,
            IsHighAlert = highAlert,
            IsControlledDrug = controlled,
            Mode = mode,
            IsEmergency = emergency,
        };

    private static MedicationAdministration Due(DateTimeOffset scheduledAt) =>
        new() { DrugName = "Inj. Ceftriaxone", Dose = "1 g", Route = "IV", ScheduledAt = scheduledAt, Status = MarStatus.Due };

    private static MarOutcome Given() => new(MarStatus.Given, null, null, "B12345", null, null);

    [Fact]
    public void Medication_safety_6_an_evening_dose_is_not_charted_as_given_at_five_past_eight_in_the_morning()
    {
        var dose = Due(At(25, 20));

        dose.Record(Given(), Guid.NewGuid(), "Sr. Anitha", requiresWitness: false, At(25, 8, 5), Grace).IsFailure.ShouldBeTrue();
    }
}
