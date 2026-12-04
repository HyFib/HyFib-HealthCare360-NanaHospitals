using HyFib.HealthCare360.Modules.Clinical.Documents;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.DischargeSummaries;
using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Modules.Clinical.Tests.Documents;

/// <summary>
/// An amended discharge summary keeps its signer's name and signature, and names beside the amendment the doctor who made
/// it, in every language the summary is printed in.
/// </summary>
public sealed class DischargeSummaryAmenderTests
{
    private static readonly DateTimeOffset SignedAt = new(2026, 9, 25, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset AmendedAt = new(2026, 9, 26, 5, 30, 0, TimeSpan.Zero);

    [Fact]
    public void The_amendment_line_names_who_amended_the_summary_and_the_signature_stays_the_signers()
    {
        var body = DischargeSummaryDocument.Body(Print("Dr Ravi Kumar"), null, null).ToString();

        body.ShouldContain("Signed 25 Sep 2026, 1:30 pm · amended 26 Sep 2026, 11:00 am (Dr Ravi Kumar: Discharge dose corrected)");
        body.ShouldContain("<div class=\"line\">Dr Kavita Menon</div>");
    }

    [Fact]
    public void The_amender_is_named_in_the_patients_language_too()
    {
        var body = DischargeSummaryDocument.Body(Print("Dr Ravi Kumar"), null, null, null, DocumentText.Hindi).ToString();

        body.ShouldContain("(Dr Ravi Kumar: Discharge dose corrected)");
    }

    [Fact]
    public void A_summary_amended_before_the_amender_was_recorded_shows_the_reason_alone()
    {
        var body = DischargeSummaryDocument.Body(Print(null), null, null).ToString();

        body.ShouldContain("amended 26 Sep 2026, 11:00 am (Discharge dose corrected)");
    }

    private static DischargeSummaryPrint Print(string? amendedBy) => new(
        new DischargeSummaryDto(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), "Dr Arjun Rao", SignedAt.AddDays(-5), SignedAt.AddHours(-2),
            "Acute subendocardial myocardial infarction", ["I21.4"], "Chest pain for 2 hours", "Admitted to CCU.", null, null, "Stable, ambulant",
            "Aspirin 75 mg once a day", null, null, null, DischargeSummaryStatus.Amended, SignedAt, Guid.NewGuid(), "Discharge dose corrected", AmendedAt, 1, 2)
        {
            SignedByName = "Dr Kavita Menon",
            AmendedByName = amendedBy,
        },
        new PatientSummary(Guid.NewGuid(), "NH-000123", "Asha Rao", Gender.Female, null, "58 y", null, BloodGroup.Unknown, PatientCategory.General, false, false,
            null),
        null,
        new PrescriberInfo(Guid.NewGuid(), "Dr Kavita Menon", "MD, DM (Cardiology)", "Karnataka Medical Council", "KMC-11223", "Cardiology", "Cardiology",
            null));
}
