using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory.Rules;

namespace HyFib.HealthCare360.Modules.Diagnostics.Tests.Laboratory;

/// <summary>
/// Tests drawn during a stay whose results are not released hold its planned discharge (<see cref="PendingResults"/>),
/// naming what is pending: the tests, the tube and when it was drawn. A doctor may discharge over the hold, saying how
/// the results will be followed up; Inpatient decides that and audits it. PendingResultDischargeHolds reads the stay's
/// tests; DischargeHoldOverrideTests (integration tests) runs it over the API.
/// </summary>
public sealed class PendingResultHoldTests
{
    private static readonly DateTimeOffset TenFortyTwo = new(2026, 11, 22, 5, 12, 0, TimeSpan.Zero); // 10:42 am in India

    [Theory]
    [InlineData(LabOrderItemStatus.Collected, true)]
    [InlineData(LabOrderItemStatus.InLab, true)]
    [InlineData(LabOrderItemStatus.ResultsEntered, true)]
    [InlineData(LabOrderItemStatus.Verified, true)]
    [InlineData(LabOrderItemStatus.Ordered, false)]
    [InlineData(LabOrderItemStatus.Released, false)]
    [InlineData(LabOrderItemStatus.Cancelled, false)]
    public void A_test_holds_from_its_draw_until_its_result_is_released_or_it_is_cancelled(LabOrderItemStatus status, bool holds) =>
        PendingResults.IsDrawnAwaitingResult(status).ShouldBe(holds);

    [Fact]
    public void Nothing_drawn_and_waiting_holds_nothing() => PendingResults.DischargeHolds([]).ShouldBeEmpty();

    [Fact]
    public void A_tube_drawn_with_no_result_holds_a_planned_discharge_naming_the_tests_the_tube_and_when_it_was_drawn()
    {
        var hold = PendingResults.DischargeHolds(
        [
            new PendingTest("C-reactive protein", "NHLB2600000123", "260000123", ContainerType.Plain, TenFortyTwo),
            new PendingTest("Serum creatinine", "NHLB2600000123", "260000123", ContainerType.Plain, TenFortyTwo),
        ]).ShouldHaveSingleItem();

        (hold.Code, hold.PlannedDischargeOnly, hold.Overridable).ShouldBe((PendingResults.Code, true, true));
        hold.Message.ShouldContain("C-reactive protein, Serum creatinine", Case.Sensitive, "the tests of one tube together");
        hold.Message.ShouldContain("plain tube 260000123");
        hold.Message.ShouldContain("drawn 22 Nov 2026, 10:42 am", Case.Sensitive, "when, in India time");
        hold.Message.ShouldContain("how the pending results will be followed up and by whom");
    }

    [Fact]
    public void Each_tube_is_named_and_a_test_drawn_without_a_tube_on_record_by_its_accession()
    {
        var hold = PendingResults.DischargeHolds(
        [
            new PendingTest("Blood culture", "NHLB2600000124", "260000124", ContainerType.SterileContainer, TenFortyTwo.AddMinutes(20)),
            new PendingTest("Complete blood count", "NHLB2600000123", "260000125", ContainerType.Edta, TenFortyTwo),
            new PendingTest("Histopathology (outside laboratory)", "NHLB2600000126", null, null, null),
        ]).ShouldHaveSingleItem("one hold names everything pending for the stay");

        hold.Message.ShouldContain("Blood culture (sterile container 260000124, drawn 22 Nov 2026, 11:02 am)");
        hold.Message.ShouldContain("Complete blood count (EDTA tube 260000125, drawn 22 Nov 2026, 10:42 am)");
        hold.Message.ShouldContain("Histopathology (outside laboratory) (accession NHLB2600000126)");
        hold.Message.IndexOf("Complete blood count", StringComparison.Ordinal)
            .ShouldBeLessThan(hold.Message.IndexOf("Blood culture", StringComparison.Ordinal), "drawn first, named first");
    }

    [Fact]
    public void The_hold_is_keyed_by_the_tests_it_names_so_a_test_drawn_since_is_a_hold_the_doctor_has_not_seen()
    {
        var crp = new PendingTest("C-reactive protein", "NHLB2600000123", "260000123", ContainerType.Plain, TenFortyTwo);
        var culture = new PendingTest("Blood culture", "NHLB2600000124", "260000124", ContainerType.SterileContainer, TenFortyTwo.AddMinutes(20));
        var seen = PendingResults.DischargeHolds([crp]).ShouldHaveSingleItem();
        var now = PendingResults.DischargeHolds([crp, culture]).ShouldHaveSingleItem();

        seen.Key.ShouldStartWith(PendingResults.Code + ":");
        (now.Code, now.Key == seen.Key).ShouldBe((seen.Code, false), "the same kind of hold, naming one test more");
        PendingResults.DischargeHolds([culture, crp]).ShouldHaveSingleItem().Key.ShouldBe(now.Key, "whatever order the tests are read in");
    }
}
