using System.Globalization;
using HyFib.HealthCare360.Modules.Analytics.Domain;
using HyFib.HealthCare360.Modules.Analytics.Features.Executive;
using HyFib.HealthCare360.Modules.Analytics.Features.Reports;
using HyFib.HealthCare360.Modules.Analytics.Reports;
using HyFib.HealthCare360.Modules.Analytics.Reports.Definitions;

namespace HyFib.HealthCare360.Modules.Analytics.Services;

/// <summary>One part of the monthly report: a catalogue report run for the month.</summary>
public sealed record MonthlyReportSection(string Key, string Title, ReportResultDto Report);

/// <summary>GET /api/v1/executive/monthly: out-patients, in-patients and discharges in one calendar month.</summary>
/// <param name="Month">The first day of the month.</param>
/// <param name="To">The month's last day, or today while it is running.</param>
/// <param name="Running">The month is not over: it is compared with the same days of the month before.</param>
/// <param name="DepartmentName">The department chosen, null for all of them.</param>
public sealed record MonthlyReportDto(
    DateOnly Month,
    DateOnly To,
    bool Running,
    DateOnly PreviousFrom,
    DateOnly PreviousTo,
    string FacilityName,
    string? DepartmentName,
    IReadOnlyList<KpiValue> Figures,
    IReadOnlyList<MonthlyReportSection> Sections,
    DateTimeOffset GeneratedAt,
    string DataSource);

/// <summary>
/// The monthly report of the executive dashboard: OPD, IPD and discharges of one month, for a facility and, when chosen, a
/// department. It is put together from the catalogue's own reports, so each figure is the one that report shows at the
/// hospital for the same dates. It counts; it names no patient and shows no money. Who may see it is the caller's to check
/// (<see cref="ExecutiveAccess"/>).
/// </summary>
internal sealed class MonthlyReportService(ReportRunner runner, ReportPresenter presenter, TimeProvider time)
{
    private const string OpCensus = "op-census";
    private const string OpTrend = "op-visit-trend";
    private const string Admissions = "ip-admissions-discharges";
    private const string Outcomes = "discharge-outcomes";
    private const string Stay = "alos";

    private const string DischargesDefinition = "In-patient stays that ended in the period, however they ended (cancelled admissions excluded).";

    /// <param name="month">Any day of the month; this month when null.</param>
    public async Task<Result<MonthlyReportDto>> GetAsync(ReportActor actor, DateOnly? month, string? facility, string? departmentId, CancellationToken ct)
    {
        var today = AnalyticsClock.Today(time);
        var chosen = month ?? today;
        if (chosen < ReportParameterBinder.EarliestDate)
        {
            return Error.Field("month", "Choose a month from the year 2000 onwards.");
        }

        if (chosen.Year > today.Year || (chosen.Year == today.Year && chosen.Month > today.Month))
        {
            return Error.Field("month", "The month cannot be in the future.");
        }

        var (from, to, previousFrom, previousTo) = ReportPeriods.Month(chosen, today);
        var current = await RunAsync(actor, from, to, facility, departmentId, ct);
        if (current.IsFailure)
        {
            return current.Error!;
        }

        var previous = await RunAsync(actor, previousFrom, previousTo, facility, departmentId, ct);
        if (previous.IsFailure)
        {
            return previous.Error!;
        }

        var (now, before) = (current.Value, previous.Value);
        var filters = await presenter.DescribeAsync(now[OpCensus], ct);
        var sections = new List<MonthlyReportSection>();
        foreach (var (key, title, report) in new[]
                 {
                     ("opd", "Out-patients (OPD)", OpCensus), ("ipd", "In-patients (IPD)", Admissions), ("discharges", "Discharges", Outcomes),
                     ("stay", "Length of stay", Stay),
                 })
        {
            var (result, _) = presenter.Present(now[report], filters: [], page: 1, ReportPresenter.MaxPageSize, sort: null, desc: null, chart: null);
            sections.Add(new MonthlyReportSection(key, title, ExecutiveReports.Shape(result, opens: _ => false)));
        }

        var first = now[OpCensus];
        return new MonthlyReportDto(
            from, to, to < from.AddMonths(1).AddDays(-1), previousFrom, previousTo, first.Facility.Name,
            filters.FirstOrDefault(f => f.Label == "Department")?.Value,
            [
                Figure(KpiDefinitions.OpVisits, now[OpTrend], before[OpTrend], "visits", "visits"),
                Figure(KpiDefinitions.Admissions, now[Admissions], before[Admissions], "admissions", "admissions"),
                Figure("discharges", "Discharges", "count", true, DischargesDefinition, now[Admissions], before[Admissions], "discharges", "discharges"),
                Figure(KpiDefinitions.Alos, now[Stay], before[Stay], "alos", series: null),
            ],
            sections, first.GeneratedAt, first.DataSource);
    }

    /// <summary>The reports the monthly report is made of, run for one range of dates.</summary>
    private async Task<Result<Dictionary<string, ReportExecution>>> RunAsync(
        ReportActor actor, DateOnly from, DateOnly to, string? facility, string? departmentId, CancellationToken ct)
    {
        var runs = new Dictionary<string, ReportExecution>(StringComparer.Ordinal);
        foreach (var report in new[] { OpCensus, OpTrend, Admissions, Outcomes, Stay })
        {
            var parameters = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                [ReportKeys.Period] = ReportPeriods.Custom,
                [ReportKeys.From] = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                [ReportKeys.To] = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                [ReportKeys.Facility] = facility,
                [ReportKeys.Department] = departmentId,

                // Every kind of out-patient visit, as the OP visits headline counts them; the other reports take no visit type.
                [ReportKeys.VisitType] = OutPatientData.AllTypes,
            };
            var run = await runner.RunPartAsync(actor, report, parameters, ct);
            if (run.IsFailure)
            {
                return run.Error!;
            }

            runs[report] = run.Value;
        }

        return runs;
    }

    private static KpiValue Figure(KpiDefinition definition, ReportExecution current, ReportExecution previous, string summary, string? series) =>
        Figure(definition.Key, definition.Label, definition.Unit, definition.HigherIsBetter, definition.Formula, current, previous, summary, series);

    /// <summary>
    /// A headline figure read from a report's own (<paramref name="summary"/>), with its days when the report has a row a day
    /// (<paramref name="series"/>). It leads to no report: someone given the monthly report alone opens none.
    /// </summary>
    private static KpiValue Figure(
        string key, string label, string unit, bool higherIsBetter, string definition, ReportExecution current, ReportExecution previous, string summary,
        string? series)
    {
        var (value, before) = (Summary(current, summary), Summary(previous, summary));
        return new KpiValue(
            key, label, unit, value, before, KpiMath.ChangePercent(value, before), higherIsBetter, ReportId: null, definition,
            series is null ? null : Days(current, series));
    }

    private static decimal? Summary(ReportExecution execution, string key) =>
        ReportShaping.ToDecimal(execution.Data.Summary.First(f => f.Key == key).Value);

    private static IReadOnlyList<KpiPoint> Days(ReportExecution execution, string key)
    {
        var index = execution.Columns.Select((column, i) => (column.Key, Index: i)).First(c => c.Key == key).Index;
        return execution.Data.Rows.Select(row => new KpiPoint((DateOnly)row[0]!, ReportShaping.ToDecimal(row[index]) ?? 0m)).ToList();
    }
}
