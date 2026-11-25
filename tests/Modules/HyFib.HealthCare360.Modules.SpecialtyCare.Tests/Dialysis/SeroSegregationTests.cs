using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Dialysis;
using HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Support;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Dialysis;

/// <summary>Sero-segregation (DIA-02): a patient may only be dialysed on a machine of exactly their sero category.</summary>
public sealed class SeroSegregationTests
{
    public static TheoryData<SeroStatus, SeroStatus> AllPairs()
    {
        var data = new TheoryData<SeroStatus, SeroStatus>();
        foreach (var patient in Enum.GetValues<SeroStatus>())
        {
            foreach (var machine in Enum.GetValues<SeroStatus>())
            {
                data.Add(patient, machine);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(AllPairs))]
    public void Only_the_same_sero_category_is_compatible(SeroStatus patient, SeroStatus machine)
    {
        SeroSegregation.IsCompatible(patient, machine).ShouldBe(patient == machine);
        SeroSegregation.EnsureCompatible(patient, machine, "HD-01").IsSuccess.ShouldBe(patient == machine);
    }

    [Fact]
    public void Mismatch_error_explains_both_categories()
    {
        var error = SeroSegregation.EnsureCompatible(SeroStatus.HBsAg, SeroStatus.Negative, "HD-02").Error!;

        error.Code.ShouldBe("dialysis.sero_mismatch");
        error.Message.ShouldContain("HD-02");
        error.Message.ShouldContain("HBsAg-positive");
        error.Message.ShouldContain("sero-negative");
    }

    [Fact]
    public void Hepatitis_b_positive_patients_never_reuse_dialyzers()
    {
        SeroSegregation.AllowsDialyzerReuse(SeroStatus.HBsAg).ShouldBeFalse();
        SeroSegregation.AllowsDialyzerReuse(SeroStatus.Negative).ShouldBeTrue();

        var profile = new DialysisPatientProfile { SeroStatus = SeroStatus.HBsAg, ReusePolicy = DialyzerReusePolicy.Reuse, MaxDialyzerUses = 8 };
        profile.EffectiveMaxDialyzerUses.ShouldBe(1);
    }

    [Fact]
    public void Reuse_policy_limits_uses_for_other_patients()
    {
        new DialysisPatientProfile { SeroStatus = SeroStatus.HCV, ReusePolicy = DialyzerReusePolicy.Reuse, MaxDialyzerUses = 8 }.EffectiveMaxDialyzerUses.ShouldBe(8);
        new DialysisPatientProfile { SeroStatus = SeroStatus.Negative, ReusePolicy = DialyzerReusePolicy.SingleUse, MaxDialyzerUses = 8 }.EffectiveMaxDialyzerUses.ShouldBe(1);
    }

    [Fact]
    public void Sero_rescreening_is_due_after_three_months_or_when_never_tested()
    {
        SeroSegregation.IsRescreeningDue(null, TestData.Today).ShouldBeTrue();
        SeroSegregation.IsRescreeningDue(TestData.Today.AddDays(-90), TestData.Today).ShouldBeFalse();
        SeroSegregation.IsRescreeningDue(TestData.Today.AddDays(-91), TestData.Today).ShouldBeTrue();
    }

    [Fact]
    public void Machine_is_ready_only_when_matched_idle_in_service_and_disinfected()
    {
        var machine = new DialysisMachine { Code = "HD-04", SeroDedication = SeroStatus.HBsAg, Status = DialysisMachineStatus.Available };

        machine.EnsureReadyFor(SeroStatus.Negative).Error!.Code.ShouldBe("dialysis.sero_mismatch");
        machine.EnsureReadyFor(SeroStatus.HBsAg).IsSuccess.ShouldBeTrue();

        machine.Status = DialysisMachineStatus.Maintenance;
        machine.EnsureReadyFor(SeroStatus.HBsAg).Error!.Code.ShouldBe("dialysis.machine_unavailable");

        machine.Status = DialysisMachineStatus.InUse;
        machine.EnsureReadyFor(SeroStatus.HBsAg).Error!.Code.ShouldBe("dialysis.machine_busy");
    }

    [Fact]
    public void Machine_must_be_disinfected_between_patients()
    {
        var machine = new DialysisMachine { Code = "HD-01", SeroDedication = SeroStatus.Negative, Status = DialysisMachineStatus.InUse };
        machine.Release(TestData.Now);

        machine.NeedsDisinfection.ShouldBeTrue();
        machine.EnsureReadyFor(SeroStatus.Negative).Error!.Code.ShouldBe("dialysis.machine_not_disinfected");

        machine.RecordDisinfection("Heat + citric acid", TestData.Now.AddMinutes(20)).IsSuccess.ShouldBeTrue();
        machine.NeedsDisinfection.ShouldBeFalse();
        machine.EnsureReadyFor(SeroStatus.Negative).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void Running_machine_cannot_be_disinfected() =>
        new DialysisMachine { Code = "HD-01", Status = DialysisMachineStatus.InUse }.RecordDisinfection("Heat", TestData.Now).Error!.Code
            .ShouldBe("dialysis.machine_busy");

    [Fact]
    public void A_new_profile_has_no_status_by_default()
    {
        new DialysisPatientProfile().SeroStatus.ShouldBe(SeroStatus.AwaitingSerology);
    }

    [Fact]
    public void Only_the_patients_nephrologist_or_a_consultant_may_override_an_overdue_rescreening()
    {
        var nephrologist = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();

        // The patient's own nephrologist, of any kind (a resident or a visiting doctor included), and any Consultant.
        SeroSegregation.MayOverride(nephrologist, true, false, nephrologist).ShouldBeTrue();
        SeroSegregation.MayOverride(other, true, true, nephrologist).ShouldBeTrue();
        SeroSegregation.MayOverride(other, true, true, null).ShouldBeTrue();

        // A resident or a visiting doctor who is not the patient's nephrologist, an inactive practitioner, and an account with none.
        SeroSegregation.MayOverride(other, true, false, nephrologist).ShouldBeFalse();
        SeroSegregation.MayOverride(other, true, false, null).ShouldBeFalse();
        SeroSegregation.MayOverride(nephrologist, false, true, nephrologist).ShouldBeFalse();
        SeroSegregation.MayOverride(null, true, true, nephrologist).ShouldBeFalse();
        SeroSegregation.CheckRescreening(new SeroCheck(SeroStatus.Negative, TestData.Today.AddDays(-200), TestData.Today,
            new RescreeningOverride("Sample drawn, result pending", Guid.CreateVersion7(), "Dr. Resident", false))).Error!.Message
            .ShouldContain("a resident or a visiting doctor may not");
    }

    [Fact]
    public void Awaiting_serology_has_its_own_category_and_single_use_dialyzers()
    {
        SeroSegregation.Describe(SeroStatus.AwaitingSerology).ShouldBe("awaiting-serology");
        SeroSegregation.AllowsDialyzerReuse(SeroStatus.AwaitingSerology).ShouldBeFalse();
        new DialysisPatientProfile { SeroStatus = SeroStatus.AwaitingSerology, ReusePolicy = DialyzerReusePolicy.Reuse, MaxDialyzerUses = 8 }
            .EffectiveMaxDialyzerUses.ShouldBe(1);
        SeroSegregation.EnsureCompatible(SeroStatus.AwaitingSerology, SeroStatus.Negative, "HD-01").Error!.Message.ShouldContain("awaiting-serology");
    }

    [Fact]
    public void Only_a_sero_negative_patient_with_an_overdue_rescreening_is_blocked()
    {
        var today = TestData.Today;
        SeroSegregation.BlocksSession(SeroStatus.Negative, today.AddDays(-91), today).ShouldBeTrue();
        SeroSegregation.BlocksSession(SeroStatus.Negative, null, today).ShouldBeTrue();
        SeroSegregation.BlocksSession(SeroStatus.Negative, today.AddDays(-90), today).ShouldBeFalse();
        SeroSegregation.BlocksSession(SeroStatus.HBsAg, today.AddDays(-400), today).ShouldBeFalse();
        SeroSegregation.BlocksSession(SeroStatus.AwaitingSerology, null, today).ShouldBeFalse();
        SeroSegregation.IsRescreeningDue(SeroStatus.AwaitingSerology, null, today).ShouldBeFalse();
    }

    [Fact]
    public void Check_rescreening_says_whether_the_session_goes_ahead_on_an_override()
    {
        var today = TestData.Today;
        var doctor = new RescreeningOverride("Sample drawn, result pending", Guid.CreateVersion7(), "Dr. Meena Iyer", true);

        SeroSegregation.CheckRescreening(SeroCheck.Current(SeroStatus.Negative, today)).Value.ShouldBeFalse();
        SeroSegregation.CheckRescreening(new SeroCheck(SeroStatus.Negative, today.AddDays(-200), today, doctor)).Value.ShouldBeTrue();
        SeroSegregation.CheckRescreening(new SeroCheck(SeroStatus.Negative, today.AddDays(-200), today)).Error!.Code.ShouldBe("dialysis.rescreening_overdue");
        SeroSegregation.CheckRescreening(new SeroCheck(SeroStatus.Negative, today.AddDays(-200), today, doctor with { Reason = "short" })).Error!.Code
            .ShouldBe("validation");
        SeroSegregation.CheckRescreening(new SeroCheck(SeroStatus.Negative, today.AddDays(-200), today, doctor with { IsDoctor = false })).Error!.Code
            .ShouldBe("dialysis.rescreening_override_doctor");
    }
}
