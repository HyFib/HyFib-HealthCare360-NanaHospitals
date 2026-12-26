using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Documents;

namespace HyFib.HealthCare360.Modules.Billing.Features.Inpatient;

/// <summary>
/// /api/v1/billing/ip-accounts — in-patient billing (IPB-01..08): running bill, packages, interim/final bills, settlement,
/// clearance. A stay's account names the patient, the services they had and what they owe, so it is opened as the patient's
/// bills are: a restricted (VIP) patient's stay only by those who may open the record
/// (<see cref="PatientAccessGuard.EnsureCanOpenAsync"/>), checked before anything is read or changed, and each look at it or
/// change to it is recorded as access to the record. The list names a restricted patient by initials to anyone else, and each
/// list or search is recorded as PHI access, as a patient search is.
/// </summary>
internal static class IpEndpoints
{
    private static readonly string[] Readers = [BillingPermissions.IpManage, BillingPermissions.ChargesRead];

    // The billing desk prepares a provisional bill and the insurance (TPA) desk sends it.
    private static readonly string[] ProvisionalReaders = [BillingPermissions.IpManage, BillingPermissions.ChargesRead, BillingPermissions.PreAuthManage];
    private static readonly string[] ProvisionalSenders = [BillingPermissions.IpManage, BillingPermissions.PreAuthManage];

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/billing/ip-accounts").WithTags("Billing - In-patient");
        group.MapGet("/", List).RequireAnyPermission(Readers);
        group.MapGet("/{id:guid}", Get).RequireAnyPermission(Readers);
        group.MapGet("/by-admission/{admissionId:guid}", GetByAdmission).RequireAnyPermission(Readers);
        group.MapPut("/{id:guid}", Update).RequirePermission(BillingPermissions.IpManage).WithValidation<UpdateIpAccountRequest>();
        group.MapPut("/{id:guid}/surgery-estimate", EstimateSurgery)
            .RequireAnyPermission(BillingPermissions.Deposits, BillingPermissions.IpManage)
            .WithValidation<SurgeryEstimateRequest>();
        group.MapGet("/{id:guid}/running-bill", RunningBill).RequireAnyPermission(Readers);
        group.MapGet("/{id:guid}/package-status", PackageStatus).RequireAnyPermission(Readers);
        group.MapPut("/{id:guid}/package", AssignPackage).RequirePermission(BillingPermissions.IpManage).WithValidation<AssignPackageRequest>();
        group.MapPost("/{id:guid}/interim-bills", CreateInterimBill).RequirePermission(BillingPermissions.IpManage).WithValidation<CreateInterimBillRequest>();
        group.MapPost("/{id:guid}/final-bill", PrepareFinalBill).RequirePermission(BillingPermissions.IpManage);
        group.MapPost("/{id:guid}/settle", Settle).RequirePermission(BillingPermissions.IpManage);
        group.MapGet("/{id:guid}/clearance", Clearance).RequireAnyPermission(Readers);
        group.MapPost("/{id:guid}/discharge-approval", ApproveDischargeWithDues)
            .RequirePermission(BillingPermissions.DiscountsApprove)
            .WithValidation<ApproveDischargeWithDuesRequest>();
        group.MapGet("/{id:guid}/provisional-bill", PreviewProvisionalBill).RequireAnyPermission(ProvisionalReaders);
        group.MapGet("/{id:guid}/provisional-bill/document", PreviewProvisionalBillDocument).RequireAnyPermission(ProvisionalReaders);
        group.MapGet("/{id:guid}/provisional-bill/pdf", PreviewProvisionalBillPdf).RequireAnyPermission(ProvisionalReaders);
        group.MapGet("/{id:guid}/provisional-bills", ListProvisionalBills).RequireAnyPermission(ProvisionalReaders);
        group.MapPost("/{id:guid}/provisional-bills", RecordProvisionalBill)
            .RequireAnyPermission(ProvisionalSenders)
            .WithValidation<RecordProvisionalBillRequest>();
        group.MapGet("/{id:guid}/provisional-bills/{billId:guid}/pdf", ProvisionalBillPdf).RequireAnyPermission(ProvisionalReaders);
    }

    private static async Task<IResult> List(
        [AsParameters] PageQuery query,
        IpAccountStatus? status,
        HospitalDbContext db,
        IFieldProtector protector,
        PatientAccessGuard guard,
        IAuditLogger audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var page = query.ToRequest();
        var accounts = db.Set<IpAccount>().AsNoTracking();
        accounts = status is null
            ? accounts.Where(a => a.Status == IpAccountStatus.Open || a.Status == IpAccountStatus.DischargeInitiated || a.Status == IpAccountStatus.Discharged)
            : accounts.Where(a => a.Status == status);
        if (page.SearchTerm is { } term)
        {
            var number = term.ToUpperInvariant();
            var patients = db.Set<Patient>().Search(term, protector).Select(p => p.Id);
            accounts = accounts.Where(a => a.AdmissionNumber == number || patients.Contains(a.PatientId));
        }

        var result = await accounts
            .OrderByDescending(a => a.AdmittedAt)
            .Select(a => new
            {
                a.Id,
                a.AdmissionId,
                a.AdmissionNumber,
                a.PatientId,
                a.PayerType,
                a.Status,
                a.AdmittedAt,
                a.DischargedAt,
                a.EstimatedAmount,
                DepositBalance = a.DepositReceived - a.DepositAdjusted - a.DepositRefunded,
                HasPackage = a.PackageId != null,
                a.SurgeryEstimate,
                a.Version,
                PayerName = db.Set<Payer>().Where(p => p.Id == a.PayerId).Select(p => p.Name).FirstOrDefault(),
            })
            .ToPagedResultAsync(page, ct);
        var summaries = await PatientQueries.SummariesAsync(db, result.Items.Select(a => a.PatientId), BillingTime.Today(time), fullContacts: false, ct);

        // A list of stays shows names and UHIDs: who listed or searched them, and whom they were shown, is PHI access.
        await audit.WriteAsync(new AuditEntry(AuditCategories.PhiAccess, "ip_account.searched",
            page.SearchTerm is null ? "Listed in-patient accounts" : $"Searched in-patient accounts for \"{AadhaarCustody.AuditedTerm(page.SearchTerm)}\"")
        {
            Details = new
            {
                term = AadhaarCustody.AuditedTerm(page.SearchTerm),
                status,
                page = page.Page,
                matched = result.TotalCount,
                shown = result.Items.Select(a => a.PatientId).Distinct(),
            },
        }, ct);

        // A restricted (VIP) patient's name shows only to those who may open the record, as initials otherwise (R-3); a
        // patient merged into a restricted record is judged by the record kept. The UHID stays, as in patient search.
        var hidden = await guard.HiddenNamesAsync(result.Items.Select(a => a.PatientId), ct);
        return TypedResults.Ok(result.Map(a =>
        {
            var patient = summaries.GetValueOrDefault(a.PatientId);
            var name = patient?.FullName is { } fullName && hidden.Contains(a.PatientId) ? PatientNames.Restricted(fullName) : patient?.FullName;
            return new IpAccountListItem(
                a.Id, a.AdmissionId, a.AdmissionNumber, a.PatientId, patient?.Uhid, name, a.PayerType, a.PayerName, a.Status, a.AdmittedAt,
                a.DischargedAt, a.EstimatedAmount, a.DepositBalance, a.HasPackage, a.SurgeryEstimate, a.Version);
        }));
    }

    private static async Task<IResult> Get(Guid id, IpBillingService ip, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        await ReadAsync(id, db, guard, audit, stay => $"Viewed the IP account of admission {stay.AdmissionNumber}", () => ip.DetailAsync(id, ct), ct);

    private static async Task<IResult> GetByAdmission(
        Guid admissionId, IpBillingService ip, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct)
    {
        var id = await db.Set<IpAccount>().Where(a => a.AdmissionId == admissionId).Select(a => (Guid?)a.Id).FirstOrDefaultAsync(ct);
        return id is null
            ? Error.NotFound(nameof(IpAccount), admissionId).ToProblem()
            : await ReadAsync(id.Value, db, guard, audit, stay => $"Viewed the IP account of admission {stay.AdmissionNumber}", () => ip.DetailAsync(id.Value, ct), ct);
    }

    private static async Task<IResult> Update(
        Guid id, UpdateIpAccountRequest request, IpBillingService ip, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct)
    {
        var (stay, refused) = await OpenAsync(id, db, guard, ct);
        if (stay is null)
        {
            return refused!;
        }

        var updated = await ip.UpdateAsync(id, request, ct);
        if (updated.IsFailure)
        {
            return updated.Error!.ToProblem();
        }

        await audit.PatientRecordAccessedAsync(stay.PatientId, $"Changed the payer or estimate of admission {stay.AdmissionNumber}", ct);

        // Another kind of payer, or another plan than the payer's, waits for a second person: the request is returned, as asked for.
        return updated.Value is { } approval ? TypedResults.Accepted($"/api/v1/approvals/{approval.Id}", approval) : TypedResults.NoContent();
    }

    /// <summary>
    /// The surgery's approximate cost, for the advance receipts of a stay whose advance is taken on a card terminal or by a
    /// payment link; the counter sends it with the advance itself.
    /// </summary>
    private static async Task<IResult> EstimateSurgery(
        Guid id, SurgeryEstimateRequest request, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct)
    {
        var (stay, refused) = await OpenAsync(id, db, guard, ct);
        if (stay is null)
        {
            return refused!;
        }

        var account = await db.Set<IpAccount>().FirstAsync(a => a.Id == id, ct);
        if (!account.IsActive)
        {
            return Error.Rule("billing.ip_account_inactive", "The patient has been discharged: no more advances are taken.").ToProblem();
        }

        db.SetExpectedVersion(account, request.Version);
        account.EstimateSurgery(request.Amount);
        await db.SaveChangesAsync(ct);
        await audit.PatientRecordAccessedAsync(stay.PatientId, $"Changed the surgery estimate of admission {stay.AdmissionNumber}", ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> RunningBill(Guid id, IpBillingService ip, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        await ReadAsync(id, db, guard, audit, _ => "Viewed IP running bill", () => ip.RunningBillAsync(id, ct), ct);

    private static async Task<IResult> PackageStatus(Guid id, IpBillingService ip, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        await ReadAsync(id, db, guard, audit, stay => $"Viewed the package of admission {stay.AdmissionNumber} against its services", () => ip.PackageStatusAsync(id, ct), ct);

    private static async Task<IResult> AssignPackage(
        Guid id, AssignPackageRequest request, IpBillingService ip, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct)
    {
        var (stay, refused) = await OpenAsync(id, db, guard, ct);
        if (stay is null)
        {
            return refused!;
        }

        var assigned = await ip.AssignPackageAsync(id, request, ct);
        if (assigned.IsFailure)
        {
            return assigned.Error!.ToProblem();
        }

        // A package chosen is a concession, and waits for a second person: the request is returned, as for a visit's payer.
        // Taking it off is made at once.
        await audit.PatientRecordAccessedAsync(stay.PatientId, assigned.Value is null
            ? $"Took the package off admission {stay.AdmissionNumber}"
            : $"Asked to bill admission {stay.AdmissionNumber} at a package", ct);
        return assigned.Value is { } approval ? TypedResults.Accepted($"/api/v1/approvals/{approval.Id}", approval) : TypedResults.NoContent();
    }

    private static async Task<IResult> CreateInterimBill(
        Guid id, CreateInterimBillRequest request, IpBillingService ip, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, TimeProvider time,
        IEInvoiceRegister einvoices, CancellationToken ct) =>
        await ChangeAsync(id, db, guard, audit, stay => $"Drafted an interim bill of admission {stay.AdmissionNumber}",
            async () => await CreatedBillAsync(await ip.CreateInterimBillAsync(id, request, ct), db, time, einvoices, ct), ct);

    private static async Task<IResult> PrepareFinalBill(
        Guid id, IpBillingService ip, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, TimeProvider time, IEInvoiceRegister einvoices,
        CancellationToken ct) =>
        await ChangeAsync(id, db, guard, audit, stay => $"Prepared the final bill of admission {stay.AdmissionNumber}",
            async () => await CreatedBillAsync(await ip.PrepareFinalBillAsync(id, ct), db, time, einvoices, ct), ct);

    private static async Task<IResult> Settle(Guid id, IpBillingService ip, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        await ChangeAsync(id, db, guard, audit, stay => $"Settled admission {stay.AdmissionNumber} with its advance",
            async () => (await ip.SettleAsync(id, ct)).ToOk(), ct);

    private static async Task<IResult> Clearance(Guid id, IpBillingService ip, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        await ReadAsync(id, db, guard, audit, stay => $"Viewed the discharge clearance of admission {stay.AdmissionNumber}", () => ip.ClearanceAsync(id, ct), ct);

    private static async Task<IResult> ApproveDischargeWithDues(
        Guid id, ApproveDischargeWithDuesRequest request, IpBillingService ip, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit,
        CancellationToken ct) =>
        await ChangeAsync(id, db, guard, audit, stay => $"Approved discharging admission {stay.AdmissionNumber} with dues",
            async () => (await ip.ApproveDischargeWithDuesAsync(id, request.Reason, request.Version, ct)).ToNoContent(), ct);

    private static async Task<IResult> CreatedBillAsync(
        Result<Guid> created, HospitalDbContext db, TimeProvider time, IEInvoiceRegister einvoices, CancellationToken ct) =>
        created.IsSuccess
            ? TypedResults.Created($"/api/v1/billing/bills/{created.Value}", await BillQueries.DetailAsync(db, created.Value, time, einvoices, ct))
            : created.Error!.ToProblem();

    /// <summary>
    /// The provisional bill the stay would get now (G11): the final bill's lines and totals at this time under the cashless
    /// form's heads, with A to E. Nothing is saved; without a purpose, the final authorisation once discharge is under way.
    /// </summary>
    private static async Task<IResult> PreviewProvisionalBill(
        Guid id, ProvisionalBillPurpose? purpose, ProvisionalBillService provisional, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit,
        CancellationToken ct) =>
        await ReadAsync(id, db, guard, audit, stay => $"Viewed the provisional bill of admission {stay.AdmissionNumber}",
            () => provisional.PreviewAsync(id, purpose, ct), ct);

    /// <summary>The preview as it prints, stamped as a preview: nothing is recorded or numbered.</summary>
    private static async Task<IResult> PreviewProvisionalBillDocument(
        Guid id, ProvisionalBillPurpose? purpose, [AsParameters] DocumentChoice choice, ProvisionalBillService provisional, HospitalDbContext db,
        PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        await ChangeAsync(id, db, guard, audit, stay => $"Printed the provisional bill of admission {stay.AdmissionNumber} (preview)",
            async () => (await provisional.PreviewDocumentAsync(id, purpose, choice, ct)).ToHttpResult(document => TypedResults.Ok(document.ToDto())), ct);

    private static async Task<IResult> PreviewProvisionalBillPdf(
        Guid id, ProvisionalBillPurpose? purpose, [AsParameters] DocumentChoice choice, ProvisionalBillService provisional, IPdfRenderer renderer,
        HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        await ChangeAsync(id, db, guard, audit, stay => $"Downloaded the provisional bill of admission {stay.AdmissionNumber} as a PDF (preview)", async () =>
        {
            var printed = await provisional.PreviewDocumentAsync(id, purpose, choice, ct);
            return printed.IsFailure ? printed.Error!.ToProblem() : await printed.Value.ToPdfAsync(renderer, ct);
        }, ct);

    private static async Task<IResult> ListProvisionalBills(
        Guid id, ProvisionalBillService provisional, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        await ReadAsync(id, db, guard, audit, stay => $"Viewed the provisional bills of admission {stay.AdmissionNumber}", () => provisional.ListAsync(id, ct), ct);

    /// <summary>
    /// Records the provisional bill as sent to the payer now: numbered <c>{IP number}/PB/{n}</c>, its PDF kept and added to
    /// the pre-auth's documents. When the PDF cannot be made, nothing is recorded (503 <c>pdf.unavailable</c>).
    /// </summary>
    private static async Task<IResult> RecordProvisionalBill(
        Guid id, RecordProvisionalBillRequest request, ProvisionalBillService provisional, HospitalDbContext db, PatientAccessGuard guard,
        IAuditLogger audit, CancellationToken ct) =>
        await ChangeAsync(id, db, guard, audit, stay => $"Recorded a provisional bill of admission {stay.AdmissionNumber} as sent", async () =>
        {
            try
            {
                return (await provisional.RecordAsync(id, request.Purpose, ct))
                    .ToHttpResult(sent => TypedResults.Created($"/api/v1/billing/ip-accounts/{id}/provisional-bills/{sent.Id}/pdf", sent));
            }
            catch (PdfRenderException ex)
            {
                return DocumentResults.PdfUnavailable($"{ex.Message} The provisional bill was not recorded: try again in a moment.");
            }
        }, ct);

    /// <summary>A provisional bill's PDF as it was sent.</summary>
    private static async Task<IResult> ProvisionalBillPdf(
        Guid id, Guid billId, ProvisionalBillService provisional, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        await ChangeAsync(id, db, guard, audit, stay => $"Downloaded a provisional bill of admission {stay.AdmissionNumber}", async () =>
        {
            var file = await provisional.FileAsync(id, billId, ct);
            return file.IsFailure ? file.Error!.ToProblem() : TypedResults.File(file.Value.Content, "application/pdf", file.Value.FileName);
        }, ct);

    /// <summary>
    /// The stay an endpoint acts on, read before anything of it is: not found (404), or a restricted (VIP) patient's whose
    /// record the user may not open (403 <c>patient.restricted</c>, which says nothing of the stay), is refused.
    /// </summary>
    private static async Task<(Stay? Stay, IResult? Refused)> OpenAsync(Guid id, HospitalDbContext db, PatientAccessGuard guard, CancellationToken ct)
    {
        var stay = await db.Set<IpAccount>().Where(a => a.Id == id).Select(a => new Stay(a.PatientId, a.AdmissionNumber)).FirstOrDefaultAsync(ct);
        if (stay is null)
        {
            return (null, Error.NotFound(nameof(IpAccount), id).ToProblem());
        }

        var access = await guard.EnsureCanOpenAsync(stay.PatientId, ct);
        return access.IsFailure ? (null, access.Error!.ToProblem()) : (stay, null);
    }

    /// <summary>Reads what a user who may open the stay asked for, recorded as access to the patient's record once read.</summary>
    private static async Task<IResult> ReadAsync<T>(
        Guid id, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, Func<Stay, string> what, Func<Task<Result<T>>> read, CancellationToken ct)
    {
        var (stay, refused) = await OpenAsync(id, db, guard, ct);
        if (stay is null)
        {
            return refused!;
        }

        var result = await read();
        if (result.IsSuccess)
        {
            await audit.PatientRecordAccessedAsync(stay.PatientId, what(stay), ct);
        }

        return result.ToOk();
    }

    /// <summary>
    /// Makes a change a user who may open the stay asked for, checked before the change (a stay the user may not see is not
    /// changed either), recorded as access to the patient's record once made.
    /// </summary>
    private static async Task<IResult> ChangeAsync(
        Guid id, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, Func<Stay, string> what, Func<Task<IResult>> change, CancellationToken ct)
    {
        var (stay, refused) = await OpenAsync(id, db, guard, ct);
        if (stay is null)
        {
            return refused!;
        }

        var result = await change();
        if (result is IStatusCodeHttpResult { StatusCode: >= 200 and < 300 } or IFileHttpResult)
        {
            await audit.PatientRecordAccessedAsync(stay.PatientId, what(stay), ct);
        }

        return result;
    }

    private sealed record Stay(Guid PatientId, string AdmissionNumber);
}
