using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.OperationTheatre;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Features.Ot;

/// <summary>
/// The restricted-record rule (EHR-07) for the actions on a booking: each shows or changes the patient's surgical record, which
/// opening the booking, its anaesthesia record, operation note or recovery record already checks with the chart's rule.
/// </summary>
internal static class OtBookingAccess
{
    /// <summary>
    /// Lets the call on booking <c>{id}</c> through only for those who may open its patient's chart, as opening the booking does;
    /// a booking that is not found is left to the call itself.
    /// </summary>
    public static async ValueTask<object?> ForThoseWhoMayOpen(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (http.Request.RouteValues["id"] is string raw && Guid.TryParse(raw, out var id))
        {
            var db = http.RequestServices.GetRequiredService<HospitalDbContext>();
            var patientId = await db.Set<SurgeryBooking>().AsNoTracking().Where(b => b.Id == id).Select(b => (Guid?)b.PatientId).FirstOrDefaultAsync(http.RequestAborted);
            if (patientId is { } patient
                && await http.RequestServices.GetRequiredService<PatientAccessGuard>().EnsureCanOpenChartAsync(patient, http.RequestAborted) is { IsFailure: true } denied)
            {
                return denied.Error!.ToProblem();
            }
        }

        return await next(context);
    }
}
