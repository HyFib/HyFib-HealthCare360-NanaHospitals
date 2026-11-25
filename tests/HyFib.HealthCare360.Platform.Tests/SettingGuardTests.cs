using System.Text.Json.Nodes;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// Which changes to a setting wait for a second administrator (<see cref="SettingGuard"/>): switching a control off,
/// raising a limit, clearing a value so the default decides, and any change to where money, patients' data or alerts go.
/// The stricter direction, and every setting that is not guarded, is saved at once. SettingApprovalTests in the
/// integration tests ask for and approve them over the API.
/// </summary>
public sealed class SettingGuardTests
{
    private static readonly JsonNode On = JsonValue.Create(true);
    private static readonly JsonNode Off = JsonValue.Create(false);

    private static bool Waits(string key, JsonNode? inForce, JsonNode? asked) => SettingGuard.Judge(key, inForce, asked, secret: false).Waits;

    private static JsonNode Number(decimal value) => JsonValue.Create(value);

    [Fact]
    public void A_control_switched_on_is_made_at_once_and_switched_off_waits()
    {
        Waits("lab.separateVerifier", Off, On).ShouldBeFalse("a second pathologist asked for is stricter");
        Waits("lab.separateVerifier", null, On).ShouldBeFalse("not set is off for the lab, so on is stricter");
        Waits("lab.separateVerifier", On, Off).ShouldBeTrue("one pathologist alone again");
        Waits("lab.separateVerifier", On, On).ShouldBeFalse("nothing changes");

        // On unless set to false: false while nothing is set switches the second doctor off.
        Waits("mrd.deathCertificateConfirmation", null, Off).ShouldBeTrue();
        Waits("mrd.deathCertificateConfirmation", Off, On).ShouldBeFalse();

        // The second blood bank officer likewise: a blood bank with one officer on duty switches it off only with a second administrator.
        Waits("bloodbank.separateVerifier", null, Off).ShouldBeTrue("one officer then releases blood from quarantine alone");
        Waits("bloodbank.separateVerifier", Off, On).ShouldBeFalse();
        SettingGuard.Judge("bloodbank.separateVerifier", null, Off, secret: false).Summary.ShouldBe("Second blood bank officer: not set (on) → off");

        // The two-sample rule too: a transfusion committee's other policy is put in force only with a second administrator.
        Waits("bloodbank.twoSampleRule", null, Off).ShouldBeTrue("blood would then go on one sample's grouping");
        Waits("bloodbank.twoSampleRule", Off, On).ShouldBeFalse();
        SettingGuard.Judge("bloodbank.twoSampleRule", null, Off, secret: false).Summary
            .ShouldBe("Second sample for a patient's first blood group: not set (on) → off");

        // Slice 15's second persons, on unless set to false: each is switched off only with a second administrator.
        foreach (var key in new[] { "ambulance.waiverApproval", "bloodbank.reactionDowngradeApproval", "dialysis.infectionStatusApproval" })
        {
            Waits(key, null, Off).ShouldBeTrue($"{key} off lets one person do it alone");
            Waits(key, Off, On).ShouldBeFalse($"{key} on again is stricter");
            SettingGuard.Judge(key, null, Off, secret: false).From.ShouldBe("not set (on)");
        }

        // Typed as text, as the administration rule reads it too.
        Waits("security.administrationRequiresDesktop", On, JsonValue.Create("false")).ShouldBeTrue();
        Waits("security.administrationRequiresDesktop", Off, JsonValue.Create(" TRUE ")).ShouldBeFalse();

        var change = SettingGuard.Judge("lab.separateVerifier", On, Off, secret: false);
        change.Summary.ShouldBe("Second pathologist for lab corrections: on → off");
        SettingGuard.Judge("lab.separateVerifier", null, On, secret: false).From.ShouldBe("not set (off)");
    }

