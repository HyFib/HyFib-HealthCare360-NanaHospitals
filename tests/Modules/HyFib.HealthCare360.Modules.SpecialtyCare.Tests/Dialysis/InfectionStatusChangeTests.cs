using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Dialysis;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Dialysis;

/// <summary>
/// A dialysis patient's infection status (maker-checker, slice 15): a sero-negative patient found positive is isolated
/// at once; taking a patient off a positive status waits for a second person; the lab result must test for the infection
/// concerned and be recent.
/// </summary>
public sealed class InfectionStatusChangeTests
{
    [Theory]
    [InlineData(SeroStatus.Negative, SeroStatus.HBsAg, false)]
    [InlineData(SeroStatus.Negative, SeroStatus.HIV, false)]
    [InlineData(SeroStatus.HBsAg, SeroStatus.Negative, true)]
    [InlineData(SeroStatus.HCV, SeroStatus.HIV, true)]
    [InlineData(SeroStatus.AwaitingSerology, SeroStatus.Negative, true)]
    [InlineData(SeroStatus.AwaitingSerology, SeroStatus.HBsAg, false)]
    [InlineData(SeroStatus.AwaitingSerology, SeroStatus.HIV, false)]
    public void Only_isolating_a_patient_is_made_at_once_and_every_move_to_sero_negative_waits(SeroStatus current, SeroStatus asked, bool waits) =>
        InfectionStatusChange.Waits(current, asked).ShouldBe(waits);

    [Fact]
    public void The_result_tests_for_the_infection_asked_for_or_back_to_negative_the_one_the_patient_has()
    {
        InfectionStatusChange.Tested(SeroStatus.Negative, SeroStatus.HCV).ShouldBe(SeroStatus.HCV);
        InfectionStatusChange.Tested(SeroStatus.HBsAg, SeroStatus.Negative).ShouldBe(SeroStatus.HBsAg);
    }

    [Theory]
    [InlineData(SeroStatus.HBsAg, "LAB-HBSAG", "Hepatitis B surface antigen (HBsAg)", true)]
    [InlineData(SeroStatus.HCV, "LAB-HCV", "Anti-HCV antibodies", true)]
    [InlineData(SeroStatus.HIV, "LAB-HIV", "HIV 1 & 2 antibodies with p24 antigen", true)]
    [InlineData(SeroStatus.HBsAg, "LAB-HCV", "Anti-HCV antibodies", false)]
    [InlineData(SeroStatus.HIV, "LAB-FBS", "Fasting blood sugar", false)]
    [InlineData(SeroStatus.HBsAg, "LAB-HBSAB", "Hepatitis B surface antibody (anti-HBs)", false)]
    [InlineData(SeroStatus.HBsAg, "LAB-ANTIHBS", "Anti-HBs titre", false)]
    [InlineData(SeroStatus.HBsAg, "LAB-HBC", "Hepatitis B core antibody (anti-HBc total)", false)]
    [InlineData(SeroStatus.HBsAg, "LAB-HBEAG", "Hepatitis B e antigen", false)]
    [InlineData(SeroStatus.HBsAg, "LAB-HBS", "HBs Ag (rapid card)", true)]
    [InlineData(SeroStatus.HBsAg, "HEPB-SAG", "Hepatitis B surface Ag", true)]
    [InlineData(SeroStatus.HBsAg, "LAB-HBV", "Hep B sAg (CLIA)", true)]
    [InlineData(SeroStatus.HBsAg, "LAB-HBSAB2", "Hepatitis B surface Ab", false)]
    [InlineData(SeroStatus.HIV, "LAB-HIVRNA", "HIV-1 RNA viral load (quantitative)", false)]
    [InlineData(SeroStatus.HIV, "LAB-HIVVL", "HIV viral load", false)]
    [InlineData(SeroStatus.HIV, "LAB-HIVPCR", "HIV-1 PCR", false)]
    [InlineData(SeroStatus.HIV, "LAB-CD4", "CD4 count (HIV monitoring)", false)]
    [InlineData(SeroStatus.HIV, "LAB-HIVWB", "HIV-1 Western blot (confirmatory)", true)]
    public void A_result_supports_only_the_infection_it_tests_for(SeroStatus infection, string code, string name, bool supports) =>
        InfectionStatusChange.TestsFor(infection, code, name).ShouldBe(supports);

    [Fact]
    public void A_result_older_than_the_rescreening_interval_or_in_the_future_does_not_decide_the_status()
    {
        var today = new DateOnly(2026, 11, 8);
        InfectionStatusChange.Recent(today.AddDays(-90), today).ShouldBeTrue();
        InfectionStatusChange.Recent(today.AddDays(-91), today).ShouldBeFalse();
        InfectionStatusChange.Recent(today.AddDays(1), today).ShouldBeFalse();
    }

