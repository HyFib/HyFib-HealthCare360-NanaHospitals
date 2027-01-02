using HyFib.HealthCare360.Modules.Analytics.Features.Executive;
using HyFib.HealthCare360.Modules.Analytics.Features.Reports;
using HyFib.HealthCare360.Modules.Analytics.Reports;

namespace HyFib.HealthCare360.Modules.Analytics.Tests.Reports;

/// <summary>What leaves the hospital on the executive dashboard: to whom, and never a patient.</summary>
public sealed class ExecutiveReportsTests
{
    private static readonly ReportCatalog Catalog = new();

    private static readonly string[] Words = ["reason", "remark", "comment"];

    private static ReportActor Actor(params string[] permissions) => new(Guid.NewGuid(), "u", "User", Guid.NewGuid(), permissions.ToHashSet());

    [Fact]
    public void What_is_shown_is_what_was_given_by_name()
    {
        ExecutiveAccess.Of(Actor(AnalyticsPermissions.ExecutiveMonthly)).ShouldBe(new(Reports: false, Monthly: true));
        ExecutiveAccess.Of(Actor(AnalyticsPermissions.ExecutiveReports, AnalyticsPermissions.MisRead)).ShouldBe(new(Reports: true, Monthly: true));

        // Accounts alone: money, and no counts of patients' visits and stays, as at the hospital.
        ExecutiveAccess.Of(Actor(AnalyticsPermissions.ExecutiveReports, AnalyticsPermissions.FinanceRead)).ShouldBe(new(Reports: true, Monthly: false));

        // Nothing held at the hospital widens it: not every report there, and not a Super Admin's right to everything.
        ExecutiveAccess.Of(Actor([.. AnalyticsPermissions.AnyRead])).ShouldBe(new(Reports: false, Monthly: false));
        ExecutiveAccess.Of(Actor("*")).ShouldBe(new(Reports: false, Monthly: false));
        ExecutiveAccess.Of(Actor("*", AnalyticsPermissions.ExecutiveMonthly)).ShouldBe(new(Reports: false, Monthly: true));
    }

    [Fact]
    public void Neither_is_given_to_a_role_by_default()
    {
        var definitions = AnalyticsPermissions.All.ToDictionary(p => p.Name);
        AnalyticsPermissions.ExecutiveRead.ShouldAllBe(name => definitions[name].DefaultRoles == null || definitions[name].DefaultRoles!.Length == 0);
    }

    [Fact]
    public void The_reports_that_list_patients_or_what_staff_typed_stay_at_the_hospital()
    {
        var everything = Actor("*");

        var kept = Catalog.All.Select(r => r.Descriptor).Except(ExecutiveReports.VisibleTo(Catalog, everything)).Select(r => r.Id);

        kept.ShouldBe(["adverse-discharges", "critical-values", "ot-register", "pharmacy-sales-report", "schedule-h-register", "sales-patient-wise", "claims-deductions"], ignoreOrder: true);
        ExecutiveReports.VisibleTo(Catalog, everything).Select(ExecutiveReports.Item).ShouldAllBe(r => r.Columns.All(c => !c.IsNote && !c.IsPatientIdentifier));
    }

    [Fact]
    public void A_column_of_reasons_or_remarks_is_marked_as_typed()
    {
        // The reasons for a stock adjustment are chosen from a list.
        var typed = Catalog.All.Select(r => r.Descriptor).Where(r => !r.ContainsPatientIdentifiers)
            .SelectMany(r => r.Columns, (r, c) => (Report: r.Id, Column: c))
            .Where(x => Words.Any(word => x.Column.Label.Contains(word, StringComparison.OrdinalIgnoreCase)))
            .Where(x => (x.Report, x.Column.Key) != ("stock-update-history", "reason"))
            .ToList();

        typed.ShouldNotBeEmpty();
        typed.Where(x => !x.Column.IsNote).Select(x => $"{x.Report}: {x.Column.Label}").ShouldBeEmpty("typed words may name a patient: make the column with C.Note");
    }

    [Fact]
    public void A_page_leaves_out_what_was_typed_and_the_way_to_a_list_of_patients()
    {
        var page = Page(new ReportDrillDown("adverse-discharges", ReportKeys.Department, "See patients"));

        var outside = ExecutiveReports.Shape(page, opens: _ => false);

        outside.Columns.Select(c => c.Key).ShouldBe(["store", "amount"]);
        outside.Rows.ShouldHaveSingleItem().ShouldBe(["Main store", 12m]);
        outside.Totals.ShouldBe(["Total", 12m]);
        (outside.DrillDown, outside.RowKeys, outside.PdfNotice).ShouldBe((null, null, null));
        ExecutiveReports.Shape(page, opens: id => id == "adverse-discharges").RowKeys.ShouldBe(["s1"]);
    }

    private static ReportResultDto Page(ReportDrillDown drill) => new(
        "r", "R", ReportCategory.Stock, null, null, "Main", [], new Dictionary<string, string>(),
        [new("store", "Store", ReportValueType.Text), new("remarks", "Remarks", ReportValueType.Text, IsNote: true), new("amount", "Amount", ReportValueType.Money)],
        [["Main store", "for a patient by name", 12m]], ["s1"], ["Total", null, 12m], [], null, drill, [], 1, 50, 1, false, null, false,
        DateTimeOffset.UnixEpoch, "Live", false, "only part of it");
}
