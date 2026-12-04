using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.Scheduling.Features.Appointments;
using HyFib.HealthCare360.Modules.Scheduling.Features.Waitlist;

namespace HyFib.HealthCare360.Modules.Scheduling.Services;

/// <summary>
/// What the appointment desk's lists, the calendar, the waitlist and a booking's details show of a patient whose chart the
/// user may not open (EHR-07; <see cref="PatientAccessGuard.WithheldChartsAsync"/>), as the OPD queue shows it:
/// <list type="bullet">
/// <item>a restricted (VIP) record is named by its initials, "R. K. S. (restricted)", as patient search names it, so the
/// desk can still tell two patients apart; its booking's details are not opened (<see cref="PatientAccessGuard.EnsureCanOpenAsync"/>);</item>
/// <item>a record in a sensitive category the user does not hold (HIV, mental health, MTP, sexual violence) keeps its name,
/// as on the bed board, so the patient is still booked and called.</item>
/// </list>
/// Either way the booking's own words are left out (the reason it was booked, the desk's notes, a waitlist request's
/// notes), since they often name the care. The number, the UHID, the time, the doctor and the status stay. Nothing says
/// why: the desk is not told the categories.
/// </summary>
internal static class AppointmentPrivacy
{
    /// <summary>The name a list shows: initials for a restricted record, the full name otherwise.</summary>
    public static string Name(string fullName, ChartWithholding why) =>
        why == ChartWithholding.Restricted ? PatientNames.Restricted(fullName) : fullName;

    public static AppointmentListItem Mask(AppointmentListItem item, ChartWithholding why) =>
        item with { PatientName = Name(item.PatientName, why), Reason = null };

    public static CalendarAppointment Mask(CalendarAppointment row, ChartWithholding why) =>
        row with { PatientName = Name(row.PatientName, why) };

    public static WaitlistEntryDto Mask(WaitlistEntryDto entry, ChartWithholding why) =>
        entry with { PatientName = Name(entry.PatientName, why), Notes = null };

    /// <summary>
    /// A booking whose patient's chart is closed to the user: none of its own words (the reason, the notes, why it was
    /// cancelled, the notes of the bookings it replaced), and for a restricted (VIP) patient the name by initials and the
    /// mobile number masked, as the lists show them.
    /// </summary>
    public static AppointmentDetail Withhold(AppointmentDetail detail, ChartWithholding why) => detail with
    {
        PatientName = Name(detail.PatientName, why),
        Phone = why == ChartWithholding.Restricted && detail.Phone is { } phone ? Phone.Mask(phone) : detail.Phone,
        Reason = null,
        Notes = null,
        CancelReason = null,
        History = [.. detail.History.Select(h => h with { Note = null })],
    };

    /// <summary>Each of <paramref name="rows"/> as the user may see it: masked where the patient's chart is closed to them.</summary>
    public static async Task<IReadOnlyList<T>> ForUserAsync<T>(
        PatientAccessGuard guard, IReadOnlyList<T> rows, Func<T, Guid> patientOf, Func<T, ChartWithholding, T> mask, CancellationToken ct)
    {
        var withheld = await guard.WithheldChartsAsync([.. rows.Select(patientOf).Distinct()], ct);
        return withheld.Count == 0 ? rows : [.. rows.Select(r => withheld.TryGetValue(patientOf(r), out var why) ? mask(r, why) : r)];
    }
}
