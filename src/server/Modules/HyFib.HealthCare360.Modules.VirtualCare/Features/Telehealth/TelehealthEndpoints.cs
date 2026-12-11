using HyFib.HealthCare360.Modules.Patients;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Modules.VirtualCare.Domain;
using HyFib.HealthCare360.Modules.VirtualCare.Hubs;
using HyFib.HealthCare360.Modules.VirtualCare.Services;

namespace HyFib.HealthCare360.Modules.VirtualCare.Features.Telehealth;

/// <summary>
/// /api/v1/telehealth — the doctor's and front desk's view of video consultations (TEL-01..06). While video consultations
/// are switched off every endpoint answers 503 <c>feature.disabled</c>, except ending and cancelling: a call already in
/// progress can still be closed, and a booked one called off.
/// </summary>
internal static class TelehealthEndpoints
{
    private const int MaxDays = 31;

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/telehealth").WithTags("Telehealth");
        group.MapPost("/sessions/{id:guid}/end", End).RequirePermission(VirtualCarePermissions.TelehealthConsult).WithValidation<EndTelehealthSessionRequest>();
        group.MapPost("/sessions/{id:guid}/cancel", Cancel).RequirePermission(VirtualCarePermissions.TelehealthManage).WithValidation<CancelTelehealthSessionRequest>();

