using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Billing.Features.Charges;

/// <summary>
/// /api/v1/billing/charges — captured services (MB-01): browse, manual charge, cancel an unbilled charge. A patient's
/// charges name the services they had and the doctors who gave them, so they are opened as the patient's bills are: a
/// restricted (VIP) patient's only by those who may open the record (<see cref="PatientAccessGuard.EnsureCanOpenAsync"/>),
/// and each look at them is recorded as access to the record.
/// </summary>
internal static class ChargeEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/billing/charges").WithTags("Billing - Charges");

        group.MapGet("/", List).RequireAnyPermission(BillingPermissions.ChargesRead, BillingPermissions.OpCreate, BillingPermissions.IpManage);
        group.MapGet("/{id:guid}", Get).RequireAnyPermission(BillingPermissions.ChargesRead, BillingPermissions.OpCreate, BillingPermissions.IpManage);
        group.MapPost("/", Post).RequirePermission(BillingPermissions.ChargesManage).WithValidation<PostChargeRequest>();
        // Cancelled at once (204), or, for an OT, procedure, implant or bed-day charge or one above the hospital's amount,
        // asked for (202) and cancelled when someone else who approves discounts approves (billing.charge_cancel).
        group.MapPost("/{id:guid}/cancel", Cancel).RequirePermission(BillingPermissions.ChargesManage).WithValidation<CancelChargeRequest>();
    }

    private static async Task<IResult> List(
        [AsParameters] PageQuery query,
        Guid? patientId,
        Guid? visitId,
        Guid? admissionId,
        ChargeStatus? status,
        bool? unbilledOnly,
        HospitalDbContext db,
        ChargeService service,
        PatientAccessGuard guard,
        IAuditLogger audit,
        CancellationToken ct)
    {
        if (patientId is null && visitId is null && admissionId is null)
        {
            return Error.Field("patientId", "Filter by patient, visit or admission.").ToProblem();
        }

        // The patient the filters name (the visit's, the stay's) is checked before anything of theirs is read.
        var named = await NamedPatientsAsync(db, patientId, visitId, admissionId, ct);
        if (await RefusedAsync(guard, named, ct) is { } refused)
        {
            return refused;
        }

        var page = query.ToRequest();
        var charges = db.Set<Charge>().AsNoTracking();
        if (patientId is not null)
        {
            charges = charges.Where(c => c.PatientId == patientId);
        }

        if (visitId is not null)
        {
            charges = charges.Where(c => c.VisitId == visitId);
        }

        if (admissionId is not null)
        {
            charges = charges.Where(c => c.AdmissionId == admissionId);
        }

        if (status is not null)
        {
            charges = charges.Where(c => c.Status == status);
        }

        if (unbilledOnly == true)
        {
            charges = charges.Where(c => c.Status == ChargeStatus.Unbilled && c.BillId == null);
        }

        var result = await (
                from c in charges.OrderByDescending(c => c.ServiceDate)
                join p in db.Set<Practitioner>() on c.PractitionerId equals (Guid?)p.Id into doctors
                from p in doctors.DefaultIfEmpty()
                select new { Charge = c, PractitionerName = p == null ? null : p.DisplayName })
            .ToPagedResultAsync(page, ct);

        // Whoever else's charges the page holds (none, as the filters name one patient) is checked the same way.
        var shown = result.Items.Select(r => r.Charge.PatientId).Distinct().ToList();
        if (await RefusedAsync(guard, shown.Except(named).ToList(), ct) is { } other)
        {
            return other;
        }

        foreach (var shownPatient in named.Union(shown))
        {
            await audit.PatientRecordAccessedAsync(shownPatient, "Viewed the patient's charges", ct);
        }

        var asked = await service.CancellationsAskedAsync(result.Items.Select(r => r.Charge.Id).ToList(), ct);
        var approvalAbove = new Dictionary<Guid, decimal>();
        foreach (var facilityId in result.Items.Select(r => r.Charge.FacilityId).Distinct())
        {
            approvalAbove[facilityId] = await service.CancelApprovalAboveAsync(facilityId, ct);
        }

        return TypedResults.Ok(result.Map(r => ChargeService.ToDto(r.Charge, r.PractitionerName) with
        {
            CancelNeedsApproval = ChargeService.CancelNeedsApproval(r.Charge, approvalAbove[r.Charge.FacilityId]),
            CancellationAskedAt = asked.TryGetValue(r.Charge.Id, out var at) ? at : null,
        }));
    }

    private static async Task<IResult> Get(Guid id, HospitalDbContext db, ChargeService service, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct)
    {
        var charge = await db.Set<Charge>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
        if (charge is null)
        {
            return Error.NotFound(nameof(Charge), id).ToProblem();
        }

        var access = await guard.EnsureCanOpenAsync(charge.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        var doctor = charge.PractitionerId is { } pid ? await db.Set<Practitioner>().Where(p => p.Id == pid).Select(p => p.DisplayName).FirstOrDefaultAsync(ct) : null;
        var asked = await service.CancellationsAskedAsync([charge.Id], ct);
        await audit.PatientRecordAccessedAsync(charge.PatientId, "Viewed a charge of the patient", ct);
        return TypedResults.Ok(ChargeService.ToDto(charge, doctor) with
        {
            CancelNeedsApproval = ChargeService.CancelNeedsApproval(charge, await service.CancelApprovalAboveAsync(charge.FacilityId, ct)),
            CancellationAskedAt = asked.TryGetValue(charge.Id, out var at) ? at : null,
        });
    }

    /// <summary>A manual charge, for a patient the user may open.</summary>
    private static async Task<IResult> Post(PostChargeRequest request, ChargeService charges, PatientAccessGuard guard, CancellationToken ct)
    {
        var access = await guard.EnsureCanOpenAsync(request.PatientId, ct);
        return access.IsFailure
            ? access.Error!.ToProblem()
            : (await charges.PostManualAsync(request, ct)).ToCreated(c => $"/api/v1/billing/charges/{c.Id}");
    }

    /// <summary>Cancels a charge of a patient the user may open (the request for approval names the service).</summary>
    private static async Task<IResult> Cancel(Guid id, CancelChargeRequest request, ChargeService charges, HospitalDbContext db, PatientAccessGuard guard, CancellationToken ct)
    {
        var patientId = await db.Set<Charge>().Where(c => c.Id == id).Select(c => (Guid?)c.PatientId).FirstOrDefaultAsync(ct);
        if (patientId is { } patient && await RefusedAsync(guard, [patient], ct) is { } refused)
        {
            return refused;
        }

        return (await charges.AskCancelAsync(id, request.Reason, ct)).ToHttpResult(outcome => outcome.Asked is { } asked
            ? TypedResults.Accepted($"/api/v1/approvals/{asked.Id}", asked)
            : TypedResults.NoContent());
    }

    /// <summary>
    /// The patients the list's filters name: the patient, the visit's and the stay's (any facility's, as a stay's charges
    /// are posted from every facility). A visit or stay not found names nobody, and lists nothing.
    /// </summary>
    private static async Task<List<Guid>> NamedPatientsAsync(HospitalDbContext db, Guid? patientId, Guid? visitId, Guid? admissionId, CancellationToken ct)
    {
        var named = new List<Guid>();
        if (patientId is { } patient)
        {
            named.Add(patient);
        }

        if (visitId is { } visit
            && await db.Set<Visit>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Where(v => v.Id == visit).Select(v => (Guid?)v.PatientId)
                .FirstOrDefaultAsync(ct) is { } ofVisit)
        {
            named.Add(ofVisit);
        }

        if (admissionId is { } admission
            && await db.Set<IpAccount>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Where(a => a.AdmissionId == admission)
                .Select(a => (Guid?)a.PatientId).FirstOrDefaultAsync(ct) is { } ofStay)
        {
            named.Add(ofStay);
        }

        return [.. named.Distinct()];
    }

    /// <summary>The refusal for the first of these patients the user may not open; null when the user may open them all.</summary>
    private static async Task<IResult?> RefusedAsync(PatientAccessGuard guard, IReadOnlyList<Guid> patients, CancellationToken ct)
    {
        foreach (var patient in patients)
        {
            var access = await guard.EnsureCanOpenAsync(patient, ct);
            if (access.IsFailure)
            {
                return access.Error!.ToProblem();
            }
        }

        return null;
    }
}
