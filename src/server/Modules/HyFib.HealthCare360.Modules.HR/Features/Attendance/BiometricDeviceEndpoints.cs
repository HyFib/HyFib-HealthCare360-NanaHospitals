using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Services;
using HyFib.HealthCare360.Platform.Integrations;

namespace HyFib.HealthCare360.Modules.HR.Features.Attendance;

/// <summary>
/// /api/v1/hr/biometric-devices — terminal registry — and the JSON punch API for non-ADMS terminals/middleware
/// (INT-BIO). The JSON API is anonymous at the HTTP level but authenticated by serial number + device key.
/// </summary>
internal static class BiometricDeviceEndpoints
{
    public const string SerialHeader = "X-Device-Serial";
    public const string KeyHeader = "X-Device-Key";

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/hr/biometric-devices").WithTags("HR");

        group.MapGet("/", List).RequirePermission(HRPermissions.AttendanceManage);
        group.MapGet("/reading", Reading).RequirePermission(HRPermissions.AttendanceManage);
        group.MapPost("/", Register).RequirePermission(HRPermissions.AttendanceManage).WithValidation<SaveBiometricDeviceRequest>();
        group.MapPut("/{id:guid}", Update).RequirePermission(HRPermissions.AttendanceManage).WithValidation<SaveBiometricDeviceRequest>().RequireVersion();
        group.MapPost("/{id:guid}/rotate-key", RotateKey).RequirePermission(HRPermissions.AttendanceManage);
        group.MapPost("/{id:guid}/read", Read).RequirePermission(HRPermissions.AttendanceManage);
        group.MapPost("/{id:guid}/set-clock", SetClock).RequirePermission(HRPermissions.AttendanceManage);
        group.MapGet("/{id:guid}/users", Users).RequirePermission(HRPermissions.AttendanceManage);
        group.MapPost("/{id:guid}/training-punch", TrainingPunch).RequirePermission(HRPermissions.AttendanceManage)
            .WithValidation<TrainingPunchRequest>();

