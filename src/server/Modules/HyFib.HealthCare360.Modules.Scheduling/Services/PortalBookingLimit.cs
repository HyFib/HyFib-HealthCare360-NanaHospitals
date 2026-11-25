using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Features.Portal;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace HyFib.HealthCare360.Modules.Scheduling.Services;

/// <summary>A portal account's limit of upcoming bookings, and the lock its bookings take turns under.</summary>
internal static class PortalBookingLimit
{
    /// <summary>
    /// Books within the portal account's limit of upcoming bookings (for the patient and their family together, in every
    /// facility): refused with <see cref="PortalAppointmentEndpoints.UpcomingLimitCode"/> when it holds the limit already. The account's bookings take
    /// turns under a lock on it, held on this connection from the count to the booking made, so two made at once (another tab,
    /// another phone, the desk booking its waitlist entry) cannot both pass the count. <paramref name="refusal"/> is the
    /// refusal, worded for who is booking, with <see cref="PortalAppointmentEndpoints.UpcomingLimitCode"/>.
    /// </summary>
    internal static async Task<Result<Appointment>> BookWithinAsync(
        HospitalDbContext db, SchedulingSettings settings, TimeProvider time, Guid? account, Func<Task<Result<Appointment>>> book,
        Func<int, Error> refusal, CancellationToken ct)
    {
        var limit = await settings.PortalUpcomingLimitAsync(ct);
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_lock(hashtextextended({"portal.bookings:" + account}, 0))", ct);
            try
            {
                var now = time.GetUtcNow();
                var upcoming = await db.Set<Appointment>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                    .CountAsync(a => a.BookedByUserId == account && a.Channel == AppointmentChannel.Portal && a.StartsAt > now
                                     && (a.Status == AppointmentStatus.Booked || a.Status == AppointmentStatus.Confirmed), ct);
                return upcoming >= limit ? refusal(upcoming) : await book();
            }
            finally
            {
                await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_unlock(hashtextextended({"portal.bookings:" + account}, 0))", CancellationToken.None);
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }
}