    [Fact]
    public void A_switch_that_lets_something_through_waits_when_switched_on()
    {
        Waits("ui.biometricUnlock", null, On).ShouldBeTrue("a colleague's Windows Hello could unlock the screen");
        Waits("ui.biometricUnlock", On, Off).ShouldBeFalse();
        Waits("ai.enabled", Off, On).ShouldBeTrue("clinical text then leaves the hospital");
        Waits("ai.enabled", On, Off).ShouldBeFalse();

        // Off unless true: on, a name typed with no patient open reaches the cloud AI service, as patterns cannot find it.
        Waits("ai.cloudWithoutPatient", null, On).ShouldBeTrue("names typed with no patient open then reach the cloud AI service");
        Waits("ai.cloudWithoutPatient", Off, On).ShouldBeTrue();
        Waits("ai.cloudWithoutPatient", On, Off).ShouldBeFalse();
        SettingGuard.Judge("ai.cloudWithoutPatient", null, On, secret: false).Summary.ShouldBe("Cloud AI with no patient open: not set (off) → on");
    }

    [Fact]
    public void A_limit_lowered_is_made_at_once_and_raised_waits()
    {
        Waits("billing.discount.defaultMaxPercent", Number(10), Number(5)).ShouldBeFalse();
        Waits("billing.discount.defaultMaxPercent", Number(10), Number(25)).ShouldBeTrue();
        Waits("billing.discount.defaultMaxPercent", null, Number(5)).ShouldBeTrue("not set, nobody may discount on their own authority (0%)");
        Waits("billing.discount.defaultMaxPercent", Number(100), Number(150)).ShouldBeFalse("read as 100% either way");
        Waits("pharmacy.discount.max_percent", null, Number(15)).ShouldBeTrue("above the 10% default");
        Waits("pharmacy.discount.max_percent", null, JsonValue.Create("8")).ShouldBeFalse("a number typed as text is read as one");

        SettingGuard.Judge("billing.discount.defaultMaxPercent", Number(10), Number(25), secret: false).Summary
            .ShouldBe("Own-authority discount limit: 10% → 25%");
    }

    [Fact]
    public void Raising_how_far_above_its_order_a_goods_receipt_goes_in_without_a_second_person_waits_and_lowering_is_at_once()
    {
        const string key = "supplychain.grn.rate_tolerance_percent";
        Waits(key, null, Number(5)).ShouldBeTrue("every cost above the order's waits unless set");
        Waits(key, Number(0), Number(100)).ShouldBeTrue("one administrator could otherwise switch the second person off");
        Waits(key, Number(5), Number(2)).ShouldBeFalse();
        Waits(key, Number(5), Number(0)).ShouldBeFalse();
        Waits(key, Number(100), Number(250)).ShouldBeFalse("read as 100% either way");
        Waits(key, Number(5), null).ShouldBeTrue("cleared, the default decides and nobody looked at which");

        SettingGuard.Judge(key, Number(0), Number(5), secret: false).Summary
            .ShouldBe("Goods receipt priced above its purchase order without approval: 0% → 5%");
    }

    [Fact]
    public void Raising_what_the_billing_desk_cancels_writes_off_or_closes_short_alone_waits_and_lowering_is_at_once()
    {
        Waits("billing.chargeCancel.approvalAbove", null, Number(500)).ShouldBeFalse("below the ₹1,000 default");
        Waits("billing.chargeCancel.approvalAbove", null, Number(5000)).ShouldBeTrue();
        Waits("billing.chargeCancel.approvalAbove", Number(0), Number(-10)).ShouldBeFalse("below 0 acts as 0");
        Waits("billing.chargeCancel.approvalAbove", Number(0), null).ShouldBeTrue("cleared, the ₹1,000 default applies");
        Waits("billing.shift.shortageTolerance", null, Number(50)).ShouldBeTrue("above the ₹0 default: every shortage waits");
        Waits("billing.shift.shortageTolerance", Number(50), Number(20)).ShouldBeFalse();

        Waits("billing.claimWriteOff.approvalAbove", null, Number(500)).ShouldBeTrue("above the ₹0 default: every insurance write-off waits");
        Waits("billing.claimWriteOff.approvalAbove", Number(500), Number(0)).ShouldBeFalse();
        SettingGuard.Judge("billing.claimWriteOff.approvalAbove", Number(0), Number(500), secret: false).Summary
            .ShouldBe("Insurance write-off without approval: ₹0.00 → ₹500.00");

        SettingGuard.Judge("billing.chargeCancel.approvalAbove", null, Number(5000), secret: false).Summary
            .ShouldBe("Charge cancelled without approval: not set (₹1,000.00) → ₹5,000.00");
        SettingGuard.Judge("billing.shift.shortageTolerance", Number(0), Number(50), secret: false).Summary
            .ShouldBe("Cash shortage closed without a supervisor: ₹0.00 → ₹50.00");
    }

