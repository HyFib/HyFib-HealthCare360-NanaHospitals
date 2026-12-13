using HyFib.HealthCare360.Modules.Billing.Domain;

namespace HyFib.HealthCare360.Modules.Billing.Services;

/// <summary>
/// Who pays for a stay, as its documents name it (<see cref="IStayCoverSource"/>): the payer of the stay's IP account and
/// the policy and pre-authorisation its bill applies (<see cref="PayerCoverageService.ForAccountAsync"/>), so the
/// discharge summary names the approval the bill and the claim carry. Until an approval is in, the newest request sent to
/// the payer for the stay is named, without an approval reference. The TPA is the one the request went through, else the
/// policy's.
/// </summary>
internal sealed class StayCoverSource(HospitalDbContext db, PayerCoverageService coverage) : IStayCoverSource
{
    public async Task<StayCover?> FindAsync(Guid admissionId, CancellationToken cancellationToken)
    {
        var account = await db.Set<IpAccount>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .FirstOrDefaultAsync(a => a.AdmissionId == admissionId, cancellationToken);
        if (account is null)
        {
            return null;
        }

        var terms = await coverage.ForAccountAsync(account, cancellationToken);
        if (!terms.HasPayer || terms.PayerId is not { } payerId)
        {
            return null;
        }

        var policy = terms.PolicyId is { } policyId
            ? await db.Set<PatientPolicy>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == policyId, cancellationToken)
            : null;
        var approved = terms.PreAuthorizationId is { } approvedId
            ? await db.Set<PreAuthorization>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == approvedId, cancellationToken)
            : null;
        var preAuth = approved ?? await db.Set<PreAuthorization>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(p => p.AdmissionId == admissionId && p.PayerId == payerId && p.Status != PreAuthStatus.Draft && p.Status != PreAuthStatus.Rejected)
            .OrderByDescending(p => p.SubmittedAt)
            .FirstOrDefaultAsync(cancellationToken);
        var tpaId = preAuth?.TpaId ?? policy?.TpaId;
        var names = await db.Set<Payer>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter]).AsNoTracking()
            .Where(p => p.Id == payerId || p.Id == tpaId)
            .ToDictionaryAsync(p => p.Id, p => p.Name, cancellationToken);

        return new StayCover(
            names.GetValueOrDefault(payerId) ?? string.Empty,
            tpaId is { } tpa ? names.GetValueOrDefault(tpa) : null,
            policy?.PolicyNumberMasked,
            policy?.MemberId,
            preAuth?.Number,
            approved?.ApprovalReference);
    }
}