        var video = group.MapGroup(string.Empty).RequireFeature(FeatureKeys.Telehealth);
        // Staff only: patients get the ICE servers of their own consultation from the portal's join endpoint.
        video.MapGet("/config", Config).RequirePermission(VirtualCarePermissions.TelehealthRead);
        video.MapGet("/sessions", List).RequirePermission(VirtualCarePermissions.TelehealthRead);
        video.MapGet("/sessions/{id:guid}", Get).RequirePermission(VirtualCarePermissions.TelehealthRead);
        video.MapPost("/sessions", Create).RequirePermission(VirtualCarePermissions.TelehealthManage).WithValidation<CreateTelehealthSessionRequest>();
        video.MapPost("/sessions/{id:guid}/start", Start).RequirePermission(VirtualCarePermissions.TelehealthConsult);
        video.MapPost("/sessions/{id:guid}/resend-link", ResendLink).RequirePermission(VirtualCarePermissions.TelehealthManage);
        video.MapPost("/sessions/{id:guid}/recording-consent", RecordConsent).RequirePermission(VirtualCarePermissions.TelehealthConsult)
            .WithValidation<RecordingConsentRequest>();
        video.MapPost("/sessions/{id:guid}/telehealth-consent", RecordTelehealthConsent).RequirePermission(VirtualCarePermissions.TelehealthConsult)
            .WithValidation<TelehealthConsentRequest>();
        video.MapGet("/sessions/{id:guid}/messages", Messages).RequirePermission(VirtualCarePermissions.TelehealthRead);
        video.MapPost("/sessions/{id:guid}/messages", PostMessage).RequirePermission(VirtualCarePermissions.TelehealthConsult).WithValidation<PostTelehealthMessageRequest>();
    }

    /// <summary>ICE servers (STUN/TURN) and call settings (TEL-06).</summary>
    private static async Task<IResult> Config(VirtualCareSettings settings, ICurrentUser user, CancellationToken ct)
    {
        var iceServers = await settings.IceServersAsync(user.FacilityId, ct);
        var earlyJoin = await settings.EarlyJoinAsync(user.FacilityId, ct);
        return TypedResults.Ok(new TelehealthConfig(iceServers.Select(IceServerDto.From).ToList(), (int)earlyJoin.TotalMinutes, TelehealthHub.Path));
    }

    /// <summary>
    /// A doctor's (or the facility's) consultations for a day or range; <c>mine=true</c> lists the signed-in doctor's own. A
    /// patient whose chart the user may not open is shown as the doctor's worklist shows them (<see cref="WorkListPrivacy"/>).
    /// </summary>
    private static async Task<IResult> List(
        DateOnly? date,
        DateOnly? to,
        Guid? practitionerId,
        TelehealthStatus? status,
        bool? mine,
        HospitalDbContext db,
        PatientAccessGuard guard,
        ICurrentUser user,
        TimeProvider time,
        CancellationToken ct)
    {
        var from = date ?? time.Today();
        var until = to ?? from;
        if (until < from || until.DayNumber - from.DayNumber >= MaxDays)
        {
            return Error.Field("to", $"Choose a range of 1 to {MaxDays} days.").ToProblem();
        }

        var calendar = HospitalCalendar.India;
        var start = calendar.StartOfDay(from);
        var end = calendar.StartOfDay(until.AddDays(1));
        var sessions = db.Set<TelehealthSession>().AsNoTracking().Where(s => s.ScheduledStartAt >= start && s.ScheduledStartAt < end);

        var doctor = practitionerId ?? (mine == true ? user.PractitionerId : null);
        if (doctor is not null)
        {
            sessions = sessions.Where(s => s.PractitionerId == doctor);
        }

        if (status is not null)
        {
            sessions = sessions.Where(s => s.Status == status);
        }

        var rows = await TelehealthQueries.ListAsync(db, sessions, time.Today(), ct);
        var withheld = await guard.WithheldChartsAsync([.. rows.Select(r => r.PatientId).Distinct()], ct);
        return TypedResults.Ok(rows.Select(r => withheld.TryGetValue(r.PatientId, out var why) ? WorkListPrivacy.Mask(r, why) : r).ToList());
    }

    private static async Task<IResult> Get(Guid id, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, TimeProvider time, CancellationToken ct)
    {
        var detail = await TelehealthQueries.DetailAsync(db, id, time.Today(), ct);
        if (detail is null)
        {
            return Error.NotFound(nameof(TelehealthSession), id).ToProblem();
        }

        var access = await guard.EnsureCanOpenChartAsync(detail.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        await audit.PatientRecordAccessedAsync(detail.PatientId, "Viewed a telehealth consultation", ct);
        return TypedResults.Ok(detail);
    }

    private static async Task<IResult> Create(CreateTelehealthSessionRequest request, TelehealthSessionService sessions, CancellationToken ct) =>
        (await sessions.CreateAsync(request, ct)).ToCreated(link => $"/api/v1/telehealth/sessions/{link.SessionId}");

    /// <summary>
    /// Starts the consultation (creates the telehealth visit for EMR notes and e-prescriptions). Only a doctor who may open
    /// the patient's chart may: one who may not could neither join the call (<see cref="TelehealthHub.JoinAsClinician"/>)
    /// nor write its notes, so nothing is started, and the refusal names no category.
    /// </summary>
    private static async Task<IResult> Start(Guid id, TelehealthSessionService sessions, HospitalDbContext db, PatientAccessGuard guard, TimeProvider time, CancellationToken ct)
    {
        var patientId = await db.Set<TelehealthSession>().Where(s => s.Id == id).Select(s => (Guid?)s.PatientId).FirstOrDefaultAsync(ct);
        if (patientId is null)
        {
            return Error.NotFound(nameof(TelehealthSession), id).ToProblem();
        }

        var access = await guard.EnsureCanOpenDocumentsAsync(patientId.Value, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        return await DetailResultAsync(await sessions.StartAsync(id, ct), db, guard, time, ct);
    }

    private static async Task<IResult> End(
        Guid id, EndTelehealthSessionRequest request, TelehealthSessionService sessions, HospitalDbContext db, PatientAccessGuard guard, TimeProvider time, CancellationToken ct) =>
        await DetailResultAsync(await sessions.EndAsync(id, request.QualityNotes, ct), db, guard, time, ct);

    private static async Task<IResult> Cancel(
        Guid id, CancelTelehealthSessionRequest request, TelehealthSessionService sessions, HospitalDbContext db, PatientAccessGuard guard, TimeProvider time, CancellationToken ct) =>
        await DetailResultAsync(await sessions.CancelAsync(id, request.Reason, ct), db, guard, time, ct);

    private static async Task<IResult> ResendLink(Guid id, TelehealthSessionService sessions, CancellationToken ct) =>
        (await sessions.ResendLinkAsync(id, ct)).ToOk();

    /// <summary>The patient's answer to being recorded is the consultation's content: whoever records it may open the patient's chart (EHR-07), as <see cref="Get"/>.</summary>
    private static async Task<IResult> RecordConsent(
        Guid id, RecordingConsentRequest request, TelehealthSessionService sessions, HospitalDbContext db, PatientAccessGuard guard, CancellationToken ct)
    {
        if (await RefusedAsync(id, db, guard, ct) is { } refused)
        {
            return refused;
        }

        return (await sessions.RecordConsentAsync(id, request.Granted, request.Statement, ct)).ToNoContent();
    }

    /// <summary>The patient's consent to be seen by video, given by voice at the start of the call; the session comes back with it.</summary>
    private static async Task<IResult> RecordTelehealthConsent(
        Guid id, TelehealthConsentRequest request, TelehealthSessionService sessions, HospitalDbContext db, PatientAccessGuard guard, TimeProvider time,
        CancellationToken ct)
    {
        var patientId = await db.Set<TelehealthSession>().Where(s => s.Id == id).Select(s => (Guid?)s.PatientId).FirstOrDefaultAsync(ct);
        if (patientId is null)
        {
            return Error.NotFound(nameof(TelehealthSession), id).ToProblem();
        }

        var access = await guard.EnsureCanOpenChartAsync(patientId.Value, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        return await DetailResultAsync(await sessions.RecordTelehealthConsentAsync(id, request.Notes, ct), db, guard, time, ct);
    }

    private static async Task<IResult> Messages(Guid id, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct)
    {
        var patientId = await db.Set<TelehealthSession>().Where(s => s.Id == id).Select(s => (Guid?)s.PatientId).FirstOrDefaultAsync(ct);
        if (patientId is null)
        {
            return Error.NotFound(nameof(TelehealthSession), id).ToProblem();
        }

        var access = await guard.EnsureCanOpenChartAsync(patientId.Value, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        await audit.PatientRecordAccessedAsync(patientId.Value, "Viewed telehealth chat", ct);
        return TypedResults.Ok(await TelehealthQueries.MessagesAsync(db, id, ct));
    }

    /// <summary>The call's chat is the consultation's content: it is posted by whoever may open the patient's chart (EHR-07), as <see cref="Messages"/> reads it.</summary>
    private static async Task<IResult> PostMessage(
        Guid id, PostTelehealthMessageRequest request, TelehealthSessionService sessions, HospitalDbContext db, PatientAccessGuard guard, CancellationToken ct)
    {
        if (await RefusedAsync(id, db, guard, ct) is { } refused)
        {
            return refused;
        }

        return (await sessions.PostMessageAsync(id, request.Text, ct)).ToCreated(m => $"/api/v1/telehealth/sessions/{id}/messages");
    }

    /// <summary>Null when the user may open the chart of the session's patient; else the answer to give (not found, or 403 <c>patient.restricted</c>).</summary>
    private static async Task<IResult?> RefusedAsync(Guid id, HospitalDbContext db, PatientAccessGuard guard, CancellationToken ct)
    {
        var patientId = await db.Set<TelehealthSession>().Where(s => s.Id == id).Select(s => (Guid?)s.PatientId).FirstOrDefaultAsync(ct);
        if (patientId is null)
        {
            return Error.NotFound(nameof(TelehealthSession), id).ToProblem();
        }

        var access = await guard.EnsureCanOpenChartAsync(patientId.Value, ct);
        return access.IsFailure ? access.Error!.ToProblem() : null;
    }

    /// <summary>
    /// The consultation as it is after a change, for whoever may open the patient's chart, as <see cref="Get"/> shows it.
    /// Anyone else (the front desk cancelling a restricted patient's consultation from the list, a doctor ending one after
    /// their break-the-glass ran out) is answered 204: the change is made, and the consultation's details (the patient, who
    /// joined) are not shown.
    /// </summary>
    private static async Task<IResult> DetailResultAsync(Result<TelehealthSession> result, HospitalDbContext db, PatientAccessGuard guard, TimeProvider time, CancellationToken ct)
    {
        if (result.IsFailure)
        {
            return result.Error!.ToProblem();
        }

        if ((await guard.WithheldChartsAsync([result.Value.PatientId], ct)).Count > 0)
        {
            return TypedResults.NoContent();
        }

        var detail = await TelehealthQueries.DetailAsync(db, result.Value.Id, time.Today(), ct);
        return detail is null ? Error.NotFound(nameof(TelehealthSession), result.Value.Id).ToProblem() : TypedResults.Ok(detail);
    }
}
