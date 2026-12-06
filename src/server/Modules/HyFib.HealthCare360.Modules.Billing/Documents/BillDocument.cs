using System.Globalization;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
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
/// (advances adjusted included), the signature lines and the footer notes. The counter prints this document and the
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
        .foot { margin-top: 12px; font-size: 9.5px; color: #555; }
        .stamp { position: fixed; top: 38%; left: 12%; font-size: 64px; color: rgba(200,0,0,.18); transform: rotate(-24deg); font-weight: 800; letter-spacing: 6px; }
        h3 { margin: 10px 0 4px; font-size: 12px; }

        """;

    /// <summary>
    /// The bill under the letterhead of the facility that issued it, as the template of its type says (HMS-04, TPL-07): its
    /// own type's, else the bills template; issued to its payer when that is registered for GST, else to the patient.
    /// </summary>
    public static async Task<PrintableDocument> BuildAsync(
        BillDetail bill, HospitalDbContext db, DocumentAssets assets, DocumentText text, CancellationToken cancellationToken)
    {
        var letterhead = await assets.LetterheadAsync(bill.FacilityId, DocumentType(bill), cancellationToken);
        return Build(bill, letterhead, text, await RecipientAsync(db, bill, cancellationToken));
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
        BillDetail bill, DocumentChoice? choice, DocumentPrinter printer, HospitalDbContext db, DocumentAssets assets, CancellationToken cancellationToken)
    {
        Task<PrintableDocument> Build(CancellationToken ct) => BuildAsync(bill, db, assets, DocumentText.English, ct);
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
    public static PrintableDocument Build(BillDetail bill, DocumentLetterhead letterhead, DocumentText? text = null, BillRecipient? recipient = null)
    {
        text ??= DocumentText.English;
        var template = letterhead.Template;
        var title = Title(bill, text, recipient);
        // "This is a computer-generated tax invoice": the title inside the sentence, in lower case in English.
        var closing = text.Format("doc.bill.computer_generated", ("title", text.IsEnglish ? LowerFirst(title) : title))
            + (letterhead.Note is { } note ? $" {note}" : "");
        var notes = string.IsNullOrWhiteSpace(bill.Notes) || !template.Shows(PrintTemplateCatalog.SectionNotes)
            ? Html.Empty
            : Html.Of($"<div class=\"foot\">{Html.Lines(bill.Notes)}</div>");
        var words = template.Shows(PrintTemplateCatalog.SectionAmountInWords)
            ? Html.Of($"<div class=\"words\">{text.Format("doc.bill.payable_by_patient_words", ("words", AmountInWords.Rupees(bill.PatientAmount)))}</div>")
            : Html.Empty;
        var sign = template.Shows(PrintTemplateCatalog.SectionSignatureLines)
            ? Html.Of($"<div class=\"sign\"><div>{text["doc.bill.sign_patient"]}</div><div>{text["doc.bill.sign_authorised"]}</div></div>")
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
                  {PatientBox(bill, text, template.Shows(PrintTemplateCatalog.SectionTariff))}
                  {RecipientBox(bill, recipient, text)}
                  {EInvoiceBox(bill, text)}
                  {Cancellation(bill, text)}
                  {LinesTable(bill, text)}
                  <div class="keep">
                    {TotalsTable(bill, text)}
                    {words}
                  </div>
                  {GstTable(bill, text)}
                  {(template.Shows(PrintTemplateCatalog.SectionPayments) ? PaymentsTable(bill, text) : Html.Empty)}
                  {notes}
                  <div class="keep">
                    {sign}
                    <div class="foot">{closing}</div>
                  </div>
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
    /// for GST (rule 46A). IP bills add "IP bill" or "IP final bill". A draft is an estimate, not a bill.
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
        return bill.Type == BillType.InPatient ? $"{kind} · {(bill.IsFinalBill ? text["doc.bill.ip_final_bill"] : text["doc.bill.ip_bill"])}" : kind;
    }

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
    /// From the gross amount to the net amount, the payer's and the patient's share, credits, and (once finalized) what
    /// was paid and what is still due or to be refunded.
    /// </summary>
    public static IReadOnlyList<BillTotalRow> Totals(BillDetail bill, DocumentText? text = null)
    {
        text ??= DocumentText.English;
        var rows = new List<BillTotalRow> { new(text["doc.bill.gross_amount"], bill.GrossAmount) };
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

        rows.Add(new(text["doc.bill.net_amount"], bill.NetAmount, Strong: true));
        if (bill.PayerAmount != 0)
        {
            rows.Add(new(text.Format("doc.bill.payable_by", ("payer", bill.PayerName ?? text["doc.bill.insurer"])), bill.PayerAmount));
            rows.Add(new(text["doc.bill.payable_by_patient"], bill.PatientAmount, Strong: true));
        }

        if (bill.CreditAmount != 0)
        {
            rows.Add(new(text["doc.bill.credit_notes"], -bill.CreditAmount));
        }

        if (bill.Status != BillStatus.Draft)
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
    private static Html PatientBox(BillDetail bill, DocumentText text, bool showsTariff)
    {
        var tariff = !showsTariff || string.IsNullOrWhiteSpace(bill.TariffPlanName) ? Html.Empty : Html.Of($"<div>{text["doc.bill.tariff"]}: {bill.TariffPlanName}</div>");
        var coPay = showsTariff && bill.CoPayPercent > 0 ? Html.Of($"<div>{text["doc.bill.co_pay"]}: {Percent(bill.CoPayPercent)}</div>") : Html.Empty;
        var package = showsTariff && bill.Package is { } p ? Html.Of($"<div>{text["doc.bill.package"]}: {p.Name}</div>") : Html.Empty;
        return Html.Of($"""
            <div class="box grid">
              <div>{text["doc.patient"]}: <b>{bill.PatientName ?? DocumentFormat.Missing}</b></div>
              <div>UHID: <b>{bill.Uhid ?? DocumentFormat.Missing}</b></div>
              <div>{text["doc.bill.status"]}: {StatusLabel(bill.Status, text)}</div>
              <div>{text["doc.bill.payer"]}: {bill.PayerName ?? PayerLabel(bill.PayerType, text)}</div>
              {tariff}
              {package}
              {coPay}
            </div>
            """);
    }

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

    private static Html LinesTable(BillDetail bill, DocumentText text)
    {
        // The package column only when a package covers something; the GST columns only on a tax invoice.
        var package = bill.Lines.Any(l => l.PackageCoveredAmount != 0);
        var tax = bill.IsTaxInvoice;
        var packageHead = package ? Html.Of($"<th class=\"num\">{text["doc.bill.package"]}</th>") : Html.Empty;
        var igst = IsInterState(bill);
        var taxHead = !tax ? Html.Empty
            : igst ? Html.Of($"<th class=\"num\">{text["doc.bill.taxable"]}</th><th class=\"num\">GST</th><th class=\"num\">IGST</th>")
            : Html.Of($"<th class=\"num\">{text["doc.bill.taxable"]}</th><th class=\"num\">GST</th><th class=\"num\">CGST</th><th class=\"num\">SGST</th>");
        var rows = bill.Lines.Select((line, index) => Html.Of($"""
            <tr>
              <td>{index + 1}</td>
              <td>{line.Description}{(line.IsReturn ? Html.Of($"<span class=\"tag\">{text["doc.bill.return"]}</span>") : Html.Empty)}<div class="muted">{LineDetail(line)}</div>{DeviceDetail(line, text)}</td>
              <td>{line.SacCode ?? DocumentFormat.Missing}</td>
              <td class="num">{Quantity(line.Quantity)}</td>
              <td class="num">{DocumentFormat.Money(line.UnitPrice)}</td>
              <td class="num">{DocumentFormat.Money(line.GrossAmount)}</td>
              {(package ? Html.Of($"<td class=\"num\">{DocumentFormat.Money(line.PackageCoveredAmount)}</td>") : Html.Empty)}
              <td class="num">{DocumentFormat.Money(line.TariffDiscountAmount + line.LineDiscountAmount + line.BillDiscountShare)}</td>
              {(tax ? TaxCells(line, text, igst) : Html.Empty)}
              <td class="num">{DocumentFormat.Money(line.NetAmount)}</td>
            </tr>
            """));
        return Html.Of($"""
            <table class="lines">
              <thead><tr><th>#</th><th>{text["doc.bill.service"]}</th><th>SAC</th><th class="num">{text["doc.bill.qty"]}</th><th class="num">{text["doc.bill.rate"]}</th><th class="num">{text["doc.bill.amount"]}</th>{packageHead}<th class="num">{text["doc.bill.discount"]}</th>{taxHead}<th class="num">{text["doc.bill.net"]}</th></tr></thead>
              <tbody>{rows}</tbody>
            </table>
            """);
    }

    private static Html TaxCells(BillLineDto line, DocumentText text, bool igst) => igst
        ? Html.Of(
            $"<td class=\"num\">{DocumentFormat.Money(line.TaxableAmount)}</td><td class=\"num\">{(line.TaxRate > 0 ? Percent(line.TaxRate) : text["doc.bill.exempt"])}</td><td class=\"num\">{DocumentFormat.Money(line.IgstAmount)}</td>")
        : Html.Of(
            $"<td class=\"num\">{DocumentFormat.Money(line.TaxableAmount)}</td><td class=\"num\">{(line.TaxRate > 0 ? Percent(line.TaxRate) : text["doc.bill.exempt"])}</td><td class=\"num\">{DocumentFormat.Money(line.CgstAmount)}</td><td class=\"num\">{DocumentFormat.Money(line.SgstAmount)}</td>");

    private static Html TotalsTable(BillDetail bill, DocumentText text)
    {
        var rows = Totals(bill, text).Select(row => row.Strong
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
