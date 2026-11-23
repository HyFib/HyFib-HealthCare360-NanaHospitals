using HyFib.HealthCare360.Modules.Pharmacy.Features.Queue;
using HyFib.HealthCare360.Modules.Pharmacy.Services;
using HyFib.HealthCare360.Platform.Auditing;

namespace HyFib.HealthCare360.Modules.Pharmacy.Tests;

public sealed class RefillTests
{
    private static readonly DateOnly Today = new(2026, 9, 25);
    private static readonly DateTimeOffset Now = QueueEntryTests.Now;

    private static PharmacyQueueEntry DispensedEntry(bool controlled = false)
    {
        var entry = PharmacyQueueEntry.FromPrescription(QueueEntryTests.Prescription(controlled: controlled), Now);
        foreach (var line in entry.Lines)
        {
            entry.RecordDispensed(line.Id, line.RequestedQuantity, Now).IsSuccess.ShouldBeTrue();
        }

        return entry;
    }

    [Fact]
    public void Each_approved_refill_uses_one_authorisation_and_queues_the_full_prescription()
    {
        var entry = DispensedEntry();
        entry.AuthorizeRefills(2, Today.AddMonths(3), "Dr. Mehta, OPD review", Today).IsSuccess.ShouldBeTrue();

        var first = entry.CreateRefill(Today, Now).Value;
        var second = entry.CreateRefill(Today, Now).Value;

        entry.RefillsUsed.ShouldBe(2);
        first.RefillOfEntryId.ShouldBe(entry.Id);
        first.PrescriptionNumber.ShouldBe("NHRX26000042/R1");
        second.PrescriptionNumber.ShouldBe("NHRX26000042/R2");
        first.Status.ShouldBe(QueueEntryStatus.Pending);
        first.Lines.Select(l => l.RequestedQuantity).ShouldBe([60m, 30m]);
        first.Lines.ShouldAllBe(l => l.QueueEntryId == first.Id && l.DispensedQuantity == 0);
        entry.CreateRefill(Today, Now).Error!.Code.ShouldBe("refill.none_left");
    }

    [Fact]
    public void Controlled_or_in_patient_prescriptions_cannot_be_refilled()
    {
        DispensedEntry(controlled: true).AuthorizeRefills(1, Today.AddMonths(1), "note", Today).Error!.Code.ShouldBe("refill.controlled");

        var inpatient = PharmacyQueueEntry.FromPrescription(QueueEntryTests.Prescription(inpatient: true), Now);
        inpatient.AuthorizeRefills(1, Today.AddMonths(1), "note", Today).Error!.Code.ShouldBe("refill.not_refillable");
    }

    [Fact]
    public void Refills_need_a_dispensed_prescription_and_a_live_authorisation()
    {
        var pending = PharmacyQueueEntry.FromPrescription(QueueEntryTests.Prescription(), Now);
        pending.AuthorizeRefills(1, Today.AddMonths(1), "note", Today).IsSuccess.ShouldBeTrue();
        pending.EnsureRefillable(Today).Error!.Code.ShouldBe("refill.not_dispensed");

        var expired = DispensedEntry();
        expired.AuthorizeRefills(1, Today.AddDays(10), "note", Today).IsSuccess.ShouldBeTrue();
        expired.EnsureRefillable(Today.AddDays(11)).Error!.Code.ShouldBe("refill.expired");

        expired.AuthorizeRefills(1, Today, "note", Today).Error!.Code.ShouldBe("validation");
        expired.AuthorizeRefills(13, Today.AddDays(30), "note", Today).IsFailure.ShouldBeTrue();
    }

    [Fact]
    public void A_cancelled_prescription_loses_its_remaining_refills()
    {
        var entry = DispensedEntry();
        entry.AuthorizeRefills(3, Today.AddMonths(3), "note", Today);
        entry.CreateRefill(Today, Now);

        entry.RevokeRefills();

        entry.RefillsRemaining.ShouldBe(0);
        entry.EnsureRefillable(Today).Error!.Code.ShouldBe("refill.none_left");
    }