    [Fact]
    public void Zero_for_no_limit_is_the_loosest_of_all()
    {
        Waits("security.maxSessionsPerUser", Number(3), Number(0)).ShouldBeTrue("0 is no limit");
        Waits("security.maxSessionsPerUser", Number(0), Number(5)).ShouldBeFalse("a limit where there was none");
        Waits("ui.idleLockMinutes", Number(10), Number(0)).ShouldBeTrue("0 never locks the screen");
        Waits("ui.idleLockMinutes", Number(10), Number(30)).ShouldBeTrue();
        Waits("ui.idleLockMinutes", Number(10), Number(5)).ShouldBeFalse();
        Waits("lab.deltaCheckPercent", null, Number(0)).ShouldBeTrue("0 turns the check off");
        Waits("lab.deltaCheckPercent", Number(50), Number(20)).ShouldBeFalse("flags smaller changes");
        Waits("supportservices.canteen.staffCreditLimit", Number(3000), Number(0)).ShouldBeTrue();

        SettingGuard.Judge("security.maxSessionsPerUser", Number(3), Number(0), secret: false).Summary
            .ShouldBe("Sessions per staff account: 3 sessions → no limit");
    }

    [Fact]
    public void A_longer_back_entry_window_waits_and_a_shorter_one_is_saved_at_once()
    {
        // Each record type's window: more hours let older paper in without a second person's approval.
        Waits("downtime.backEntryHours.visit", null, Number(96)).ShouldBeTrue("72 hours unless set");
        Waits("downtime.backEntryHours.visit", Number(72), Number(24)).ShouldBeFalse();
        Waits("downtime.backEntryHours.visit", Number(72), Number(14 * 24 + 1)).ShouldBeFalse("past 14 days the window keeps its 72 hours");
        Waits("downtime.backEntryHours.visit", Number(72), Number(12.5m)).ShouldBeTrue("not a whole number: the window cannot read it");
        Waits("downtime.backEntryHours.nursingChart", Number(24), Number(14 * 24)).ShouldBeTrue();
        Waits("downtime.backEntryHours.registration", Number(2160), Number(24)).ShouldBeFalse();
        Waits("downtime.backEntryHours.registration", Number(24), Number(2160)).ShouldBeTrue();
        Waits("downtime.backEntryHours.receipt", Number(48), null).ShouldBeTrue("cleared, the default applies and nobody looked at which");
        SettingGuard.Judge("downtime.backEntryHours.bill", Number(24), Number(48), secret: false).Summary
            .ShouldBe("Back-entry window: bill from paper: 24 hours → 48 hours");
    }

