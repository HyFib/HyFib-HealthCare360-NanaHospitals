using System.Globalization;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Platform.Documents;

namespace HyFib.HealthCare360.Modules.Billing.Documents;

/// <summary>A row of the bill's totals. The strong rows are the amounts the patient acts on.</summary>
internal sealed record BillTotalRow(string Label, decimal Amount, bool Strong = false);

/// <summary>The GST of a tax invoice for one SAC code and rate. CGST and SGST are each charged at half the rate.</summary>
internal sealed record GstSummaryRow(string Sac, decimal Rate, decimal Taxable, decimal Cgst, decimal Sgst, decimal Igst = 0);

/// <summary>
/// Whom a bill is issued to when that is not the patient: a payer registered for GST, by name, GSTIN and address, as CGST
/// rule 46(d) asks a tax invoice to name a registered recipient (TPL-05).
/// </summary>
internal sealed record BillRecipient(string Name, string Gstin, string? Address);

/// <summary>
/// The A4 bill (MB-05, OPB, IPB): a tax invoice when any line carries GST, otherwise a bill of supply (most healthcare
/// services are exempt), an IP interim or final bill, or the estimate printed from a draft. It shows the hospital's name,
/// address and tax ids with its logo, the patient and payer, every line with its SAC code, package, discount and GST, the
/// totals with the payer's and the patient's share, the amount in words, the GST summary, the payments received
/// (advances adjusted included), the signature lines and the footer notes. A bill of a stay adds the stay's details, and an
/// IP final bill the account of the whole stay (<see cref="BillParticulars"/>). The counter prints this document and the
/// patient downloads it as a PDF, so both copies are the same. Ported from the staff app's A4 bill print; the 80 mm
/// counter copy stays in the browser. Its labels are in the language it is made in (<see cref="DocumentText"/>, PP-06):
/// the patient's on the portal and in messages, English at the counter; amounts, codes and dates print as they are.
/// </summary>
internal static class BillDocument
{
    // The staff app's A4 bill styles, with the logo added. The bill keeps that print's 12px base size (the reports use
    // 10pt), so the thirteen columns of a tax invoice fit across the page.
    private const string Styles = """
        .bill { font-size: 12px; }
        .einvoice { display: flex; gap: 10px; align-items: center; margin: 6px 0; font-size: 10px; }
        .einvoice-qr { width: 32mm; height: 32mm; }
        .irn { font-family: monospace; word-break: break-all; }
        .einvoice-due { border: 1.5px solid #333; border-radius: 4px; padding: 6px 8px; margin: 8px 0; font-weight: 700; }
        .hdr td { vertical-align: top; }
        .h-org { display: flex; gap: 10px; align-items: flex-start; }
        .h-logo { max-height: 18mm; max-width: 40mm; object-fit: contain; }
        .h-name { font-size: 15px; font-weight: 700; color: #045E80; }
        .h-title { font-size: 16px; font-weight: 700; text-transform: uppercase; letter-spacing: .5px; }
        .box { border: 1px solid #bbb; border-radius: 4px; padding: 6px 8px; margin: 8px 0; }
        .grid { display: grid; grid-template-columns: repeat(3, 1fr); gap: 2px 16px; }
        table.lines { margin-top: 6px; }
        table.lines th { border-bottom: 1px solid #555; font-size: 10.5px; background: #f2f2f2; }
        table.lines td { border-bottom: 1px solid #e3e3e3; font-size: 10.5px; }
        .num { text-align: right; white-space: nowrap; font-variant-numeric: tabular-nums; }
        .totals { width: 55%; margin-left: auto; margin-top: 8px; }
        .totals td { padding: 2px 4px; }
        .totals .strong td { font-weight: 700; border-top: 1px solid #555; font-size: 13px; }
        .words { margin-top: 6px; font-style: italic; }
        .tag { display: inline-block; border: 1px solid #555; border-radius: 3px; padding: 0 4px; font-size: 9px; margin-left: 4px; }
        .sign { margin-top: 36px; display: flex; justify-content: space-between; }
        .sign div { border-top: 1px solid #555; padding-top: 2px; min-width: 180px; text-align: center; }
        .stay-sign { margin-top: 0; padding-top: 38px; gap: 24px; }
        .stay-sign div { flex: 1; font-weight: 700; }
        .stay-sign .who { border: 0; padding: 0; font-weight: 400; }
        .stay-account { margin-top: 10px; }
        .stay-account tr.all td { font-weight: 700; border-top: 1px solid #555; }
        .lines tr.head td { font-weight: 700; font-size: 12px; border-bottom: 1px solid #555; padding-top: 9px; break-after: avoid; }
        .lines tr.head-total td { font-weight: 700; break-before: avoid; }
        .sign.one { justify-content: flex-end; }
        .reception { border-top: 1px dashed #333; margin-top: 16px; padding-top: 6px; font-size: 10.5px; }
        .reception .title { font-weight: 700; text-transform: uppercase; letter-spacing: .5px; margin-bottom: 3px; }
        .foot { margin-top: 12px; font-size: 9.5px; color: #555; }
        .stamp { position: fixed; top: 38%; left: 12%; font-size: 64px; color: rgba(200,0,0,.18); transform: rotate(-24deg); font-weight: 800; letter-spacing: 6px; }
        h3 { margin: 10px 0 4px; font-size: 12px; }

        """;

    /// <summary>
    /// The bill under the letterhead of the facility that issued it, as the template of its type says (HMS-04, TPL-07): its
    /// own type's, else the bills template; issued to its payer when that is registered for GST, else to the patient.
    /// </summary>
    public static async Task<PrintableDocument> BuildAsync(
        BillDetail bill, HospitalDbContext db, DocumentAssets assets, BillParticularsSource particulars, DocumentText text,
        CancellationToken cancellationToken, bool atTheCounter = false)
    {
        var letterhead = await assets.LetterheadAsync(bill.FacilityId, DocumentType(bill), cancellationToken);
        return Build(bill, letterhead, text, await RecipientAsync(db, bill, cancellationToken),
            await particulars.LoadAsync(bill, cancellationToken), atTheCounter);
    }

    /// <summary>
    /// The bill's recipient when that is not the patient: its payer, once registered for GST (a B2B supply, as its
    /// e-invoice and credit notes say too). Null for a bill to the patient, or to a payer with no GSTIN.
    /// </summary>
    public static async Task<BillRecipient?> RecipientAsync(HospitalDbContext db, BillDetail bill, CancellationToken cancellationToken)
    {
        if (bill.PayerId is not { } payerId)
        {
            return null;
        }

        var payer = await db.Set<Payer>().AsNoTracking().Where(p => p.Id == payerId)
            .Select(p => new { p.Name, p.Gstin, p.Address })
            .FirstOrDefaultAsync(cancellationToken);
        return payer is { Gstin.Length: > 0 } ? new BillRecipient(payer.Name, payer.Gstin, payer.Address) : null;
    }

    /// <summary>The type the bill prints as (TPL-07): an OP bill, an IP final bill, or an IP interim bill.</summary>
    public static string DocumentType(BillDetail bill) => bill.Type == BillType.InPatient
        ? bill.IsFinalBill ? PrintTemplateCatalog.IpBill : PrintTemplateCatalog.InterimBill
        : PrintTemplateCatalog.OpBill;

