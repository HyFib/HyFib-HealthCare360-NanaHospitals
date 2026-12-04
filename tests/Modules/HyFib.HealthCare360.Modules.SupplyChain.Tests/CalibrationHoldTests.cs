namespace HyFib.HealthCare360.Modules.SupplyChain.Tests;

/// <summary>
/// Equipment that failed calibration stays out of use until a calibration passes it (SC-5). Before, resolving any
/// breakdown ticket on it put it back in use: a repaired power cable returned an infusion pump that failed its flow-rate
/// calibration to the ward.
/// </summary>
public sealed class CalibrationHoldTests
{
    private static readonly DateOnly Today = new(2026, 12, 2);

    private static CalibrationRecord Certificate(DateOnly on, CalibrationResult outcome) => new()
    {
        CalibratedOn = on,
        Agency = "NABL-accredited calibration lab",
        NextDueDate = on.AddDays(outcome == CalibrationResult.Fail ? 7 : 180),
        Outcome = outcome,
    };

    private static Asset FailedPump()
    {
        var pump = new Asset { AssetTag = "NHAS000101", Name = "Volumetric infusion pump" };
        pump.RecordCalibration(Certificate(Today.AddDays(-3), CalibrationResult.Fail), (Today.AddDays(-200), CalibrationResult.Pass), openTicket: false)
            .IsSuccess.ShouldBeTrue();
        pump.Status.ShouldBe(AssetStatus.UnderMaintenance);
        return pump;
    }

    [Fact]
    public void Resolving_a_breakdown_does_not_return_equipment_that_failed_calibration()
    {
        Asset.MayReturnToService(CalibrationResult.Fail).ShouldBeFalse("a repair is not a calibration");
        Asset.MayReturnToService(CalibrationResult.Pass).ShouldBeTrue();
        Asset.MayReturnToService(CalibrationResult.Adjusted).ShouldBeTrue("adjusted into its limits, it passed");
        Asset.MayReturnToService(null).ShouldBeTrue("equipment never calibrated has no hold");
    }

    [Fact]
    public void A_passing_calibration_returns_the_equipment_to_use()
    {
        var pump = FailedPump();

        pump.RecordCalibration(Certificate(Today, CalibrationResult.Pass), (Today.AddDays(-3), CalibrationResult.Fail), openTicket: false).IsSuccess.ShouldBeTrue();

        pump.Status.ShouldBe(AssetStatus.InUse);
        pump.NextCalibrationDue.ShouldBe(Today.AddDays(180));
    }

    [Fact]
    public void A_passing_calibration_leaves_equipment_out_of_use_while_a_breakdown_is_still_open()
    {
        var pump = FailedPump();

        pump.RecordCalibration(Certificate(Today, CalibrationResult.Adjusted), (Today.AddDays(-3), CalibrationResult.Fail), openTicket: true).IsSuccess.ShouldBeTrue();

        pump.Status.ShouldBe(AssetStatus.UnderMaintenance);
    }

    [Fact]
    public void An_older_passing_certificate_entered_late_does_not_lift_a_later_failure()
    {
        var pump = FailedPump();

        pump.RecordCalibration(Certificate(Today.AddDays(-10), CalibrationResult.Pass), (Today.AddDays(-3), CalibrationResult.Fail), openTicket: false)
            .IsSuccess.ShouldBeTrue();

        pump.Status.ShouldBe(AssetStatus.UnderMaintenance);
    }

    [Fact]
    public void A_pass_does_not_return_equipment_held_for_a_breakdown_alone()
    {
        var monitor = new Asset { AssetTag = "NHAS000102", Name = "Multipara monitor" };
        monitor.MarkUnderMaintenance().IsSuccess.ShouldBeTrue();

        monitor.RecordCalibration(Certificate(Today, CalibrationResult.Pass), (Today.AddDays(-180), CalibrationResult.Pass), openTicket: true).IsSuccess.ShouldBeTrue();

        monitor.Status.ShouldBe(AssetStatus.UnderMaintenance, "its breakdown ticket decides that");
    }
}
