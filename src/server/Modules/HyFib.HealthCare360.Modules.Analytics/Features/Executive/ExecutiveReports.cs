using HyFib.HealthCare360.Modules.Analytics.Features.Reports;
using HyFib.HealthCare360.Modules.Analytics.Reports;
using HyFib.HealthCare360.Modules.Analytics.Reports.Definitions;

namespace HyFib.HealthCare360.Modules.Analytics.Features.Executive;

/// <summary>
/// What someone signed in to the executive dashboard is shown there. Both are read by name, so that a role that may do
/// everything at the hospital does not widen what was given for outside it: someone given the monthly report alone sees that
/// alone, though they run the hospital's administration.
/// </summary>
/// <param name="Reports">The headline figures, and the reports they may open at the hospital and that name no patient.</param>
/// <param name="Monthly">The monthly report: given by its own permission, or as one of the reports to a reader of MIS.</param>
public sealed record ExecutiveAccess(bool Reports, bool Monthly)
{
    public static ExecutiveAccess Of(ReportActor actor)
    {
        var reports = actor.Permissions.Contains(AnalyticsPermissions.ExecutiveReports);
        return new(reports, actor.Permissions.Contains(AnalyticsPermissions.ExecutiveMonthly) || (reports && actor.HasAny(Audience.Operations)));
    }
}

/// <summary>
/// The catalogue as it leaves the hospital. The executive dashboard shows no patient: the reports that list patients stay
/// behind, whatever the person may read, and so does everything staff typed in their own words, which may name one.
/// </summary>
internal static class ExecutiveReports
{
    /// <summary>Reports whose rows are what staff typed: without those words there is nothing left to read.</summary>
    private static readonly HashSet<string> MadeOfNotes = new(["claims-deductions"], StringComparer.OrdinalIgnoreCase);

    public static bool IsShown(ReportDescriptor report) => !report.ContainsPatientIdentifiers && !MadeOfNotes.Contains(report.Id);

    /// <summary>Whether the person may open the report there: one they may open at the hospital, that is shown outside it.</summary>
    public static bool CanOpen(ReportDescriptor report, ReportActor actor) => IsShown(report) && ReportCatalog.CanRead(report, actor);

    public static IEnumerable<ReportDescriptor> VisibleTo(ReportCatalog catalog, ReportActor actor) =>
        catalog.All.Select(r => r.Descriptor).Where(r => CanOpen(r, actor));

    /// <summary>A catalogue entry without the columns that stay at the hospital.</summary>
    public static ReportCatalogueItem Item(ReportDescriptor report) =>
        ReportEndpoints.ToItem(report) with { Columns = report.Columns.Where(c => !c.IsNote).ToList(), CanSchedule = false };

    /// <summary>
    /// A page of a report without the columns that stay at the hospital, and without the way to a report the person cannot
    /// open there (<paramref name="opens"/>): the discharge outcomes lead to a list of patients.
    /// </summary>
    public static ReportResultDto Shape(ReportResultDto result, Func<string, bool> opens)
    {
        var kept = Enumerable.Range(0, result.Columns.Count).Where(i => !result.Columns[i].IsNote).ToArray();
        object?[] Keep(object?[] row) => Array.ConvertAll(kept, i => row[i]);
        var drill = result.DrillDown is { } to && opens(to.ReportId) ? to : null;
        return result with
        {
            Columns = Array.ConvertAll(kept, i => result.Columns[i]),
            Rows = result.Rows.Select(Keep).ToList(),
            Totals = result.Totals is { } totals ? Keep(totals) : null,
            DrillDown = drill,
            RowKeys = drill is null ? null : result.RowKeys,
            PdfNotice = null,
        };
    }
}