    /// <summary>
    /// The bill as staff print or download it (TPL-03, TPL-04): with the template and copies chosen. A finalized bill goes
    /// through the issued-document register, so its first print is the original and every later one a marked reprint with
    /// the original's template; a draft is an estimate, which no register keeps; a cancelled bill prints again as a reprint
    /// once issued, and else unmarked.
    /// </summary>
    public static Task<Result<PrintableDocument>> PrintAsync(
        BillDetail bill, DocumentChoice? choice, DocumentPrinter printer, HospitalDbContext db, DocumentAssets assets, BillParticularsSource particulars,
        CancellationToken cancellationToken)
    {
        Task<PrintableDocument> Build(CancellationToken ct) => BuildAsync(bill, db, assets, particulars, DocumentText.English, ct, atTheCounter: true);
        if (bill.Status == BillStatus.Draft || bill.BillNumber is not { } number)
        {
            return printer.PrintAsync(DocumentType(bill), bill.FacilityId, choice, Build, cancellationToken);
        }

        var issue = new DocumentIssue(DocumentType(bill), bill.Id, number, bill.FacilityId,
            CanIssue: bill.Status is not (BillStatus.Cancelled or BillStatus.Refunded), PatientId: bill.PatientId);
        return printer.IssueAsync(issue, choice, Build, cancellationToken);
    }

    /// <summary>
    /// The bill as its template says (TPL-02): the optional sections it leaves out (payments, amount in words, tariff, notes,
    /// signature lines) do not print; what the law asks of an invoice (the tax ids, the recipient, SAC codes, the GST, a
    /// device's particulars) always does.
    /// </summary>
    public static PrintableDocument Build(
        BillDetail bill, DocumentLetterhead letterhead, DocumentText? text = null, BillRecipient? recipient = null, BillParticulars? particulars = null,
        bool atTheCounter = false)
    {
        text ??= DocumentText.English;
        particulars ??= new BillParticulars();
        var template = letterhead.Template;
        var title = Title(bill, text, recipient);
        // "This is a computer-generated tax invoice": the title inside the sentence, in lower case in English.
        var closing = text.Format("doc.bill.computer_generated", ("title", text.IsEnglish ? LowerFirst(title) : title))
            + (letterhead.Note is { } note ? $" {note}" : "");
        var notes = string.IsNullOrWhiteSpace(bill.Notes) || !template.Shows(PrintTemplateCatalog.SectionNotes)
            ? Html.Empty
            : Html.Of($"<div class=\"foot\">{Html.Lines(bill.Notes)}</div>");
        var showsWords = template.Shows(PrintTemplateCatalog.SectionAmountInWords);
        var words = showsWords
            ? Html.Of($"<div class=\"words\">{InWords(bill, particulars.Account is not null, text)}</div>")
            : Html.Empty;
        var sign = template.Shows(PrintTemplateCatalog.SectionSignatureLines)
            ? SignatureLines(bill, particulars, text)
            : Html.Empty;
        return new PrintableDocument
        {
            Title = bill.BillNumber is { } number ? $"{title} {number}" : title,
            FileName = FileName(bill),
            Footer = Footer(bill, text),
            Language = text.Language,
            Styles = Styles,
            Template = letterhead.Template,
            Body = Html.Of($"""
                <div class="bill">
                  {Stamp(bill, text)}
                  {Header(letterhead, title, [(text["doc.bill.number"], bill.BillNumber ?? text["doc.bill.draft"]), (text["doc.date"], DocumentFormat.DateTime(bill.FinalizedAt ?? bill.CreatedAt))], text)}
                  {PatientBox(bill, particulars, text, template.Shows(PrintTemplateCatalog.SectionTariff))}
                  {RecipientBox(bill, recipient, text)}
                  {EInvoiceBox(bill, text)}
                  {Cancellation(bill, text)}
                  {(HasHeads(bill) ? HeadsTable(bill, text) : LinesTable(bill, text))}
                  <div class="keep">
                    {(HasHeads(bill) ? Html.Of($"<h3>{text["doc.bill.abstract"]}</h3>") : Html.Empty)}
                    {TotalsTable(bill, particulars.Account is not null, text)}
                    {words}
                  </div>
                  {GstTable(bill, text)}
                  {(template.Shows(PrintTemplateCatalog.SectionPayments) ? PaymentsTable(bill, text) : Html.Empty)}
                  {(particulars.Account is { } account ? StayAccountBlock(bill, account, showsWords, text) : Html.Empty)}
                  {notes}
                  <div class="keep">
                    {sign}
                    <div class="foot">{closing}</div>
                  </div>
                  {(atTheCounter ? ReceptionCopy(bill, particulars, text) : Html.Empty)}
                </div>
                """),
        };
    }

    /// <summary>
    /// The IRN the Invoice Registration Portal gave a B2B tax invoice, with its acknowledgement and the signed QR code
    /// (GST rule 48(4)), which the invoice must carry. In its place, a bill due an IRN that has none says it is not a valid
    /// tax invoice for the buyer (rule 48(5)): not yet, while its IRN is to come; not at all, once its IRN was cancelled on
    /// the portal. Nothing on a bill that is not an e-invoice.
    /// </summary>
    private static Html EInvoiceBox(BillDetail bill, DocumentText text)
    {
        if (bill.EInvoice is not { } e)
        {
            return bill.MissingIrn switch
            {
                MissingIrn.Pending => Html.Of($"<div class=\"einvoice-due keep\">{text["doc.bill.einvoice_pending"]}</div>"),
                MissingIrn.IrnCancelled => Html.Of($"<div class=\"einvoice-due keep\">{text["doc.bill.einvoice_irn_cancelled"]}</div>"),
                _ => Html.Empty,
            };
        }

        return Html.Of($"""
            <div class="einvoice keep">
              {Html.Image(ImageData.FromDataUri(e.QrCodeSvg), text["doc.bill.einvoice_qr"], "einvoice-qr")}
              <div>
                <div>{text["doc.bill.irn"]}: <span class="irn">{e.Irn}</span></div>
                <div>{text["doc.bill.ack_no"]}: {e.AckNo} · {text["doc.bill.ack_date"]}: {DocumentFormat.DateTime(e.AckDate)}</div>
              </div>
            </div>
            """);
    }

    /// <summary>
    /// The title by the supply (TPL-05): "Tax invoice" when any line carries GST, otherwise "Bill of supply" (CGST rule 49);
    /// "Invoice-cum-bill of supply" when GST is charged on some lines and others are exempt, to a recipient not registered
    /// for GST (rule 46A). IP bills add "IP bill" or "IP final bill"; the OP bills of a visit billed apart add which one it is.
    /// A draft is an estimate, not a bill.
    /// </summary>
    public static string Title(BillDetail bill, DocumentText? text = null, BillRecipient? recipient = null)
    {
        text ??= DocumentText.English;
        if (bill.Status == BillStatus.Draft)
        {
            return text["doc.bill.estimate"];
        }

        var kind = !bill.IsTaxInvoice ? text["doc.bill.bill_of_supply"]
            : recipient is null && bill.Lines.Any(l => l.TaxRate == 0) ? text["doc.bill.invoice_cum_bill_of_supply"]
            : text["doc.bill.tax_invoice"];
        return bill.Type == BillType.InPatient ? $"{kind} · {(bill.IsFinalBill ? text["doc.bill.ip_final_bill"] : text["doc.bill.ip_bill"])}"
            : OpKindName(bill, text) is { } name ? $"{kind} · {name}"
            : kind;
    }

    /// <summary>
    /// "Consultation bill" or "Investigation bill"; "OP bill" when it is neither, as for a dressing alone; null for a bill of
    /// all the visit's services, which needs no name.
    /// </summary>
    private static string? OpKindName(BillDetail bill, DocumentText text) => bill.OpKind switch
    {
        OpBillKind.Investigation => text["doc.bill.investigation_bill"],
        OpBillKind.Consultation => bill.Lines.Any(l => l.Category is ServiceCategory.Consultation or ServiceCategory.DoctorVisit)
            ? text["doc.bill.consultation_bill"]
            : text["doc.bill.op_bill"],
        _ => null,
    };

