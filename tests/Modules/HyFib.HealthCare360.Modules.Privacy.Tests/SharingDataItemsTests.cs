using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Privacy.Domain;

namespace HyFib.HealthCare360.Modules.Privacy.Tests;

/// <summary>
/// A consent manager's record-sharing artefact shares the kinds of records its data items name, and nothing else
/// (review IV-1): before, an artefact for "lab reports" shared the whole record.
/// </summary>
public sealed class SharingDataItemsTests
{
    [Fact]
    public void Each_kind_goes_by_its_words_in_lower_case_joined_by_dashes()
    {
        SharingDataItems.NameOf(SharedRecordKind.ScansAndHeartTests).ShouldBe("scans-and-heart-tests");
        SharingDataItems.NameOf(SharedRecordKind.LabResults).ShouldBe("lab-results");
        SharingDataItems.All.Count.ShouldBe(Enum.GetValues<SharedRecordKind>().Length);
        SharingDataItems.Read(SharingDataItems.All).Kinds.ShouldBe(Enum.GetValues<SharedRecordKind>());
    }

    [Theory]
    [InlineData("lab-reports", SharedRecordKind.LabResults)]
    [InlineData("Lab results", SharedRecordKind.LabResults)]
    [InlineData("LAB_RESULTS", SharedRecordKind.LabResults)]
    [InlineData("vital-signs", SharedRecordKind.VitalSigns)]
    [InlineData("immunizations", SharedRecordKind.Immunisations)]
    [InlineData("vaccination-record", SharedRecordKind.Immunisations)]
    [InlineData("prescriptions", SharedRecordKind.Medicines)]
    [InlineData("counselling-notes", SharedRecordKind.CounsellingNotes)]
    public void An_item_names_one_kind(string item, SharedRecordKind kind)
    {
        var read = SharingDataItems.Read([item]);

        read.Kinds.ShouldBe([kind]);
        read.Unknown.ShouldBeEmpty();
    }

    [Fact]
    public void Lab_reports_share_lab_results_and_nothing_else()
    {
        var read = SharingDataItems.Read(["lab-reports"]);

        read.Kinds.ShouldBe([SharedRecordKind.LabResults]);
        read.Kinds.ShouldNotContain(SharedRecordKind.Visits);
        read.Kinds.ShouldNotContain(SharedRecordKind.ClinicalNotes);
    }

    [Fact]
    public void Items_that_name_no_kind_are_given_back_never_taken_as_the_whole_record()
    {
        var read = SharingDataItems.Read(["allergies", "discharge-summary", "everything", "allergy-intolerances"]);

        read.Kinds.ShouldBe([SharedRecordKind.Allergies]);
        read.Unknown.ShouldBe(["discharge-summary", "everything"]);
    }
}
