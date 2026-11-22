using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Services;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.SharedKernel;
using NSubstitute;

namespace HyFib.HealthCare360.Modules.Inpatient.Tests;

/// <summary>
/// The MAR's use of antimicrobial stewardship, with a substitute <see cref="IAntimicrobialStewardship"/> (Clinical's rules
/// are StewardshipTests; the order, issue and charting end to end run in WardAntimicrobialStewardshipTests, an integration
/// test): the request is raised with the right prescriber, and a dose of a restricted antibiotic is refused
/// (<c>ams.approval_required</c>) at a time the server bounds, so it cannot be dated back to get round the refusal: a slot
/// the chart made at the later of the time given and the slot less the grace period, an extra dose when it is recorded as
/// given, even one put on the chart for later at a time the nurse chose. Every other medicine is recorded as before.
/// </summary>
public sealed class WardAntimicrobialTests
{
    private static readonly DateTimeOffset Ordered = new(2026, 11, 2, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Grace = MarRules.DefaultGrace;
    private static readonly Guid Facility = Guid.NewGuid();
    private static readonly Guid Patient = Guid.NewGuid();

    private static MedicationOrder Meropenem(DateTimeOffset createdAt) => new()
    {
        Id = Guid.CreateVersion7(),
        FacilityId = Facility,
        PatientId = Patient,
        AdmissionId = Guid.NewGuid(),
        DrugItemId = Guid.NewGuid(),
        DrugName = "Inj. Meropenem 1 g",
        GenericName = "Meropenem",
        Dose = "1 g",
        Route = "IV",
        Frequency = "TDS",
        DurationDays = 5,
        Status = MedicationOrderStatus.Active,
        CreatedAt = createdAt,
    };

    /// <summary>
    /// Stewardship that covers the medicine (a restricted antibiotic) and refuses a dose of it after <paramref name="due"/>
    /// (still pending, 24 hours on), as Clinical does.
    /// </summary>
    private static IAntimicrobialStewardship RefusesAfter(DateTimeOffset due)
    {
        var stewardship = Substitute.For<IAntimicrobialStewardship>();
        stewardship.CoversAsync(Arg.Any<WardMedicineRef>(), Arg.Any<CancellationToken>()).Returns(true);
        stewardship.DoseRefusalAsync(Arg.Any<WardMedicineRef>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<string?>(call.ArgAt<DateTimeOffset>(1) > due ? "waited more than 24 hours for stewardship approval" : null));
        return stewardship;
    }

    /// <summary>A dose of the order on its chart: a slot the chart made, or an extra dose put on the chart for later (<paramref name="adHoc"/>).</summary>
    private static MedicationAdministration Dose(MedicationOrder? order, DateTimeOffset scheduledAt, bool adHoc = false, string drugName = "Inj. Meropenem 1 g") => new()
    {
        FacilityId = Facility,
        PatientId = Patient,
        AdmissionId = order?.AdmissionId ?? Guid.NewGuid(),
        MedicationOrderId = order?.Id,
        DrugName = order?.DrugName ?? drugName,
        Dose = "1 g",
        ScheduledAt = scheduledAt,
        Status = MarStatus.Due,
        IsAdHoc = adHoc,
    };

    private static Task<Result> RecordAsync(
        IAntimicrobialStewardship stewardship, MedicationAdministration dose, MedicationOrder? order, DateTimeOffset? administeredAt, DateTimeOffset now) =>
        WardStewardshipGate.CheckRecordAsync(stewardship, dose, order, administeredAt, Grace, now, TestContext.Current.CancellationToken);

    // ------------------------------------------------------------------ the request is raised with the right prescriber

    [Fact]
    public async Task The_request_of_a_doctors_own_order_is_raised_for_their_account_and_practitioner()
    {
        var doctorId = Guid.NewGuid();
        var doctorUser = Guid.NewGuid();
        var order = Meropenem(Ordered);
        var stewardship = Substitute.For<IAntimicrobialStewardship>();
        var raised = new WardAntimicrobialRequest(Guid.NewGuid(), "Meropenem", "Watch", "Pending", Ordered.AddHours(24), false, false, false, null);
        stewardship.RequestForWardOrderAsync(Arg.Any<WardAntimicrobialOrder>(), Arg.Any<CancellationToken>()).Returns(raised);

        var request = await WardStewardshipGate.RaiseAsync(
            stewardship, order, doctorId, "Dr. Rao", signedInPractitionerId: doctorId, signedInUserId: doctorUser,
            () => throw new InvalidOperationException("the doctor signed in as themselves"), Ordered, TestContext.Current.CancellationToken);

        request.ShouldBe(raised);
        var order2 = stewardship.ReceivedCalls().Single().GetArguments()[0].ShouldBeOfType<WardAntimicrobialOrder>();
        (order2.OrderId, order2.PatientId, order2.AdmissionId, order2.DrugName, order2.DurationDays, order2.OrderedAt)
            .ShouldBe((order.Id, Patient, order.AdmissionId, "Inj. Meropenem 1 g", 5, Ordered));
        (order2.PrescribedByUserId, order2.PrescribedByPractitionerId, order2.PrescribedByName).ShouldBe((doctorUser, doctorId, "Dr. Rao"));
    }

    [Fact]
    public async Task The_request_of_a_verbal_order_is_the_doctors_not_the_nurses()
    {
        var doctorId = Guid.NewGuid();
        var doctorUser = Guid.NewGuid();
        var stewardship = Substitute.For<IAntimicrobialStewardship>();

        await WardStewardshipGate.RaiseAsync(
            stewardship, Meropenem(Ordered), doctorId, "Dr. Rao", signedInPractitionerId: Guid.NewGuid(), signedInUserId: Guid.NewGuid(),
            () => Task.FromResult<Guid?>(doctorUser), Ordered, TestContext.Current.CancellationToken);

        var sent = stewardship.ReceivedCalls().Single().GetArguments()[0].ShouldBeOfType<WardAntimicrobialOrder>();
        (sent.PrescribedByUserId, sent.PrescribedByPractitionerId).ShouldBe((doctorUser, doctorId), "the nurse who wrote it never justifies it");
    }

    [Fact]
    public async Task A_doctor_without_a_single_account_still_owns_the_request_by_their_practitioner()
    {
        var doctorId = Guid.NewGuid();
        var stewardship = Substitute.For<IAntimicrobialStewardship>();

        await WardStewardshipGate.RaiseAsync(
            stewardship, Meropenem(Ordered), doctorId, "Dr. Rao", signedInPractitionerId: null, signedInUserId: null,
            () => Task.FromResult<Guid?>(null), Ordered, TestContext.Current.CancellationToken);

        var sent = stewardship.ReceivedCalls().Single().GetArguments()[0].ShouldBeOfType<WardAntimicrobialOrder>();
        (sent.PrescribedByUserId, sent.PrescribedByPractitionerId).ShouldBe(((Guid?)null, (Guid?)doctorId));
    }

    // ------------------------------------------------------------------ doses are refused, at a time the server bounds

    [Fact]
    public async Task A_scheduled_dose_after_the_24_hours_is_refused_with_the_stewardship_reason()
    {
        var stewardship = RefusesAfter(Ordered.AddHours(24));
        var order = Meropenem(Ordered);
        var dueAt = Ordered.AddDays(5);

        var result = await RecordAsync(stewardship, Dose(order, dueAt), order, null, dueAt.AddMinutes(10));

        result.IsFailure.ShouldBeTrue();
        (result.Error!.Code, result.Error.Type).ShouldBe(("ams.approval_required", SharedKernel.ErrorType.BusinessRule));
        result.Error.Message.ShouldContain("more than 24 hours");
    }

    [Fact]
    public async Task A_dose_in_the_first_24_hours_is_not_refused()
    {
        var order = Meropenem(Ordered);
        var dueAt = Ordered.AddHours(8);

        (await RecordAsync(RefusesAfter(Ordered.AddHours(24)), Dose(order, dueAt), order, null, dueAt)).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task A_dose_of_day_5_cannot_be_backdated_to_20_hours_after_the_order()
    {
        var stewardship = RefusesAfter(Ordered.AddHours(24));
        var order = Meropenem(Ordered);
        var dueAt = Ordered.AddDays(5);
        var now = dueAt.AddMinutes(20);
        var slot = Dose(order, dueAt);

        // Dated 20 hours after the order: before the dose was due, so it is not accepted as given then.
        var backdated = await RecordAsync(stewardship, slot, order, Ordered.AddHours(20), now);
        backdated.Error!.Fields!.Keys.ShouldContain("administeredAt");

        // Dated as early as the grace period allows, it is judged at the dose's own day, and refused.
        var earliest = await RecordAsync(stewardship, slot, order, dueAt - Grace, now);
        earliest.Error!.Code.ShouldBe("ams.approval_required");
        await stewardship.Received().DoseRefusalAsync(WardStewardshipGate.Medicine(order, Facility, Patient, order.AdmissionId, order.DrugName), dueAt - Grace, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void A_scheduled_dose_is_judged_at_the_later_of_the_time_given_and_the_dose_less_the_grace_and_never_before_the_order()
    {
        var dueAt = Ordered.AddDays(2);
        var now = dueAt.AddHours(1);

        WardStewardshipGate.ScheduledDoseTime(dueAt, null, Ordered, Grace, now).Value.ShouldBe(now);
        WardStewardshipGate.ScheduledDoseTime(dueAt, dueAt.AddMinutes(10), Ordered, Grace, now).Value.ShouldBe(dueAt.AddMinutes(10));
        WardStewardshipGate.ScheduledDoseTime(dueAt, dueAt.AddMinutes(-10), Ordered, Grace, now).Value.ShouldBe(dueAt.AddMinutes(-10), "early, within the grace period");
        WardStewardshipGate.ScheduledDoseTime(dueAt, null, Ordered, Grace, dueAt.AddHours(-3)).Value.ShouldBe(dueAt - Grace, "given early by the clock: judged as due");

        var beforeDue = WardStewardshipGate.ScheduledDoseTime(dueAt, dueAt.AddHours(-3), Ordered, Grace, now);
        (beforeDue.IsFailure, beforeDue.Error!.Fields!.Keys.Single()).ShouldBe((true, "administeredAt"));
        var beforeOrder = WardStewardshipGate.ScheduledDoseTime(dueAt, Ordered.AddMinutes(-1), Ordered, Grace, now);
        beforeOrder.Error!.Message.ShouldContain("before it was ordered");

        // A dose with no order behind it has no order time to bound it by; it is judged at the later time all the same.
        WardStewardshipGate.ScheduledDoseTime(dueAt, dueAt.AddHours(-3), null, Grace, now).Value.ShouldBe(dueAt - Grace);
    }

    [Fact]
    public async Task An_extra_dose_given_now_is_judged_now_whatever_time_it_names()
    {
        var stewardship = RefusesAfter(Ordered.AddHours(24));
        var order = Meropenem(Ordered);
        var now = Ordered.AddDays(5);
        var medicine = WardStewardshipGate.Medicine(order, Facility, Patient, order.AdmissionId, order.DrugName);

        var given = await WardStewardshipGate.CheckExtraDoseAsync(stewardship, medicine, now, TestContext.Current.CancellationToken);

        given.Error!.Code.ShouldBe("ams.approval_required");
        await stewardship.Received().DoseRefusalAsync(medicine, now, Arg.Any<CancellationToken>());
        await stewardship.DidNotReceive().DoseRefusalAsync(medicine, Arg.Is<DateTimeOffset>(at => at != now), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_extra_dose_put_on_the_chart_for_later_is_judged_when_it_is_recorded_as_given_not_at_the_time_it_names()
    {
        // Ordered 30 hours ago; its first 24 hours closed 6 hours ago. The nurse puts an extra dose on the chart 'for later' at
        // 23 hours ago, then records it as given then: it is judged now, and refused.
        var now = Ordered.AddHours(30);
        var stewardship = RefusesAfter(Ordered.AddHours(24));
        var order = Meropenem(Ordered);
        var forLater = Dose(order, now.AddHours(-23), adHoc: true);

        var result = await RecordAsync(stewardship, forLater, order, now.AddHours(-23), now);

        result.Error!.Code.ShouldBe("ams.approval_required");
        await stewardship.Received().DoseRefusalAsync(WardStewardshipGate.Medicine(order, Facility, Patient, order.AdmissionId, order.DrugName), now, Arg.Any<CancellationToken>());

        // The same with a drug typed in with no order: judged now, on the patient and the antibiotic.
        var typed = Dose(null, now.AddHours(-20), adHoc: true);
        (await RecordAsync(stewardship, typed, null, now.AddHours(-20), now)).Error!.Code.ShouldBe("ams.approval_required");
        // Asked in the stay of the chart the dose is on: the patient's requests of an earlier admission cover nothing in this one.
        await stewardship.Received().DoseRefusalAsync(WardStewardshipGate.Medicine(null, Facility, Patient, typed.AdmissionId, "Inj. Meropenem 1 g"), now, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_extra_dose_of_a_restricted_antibiotic_is_never_a_400_for_its_time_and_goes_while_stewardship_allows_it()
    {
        // Ordered an hour ago: its first 24 hours run. A dose the nurse dates before the order is the nurse's record of it.
        var now = Ordered.AddHours(1);
        var stewardship = RefusesAfter(Ordered.AddHours(24));
        var order = Meropenem(Ordered);

        (await RecordAsync(stewardship, Dose(order, Ordered.AddHours(-3), adHoc: true), order, Ordered.AddHours(-3), now)).IsSuccess.ShouldBeTrue();
        (await WardStewardshipGate.CheckExtraDoseAsync(stewardship, WardStewardshipGate.Medicine(null, Facility, Patient, order.AdmissionId, "Inj. Meropenem 1 g"), now,
            TestContext.Current.CancellationToken)).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task A_medicine_stewardship_does_not_cover_is_recorded_as_before_early_or_before_its_order()
    {
        // Paracetamol: not a restricted antibiotic. Stewardship would refuse anything (it is never asked).
        var stewardship = Substitute.For<IAntimicrobialStewardship>();
        stewardship.CoversAsync(Arg.Any<WardMedicineRef>(), Arg.Any<CancellationToken>()).Returns(false);
        stewardship.DoseRefusalAsync(Arg.Any<WardMedicineRef>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns("refused");
        var entered = Ordered.AddHours(6);
        var paracetamol = Meropenem(entered);
        (paracetamol.DrugName, paracetamol.GenericName) = ("Tab. Paracetamol 650 mg", "Paracetamol");
        var dueAt = entered.AddHours(2);

        // Given early in a round, charted later with its true time, more than the grace period before the slot.
        (await RecordAsync(stewardship, Dose(paracetamol, dueAt), paracetamol, dueAt.AddHours(-2), dueAt.AddHours(1))).IsSuccess.ShouldBeTrue();

        // Back-entered after a downtime with the time on the paper, before the order was entered: put on the chart for later
        // at that time, then recorded as given then.
        var paper = entered.AddHours(-4);
        (await RecordAsync(stewardship, Dose(paracetamol, paper, adHoc: true), paracetamol, paper, entered.AddMinutes(5))).IsSuccess.ShouldBeTrue();
        (await RecordAsync(stewardship, Dose(paracetamol, dueAt), paracetamol, entered.AddHours(-1), dueAt)).IsSuccess.ShouldBeTrue("a slot dated before its order");

        await stewardship.DidNotReceive().DoseRefusalAsync(Arg.Any<WardMedicineRef>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>());
    }

    // ------------------------------------------------------------------ the chart shows it

    [Fact]
    public void The_order_dto_shows_the_stewardship_request_of_a_restricted_antibiotic()
    {
        var order = new MedicationOrder { DrugName = "Inj. Meropenem 1 g", Dose = "1 g", Route = "IV", Frequency = "TDS", Status = MedicationOrderStatus.Active };
        var due = new DateTimeOffset(2026, 11, 2, 9, 0, 0, TimeSpan.Zero);
        var request = new WardAntimicrobialRequest(Guid.NewGuid(), "Meropenem", "Watch", "Pending", due, false, false, false, null);

        MarService.ToDto(order, null, false, due.AddHours(-20), request).Stewardship.ShouldBe(request);
        MarService.ToDto(order, null, false, due.AddHours(-20)).Stewardship.ShouldBeNull("an order of another medicine has no request");
    }

    [Fact]
    public void A_dose_stewardship_holds_shows_held_on_the_chart_and_the_ward_list()
    {
        var order = new MedicationOrder { DrugName = "Inj. Meropenem 1 g", Dose = "1 g", Frequency = "TDS", Status = MedicationOrderStatus.Active };
        var due = new DateTimeOffset(2026, 11, 2, 9, 0, 0, TimeSpan.Zero);
        var dose = new MedicationAdministration { DrugName = order.DrugName, Dose = "1 g", ScheduledAt = due, Status = MarStatus.Due };
        var held = new WardAntimicrobialRequest(Guid.NewGuid(), "Meropenem", "Watch", "Pending", due.AddHours(-1), true, false, false, null, "waited more than 24 hours");
        var open = held with { DoseRefusal = null, ApprovalOverdue = false };

        MarService.ToDto(dose, due, Grace, order, held).HeldBecause.ShouldBe("ams.approval_required");
        MarService.ToDto(dose, due, Grace, order, open).HeldBecause.ShouldBeNull();
        MarService.ToDto(dose, due, Grace, order).HeldBecause.ShouldBeNull();

        order.Status = MedicationOrderStatus.Stopped;
        MarService.ToDto(dose, due, Grace, order, held).HeldBecause.ShouldBe("medication.not_active", "the order's own hold comes first");
    }

    [Fact]
    public async Task Without_clinical_no_request_is_raised_and_nothing_is_refused()
    {
        IAntimicrobialStewardship none = new NoAntimicrobialStewardship();
        var order = new WardAntimicrobialOrder(Facility, Patient, Guid.NewGuid(), Guid.NewGuid(), null, "Inj. Meropenem 1 g", "Meropenem", "1 g", "IV", 5,
            null, "Dr. Rao", DateTimeOffset.UnixEpoch);
        var medicine = new WardMedicineRef(Facility, Patient, order.AdmissionId, order.OrderId, null, null, "Inj. Meropenem 1 g", "Meropenem");

        (await none.RequestForWardOrderAsync(order, TestContext.Current.CancellationToken)).ShouldBeNull();
        (await none.RequestsForMedicinesAsync([medicine], TestContext.Current.CancellationToken)).ShouldBeEmpty();
        (await none.CoversAsync(medicine, TestContext.Current.CancellationToken)).ShouldBeFalse("so the MAR charts every dose as it always did");
        (await none.DoseRefusalAsync(medicine, DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken)).ShouldBeNull();
        await none.WithdrawForStoppedLineAsync(order.OrderId, null, "Order stopped", TestContext.Current.CancellationToken);
        (await none.WardIssueRefusalAsync(Facility, Patient, order.AdmissionId, [new WardIssueItem(Guid.NewGuid(), "Meropenem", "Meropenem")], TestContext.Current.CancellationToken))
            .ShouldBeNull();
    }
}