    /// <summary>
    /// "Maharashtra (27)": a GST state by name and code, as an invoice writes the recipient's state and the place of supply.
    /// An unknown code prints as it is.
    /// </summary>
    public static string StateLabel(string? code) =>
        code is null ? DocumentFormat.Missing : $"{Gstin.States.GetValueOrDefault(code, code)} ({code})";

    /// <summary>The word printed across every page of a copy that is not a valid bill.</summary>
    public static string? Watermark(BillDetail bill, DocumentText? text = null) => bill.Status switch
    {
        BillStatus.Cancelled or BillStatus.Refunded => (text ?? DocumentText.English)["doc.bill.stamp_cancelled"],
        BillStatus.Draft => (text ?? DocumentText.English)["doc.bill.stamp_draft"],
        _ => null,
    };

    /// <summary>"bill-NHOB260000001"; a draft has no number yet: "bill-draft-NH26000123-2026-09-25".</summary>
    public static string FileName(BillDetail bill) => bill.BillNumber is { } number
        ? $"bill-{number}"
        : $"bill-draft-{bill.Uhid ?? "patient"}-{DocumentFormat.ToIst(bill.CreatedAt).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";

    /// <summary>"Ravi Kumar · UHID NH26000123 · Bill NHOB260000001", at the foot of every page.</summary>
    public static string Footer(BillDetail bill, DocumentText? text = null)
    {
        text ??= DocumentText.English;
        return string.Join(" · ", new[]
        {
            bill.PatientName,
            bill.Uhid is { } uhid ? $"UHID {uhid}" : null,
            bill.BillNumber is { } number ? text.Format("doc.bill.footer_number", ("number", number)) : text["doc.bill.estimate"],
        }.Where(part => !string.IsNullOrWhiteSpace(part)));
    }

    /// <summary>
    /// On a bill of a stay the abstract first, what its services come to under each head; then, on any bill, from the gross
    /// amount to the net amount, the payer's and the patient's share, credits, and (once finalized) what
    /// was paid and what is still due or to be refunded. A bill that prints its stay's account
    /// (<paramref name="withStayAccount"/>) leaves what was paid and is due to it, so that one balance prints, not two.
    /// </summary>
    public static IReadOnlyList<BillTotalRow> Totals(BillDetail bill, DocumentText? text = null, bool withStayAccount = false)
    {
        text ??= DocumentText.English;
        var rows = new List<BillTotalRow>();
        if (HasHeads(bill))
        {
            // The abstract: what each head comes to, before the bill's own totals.
            rows.AddRange(Heads.Select(h => (h.Abstract, Lines: bill.Lines.Where(l => l.Head == h.Head).ToList()))
                .Where(h => h.Lines.Count > 0)
                .Select(h => new BillTotalRow(text[h.Abstract], h.Lines.Sum(l => l.GrossAmount))));
        }

        rows.Add(new(text["doc.bill.gross_amount"], bill.GrossAmount));
        if (bill.PackageCoveredAmount != 0)
        {
            rows.Add(new(text["doc.bill.less_package"], -bill.PackageCoveredAmount));
        }

        if (bill.TariffDiscountAmount != 0)
        {
            rows.Add(new(text["doc.bill.less_tariff"], -bill.TariffDiscountAmount));
        }

        var staffDiscount = bill.LineDiscountAmount + bill.BillDiscountAmount;
        if (staffDiscount != 0)
        {
            rows.Add(new(
                string.IsNullOrWhiteSpace(bill.DiscountReason) ? text["doc.bill.less_discount"] : text.Format("doc.bill.less_discount_reason", ("reason", bill.DiscountReason)),
                -staffDiscount));
        }

        if (bill.FreeTreatmentReason is { } reason)
        {
            // Free of cost by law: what the services were worth, with the law and the MLC entry, never the offence.
            rows.Add(new(text.Format("doc.bill.free_treatment", ("reason", reason)), -bill.FreeTreatmentAmount));
        }

        if (bill.IsTaxInvoice)
        {
            rows.Add(new(text["doc.bill.taxable_value"], bill.TaxableAmount));
            if (IsInterState(bill))
            {
                rows.Add(new("IGST", bill.IgstAmount));
            }
            else
            {
                rows.Add(new("CGST", bill.CgstAmount));
                rows.Add(new("SGST", bill.SgstAmount));
            }
        }

        if (bill.RoundOffAmount != 0)
        {
            rows.Add(new(text["doc.bill.round_off"], bill.RoundOffAmount));
        }

        rows.Add(new(text[withStayAccount ? "doc.bill.net_amount_this_bill" : "doc.bill.net_amount"], bill.NetAmount, Strong: true));
        if (bill.PayerAmount != 0)
        {
            rows.Add(new(text.Format("doc.bill.payable_by", ("payer", bill.PayerName ?? text["doc.bill.insurer"])), bill.PayerAmount));
            rows.Add(new(text["doc.bill.payable_by_patient"], bill.PatientAmount, Strong: true));
        }

        if (bill.CreditAmount != 0)
        {
            rows.Add(new(text["doc.bill.credit_notes"], -bill.CreditAmount));
        }

        if (bill.Status != BillStatus.Draft && !withStayAccount)
        {
            rows.Add(new(text["doc.bill.paid"], bill.PaidAmount));
            if (bill.RefundedAmount != 0)
            {
                rows.Add(new(text["doc.bill.refunded"], -bill.RefundedAmount));
            }

            rows.Add(bill.RefundableAmount > 0
                ? new(text["doc.bill.refundable"], bill.RefundableAmount, Strong: true)
                : new(text["doc.bill.balance_due"], bill.DueAmount, Strong: true));
        }

        return rows;
    }

    /// <summary>GST by SAC code and rate, as a tax invoice must show it; exempt lines are left out.</summary>
    public static IReadOnlyList<GstSummaryRow> GstSummary(IEnumerable<BillLineDto> lines) =>
        lines.Where(l => l.TaxRate > 0)
            .GroupBy(l => (Sac: l.SacCode ?? "", l.TaxRate))
            .Select(g => new GstSummaryRow(
                g.Key.Sac.Length > 0 ? g.Key.Sac : DocumentFormat.Missing, g.Key.TaxRate, g.Sum(l => l.TaxableAmount), g.Sum(l => l.CgstAmount),
                g.Sum(l => l.SgstAmount), g.Sum(l => l.IgstAmount)))
            .ToList();

    /// <summary>
    /// A bill charged as a supply to another state, finalized so before every bill was supplied in the facility's state:
    /// the whole GST is IGST.
    /// </summary>
    public static bool IsInterState(BillDetail bill) => bill.IgstAmount != 0 || bill.Lines.Any(l => l.IgstAmount != 0);

    /// <summary>
    /// The bill's own header (not the reports' letterhead): logo, name, address, contact, tax ids and registration on the
    /// left; the title with the number and date on the right. On pre-printed stationery the left keeps only the tax ids,
    /// which a tax invoice must show whatever the paper has on it.
    /// </summary>
    public static Html Header(DocumentLetterhead letterhead, string title, IReadOnlyList<(string Label, string Value)> meta, DocumentText? text = null)
    {
        text ??= DocumentText.English;
        var contact = string.Join(" · ", new[] { letterhead.Phone is { } phone ? text.Format("doc.phone", ("phone", phone)) : null, letterhead.Email }.Where(c => c is not null));
        var tax = string.Join(" · ", new[] { letterhead.Gstin is { } gstin ? $"GSTIN {gstin}" : null, letterhead.Pan is { } pan ? $"PAN {pan}" : null }.Where(t => t is not null));
        if (!letterhead.Template.PrintsLetterhead)
        {
            return Html.Of($"""
                <table class="hdr"><tr>
                  <td>{Muted(tax)}</td>
                  <td class="right">
                    <div class="h-title">{title}</div>
                    {meta.Select(m => Html.Of($"<div>{m.Label}: <b>{m.Value}</b></div>"))}
                  </td>
                </tr></table>
                """);
        }

        return Html.Of($"""
            <table class="hdr"><tr>
              <td>
                <div class="h-org">
                  {Html.Image(letterhead.Logo, "", "h-logo")}
                  <div>
                    <div class="h-name">{letterhead.LegalName ?? letterhead.Name}</div>
                    {Muted(letterhead.Address)}
                    {Muted(contact)}
                    {Muted(tax)}
                    {Muted(letterhead.RegistrationNumber is { } registration ? text.Format("doc.bill.registration", ("number", registration)) : null)}
                  </div>
                </div>
              </td>
              <td class="right">
                <div class="h-title">{title}</div>
                {meta.Select(m => Html.Of($"<div>{m.Label}: <b>{m.Value}</b></div>"))}
              </td>
            </tr></table>
            """);
    }

