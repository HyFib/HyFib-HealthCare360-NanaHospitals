using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Services;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Modules.Scheduling.Tests;

/// <summary>
/// What strands a booking, as the audit trail names it: a weekly session added, changed or deleted, a leave, block or extra
/// session saved or withdrawn, or, for the staff's action on its list, the doctor's extra sessions. Whichever it was, every
/// booking left without a session is marked (<see cref="AppointmentReminder.SessionStranded"/>), so its list keeps it after
/// a later change, its time passed or not.
/// </summary>
public sealed class StrandingCauseTests
{
    private static readonly DoctorSchedule SundayClinic = new()
    {
        PractitionerId = Guid.CreateVersion7(),
        Weekday = Weekday.Sunday,
        StartTime = new TimeOnly(14, 0),
        EndTime = new TimeOnly(16, 0),
    };

    [Fact]
    public void A_session_added_changed_or_deleted_is_named_on_the_session()
    {
        var changed = StrandingCause.Of(SundayClinic);

        (changed.EntityType, changed.EntityId).ShouldBe((nameof(DoctorSchedule), SundayClinic.Id));
        changed.Description.ShouldBe("session changed, Sunday 14:00–16:00");
        StrandingCause.Of(SundayClinic, SessionChange.Deleted).Description.ShouldBe("session deleted, Sunday 14:00–16:00");
        StrandingCause.Of(SundayClinic, SessionChange.Added).Description.ShouldBe("session added, Sunday 14:00–16:00");
    }

    [Theory]
    [InlineData(ScheduleExceptionType.Leave)]
    [InlineData(ScheduleExceptionType.Block)]
    [InlineData(ScheduleExceptionType.ExtraSession)]
    public void A_leave_block_or_extra_session_saved_or_withdrawn_is_named_on_it(ScheduleExceptionType type)
    {
        var exception = new ScheduleException
        {
            PractitionerId = SundayClinic.PractitionerId,
            Type = type,
            FromDate = new DateOnly(2026, 11, 30),
            ToDate = new DateOnly(2026, 12, 4),
            Reason = "Called away",
        };

        var saved = StrandingCause.Of(exception);

        (saved.EntityType, saved.EntityId).ShouldBe((nameof(ScheduleException), exception.Id));
        saved.Description.ShouldBe($"{type} 30 Nov 2026 to 04 Dec 2026");
        StrandingCause.Of(exception, withdrawn: true).Description.ShouldBe($"{type} 30 Nov 2026 to 04 Dec 2026, withdrawn");
    }

    [Fact]
    public void The_staff_telling_the_patients_of_a_doctors_extra_sessions_is_named_on_the_doctor()
    {
        var cause = StrandingCause.OfExtraSessions(SundayClinic.PractitionerId);

        (cause.EntityType, cause.EntityId, cause.Description).ShouldBe(("Practitioner", SundayClinic.PractitionerId, "extra sessions withdrawn or cut"));
    }

    [Fact]
    public void The_mark_is_a_kind_of_its_own_beside_the_reminders_and_the_notice()
    {
        Enum.GetValues<AppointmentReminder>().ShouldBe(
            [AppointmentReminder.DayBefore, AppointmentReminder.TwoHoursBefore, AppointmentReminder.DoctorUnavailable, AppointmentReminder.SessionStranded]);
        nameof(AppointmentReminder.SessionStranded).Length.ShouldBeLessThanOrEqualTo(64, "the kind is kept as its name, in 64 characters");
    }
}
