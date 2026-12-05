using System.Text.Json.Nodes;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Settings;
using NSubstitute;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// The rule that an out-patient visit's steps are mandatory (SRS 2.3.D, OPW-07): on as it ships, off only where a facility or
/// the hospital sets it so (and turning it off waits for a second administrator), and the steps each gate needs.
/// </summary>
public sealed class OutpatientJourneyRulesTests
{
    private static readonly Guid Facility = Guid.CreateVersion7();

    private static ISettingsService Settings(bool? value)
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetAsync<bool?>(OutpatientJourneyRules.Setting, Facility, Arg.Any<CancellationToken>()).Returns(value);
        return settings;
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task The_steps_are_mandatory_unless_the_setting_is_false(bool? setting, bool mandatory) =>
        (await OutpatientJourneyRules.MandatoryAsync(Settings(setting), Facility, TestContext.Current.CancellationToken)).ShouldBe(mandatory);

    [Fact]
    public void The_doctor_starts_after_the_vitals_finishes_after_the_outcome_and_the_visit_completes_after_every_step()
    {
        OutpatientJourneyRules.Needs(OutpatientGate.StartConsultation).ShouldBe([OutpatientStep.Vitals]);
        OutpatientJourneyRules.Needs(OutpatientGate.ConcludeConsultation).ShouldBe([OutpatientStep.Vitals, OutpatientStep.Consultation]);
        OutpatientJourneyRules.Needs(OutpatientGate.CompleteVisit).ShouldBe(
        [
            OutpatientStep.CheckIn, OutpatientStep.Vitals, OutpatientStep.Consultation, OutpatientStep.Pharmacy, OutpatientStep.ConsultationBill,
            OutpatientStep.PharmacyBill,
        ]);
    }

    [Fact]
    public void Turning_the_steps_off_waits_for_a_second_administrator_and_turning_them_on_is_at_once()
    {
        static bool Waits(JsonNode? inForce, JsonNode? asked) => SettingGuard.Judge(OutpatientJourneyRules.Setting, inForce, asked, secret: false).Waits;

        Waits(null, JsonValue.Create(false)).ShouldBeTrue("not set is on, as it ships");
        Waits(JsonValue.Create(true), JsonValue.Create(false)).ShouldBeTrue();
        Waits(JsonValue.Create(false), JsonValue.Create(true)).ShouldBeFalse();
    }
}
