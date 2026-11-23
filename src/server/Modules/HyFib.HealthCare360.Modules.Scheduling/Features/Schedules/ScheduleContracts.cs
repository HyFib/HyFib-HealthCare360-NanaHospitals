using FluentValidation.Results;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Platform.Notifications;

namespace HyFib.HealthCare360.Modules.Scheduling.Features.Schedules;

public sealed record ScheduleDto(
    Guid Id,
    Guid FacilityId,
    Guid PractitionerId,
    string PractitionerName,
    Guid DepartmentId,
    string? DepartmentName,
    Weekday Weekday,
    TimeOnly StartTime,
    TimeOnly EndTime,
    int SlotMinutes,
    int CapacityPerSlot,
    int SlotsPerSession,
    ConsultationMode Mode,
    string? Room,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    bool IsActive,
    string? Notes,
    uint Version);

/// <summary>Creates the same session on several weekdays at once (for example Monday–Saturday 09:00–13:00).</summary>
public sealed record CreateSchedulesRequest(
    Guid PractitionerId,
    Guid DepartmentId,
    IReadOnlyList<Weekday> Weekdays,
    TimeOnly StartTime,
    TimeOnly EndTime,
    int SlotMinutes,
    int CapacityPerSlot,
    ConsultationMode Mode,
    string? Room,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string? Notes);

public sealed record UpdateScheduleRequest(
    Guid DepartmentId,
    Weekday Weekday,
    TimeOnly StartTime,
    TimeOnly EndTime,
    int SlotMinutes,
    int CapacityPerSlot,
    ConsultationMode Mode,
    string? Room,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    bool IsActive,
    string? Notes,
    uint Version);

public sealed record SchedulesCreated(IReadOnlyList<Guid> Ids);

/// <summary>
/// Bookings that fall inside a new leave/block or that a change to the doctor's sessions leaves without a session: the desk
/// should reschedule them. Every one is listed; the front office pages through them, with who was told, on
/// <c>/exceptions/{id}/stranded</c> for a leave or block, <c>/schedules/{id}/stranded</c> for the weekly session a booking
/// was taken from, and <c>/practitioners/{id}/extra-sessions/stranded</c> for one an extra session gave.
/// </summary>
public sealed record AffectedAppointment(Guid Id, string Number, Guid PatientId, string PatientName, string? PhoneMasked, DateTimeOffset StartsAt, AppointmentStatus Status);

/// <summary>A change to a doctor's schedule, saved, and the bookings it strands.</summary>
/// <param name="AffectedAppointments">
/// The bookings it strands: those a leave or block takes away; for a change to a weekly session, the session's own that no
/// session covers; and any other booking of the doctor's this change was the first to leave without a session (one another
/// session covered for a while, or one an extra session gave).
/// </param>
/// <param name="PatientsToTell">How many patients this save is to tell by SMS and WhatsApp that the doctor is not available: those of the bookings it strands, still to come, not told before and with a mobile number.</param>
/// <param name="TellAt">
/// When they are told: at once for a leave or block; after a wait (<c>StrandedPatientNotifier.SessionChangeWait</c>, ten
/// minutes) for the bookings a change to the sessions leaves without a session, so a replacement session added in that time
/// keeps their patients from being told. Null when nobody is to be told.
/// </param>
public sealed record ScheduleSaved(Guid Id, IReadOnlyList<AffectedAppointment> AffectedAppointments, int PatientsToTell = 0, DateTimeOffset? TellAt = null);

