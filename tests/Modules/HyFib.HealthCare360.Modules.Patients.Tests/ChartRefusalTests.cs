using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Patients.Tests;

/// <summary>
/// The chart's refusal of a record in a sensitive category names no category (R-4): the person refused is the one who may
/// not know that the patient has HIV, a mental illness, a termination of pregnancy or a sexual assault on record.
/// </summary>
public sealed class ChartRefusalTests
{
    [Fact]
    public void The_refusal_names_no_sensitive_category()
    {
        foreach (var category in Enum.GetValues<SensitiveCategory>().Where(c => c != SensitiveCategory.None))
        {
            PatientAccessGuard.ChartRefusal.ShouldNotContain(SensitiveCategories.Describe(category), Case.Insensitive);
        }

        foreach (var word in new[] { "HIV", "mental", "pregnancy", "MTP", "violence", "assault", "confidential" })
        {
            PatientAccessGuard.ChartRefusal.ShouldNotContain(word, Case.Insensitive);
        }
    }
}