    /// <summary>
    /// The amount in words, which says what the totals above it end on: the balance due once a payment or a credit note has
    /// left part of the bill to pay, what the patient paid when nothing is, and otherwise what the patient is to pay. A final
    /// bill that prints the account of the stay (<paramref name="hasStayAccount"/>) stops at its net amount, as an estimate
    /// and a bill that no longer stands do.
    /// </summary>
    public static string InWords(BillDetail bill, bool hasStayAccount, DocumentText? text = null)
    {
        text ??= DocumentText.English;
        var (label, amount) = (hasStayAccount || bill.Status is BillStatus.Draft or BillStatus.Cancelled or BillStatus.Refunded, bill.DueAmount) switch
        {
            (true, _) => ("doc.bill.payable_by_patient_words", bill.PatientAmount),
            (_, <= 0m) when bill.PaidAmount > 0 => ("doc.bill.paid_by_patient_words", bill.PaidAmount),
            (_, var due) when due != bill.PatientAmount => ("doc.bill.balance_due_words", due),
            _ => ("doc.bill.payable_by_patient_words", bill.PatientAmount),
        };
        return text.Format(label, ("words", AmountInWords.Rupees(amount)));
    }

    /// <summary>"Cash + Upi" (a receipt's mode summary) as words: "Cash + UPI".</summary>
    public static string ModesLabel(string? summary, DocumentText? text = null) => string.IsNullOrWhiteSpace(summary)
        ? DocumentFormat.Missing
        : string.Join(" + ", summary.Split('+', StringSplitOptions.TrimEntries).Select(mode => ModeLabel(mode, text ?? DocumentText.English)));

    /// <summary>The status in words; a status added later without words of its own prints its name.</summary>
    public static string StatusLabel(BillStatus status, DocumentText? text = null) => Label(text, status switch
    {
        BillStatus.Draft => "doc.bill.status.draft",
        BillStatus.Finalized => "doc.bill.status.unpaid",
        BillStatus.PartiallyPaid => "doc.bill.status.partly_paid",
        BillStatus.Paid => "doc.bill.status.paid",
        BillStatus.Cancelled => "doc.bill.status.cancelled",
        BillStatus.Refunded => "doc.bill.status.refunded",
        _ => null,
    }) ?? status.ToString();

    /// <summary>The payer type in words; a type added later without words of its own prints its name.</summary>
    public static string PayerLabel(PayerType payerType, DocumentText? text = null) => Label(text, payerType switch
    {
        PayerType.Self => "doc.bill.payer.self",
        PayerType.Insurance => "doc.bill.payer.insurance",
        PayerType.Corporate => "doc.bill.payer.corporate",
        PayerType.GovernmentScheme => "doc.bill.payer.government_scheme",
        PayerType.Staff => "doc.bill.payer.staff",
        PayerType.Charity => "doc.bill.payer.charity",
        _ => null,
    }) ?? payerType.ToString();

    private static Html Stamp(BillDetail bill, DocumentText text) =>
        Watermark(bill, text) is { } stamp ? Html.Of($"<div class=\"stamp\">{stamp}</div>") : Html.Empty;

    // The tariff, package and co-pay print unless the template leaves them out.
    private static Html PatientBox(BillDetail bill, BillParticulars particulars, DocumentText text, bool showsTariff)
    {
        var ageSex = string.Join(" / ", new[] { particulars.Age, GenderShort(particulars.Gender) }.Where(part => part is not null));
        var stay = particulars.Stay;
        var tariff = !showsTariff || string.IsNullOrWhiteSpace(bill.TariffPlanName) ? Html.Empty : Html.Of($"<div>{text["doc.bill.tariff"]}: {bill.TariffPlanName}</div>");
        var coPay = showsTariff && bill.CoPayPercent > 0 ? Html.Of($"<div>{text["doc.bill.co_pay"]}: {Percent(bill.CoPayPercent)}</div>") : Html.Empty;
        var package = showsTariff && bill.Package is { } p ? Html.Of($"<div>{text["doc.bill.package"]}: {p.Name}</div>") : Html.Empty;
        return Html.Of($"""
            <div class="box grid">
              <div>{text["doc.patient"]}: <b>{bill.PatientName ?? DocumentFormat.Missing}</b></div>
              <div>UHID: <b>{bill.Uhid ?? DocumentFormat.Missing}</b></div>
              {Field(text["doc.age_sex"], ageSex)}
              {Field(text["doc.bill.mobile"], particulars.Mobile)}
              {Field(text["doc.bill.opd_number"], stay is null ? particulars.OpNumber : null)}
              {Field(text["doc.bill.ipd_number"], stay?.AdmissionNumber)}
              {Field(text["doc.discharge.admitted_at"], stay is null ? null : DocumentFormat.DateTime(stay.AdmittedAt))}
              {DischargeField(bill, stay, text)}
              {Field(text["doc.discharge.bed"], stay is null ? null : BedText(stay, text))}
              {Field(text["doc.bill.doctor"], particulars.Doctor)}
              {Field(text["doc.bill.department"], stay?.Department)}
              {Field(text["doc.bill.procedure"], stay is null ? null : string.Join(", ", stay.Procedures))}
              {(PayMode(bill, text) is { } mode
                  ? Html.Of($"<div>{text["doc.bill.pay_mode"]}: <b>{mode}</b></div>")
                  : Html.Of($"<div>{text["doc.bill.status"]}: {StatusLabel(bill.Status, text)}</div><div>{text["doc.bill.payer"]}: {bill.PayerName ?? PayerLabel(bill.PayerType, text)}</div>"))}
              {tariff}
              {package}
              {coPay}
            </div>
            """);
    }

    /// <summary>
    /// Whether a self-paying patient's OP bill is paid: "Full paid", or "Hold" while any of it is due, the hospital's only two
    /// words for it (Nana Hospitals, 22 Dec 2026). It prints in place of the status and the payer; the amounts paid and due
    /// are in the totals, and how it was paid in the payments. Null for a bill that prints those instead: one another payer
    /// shares or covers, a bill of a stay, an estimate, and a bill that no longer stands.
    /// </summary>
    public static string? PayMode(BillDetail bill, DocumentText? text = null)
    {
        text ??= DocumentText.English;
        return bill.Type != BillType.OutPatient || bill.Status is BillStatus.Draft or BillStatus.Cancelled or BillStatus.Refunded
            || bill.PayerType != PayerType.Self || bill.PayerId is not null || bill.PayerName is not null
                ? null
                : text[bill.DueAmount > 0 ? "doc.bill.pay_mode.hold" : "doc.bill.pay_mode.full_paid"];
    }

    private static Html Field(string label, string? value) =>
        string.IsNullOrWhiteSpace(value) ? Html.Empty : Html.Of($"<div>{label}: {value}</div>");

