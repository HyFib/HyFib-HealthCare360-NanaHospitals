using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Features.Appointments;
using HyFib.HealthCare360.Modules.Scheduling.Features.Portal;
using HyFib.HealthCare360.Modules.Scheduling.Services;

namespace HyFib.HealthCare360.Modules.Scheduling.Features.Waitlist;

/// <summary>/api/v1/scheduling/waitlist — patients waiting for a slot with a doctor (OA-05).</summary>
internal static class WaitlistEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/scheduling/waitlist").WithTags("Appointments");

        group.MapGet("/", List).RequirePermission(SchedulingPermissions.AppointmentsRead);
        group.MapPost("/", Add).RequirePermission(SchedulingPermissions.AppointmentsBook).WithValidation<AddToWaitlistRequest>();
        group.MapPost("/{id:guid}/cancel", Cancel).RequirePermission(SchedulingPermissions.AppointmentsManage);
        group.MapPost("/{id:guid}/book", Book).RequirePermission(SchedulingPermissions.AppointmentsBook).WithValidation<BookFromWaitlistRequest>();
    }

    /// <summary>
    /// The waiting patients. A patient whose chart the user may not open is shown as the appointment list shows them
    /// (<see cref="AppointmentPrivacy"/>): a restricted record by initials, and no notes.
    /// </summary>
    private static async Task<IResult> List(
        [AsParameters] PageQuery query,
        Guid? practitionerId,
        Guid? departmentId,
        WaitlistStatus? status,
        HospitalDbContext db,
        PatientAccessGuard guard,
        CancellationToken ct)
    {
        var page = query.ToRequest();
        var entries = db.Set<WaitlistEntry>().AsNoTracking();
        entries = status is { } wanted
            ? entries.Where(w => w.Status == wanted)
            : entries.Where(w => w.Status == WaitlistStatus.Waiting || w.Status == WaitlistStatus.Offered);

        if (practitionerId is not null)
        {
            entries = entries.Where(w => w.PractitionerId == practitionerId);
        }

        if (departmentId is not null)
        {
            entries = entries.Where(w => w.DepartmentId == departmentId);
        }

        var result = await Project(db, entries).ToPagedResultAsync(page, ct);
        var withheld = await guard.WithheldChartsAsync([.. result.Items.Select(w => w.PatientId).Distinct()], ct);
        return TypedResults.Ok(result.Map(w =>
        {
            var entry = w with { PhoneMasked = Phone.Mask(w.PhoneMasked) };
            return withheld.TryGetValue(w.PatientId, out var why) ? AppointmentPrivacy.Mask(entry, why) : entry;
        }));
    }

    /// <summary>Adds a patient whose record the user may open (<see cref="PatientAccessGuard.EnsureCanOpenAsync"/>): the request comes back with its details.</summary>
    private static async Task<IResult> Add(
        AddToWaitlistRequest request, WaitlistService waitlist, HospitalDbContext db, PatientAccessGuard guard, CancellationToken ct)
    {
        var access = await guard.EnsureCanOpenAsync(request.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        var result = await waitlist.AddAsync(
            new WaitlistCommand(
                request.PatientId, request.PractitionerId, request.PreferredFrom, request.PreferredTo, request.PreferredSession,
                request.IsTelehealth, request.Channel, request.Notes),
            ct);
        if (result.IsFailure)
        {
            return result.Error!.ToProblem();
        }

        var dto = await Project(db, db.Set<WaitlistEntry>().AsNoTracking().Where(w => w.Id == result.Value.Id)).FirstAsync(ct);
        dto = dto with { PhoneMasked = Phone.Mask(dto.PhoneMasked) };
        var withheld = await guard.WithheldChartsAsync([dto.PatientId], ct);
        return TypedResults.Created(
            $"/api/v1/scheduling/waitlist/{dto.Id}", withheld.TryGetValue(dto.PatientId, out var why) ? AppointmentPrivacy.Mask(dto, why) : dto);
    }

    private static async Task<IResult> Cancel(Guid id, WaitlistService waitlist, HospitalDbContext db, PatientAccessGuard guard, CancellationToken ct)
    {
        var entry = await db.Set<WaitlistEntry>().FirstOrDefaultAsync(w => w.Id == id, ct);
        if (entry is null)
        {
            return Error.NotFound(nameof(WaitlistEntry), id).ToProblem();
        }

        var access = await guard.EnsureCanOpenAsync(entry.PatientId, ct);
        return access.IsFailure ? access.Error!.ToProblem() : (await waitlist.CancelAsync(entry, ct)).ToNoContent();
    }

    private static async Task<IResult> Book(
        Guid id,
        BookFromWaitlistRequest request,
        AppointmentBookingService booking,
        IPermissionService permissions,
        ICurrentUser user,
        HospitalDbContext db,
        PatientAccessGuard guard,
        PatientContactAccess contacts,
        SchedulingSettings settings,
        TimeProvider time,
        CancellationToken ct)
    {
        var entry = await db.Set<WaitlistEntry>().AsNoTracking().FirstOrDefaultAsync(w => w.Id == id, ct);
        if (entry is null)
        {
            return Error.NotFound(nameof(WaitlistEntry), id).ToProblem();
        }

        var access = await guard.EnsureCanOpenAsync(entry.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        if (!entry.IsOpen)
        {
            return Error.Rule("waitlist.closed", "This waitlist request is closed.").ToProblem();
        }

        if (request.Overbook && !(user.UserId is { } userId && await permissions.HasPermissionAsync(userId, SchedulingPermissions.AppointmentsManage, ct)))
        {
            return Error.Forbidden("appointment.overbook_denied", "Only staff who manage appointments can overbook a full slot.").ToProblem();
        }

        var command = new BookingCommand(
            entry.PatientId, entry.PractitionerId, request.StartsAt, entry.Channel, request.VisitType, entry.IsTelehealth,
            request.Reason, entry.Notes)
        {
            Overbook = request.Overbook,
            WaitlistEntryId = entry.Id,

            // A portal account's waitlist entry booked at the desk is still that account's booking.
            BookedFor = entry.Channel == AppointmentChannel.Portal ? entry.CreatedBy : null,
        };

        // Booked for a portal account, it counts towards that account's limit, and takes its turn with the account's own bookings.
        var booked = command.BookedFor is { } account
            ? await PortalBookingLimit.BookWithinAsync(db, settings, time, account, () => booking.BookAsync(command, ct),
                upcoming => Error.Rule(PortalAppointmentEndpoints.UpcomingLimitCode,
                    $"The patient's portal account already holds {upcoming} upcoming online bookings, the most one account may hold. Ask them to cancel one, or book the slot as a desk appointment."),
                ct)
            : await booking.BookAsync(command, ct);
        return await AppointmentEndpoints.ToDetailResultAsync(booked, db, guard, contacts, time, created: true, ct);
    }

    /// <summary>
    /// Joins patient and doctor names, earliest preferred date first. The raw phone is carried in PhoneMasked and
    /// masked after materialisation (masking cannot run in SQL).
    /// </summary>
    private static IQueryable<WaitlistEntryDto> Project(HospitalDbContext db, IQueryable<WaitlistEntry> entries) =>
        from w in entries
        join p in db.Set<Patient>() on w.PatientId equals p.Id
        join pr in db.Set<Practitioner>() on w.PractitionerId equals pr.Id into practitioners
        from pr in practitioners.DefaultIfEmpty()
        orderby w.PreferredFrom, w.CreatedAt
        select new WaitlistEntryDto(
            w.Id, w.PatientId, p.Uhid, p.FullName, p.Phone, w.PractitionerId, pr != null ? pr.DisplayName : "Doctor", w.DepartmentId,
            w.PreferredFrom, w.PreferredTo, w.PreferredSession, w.IsTelehealth, w.Channel, w.Notes, w.Status, w.CreatedAt, w.OfferedAt,
            w.OfferedSlotStartsAt, w.OfferCount, w.AppointmentId);
}
