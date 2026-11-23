using HyFib.HealthCare360.Modules.Patients.Domain;

namespace HyFib.HealthCare360.Modules.Patients.Tests;

/// <summary>
/// A merge of a duplicate record into the record kept moves the duplicate's visits. When both records have an open
/// out-patient visit on the same hospital day in the same facility and department, as a patient checked in under both
/// UHIDs has, the merge would give one patient two open visits and two tokens there, which the database refuses: the merge
/// waits until one of the two is closed. Visits on another day, in another department or branch, or closed, move.
/// </summary>
public sealed class OpenVisitClashTests
{
    private static readonly DateOnly Today = new(2026, 11, 23);
    private static readonly Guid Theni = Guid.CreateVersion7();
    private static readonly Guid Bodi = Guid.CreateVersion7();
    private static readonly Guid Medicine = Guid.CreateVersion7();
    private static readonly Guid Orthopaedics = Guid.CreateVersion7();

    [Fact]
    public void Both_records_open_in_the_same_department_the_same_day_clash()
    {
        var duplicate = Visit("OP-101", Theni, Medicine, Today);
        var kept = Visit("OP-102", Theni, Medicine, Today);

        OpenVisitClash.Between([duplicate], [kept]).ShouldHaveSingleItem().ShouldBe(new OpenVisitClash(duplicate, kept));
    }

    [Fact]
    public void Open_visits_on_another_day_in_another_department_or_at_another_branch_move_with_the_merge() =>
        OpenVisitClash.Between(
            [Visit("OP-201", Theni, Medicine, Today), Visit("OP-202", Theni, Orthopaedics, Today), Visit("OP-203", Bodi, Medicine, Today)],
            [Visit("OP-204", Theni, Medicine, Today.AddDays(-1)), Visit("OP-205", Bodi, Orthopaedics, Today)])
            .ShouldBeEmpty();

    [Fact]
    public void Two_visits_without_a_department_the_same_day_clash_as_the_database_has_them() =>
        OpenVisitClash.Between([Visit("OP-301", Theni, null, Today)], [Visit("OP-302", Theni, null, Today)]).ShouldHaveSingleItem();

    [Fact]
    public void Each_clash_is_named_for_the_desk_to_close_one_of_its_two_visits()
    {
        var clashes = OpenVisitClash.Between(
            [Visit("OP-401", Theni, Medicine, Today), Visit("OP-402", Theni, Orthopaedics, Today)],
            [Visit("OP-403", Theni, Medicine, Today), Visit("OP-404", Theni, Orthopaedics, Today)]);

        clashes.Select(c => (c.Duplicate.VisitNumber, c.Kept.VisitNumber)).ShouldBe([("OP-401", "OP-403"), ("OP-402", "OP-404")], ignoreOrder: true);
    }

    private static OpenVisit Visit(string number, Guid facility, Guid? department, DateOnly day) => new(Guid.CreateVersion7(), number, facility, department, day);
}
