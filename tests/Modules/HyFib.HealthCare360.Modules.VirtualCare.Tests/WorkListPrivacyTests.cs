using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.VirtualCare.Domain;
using HyFib.HealthCare360.Modules.VirtualCare.Features.Rpm;
using HyFib.HealthCare360.Modules.VirtualCare.Hubs;
using HyFib.HealthCare360.Modules.VirtualCare.Services;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Modules.VirtualCare.Tests;

/// <summary>
/// The monitoring worklist, the alert queue and the video consultation list show a patient whose chart the user may not
/// open as the doctor's worklist does (review IV-5); and a family member joining a video call from their own number is
/// shown by their own name, never the patient's (IV-9).
/// </summary>
public sealed class WorkListPrivacyTests
{
    private static readonly DateTimeOffset Raised = new(2026, 9, 28, 4, 30, 0, TimeSpan.Zero);

    private static RpmAlertDto Alert() => new(
        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "NH2600123", "Asha Rao", RpmAlertKind.Threshold, RpmAlertSeverity.Critical, RpmAlertStatus.Open,
        RpmReadingType.SystolicBp, 192, "mmHg", "Critical: Systolic BP 192 mmHg", Raised, Raised, 1, null, null, "Called her; on her way in",
        0, null, null, null, false);

    [Fact]
    public void A_restricted_patients_alert_names_nobody_and_carries_no_reading()
    {
        var masked = WorkListPrivacy.Mask(Alert(), ChartWithholding.Restricted);

        (masked.PatientName, masked.Message).ShouldBe((WorkListPrivacy.RestrictedName, WorkListPrivacy.RestrictedText));
        (masked.ReadingType, masked.Value, masked.Unit, masked.Notes).ShouldBe((null, null, null, null));
        (masked.Uhid, masked.Severity, masked.Status).ShouldBe(("NH2600123", RpmAlertSeverity.Critical, RpmAlertStatus.Open), "the work is still seen");
    }

    [Fact]
    public void A_confidential_patient_keeps_the_name_but_not_the_reading()
    {
        var masked = WorkListPrivacy.Mask(Alert(), ChartWithholding.Confidential);

        (masked.PatientName, masked.Message, masked.Value).ShouldBe(("Asha Rao", WorkListPrivacy.ConfidentialText, (decimal?)null));
    }

    [Fact]
    public void A_restricted_patient_on_the_worklist_is_named_as_restricted_and_a_confidential_one_keeps_the_name()
    {
        var enrolled = new RpmEnrollmentListItem(Guid.NewGuid(), Guid.NewGuid(), "NH2600124", "Ravi Kumar", Gender.Male, "61 y", Guid.NewGuid(), "Hypertension control",
            RpmProgramKind.Hypertension, RpmEnrollmentStatus.Active, new DateOnly(2026, 9, 1), null, Raised, 1, 1);

        WorkListPrivacy.Mask(enrolled, ChartWithholding.Restricted).PatientName.ShouldBe(WorkListPrivacy.RestrictedName);
        WorkListPrivacy.Mask(enrolled, ChartWithholding.Confidential).ShouldBe(enrolled);
    }

    [Theory]
    [InlineData("Ravi Rao", "Ravi Rao (family member)")]
    [InlineData("  Ravi   Rao ", "Ravi Rao (family member)")]
    [InlineData(null, "Family member")]
    [InlineData(" ", "Family member")]
    public void A_family_member_is_shown_by_their_own_name(string? account, string shown) =>
        TelehealthHub.FamilyMemberName(account).ShouldBe(shown);
}
