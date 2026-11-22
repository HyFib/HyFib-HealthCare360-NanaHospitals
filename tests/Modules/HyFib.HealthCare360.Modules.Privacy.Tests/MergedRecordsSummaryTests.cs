using HyFib.HealthCare360.Modules.Privacy.Domain;

namespace HyFib.HealthCare360.Modules.Privacy.Tests;

/// <summary>
/// The data summary of a record counts the tests and reports of the records merged into it: the Diagnostics module keeps a
/// merged duplicate's tubes, images and reports under the UHID they were issued with (<see cref="PersonalDataSource.KeptAsIssued"/>),
/// while every other module moves a merged duplicate's records to the record kept, where they are counted already.
/// </summary>
public sealed class MergedRecordsSummaryTests
{
    [Fact]
    public void Every_laboratory_imaging_and_cardiology_table_is_counted_across_merges_and_no_other_table_is()
    {
        PersonalDataCatalogue.Categories.Single(c => c.Key == "tests").Sources.ShouldAllBe(s => s.KeptAsIssued);
        PersonalDataCatalogue.Sources.Where(s => s.Table.StartsWith("diagnostics.", StringComparison.Ordinal)).ShouldAllBe(s => s.KeptAsIssued);
        PersonalDataCatalogue.Sources.Where(s => s.KeptAsIssued).ShouldAllBe(s => s.Table.StartsWith("diagnostics.", StringComparison.Ordinal));
    }
}
