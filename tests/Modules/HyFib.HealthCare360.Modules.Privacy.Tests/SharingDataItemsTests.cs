using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Privacy.Domain;

namespace HyFib.HealthCare360.Modules.Privacy.Tests;

/// <summary>
/// A consent manager's record-sharing artefact shares the kinds of records its data items name, and nothing else
/// (review IV-1): before, an artefact for "lab reports" shared the whole record. A consent manager names records in its
/// own words, so an item may be a kind's name, plural or singular, a FHIR resource type that is one kind, or an ABDM
/// health-information type HC360 sends; one naming records shared only within a wider kind is refused with what to name
/// instead.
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

    [Theory]
    [InlineData("lab-report", SharedRecordKind.LabResults)]
    [InlineData("allergy", SharedRecordKind.Allergies)]
    [InlineData("vaccination", SharedRecordKind.Immunisations)]
    [InlineData("medication", SharedRecordKind.Medicines)]
    [InlineData("visit", SharedRecordKind.Visits)]
    [InlineData("clinical note", SharedRecordKind.ClinicalNotes)]
    [InlineData("procedure", SharedRecordKind.Procedures)]
    public void A_kind_may_be_named_in_the_singular(string item, SharedRecordKind kind) =>
        SharingDataItems.Read([item]).Kinds.ShouldBe([kind]);

    [Theory]
    [InlineData("AllergyIntolerance", SharedRecordKind.Allergies)]
    [InlineData("MedicationRequest", SharedRecordKind.Medicines)]
    [InlineData("Immunization", SharedRecordKind.Immunisations)]
    [InlineData("Procedure", SharedRecordKind.Procedures)]
    [InlineData("Encounter", SharedRecordKind.Visits)]
    public void A_fhir_resource_type_that_is_one_kind_names_it(string item, SharedRecordKind kind) =>
        SharingDataItems.Read([item]).Kinds.ShouldBe([kind]);

    [Theory]
    [InlineData("Prescription", new[] { SharedRecordKind.Medicines })]
    [InlineData("ImmunizationRecord", new[] { SharedRecordKind.Immunisations })]
    [InlineData("DiagnosticReport", new[] { SharedRecordKind.LabResults, SharedRecordKind.ScansAndHeartTests })]
    public void The_abdm_health_information_types_hc360_sends_name_their_kinds(string item, SharedRecordKind[] kinds)
    {
        var read = SharingDataItems.Read([item]);

        read.Kinds.ShouldBe(kinds);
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

    [Theory]
    [InlineData("discharge-summary", "name documents")]
    [InlineData("DischargeSummary", "name documents")]
    [InlineData("OPConsultation", "name visits, clinical-notes and medicines")]
    [InlineData("HealthDocumentRecord", "name documents or clinical-notes")]
    [InlineData("WellnessRecord", "vital signs")]
    [InlineData("Invoice", "not shared")]
    [InlineData("Condition", "name visits")]
    [InlineData("Observation", "name lab-results or vital-signs")]
    [InlineData("DocumentReference", "counselling-notes")]
    public void An_item_shared_only_within_a_wider_kind_is_refused_with_what_to_name_instead(string item, string advice)
    {
        SharingDataItems.Read([item]).Unknown.ShouldBe([item]);
        SharingDataItems.WhyRefused(item).ShouldNotBeNull().ShouldContain(advice);
    }

    [Fact]
    public void An_item_nobody_uses_is_refused_without_advice() => SharingDataItems.WhyRefused("everything").ShouldBeNull();
}
