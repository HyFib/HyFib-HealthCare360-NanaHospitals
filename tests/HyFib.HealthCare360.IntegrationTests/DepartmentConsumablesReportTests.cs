using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Analytics;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Indents;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Items;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stores;
using HyFib.HealthCare360.Platform.Http;
using HyFib.HealthCare360.Platform.Identity;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The consumables by department report over the real API and database: what a central store of the test's own issued to a
/// department directly, to another department's sub-store and to a pharmacy, by item and by department, with and without
/// medicines, and that a role holding only this report's permission opens and downloads it and no other.
/// </summary>
public sealed class DepartmentConsumablesReportTests(HospitalServer server)
{
    private const string Report = "department-consumables";

    /// <summary>What <see cref="SupplyStock.ReceiveAsync"/> pays for a unit.</summary>
    private const decimal Cost = 80m;

    private string Period => $"period=custom&from={server.Today.AddDays(-1):yyyy-MM-dd}&to={server.Today:yyyy-MM-dd}";

    [Fact]
    public async Task What_the_store_issued_is_added_up_by_the_department_it_went_to()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var departments = await admin.GetAsync<List<LookupItem>>("/api/v1/masters/lookups/departments");
        var medicineDepartment = departments.Single(d => d.Code == "GM");
        var surgeryDepartment = departments.Single(d => d.Code == "GS");
        var central = await StoreAsync(admin, "Issue central", StoreType.Central, null);
        var ward = await StoreAsync(admin, "Issue ward", StoreType.Ward, surgeryDepartment.Id);
        var unassigned = await StoreAsync(admin, "Issue corridor", StoreType.Ward, null);
        var pharmacy = await StoreAsync(admin, "Issue pharmacy", StoreType.Pharmacy, null);
        var cleaner = await ConsumableAsync(admin, "Floor cleaner");
        var medicine = await SupplyStock.NewMedicineAsync(admin, "Issuol");
        var vendor = await SupplyStock.VendorAsync(admin, "VEN-SBPD");
        await SupplyStock.ReceiveAsync(server, admin, central, cleaner, vendor, $"CL{SupplyStock.Letters(6)}", 100m);
        await SupplyStock.ReceiveAsync(server, admin, central, medicine, vendor, $"MD{SupplyStock.Letters(6)}", 100m);

        // Two slips to General Medicine itself, one to General Surgery's own sub-store, one to a sub-store without a
        // department, and one to a pharmacy, which is stock moving and no department's use.
        await IssueAsync(admin, central, null, medicineDepartment.Id, (cleaner, 5m), (medicine, 2m));
        await IssueAsync(admin, central, null, medicineDepartment.Id, (cleaner, 1m));
        await IssueAsync(admin, central, ward, null, (cleaner, 3m));
        await IssueAsync(admin, central, unassigned, null, (cleaner, 4m));
        await IssueAsync(admin, central, pharmacy, null, (cleaner, 7m));
        var scope = $"{Period}&storeId={central}";

        // By department and item, medicines left out unless asked for: the two slips are one row.
        var byItem = await RunAsync(admin, scope);
        byItem.Rows.Count.ShouldBe(3);
        byItem.Rows.Select(r => byItem.Text(r, "type")).Distinct().ShouldBe(["Consumable"]);
        Row(byItem, medicineDepartment.Name).ShouldBe((6m, 6m * Cost));
        Row(byItem, surgeryDepartment.Name).ShouldBe((3m, 3m * Cost));
        Row(byItem, "No department set").ShouldBe((4m, 4m * Cost));
        byItem.Total("value").ShouldBe(13m * Cost);
        byItem.Notes.ShouldHaveSingleItem().ShouldContain("Set the department on the store");

        // Medicines alone, and everything.
        var medicines = await RunAsync(admin, $"{scope}&goods=medicines");
        Row(medicines, medicineDepartment.Name).ShouldBe((2m, 2m * Cost));
        medicines.Rows.ShouldHaveSingleItem();
        (await RunAsync(admin, $"{scope}&goods=all")).Total("value").ShouldBe(15m * Cost);

        // One department only.
        (await RunAsync(admin, $"{scope}&departmentId={surgeryDepartment.Id}")).Rows.ShouldHaveSingleItem();

        // One row a department: its items, its slips and its value, with the shares of the whole.
        var byDepartment = await RunAsync(admin, $"{scope}&groupBy=department");
        byDepartment.Rows.Count.ShouldBe(3);
        var general = byDepartment.Rows.Single(r => byDepartment.Text(r, "department") == medicineDepartment.Name);
        (byDepartment.Number(general, "items"), byDepartment.Number(general, "issues"), byDepartment.Number(general, "value")).ShouldBe((1m, 2m, 6m * Cost));
        byDepartment.Total("value").ShouldBe(13m * Cost);
        byDepartment.Total("issues").ShouldBe(4m);