    [Fact]
    public void A_patient_awaiting_serology_is_never_put_back_to_awaiting_and_negative_rests_on_any_screen()
    {
        InfectionStatusChange.CanBeAsked(SeroStatus.AwaitingSerology).ShouldBeFalse();
        InfectionStatusChange.CanBeAsked(SeroStatus.Negative).ShouldBeTrue();
        InfectionStatusChange.TestsForAny("LAB-HBSAG", "Hepatitis B surface antigen (HBsAg)").ShouldBeTrue();
        InfectionStatusChange.TestsForAny("LAB-HIV", "HIV 1 & 2 antibodies").ShouldBeTrue();
        InfectionStatusChange.TestsForAny("LAB-FBS", "Fasting blood sugar").ShouldBeFalse();
    }

    [Theory]
    [InlineData("Non-reactive", null, ScreenReading.NonReactive)]
    [InlineData("Negative", null, ScreenReading.NonReactive)]
    [InlineData("Not detected", null, ScreenReading.NonReactive)]
    [InlineData("Reactive", null, ScreenReading.Reactive)]
    [InlineData("Positive", null, ScreenReading.Reactive)]
    [InlineData("Detected", null, ScreenReading.Reactive)]
    [InlineData("Not Reactive", null, ScreenReading.NonReactive)]
    [InlineData("NOT REACTIVE (S/CO 0.21)", ResultFlagKind.Normal, ScreenReading.NonReactive)]
    [InlineData("Unreactive", null, ScreenReading.NonReactive)]
    [InlineData("Undetected", null, ScreenReading.NonReactive)]
    [InlineData("Target not detected", null, ScreenReading.NonReactive)]
    [InlineData("Undetectable", null, ScreenReading.NonReactive)]
    [InlineData("Absent", null, ScreenReading.NonReactive)]
    [InlineData("Weakly reactive", null, ScreenReading.Reactive)]
    [InlineData("0.12", ResultFlagKind.Normal, ScreenReading.NonReactive)]
    [InlineData("4.80 S/CO", ResultFlagKind.Abnormal, ScreenReading.Reactive)]
    [InlineData("0.12", null, ScreenReading.Unclear)]
    [InlineData("Equivocal", ResultFlagKind.Normal, ScreenReading.Unclear)]
    [InlineData("Indeterminate", null, ScreenReading.Unclear)]
    [InlineData("Borderline", ResultFlagKind.Abnormal, ScreenReading.Unclear)]
    [InlineData(null, ResultFlagKind.Normal, ScreenReading.NonReactive)]
    [InlineData(null, ResultFlagKind.Abnormal, ScreenReading.Reactive)]
    [InlineData(null, ResultFlagKind.Critical, ScreenReading.Reactive)]
    [InlineData(null, null, ScreenReading.Unclear)]
    [InlineData("  ", null, ScreenReading.Unclear)]
    public void A_screen_is_read_from_its_value_or_its_flag(string? value, ResultFlagKind? flag, ScreenReading expected) =>
        InfectionStatusChange.Read(value, flag).ShouldBe(expected);

    [Fact]
    public void A_patient_awaiting_serology_needs_all_three_screens()
    {
        InfectionStatusChange.Screens.ShouldBe([SeroStatus.HBsAg, SeroStatus.HCV, SeroStatus.HIV]);
        InfectionStatusChange.Screens.ShouldAllBe(s => InfectionStatusChange.TestsForAny(s == SeroStatus.HBsAg ? "LAB-HBSAG" : s == SeroStatus.HCV ? "LAB-HCV" : "LAB-HIV", string.Empty));
    }

    [Theory]
    [InlineData(SeroStatus.Negative, SeroStatus.Negative, true, true)]
    [InlineData(SeroStatus.AwaitingSerology, SeroStatus.Negative, false, true)]
    [InlineData(SeroStatus.Negative, SeroStatus.HBsAg, false, false)]
    [InlineData(SeroStatus.HBsAg, SeroStatus.Negative, false, false)]
    [InlineData(SeroStatus.HBsAg, SeroStatus.HBsAg, false, false)]
    public void A_sero_negative_patients_re_screening_rests_on_the_three_screens_like_a_first_sero_negative_status(
        SeroStatus current, SeroStatus asked, bool rescreening, bool allScreens)
    {
        InfectionStatusChange.IsRescreening(current, asked).ShouldBe(rescreening);
        InfectionStatusChange.RestsOnAllScreens(current, asked).ShouldBe(allScreens);
        if (rescreening)
        {
            InfectionStatusChange.Waits(current, asked).ShouldBeFalse("the status does not change: no second person");
        }
    }
}