    [Fact]
    public void Refill_requests_are_decided_once()
    {
        var request = new RefillRequest { Number = "NHRF26000001" };

        request.Approve(Guid.CreateVersion7(), Guid.CreateVersion7(), Now).IsSuccess.ShouldBeTrue();
        request.Reject(Guid.CreateVersion7(), "late", Now).Error!.Code.ShouldBe("refill.decided");
        request.Lapse("prescription cancelled", Now);
        request.Status.ShouldBe(RefillStatus.Approved);

        var pending = new RefillRequest();
        pending.Lapse("prescription cancelled", Now);
        pending.Status.ShouldBe(RefillStatus.Cancelled);
    }

    [Fact]
    public void Supply_runs_out_after_the_longest_course_from_the_local_dispense_date()
    {
        // 20:00 UTC on 1 September is already 2 September in India.
        RefillReminderJob.SupplyEndsOn(new DateTimeOffset(2026, 9, 1, 20, 0, 0, TimeSpan.Zero), 30).ShouldBe(new DateOnly(2026, 10, 2));
        RefillReminderJob.SupplyEndsOn(new DateTimeOffset(2026, 9, 1, 4, 0, 0, TimeSpan.Zero), 0).ShouldBe(new DateOnly(2026, 9, 2));
    }

    private static readonly LapsedRegistration Lapsed = new("Tamil Nadu Medical Council", "54321", new DateOnly(2026, 9, 15));

    [Fact]
    public void A_refill_in_the_name_of_a_doctor_whose_registration_has_lapsed_is_refused_without_a_clinical_reason()
    {
        var refused = RefillService.RegistrationRefusal(Lapsed, "NHRX26000042", "Dr. Arun Kumar", null).ShouldNotBeNull();

        refused.Code.ShouldBe("refill.prescriber_registration_lapsed");
        refused.Type.ShouldBe(ErrorType.BusinessRule);
        refused.Message.ShouldContain("Dr. Arun Kumar's Tamil Nadu Medical Council registration no. 54321 expired on 15 Sep 2026");
        refused.Message.ShouldContain("repeat the prescription");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("         x")]
    [InlineData("  short  ")]
    public void Whitespace_and_a_short_reason_do_not_take_the_refill_past_the_block(string? reason) =>
        RefillService.RegistrationRefusal(Lapsed, "NHRX26000042", "Dr. Arun Kumar", reason).ShouldNotBeNull();

    [Fact]
    public void A_clinical_reason_of_ten_characters_takes_it_past_the_block_and_no_lapse_is_no_block()
    {
        RefillService.RegistrationRefusal(Lapsed, "NHRX26000042", "Dr. Arun Kumar", "  Chronic BP, no gap in therapy  ").ShouldBeNull();
        RefillService.RegistrationRefusal(null, "NHRX26000042", "Dr. Arun Kumar", null).ShouldBeNull();
    }

    [Fact]
    public void A_refill_let_through_over_a_lapsed_registration_is_audited_at_critical_with_the_trimmed_reason()
    {
        var entry = DispensedEntry();

        var entryAudit = RefillService.OverrideAudit(entry, Lapsed, "  Chronic BP, no gap in therapy  ", "pharmacy.refill_approved_lapsed_registration", "Refill approved");

        entryAudit.Severity.ShouldBe(AuditSeverity.Critical);
        entryAudit.Action.ShouldBe("pharmacy.refill_approved_lapsed_registration");
        entryAudit.Summary!.ShouldContain("Chronic BP, no gap in therapy");
        entryAudit.Summary!.ShouldContain("registration no. 54321 expired on 15 Sep 2026");
        entryAudit.PatientId.ShouldBe(entry.PatientId);
    }

