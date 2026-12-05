using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Platform.Documents;

namespace HyFib.HealthCare360.Modules.Billing.Documents;

/// <summary>One way a receipt was paid: the mode, the amount, and its references (the gateway's payment id for an online payment).</summary>
internal sealed record ReceiptDocumentLine(PaymentMode Mode, decimal Amount, string? Reference, string? ExternalId);

/// <summary>What the printed receipt says: the money, the patient, what it paid for and how it was paid.</summary>
/// <param name="ReversedAmount">What a reversal took back as money not received.</param>
internal sealed record ReceiptDocumentSource(
    Guid FacilityId,
    string ReceiptNumber,
    DateTimeOffset ReceivedAt,
    ReceiptPurpose Purpose,
    decimal Amount,
    decimal ReversedAmount,
    string? PatientName,
    string? Uhid,
    string? BillNumber,
    string? AppointmentNumber,
    IReadOnlyList<ReceiptDocumentLine> Lines);

/// <summary>
/// The receipt a patient downloads from the portal (PP-02, SRS revision 2.4): the hospital's letterhead as the template of
/// a payment receipt sets it (<see cref="PrintTemplateCatalog.PaymentReceipt"/>, TPL-06), the receipt number from the
/// counter's series and the time the money was received, the patient and UHID, what it paid for (an appointment's
/// prepayment, a bill, an in-patient deposit), the amount in figures and, unless the template leaves it out, in words, and
/// each way it was paid with its reference (the gateway's payment id for an online payment). Its labels are in the
/// patient's language (<see cref="DocumentText"/>, PP-06); amounts, numbers and references print as they are. The
/// counter's 80 mm slip stays in the browser (ADR-012).
/// </summary>
internal static class ReceiptDocument
{
    private const string Styles = """
        .receipt { font-size: 12px; }
        .hdr td { vertical-align: top; }
        .h-org { display: flex; gap: 10px; align-items: flex-start; }
        .h-logo { max-height: 18mm; max-width: 40mm; object-fit: contain; }
        .h-name { font-size: 15px; font-weight: 700; color: #045E80; }
        .h-title { font-size: 16px; font-weight: 700; text-transform: uppercase; letter-spacing: .5px; }
        .box { border: 1px solid #bbb; border-radius: 4px; padding: 6px 8px; margin: 8px 0; }
        .grid { display: grid; grid-template-columns: repeat(2, 1fr); gap: 2px 16px; }
        .received { display: flex; justify-content: space-between; align-items: baseline; margin: 12px 0 2px; font-size: 13px; }
        .amount { font-size: 20px; font-weight: 700; font-variant-numeric: tabular-nums; }
        .words { font-style: italic; }
        table.lines { margin-top: 6px; }
        table.lines th { border-bottom: 1px solid #555; font-size: 10.5px; background: #f2f2f2; }
        table.lines td { border-bottom: 1px solid #e3e3e3; font-size: 10.5px; }
        .ref { word-break: break-all; }
        .num { text-align: right; white-space: nowrap; font-variant-numeric: tabular-nums; }
        .foot { margin-top: 16px; font-size: 9.5px; color: #555; }
        h3 { margin: 12px 0 4px; font-size: 12px; }

        """;

    /// <summary>The receipt under the letterhead of the facility that received the money, as its template of a payment receipt says (HMS-04).</summary>
    public static async Task<PrintableDocument> BuildAsync(ReceiptDocumentSource receipt, DocumentAssets assets, DocumentText text, CancellationToken cancellationToken) =>
        Build(receipt, await assets.LetterheadAsync(receipt.FacilityId, PrintTemplateCatalog.PaymentReceipt, cancellationToken), text);

