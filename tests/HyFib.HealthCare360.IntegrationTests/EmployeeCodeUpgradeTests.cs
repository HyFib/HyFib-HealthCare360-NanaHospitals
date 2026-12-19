using System.Text.Json;
using HyFib.HealthCare360.Modules.HR;
using HyFib.HealthCare360.Modules.HR.Seed;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Employee codes are NH00 and three digits (Nana Hospitals, 18 December 2026). A hospital whose employee series was
/// made with the old default, {FAC}EMP{SEQ:5}, is brought to the new one when the server starts: the counter goes on, so
/// the next code follows the last one issued, and the change is audited as an administrator's change of format is. A
/// format an administrator set is left alone. Each series here belongs to a facility of the test's own, so no other
/// test's codes move.
/// </summary>
public sealed class EmployeeCodeUpgradeTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_series_on_the_old_default_moves_to_NH00_and_three_digits_and_keeps_counting()
    {
        var facility = Guid.NewGuid();
        await AddSeriesAsync(facility, HrSeeder.EarlierEmployeeFormat, 45);
        try
        {
            await UpgradeAsync();

            var row = await SeriesAsync(facility);
            row.Format.ShouldBe(HRNumberSeries.Employee.DefaultFormat);
            row.CurrentValue.ShouldBe(45, "the counter goes on: the next code is NH00046, after NHEMP00045");
            NumberFormat.Render(row.Format, NumberFormat.NextNumber(row.CurrentValue, HRNumberSeries.Employee.FirstNumber), "NH", DateTimeOffset.UtcNow)
                .ShouldBe("NH00046");

            var change = (await ChangesAsync()).Where(c => c.FacilityId == facility).ShouldHaveSingleItem();
            change.From.ShouldBe(HrSeeder.EarlierEmployeeFormat, "the series' history keeps the old format, so no later format makes those codes again");
            change.To.ShouldBe(HRNumberSeries.Employee.DefaultFormat);

            // Started again, the server leaves it as it is.
            await UpgradeAsync();
            (await ChangesAsync()).Count(c => c.FacilityId == facility).ShouldBe(1);
        }
        finally
        {
            await RemoveSeriesAsync(facility);
        }
    }

    [Fact]
    public async Task A_format_an_administrator_set_is_left_alone()
    {
        var facility = Guid.NewGuid();
        await AddSeriesAsync(facility, "{FAC}STAFF{SEQ:4}", 12);
        try
        {
            await UpgradeAsync();

            var row = await SeriesAsync(facility);
            row.Format.ShouldBe("{FAC}STAFF{SEQ:4}");
            row.CurrentValue.ShouldBe(12);
            (await ChangesAsync()).ShouldNotContain(c => c.FacilityId == facility);
        }
        finally
        {
            await RemoveSeriesAsync(facility);
        }
    }

    private async Task UpgradeAsync()
    {
        await using var scope = server.Services.CreateAsyncScope();
        await HrSeeder.UpgradeEmployeeCodesAsync(
            scope.ServiceProvider.GetRequiredService<HospitalDbContext>(),
            scope.ServiceProvider.GetRequiredService<IAuditLogger>(),
            DateTimeOffset.UtcNow,
            Ct);
    }

    private async Task AddSeriesAsync(Guid facility, string format, long value)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        db.Add(new NumberSeries
        {
            Key = HRNumberSeries.Employee.Key,
            FacilityId = facility,
            Format = format,
            CurrentValue = value,
            ResetPolicy = NumberResetPolicy.Never,
        });
        await db.SaveChangesAsync(Ct);
    }

    private async Task<NumberSeries> SeriesAsync(Guid facility)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<NumberSeries>().IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(s => s.Key == HRNumberSeries.Employee.Key && s.FacilityId == facility, Ct);
    }

    private async Task RemoveSeriesAsync(Guid facility)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<NumberSeries>().IgnoreQueryFilters()
            .Where(s => s.Key == HRNumberSeries.Employee.Key && s.FacilityId == facility)
            .ExecuteDeleteAsync(Ct);
    }

    private async Task<List<(Guid? FacilityId, string? From, string? To)>> ChangesAsync()
    {
        await using var scope = server.Services.CreateAsyncScope();
        var details = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(e => e.Category == AuditCategories.Admin && e.Action == "numbering.changed" && e.EntityId == HRNumberSeries.Employee.Key && e.Details != null)
            .Select(e => e.Details!)
            .ToListAsync(Ct);
        return [.. details.Select(text =>
        {
            using var json = JsonDocument.Parse(text);
            var root = json.RootElement;
            Guid? facility = root.TryGetProperty("facilityId", out var id) && id.ValueKind == JsonValueKind.String ? id.GetGuid() : null;
            return (facility, root.GetProperty("from").GetProperty("format").GetString(), root.GetProperty("to").GetProperty("format").GetString());
        })];
    }
}