    [Fact]
    public void The_refill_requests_validate_the_reason_trimmed()
    {
        var authorize = new AuthorizeRefillsRequestValidator();
        var approve = new ApproveRefillRequestValidator();
        var request = new AuthorizeRefillsRequest(2, Today.AddMonths(1), "Dr. Mehta, phone");

        authorize.Validate(request with { OverrideReason = "         x" }).Errors.ShouldContain(e => e.PropertyName == "OverrideReason");
        authorize.Validate(request with { OverrideReason = "Chronic BP, no gap in therapy" }).IsValid.ShouldBeTrue();
        authorize.Validate(request).IsValid.ShouldBeTrue();
        approve.Validate(new ApproveRefillRequest("         x")).Errors.ShouldContain(e => e.PropertyName == "OverrideReason");
        approve.Validate(new ApproveRefillRequest("Chronic BP, no gap in therapy")).IsValid.ShouldBeTrue();
        approve.Validate(new ApproveRefillRequest()).IsValid.ShouldBeTrue();
    }

    // ------------------------------------------------------------------ only an authorisation that grants more is held to the registration

    private static PharmacyQueueEntry Authorised(int refills, int used, DateOnly validUntil)
    {
        var entry = DispensedEntry();
        entry.AuthorizeRefills(refills, validUntil, "Dr. Mehta, phone", Today).IsSuccess.ShouldBeTrue();
        for (var i = 0; i < used; i++)
        {
            entry.CreateRefill(Today, DateTimeOffset.UtcNow).IsSuccess.ShouldBeTrue();
        }

        return entry;
    }

    [Theory]
    [InlineData(5, 0, 6, 30, true)] // more refills
    [InlineData(5, 0, 5, 60, true)] // the same refills for longer
    [InlineData(5, 0, 5, 30, false)] // nothing changes
    [InlineData(5, 0, 3, 30, false)] // fewer refills
    [InlineData(5, 0, 3, 90, true)] // fewer refills but for longer is still more time to refill
    [InlineData(5, 0, 5, 10, false)] // shorter
    [InlineData(5, 2, 2, 90, false)] // ended: none left to use, so a later date grants nothing
    [InlineData(5, 2, 3, 30, false)] // refills left, but no more than authorised before
    [InlineData(5, 2, 6, 30, true)] // one more than authorised
    public void Only_an_authorisation_that_grants_more_refills_is_held_to_the_registration(int authorised, int used, int refills, int days, bool grantsMore)
    {
        var entry = Authorised(authorised, used, Today.AddDays(30));

        entry.GrantsMoreRefills(refills, Today.AddDays(days)).ShouldBe(grantsMore);
    }

    [Fact]
    public void Refills_never_authorised_before_are_more_than_none()
    {
        var entry = DispensedEntry();

        entry.GrantsMoreRefills(2, Today.AddDays(30)).ShouldBeTrue();
        entry.GrantsMoreRefills(0, Today.AddDays(30)).ShouldBeFalse();
    }

    [Fact]
    public void A_refill_approved_over_a_lapsed_registration_is_marked_on_the_entry_and_every_line_with_the_reason()
    {
        var refill = Authorised(2, 0, Today.AddDays(30)).CreateRefill(Today, DateTimeOffset.UtcNow).Value;
        refill.Lines.ShouldNotBeEmpty();

        refill.MarkPrescriberRegistrationLapsed(Lapsed.Describe(), "Chronic BP, no gap in therapy");

        refill.SafetyOverrideReason.ShouldNotBeNull().ShouldContain("Chronic BP, no gap in therapy");
        refill.SafetyOverrideReason.ShouldContain("registration no. 54321 expired on 15 Sep 2026");
        refill.Lines.ShouldAllBe(l => l.NeedsOverrideAcknowledgement && l.SafetyOverride!.Contains("Chronic BP, no gap in therapy"));
        refill.HasUnacknowledgedOverride.ShouldBeTrue();
    }
}