        app.MapPost("/api/v1/hr/attendance/device-punches", ReceivePunches)
            .WithTags("Biometric devices")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Device)
            .WithValidation<DevicePunchBatch>();
    }

    private static async Task<IResult> List(HospitalDbContext db, TimeProvider time, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var devices = await db.Set<BiometricDevice>().AsNoTracking().OrderBy(d => d.Name).ToListAsync(ct);
        return TypedResults.Ok(devices.Select(d => new BiometricDeviceDto(
            d.Id, d.SerialNumber, d.Name, d.Location, d.DepartmentId, d.Model, d.AllowedIpAddress, d.ApiKeyHash is not null, d.IsActive,
            d.LastPushAt, d.LastHandshakeAt, d.LastIpAddress, BiometricPullService.IsOnline(d, now), d.Version,
            d.Connection, d.PullAddress, d.PullPort, d.PullEveryMinutes, d.LastPullAt, d.LastPullError, d.ClockOffsetSeconds, d.OfflineSince,
            d.Firmware, d.ReportedModel, d.UserCount, d.UserCapacity, d.FingerprintCount, d.FingerprintCapacity, d.FaceCount, d.FaceCapacity,
            d.RecordCount, d.RecordCapacity, d.InfoReadAt)).ToList());
    }

    /// <summary>
    /// The people enrolled on a terminal HC360 reads, read from it now, each with the employee whose terminal PIN it is:
    /// who can punch there, numbers no employee has (their punches wait unmatched) and people who have left but can
    /// still punch; and the staff expected to punch there who are not enrolled on it.
    /// </summary>
    private static async Task<IResult> Users(Guid id, HospitalDbContext db, BiometricPullService pulls, TimeProvider time, CancellationToken ct)
    {
        var device = await db.Set<BiometricDevice>().AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
        if (device is null)
        {
            return Error.NotFound(nameof(BiometricDevice), id).ToProblem();
        }

        var read = await pulls.UsersAsync(device, ct);
        if (!read.Success)
        {
            return TypedResults.Ok(new TerminalUsersResult(false, read.Error, time.GetUtcNow(), [], []));
        }

        var pins = read.Users.Select(u => u.Pin).Distinct(StringComparer.Ordinal).ToList();
        var departmentId = device.DepartmentId;
        // The employees with a PIN on the terminal, and everyone expected to punch there (TerminalRoll.ExpectedToPunch).
        var staff = await db.Set<Employee>().AsNoTracking()
            .Where(e => (e.BiometricPin != null && pins.Contains(e.BiometricPin))
                        || (e.Status != EmployeeStatus.Separated && e.Status != EmployeeStatus.Suspended && !e.IsAttendanceExempt
                            && (departmentId == null || e.DepartmentId == departmentId)))
            .Select(e => new TerminalRoll.Staff(e.Id, e.EmployeeCode, e.FullName, e.BiometricPin, e.Status, e.LeavingDate, e.DepartmentId, e.IsAttendanceExempt))
            .ToListAsync(ct);
        var unmatched = (await db.Set<AttendancePunch>().AsNoTracking()
                .Where(p => p.EmployeeId == null && pins.Contains(p.Pin))
                .GroupBy(p => p.Pin)
                .Select(g => new { Pin = g.Key, Count = g.Count() })
                .ToListAsync(ct))
            .ToDictionary(g => g.Pin, g => g.Count, StringComparer.Ordinal);

        var users = TerminalRoll.Match(read.Users, staff, unmatched)
            .Select(entry => new TerminalUserDto(
                entry.User.Pin, entry.User.Name, entry.User.IsAdministrator, entry.User.IsDisabled,
                entry.Employee?.Id, entry.Employee?.Code, entry.Employee?.Name, entry.Employee?.Status,
                entry.Employee is { Status: EmployeeStatus.Separated } left ? left.LeavingDate : null, entry.UnmatchedPunches))
            .ToList();
        var notEnrolled = TerminalRoll.NotEnrolled(read.Users, staff, departmentId)
            .Select(e => new NotEnrolledEmployeeDto(e.Id, e.Code, e.Name, e.Pin))
            .ToList();
        return TypedResults.Ok(new TerminalUsersResult(true, null, time.GetUtcNow(), users, notEnrolled));
    }

    /// <summary>Whether this facility's terminals can be read, and with what (the training simulator, say).</summary>
    private static async Task<IResult> Reading(ICurrentUser user, IAttendanceTerminalClient terminals, CancellationToken ct) =>
        user.FacilityId is { } facilityId
            ? TypedResults.Ok(await terminals.ReadingAsync(facilityId, ct))
            : Error.Rule("facility.required", "Select a facility first.").ToProblem();

    private static async Task<IResult> Register(SaveBiometricDeviceRequest request, HospitalDbContext db, ICurrentUser user, CancellationToken ct)
    {
        if (user.FacilityId is not { } facilityId)
        {
            return Error.Rule("facility.required", "Select a facility first.").ToProblem();
        }

        var serial = request.SerialNumber.Trim();
        if (await db.Set<BiometricDevice>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AnyAsync(d => d.SerialNumber == serial, ct))
        {
            return Error.Conflict("device.serial_in_use", "A terminal with this serial number is already registered.").ToProblem();
        }

        // A terminal HC360 reads sends nothing, so it needs no key; one can be issued later if it is set to push.
        var key = request.Connection == BiometricConnection.Pull ? null : BiometricIngestionService.NewApiKey();
        var device = new BiometricDevice { FacilityId = facilityId, SerialNumber = serial, ApiKeyHash = key is null ? null : BiometricIngestionService.HashApiKey(key) };
        Apply(device, request);
        db.Add(device);
        await db.SaveChangesAsync(ct);
        return TypedResults.Created($"/api/v1/hr/biometric-devices/{device.Id}", new DeviceKeyIssued(device.Id, device.SerialNumber, key));
    }

    private static async Task<IResult> Update(Guid id, SaveBiometricDeviceRequest request, HospitalDbContext db, CancellationToken ct)
    {
        var device = await db.Set<BiometricDevice>().FirstOrDefaultAsync(d => d.Id == id, ct);
        if (device is null)
        {
            return Error.NotFound(nameof(BiometricDevice), id).ToProblem();
        }

        if (!string.Equals(device.SerialNumber, request.SerialNumber.Trim(), StringComparison.Ordinal))
        {
            return Error.Field("serialNumber", "The serial number of a registered terminal cannot be changed; register the new terminal instead.").ToProblem();
        }

        if (request.Version is { } version)
        {
            db.SetExpectedVersion(device, version);
        }

        Apply(device, request);
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> RotateKey(Guid id, HospitalDbContext db, IAuditLogger audit, CancellationToken ct)
    {
        var device = await db.Set<BiometricDevice>().FirstOrDefaultAsync(d => d.Id == id, ct);
        if (device is null)
        {
            return Error.NotFound(nameof(BiometricDevice), id).ToProblem();
        }

        var key = BiometricIngestionService.NewApiKey();
        device.ApiKeyHash = BiometricIngestionService.HashApiKey(key);
        audit.Add(new AuditEntry(AuditCategories.Security, "biometric_device.key_rotated", $"Device key of terminal {device.SerialNumber} rotated")
        {
            EntityType = nameof(BiometricDevice),
            EntityId = device.Id.ToString(),
            Severity = AuditSeverity.Warning,
        });
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(new DeviceKeyIssued(device.Id, device.SerialNumber, key));
    }

    /// <summary>Reads a terminal now, as the schedule would.</summary>
    private static async Task<IResult> Read(Guid id, HospitalDbContext db, BiometricPullService pulls, CancellationToken ct)
    {
        if (!await db.Set<BiometricDevice>().AnyAsync(d => d.Id == id, ct))
        {
            return Error.NotFound(nameof(BiometricDevice), id).ToProblem();
        }

        return TypedResults.Ok(await pulls.PullAsync(id, ct));
    }

    /// <summary>Sets the terminal's clock to the hospital's time (audited: punch times depend on it).</summary>
    private static async Task<IResult> SetClock(Guid id, HospitalDbContext db, BiometricPullService pulls, IAuditLogger audit, CancellationToken ct)
    {
        var device = await db.Set<BiometricDevice>().AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
        if (device is null)
        {
            return Error.NotFound(nameof(BiometricDevice), id).ToProblem();
        }

        var error = await pulls.SetClockAsync(device, ct);
        if (error is null)
        {
            await audit.WriteAsync(new AuditEntry(AuditCategories.Integration, "biometric_device.clock_set",
                $"Clock of attendance terminal {device.SerialNumber} set to the hospital's time (it was {device.ClockOffsetSeconds ?? 0} s out)")
            {
                EntityType = nameof(BiometricDevice),
                EntityId = device.Id.ToString(),
            }, ct);
        }

        return TypedResults.Ok(new TerminalClockResult(error is null, error));
    }

    /// <summary>Training: punches on the simulated terminal, for the next read to bring in.</summary>
    private static async Task<IResult> TrainingPunch(Guid id, TrainingPunchRequest request, HospitalDbContext db, BiometricPullService pulls, CancellationToken ct)
    {
        var device = await db.Set<BiometricDevice>().AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
        if (device is null)
        {
            return Error.NotFound(nameof(BiometricDevice), id).ToProblem();
        }

        var error = await pulls.TrainingPunchAsync(device, request.Pin.Trim(), ct);
        return error is null ? TypedResults.NoContent() : Error.Rule("biometric.training_punch", error).ToProblem();
    }

    private static async Task<IResult> ReceivePunches(DevicePunchBatch batch, HttpRequest request, BiometricIngestionService ingestion, CancellationToken ct)
    {
        var device = await ingestion.FindDeviceAsync(request.Headers[SerialHeader].ToString(), request.HttpContext.Connection.RemoteIpAddress, ct);
        if (device is null || !BiometricIngestionService.VerifyApiKey(device, request.Headers[KeyHeader].ToString()))
        {
            // Same answer for unknown serials and wrong keys: nothing to learn by probing.
            return TypedResults.Problem(title: "Device not authorised", statusCode: StatusCodes.Status401Unauthorized);
        }

        var candidates = batch.Punches
            .Select(p => new PunchCandidate(p.Pin.Trim(), p.PunchedAt.ToUniversalTime(), p.Direction ?? PunchDirection.Unknown, null, p.VerifyMode, null))
            .ToList();
        var result = await ingestion.IngestAsync(device, candidates, PunchSource.DeviceApi, ct);
        await ingestion.RecordPushAsync(device, request.HttpContext.Connection.RemoteIpAddress, null, ct);
        return TypedResults.Ok(result);
    }

    private static void Apply(BiometricDevice device, SaveBiometricDeviceRequest request)
    {
        device.Name = request.Name.Trim();
        device.Location = string.IsNullOrWhiteSpace(request.Location) ? null : request.Location.Trim();
        device.DepartmentId = request.DepartmentId;
        device.Model = string.IsNullOrWhiteSpace(request.Model) ? null : request.Model.Trim();
        device.AllowedIpAddress = string.IsNullOrWhiteSpace(request.AllowedIpAddress) ? null : request.AllowedIpAddress.Trim();
        device.IsActive = request.IsActive;
        device.Connection = request.Connection;
        device.PullAddress = string.IsNullOrWhiteSpace(request.PullAddress) ? null : request.PullAddress.Trim();
        device.PullPort = request.PullPort ?? BiometricDevice.DefaultPullPort;
        device.PullEveryMinutes = request.PullEveryMinutes ?? BiometricDevice.DefaultPullMinutes;
    }
}