    [Fact]
    public void A_grace_or_look_back_is_judged_as_its_module_reads_it()
    {
        Waits("inpatient.marGraceMinutes", Number(30), Number(60)).ShouldBeTrue("a dose shows overdue later");
        Waits("inpatient.marGraceMinutes", Number(30), Number(1000)).ShouldBeFalse("outside 5 to 240 the chart keeps 30 minutes");
        Waits("inpatient.marGraceMinutes", Number(30), Number(30.5m)).ShouldBeTrue("not a whole number: the chart cannot read it");

        // A critical remote monitoring alert nobody acknowledged goes further later; sooner is saved at once.
        Waits("rpm.alertEscalationMinutes", null, Number(30)).ShouldBeTrue("15 minutes unless set");
        Waits("rpm.alertEscalationMinutes", Number(15), Number(10)).ShouldBeFalse();
        Waits("rpm.alertEscalationMinutes", Number(15), Number(1)).ShouldBeFalse("below 5 the escalation keeps 5 minutes");
        Waits("rpm.alertEscalationMinutes", Number(240), Number(1000)).ShouldBeFalse("above 240 the escalation keeps 240 minutes");
        Waits("rpm.alertEscalationMinutes", Number(15), null).ShouldBeTrue("cleared, the default applies and nobody looked at which");
        SettingGuard.Judge("rpm.alertEscalationMinutes", Number(15), Number(30), secret: false).Summary
            .ShouldBe("Time before an unacknowledged critical RPM alert goes further: 15 minutes → 30 minutes");

        // More hours to countersign a verbal order leaves it unchecked longer; fewer are saved at once.
        Waits("inpatient.verbalOrderCountersignHours", null, Number(48)).ShouldBeTrue();
        Waits("inpatient.verbalOrderCountersignHours", Number(24), Number(12)).ShouldBeFalse();
        Waits("inpatient.verbalOrderCountersignHours", Number(24), Number(500)).ShouldBeFalse("outside 1 to 72 the ward keeps 24 hours");
        SettingGuard.Judge("inpatient.verbalOrderCountersignHours", Number(12), Number(24), secret: false).Summary
            .ShouldBe("Time to countersign a verbal order: 12 hours → 24 hours");

        // Fewer days back compare fewer results: lowering the look-back loosens the check.
        Waits("lab.deltaCheckWindowDays", Number(30), Number(7)).ShouldBeTrue();
        Waits("lab.deltaCheckWindowDays", Number(30), Number(90)).ShouldBeFalse();

        // A shorter least wait lets a corrective action be confirmed effective sooner after it was completed.
        Waits("quality.capa.effectiveness_min_delay_days", Number(30), Number(1)).ShouldBeTrue();
        Waits("quality.capa.effectiveness_min_delay_days", null, Number(7)).ShouldBeTrue("the default is 30 days");
        Waits("quality.capa.effectiveness_min_delay_days", Number(30), Number(60)).ShouldBeFalse();
        Waits("quality.capa.effectiveness_min_delay_days", Number(30), Number(0)).ShouldBeTrue("below 1 it acts as 1 day");
        Waits("quality.capa.effectiveness_min_delay_days", Number(30), Number(5000)).ShouldBeFalse("above 365 it acts as 365 days");
    }

    [Fact]
    public void Loosening_a_sterilizers_biological_monitoring_waits()
    {
        // A BI test that covers more days lets loads without a BI of their own go out on an older test.
        Waits("cssd.biIntervalDays", null, Number(7)).ShouldBeTrue();
        Waits("cssd.biIntervalDays", Number(7), Number(1)).ShouldBeFalse("a BI on each day the sterilizer is used is stricter");
        Waits("cssd.biIntervalDays", Number(1), Number(30)).ShouldBeTrue("above 7 it acts as 7, still longer than a day");

        // Fewer passes after a failed BI bring a sterilizer back into use sooner.
        Waits("cssd.requalificationPasses", Number(3), Number(1)).ShouldBeTrue();
        Waits("cssd.requalificationPasses", null, Number(3)).ShouldBeFalse();
        SettingGuard.Judge("cssd.requalificationPasses", Number(3), Number(1), secret: false).Summary
            .ShouldBe("BI test passes after a failed BI: 3 passes in a row → 1 pass");

        // A longer incubation lets a BI left unread count as the sterilizer's BI test for longer.
        Waits("cssd.biMaxIncubationHours", null, Number(72)).ShouldBeTrue();
        Waits("cssd.biMaxIncubationHours", Number(48), Number(24)).ShouldBeFalse("reading the BI sooner is stricter");
        Waits("cssd.biMaxIncubationHours", Number(168), Number(500)).ShouldBeFalse("above 168 it acts as 168");
        SettingGuard.Judge("cssd.biMaxIncubationHours", null, Number(72), secret: false).Summary
            .ShouldBe("Longest a biological indicator takes to read: not set (48 hours) → 72 hours");
    }

    [Fact]
    public void A_value_cleared_or_unreadable_waits()
    {
        Waits("lab.separateVerifier", On, null).ShouldBeTrue("cleared, the lab's default (off) decides");
        Waits("billing.shift.required", On, null).ShouldBeTrue("cleared, even where the default is on: nobody read which");
        Waits("security.maxSessionsPerUser", Number(3), null).ShouldBeTrue();
        Waits("lab.separateVerifier", null, null).ShouldBeFalse("nothing set, nothing cleared");
        Waits("lab.requirePaymentBeforeCollection", On, JsonValue.Create("yes")).ShouldBeTrue("neither on nor off");
        Waits("billing.discount.defaultMaxPercent", Number(5), JsonValue.Create("ten")).ShouldBeTrue();
    }

