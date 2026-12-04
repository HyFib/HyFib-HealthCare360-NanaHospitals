using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Approvals;

namespace HyFib.HealthCare360.Modules.Billing.Features.Insurance;

/// <summary>
/// /api/v1/insurance/preauths — cashless pre-authorisation: initial, queries, approval, enhancements, final (INS-04). A
/// pre-authorisation names the patient, their diagnosis and the planned procedure, so it is opened as the patient's record
/// is: a restricted (VIP) patient's only by those who may open the record (<see cref="PatientAccessGuard.EnsureCanOpenAsync"/>),
/// checked before anything is read or changed, and each look or change is recorded as access to the record. The list names a
/// restricted patient by initials to anyone else.
/// </summary>
internal static class PreAuthEndpoints
{
    private static readonly string[] Readers = [BillingPermissions.PreAuthManage, BillingPermissions.ClaimsManage, BillingPermissions.IpManage];

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/insurance/preauths").WithTags("Insurance - Pre-authorisation");
        group.MapGet("/", List).RequireAnyPermission(Readers);
        group.MapGet("/{id:guid}", Get).RequireAnyPermission(Readers);
        group.MapGet("/procedure-options", ProcedureOptions).RequirePermission(BillingPermissions.PreAuthManage);
        group.MapPost("/", Create).RequirePermission(BillingPermissions.PreAuthManage).WithValidation<SavePreAuthRequest>();
        group.MapPut("/{id:guid}", Update).RequirePermission(BillingPermissions.PreAuthManage).WithValidation<SavePreAuthRequest>().RequireVersion();
        group.MapPost("/{id:guid}/submit", Submit).RequirePermission(BillingPermissions.PreAuthManage);
        group.MapPost("/{id:guid}/query", RaiseQuery).RequirePermission(BillingPermissions.PreAuthManage).WithValidation<PreAuthTextRequest>();
        group.MapPost("/{id:guid}/answer", AnswerQuery).RequirePermission(BillingPermissions.PreAuthManage).WithValidation<PreAuthTextRequest>();
        group.MapPost("/{id:guid}/approve", Approve).RequirePermission(BillingPermissions.PreAuthManage).WithValidation<ApprovePreAuthRequest>();
        group.MapPost("/{id:guid}/reject", Reject).RequirePermission(BillingPermissions.PreAuthManage).WithValidation<RejectPreAuthRequest>();
        group.MapPost("/{id:guid}/enhancements", RequestEnhancement).RequirePermission(BillingPermissions.PreAuthManage).WithValidation<RequestEnhancementRequest>();
        group.MapPost("/{id:guid}/enhancements/{enhancementId:guid}/respond", RespondToEnhancement)
            .RequirePermission(BillingPermissions.PreAuthManage)
            .WithValidation<RespondEnhancementRequest>();
        group.MapPost("/{id:guid}/final-approval", FinalApproval).RequirePermission(BillingPermissions.PreAuthManage).WithValidation<FinalApprovalRequest>();
    }

    private static async Task<IResult> List(
        [AsParameters] PageQuery query, PreAuthStatus? status, Guid? patientId, Guid? admissionId, HospitalDbContext db, PatientAccessGuard guard, TimeProvider time,
        CancellationToken ct)
    {
        var page = query.ToRequest();
        var rows = db.Set<PreAuthorization>().AsNoTracking().Include(p => p.Enhancements).AsQueryable();
        if (status is not null)
        {
            rows = rows.Where(p => p.Status == status);
        }

        if (patientId is not null)
        {
            rows = rows.Where(p => p.PatientId == patientId);
        }

        if (admissionId is not null)
        {
            rows = rows.Where(p => p.AdmissionId == admissionId);
        }

        if (page.SearchTerm is { } term)
        {
            var number = term.ToUpperInvariant();
            rows = rows.Where(p => p.Number == number);
        }

        var result = await rows.OrderByDescending(p => p.CreatedAt).ToPagedResultAsync(page, ct);
        var patients = await PatientQueries.SummariesAsync(db, result.Items.Select(p => p.PatientId), BillingTime.Today(time), fullContacts: false, ct);
        var payerIds = result.Items.Select(p => p.PayerId).Distinct().ToList();
        var payers = await db.Set<Payer>().Where(p => payerIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name, ct);

        // A restricted (VIP) patient's name shows only to those who may open the record, as initials otherwise (R-3).
        var hidden = await guard.HiddenNamesAsync(result.Items.Select(p => p.PatientId), ct);
        return TypedResults.Ok(result.Map(p =>
        {
            var patient = patients.GetValueOrDefault(p.PatientId);
            var name = patient?.FullName is { } fullName && hidden.Contains(p.PatientId) ? PatientNames.Restricted(fullName) : patient?.FullName;
            return new PreAuthListItem(
                p.Id, p.Number, p.PatientId, patient?.Uhid, name, p.AdmissionId, p.PayerId, payers.GetValueOrDefault(p.PayerId), p.RequestedAmount,
                p.EffectiveApprovedAmount, p.Status, p.CreatedAt, p.SubmittedAt);
        }));
    }

    private static async Task<IResult> Get(
        Guid id, HospitalDbContext db, PreAuthService preAuths, PatientAccessGuard guard, IAuditLogger audit, TimeProvider time, CancellationToken ct)
    {
        var p = await db.Set<PreAuthorization>().AsNoTracking().Include(x => x.Enhancements).Include(x => x.Procedures)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null)
        {
            return Error.NotFound(nameof(PreAuthorization), id).ToProblem();
        }

        var access = await guard.EnsureCanOpenAsync(p.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        var patient = (await PatientQueries.SummariesAsync(db, [p.PatientId], BillingTime.Today(time), fullContacts: false, ct)).GetValueOrDefault(p.PatientId);
        var payerIds = new List<Guid> { p.PayerId };
        if (p.TpaId is { } tpaId)
        {
            payerIds.Add(tpaId);
        }

        var names = await db.Set<Payer>().Where(x => payerIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var masked = await db.Set<PatientPolicy>().Where(x => x.Id == p.PolicyId).Select(x => x.PolicyNumberMasked).FirstOrDefaultAsync(ct);
        await audit.PatientRecordAccessedAsync(p.PatientId, $"Viewed pre-authorisation {p.Number}", ct);

        return TypedResults.Ok(new PreAuthDetail(
            p.Id, p.Number, p.PatientId, patient?.Uhid, patient?.FullName, p.AdmissionId, p.VisitId, p.PolicyId, masked, p.PayerId, names.GetValueOrDefault(p.PayerId),
            p.TpaId, p.TpaId is { } tpa ? names.GetValueOrDefault(tpa) : null, p.RequestedAmount, p.DiagnosisCodes,
            p.Procedures.OrderBy(l => l.LineNumber).Select(l => new PreAuthProcedureDto(l.System, l.Code, l.Name, l.Quantity, l.Amount)).ToList(),
            p.LegacyProcedureText, p.ClinicalSummary,
            p.ExpectedStayDays, p.DocumentFileIds, p.Status, p.ApprovedAmount, p.ApprovalReference, p.FinalApprovedAmount, p.EffectiveApprovedAmount,
            p.QueryText, p.QueryResponse, p.RejectionReason, p.SubmittedAt, p.ApprovedAt, p.RejectedAt,
            p.Enhancements.OrderBy(e => e.RequestedAt)
                .Select(e => new EnhancementDto(e.Id, e.RequestedAmount, e.Reason, e.Status, e.ApprovedAmount, e.Reference, e.RequestedAt, e.RespondedAt))
                .ToList(),
            p.Version,
            (await preAuths.AmountsAskedAsync([p.Id], ct)).TryGetValue(p.Id, out var asked) ? asked : null));
    }

    /// <summary>Procedures to code a planned procedure with: <c>system</c> Hbp (PM-JAY's HBP master) or Icd10Pcs, by code or name.</summary>
    private static async Task<IResult> ProcedureOptions(PreAuthProcedureSystem? system, string? search, PreAuthService preAuths, CancellationToken ct) =>
        TypedResults.Ok(await preAuths.ProcedureOptionsAsync(system ?? PreAuthProcedureSystem.Hbp, search is { Length: > 100 } ? search[..100] : search, ct));

    private static async Task<IResult> Create(
        SavePreAuthRequest request, PreAuthService preAuths, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct)
    {
        // The policy names the patient; a policy not found is left to the service to say.
        var patientId = await db.Set<PatientPolicy>().Where(x => x.Id == request.PolicyId).Select(x => (Guid?)x.PatientId).FirstOrDefaultAsync(ct);
        return await GuardedAsync(patientId, "Asked for a pre-authorisation", async () =>
        {
            var created = await preAuths.CreateAsync(request, ct);
            return created.IsSuccess ? TypedResults.Created($"/api/v1/insurance/preauths/{created.Value}", new { id = created.Value }) : created.Error!.ToProblem();
        }, guard, audit, ct);
    }

    private static async Task<IResult> Update(
        Guid id, SavePreAuthRequest request, PreAuthService preAuths, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        await OnPreAuthAsync(id, "Changed pre-authorisation", async () => (await preAuths.UpdateAsync(id, request, ct)).ToNoContent(), db, guard, audit, ct);

    private static async Task<IResult> Submit(Guid id, PreAuthService preAuths, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        await OnPreAuthAsync(id, "Submitted pre-authorisation", async () => (await preAuths.SubmitAsync(id, ct)).ToNoContent(), db, guard, audit, ct);

    private static async Task<IResult> RaiseQuery(
        Guid id, PreAuthTextRequest request, PreAuthService preAuths, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        await OnPreAuthAsync(
            id, "Recorded the insurer's query on pre-authorisation", async () => (await preAuths.RaiseQueryAsync(id, request.Text, ct)).ToNoContent(), db, guard, audit, ct);

    private static async Task<IResult> AnswerQuery(
        Guid id, PreAuthTextRequest request, PreAuthService preAuths, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        await OnPreAuthAsync(
            id, "Answered the insurer's query on pre-authorisation", async () => (await preAuths.AnswerQueryAsync(id, request.Text, ct)).ToNoContent(), db, guard, audit, ct);

    /// <summary>202: the amount waits for a second insurance desk user (MAKER-CHECKER.md, slice 12).</summary>
    private static async Task<IResult> Approve(
        Guid id, ApprovePreAuthRequest request, PreAuthService preAuths, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        await OnPreAuthAsync(
            id, "Recorded the insurer's approval of pre-authorisation", async () => (await preAuths.ApproveAsync(id, request, ct)).ToHttpResult(Asked), db, guard, audit, ct);

    private static async Task<IResult> Reject(
        Guid id, RejectPreAuthRequest request, PreAuthService preAuths, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        await OnPreAuthAsync(
            id, "Recorded the insurer's rejection of pre-authorisation", async () => (await preAuths.RejectAsync(id, request.Reason, ct)).ToNoContent(), db, guard, audit, ct);

    private static async Task<IResult> RequestEnhancement(
        Guid id, RequestEnhancementRequest request, PreAuthService preAuths, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        await OnPreAuthAsync(
            id, "Asked for an enhancement of pre-authorisation", async () => (await preAuths.RequestEnhancementAsync(id, request, ct)).ToNoContent(), db, guard, audit, ct);

    /// <summary>204 for a refusal (recorded at once); 202 for an approved enhancement, which waits for a second insurance desk user.</summary>
    private static async Task<IResult> RespondToEnhancement(
        Guid id, Guid enhancementId, RespondEnhancementRequest request, PreAuthService preAuths, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit,
        CancellationToken ct) =>
        await OnPreAuthAsync(
            id,
            "Recorded the insurer's answer to an enhancement of pre-authorisation",
            async () => (await preAuths.RespondToEnhancementAsync(id, enhancementId, request, ct)).ToHttpResult(asked => asked is null ? TypedResults.NoContent() : Asked(asked)),
            db,
            guard,
            audit,
            ct);

    /// <summary>202: the final approval waits for a second insurance desk user.</summary>
    private static async Task<IResult> FinalApproval(
        Guid id, FinalApprovalRequest request, PreAuthService preAuths, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        await OnPreAuthAsync(
            id, "Recorded the final approval of pre-authorisation", async () => (await preAuths.RecordFinalApprovalAsync(id, request, ct)).ToHttpResult(Asked), db, guard, audit, ct);

    /// <summary>An action on a pre-authorisation, for a user who may open its patient's record; a pre-authorisation not found is left to the service to say.</summary>
    private static async Task<IResult> OnPreAuthAsync(
        Guid id, string what, Func<Task<IResult>> act, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct)
    {
        var preAuth = await db.Set<PreAuthorization>().AsNoTracking().Where(x => x.Id == id).Select(x => new { x.PatientId, x.Number }).FirstOrDefaultAsync(ct);
        return await GuardedAsync(preAuth?.PatientId, preAuth is null ? what : $"{what} {preAuth.Number}", act, guard, audit, ct);
    }

    /// <summary>Acts only if the user may open the patient's record, and records a successful action as access to it.</summary>
    private static async Task<IResult> GuardedAsync(
        Guid? patientId, string what, Func<Task<IResult>> act, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct)
    {
        if (patientId is { } known)
        {
            var access = await guard.EnsureCanOpenAsync(known, ct);
            if (access.IsFailure)
            {
                return access.Error!.ToProblem();
            }
        }

        var result = await act();
        if (patientId is { } acted && result is IStatusCodeHttpResult { StatusCode: >= 200 and < 300 })
        {
            await audit.PatientRecordAccessedAsync(acted, what, ct);
        }

        return result;
    }

    private static IResult Asked(ApprovalRequestDto asked) => TypedResults.Accepted($"/api/v1/approvals/{asked.Id}", asked);
}