    // The date the patient left, or, on a bill made before that, when the discharge began: never one for the other.
    private static Html DischargeField(BillDetail bill, BillStay? stay, DocumentText text) => stay switch
    {
        null => Html.Empty,
        { DischargedAt: { } left } => Field(text["doc.discharge.discharged_at"], DocumentFormat.DateTime(left)),
        { DischargeAdvisedAt: { } advised } => Field(text["doc.bill.discharge_advised"], DocumentFormat.DateTime(advised)),
        _ when bill.IsFinalBill => Field(text["doc.discharge.discharged_at"], text["doc.discharge.not_discharged"]),
        _ => Html.Empty,
    };

    // The bed the patient was in last, with the beds before it when the patient was moved.
    private static string? BedText(BillStay stay, DocumentText text) => stay.Beds.Count switch
    {
        0 => null,
        1 => stay.Beds[0],
        _ => text.Format("doc.bill.bed_moved", ("bed", stay.Beds[^1]), ("earlier", string.Join(", ", stay.Beds.Take(stay.Beds.Count - 1)))),
    };

    private static string? GenderShort(Gender? gender) => gender switch
    {
        Gender.Male => "M",
        Gender.Female => "F",
        Gender.Other => "O",
        _ => null,
    };

    /// <summary>
    /// The bill's signature lines. A bill of a stay is signed by who billed it (named: the user who finalized it), who checked
    /// it and the cashier, who sign without a printed name; any other bill by the authorised signatory. The patient signs neither.
    /// </summary>
    private static Html SignatureLines(BillDetail bill, BillParticulars particulars, DocumentText text) => bill.Type == BillType.InPatient
        ? Html.Of($"""
            <div class="sign stay-sign">
              <div>{text["doc.bill.sign_billed_by"]}{(particulars.BilledBy is { } name ? Html.Of($"<div class=\"who\">{name}</div>") : Html.Empty)}</div>
              <div>{text["doc.bill.sign_checked_by"]}</div>
              <div>{text["doc.bill.sign_cashier"]}</div>
            </div>
            """)
        : Html.Of($"<div class=\"sign one\"><div>{text["doc.bill.sign_authorised"]}</div></div>");

    /// <summary>
    /// The reception copy: a strip at the end of the same page, below a line to cut along, that the counter keeps with the
    /// bill's number, the patient and the amounts. Nobody signs it (Nana Hospitals, 22 Dec 2026). A bill printed at the counter
    /// has it; a patient's own copy does not, nor does an estimate or a bill that no longer stands.
    /// </summary>
    private static Html ReceptionCopy(BillDetail bill, BillParticulars particulars, DocumentText text)
    {
        if (bill.Status is BillStatus.Draft or BillStatus.Cancelled or BillStatus.Refunded)
        {
            return Html.Empty;
        }

        // From the net amount on, the stay's totals on its final bill, else the bill's own.
        IEnumerable<BillTotalRow> amounts = particulars.Account is { } account
            ? StayTotals(bill, account, text)
            : Totals(bill, text).SkipWhile(row => row.Label != text["doc.bill.net_amount"]);
        return Html.Of($"""
            <div class="reception keep">
              <div class="title">{text["doc.bill.reception_copy"]}{(OpKindName(bill, text) is { } name ? $" · {name}" : "")}</div>
              <div class="grid">
                <div>{text["doc.bill.number"]}: <b>{bill.BillNumber}</b></div>
                <div>{text["doc.date"]}: {DocumentFormat.DateTime(bill.FinalizedAt ?? bill.CreatedAt)}</div>
                {Field(text["doc.bill.sign_billed_by"], particulars.BilledBy)}
                <div>{text["doc.patient"]}: <b>{bill.PatientName ?? DocumentFormat.Missing}</b></div>
                <div>UHID: <b>{bill.Uhid ?? DocumentFormat.Missing}</b></div>
                {Field(text["doc.bill.ipd_number"], particulars.Stay?.AdmissionNumber)}
                {Field(text["doc.bill.opd_number"], particulars.Stay is null ? particulars.OpNumber : null)}
                {Field(text["doc.bill.pay_mode"], PayMode(bill, text))}
                {Html.Join(amounts.Select(row => Html.Of($"<div>{row.Label}: {(row.Strong ? Html.Of($"<b>{DocumentFormat.Money(row.Amount)}</b>") : Html.Of($"{DocumentFormat.Money(row.Amount)}"))}</div>")))}
              </div>
            </div>
            """);
    }

    /// <summary>
    /// The account of the whole stay, on its final bill: each bill of the stay with the days of its services, what they come
    /// to together, the advances, and what is left to pay or to refund.
    /// </summary>
    private static Html StayAccountBlock(BillDetail bill, StayAccount account, bool showsWords, DocumentText text)
    {
        var bills = account.Bills.Select(b => Html.Of($"""
            <tr><td>{b.Number ?? text["doc.bill.draft"]} ({(b.Id == bill.Id ? text["doc.bill.stay.this_bill"] : b.IsFinal ? text["doc.bill.ip_final_bill"] : text["doc.bill.stay.interim_bill"])})</td><td>{DocumentFormat.Date(b.Date)}</td><td>{Days(b.From, b.To)}</td><td class="num">{DocumentFormat.Money(b.Net)}</td></tr>
            """));
        var advances = account.Advances.Count == 0
            ? Html.Empty
            : Html.Of($"""
                <section class="keep">
                  <h3>{text["doc.bill.stay.advances"]}</h3>
                  <table class="lines">
                    <thead><tr><th>{text["doc.bill.receipt"]}</th><th>{text["doc.date"]}</th><th>{text["doc.bill.mode"]}</th><th class="num">{text["doc.bill.amount"]}</th></tr></thead>
                    <tbody>{account.Advances.Select(a => Html.Of($"<tr><td>{a.ReceiptNumber}</td><td>{DocumentFormat.DateTime(a.ReceivedAt)}</td><td>{ModesLabel(a.Modes, text)}</td><td class=\"num\">{DocumentFormat.Money(a.Amount)}</td></tr>"))}</tbody>
                  </table>
                </section>
                """);
        // Where one counter refunds and the other is paid, no one amount is what changes hands, so none is put in words.
        var words = showsWords && account.BalanceWithPharmacy > 0 && !account.RefundBesidePharmacyDue
            ? Html.Of($"<div class=\"words\">{text.Format("doc.bill.stay.balance_words", ("words", AmountInWords.Rupees(account.BalanceWithPharmacy)))}</div>")
            : Html.Empty;
        return Html.Of($"""
            <div class="stay-account">
              <section class="keep">
                <h3>{text["doc.bill.stay.title"]}</h3>
                <table class="lines">
                  <thead><tr><th>{text["doc.bill.stay.bill"]}</th><th>{text["doc.date"]}</th><th>{text["doc.bill.stay.services"]}</th><th class="num">{text["doc.bill.amount"]}</th></tr></thead>
                  <tbody>{bills}<tr class="all"><td colspan="3">{text["doc.bill.stay.charges"]}</td><td class="num">{DocumentFormat.Money(account.Charges)}</td></tr></tbody>
                </table>
              </section>
              {PharmacyBlock(account, text)}
              {advances}
              <div class="keep">
                {Rows(StayTotals(bill, account, text))}
                {words}
              </div>
            </div>
            """);
    }