    [Fact]
    public void Where_money_patients_data_or_alerts_go_waits_on_any_change()
    {
        Waits("portal.baseUrl", JsonValue.Create("https://care.nanahospitals.in"), JsonValue.Create("https://care.example.in")).ShouldBeTrue();
        Waits("portal.baseUrl", null, JsonValue.Create("https://care.nanahospitals.in")).ShouldBeTrue("set for the first time too");
        Waits("portal.baseUrl", JsonValue.Create("https://care.nanahospitals.in"), JsonValue.Create("https://care.nanahospitals.in")).ShouldBeFalse();
        Waits("doctorfees.tds.percent", Number(10), Number(2)).ShouldBeTrue("less tax withheld than the hospital owes");
        Waits("doctorfees.tds.percent", Number(10), Number(20)).ShouldBeTrue("doctors underpaid");
        Waits("alerts.oncallPhone", JsonValue.Create("+919800000143"), JsonValue.Create("+919800000999")).ShouldBeTrue();
        Waits("alerts.escalateMinutes", null, Number(5)).ShouldBeTrue("when an alert goes further is the alerts' too");
        Waits("integrations.sms", null, JsonNode.Parse("""{"enabled":true,"provider":"msg91"}""")).ShouldBeTrue();
        Waits("abdm.gateway", null, JsonNode.Parse("""{"cmId":"sbx"}""")).ShouldBeTrue();
        Waits("ai.provider", JsonValue.Create("anthropic"), JsonValue.Create("openai")).ShouldBeTrue();

        // Objects compare by what they hold, not how they were typed.
        Waits("integrations.sms", JsonNode.Parse("""{"enabled":true,"provider":"msg91"}"""), JsonNode.Parse("""{ "enabled": true, "provider": "msg91" }"""))
            .ShouldBeFalse();
        SettingGuard.Judge("integrations.sms", null, JsonNode.Parse("{}"), secret: false).Name.ShouldBe("Integration (integrations.sms)");
    }

    [Fact]
    public void A_credential_waits_on_any_change_and_is_never_put_in_words()
    {
        var change = SettingGuard.Judge("integrations.payment.secret", JsonValue.Create("stored-ciphertext"), JsonNode.Parse("""{"keySecret":"rzp-live-123"}"""), secret: true);
        change.Waits.ShouldBeTrue();
        (change.From, change.To).ShouldBe((SettingGuard.SecretWords, SettingGuard.NewSecretWords));
        change.Summary.ShouldNotContain("rzp-live-123");

        // A secret key outside every family is a credential all the same, and so is a value saved as secret.
        SettingGuard.Judge("it.rotation.123.secret", null, JsonValue.Create("k-123"), secret: false).Waits.ShouldBeTrue();
        SettingGuard.Judge("vendor.token", null, JsonValue.Create("k-123"), secret: true).Waits.ShouldBeTrue();
        SettingGuard.Judge("integrations.sms.secret", JsonValue.Create("stored"), null, secret: true).To.ShouldBe("cleared");
    }

    [Fact]
    public void A_setting_that_is_not_guarded_never_waits()
    {
        var change = SettingGuard.Judge("billing.rateList.publish", On, Off, secret: false);
        (change.Waits, change.Guarded).ShouldBe((false, false));
        Waits("ui.theme", JsonValue.Create("light"), null).ShouldBeFalse("cleared, but nothing relies on it");
        Waits("features.telehealth", On, Off).ShouldBeFalse("a feature switched off removes a service, not a control");
        Waits("scheduling.slotMinutes", Number(15), Number(60)).ShouldBeFalse();
    }

    [Fact]
    public void The_subject_is_one_per_setting_and_facility()
    {
        var facility = Guid.Parse("0192a000-0000-7000-8000-0000000000f1");
        SettingGuard.SubjectId("lab.separateVerifier", facility).ShouldBe(SettingGuard.SubjectId("lab.separateVerifier", facility));
        SettingGuard.SubjectId("lab.separateVerifier", facility).ShouldNotBe(SettingGuard.SubjectId("lab.separateVerifier", null));
        SettingGuard.SubjectId("lab.separateVerifier", null).ShouldNotBe(SettingGuard.SubjectId("lab.requirePaymentBeforeCollection", null));
    }
}