    public static PrintableDocument Build(ReceiptDocumentSource receipt, DocumentLetterhead letterhead, DocumentText? text = null)
    {
        text ??= DocumentText.English;
        var title = text["doc.receipt.title"];
        var closing = text["doc.receipt.computer_generated"] + (letterhead.Note is { } note ? $" {note}" : "");
        return new PrintableDocument
        {
            Title = $"{title} {receipt.ReceiptNumber}",
            FileName = $"receipt-{receipt.ReceiptNumber}",
            Footer = string.Join(" · ", new[]
            {
                receipt.PatientName,
                receipt.Uhid is { } uhid ? $"UHID {uhid}" : null,
                text.Format("doc.receipt.footer_number", ("number", receipt.ReceiptNumber)),
            }.Where(part => !string.IsNullOrWhiteSpace(part))),
            Language = text.Language,
            Styles = Styles,
            Template = letterhead.Template,
            Body = Html.Of($"""
                <div class="receipt">
                  {BillDocument.Header(letterhead, title, [(text["doc.receipt.number"], receipt.ReceiptNumber), (text["doc.date"], DocumentFormat.DateTime(receipt.ReceivedAt))], text)}
                  <div class="box grid">
                    <div>{text["doc.patient"]}: <b>{receipt.PatientName ?? DocumentFormat.Missing}</b></div>
                    <div>UHID: <b>{receipt.Uhid ?? DocumentFormat.Missing}</b></div>
                    <div>{text["doc.receipt.for"]}: <b>{For(receipt, text)}</b></div>
                  </div>
                  <div class="keep">
                    <div class="received"><span>{text["doc.receipt.amount_received"]}</span><span class="amount">{DocumentFormat.Money(receipt.Amount)}</span></div>
                    {(letterhead.Template.Shows(PrintTemplateCatalog.SectionAmountInWords)
                        ? Html.Of($"<div class=\"words\">{text.Format("doc.receipt.amount_words", ("words", AmountInWords.Rupees(receipt.Amount)))}</div>")
                        : Html.Empty)}
                  </div>
                  <h3>{text["doc.receipt.paid_by"]}</h3>
                  <table class="lines">
                    <thead><tr><th>{text["doc.bill.mode"]}</th><th>{text["doc.receipt.reference"]}</th><th class="num">{text["doc.bill.amount"]}</th></tr></thead>
                    <tbody>{receipt.Lines.Select(line => Html.Of($"<tr><td>{BillDocument.ModesLabel(line.Mode.ToString(), text)}</td><td class=\"ref\">{Reference(line, text)}</td><td class=\"num\">{DocumentFormat.Money(line.Amount)}</td></tr>"))}</tbody>
                  </table>
                  {(receipt.ReversedAmount > 0 ? Html.Of($"<div class=\"box\">{text.Format("doc.receipt.reversed", ("amount", DocumentFormat.Money(receipt.ReversedAmount)))}</div>") : Html.Empty)}
                  <div class="foot">{closing}</div>
                </div>
                """),
        };
    }

    /// <summary>What the money paid for: "Advance for appointment NHAP2600000123", "Payment of bill NHOB2600000045".</summary>
    internal static string For(ReceiptDocumentSource receipt, DocumentText text) => receipt switch
    {
        { Purpose: ReceiptPurpose.Advance, AppointmentNumber: { } appointment } => text.Format("doc.receipt.for.advance_appointment", ("number", appointment)),
        { Purpose: ReceiptPurpose.Advance } => text["doc.receipt.for.advance"],
        { Purpose: ReceiptPurpose.Deposit } => text["doc.receipt.for.deposit"],
        { BillNumber: { } bill } => text.Format("doc.receipt.for.bill", ("number", bill)),
        _ => text["doc.receipt.for.payment"],
    };

    /// <summary>The reference of a way of paying: the gateway's payment id for an online payment, the counter's reference otherwise.</summary>
    internal static string Reference(ReceiptDocumentLine line, DocumentText text) => line switch
    {
        { Mode: PaymentMode.PaymentGateway, ExternalId: { Length: > 0 } paymentId } => text.Format("doc.receipt.payment_id", ("id", paymentId)),
        { Mode: PaymentMode.Advance } => line.Reference ?? DocumentFormat.Missing,
        { Reference: { Length: > 0 } reference } => reference,
        _ => DocumentFormat.Missing,
    };
}
