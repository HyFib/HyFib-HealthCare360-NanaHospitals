using HyFib.HealthCare360.Modules.Inpatient.Services;
using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Inpatient.Features.EarlyWarning;

/// <summary>/api/v1/nursing — early-warning escalations (NEWS2, PEWS, MEWS): the ward's open list, a stay's history, the response.</summary>
internal static class EarlyWarningEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/nursing").WithTags("Nursing");

        // A patient whose chart the user may not open is listed by UHID, bed, score and level, without the summary (it names
        // vital signs) and the response (WardPrivacy).
        group.MapGet("/escalations", async (Guid? wardId, bool? openOnly, EarlyWarningService service, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
            {
                var escalations = await service.ForWardAsync(wardId, openOnly ?? true, ct);
                var patients = escalations.Select(e => e.PatientId).Distinct().ToList();
                var withheld = await guard.WithheldChartsAsync(patients, ct);
                await audit.WriteAsync(WardPrivacy.Viewed("ward.escalations.viewed", "Viewed the ward's early-warning escalations", "Ward", wardId, patients, withheld),
                    ct);
                return TypedResults.Ok(escalations
                    .Select(e => withheld.ContainsKey(e.PatientId) ? e with { Summary = string.Empty, Response = null, Withheld = true } : e)
                    .ToList());
            })
            .RequireAnyPermission(InpatientPermissions.NursingChart, InpatientPermissions.NursingInCharge);

        group.MapGet("/admissions/{admissionId:guid}/escalations", async (Guid admissionId, AdmissionAccess admissions, EarlyWarningService service, CancellationToken ct) =>
            {
                var access = await admissions.OpenForReadAsync(admissionId, "Viewed early-warning escalations", ct);
                return access.IsFailure ? access.Error!.ToProblem() : TypedResults.Ok(await service.ForAdmissionAsync(admissionId, ct));
            })
            .RequireAnyPermission(InpatientPermissions.NursingChart, InpatientPermissions.NursingInCharge);

        group.MapPost("/escalations/{id:guid}/respond", async (Guid id, RespondToEscalationRequest request, EarlyWarningService service, CancellationToken ct) =>
                (await service.RespondAsync(id, request, ct)).ToOk())
            .RequireAnyPermission(InpatientPermissions.NursingChart, InpatientPermissions.NursingInCharge)
            .WithValidation<RespondToEscalationRequest>();
    }
}