/// <summary>
/// A page of the bookings a leave or block, or a change to the doctor's sessions, leaves without the doctor, in the order of
/// their times (those whose time has passed first, the oldest first), and whether each patient was told (GET/POST
/// /api/v1/scheduling/exceptions/{id}/stranded and /notify-patients, /schedules/{id}/stranded and /notify-patients, and
/// /practitioners/{id}/extra-sessions/stranded and /notify-patients). A booking stays on the list, its time passed or not,
/// until it is rebooked or cancelled, or the doctor is there for it again.
/// </summary>
/// <param name="ExceptionId">The leave or block, for its list; null for a session's.</param>
/// <param name="ScheduleId">The weekly session the bookings were taken from, for its list; null for a leave's.</param>
/// <param name="PractitionerId">The doctor whose extra sessions gave the bookings, for that list; null for the others.</param>
/// <param name="SmsReady">The SMS goes with the WhatsApp message; false when it cannot (no DLT template id), said in <paramref name="SmsNote"/>.</param>
/// <param name="Patients">This page's bookings.</param>
/// <param name="TotalCount">Every booking stranded, on all pages.</param>
/// <param name="WaitingToBeTold">Bookings still to come, on any page, whose patient can be told by message and is neither told nor to be told yet.</param>
public sealed record StrandedPatients(
    Guid? ExceptionId,
    Guid? ScheduleId,
    bool SmsReady,
    string? SmsNote,
    IReadOnlyList<StrandedPatient> Patients,
    int Page,
    int PageSize,
    int TotalCount,
    int WaitingToBeTold,
    Guid? PractitionerId = null);

/// <param name="ToldAt">
/// When the patient was told about this booking (its messages queued, by the outbox): once each time it became stranded,
/// whichever leave or save it was; null while not told.
/// </param>
/// <param name="Notices">This booking's own messages, by channel, with how each fared (queued, sent, failed, skipped, suppressed).</param>
/// <param name="NotToldReason">Why the patient cannot be told by message (no mobile number); the desk calls instead.</param>
/// <param name="TimePassed">The booking's time has passed with no doctor for it: too late to tell, the desk books a new appointment or cancels it.</param>
/// <param name="TellAt">
/// When the patient is to be told, while their messages are still to go: a leave's at once, a session change's after its
/// wait (unless a session covers the booking again by then), or on the outbox's next try after a failed one; null once told,
/// or when nobody is to tell them.
/// </param>
public sealed record StrandedPatient(
    Guid AppointmentId,
    string Number,
    Guid PatientId,
    string PatientName,
    string? PhoneMasked,
    DateTimeOffset StartsAt,
    AppointmentStatus Status,
    DateTimeOffset? ToldAt,
    IReadOnlyList<StrandedNotice> Notices,
    string? NotToldReason,
    bool TimePassed,
    DateTimeOffset? TellAt = null);

public sealed record StrandedNotice(NotificationChannel Channel, NotificationStatus Status, string? Error);

/// <summary>
/// Bookings of this branch that a change to their doctor's schedule left without a session and that no session covers now
/// (GET /api/v1/scheduling/schedules/stranded), by the session they were taken from: a weekly session, changed or deleted
/// (its list is <c>/schedules/{id}/stranded</c>), or, with no <paramref name="ScheduleId"/>, the doctor's extra sessions,
/// withdrawn or cut (<c>/practitioners/{id}/extra-sessions/stranded</c>). The schedules screen lists each, a deleted session
/// too, so the front office opens its list. It leaves the list once each booking is rebooked or cancelled, or a session
/// covers it again.
/// </summary>
/// <param name="ScheduleId">The weekly session; null for the bookings the doctor's extra sessions gave.</param>
/// <param name="Weekday">The weekly session's day; null for extra sessions.</param>
/// <param name="StartTime">The weekly session's start; null for extra sessions.</param>
/// <param name="EndTime">The weekly session's end; null for extra sessions.</param>
/// <param name="Deleted">The weekly session was deleted; otherwise it was changed (shortened, moved, ended or turned off). False for extra sessions.</param>
/// <param name="IsActive">Whether the weekly session itself is still in use. False for extra sessions.</param>
/// <param name="TotalCount">Its bookings no session covers, their time passed or not, still to be moved or cancelled.</param>
/// <param name="WaitingToBeTold">Those still to come whose patient can be told by message and is neither told nor to be told yet.</param>
public sealed record StrandedSession(
    Guid? ScheduleId,
    Guid PractitionerId,
    string PractitionerName,
    Weekday? Weekday,
    TimeOnly? StartTime,
    TimeOnly? EndTime,
    bool Deleted,
    bool IsActive,
    int TotalCount,
    int WaitingToBeTold);

public sealed record ScheduleExceptionDto(
    Guid Id,
    Guid PractitionerId,
    string PractitionerName,
    Guid? FacilityId,
    ScheduleExceptionType Type,
    DateOnly FromDate,
    DateOnly ToDate,
    bool IsAllDay,
    TimeOnly? StartTime,
    TimeOnly? EndTime,
    string Reason,
    Guid? DepartmentId,
    int? SlotMinutes,
    int? CapacityPerSlot,
    ConsultationMode? Mode,
    string? Room,
    uint Version);

