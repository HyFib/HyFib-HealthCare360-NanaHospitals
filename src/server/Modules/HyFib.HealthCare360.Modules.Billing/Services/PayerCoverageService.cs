using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Patients.Domain;

namespace HyFib.HealthCare360.Modules.Billing.Services;

/// <summary>
/// Works out the payer terms of a bill (IPB-06, INS): tariff plan, the patient's valid policy, co-pay, the approved
/// pre-authorisation that caps the payer share, and which services the payer never pays for. The policy and the
/// pre-authorisation are the bill's payer's own: a stay or visit that moved to another payer keeps the earlier payer's
/// approval on record, but it neither caps nor names the new payer's share, and a claim never carries it. Among the
/// payer's approvals the one under the stay's own policy comes first; one under another policy of the patient with the
/// same payer (a renewal, a second policy) still applies, under its own policy, as an insurer pays nothing without one.
/// </summary>
public sealed class PayerCoverageService(HospitalDbContext db, TariffService tariffs, TimeProvider time)
{
    /// <summary>
    /// The policy of the approval that applies to the stay when it is not the stay's own (the stay names another policy of
    /// the same payer that has no approval): the running bill says so, so the desk can link the stay to it. Null otherwise.
    /// </summary>
    public static Guid? OtherPolicyPreAuth(Guid? stayPolicyId, BillPayerTerms terms) =>
        terms.PreAuthorizationId is not null && stayPolicyId is { } own && terms.PolicyId is { } applied && applied != own ? applied : null;

    public Task<BillPayerTerms> ForVisitAsync(Visit visit, CancellationToken ct) =>
        BuildAsync(visit.PayerType, visit.PayerId, null, null, visit.PatientId, null, visit.Id, visit.FacilityId, ct);

    public Task<BillPayerTerms> ForAccountAsync(IpAccount account, CancellationToken ct) =>
        BuildAsync(account.PayerType, account.PayerId, account.TariffPlanId, account.PolicyId, account.PatientId, account.AdmissionId, null, account.FacilityId, ct);

    public async Task<BillPayerTerms> SelfPayAsync(Guid facilityId, CancellationToken ct) =>
        BillPayerTerms.SelfPay(PayerType.Self, (await tariffs.ResolvePlanAsync(PayerType.Self, null, facilityId, ct))?.Id);

    /// <summary>Predicate telling whether a service is non-payable for the payer (IRDAI non-payables).</summary>
    public async Task<Func<Guid, ServiceCategory, bool>> NonPayableMatcherAsync(Guid? payerId, CancellationToken ct)
    {
        if (payerId is null)
        {
            return static (_, _) => false;
        }

        var rules = await db.Set<NonPayableItem>().AsNoTracking().Where(n => n.PayerId == null || n.PayerId == payerId).ToListAsync(ct);
        return (serviceItemId, category) => rules.Any(r => r.Matches(payerId, serviceItemId, category));
    }

    private async Task<BillPayerTerms> BuildAsync(
        PayerType payerType, Guid? payerId, Guid? planId, Guid? policyId, Guid patientId, Guid? admissionId, Guid? visitId, Guid facilityId, CancellationToken ct)
    {
        planId ??= (await tariffs.ResolvePlanAsync(payerType, payerId, facilityId, ct))?.Id;
        var terms = new BillPayerTerms(payerType, payerId, planId, null, null, 0m, null);
        if (!terms.HasPayer)
        {
            return terms;
        }

        var today = BillingTime.Today(time);
        var defaultCoPay = await db.Set<Payer>().Where(p => p.Id == payerId).Select(p => (decimal?)p.DefaultCoPayPercent).FirstOrDefaultAsync(ct);

        // This payer's approvals for the stay or visit, newest first: an approval the stay's earlier insurer gave stays on
        // record, but it is not this payer's, so it neither caps its share nor goes on its bill or claim.
        var preAuths = admissionId is null && visitId is null
            ? new List<PreAuthorization>()
            : await db.Set<PreAuthorization>().AsNoTracking().Include(p => p.Enhancements)
                .Where(p => (admissionId != null && p.AdmissionId == admissionId) || (visitId != null && p.VisitId == visitId))
                .Where(p => p.PayerId == payerId)
                .Where(p => p.Status == PreAuthStatus.Approved || p.Status == PreAuthStatus.PartiallyApproved)
                .OrderByDescending(p => p.ApprovedAt)
                .ToListAsync(ct);

        // The stay's own policy when it is the patient's with this payer; else (none named, or one of a payer the stay has
        // since left) the policy of this payer's newest approval for the stay; else the patient's policy with the payer
        // valid today.
        var stayPolicy = policyId is { } id
            ? await db.Set<PatientPolicy>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == id && p.PatientId == patientId && p.PayerId == payerId, ct)
            : null;
        var approvedPolicyId = stayPolicy is null ? preAuths.FirstOrDefault()?.PolicyId : null;
        var policy = stayPolicy
            ?? (approvedPolicyId is { } approvedUnder
                ? await db.Set<PatientPolicy>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == approvedUnder && p.PatientId == patientId, ct)
                : null)
            ?? await db.Set<PatientPolicy>().AsNoTracking()
                .Where(p => p.PatientId == patientId && p.PayerId == payerId && p.IsActive && p.ValidFrom <= today && p.ValidTo >= today)
                .OrderByDescending(p => p.ValidTo)
                .FirstOrDefaultAsync(ct);

        // The approval under the bill's policy; failing one, this payer's newest under another policy of the patient (two
        // policies with one insurer, or a policy renewed during the stay): it is applied, under its own policy, which the bill
        // and a claim then name, and the running bill says so (OtherPolicyPreAuth).
        var preAuth = preAuths.FirstOrDefault(p => p.PolicyId == policy?.Id) ?? preAuths.FirstOrDefault();
        if (preAuth is not null && policy?.Id != preAuth.PolicyId)
        {
            policy = await db.Set<PatientPolicy>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == preAuth.PolicyId && p.PatientId == patientId, ct) ?? policy;
        }

        return terms with
        {
            PolicyId = policy?.Id,
            PreAuthorizationId = preAuth?.Id,
            CoPayPercent = policy?.CoPayPercent ?? defaultCoPay ?? 0m,
            CoverageLimit = PayerCoverage.CoverageLimit(payerType, preAuth?.EffectiveApprovedAmount),
        };
    }
}
