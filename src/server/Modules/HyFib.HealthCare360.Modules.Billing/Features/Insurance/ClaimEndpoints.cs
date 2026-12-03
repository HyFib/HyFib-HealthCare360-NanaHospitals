using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Billing.Features.Insurance;

/// <summary>/api/v1/insurance/claims and /receivables — claims with coding, queries, settlements/deductions and ageing (INS-05..07, MB-03).</summary>
internal static class ClaimEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/insurance/claims").WithTags("Insurance - Claims");
        group.MapGet("/", List).RequirePermission(BillingPermissions.ClaimsManage);
        group.MapGet("/{id:guid}", Get).RequirePermission(BillingPermissions.ClaimsManage);
        group.MapPost("/", Create).RequirePermission(BillingPermissions.ClaimsManage).WithValidation<CreateClaimRequest>();
        group.MapPut("/{id:guid}/coding", UpdateCoding).RequirePermission(BillingPermissions.ClaimsManage).WithValidation<UpdateClaimCodingRequest>();
        group.MapPost("/{id:guid}/query", RaiseQuery).RequirePermission(BillingPermissions.ClaimsManage).WithValidation<ClaimTextRequest>();
        group.MapPost("/{id:guid}/answer", AnswerQuery).RequirePermission(BillingPermissions.ClaimsManage).WithValidation<ClaimTextRequest>();
        group.MapPost("/{id:guid}/approve", Approve).RequirePermission(BillingPermissions.ClaimsManage).WithValidation<ApproveClaimRequest>();
        group.MapPost("/{id:guid}/settle", Settle).RequirePermission(BillingPermissions.ClaimsManage).WithValidation<SettleClaimRequest>();
        group.MapPost("/{id:guid}/reject", Reject).RequirePermission(BillingPermissions.ClaimsManage).WithValidation<RejectClaimRequest>();

        app.MapGet("/api/v1/insurance/receivables/ageing", Ageing).WithTags("Insurance - Claims").RequirePermission(BillingPermissions.ClaimsManage);
    }

    private static async Task<IResult> List(
        [AsParameters] PageQuery query, ClaimStatus? status, Guid? payerId, Guid? patientId, HospitalDbContext db, PatientAccessGuard guard, TimeProvider time,
        CancellationToken ct)
    {
        var page = query.ToRequest();
        var claims = db.Set<InsuranceClaim>().AsNoTracking();
        if (status is not null)
        {
            claims = claims.Where(c => c.Status == status);
        }

        if (payerId is not null)
        {
            claims = claims.Where(c => c.PayerId == payerId);
        }

        if (patientId is not null)
        {
            claims = claims.Where(c => c.PatientId == patientId);
        }

        if (page.SearchTerm is { } term)
        {
            var number = term.ToUpperInvariant();
            claims = claims.Where(c => c.ClaimNumber == number || c.PayerClaimReference == term);
        }

        var result = await (
                from c in claims.OrderByDescending(c => c.SubmittedAt)
                join b in db.Set<Bill>() on c.BillId equals b.Id
                join p in db.Set<Payer>() on c.PayerId equals p.Id
                select new { Claim = c, b.BillNumber, PayerName = p.Name })
            .ToPagedResultAsync(page, ct);
        var patients = await PatientQueries.SummariesAsync(db, result.Items.Select(r => r.Claim.PatientId), BillingTime.Today(time), fullContacts: false, ct);

        // A restricted (VIP) patient the user may not open shows as initials, as in the bills list (R-3); the UHID stays.
        var hidden = await guard.HiddenNamesAsync(result.Items.Select(r => r.Claim.PatientId), ct);
        return TypedResults.Ok(result.Map(r =>
        {
            var c = r.Claim;
            var patient = patients.GetValueOrDefault(c.PatientId);
            var name = patient?.FullName is { } fullName && hidden.Contains(c.PatientId) ? PatientNames.Restricted(fullName) : patient?.FullName;
            return new ClaimListItem(
                c.Id, c.ClaimNumber, c.BillId, r.BillNumber, c.PatientId, patient?.Uhid, name, c.PayerId, r.PayerName, c.ClaimedAmount,
                c.ApprovedAmount, c.SettledAmount, c.DeductionAmount, c.Status, c.SubmittedAt);
        }));
    }

    private static async Task<IResult> Get(
        Guid id, HospitalDbContext db, ClaimService claims, PatientAccessGuard guard, IAuditLogger audit, TimeProvider time, CancellationToken ct)
    {
        var c = await db.Set<InsuranceClaim>().AsNoTracking().Include(x => x.Settlements).Include(x => x.Deductions).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null)
        {
            return Error.NotFound(nameof(InsuranceClaim), id).ToProblem();
        }

        var access = await guard.EnsureCanOpenAsync(c.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        var patient = (await PatientQueries.SummariesAsync(db, [c.PatientId], BillingTime.Today(time), fullContacts: false, ct)).GetValueOrDefault(c.PatientId);
        var bill = await db.Set<Bill>().Where(b => b.Id == c.BillId).Select(b => new { b.BillNumber, b.AdmissionId, b.VisitId }).FirstOrDefaultAsync(ct);
        var payerName = await db.Set<Payer>().Where(p => p.Id == c.PayerId).Select(p => p.Name).FirstOrDefaultAsync(ct);
        var verified = await claims.VerifiedCodingAsync(c.PatientId, bill?.AdmissionId, bill?.VisitId, ct);
        await audit.PatientRecordAccessedAsync(c.PatientId, $"Viewed insurance claim {c.ClaimNumber}", ct);

        return TypedResults.Ok(new ClaimDetail(
            c.Id, c.ClaimNumber, c.BillId, bill?.BillNumber, c.PatientId, patient?.Uhid, patient?.FullName, c.PayerId, payerName, c.TpaId, c.PolicyId,
            c.PreAuthorizationId, c.ClaimedAmount, c.DiagnosisCodes, c.ProcedureCodes, c.DocumentFileIds, c.Status, c.SubmittedAt, c.PayerClaimReference,
            c.QueryText, c.QueryResponse, c.ApprovedAmount, c.SettledAmount, c.DeductionAmount, c.Outstanding, c.UtrNumber, c.RejectionReason,
            c.Settlements.OrderBy(s => s.RecordedAt).Select(s => new ClaimSettlementDto(s.Id, s.Amount, s.DeductionAmount, s.UtrNumber, s.Reference, s.SettledOn, s.ReceiptId)).ToList(),
            c.Deductions.Select(d => new ClaimDeductionDto(d.Id, d.SettlementId, d.Reason, d.Amount)).ToList(),
            verified,
            c.Version,
            (await claims.WriteOffsAskedAsync([c.Id], ct)).TryGetValue(c.Id, out var asked) ? asked : null,
            await claims.WriteOffApprovalAboveAsync(c.FacilityId, ct)));
    }

    // Raising and changing a claim apply the rules of viewing it: the restricted record guard on its patient, and an entry in
    // the PHI access audit saying what was done with it.
    private static async Task<IResult> Create(
        CreateClaimRequest request, ClaimService claims, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct)
    {
        var patientId = await db.Set<Bill>().AsNoTracking().Where(b => b.Id == request.BillId).Select(b => (Guid?)b.PatientId).FirstOrDefaultAsync(ct);
        if (patientId is not { } patient)
        {
            return Error.NotFound(nameof(Bill), request.BillId).ToProblem();
        }

        var access = await guard.EnsureCanOpenAsync(patient, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        var created = await claims.CreateAsync(request, ct);
        if (created.IsFailure)
        {
            return created.Error!.ToProblem();
        }

        var number = await db.Set<InsuranceClaim>().AsNoTracking().Where(c => c.Id == created.Value).Select(c => c.ClaimNumber).FirstAsync(ct);
        await audit.PatientRecordAccessedAsync(patient, $"Raised insurance claim {number}", ct);
        return TypedResults.Created($"/api/v1/insurance/claims/{created.Value}", new { id = created.Value });
    }

    private static Task<IResult> UpdateCoding(
        Guid id, UpdateClaimCodingRequest request, ClaimService claims, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        ChangeAsync(id, "Changed the coding of", async () => Done(await claims.UpdateCodingAsync(id, request, ct)), db, guard, audit, ct);

    private static Task<IResult> RaiseQuery(
        Guid id, ClaimTextRequest request, ClaimService claims, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        ChangeAsync(id, "Recorded the payer's query on", async () => Done(await claims.RaiseQueryAsync(id, request.Text, ct)), db, guard, audit, ct);

    private static Task<IResult> AnswerQuery(
        Guid id, ClaimTextRequest request, ClaimService claims, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        ChangeAsync(id, "Answered the payer's query on", async () => Done(await claims.AnswerQueryAsync(id, request.Text, ct)), db, guard, audit, ct);

    private static Task<IResult> Approve(
        Guid id, ApproveClaimRequest request, ClaimService claims, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        ChangeAsync(id, "Recorded the payer's approval of", async () => Done(await claims.ApproveAsync(id, request.ApprovedAmount, ct)), db, guard, audit, ct);

    /// <summary>204 once posted; 202 with the approval when the deductions above the threshold wait (the money is posted).</summary>
    private static Task<IResult> Settle(
        Guid id, SettleClaimRequest request, ClaimService claims, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        ChangeAsync(id, "Recorded a settlement of", async () => Done(await claims.SettleAsync(id, request, ct)), db, guard, audit, ct);

    /// <summary>204 once rejected; 202 with the approval when the unpaid balance above the threshold waits (nothing changes).</summary>
    private static Task<IResult> Reject(
        Guid id, RejectClaimRequest request, ClaimService claims, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        ChangeAsync(id, "Recorded the payer's rejection of", async () => Done(await claims.RejectAsync(id, request, ct)), db, guard, audit, ct);

    /// <summary>
    /// Makes <paramref name="change"/> to claim <paramref name="id"/> for a user who may open its patient's record, as viewing
    /// the claim needs, and once it is made records "<paramref name="what"/> insurance claim …" in the PHI access audit.
    /// </summary>
    private static async Task<IResult> ChangeAsync(
        Guid id, string what, Func<Task<(bool Made, IResult Response)>> change, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit,
        CancellationToken ct)
    {
        var claim = await db.Set<InsuranceClaim>().AsNoTracking().Where(c => c.Id == id).Select(c => new { c.PatientId, c.ClaimNumber }).FirstOrDefaultAsync(ct);
        if (claim is null)
        {
            return Error.NotFound(nameof(InsuranceClaim), id).ToProblem();
        }

        var access = await guard.EnsureCanOpenAsync(claim.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        var (made, response) = await change();
        if (made)
        {
            await audit.PatientRecordAccessedAsync(claim.PatientId, $"{what} insurance claim {claim.ClaimNumber}", ct);
        }

        return response;
    }

    private static (bool Made, IResult Response) Done(Result result) => (result.IsSuccess, result.ToNoContent());

    private static (bool Made, IResult Response) Done(Result<ClaimWriteOffOutcome> result) => (result.IsSuccess, result.ToHttpResult(WrittenOffOrAsked));

    private static IResult WrittenOffOrAsked(ClaimWriteOffOutcome outcome) =>
        outcome.Asked is { } asked ? TypedResults.Accepted($"/api/v1/approvals/{asked.Id}", asked) : TypedResults.NoContent();

    private static async Task<IResult> Ageing(DateOnly? asOf, ClaimService claims, TimeProvider time, CancellationToken ct) =>
        TypedResults.Ok(await claims.AgeingAsync(asOf ?? BillingTime.Today(time), ct));
}
