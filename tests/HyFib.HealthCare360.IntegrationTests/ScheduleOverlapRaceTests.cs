using System.Net;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Features.Schedules;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static HyFib.HealthCare360.IntegrationTests.FrontOfficeTestKit;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A doctor never has two sessions that overlap (PMS-01), even when two desks add them at the same moment (FO-9): the
/// overlap is checked under the doctor's lock, as the session is saved, so the second sees the first. Before, it was checked
/// before the lock, and sessions sent together all passed it.
/// </summary>
public sealed class ScheduleOverlapRaceTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Overlapping_sessions_added_together_for_one_doctor_are_saved_once()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var doctor = await DoctorIdAsync(server);
        var department = await DepartmentOfAsync(doctor);
        var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromMinutes(330)).DateTime);

        // On a day and at an hour the doctor has no session, long after any other test looks: it changes no slot they read.
        var from = today.AddDays(500);
        var requests = Enumerable.Range(0, 8).Select(i => new CreateSchedulesRequest(
            doctor, department, [Weekday.Sunday], new TimeOnly(21, 0).AddMinutes(5 * (i % 2)), new TimeOnly(22, 0), 15, 1, ConsultationMode.InPerson,
            null, from, from.AddDays(20), null)).ToList();

        var responses = await Task.WhenAll(requests.Select(r => admin.SendRawAsync(HttpMethod.Post, "/api/v1/scheduling/schedules", r)));
        try
        {
            responses.Count(r => r.IsSuccessStatusCode).ShouldBe(1, "only one of the overlapping sessions is saved");
            responses.Where(r => !r.IsSuccessStatusCode).ShouldAllBe(r => r.StatusCode == HttpStatusCode.Conflict);
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }

        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var saved = await db.Set<DoctorSchedule>().IgnoreQueryFilters()
            .Where(s => s.PractitionerId == doctor && s.Weekday == Weekday.Sunday && s.EffectiveFrom == from && !s.IsDeleted)
            .ToListAsync(Ct);
        saved.ShouldHaveSingleItem();

        // Left as it was found.
        (await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/schedules/{saved[0].Id}")).Dispose();
    }

    private async Task<Guid> DepartmentOfAsync(Guid practitionerId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Practitioner>().IgnoreQueryFilters()
            .Where(p => p.Id == practitionerId).Select(p => p.DepartmentId!.Value).SingleAsync(Ct);
    }
}