    /// <summary>
    /// The stay's pharmacy, its two kinds apart: what was issued to the ward, which the hospital's bills charge, and the
    /// counter's credit bills still owed, which are the pharmacy's own invoices. Nothing when the stay has neither.
    /// </summary>
    private static Html PharmacyBlock(StayAccount account, DocumentText text)
    {
        if (account.WardMedicines == 0 && account.PharmacyBills.Count == 0)
        {
            return Html.Empty;
        }

        var ward = account.WardMedicines == 0
            ? Html.Empty
            : Html.Of($"<tr><td>{text["doc.bill.stay.ward_medicines"]}</td><td></td><td class=\"num\">{DocumentFormat.Money(account.WardMedicines)}</td></tr>");
        var counter = account.PharmacyBills.Select(b => Html.Of(
            $"<tr><td>{text.Format("doc.bill.stay.counter_bill", ("number", b.InvoiceNumber))}</td><td>{DocumentFormat.Date(b.SoldAt)}</td><td class=\"num\">{DocumentFormat.Money(b.Due)}</td></tr>"));
        var note = account.PharmacyBills.Count == 0
            ? Html.Empty
            : Html.Of($"<div class=\"muted\">{text["doc.bill.stay.counter_note"]}</div>");
        return Html.Of($"""
            <section class="keep">
              <h3>{text["doc.bill.stay.pharmacy"]}</h3>
              <table class="lines">
                <thead><tr><th>{text["doc.bill.stay.services"]}</th><th>{text["doc.date"]}</th><th class="num">{text["doc.bill.amount"]}</th></tr></thead>
                <tbody>{ward}{counter}</tbody>
              </table>
              {note}
            </section>
            """);
    }

    /// <summary>
    /// From what the hospital charged for the stay to what is left to pay for it, or to refund. With the pharmacy's credit
    /// bills in it, what to pay or get back at each counter follows; the two always come to that balance.
    /// </summary>
    public static IReadOnlyList<BillTotalRow> StayTotals(BillDetail bill, StayAccount account, DocumentText? text = null)
    {
        text ??= DocumentText.English;
        var rows = new List<BillTotalRow> { new(text["doc.bill.stay.charges"], account.Charges) };
        void Add(string label, decimal amount)
        {
            if (amount != 0)
            {
                rows.Add(new(label, amount));
            }
        }

        if (account.PharmacyDue != 0)
        {
            rows.Add(new(text["doc.bill.stay.add_pharmacy"], account.PharmacyDue));
            rows.Add(new(text["doc.bill.stay.total"], account.Charges + account.PharmacyDue, Strong: true));
        }

        Add(text.Format("doc.bill.stay.less_payer", ("payer", bill.PayerName ?? text["doc.bill.insurer"])), -account.PayerShare);
        Add(text["doc.bill.stay.debit_notes"], account.Debits);
        Add(text["doc.bill.credit_notes"], -account.Credits);
        Add(text["doc.bill.stay.less_advances"], -account.AdvanceReceived);
        Add(text["doc.bill.stay.advance_refunded"], account.AdvanceRefunded);
        Add(text["doc.bill.stay.less_payments"], -account.OtherPayments);
        if (account.PharmacyDue == 0)
        {
            rows.Add(account.Balance < 0
                ? new(text["doc.bill.refundable"], -account.Balance, Strong: true)
                : new(text["doc.bill.stay.balance"], account.Balance, Strong: true));
            return rows;
        }

        rows.Add(account.BalanceWithPharmacy < 0
            ? new(text["doc.bill.stay.net_refund"], -account.BalanceWithPharmacy)
            : new(text["doc.bill.stay.balance"], account.BalanceWithPharmacy, Strong: !account.RefundBesidePharmacyDue));
        rows.Add(account.Balance < 0
            ? new(text["doc.bill.stay.refund_at_billing"], -account.Balance, Strong: true)
            : new(text["doc.bill.stay.pay_at_billing"], account.Balance, Strong: true));
        rows.Add(new(text["doc.bill.stay.pay_at_pharmacy"], account.PharmacyDue, Strong: true));
        return rows;
    }

    // "12 Dec 2026 to 14 Dec 2026", or the one day.
    private static string Days(DateOnly? from, DateOnly? to) => from == to
        ? DocumentFormat.Date(from)
        : $"{DocumentFormat.Date(from)} – {DocumentFormat.Date(to)}";

    /// <summary>
    /// Whom the bill is issued to and where it is supplied (CGST rule 46(d), (e), (m), (o); TPL-05): a payer registered for
    /// GST by name, GSTIN, address and the state of its GSTIN, else the patient (named above) with the state recorded as the
    /// place of supply; on a tax invoice, the place of supply and that no tax is payable on reverse charge (a hospital's
    /// supplies never are). Statutory, so no template leaves it out. An estimate is no invoice, so a draft has none, and a
    /// bill of supply to the patient asks for nothing more than the patient's name above (rule 49).
    /// </summary>
    private static Html RecipientBox(BillDetail bill, BillRecipient? recipient, DocumentText text)
    {
        if (bill.Status == BillStatus.Draft || (recipient is null && !bill.IsTaxInvoice))
        {
            return Html.Empty;
        }

        var state = recipient is null ? bill.PlaceOfSupply : Gstin.StateCode(recipient.Gstin) ?? bill.PlaceOfSupply;
        var billedTo = recipient is null
            ? Html.Empty
            : Html.Of($"""
                <div>{text["doc.bill.billed_to"]}: <b>{recipient.Name}</b></div>
                <div>GSTIN: <b>{recipient.Gstin}</b></div>
                {(recipient.Address is { } address ? Html.Of($"<div>{address}</div>") : Html.Empty)}
                """);
        var supply = bill.IsTaxInvoice
            ? Html.Of($"""
                <div>{text.Format("doc.bill.place_of_supply", ("state", StateLabel(bill.PlaceOfSupply)))}</div>
                <div>{text["doc.bill.reverse_charge_no"]}</div>
                """)
            : Html.Empty;
        return Html.Of($"""
            <div class="box grid recipient">
              {billedTo}
              <div>{text.Format("doc.bill.state", ("state", StateLabel(state)))}</div>
              {supply}
            </div>
            """);
    }

    private static Html Cancellation(BillDetail bill, DocumentText text) => bill.Status is BillStatus.Cancelled or BillStatus.Refunded
        ? Html.Of($"<div class=\"box\"><b>{text["doc.bill.cancelled"]}</b> {text.Format("doc.bill.cancelled_on", ("at", DocumentFormat.DateTime(bill.CancelledAt)))}{(string.IsNullOrWhiteSpace(bill.CancelReason) ? "" : $": {bill.CancelReason}")}</div>")
        : Html.Empty;

    /// <summary>
    /// Which amount columns the bill's lines need: the package column only when a package covers something, the discount column
    /// only when a line has a discount, the net column only when it can differ from the amount; the GST columns only on a tax
    /// invoice.
    /// </summary>
    private readonly record struct LineColumns(bool Package, bool Discount, bool Tax, bool Igst, bool Net)
    {
        public static LineColumns Of(BillDetail bill)
        {
            var package = bill.Lines.Any(l => l.PackageCoveredAmount != 0);
            var discount = bill.Lines.Any(l => BillDocument.Discount(l) != 0);
            return new(package, discount, bill.IsTaxInvoice, IsInterState(bill),
                package || discount || bill.IsTaxInvoice || bill.Lines.Any(l => l.NetAmount != l.GrossAmount));
        }

        /// <summary>The headings of the columns after the amount.</summary>
        public Html Headings(DocumentText text) => Html.Of($"""
            {(Package ? Html.Of($"<th class=\"num\">{text["doc.bill.package"]}</th>") : Html.Empty)}{(Discount ? Html.Of($"<th class=\"num\">{text["doc.bill.discount"]}</th>") : Html.Empty)}{(!Tax ? Html.Empty
                : Igst ? Html.Of($"<th class=\"num\">{text["doc.bill.taxable"]}</th><th class=\"num\">GST</th><th class=\"num\">IGST</th>")
                : Html.Of($"<th class=\"num\">{text["doc.bill.taxable"]}</th><th class=\"num\">GST</th><th class=\"num\">CGST</th><th class=\"num\">SGST</th>"))}{(Net ? Html.Of($"<th class=\"num\">{text["doc.bill.net"]}</th>") : Html.Empty)}
            """);
    }

