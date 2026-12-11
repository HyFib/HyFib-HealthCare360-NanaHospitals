using System.Text.Json;
using HyFib.HealthCare360.Modules.VirtualCare;
using HyFib.HealthCare360.Modules.VirtualCare.Domain;
using HyFib.HealthCare360.Modules.VirtualCare.Features.Rpm;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Changing a restricted (VIP) patient's remote monitoring opens their record, as opening the enrolment does (EHR-07):
/// editing the enrolment, deleting it, setting its limits, and registering a device for it or giving a device to it are
/// refused to a user who may not open the record, and nothing of the patient's changes; a break-the-glass grant, or the
/// restricted-read permission, lets them through. The monitoring a clinician does from the masked lists (enrolling, entering a
/// reading, seeing or resolving an alert) and a device's own hardware (its key, retiring it) are not checked
/// (VirtualCareWorkListPrivacyTests).
/// </summary>
public sealed class RpmActionsOnRestrictedRecordTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Actions => ["update", "delete", "thresholds", "register-device", "assign-device"];

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task Is_refused_to_a_user_who_may_not_open_the_record_until_the_glass_is_broken_and_allowed_to_one_who_may(string action)
    {
        var record = await RestrictedRecordAsync();
        var user = await RestrictedRecordActors.WhoMayNotOpenAsync(server, "rpm " + action, VirtualCarePermissions.RpmManage);
        var before = await RestrictedRecordActors.FootprintAsync(server, record.PatientId);

        await RestrictedRecordActors.ShouldBeRefusedAsync(user, Method(action), Path(action, record), Body(action, record));
        (await RestrictedRecordActors.FootprintAsync(server, record.PatientId)).ShouldBe(before, $"a refused {action} changes nothing of the patient's");
        await ShouldBeDoneAsync(action, record, done: false);

        await RestrictedRecordActors.BreakGlassAsync(user, record.PatientId);
        (await user.SendRawAsync(Method(action), Path(action, record), Body(action, record))).EnsureSuccessStatusCode();
        await ShouldBeDoneAsync(action, record, done: true);

        var another = await RestrictedRecordAsync();
        var mayOpen = await RestrictedRecordActors.WhoMayOpenAsync(server, "rpm " + action, VirtualCarePermissions.RpmManage);
        (await mayOpen.SendRawAsync(Method(action), Path(action, another), Body(action, another))).EnsureSuccessStatusCode();
        await ShouldBeDoneAsync(action, another, done: true);
    }

    private static HttpMethod Method(string action) => action switch
    {
        "update" or "thresholds" => HttpMethod.Put,
        "delete" => HttpMethod.Delete,
        "register-device" or "assign-device" => HttpMethod.Post,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    private static string Path(string action, Record record) => action switch
    {
        "update" => $"/api/v1/rpm/enrollments/{record.EnrollmentId}",
        "delete" => $"/api/v1/rpm/enrollments/{record.EnrollmentId}",
        "thresholds" => $"/api/v1/rpm/enrollments/{record.EnrollmentId}/thresholds",
        "register-device" => "/api/v1/rpm/devices",
        "assign-device" => $"/api/v1/rpm/devices/{record.DeviceId}/assign",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    private static object? Body(string action, Record record) => action switch
    {
        "update" => new UpdateEnrollmentRequest(
            [record.PractitionerId], record.PractitionerId, RpmEnrollmentStatus.Active, null, "Keep it under 130/80", "Reviewed on the phone", record.Version),
        "delete" => null,
        "thresholds" => new SetThresholdsRequest([new ThresholdInput(RpmReadingType.SystolicBp, 90, 140, 80, 180)], record.Version),
        "register-device" => new RegisterDeviceRequest(record.Serial + "R", RpmDeviceType.BpMonitor, "Omron", null, record.EnrollmentId),
        "assign-device" => new AssignDeviceRequest(record.EnrollmentId),
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    private async Task ShouldBeDoneAsync(string action, Record record, bool done)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        switch (action)
        {
            case "update":
                (await db.Set<RpmEnrollment>().IgnoreQueryFilters().AsNoTracking().SingleAsync(e => e.Id == record.EnrollmentId, Ct)).Notes
                    .ShouldBe(done ? "Reviewed on the phone" : null);
                break;
            case "delete":
                (await db.Set<RpmEnrollment>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AnyAsync(e => e.Id == record.EnrollmentId, Ct)).ShouldBe(!done);
                break;
            case "thresholds":
                (await db.Set<RpmThreshold>().AsNoTracking().CountAsync(t => t.EnrollmentId == record.EnrollmentId, Ct)).ShouldBe(done ? 1 : 3);
                break;
            case "register-device":
                (await db.Set<RpmDevice>().IgnoreQueryFilters().AsNoTracking().Where(d => d.SerialNumber == (record.Serial + "R").ToUpperInvariant())
                    .Select(d => d.EnrollmentId).ToListAsync(Ct)).ShouldBe(done ? [record.EnrollmentId] : []);
                break;
            case "assign-device":
                (await db.Set<RpmDevice>().IgnoreQueryFilters().AsNoTracking().SingleAsync(d => d.Id == record.DeviceId, Ct)).EnrollmentId
                    .ShouldBe(done ? record.EnrollmentId : null);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }
    }

    /// <summary>
    /// A patient the doctor enrolled in hypertension monitoring, and a device not given to anyone, then the patient made
    /// restricted (VIP).
    /// </summary>
    private async Task<Record> RestrictedRecordAsync()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var program = (await doctor.GetAsync<List<RpmProgramDto>>("/api/v1/rpm/programs")).Single(p => p.Code == "HTN");
        var enrollment = await doctor.PostAsync<ScopedRecordSharingTests.Created>("/api/v1/rpm/enrollments",
            new EnrollPatientRequest(patient.Id, program.Id, [practitionerId], practitionerId, StartDate: null, Goals: null, Notes: null));
        var version = (await doctor.GetAsync<RpmEnrollmentDetail>($"/api/v1/rpm/enrollments/{enrollment.Id}")).Version;
        var serial = "RR" + Guid.NewGuid().ToString("N")[..10];
        var device = await doctor.PostAsync<DeviceKeyIssued>("/api/v1/rpm/devices", new RegisterDeviceRequest(serial, RpmDeviceType.BpMonitor, "Omron", null, null));
        await RestrictedRecords.MakeVipAsync(server, patient.Id);
        return new Record(patient.Id, enrollment.Id, practitionerId, version, device.DeviceId, serial);
    }

    private sealed record Record(Guid PatientId, Guid EnrollmentId, Guid PractitionerId, uint Version, Guid DeviceId, string Serial);
}
