using HyFib.HealthCare360.Modules.Privacy.Domain;

namespace HyFib.HealthCare360.Modules.Privacy.Tests;

/// <summary>
/// The data summary of a record counts the tests and reports of the records merged into it: the Diagnostics module keeps a
/// merged duplicate's tubes, images and reports under the UHID they were issued with (<see cref="PersonalDataSource.KeptAsIssued"/>).
/// Which other tables a merge leaves on the duplicate is for <c>PatientMergeCoverageTests</c> (ArchitectureTests), which
/// reads the merge's code.
/// </summary>
public sealed class MergedRecordsSummaryTests
{
    [Fact]
    public void Every_laboratory_imaging_and_cardiology_table_is_counted_across_merges()
    {
        PersonalDataCatalogue.Categories.Single(c => c.Key == "tests").Sources.ShouldAllBe(s => s.KeptAsIssued);
        PersonalDataCatalogue.Sources.Where(s => s.Table.StartsWith("diagnostics.", StringComparison.Ordinal)).ShouldAllBe(s => s.KeptAsIssued);
    }
}