    /// <summary>
    /// The heads a bill of a stay lists its services under, with their total's label and the one the abstract uses: the
    /// provisional bill's, in its order and words, so that the family reads both alike (Nana Hospitals, 23 Dec 2026).
    /// </summary>
    private static readonly IReadOnlyList<(BillHead Head, string Label, string Total, string Abstract)> Heads =
    [
        (BillHead.General, "doc.bill.head.general", "doc.bill.head.total", "doc.bill.head.general"),
        (BillHead.Laboratory, "doc.bill.head.lab", "doc.bill.head.total", "doc.bill.head.lab"),
        (BillHead.Pharmacy, "doc.bill.head.pharmacy", "doc.bill.head.ward_total", "doc.bill.head.ward"),
        (BillHead.Rooms, "doc.bill.head.rooms", "doc.bill.head.total", "doc.bill.head.rooms"),
        (BillHead.Imaging, "doc.bill.head.imaging", "doc.bill.head.total", "doc.bill.head.imaging"),
    ];

    private static bool HasHeads(BillDetail bill) => bill.Lines.Count > 0 && bill.Lines.All(l => l.Head is not null);

    /// <summary>
    /// The services of a bill of a stay in the provisional bill's format: under their heads, each with its total, a service
    /// given on several days at one rate on one row with its days. A device, and a line of another doctor, GST rate or SAC
    /// code, keeps a row of its own.
    /// </summary>
    private static Html HeadsTable(BillDetail bill, DocumentText text)
    {
        var columns = LineColumns.Of(bill);
        var sections = Heads.Select(head =>
        {
            var lines = bill.Lines.Where(l => l.Head == head.Head).ToList();
            if (lines.Count == 0)
            {
                return Html.Empty;
            }

            var rows = lines
                .GroupBy(l => (l.ServiceCode, l.Description, l.PractitionerName, l.SacCode, l.UnitPrice, l.TaxRate, l.IsReturn, Device: l.Device is null ? Guid.Empty : l.Id))
                .Select(g => Html.Of($"""
                    <tr>
                      <td>{Days(g.Min(l => BillingTime.LocalDate(l.ServiceDate)), g.Max(l => BillingTime.LocalDate(l.ServiceDate)))}</td>
                      <td>{g.Key.Description}{(g.Key.IsReturn ? Html.Of($"<span class=\"tag\">{text["doc.bill.return"]}</span>") : Html.Empty)}<div class="muted">{string.Join(" · ", new[] { g.Key.ServiceCode, g.Key.PractitionerName }.Where(part => !string.IsNullOrWhiteSpace(part)))}</div>{DeviceDetail(g.First(), text)}</td>
                      <td>{g.Key.SacCode ?? DocumentFormat.Missing}</td>
                      <td class="num">{Quantity(g.Sum(l => l.Quantity))}</td>
                      <td class="num">{DocumentFormat.Money(g.Key.UnitPrice)}</td>
                      {AmountCells(columns, [.. g], g.Key.TaxRate > 0 ? Percent(g.Key.TaxRate) : text["doc.bill.exempt"])}
                    </tr>
                    """));
            return Html.Of($"""
                <tr class="head"><td colspan="{ColumnCount(columns)}">{text[head.Label]}</td></tr>
                {Html.Join(rows)}
                <tr class="head-total"><td colspan="5">{text.Format(head.Total, ("head", text[head.Label]))}</td>{AmountCells(columns, lines, "")}</tr>
                """);
        });
        return Html.Of($"""
            <table class="lines">
              <thead><tr><th>{text["doc.date"]}</th><th>{text["doc.bill.service"]}</th><th>SAC</th><th class="num">{text["doc.bill.qty"]}</th><th class="num">{text["doc.bill.rate"]}</th><th class="num">{text["doc.bill.amount"]}</th>{columns.Headings(text)}</tr></thead>
              <tbody>{Html.Join(sections)}</tbody>
            </table>
            """);
    }

    private static int ColumnCount(LineColumns columns) =>
        6 + (columns.Package ? 1 : 0) + (columns.Discount ? 1 : 0) + (!columns.Tax ? 0 : columns.Igst ? 3 : 4) + (columns.Net ? 1 : 0);

    // The amount columns of some lines together: a service's row, or a head's total.
    private static Html AmountCells(LineColumns columns, IReadOnlyCollection<BillLineDto> lines, string rate)
    {
        Html Cell(Func<BillLineDto, decimal> amount) => Html.Of($"<td class=\"num\">{DocumentFormat.Money(lines.Sum(amount))}</td>");
        return Html.Join(new[]
        {
            Cell(l => l.GrossAmount),
            columns.Package ? Cell(l => l.PackageCoveredAmount) : Html.Empty,
            columns.Discount ? Cell(Discount) : Html.Empty,
            columns.Tax ? Html.Of($"{Cell(l => l.TaxableAmount)}<td class=\"num\">{rate}</td>") : Html.Empty,
            columns.Tax && columns.Igst ? Cell(l => l.IgstAmount) : Html.Empty,
            columns.Tax && !columns.Igst ? Html.Of($"{Cell(l => l.CgstAmount)}{Cell(l => l.SgstAmount)}") : Html.Empty,
            columns.Net ? Cell(l => l.NetAmount) : Html.Empty,
        });
    }

    private static Html LinesTable(BillDetail bill, DocumentText text)
    {
        var columns = LineColumns.Of(bill);
        var rows = bill.Lines.Select((line, index) => Html.Of($"""
            <tr>
              <td>{index + 1}</td>
              <td>{line.Description}{(line.IsReturn ? Html.Of($"<span class=\"tag\">{text["doc.bill.return"]}</span>") : Html.Empty)}<div class="muted">{LineDetail(line)}</div>{DeviceDetail(line, text)}</td>
              <td>{line.SacCode ?? DocumentFormat.Missing}</td>
              <td class="num">{Quantity(line.Quantity)}</td>
              <td class="num">{DocumentFormat.Money(line.UnitPrice)}</td>
              <td class="num">{DocumentFormat.Money(line.GrossAmount)}</td>
              {(columns.Package ? Html.Of($"<td class=\"num\">{DocumentFormat.Money(line.PackageCoveredAmount)}</td>") : Html.Empty)}
              {(columns.Discount ? Html.Of($"<td class=\"num\">{DocumentFormat.Money(Discount(line))}</td>") : Html.Empty)}
              {(columns.Tax ? TaxCells(line, text, columns.Igst) : Html.Empty)}
              {(columns.Net ? Html.Of($"<td class=\"num\">{DocumentFormat.Money(line.NetAmount)}</td>") : Html.Empty)}
            </tr>
            """));
        return Html.Of($"""
            <table class="lines">
              <thead><tr><th>#</th><th>{text["doc.bill.service"]}</th><th>SAC</th><th class="num">{text["doc.bill.qty"]}</th><th class="num">{text["doc.bill.rate"]}</th><th class="num">{text["doc.bill.amount"]}</th>{columns.Headings(text)}</tr></thead>
              <tbody>{rows}</tbody>
            </table>
            """);
    }

    private static decimal Discount(BillLineDto line) => line.TariffDiscountAmount + line.LineDiscountAmount + line.BillDiscountShare;

