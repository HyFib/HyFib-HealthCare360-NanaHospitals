using HyFib.HealthCare360.Modules.Diagnostics.Services;

namespace HyFib.HealthCare360.Modules.Diagnostics.Tests;

/// <summary>
/// The work lists' access entries (review of the masked work lists, item 3): the screens fetch their lists again every
/// minute and on every live event, so one user's same view of a list is recorded once in a while
/// (<see cref="WorkListPrivacy.RepeatWindow"/>). A view is the same when the user, the list, the search, the filters, the
/// page and the patients shown are; any of them changed is another view, recorded again.
/// </summary>
public sealed class WorkListAuditTests
{
    private static readonly Guid User = Guid.CreateVersion7();
    private static readonly Guid Ravi = Guid.CreateVersion7();
    private static readonly Guid Meera = Guid.CreateVersion7();

    private static string Key(
        Guid? user = null, string action = "lab.worklist.searched", string? term = "1000012342", object? filters = null, int? page = 1, Guid[]? patients = null) =>
        WorkListPrivacy.RepeatKey(user ?? User, action, term, filters ?? new { section = (string?)null, status = (string?)null }, page, patients ?? [Ravi, Meera]);

    [Fact]
    public void The_same_view_has_the_same_key_whatever_order_the_patients_came_in()
    {
        Key().ShouldBe(Key());
        Key(patients: [Meera, Ravi]).ShouldBe(Key(patients: [Ravi, Meera]));
        Key(patients: [Ravi, Meera, Ravi]).ShouldBe(Key(patients: [Ravi, Meera]));
    }

    [Fact]
    public void Another_user_list_search_filter_page_or_patient_is_another_view()
    {
        string[] keys =
        [
            Key(),
            Key(user: Guid.CreateVersion7()),
            Key(action: "lab.orders.searched"),
            Key(term: "1000012359"),
            Key(term: null),
            Key(filters: new { section = "Biochemistry", status = (string?)null }),
            Key(page: 2),
            Key(patients: [Ravi]),
        ];

        keys.Distinct(StringComparer.Ordinal).Count().ShouldBe(keys.Length);
    }

    [Fact]
    public void The_key_keeps_nothing_of_the_search_or_the_patients_and_fits_the_store()
    {
        var key = Key(term: "Ravi Kumar Sharma");

        key.ShouldStartWith("worklist-audit:");
        key.ShouldNotContain("Ravi");
        key.ShouldNotContain(Ravi.ToString());
        key.Length.ShouldBeLessThanOrEqualTo(200, "the cluster store's longest key");
        WorkListPrivacy.RepeatWindow.ShouldBe(TimeSpan.FromMinutes(15));
    }
}
