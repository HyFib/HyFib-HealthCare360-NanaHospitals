using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using HyFib.HealthCare360.Modules.VirtualCare.Domain;
using HyFib.HealthCare360.Modules.VirtualCare.Features.Rpm;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A monitor given to another patient keeps its key, and a store-and-forward device sends what it queued when it next
/// reaches the network (review IV-3): the reading the first patient took before handing it back is not filed, alerted or
/// shared as the second patient's. What the device measures once it is the second patient's is theirs.
/// </summary>
public sealed class RpmDeviceReassignmentTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_reading_queued_on_a_device_before_it_was_given_to_another_patient_is_not_filed_as_theirs()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var first = await ScopedRecordSharingTests.RegisterAsync(frontOffice);
        var second = await ScopedRecordSharingTests.RegisterAsync(frontOffice);
        var firstEnrollment = await EnrolAsync(doctor, first);
        var secondEnrollment = await EnrolAsync(doctor, second);
        var key = await doctor.PostAsync<DeviceKeyIssued>("/api/v1/rpm/devices",
            new RegisterDeviceRequest("BP-" + Guid.NewGuid().ToString("N")[..10], RpmDeviceType.BpMonitor, "Omron", "HEM-7156", firstEnrollment));

        // The first patient has had the monitor since the morning.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<RpmDevice>().IgnoreQueryFilters().Where(d => d.Id == key.DeviceId)
                .ExecuteUpdateAsync(d => d.SetProperty(x => x.AssignedAt, DateTimeOffset.UtcNow.AddHours(-6)), Ct);
        }

        var now = Second(DateTimeOffset.UtcNow);
        using (var hers = await PushAsync(key, now.AddHours(-3), 128))
        {
            hers.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        // It goes to the second patient; it still holds a dangerously high reading the first patient took an hour ago.
        await doctor.PostAsync($"/api/v1/rpm/devices/{key.DeviceId}/assign", new AssignDeviceRequest(secondEnrollment));
        using (var queued = await PushAsync(key, now.AddHours(-1), 210))
        {
            queued.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await queued.Content.ReadAsStringAsync(Ct)).ShouldContain("measured before this device was assigned to the patient");
        }

        // What it measures from now on is the second patient's.
        using (var his = await PushAsync(key, Second(DateTimeOffset.UtcNow), 122))
        {
            his.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var readings = await db.Set<RpmReading>().IgnoreQueryFilters().AsNoTracking()
                .Where(r => r.DeviceId == key.DeviceId && r.Type == RpmReadingType.SystolicBp).ToListAsync(Ct);
            readings.Where(r => r.PatientId == second).Select(r => r.Value).ShouldBe([122m]);
            readings.Where(r => r.PatientId == first).Select(r => r.Value).ShouldBe([128m]);
            readings.ShouldNotContain(r => r.Value == 210m, "the first patient's reading is filed for nobody");
            (await db.Set<RpmAlert>().IgnoreQueryFilters().AsNoTracking().AnyAsync(a => a.EnrollmentId == secondEnrollment && a.Value == 210m, Ct))
                .ShouldBeFalse("nor alerted as the second patient's");
        }
    }

    private static DateTimeOffset Second(DateTimeOffset instant) => new(instant.Ticks - (instant.Ticks % TimeSpan.TicksPerSecond), instant.Offset);

    /// <summary>The doctor enrols the patient in hypertension monitoring, with themself as the care team.</summary>
    private static async Task<Guid> EnrolAsync(ApiClient doctor, Guid patient)
    {
        var practitioner = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var program = (await doctor.GetAsync<List<RpmProgramDto>>("/api/v1/rpm/programs")).Single(p => p.Code == "HTN");
        return (await doctor.PostAsync<ScopedRecordSharingTests.Created>("/api/v1/rpm/enrollments",
            new EnrollPatientRequest(patient, program.Id, [practitioner], practitioner, StartDate: null, Goals: null, Notes: null))).Id;
    }

    /// <summary>The monitor uploads a systolic pressure with its key, as a device does (no signed-in user).</summary>
    private async Task<HttpResponseMessage> PushAsync(DeviceKeyIssued key, DateTimeOffset measuredAt, decimal systolic)
    {
        var body = JsonSerializer.Serialize(new
        {
            readings = new[] { new { type = "SystolicBp", value = systolic, measuredAt = measuredAt.ToString("O", CultureInfo.InvariantCulture) } },
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, key.IngestPath) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add(key.HeaderName, key.ApiKey);
        return await server.Anonymous().Http.SendAsync(request, Ct);
    }
}
