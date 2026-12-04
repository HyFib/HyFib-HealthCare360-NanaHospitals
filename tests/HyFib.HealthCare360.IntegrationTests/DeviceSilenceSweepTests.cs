using System.Text.Json;
using HyFib.HealthCare360.Modules.VirtualCare.Domain;
using HyFib.HealthCare360.Modules.VirtualCare.Features.Rpm;
using HyFib.HealthCare360.Modules.VirtualCare.Services;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The quarter-hourly sweep raises a silence alert for each monitoring device that has sent nothing for its facility's
/// threshold (RPM-05). It takes a batch at a time, and the batch holds only devices silent past the threshold, the longest
/// first (review IV-4): before, it took any 200 devices quiet for an hour and only then compared them with the threshold,
/// so once 200 devices were merely quiet (a BP monitor used twice a day), a device silent for days never alerted.
/// </summary>
public sealed class DeviceSilenceSweepTests(HospitalServer server)
{
    private const int Quiet = 250;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_device_silent_past_the_threshold_alerts_however_many_devices_are_merely_quiet()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var enrollmentId = await EnrolAsync(doctor, await ScopedRecordSharingTests.RegisterAsync(frontOffice));
        var now = DateTimeOffset.UtcNow;
        var serial = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        List<Guid> ids;
        Guid silentId;
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var enrollment = await db.Set<RpmEnrollment>().IgnoreQueryFilters().SingleAsync(e => e.Id == enrollmentId, Ct);

            // Devices that last reported two hours ago, well inside the threshold (24 hours unless the facility set another),
            // saved first; then one that has sent nothing for four days.
            var quiet = Enumerable.Range(0, Quiet).Select(i => Device(enrollment, $"Q{serial}-{i:D3}", now.AddHours(-2))).ToList();
            db.AddRange(quiet);
            await db.SaveChangesAsync(Ct);
            var silent = Device(enrollment, $"S{serial}", now.AddDays(-4));
            db.Add(silent);
            await db.SaveChangesAsync(Ct);
            (ids, silentId) = ([.. quiet.Select(d => d.Id), silent.Id], silent.Id);
        }

        try
        {
            await using (var scope = server.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<VirtualCareMonitor>().RaiseSilenceAlertsAsync(Ct);
            }

            await using (var scope = server.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
                var devices = await db.Set<RpmDevice>().IgnoreQueryFilters().AsNoTracking().Where(d => ids.Contains(d.Id)).ToListAsync(Ct);
                devices.Single(d => d.Id == silentId).SilenceAlertRaisedAt.ShouldNotBeNull("silent for four days");
                (await db.Set<RpmAlert>().IgnoreQueryFilters().AsNoTracking()
                        .AnyAsync(a => a.DeviceId == silentId && a.Kind == RpmAlertKind.DeviceSilence, Ct))
                    .ShouldBeTrue();
                devices.Where(d => d.Id != silentId).ShouldAllBe(d => d.SilenceAlertRaisedAt == null, "two hours quiet is no silence");
            }
        }
        finally
        {
            // Taken back, so no later sweep of the run counts them.
            await using var scope = server.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<RpmDevice>().IgnoreQueryFilters().Where(d => ids.Contains(d.Id))
                .ExecuteUpdateAsync(d => d.SetProperty(x => x.IsActive, false).SetProperty(x => x.EnrollmentId, (Guid?)null), Ct);
        }
    }

    private static RpmDevice Device(RpmEnrollment enrollment, string serial, DateTimeOffset lastSeen)
    {
        var device = new RpmDevice { FacilityId = enrollment.FacilityId, SerialNumber = serial, Type = RpmDeviceType.BpMonitor };
        device.AssignTo(enrollment, lastSeen.AddDays(-1));
        device.RecordContact(lastSeen);
        return device;
    }

    /// <summary>The doctor enrols the patient in hypertension monitoring, with themself as the care team.</summary>
    private static async Task<Guid> EnrolAsync(ApiClient doctor, Guid patient)
    {
        var practitioner = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var program = (await doctor.GetAsync<List<RpmProgramDto>>("/api/v1/rpm/programs")).Single(p => p.Code == "HTN");
        return (await doctor.PostAsync<ScopedRecordSharingTests.Created>("/api/v1/rpm/enrollments",
            new EnrollPatientRequest(patient, program.Id, [practitioner], practitioner, StartDate: null, Goals: null, Notes: null))).Id;
    }
}
