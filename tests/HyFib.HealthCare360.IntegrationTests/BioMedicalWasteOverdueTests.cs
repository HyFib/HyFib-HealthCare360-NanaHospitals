using System.Net;
using HyFib.HealthCare360.Modules.SupportServices;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Waste;
using HyFib.HealthCare360.Modules.SupportServices.Features.Waste;
using HyFib.HealthCare360.Modules.SupportServices.Services;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Bio-medical waste over the real API: a yellow bag names its Schedule I sub-category and the register totals by it; waste kept
/// beyond 48 hours raises one alert to the BMW nodal officer, shown as overdue, and handing it to the treatment facility closes it.
/// </summary>
public sealed class BioMedicalWasteOverdueTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_yellow_bag_names_its_sub_category_and_the_register_totals_by_it()
    {
        var nurse = await server.SignInAsync(Users.Nurse);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var path = "/api/v1/bmw/bags";

        using (var unnamed = await nurse.SendRawAsync(HttpMethod.Post, path, new RecordWasteBagRequest(WasteCategory.Yellow, null, "Ward 3", 1m, null)))
        {
            unnamed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await unnamed.Content.ReadAsStringAsync(Ct)).ShouldContain("yellowSubCategory");
        }

        using (var onRed = await nurse.SendRawAsync(HttpMethod.Post, path,
                   new RecordWasteBagRequest(WasteCategory.Red, null, "Ward 3", 1m, null, WasteYellowSubCategory.SoiledWaste)))
        {
            onRed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        var before = await admin.GetAsync<WasteMonth>(MonthPath(DateTimeOffset.UtcNow));
        var soiledBefore = before.YellowBySubCategory.Single(s => s.SubCategory == WasteYellowSubCategory.SoiledWaste);
        var microBefore = before.YellowBySubCategory.Single(s => s.SubCategory == WasteYellowSubCategory.MicrobiologyWaste);
        var soiled = await nurse.PostAsync<WasteBagDto>(path, new RecordWasteBagRequest(WasteCategory.Yellow, null, "Ward 3", 1.5m, null, WasteYellowSubCategory.SoiledWaste));
        await nurse.PostAsync<WasteBagDto>(path, new RecordWasteBagRequest(WasteCategory.Yellow, null, "Laboratory", 0.5m, null, WasteYellowSubCategory.MicrobiologyWaste));
        soiled.YellowSubCategory.ShouldBe(WasteYellowSubCategory.SoiledWaste);
        (await nurse.PostAsync<WasteBagDto>(path, new RecordWasteBagRequest(WasteCategory.Red, null, "Ward 3", 0.7m, null))).YellowSubCategory.ShouldBeNull();

        var month = await admin.GetAsync<WasteMonth>(MonthPath(soiled.CollectedAt));
        month.YellowBySubCategory.Single(s => s.SubCategory == WasteYellowSubCategory.SoiledWaste).ShouldSatisfyAllConditions(
            s => s.Bags.ShouldBe(soiledBefore.Bags + 1), s => s.Kg.ShouldBe(soiledBefore.Kg + 1.5m));
        month.YellowBySubCategory.Single(s => s.SubCategory == WasteYellowSubCategory.MicrobiologyWaste).Bags.ShouldBe(microBefore.Bags + 1);
        month.YellowBySubCategory.Select(s => s.SubCategory).Where(s => s is not null).Distinct().Count().ShouldBe(8);

        // Form IV counts the year's yellow waste by sub-category too.
        var form = await admin.GetAsync<FormIv>($"/api/v1/bmw/annual/form-iv?year={DateTimeOffset.UtcNow.AddHours(5.5).Year}");
        form.YellowGenerated.Single(s => s.SubCategory == WasteYellowSubCategory.SoiledWaste).Bags.ShouldBeGreaterThanOrEqualTo(1);
        form.Lines.ShouldContain(l => l.Number == "3 (Yellow (c))");
    }

    [Fact]
    public async Task Waste_kept_beyond_48_hours_alerts_the_nodal_officer_once_and_the_handover_closes_the_alert()
    {
        var nurse = await server.SignInAsync(Users.Nurse);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var now = DateTimeOffset.UtcNow;
        var late = await nurse.PostAsync<WasteBagDto>("/api/v1/bmw/bags",
            new RecordWasteBagRequest(WasteCategory.Yellow, null, "Ward 6 dressing room", 2m, now.AddHours(-50), WasteYellowSubCategory.SoiledWaste));
        var inTime = await nurse.PostAsync<WasteBagDto>("/api/v1/bmw/bags",
            new RecordWasteBagRequest(WasteCategory.White, null, "Ward 6 dressing room", 0.4m, now.AddHours(-20)));
        (late.Overdue, late.OverdueAlertedAt, inTime.Overdue).ShouldBe((true, null, false));

        // The job (its pass, as the schedule runs it) tells the nodal officer, once per bag.
        var since = DateTimeOffset.UtcNow;
        var job = server.Services.GetServices<IHostedService>().OfType<BmwOverdueJob>().Single();
        (await job.RunOnceAsync(Ct)).ShouldBeGreaterThanOrEqualTo(1);
        (await job.RunOnceAsync(Ct)).ShouldBe(0);

        // The register shows the bag overdue with its open alert; the bag in time is neither.
        var pending = await nurse.GetAsync<PendingWaste>("/api/v1/bmw/bags/pending");
        pending.Bags.Single(b => b.Id == late.Id).ShouldSatisfyAllConditions(
            b => b.Overdue.ShouldBeTrue(), b => b.OverdueAlertedAt.ShouldNotBeNull(), b => b.OverdueAlertOpen.ShouldBeTrue(),
            b => b.HandoverDueAt.ShouldBe(late.CollectedAt.AddHours(48), TimeSpan.FromMilliseconds(1), "PostgreSQL keeps microseconds"));
        pending.Bags.Single(b => b.Id == inTime.Id).ShouldSatisfyAllConditions(b => b.OverdueAlertedAt.ShouldBeNull(), b => b.OverdueAlertOpen.ShouldBeFalse());
        (await admin.GetAsync<WasteMonth>(MonthPath(late.CollectedAt))).OverdueBags.ShouldBeGreaterThanOrEqualTo(1);

        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var queued = (await db.Set<OutboxMessage>().AsNoTracking().Where(m => m.Type == SupportAlertOutboxHandler.MessageType).ToListAsync(Ct))
                .Select(m => m.Read<SupportAlert>()).Where(a => a.Link == "/bmw" && a.Title.Contains("48 hours", StringComparison.Ordinal)).ToList();
            queued.ShouldNotBeEmpty();
            queued.ShouldAllBe(a => a.Permission == SupportServicesPermissions.WasteManage && a.Severity == "warning");
            // Details is jsonb: read, not matched as text in the query.
            var overdue = (await db.Set<AuditEvent>().AsNoTracking().Where(e => e.Action == "bmw.overdue").Select(e => e.Details).ToListAsync(Ct))
                .Count(d => d is not null && d.Contains(late.Barcode, StringComparison.Ordinal));
            overdue.ShouldBe(1);
        }

        var alerts = await AlertsAsync(n => n.CreatedAt >= since && n.Link == "/bmw" && n.Category == "bmw");
        alerts.ShouldNotBeEmpty();
        alerts.ShouldAllBe(a => a.Severity == "warning" && a.Title.Contains("48 hours", StringComparison.Ordinal));

        // The handover closes the alert, on record.
        var handover = await admin.PostAsync<WasteHandoverDto>("/api/v1/bmw/handovers",
            new HandOverWasteRequest([new HandoverBag(late.Barcode, 2m)], "Ramky CBWTF, Kumbakonam", "TN 49 AX 2071", "S. Raman", "RC-90211"));
        var handed = handover.Bags.Single();
        (handed.Overdue, handed.OverdueAlertOpen, handed.OverdueAlertedAt).ShouldBe((false, false, handed.OverdueAlertedAt));
        handed.OverdueAlertedAt.ShouldNotBeNull();
        handover.LateBags.ShouldBe(1);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var id = handover.Id.ToString();
            (await db.Set<AuditEvent>().AsNoTracking().CountAsync(e => e.Action == "bmw.overdue_closed" && e.EntityId == id, Ct)).ShouldBe(1);
        }
    }

    private static string MonthPath(DateTimeOffset at)
    {
        var day = at.ToOffset(TimeSpan.FromHours(5.5));
        return $"/api/v1/bmw/register?year={day.Year}&month={day.Month}";
    }

    private async Task<List<UserNotification>> AlertsAsync(System.Linq.Expressions.Expression<Func<UserNotification, bool>> which)
    {
        for (var waited = TimeSpan.Zero; ; waited += TimeSpan.FromSeconds(1))
        {
            await using (var scope = server.Services.CreateAsyncScope())
            {
                var alerts = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<UserNotification>().AsNoTracking().Where(which).ToListAsync(Ct);
                if (alerts.Count > 0 || waited >= TimeSpan.FromMinutes(1))
                {
                    return alerts;
                }
            }

            await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        }
    }
}
