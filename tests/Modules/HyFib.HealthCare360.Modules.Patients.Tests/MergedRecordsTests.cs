using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using Reached = HyFib.HealthCare360.Modules.Patients.Services.PortalPatientScope.Reached;

namespace HyFib.HealthCare360.Modules.Patients.Tests;

/// <summary>
/// The records whose work a patient's record shows (<see cref="MergedRecords"/>): its own and those of every duplicate merged
/// into it, back along the merge links, each once and never round a loop; and, in the portal, a duplicate in a protected
/// category only where the account would be shown such a record in the patient's place (<see cref="PortalPatientScope"/>).
/// </summary>
public sealed class MergedRecordsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_record_nothing_was_merged_into_shows_its_own_records_only()
    {
        var patient = Guid.CreateVersion7();

        (await WalkAsync(patient, [])).ShouldBe([patient]);
    }

    [Fact]
    public async Task The_record_kept_shows_each_duplicate_merged_into_it_and_those_merged_into_them()
    {
        var kept = Guid.CreateVersion7();
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        var earlier = Guid.CreateVersion7();

        // Two duplicates were merged into the record kept; another had been merged into the first of them before that.
        var merges = new[] { (first, kept), (second, kept), (earlier, first) };

        (await WalkAsync(kept, merges)).ShouldBe([kept, first, second, earlier], "the record itself first, each record once");
        (await WalkAsync(first, merges)).ShouldBe([first, earlier], "the links are followed back, never forward to the record kept");
        (await WalkAsync(earlier, merges)).ShouldBe([earlier]);
    }

    [Fact]
    public async Task A_loop_in_the_merge_links_is_not_followed_round_again()
    {
        var one = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var asked = 0;

        var found = await MergedRecords.WalkAsync(one, (heads, _) =>
        {
            asked++;
            return Task.FromResult(new[] { (other, one), (one, other) }.Where(m => heads.Contains(m.Item2)).Select(m => m.Item1).ToList());
        }, Ct);

        found.ShouldBe([one, other]);
        asked.ShouldBeLessThanOrEqualTo(MergedRecords.MaxMerges);
    }

    [Fact]
    public async Task At_most_ten_merges_back_are_followed()
    {
        // Twelve records, each merged into the one before it.
        var chain = Enumerable.Range(0, 12).Select(_ => Guid.CreateVersion7()).ToList();
        var merges = chain.Skip(1).Select((id, i) => (id, chain[i])).ToArray();

        var found = await WalkAsync(chain[0], merges);

        found.ShouldBe(chain.Take(MergedRecords.MaxMerges + 1), "the record and the ten merged back from it");
    }

    [Fact]
    public void The_portal_shows_a_duplicates_records_with_the_patient_it_was_merged_into()
    {
        var patient = Own(verified: true);
        var duplicate = Guid.CreateVersion7();

        PortalPatientScope.ShownWith([patient], patient.Id, [(duplicate, SensitiveCategory.None)]).ShouldBe([duplicate]);
    }

    [Fact]
    public void A_duplicate_in_a_protected_category_is_shown_only_on_the_patients_own_number_while_no_one_else_has_it()
    {
        var duplicate = (Id: Guid.CreateVersion7(), Categories: SensitiveCategory.Hiv);
        var ordinary = (Id: Guid.CreateVersion7(), Categories: SensitiveCategory.None);

        // On the patient's own number, which no other patient has: both, as the patient would be shown with the category.
        var alone = Own(verified: true);
        PortalPatientScope.ShownWith([alone], alone.Id, [duplicate, ordinary]).ShouldBe([duplicate.Id, ordinary.Id]);

        // A number the family shares, or a family member's account through a link: the record kept may be shown, as it is in
        // no protected category, but the duplicate's HIV test is given in person.
        var shared = Own(verified: true);
        PortalPatientScope.ShownWith([shared, Own(verified: true)], shared.Id, [duplicate, ordinary]).ShouldBe([ordinary.Id]);
        var relative = new Reached(Guid.CreateVersion7(), OwnNumber: false, Linked: true, Verified: false, SensitiveCategory.None);
        PortalPatientScope.ShownWith([relative], relative.Id, [duplicate, ordinary]).ShouldBe([ordinary.Id]);
    }

    [Fact]
    public void Nothing_merged_into_a_patient_the_account_does_not_see_is_shown()
    {
        var waiting = Own(verified: false);

        PortalPatientScope.ShownWith([waiting], waiting.Id, [(Guid.CreateVersion7(), SensitiveCategory.None)]).ShouldBeEmpty();
        PortalPatientScope.ShownWith([Own(verified: true)], Guid.CreateVersion7(), [(Guid.CreateVersion7(), SensitiveCategory.None)]).ShouldBeEmpty();
    }

    /// <summary>The walk over these merges, (duplicate, merged into).</summary>
    private static Task<IReadOnlyList<Guid>> WalkAsync(Guid patient, (Guid Duplicate, Guid Into)[] merges) =>
        MergedRecords.WalkAsync(patient, (heads, _) => Task.FromResult(merges.Where(m => heads.Contains(m.Into)).Select(m => m.Duplicate).ToList()), Ct);

    private static Reached Own(bool verified, SensitiveCategory categories = SensitiveCategory.None) =>
        new(Guid.CreateVersion7(), OwnNumber: true, Linked: false, verified, categories);
}
