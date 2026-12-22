using System.Linq.Expressions;
using HyFib.HealthCare360.Modules.Billing.Documents;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Documents;

namespace HyFib.HealthCare360.Modules.Billing.Features.Bills;

/// <summary>
/// /api/v1/billing/bills — OP/IP bills: draft, services, an OP bill's package, discounts, finalize, cancel, credit notes,
/// the printed A4 bill and its PDF, and sending it to the patient on WhatsApp (OPB, IPB, MB-02, MB-05/06, INT-WA).
/// A bill names the services the patient had and who gave them: viewing it and every change to it (each change answers
/// with the bill) follow the restricted-record rule (<see cref="PatientAccessGuard.EnsureCanOpenAsync"/>) and are recorded
/// as access to the record, and the bill list shows a restricted (VIP) patient the user may not open by initials.
/// </summary>
internal static class BillEndpoints
{
    private static readonly string[] Readers =
        [BillingPermissions.ChargesRead, BillingPermissions.OpCreate, BillingPermissions.IpManage, BillingPermissions.PaymentsCollect];

    private static readonly Dictionary<string, Expression<Func<Bill, object?>>> Sort = new(StringComparer.OrdinalIgnoreCase)
    {
        ["createdAt"] = b => b.CreatedAt,
        ["finalizedAt"] = b => b.FinalizedAt,
        ["billNumber"] = b => b.BillNumber,
        ["netAmount"] = b => b.NetAmount,
        ["dueAmount"] = b => b.DueAmount,
    };

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/billing/bills").WithTags("Billing - Bills");