/// <param name="AllFacilities">Leave normally applies at every branch; blocks and extra sessions belong to the current facility.</param>
public sealed record SaveScheduleExceptionRequest(
    Guid PractitionerId,
    ScheduleExceptionType Type,
    DateOnly FromDate,
    DateOnly ToDate,
    TimeOnly? StartTime,
    TimeOnly? EndTime,
    string Reason,
    bool AllFacilities,
    Guid? DepartmentId,
    int? SlotMinutes,
    int? CapacityPerSlot,
    ConsultationMode? Mode,
    string? Room,
    uint? Version);

public sealed class CreateSchedulesRequestValidator : AbstractValidator<CreateSchedulesRequest>
{
    public CreateSchedulesRequestValidator()
    {
        RuleFor(x => x.PractitionerId).NotEmpty().WithMessage("Choose a doctor.");
        RuleFor(x => x.DepartmentId).NotEmpty().WithMessage("Choose a department.");
        RuleFor(x => x.Weekdays).NotEmpty().WithMessage("Choose at least one weekday.");
        RuleForEach(x => x.Weekdays).IsInEnum();
        RuleFor(x => x.Mode).IsInEnum();
        RuleFor(x => x.Room).MaximumLength(32);
        RuleFor(x => x.Notes).SafeText(500);
        RuleFor(x => x).Custom((x, context) =>
            context.AddDomainFailures(DoctorSchedule.Validate(x.StartTime, x.EndTime, x.SlotMinutes, x.CapacityPerSlot, x.EffectiveFrom, x.EffectiveTo)));
    }
}

public sealed class UpdateScheduleRequestValidator : AbstractValidator<UpdateScheduleRequest>
{
    public UpdateScheduleRequestValidator()
    {
        RuleFor(x => x.DepartmentId).NotEmpty().WithMessage("Choose a department.");
        RuleFor(x => x.Weekday).IsInEnum();
        RuleFor(x => x.Mode).IsInEnum();
        RuleFor(x => x.Room).MaximumLength(32);
        RuleFor(x => x.Notes).SafeText(500);
        RuleFor(x => x).Custom((x, context) =>
            context.AddDomainFailures(DoctorSchedule.Validate(x.StartTime, x.EndTime, x.SlotMinutes, x.CapacityPerSlot, x.EffectiveFrom, x.EffectiveTo)));
    }
}

public sealed class SaveScheduleExceptionRequestValidator : AbstractValidator<SaveScheduleExceptionRequest>
{
    public SaveScheduleExceptionRequestValidator()
    {
        RuleFor(x => x.PractitionerId).NotEmpty().WithMessage("Choose a doctor.");
        RuleFor(x => x.Type).IsInEnum();
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Enter a reason.").SafeText(300);
        RuleFor(x => x.Mode).IsInEnum();
        RuleFor(x => x.Room).MaximumLength(32);
        RuleFor(x => x.AllFacilities).Equal(false)
            .When(x => x.Type == ScheduleExceptionType.ExtraSession)
            .WithMessage("An extra session belongs to one facility.");
        RuleFor(x => x).Custom((x, context) =>
            context.AddDomainFailures(ScheduleException.Validate(
                x.Type, x.FromDate, x.ToDate, x.StartTime, x.EndTime, x.DepartmentId, x.SlotMinutes, x.CapacityPerSlot)));
    }
}

/// <summary>Turns a domain <see cref="Result"/> into FluentValidation failures so the UI highlights the same fields.</summary>
internal static class DomainValidation
{
    public static void AddDomainFailures<T>(this ValidationContext<T> context, Result result)
    {
        if (result.Error is not { } error)
        {
            return;
        }

        if (error.Fields is { Count: > 0 } fields)
        {
            foreach (var (field, messages) in fields)
            {
                foreach (var message in messages)
                {
                    context.AddFailure(new ValidationFailure(field, message));
                }
            }

            return;
        }

        context.AddFailure(new ValidationFailure(string.Empty, error.Message));
    }
}