    private static Html TaxCells(BillLineDto line, DocumentText text, bool igst) => igst
        ? Html.Of(
            $"<td class=\"num\">{DocumentFormat.Money(line.TaxableAmount)}</td><td class=\"num\">{(line.TaxRate > 0 ? Percent(line.TaxRate) : text["doc.bill.exempt"])}</td><td class=\"num\">{DocumentFormat.Money(line.IgstAmount)}</td>")
        : Html.Of(
            $"<td class=\"num\">{DocumentFormat.Money(line.TaxableAmount)}</td><td class=\"num\">{(line.TaxRate > 0 ? Percent(line.TaxRate) : text["doc.bill.exempt"])}</td><td class=\"num\">{DocumentFormat.Money(line.CgstAmount)}</td><td class=\"num\">{DocumentFormat.Money(line.SgstAmount)}</td>");

    private static Html TotalsTable(BillDetail bill, bool withStayAccount, DocumentText text) => Rows(Totals(bill, text, withStayAccount));

    private static Html Rows(IReadOnlyList<BillTotalRow> totals)
    {
        var rows = totals.Select(row => row.Strong
            ? Html.Of($"<tr class=\"strong\"><td>{row.Label}</td><td class=\"num\">{DocumentFormat.Money(row.Amount)}</td></tr>")
            : Html.Of($"<tr><td>{row.Label}</td><td class=\"num\">{DocumentFormat.Money(row.Amount)}</td></tr>"));
        return Html.Of($"<table class=\"totals\"><tbody>{rows}</tbody></table>");
    }

    private static Html GstTable(BillDetail bill, DocumentText text)
    {
        var rows = bill.IsTaxInvoice ? GstSummary(bill.Lines) : [];
        // The place of supply prints with the recipient, on every tax invoice.
        if (rows.Count > 0 && IsInterState(bill))
        {
            return Html.Of($"""
                <section class="keep">
                  <h3>{text["doc.bill.gst_summary"]}</h3>
                  <table class="lines">
                    <thead><tr><th>SAC</th><th class="num">{text["doc.bill.taxable_value"]}</th><th class="num">IGST %</th><th class="num">IGST</th></tr></thead>
                    <tbody>{rows.Select(g => Html.Of($"<tr><td>{g.Sac}</td><td class=\"num\">{DocumentFormat.Money(g.Taxable)}</td><td class=\"num\">{Percent(g.Rate)}</td><td class=\"num\">{DocumentFormat.Money(g.Igst)}</td></tr>"))}</tbody>
                  </table>
                </section>
                """);
        }

        return rows.Count == 0
            ? Html.Empty
            : Html.Of($"""
                <section class="keep">
                  <h3>{text["doc.bill.gst_summary"]}</h3>
                  <table class="lines">
                    <thead><tr><th>SAC</th><th class="num">{text["doc.bill.taxable_value"]}</th><th class="num">{text["doc.bill.cgst_rate"]}</th><th class="num">CGST</th><th class="num">{text["doc.bill.sgst_rate"]}</th><th class="num">SGST</th></tr></thead>
                    <tbody>{rows.Select(g => Html.Of($"<tr><td>{g.Sac}</td><td class=\"num\">{DocumentFormat.Money(g.Taxable)}</td><td class=\"num\">{Percent(g.Rate / 2)}</td><td class=\"num\">{DocumentFormat.Money(g.Cgst)}</td><td class=\"num\">{Percent(g.Rate / 2)}</td><td class=\"num\">{DocumentFormat.Money(g.Sgst)}</td></tr>"))}</tbody>
                  </table>
                </section>
                """);
    }

    // Every receipt against the bill, including IP advances and patient advances adjusted ("Advance adjusted").
    private static Html PaymentsTable(BillDetail bill, DocumentText text) => bill.Receipts.Count == 0
        ? Html.Empty
        : Html.Of($"""
            <h3>{text["doc.bill.payments_received"]}</h3>
            <table class="lines">
              <thead><tr><th>{text["doc.bill.receipt"]}</th><th>{text["doc.date"]}</th><th>{text["doc.bill.mode"]}</th><th class="num">{text["doc.bill.amount"]}</th></tr></thead>
              <tbody>{bill.Receipts.Select(r => Html.Of($"<tr><td>{r.ReceiptNumber}</td><td>{DocumentFormat.DateTime(r.ReceivedAt)}</td><td>{ModesLabel(r.Modes, text)}</td><td class=\"num\">{DocumentFormat.Money(r.Amount)}</td></tr>"))}</tbody>
            </table>
            """);

    // "CONS-NEW · Dr. Asha Rao · 25 Sep 2026"
    private static string LineDetail(BillLineDto line) =>
        string.Join(" · ", new[] { line.ServiceCode, line.PractitionerName, DocumentFormat.Date(line.ServiceDate) }.Where(part => !string.IsNullOrWhiteSpace(part)));

    // What NPPA asks a bill to say of a stent or an implant, and the counter prints of any device from stock.
    private static Html DeviceDetail(BillLineDto line, DocumentText text) =>
        line.Device is { } device ? Html.Of($"<div class=\"muted\">{DeviceText(device, text)}</div>") : Html.Empty;

    // "Brand XIENCE Sierra · made or imported by Abbott · Batch 7041231 · Drug-eluting stent, 3.0 × 28 mm · MRP ₹38,933.14"
    internal static string DeviceText(DeviceDetails device, DocumentText text) => string.Join(" · ", new[]
    {
        device.Brand is { } brand ? text.Format("doc.bill.device.brand", ("brand", brand)) : null,
        device.Manufacturer is { } maker ? text.Format("doc.bill.device.manufacturer", ("manufacturer", maker)) : null,
        device.Batch is { } batch ? text.Format("doc.bill.device.batch", ("batch", batch)) : null,
        device.Serial is { } serial ? text.Format("doc.bill.device.serial", ("serial", serial)) : null,
        device.Specification,
        device.Mrp is { } mrp ? text.Format("doc.bill.device.mrp", ("mrp", DocumentFormat.Money(mrp))) : null,
        device.CeilingPrice is { } ceiling ? text.Format("doc.bill.device.ceiling", ("ceiling", DocumentFormat.Money(ceiling))) : null,
    }.Where(part => !string.IsNullOrWhiteSpace(part)));

    // A mode added later without words of its own prints its name, and text that is no mode prints as it is.
    private static string ModeLabel(string mode, DocumentText text) => Enum.TryParse<PaymentMode>(mode, out var parsed) && Enum.IsDefined(parsed)
        ? Label(text, parsed switch
        {
            PaymentMode.Cash => "doc.bill.mode.cash",
            PaymentMode.Card => "doc.bill.mode.card",
            PaymentMode.Upi => "doc.bill.mode.upi",
            PaymentMode.NetBanking => "doc.bill.mode.bank_transfer",
            PaymentMode.Cheque => "doc.bill.mode.cheque",
            PaymentMode.PaymentGateway => "doc.bill.mode.online",
            PaymentMode.Insurance => "doc.bill.mode.insurance",
            PaymentMode.Wallet => "doc.bill.mode.wallet",
            PaymentMode.Advance => "doc.bill.mode.advance",
            _ => null,
        }) ?? parsed.ToString()
        : mode;

    private static string? Label(DocumentText? text, string? key) => key is null ? null : (text ?? DocumentText.English)[key];

    // Quantities as the counter keys them: 1, 1.5, 0.25 (stored with three decimals).
    private static string Quantity(decimal quantity) => quantity.ToString("0.###", CultureInfo.InvariantCulture);

    // "18%", "2.5%": at most two decimals.
    private static string Percent(decimal percent) => percent.ToString("0.##", CultureInfo.InvariantCulture) + "%";

    // "This is a computer-generated tax invoice · IP final bill": the title in the sentence, "IP" kept in capitals.
    private static string LowerFirst(string text) => text.Length == 0 ? text : $"{char.ToLowerInvariant(text[0])}{text.AsSpan(1)}";

    private static Html Muted(string? text) => string.IsNullOrWhiteSpace(text) ? Html.Empty : Html.Of($"<div class=\"muted\">{text}</div>");
}
