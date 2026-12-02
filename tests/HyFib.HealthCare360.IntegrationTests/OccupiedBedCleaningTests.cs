using System.Net;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Inpatient.Features.Beds;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// "Send for cleaning" is refused for a bed a patient is in, and for a bed changed since the bed board showed it (IP-2,
/// review of 2 December 2026): sent for cleaning while occupied, the stay could never be discharged, transferred or
/// cancelled. A bed left in that state by the old server is still released by its stay.
/// </summary>
public sealed class OccupiedBedCleaningTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_occupied_bed_is_not_sent_for_cleaning_and_a_stale_board_is_refused()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (_, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);

        // The patient's bed, as the board shows it with its version: not sent for cleaning while they are in it.
        var occupied = await BoardBedAsync(nurse, stay.BedId);
        occupied.Status.ShouldBe(BedStatus.Occupied);
        (await RefusalAsync(nurse, stay.BedId, new SendForCleaningRequest("Spill on the mattress", occupied.Version)))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "bed.occupied"));
        (await BoardBedAsync(nurse, stay.BedId)).Status.ShouldBe(BedStatus.Occupied);

        // A request that does not say which version of the bed it was made to is refused before anything is changed.
        (await RefusalAsync(nurse, stay.BedId, new BedNoteRequest("Spill on the mattress"))).ShouldBe((HttpStatusCode.BadRequest, "validation"));

        // The stay moves on as usual: the transfer releases the bed to cleaning.
        var vacant = await TestBeds.AddAsync(server, "GWM");
        await nurse.PostAsync($"{DischargeStays.Admissions}/{stay.Id}/transfer",
            new TransferPatientRequest(vacant.BedId, "Nearer the nurses' station", null, null, null));
        (await BoardBedAsync(nurse, stay.BedId)).Status.ShouldBe(BedStatus.Cleaning);

        // A vacant bed shown before someone blocked it is not sent for cleaning on the old board's word.
        var spare = await TestBeds.AddAsync(server, "GWM");
        var shown = await BoardBedAsync(nurse, spare.BedId);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        await admin.PostAsync<BedDto>($"/api/v1/beds/{spare.BedId}/block", new BedReasonRequest("Broken side rail"));
        (await RefusalAsync(nurse, spare.BedId, new SendForCleaningRequest("Spill", shown.Version))).ShouldBe((HttpStatusCode.Conflict, "bed.changed"));

        // As it stands now, it is.
        var blocked = await BoardBedAsync(nurse, spare.BedId);
        (await nurse.PostAsync<BedDto>($"/api/v1/beds/{spare.BedId}/cleaning", new SendForCleaningRequest("Clean before use", blocked.Version)))
            .Status.ShouldBe(BedStatus.Cleaning);
    }

    [Fact]
    public async Task A_bed_sent_for_cleaning_with_its_patient_in_it_is_still_released_by_the_stay()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (_, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);

        // The bed as the old server left it: in Cleaning, still the stay's bed.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            await db.Set<Bed>().IgnoreQueryFilters().Where(b => b.Id == stay.BedId)
                .ExecuteUpdateAsync(b => b.SetProperty(x => x.Status, BedStatus.Cleaning), Ct);
        }

        // Housekeeping does not put it back in service while it is the stay's bed.
        var task = await OpenTaskAsync(stay.BedId) ?? await QueueTaskAsync(stay.BedId);
        (await DischargeStays.RefusalAsync(nurse, HttpMethod.Post, $"/api/v1/beds/housekeeping/{task}/complete", new BedNoteRequest("Done")))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "bed.in_use"));

        // The stay moves the patient out all the same, and the bed is then cleaned and back in service.
        var next = await TestBeds.AddAsync(server, "GWM");
        await nurse.PostAsync($"{DischargeStays.Admissions}/{stay.Id}/transfer", new TransferPatientRequest(next.BedId, "Bed sent for cleaning in error", null, null, null));
        var released = await BoardBedAsync(nurse, stay.BedId);
        released.Status.ShouldBe(BedStatus.Cleaning);
        await nurse.PostAsync<HousekeepingTaskDto>($"/api/v1/beds/housekeeping/{task}/complete", new BedNoteRequest("Terminal cleaning done"));
        (await BoardBedAsync(nurse, stay.BedId)).Status.ShouldBe(BedStatus.Vacant);
    }

    // ------------------------------------------------------------------ steps

    private static async Task<BedBoardItem> BoardBedAsync(ApiClient nurse, Guid bedId) =>
        (await nurse.GetAsync<List<BedBoardWard>>("/api/v1/beds/board")).SelectMany(w => w.Beds).Single(b => b.BedId == bedId);

    private static Task<(HttpStatusCode Status, string? Code)> RefusalAsync(ApiClient api, Guid bedId, object body) =>
        DischargeStays.RefusalAsync(api, HttpMethod.Post, $"/api/v1/beds/{bedId}/cleaning", body);

    private async Task<Guid?> OpenTaskAsync(Guid bedId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        return await db.Set<HousekeepingTask>().IgnoreQueryFilters()
            .Where(t => t.BedId == bedId && (t.Status == HousekeepingStatus.Pending || t.Status == HousekeepingStatus.InProgress))
            .Select(t => (Guid?)t.Id).FirstOrDefaultAsync(Ct);
    }

    /// <summary>The housekeeping task the old server queued when the bed was sent for cleaning.</summary>
    private async Task<Guid> QueueTaskAsync(Guid bedId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var bed = await db.Set<Bed>().IgnoreQueryFilters().AsNoTracking().SingleAsync(b => b.Id == bedId, Ct);
        var task = new HousekeepingTask
        {
            FacilityId = bed.FacilityId,
            BedId = bed.Id,
            WardId = bed.WardId,
            Trigger = HousekeepingTrigger.Manual,
            Status = HousekeepingStatus.Pending,
            RequestedAt = DateTimeOffset.UtcNow,
            Notes = "Spill on the mattress",
        };
        db.Add(task);
        await db.SaveChangesAsync(Ct);
        return task.Id;
    }
}