        group.MapGet("/", List).RequireAnyPermission(Readers);
        group.MapGet("/{id:guid}", Get).RequireAnyPermission(Readers);
        group.MapGet("/{id:guid}/document", Document).RequireAnyPermission(Readers);
        group.MapGet("/{id:guid}/pdf", Pdf).RequireAnyPermission(Readers);
        group.MapGet("/{id:guid}/credit-notes/{noteId:guid}/document", CreditNoteDocumentAsync).RequireAnyPermission(Readers);
        group.MapGet("/{id:guid}/credit-notes/{noteId:guid}/pdf", CreditNotePdf).RequireAnyPermission(Readers);
        group.MapPost("/", Create).RequirePermission(BillingPermissions.OpCreate).WithValidation<CreateBillRequest>();
        group.MapPost("/{id:guid}/lines", AddLine).RequirePermission(BillingPermissions.OpCreate).WithValidation<AddBillLineRequest>();
        group.MapDelete("/{id:guid}/lines/{lineId:guid}", RemoveLine).RequireAnyPermission(BillingPermissions.OpCreate, BillingPermissions.IpManage);
        group.MapPut("/{id:guid}/package", SetPackage).RequirePermission(BillingPermissions.OpCreate).WithValidation<SetBillPackageRequest>();
        group.MapPost("/{id:guid}/refresh", Refresh).RequirePermission(BillingPermissions.OpCreate).WithValidation<BillVersionRequest>();
        group.MapPost("/{id:guid}/discount", ApplyDiscount).RequireAnyPermission(BillingPermissions.OpCreate, BillingPermissions.IpManage)
            .WithValidation<ApplyDiscountRequest>();
        group.MapPost("/{id:guid}/finalize", FinalizeBill).RequirePermission(BillingPermissions.BillsFinalize).WithValidation<FinalizeBillRequest>();
        group.MapPost("/{id:guid}/cancel", Cancel).RequirePermission(BillingPermissions.BillsCancel).WithValidation<CancelBillRequest>();
        group.MapDelete("/{id:guid}", Discard).RequireAnyPermission(BillingPermissions.OpCreate, BillingPermissions.IpManage);
        group.MapPost("/{id:guid}/send-whatsapp", SendOnWhatsApp)
            .RequireAnyPermission(BillingPermissions.OpCreate, BillingPermissions.IpManage, BillingPermissions.PaymentsCollect);
        // Asks for a credit note or write-off; an approver, someone else, issues it from the approvals inbox (202).
        group.MapPost("/{id:guid}/credit-notes", RequestCreditNote).RequireAnyPermission(BillingPermissions.RefundsRequest, BillingPermissions.RefundsApprove)
            .WithValidation<IssueCreditNoteRequest>();
        // Asks for a debit note (supplementary invoice); an approver, someone else, issues it (202).
        group.MapPost("/{id:guid}/debit-notes", RequestDebitNote).RequireAnyPermission(BillingPermissions.RefundsRequest, BillingPermissions.RefundsApprove)
            .WithValidation<IssueDebitNoteRequest>();
        // Asks for the returns that came back after a bill a payer or a package shared to be credited on it (202).
        group.MapPost("/{id:guid}/return-credit", RequestReturnCredit).RequireAnyPermission(BillingPermissions.RefundsRequest, BillingPermissions.RefundsApprove)
            .WithValidation<CreditReturnsRequest>();
    }

    private static async Task<IResult> List(
        [AsParameters] PageQuery query,
        DateOnly? from,
        DateOnly? to,
        BillType? type,
        BillStatus? status,
        Guid? patientId,
        Guid? visitId,
        Guid? admissionId,
        Guid? payerId,
        bool? withDueOnly,
        HospitalDbContext db,
        IFieldProtector protector,
        PatientAccessGuard guard,
        IAuditLogger audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var page = query.ToRequest();
        var bills = db.Set<Bill>().AsNoTracking();
        if (from is not null || to is not null)
        {
            var (start, end) = BillingTime.Range(from ?? DateOnly.MinValue.AddDays(1), to ?? BillingTime.Today(time));
            bills = bills.Where(b => (b.FinalizedAt ?? b.CreatedAt) >= start && (b.FinalizedAt ?? b.CreatedAt) < end);
        }

        if (type is not null)
        {
            bills = bills.Where(b => b.Type == type);
        }

        if (status is not null)
        {
            bills = bills.Where(b => b.Status == status);
        }

        if (patientId is not null)
        {
            bills = bills.Where(b => b.PatientId == patientId);
        }

        if (visitId is not null)
        {
            bills = bills.Where(b => b.VisitId == visitId);
        }

        if (admissionId is not null)
        {
            bills = bills.Where(b => b.AdmissionId == admissionId);
        }

        if (payerId is not null)
        {
            bills = bills.Where(b => b.PayerId == payerId);
        }

        if (withDueOnly == true)
        {
            bills = bills.Where(b => b.DueAmount > 0 && (b.Status == BillStatus.Finalized || b.Status == BillStatus.PartiallyPaid));
        }

        if (page.SearchTerm is { } term)
        {
            var number = term.ToUpperInvariant();
            var patients = db.Set<Patient>().Search(term, protector).Select(p => p.Id);
            bills = bills.Where(b => b.BillNumber == number || patients.Contains(b.PatientId));
        }

        var rows = await BillQueries.Rows(bills.OrderByKey(page, Sort, b => b.CreatedAt, defaultDescending: true)).ToPagedResultAsync(page, ct);
        var list = await BillQueries.ToListAsync(db, rows, time, ct);

        // A bill list shows names and UHIDs: who listed or searched bills, and whom they were shown, is PHI access, as a
        // patient search is.
        await audit.WriteAsync(new AuditEntry(AuditCategories.PhiAccess, "bill.searched",
            page.SearchTerm is null ? "Listed bills" : $"Searched bills for \"{page.SearchTerm}\"")
        {
            Details = new
            {
                term = page.SearchTerm,
                from,
                to,
                type,
                status,
                patientId,
                visitId,
                admissionId,
                payerId,
                withDueOnly,
                page = page.Page,
                matched = list.TotalCount,
                shown = list.Items.Select(b => b.PatientId).Distinct(),
            },
        }, ct);

        // A restricted (VIP) patient's name shows only to those who may open the record, as initials otherwise (R-3); a
        // patient merged into a restricted record is judged by the record kept. The UHID stays, as in patient search.
        var hidden = await guard.HiddenNamesAsync(list.Items.Select(b => b.PatientId), ct);
        return TypedResults.Ok(list.Map(b => hidden.Contains(b.PatientId) && b.PatientName is { } name
            ? b with { PatientName = PatientNames.Restricted(name) }
            : b));
    }

    private static async Task<IResult> Get(
        Guid id, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, TimeProvider time, IEInvoiceRegister einvoices, CancellationToken ct)
    {
        var (detail, problem) = await OpenAsync(id, number => $"Viewed bill {number}", db, guard, audit, time, einvoices, ct);
        return problem ?? TypedResults.Ok(detail);
    }

    /// <summary>
    /// The A4 bill as the staff app prints it: the same document as the PDF the patient downloads. Staff may choose the
    /// template and the copies (<see cref="DocumentChoice"/>); a finalized bill's first print is its original, and every
    /// later print a reprint marked so, with the original's template (TPL-03, TPL-04).
    /// </summary>
    private static async Task<IResult> Document(
        Guid id, [AsParameters] DocumentChoice choice, HospitalDbContext db, DocumentAssets assets, DocumentPrinter printer, PatientAccessGuard guard,
        IAuditLogger audit, TimeProvider time, IEInvoiceRegister einvoices, IStayDetailsSource stays, IStayOperationsSource operations, CancellationToken ct)
    {
        var (detail, problem) = await OpenAsync(id, number => $"Printed bill {number}", db, guard, audit, time, einvoices, ct);
        return problem ?? (await BillDocument.PrintAsync(detail!, choice, printer, db, assets, stays, operations, ct)).ToHttpResult(document => TypedResults.Ok(document.ToDto()));
    }

    private static async Task<IResult> Pdf(
        Guid id, [AsParameters] DocumentChoice choice, HospitalDbContext db, DocumentAssets assets, DocumentPrinter printer, IPdfRenderer renderer,
        PatientAccessGuard guard, IAuditLogger audit, TimeProvider time, IEInvoiceRegister einvoices, IStayDetailsSource stays, IStayOperationsSource operations, CancellationToken ct)
    {
        var (detail, problem) = await OpenAsync(id, number => $"Downloaded bill {number} as a PDF", db, guard, audit, time, einvoices, ct);
        if (problem is not null)
        {
            return problem;
        }

        var printed = await BillDocument.PrintAsync(detail!, choice, printer, db, assets, stays, operations, ct);
        return printed.IsFailure ? printed.Error!.ToProblem() : await printed.Value.ToPdfAsync(renderer, ct);
    }

    /// <summary>
    /// A credit note of the bill as the staff app prints it (rule 53(1A) particulars, its IRN once registered), through the
    /// issued-document register as the bill is (TPL-03).
    /// </summary>
    private static async Task<IResult> CreditNoteDocumentAsync(
        Guid id, Guid noteId, [AsParameters] DocumentChoice choice, HospitalDbContext db, DocumentAssets assets, DocumentPrinter printer,
        PatientAccessGuard guard, IAuditLogger audit, TimeProvider time, IEInvoiceRegister einvoices, CancellationToken ct)
    {
        var (document, problem) = await CreditNoteAsync(id, noteId, "Printed", choice, db, assets, printer, guard, audit, time, einvoices, ct);
        return problem ?? TypedResults.Ok(document!.ToDto());
    }

    private static async Task<IResult> CreditNotePdf(
        Guid id, Guid noteId, [AsParameters] DocumentChoice choice, HospitalDbContext db, DocumentAssets assets, DocumentPrinter printer,
        IPdfRenderer renderer, PatientAccessGuard guard, IAuditLogger audit, TimeProvider time, IEInvoiceRegister einvoices, CancellationToken ct)
    {
        var (document, problem) = await CreditNoteAsync(id, noteId, "Downloaded", choice, db, assets, printer, guard, audit, time, einvoices, ct);
        return problem ?? await document!.ToPdfAsync(renderer, ct);
    }

    /// <summary>
    /// The credit note <paramref name="noteId"/> of bill <paramref name="id"/>, issued to the buyer the bill's tax invoice
    /// named: a payer registered for GST, with its GSTIN and address, or else the patient. Opened as the bill is. Its
    /// e-invoice is the register's answer when it is printed: the live IRN, or why a note due one has none.
    /// </summary>
    private static async Task<(PrintableDocument? Document, IResult? Problem)> CreditNoteAsync(
        Guid id, Guid noteId, string verb, DocumentChoice choice, HospitalDbContext db, DocumentAssets assets, DocumentPrinter printer,
        PatientAccessGuard guard, IAuditLogger audit, TimeProvider time, IEInvoiceRegister einvoices, CancellationToken ct)
    {
        var number = await db.Set<CreditNote>().Where(c => c.Id == noteId && c.BillId == id).Select(c => c.Number).FirstOrDefaultAsync(ct);
        if (number is null)
        {
            return (null, Error.NotFound(nameof(CreditNote), noteId).ToProblem());
        }

        var (detail, problem) = await OpenAsync(id, bill => $"{verb} credit note {number} of bill {bill}", db, guard, audit, time, einvoices, ct);
        if (problem is not null)
        {
            return (null, problem);
        }

        var note = detail!.CreditNotes.Single(c => c.Id == noteId);
        var payer = detail.PayerId is { } payerId
            ? await db.Set<Payer>().AsNoTracking().Where(p => p.Id == payerId).Select(p => new { p.Name, p.Gstin, p.Address }).FirstOrDefaultAsync(ct)
            : null;
        // A payer credit note (of a deduction or of a return) goes to the payer, registered for GST or not.
        var recipient = payer?.Gstin is not null || (payer is not null && note.Kind is CreditNoteKind.PayerShare or CreditNoteKind.PayerReturn)
            ? new CreditNoteRecipient(payer.Name, payer.Gstin, payer.Address)
            : new CreditNoteRecipient(detail.PatientName ?? DocumentFormat.Missing, null, null);
        var einvoice = await einvoices.PrintAsync(CreditNoteEInvoiceSource.Key, noteId, ct);
        var printed = await printer.IssueAsync(
            new DocumentIssue(PrintTemplateCatalog.CreditNote, noteId, note.Number, detail.FacilityId, PatientId: detail.PatientId),
            choice,
            token => CreditNoteDocument.BuildAsync(detail, note with { EInvoice = einvoice.Stamp }, recipient, assets, einvoice.Missing, token),
            ct);
        return printed.IsFailure ? (null, printed.Error!.ToProblem()) : (printed.Value, null);
    }

    // Viewing, printing and downloading a bill apply the same rules: the restricted record guard, and an entry in the PHI
    // access audit saying what was done with it.
    private static async Task<(BillDetail? Detail, IResult? Problem)> OpenAsync(
        Guid id, Func<string, string> action, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, TimeProvider time,
        IEInvoiceRegister einvoices, CancellationToken ct)
    {
        var detail = await BillQueries.DetailAsync(db, id, time, einvoices, ct);
        if (detail is null)
        {
            return (null, Error.NotFound(nameof(Bill), id).ToProblem());
        }

        var access = await guard.EnsureCanOpenAsync(detail.PatientId, ct);
        if (access.IsFailure)
        {
            return (null, access.Error!.ToProblem());
        }

        await audit.PatientRecordAccessedAsync(detail.PatientId, action(detail.BillNumber ?? "(draft)"), ct);
        return (detail, null);
    }

    /// <summary>An OP draft for a patient the user may open (the visit's patient, or the patient named).</summary>
    private static async Task<IResult> Create(
        CreateBillRequest request, BillService bills, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, TimeProvider time,
        IEInvoiceRegister einvoices, CancellationToken ct)
    {
        var patientId = request.VisitId is { } visitId
            ? await db.Set<Visit>().Where(v => v.Id == visitId).Select(v => (Guid?)v.PatientId).FirstOrDefaultAsync(ct)
            : request.PatientId;
        if (patientId is { } patient && (await guard.EnsureCanOpenAsync(patient, ct)) is { IsFailure: true } refused)
        {
            return refused.Error!.ToProblem();
        }

        var created = await bills.CreateOpDraftAsync(request, ct);
        if (created.IsFailure)
        {
            return created.Error!.ToProblem();
        }

        var detail = await BillQueries.DetailAsync(db, created.Value, time, einvoices, ct);
        if (detail is not null)
        {
            await audit.PatientRecordAccessedAsync(detail.PatientId, "Created a draft bill", ct);
        }

        return TypedResults.Created($"/api/v1/billing/bills/{created.Value}", detail);
    }

    private static async Task<IResult> AddLine(
        Guid id, AddBillLineRequest request, BillService bills, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, TimeProvider time,
        IEInvoiceRegister einvoices, CancellationToken ct) =>
        await ChangeAsync(id, () => bills.AddServiceAsync(id, request, ct), number => $"Added a service to bill {number}", db, guard, audit, time, einvoices, ct);

    private static async Task<IResult> RemoveLine(
        Guid id, Guid lineId, uint version, BillService bills, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, TimeProvider time,
        IEInvoiceRegister einvoices, CancellationToken ct) =>
        await ChangeAsync(id, () => bills.RemoveLineAsync(id, lineId, version, ct), number => $"Removed a line from bill {number}", db, guard, audit, time,
            einvoices, ct);

    /// <summary>
    /// 200 with the bill when the package is taken off (made at once); 202 with the request when a package is chosen, which
    /// waits for someone else who approves discounts (<see cref="PackageChoiceApprovals"/>), the draft unchanged until then.
    /// </summary>
    private static async Task<IResult> SetPackage(
        Guid id, SetBillPackageRequest request, BillService bills, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, TimeProvider time,
        IEInvoiceRegister einvoices, CancellationToken ct)
    {
        if (await GuardAsync(id, db, guard, ct) is { } refused)
        {
            return refused;
        }

        var set = await bills.SetPackageAsync(id, request, ct);
        if (set.IsFailure)
        {
            return set.Error!.ToProblem();
        }

        return set.Value is { } asked
            ? TypedResults.Accepted($"/api/v1/approvals/{asked.Id}", asked)
            : await BillAsAccessedAsync(
                id, number => request.PackageId is null ? $"Took the package off bill {number}" : $"Viewed bill {number}", db, audit, time, einvoices, ct);
    }

    private static async Task<IResult> Refresh(
        Guid id, BillVersionRequest request, BillService bills, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, TimeProvider time,
        IEInvoiceRegister einvoices, CancellationToken ct) =>
        await ChangeAsync(id, async () =>
        {
            var refreshed = await bills.RefreshAsync(id, request.Version, ct);
            return refreshed.IsSuccess ? Result.Success() : refreshed.Error!;
        }, number => $"Refreshed bill {number}", db, guard, audit, time, einvoices, ct);

    private static async Task<IResult> ApplyDiscount(
        Guid id, ApplyDiscountRequest request, DiscountService discounts, HospitalDbContext db, PatientAccessGuard guard, CancellationToken ct) =>
        await GuardAsync(id, db, guard, ct) is { } refused ? refused : (await discounts.ApplyAsync(id, request, ct)).ToOk();

    private static async Task<IResult> FinalizeBill(
        Guid id, FinalizeBillRequest request, BillService bills, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, TimeProvider time,
        IEInvoiceRegister einvoices, CancellationToken ct) =>
        await ChangeAsync(id, () => bills.FinalizeAsync(id, request.Version, request.Paper, ct), number => $"Finalized bill {number}", db, guard, audit,
            time, einvoices, ct);

    private static async Task<IResult> Cancel(
        Guid id, CancelBillRequest request, BillService bills, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, TimeProvider time,
        IEInvoiceRegister einvoices, CancellationToken ct) =>
        await ChangeAsync(id, () => bills.CancelAsync(id, request, ct), number => $"Cancelled bill {number}", db, guard, audit, time, einvoices, ct);

    private static async Task<IResult> Discard(Guid id, uint version, BillService bills, HospitalDbContext db, PatientAccessGuard guard, CancellationToken ct) =>
        await GuardAsync(id, db, guard, ct) is { } refused ? refused : (await bills.DiscardDraftAsync(id, version, ct)).ToNoContent();

    /// <summary>Queues the bill's PDF to the patient's mobile number on WhatsApp; 204 once queued (the log shows delivery).</summary>
    private static async Task<IResult> SendOnWhatsApp(Guid id, BillSharing sharing, PatientAccessGuard guard, HospitalDbContext db, IAuditLogger audit, CancellationToken ct)
    {
        var patientId = await db.Set<Bill>().Where(b => b.Id == id).Select(b => (Guid?)b.PatientId).FirstOrDefaultAsync(ct);
        if (patientId is not { } patient)
        {
            return Error.NotFound(nameof(Bill), id).ToProblem();
        }

        var access = await guard.EnsureCanOpenAsync(patient, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        var sent = await sharing.SendAsync(id, ct);
        if (sent.IsSuccess)
        {
            await audit.PatientRecordAccessedAsync(patient, "Sent a bill to the patient on WhatsApp", ct);
        }

        return sent.ToNoContent();
    }

    private static async Task<IResult> RequestCreditNote(
        Guid id, IssueCreditNoteRequest request, RefundService refunds, HospitalDbContext db, PatientAccessGuard guard, CancellationToken ct) =>
        await GuardAsync(id, db, guard, ct) is { } refused
            ? refused
            : (await refunds.RequestCreditNoteAsync(id, request, ct)).ToHttpResult(approval => TypedResults.Accepted($"/api/v1/approvals/{approval.Id}", approval));

    private static async Task<IResult> RequestDebitNote(
        Guid id, IssueDebitNoteRequest request, DebitNoteService notes, HospitalDbContext db, PatientAccessGuard guard, CancellationToken ct) =>
        await GuardAsync(id, db, guard, ct) is { } refused
            ? refused
            : (await notes.RequestAsync(id, request, ct)).ToHttpResult(approval => TypedResults.Accepted($"/api/v1/approvals/{approval.Id}", approval));

    private static async Task<IResult> RequestReturnCredit(
        Guid id, CreditReturnsRequest request, ReturnCreditService returns, HospitalDbContext db, PatientAccessGuard guard, CancellationToken ct) =>
        await GuardAsync(id, db, guard, ct) is { } refused
            ? refused
            : (await returns.RequestAsync(id, request, ct)).ToHttpResult(approval => TypedResults.Accepted($"/api/v1/approvals/{approval.Id}", approval));

    /// <summary>
    /// The refusal of a bill whose patient the user may not open (404 for no such bill); null when the user may change it.
    /// Checked before the change: a bill the user may not see is not changed either.
    /// </summary>
    private static async Task<IResult?> GuardAsync(Guid id, HospitalDbContext db, PatientAccessGuard guard, CancellationToken ct)
    {
        var patientId = await db.Set<Bill>().Where(b => b.Id == id).Select(b => (Guid?)b.PatientId).FirstOrDefaultAsync(ct);
        if (patientId is not { } patient)
        {
            return Error.NotFound(nameof(Bill), id).ToProblem();
        }

        var access = await guard.EnsureCanOpenAsync(patient, ct);
        return access.IsFailure ? access.Error!.ToProblem() : null;
    }

    /// <summary>
    /// Makes a change to a bill of a patient the user may open, and answers with the bill as it is now, recorded as access to
    /// the patient's record with what was done (<paramref name="action"/>, given the bill's number or "(draft)").
    /// </summary>
    private static async Task<IResult> ChangeAsync(
        Guid id, Func<Task<Result>> change, Func<string, string> action, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, TimeProvider time,
        IEInvoiceRegister einvoices, CancellationToken ct)
    {
        if (await GuardAsync(id, db, guard, ct) is { } refused)
        {
            return refused;
        }

        var result = await change();
        return result.IsFailure ? result.Error!.ToProblem() : await BillAsAccessedAsync(id, action, db, audit, time, einvoices, ct);
    }

    /// <summary>The bill as it is now, recorded as access to the patient's record with what was done.</summary>
    private static async Task<IResult> BillAsAccessedAsync(
        Guid id, Func<string, string> action, HospitalDbContext db, IAuditLogger audit, TimeProvider time, IEInvoiceRegister einvoices, CancellationToken ct)
    {
        var detail = await BillQueries.DetailAsync(db, id, time, einvoices, ct);
        if (detail is null)
        {
            return Error.NotFound(nameof(Bill), id).ToProblem();
        }

        await audit.PatientRecordAccessedAsync(detail.PatientId, action(detail.BillNumber ?? "(draft)"), ct);
        return TypedResults.Ok(detail);
    }
}