        static (decimal Quantity, decimal Value) Row(Run run, string department)
        {
            var row = run.Rows.Single(r => run.Text(r, "department") == department);
            return (run.Number(row, "quantity"), run.Number(row, "value"));
        }
    }

    [Fact]
    public async Task A_role_with_this_report_alone_opens_and_downloads_it_and_no_other()
    {
        var suffix = SupplyStock.Letters(8).ToLowerInvariant();
        var role = await server.CreateRoleAsync(await server.SignInAsync(HospitalServer.Users.Admin), new SaveRoleRequest(
            "IT housekeeping " + suffix, "Reads the consumables report", [AnalyticsPermissions.ConsumablesRead], Version: null));
        var name = "it-consumables-" + suffix;
        await server.CreateStaffAccountAsync(name, role.Name);
        var reader = await server.SignInAsync(name);

        (await reader.GetAsync<JsonElement>("/api/v1/analytics/reports")).GetProperty("reports").EnumerateArray()
            .Select(r => r.GetProperty("id").GetString()).ShouldBe([Report]);
        foreach (var view in new[] { "item", "department" })
        {
            await RunAsync(reader, $"{Period}&groupBy={view}");
            foreach (var format in ReportDownloads.Formats)
            {
                await ReportDownloads.ShouldDownloadAsync(reader, name, Report, $"{Period}&groupBy={view}", format);
            }
        }

        await ReportDownloads.ShouldBeRefusedAsync(reader, name, "purchase-vs-consumption", Period);
        using var figures = await reader.SendRawAsync(HttpMethod.Get, "/api/v1/analytics/kpis");
        figures.StatusCode.ShouldBe(HttpStatusCode.Forbidden, "the hospital's headline figures are not part of it");

        // The front office, which reads the pharmacy's reports, is not given this one.
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        await ReportDownloads.ShouldBeRefusedAsync(frontOffice, HospitalServer.Users.FrontOffice, Report, Period);
    }

    // ---------------------------------------------------------------------- helpers

    private static async Task<Guid> StoreAsync(ApiClient admin, string name, StoreType type, Guid? departmentId) =>
        (await admin.PostAsync<JsonElement>("/api/v1/inventory/stores",
            new SaveStoreRequest($"T{SupplyStock.Letters(7)}", $"{name} {SupplyStock.Letters(4)}", type, departmentId, null, null, true, null)))
        .GetProperty("id").GetGuid();

    private static async Task<Guid> ConsumableAsync(ApiClient admin, string name) =>
        (await admin.PostAsync<JsonElement>("/api/v1/inventory/items", new SaveItemRequest(
            Code: $"IT-{SupplyStock.Letters(10)}", Name: $"{name} {SupplyStock.Letters(6)}", GenericName: null, BrandName: null, Type: ItemType.Consumable,
            CategoryId: null, Strength: null, DosageForm: null, PackSize: "1 bottle", BaseUnit: "BTL", PurchaseUnit: "BTL", PurchaseUnitFactor: 1,
            HsnCode: "340290", GstRate: 18m, Schedule: DrugSchedule.None, IsControlled: false, IsColdChain: false, VedClass: VedClass.Desirable,
            ReorderLevel: 0, ReorderQuantity: 0, MinimumStock: 0, MaximumStock: 0, Manufacturer: "Test Supplies", Barcode: null, IsActive: true, Version: null)))
        .GetProperty("id").GetGuid();

    /// <summary>An indent asked by the administrator, and approved and issued in full by the other one, on one slip.</summary>
    private async Task IssueAsync(ApiClient admin, Guid from, Guid? toStore, Guid? toDepartment, params (Guid Item, decimal Quantity)[] goods)
    {
        var checker = await server.SignInAsync(HospitalServer.Users.Admin);
        var indent = (await admin.PostAsync<JsonElement>("/api/v1/inventory/indents", new CreateIndentRequest(
            from, toStore, toDepartment, IndentPriority.Routine, "Weekly supplies", [.. goods.Select(g => new IndentLineInput(g.Item, g.Quantity, null))])))
            .GetProperty("id").GetGuid();
        await checker.PostAsync($"/api/v1/inventory/indents/{indent}/approve", new ApproveIndentRequest(null));
        var lines = (await checker.GetAsync<IndentDetail>($"/api/v1/inventory/indents/{indent}")).Lines;
        await checker.PostAsync<JsonElement>($"/api/v1/inventory/indents/{indent}/issue", new IssueIndentRequest(
            [.. lines.Select(l => new IndentIssueLineInput(l.Id, goods.Single(g => g.Item == l.ItemId).Quantity, null))], "Department staff", null));
    }

    private static async Task<Run> RunAsync(ApiClient client, string query) =>
        await client.GetAsync<Run>($"/api/v1/analytics/reports/{Report}/run?{query}&pageSize=500");

    private sealed record Column(string Key, string Label);

    private sealed record Run(List<Column> Columns, List<JsonElement[]> Rows, JsonElement[]? Totals, List<string> Notes)
    {
        private int Index(string key) => Columns.FindIndex(c => c.Key == key) is var i and >= 0 ? i : throw new InvalidOperationException($"No column {key}.");

        public decimal Number(JsonElement[] row, string key) => row[Index(key)].GetDecimal();

        public string? Text(JsonElement[] row, string key) => row[Index(key)].GetString();

        public decimal Total(string key) => Totals.ShouldNotBeNull()[Index(key)].GetDecimal();
    }
}
