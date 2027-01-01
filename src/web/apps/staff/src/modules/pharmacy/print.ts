import {
  escapeHtml,
  formatDateOnly,
  formatDateTime,
  formatInr,
  letterheadHtml,
  printDocument,
  printHtml,
  showsSection,
  templateFor,
  type DispensingLabel,
  type Letterhead,
} from '@hc360/core';
import { printLabelJob } from '@/lib/labelPrinting';
import { terminalDetailsLine } from '@/lib/terminal/labels';
import { missingIrnNotice } from '@/modules/billing/einvoiceApi';
import { dec, sum, toNumber } from '@/modules/inventory/decimal';
import { formatExpiry, formatPercent, formatQty } from '@/modules/inventory/format';
import { gstStateName } from '@/modules/inventory/gst';
import type { IpIssueDetail, PharmacySaleDetail, PharmacySeller, WardReturnDto } from './api';
import { paymentModeLabel } from './api';

export interface GstRateSummary {
  rate: number;
  taxable: number;
  cgst: number;
  sgst: number;
  igst: number;
}

/** GST summary by rate from the invoice lines exactly as the server priced them (no recalculation). */
export function gstSummaryByRate(
  items: readonly {
    gstRate: number;
    taxableAmount: number;
    cgstAmount: number;
    sgstAmount: number;
    igstAmount?: number;
  }[],
): GstRateSummary[] {
  const rates = Array.from(new Set(items.map((i) => i.gstRate))).sort((a, b) => a - b);
  return rates.map((rate) => {
    const lines = items.filter((i) => i.gstRate === rate);
    const add = (pick: (i: (typeof lines)[number]) => number) => toNumber(sum(lines.map((i) => dec(pick(i)))));
    return {
      rate,
      taxable: add((i) => i.taxableAmount),
      cgst: add((i) => i.cgstAmount),
      sgst: add((i) => i.sgstAmount),
      igst: add((i) => i.igstAmount ?? 0),
    };
  });
}

/**
 * The letterhead a pharmacy document prints under: the hospital's own, or, for a document issued under the pharmacy's own
 * GST registration, the pharmacy's legal name (its trade name beside it) and GSTIN, with the PAN its GSTIN carries. The
 * address, contacts and logo stay the hospital's: the pharmacy sells on its premises.
 */
export function sellerLetterhead(letterhead: Letterhead, seller?: PharmacySeller | null): Letterhead {
  if (!seller) return letterhead;
  const name =
    seller.tradeName && seller.tradeName !== seller.legalName
      ? `${seller.tradeName} (${seller.legalName})`
      : seller.legalName;
  return { ...letterhead, name, legalName: name, gstin: seller.gstin, pan: seller.gstin.slice(2, 12) };
}

const RECEIPT_STYLES = `
  .receipt { width: 72mm; }
  .title { font-weight: 700; margin: 4px 0 2px; letter-spacing: 0.5px; }
  .small { font-size: 9px; }
  .muted { color: #444; }
  .dash { border-top: 1px dashed #333; margin: 4px 0; }
  .line td { padding: 1px 0; }
  .item { font-weight: 600; }
  .sub td { font-size: 9px; color: #333; padding: 0 0 3px; }
  .totals td { padding: 1px 0; }
  .net td { font-weight: 800; font-size: 13px; padding-top: 3px; }
  .gst th, .gst td { font-size: 9px; padding: 0 2px; text-align: right; }
  .gst th:first-child, .gst td:first-child { text-align: left; }
  .cancelled { border: 2px solid #b00; color: #b00; font-weight: 800; text-align: center; margin: 4px 0; }
  .einvoice-due { font-weight: 800; font-size: 10.5px; border: 1.5px solid #000; padding: 2px 4px; margin: 4px 0; }
  .hospital-copy { border-top: 1px dashed #333; margin-top: 14px; padding-top: 6px; break-inside: avoid; }`;

/**
 * 80 mm GST invoice / cash memo for a pharmacy sale (OP dispensing or counter sale), with the pharmacy invoice's template.
 * The template may leave out the payments received, never the GST details or the prescriber of a scheduled medicine.
 */
export function buildReceiptHtml(
  sale: PharmacySaleDetail,
  letterhead: Letterhead,
  options: { copyLabel?: string } = {},
): string {
  // The pharmacy's own invoice template, else the sales invoices' (TPL-07).
  const template = templateFor(letterhead, 'sales-invoice', 'invoice.pharmacy');
  // Issued under the pharmacy's own GSTIN: its legal name and GSTIN head the invoice, not the hospital's.
  const seller = sellerLetterhead(letterhead, sale.seller);
  const customer = sale.buyerLegalName
    ? escapeHtml(sale.buyerLegalName)
    : sale.customerName
      ? `${escapeHtml(sale.customerName)}${sale.patientUhid ? ` (${escapeHtml(sale.patientUhid)})` : ''}`
      : 'Walk-in customer';
  const rows = sale.items
    .map(
      (item) => `
        <tr class="line"><td class="item" colspan="2">${escapeHtml(item.itemName)}${item.isSubstitution ? ' *' : ''}</td></tr>
        <tr class="sub"><td>Batch ${escapeHtml(item.batchNumber)} · Exp ${escapeHtml(formatExpiry(item.expiryDate))}${item.hsnCode ? ` · HSN ${escapeHtml(item.hsnCode)}` : ''}<br/>
          ${escapeHtml(formatQty(item.quantity))} × ${escapeHtml(formatInr(item.unitMrp))} · GST ${escapeHtml(formatPercent(item.gstRate))}</td>
          <td class="right">${escapeHtml(formatInr(item.netAmount))}</td></tr>`,
    )
    .join('');
  const substituted = sale.items.filter((i) => i.isSubstitution);
  const gst = gstSummaryByRate(sale.items);
  const interState = sale.igstAmount !== 0;
  const terminalLine = (p: { cardLast4?: string | null; approvalCode?: string | null }) =>
    terminalDetailsLine({ cardLast4: p.cardLast4, approvalCode: p.approvalCode });
  const payments = (showsSection(template, 'payments') ? sale.payments : [])
    .map(
      (p) =>
        `<tr><td>${p.isRefund ? 'Refund' : 'Paid'} by ${escapeHtml(paymentModeLabel[p.mode])}${p.reference ? ` (${escapeHtml(p.reference)})` : ''}${terminalLine(p) ? `<br><span class="muted">${escapeHtml(terminalLine(p))}</span>` : ''}</td><td class="right">${escapeHtml(formatInr(p.isRefund ? -p.amount : p.amount))}</td></tr>`,
    )
    .join('');
  const body = `
    <div class="receipt">
      ${letterheadHtml(seller, template, { compact: true, taxIds: true })}
      <div class="center title">PHARMACY TAX INVOICE</div>
      ${options.copyLabel ? `<div class="center small">${escapeHtml(options.copyLabel)}</div>` : ''}
      ${sale.status === 'Cancelled' ? `<div class="cancelled">CANCELLED${sale.cancelReason ? `: ${escapeHtml(sale.cancelReason)}` : ''}</div>` : ''}
      <table class="small">
        <tr><td>Invoice</td><td class="right"><b>${escapeHtml(sale.invoiceNumber)}</b></td></tr>
        <tr><td>Date</td><td class="right">${escapeHtml(formatDateTime(sale.soldAt))}</td></tr>
        <tr><td>${sale.buyerGstin ? 'Buyer' : 'Patient'}</td><td class="right">${customer}</td></tr>
        ${sale.buyerGstin ? `<tr><td>Buyer GSTIN</td><td class="right">${escapeHtml(sale.buyerGstin)}</td></tr>` : ''}
        ${sale.buyerGstin && sale.buyerAddress ? `<tr><td>Buyer address</td><td class="right">${escapeHtml(sale.buyerAddress)}</td></tr>` : ''}
        ${sale.placeOfSupply ? `<tr><td>Place of supply</td><td class="right">${escapeHtml(gstStateName(sale.placeOfSupply) ?? sale.placeOfSupply)}</td></tr>` : ''}
        <tr><td>Tax payable on reverse charge</td><td class="right">No</td></tr>
        ${sale.prescriberName ? `<tr><td>Prescriber</td><td class="right">${escapeHtml(sale.prescriberName)}${sale.prescriberRegistrationNumber ? ` (Reg. ${escapeHtml(sale.prescriberRegistrationNumber)})` : ''}</td></tr>` : ''}
        ${sale.prescriptionNumber || sale.prescriptionDate ? `<tr><td>Prescription</td><td class="right">${escapeHtml([sale.prescriptionNumber, sale.prescriptionDate ? `dated ${formatDateOnly(sale.prescriptionDate)}` : null].filter(Boolean).join(' '))}</td></tr>` : ''}
      </table>
      <div class="dash"></div>
      <table>${rows}</table>
      <div class="dash"></div>
      <table class="totals">
        <tr><td>MRP value</td><td class="right">${escapeHtml(formatInr(sale.grossAmount))}</td></tr>
        ${sale.discountAmount ? `<tr><td>${sale.freeTreatmentReason ? `Free treatment by law (${escapeHtml(sale.freeTreatmentReason)})` : `Discount (${escapeHtml(formatPercent(sale.discountPercent))})`}</td><td class="right">−${escapeHtml(formatInr(sale.discountAmount))}</td></tr>` : ''}
        <tr><td>Taxable value</td><td class="right">${escapeHtml(formatInr(sale.taxableAmount))}</td></tr>
        ${
          interState
            ? `<tr><td>IGST</td><td class="right">${escapeHtml(formatInr(sale.igstAmount))}</td></tr>`
            : `<tr><td>CGST</td><td class="right">${escapeHtml(formatInr(sale.cgstAmount))}</td></tr>
        <tr><td>SGST</td><td class="right">${escapeHtml(formatInr(sale.sgstAmount))}</td></tr>`
        }
        ${sale.roundOff ? `<tr><td>Round off</td><td class="right">${escapeHtml(formatInr(sale.roundOff))}</td></tr>` : ''}
        <tr class="net"><td>Net amount</td><td class="right">${escapeHtml(formatInr(sale.netAmount))}</td></tr>
        ${payments}
        ${sale.dueAmount > 0 ? `<tr><td><b>Balance due</b></td><td class="right"><b>${escapeHtml(formatInr(sale.dueAmount))}</b></td></tr>` : ''}
        ${sale.returnedAmount > 0 ? `<tr><td>Returned</td><td class="right">${escapeHtml(formatInr(sale.returnedAmount))}</td></tr>` : ''}
      </table>
      ${
        gst.length > 0
          ? `<div class="dash"></div><table class="gst"><tr><th>GST</th><th>Taxable</th>${interState ? '<th>IGST</th>' : '<th>CGST</th><th>SGST</th>'}</tr>${gst
              .map(
                (g) =>
                  `<tr><td>${escapeHtml(formatPercent(g.rate))}</td><td>${escapeHtml(formatInr(g.taxable))}</td>${interState ? `<td>${escapeHtml(formatInr(g.igst))}</td>` : `<td>${escapeHtml(formatInr(g.cgst))}</td><td>${escapeHtml(formatInr(g.sgst))}</td>`}</tr>`,
              )
              .join('')}</table>`
          : ''
      }
      ${
        sale.eInvoice
          ? `<div class="dash"></div><div class="center"><img src="${escapeHtml(sale.eInvoice.qrCodeSvg)}" alt="Signed QR code of the e-invoice" style="width:32mm;height:32mm"></div>
      <div class="small" style="word-break:break-all">IRN ${escapeHtml(sale.eInvoice.irn)}</div>
      <div class="small">Ack no. ${escapeHtml(sale.eInvoice.ackNo)} · ${escapeHtml(formatDateTime(sale.eInvoice.ackDate))}</div>`
          : sale.missingIrn
            ? `<div class="einvoice-due">${escapeHtml(missingIrnNotice(sale.missingIrn))}</div>`
            : ''
      }
      ${substituted.length > 0 ? `<div class="small muted">* Substituted with the prescriber's consent for: ${substituted.map((i) => escapeHtml(i.prescribedDrugName ?? '')).join(', ')}</div>` : ''}
      ${sale.counsellingNotes ? `<div class="dash"></div><div class="small"><b>Advice:</b> ${escapeHtml(sale.counsellingNotes)}</div>` : ''}
      <div class="dash"></div>
      <div class="small center">${sale.soldBy ? `Pharmacist: ${escapeHtml(sale.soldBy)} · ` : ''}${escapeHtml(sale.storeName)}</div>
      <div class="small center">Keep medicines out of reach of children. Get well soon.</div>
    </div>`;
  return printDocument(body, {
    title: `Invoice ${sale.invoiceNumber}`,
    pageSize: 'Receipt80',
    styles: RECEIPT_STYLES,
    template,
  });
}

/** Dispensing label for one medicine (50 × 25 mm). */
export interface DrugLabel {
  patientName: string;
  drugName: string;
  quantity: number;
  unit?: string | null;
  directions?: string | null;
  batchNumber?: string | null;
  expiryDate?: string | null;
  dispensedOn: string;
}

/** Plain directions from the prescription line: "1 tab · twice a day · 5 days · after food". */
export function directionsText(line: {
  dose?: string | null;
  frequency?: string | null;
  durationDays?: number | null;
  route?: string | null;
  instructions?: string | null;
}): string {
  const days = line.durationDays ? `${line.durationDays} ${line.durationDays === 1 ? 'day' : 'days'}` : null;
  return [line.dose, line.frequency, days, line.route, line.instructions]
    .map((part) => (typeof part === 'string' ? part.trim() : part))
    .filter(Boolean)
    .join(' · ');
}

const LABEL_STYLES = `
  .label { width: 46mm; height: 21mm; overflow: hidden; font-size: 7.5px; line-height: 1.25; page-break-after: always; break-after: page; }
  .label:last-child { page-break-after: auto; break-after: auto; }
  .patient { font-weight: 700; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .drug { font-weight: 800; font-size: 8.5px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .dir { max-height: 2.6em; overflow: hidden; }
  .foot { display: flex; justify-content: space-between; color: #333; }`;

export function buildLabelsHtml(labels: readonly DrugLabel[], hospitalName: string): string {
  const body = labels
    .map(
      (l) => `
      <div class="label">
        <div class="patient">${escapeHtml(l.patientName)}</div>
        <div class="drug">${escapeHtml(l.drugName)} × ${escapeHtml(formatQty(l.quantity, l.unit))}</div>
        ${l.directions ? `<div class="dir">${escapeHtml(l.directions)}</div>` : ''}
        <div class="foot"><span>${l.batchNumber ? `B ${escapeHtml(l.batchNumber)}` : ''}${l.expiryDate ? ` · Exp ${escapeHtml(formatExpiry(l.expiryDate))}` : ''}</span><span>${escapeHtml(formatDateOnly(l.dispensedOn))}</span></div>
        <div class="foot"><span>${escapeHtml(hospitalName)}</span></div>
      </div>`,
    )
    .join('');
  return printDocument(body, { title: 'Medicine labels', pageSize: 'Label50x25', styles: LABEL_STYLES });
}

/** Where the slip says the medicines go: the stay's ward and bed, or the indent's as raised when the stay was not read. */
export interface SlipWard {
  wardName?: string | null;
  bedLabel?: string | null;
  /** The ward and bed the indent was raised from, not checked against the stay (review finding PH-4). */
  asRaised?: boolean;
}

/**
 * A5 slip for medicines sent to the ward (charged to the IP account). A line sent short-dated (review finding PH-3) says
 * when it expires and why it went, so the ward uses it first and not after.
 */
export function buildIpIssueSlipHtml(issue: IpIssueDetail, letterhead: Letterhead, ward?: SlipWard): string {
  const rows = issue.lines
    .map(
      (
        l,
        index,
      ) => `<tr><td>${index + 1}</td><td>${escapeHtml(l.itemName)}</td><td>${escapeHtml(l.batchNumber)}</td><td>${escapeHtml(formatExpiry(l.expiryDate))}</td>
        <td class="right">${escapeHtml(formatQty(l.quantity))}</td><td class="right">${escapeHtml(formatInr(l.unitMrp))}</td><td class="right">${escapeHtml(formatInr(l.unitPrice ?? l.unitMrp))}</td><td class="right">${escapeHtml(formatInr(l.amount))}</td></tr>${
          l.shortExpiryReason
            ? `<tr><td></td><td colspan="7"><b>Short-dated: expires ${escapeHtml(formatExpiry(l.expiryDate))}. Use it before then.</b> ${escapeHtml(l.shortExpiryReason)}</td></tr>`
            : ''
        }`,
    )
    .join('');
  const template = templateFor(letterhead, 'other');
  // Made under the pharmacy's own GSTIN, the issue is its tax invoice to the patient: its GST by rate, and whose it is.
  const seller = issue.seller;
  const gst = seller
    ? gstSummaryByRate(
        issue.lines.map((l) => ({
          gstRate: l.gstRate ?? 0,
          taxableAmount: l.taxableAmount ?? 0,
          cgstAmount: l.cgstAmount ?? 0,
          sgstAmount: l.sgstAmount ?? 0,
        })),
      )
    : [];
  const gstTable = seller
    ? `<table class="lines"><tr><th>GST rate</th><th class="right">Taxable</th><th class="right">CGST</th><th class="right">SGST</th></tr>${gst
        .map(
          (g) =>
            `<tr><td>${escapeHtml(formatPercent(g.rate))}</td><td class="right">${escapeHtml(formatInr(g.taxable))}</td><td class="right">${escapeHtml(formatInr(g.cgst))}</td><td class="right">${escapeHtml(formatInr(g.sgst))}</td></tr>`,
        )
        .join('')}</table>`
    : '';
  const body = `
    ${letterheadHtml(sellerLetterhead(letterhead, seller), template, seller ? { taxIds: true } : {})}
    <h2 class="center" style="margin-top:6px">${seller ? 'Tax invoice: ward issue' : 'Ward issue slip'}</h2>
    <table class="meta">
      <tr><td>Issue</td><td><b>${escapeHtml(issue.number)}</b></td><td>Date</td><td>${escapeHtml(formatDateTime(issue.issuedAt))}</td></tr>
      <tr><td>Patient</td><td><b>${escapeHtml(issue.patient.fullName)}</b></td><td>UHID</td><td><b>${escapeHtml(issue.patient.uhid)}</b></td></tr>
      <tr><td>${ward?.asRaised ? 'Ward / bed as raised' : 'Ward / bed'}</td><td>${escapeHtml([ward?.wardName, ward?.bedLabel].filter(Boolean).join(' / ') || '—')}</td><td></td><td></td></tr>
    </table>
    <div class="rule"></div>
    <table class="lines"><tr><th>#</th><th>Medicine</th><th>Batch</th><th>Expiry</th><th class="right">Qty</th><th class="right">MRP</th><th class="right">Rate</th><th class="right">Amount</th></tr>${rows}</table>
    <div class="rule"></div>
    ${gstTable}
    <table><tr><td>${
      seller
        ? `Charged to the in-patient account, collected on the IP bill for ${escapeHtml(seller.legalName)}`
        : 'Charged to the in-patient account'
    }</td><td class="right"><b>${escapeHtml(formatInr(issue.totalAmount))}</b></td></tr></table>
    <div style="display:flex;justify-content:space-between;margin-top:28px">
      <div>Issued by: ${escapeHtml(issue.issuedBy ?? '')}</div><div>Received by (ward nurse): ____________________</div>
    </div>`;
  const styles = `.small{font-size:10px}.meta td{padding:2px 6px 2px 0}.lines th{border-bottom:1px solid #999}.lines td{border-bottom:1px solid #eee}`;
  return printDocument(body, { title: `Ward issue ${issue.number}`, pageSize: 'A5', styles, template });
}

/**
 * 80 mm receipt for the cash handed back at the IP pharmacy counter for paid medicine returned from the ward: the refund
 * and bill numbers the billing module gave it, what came back and the amount. The same paper ends with the hospital's copy,
 * below a line to cut along, which the patient or attendant signs for the cash (Nana Hospitals, 22 Dec 2026). Only a return
 * whose refund is paid prints one.
 */
export function buildIpReturnRefundReceiptHtml(
  issue: IpIssueDetail,
  ret: WardReturnDto,
  letterhead: Letterhead,
  options: { copyLabel?: string } = {},
): string {
  const refund = ret.refund;
  if (!refund || refund.state !== 'Refunded') throw new Error(`Ward return ${ret.number} has no cash refund to print.`);
  const template = templateFor(letterhead, 'other');
  const credited = ret.lines.filter((l) => l.chargeReversal !== 'Cancelled');
  // The lines are priced; the cash is what was paid for them: less their share of the sale's discount, rounded to the rupee.
  const less = Math.round((credited.reduce((sum, l) => sum + l.creditAmount, 0) - refund.amount) * 100) / 100;
  const rows = credited
    .map(
      (l) => `
        <tr class="line"><td class="item" colspan="2">${escapeHtml(l.itemName)}</td></tr>
        <tr class="sub"><td>Batch ${escapeHtml(l.batchNumber)} · ${escapeHtml(formatQty(l.quantity))} returned</td>
          <td class="right">${escapeHtml(formatInr(l.creditAmount))}</td></tr>`,
    )
    .join('');
  const body = `
    <div class="receipt">
      ${letterheadHtml(letterhead, template, { compact: true, taxIds: true })}
      <div class="center title">REFUND RECEIPT</div>
      <div class="center small">Medicine returned from the ward</div>
      ${options.copyLabel ? `<div class="center small">${escapeHtml(options.copyLabel)}</div>` : ''}
      <table class="small">
        <tr><td>Refund</td><td class="right"><b>${escapeHtml(refund.refundNumber ?? '')}</b></td></tr>
        <tr><td>Bill of the returns</td><td class="right">${escapeHtml(refund.billNumber ?? '')}</td></tr>
        <tr><td>Paid</td><td class="right">${escapeHtml(refund.refundedAt ? formatDateTime(refund.refundedAt) : '')}</td></tr>
        <tr><td>Patient</td><td class="right">${escapeHtml(issue.patient.fullName)} (${escapeHtml(issue.patient.uhid)})</td></tr>
        <tr><td>Ward return</td><td class="right">${escapeHtml(ret.number)}</td></tr>
        <tr><td>Issue</td><td class="right">${escapeHtml(issue.number)}</td></tr>
      </table>
      <div class="dash"></div>
      <table>${rows}</table>
      <div class="dash"></div>
      <table class="totals">
        ${less > 0 ? `<tr><td>Less the discount the sale had, and rounding</td><td class="right">-${escapeHtml(formatInr(less))}</td></tr>` : ''}
        ${less < 0 ? `<tr><td>Rounding</td><td class="right">${escapeHtml(formatInr(-less))}</td></tr>` : ''}
        <tr class="net"><td>Refunded in cash</td><td class="right">${escapeHtml(formatInr(refund.amount))}</td></tr>
      </table>
      <div class="dash"></div>
      <div class="small center" style="margin-top:6px">Paid at the IP pharmacy counter.</div>
      <div class="hospital-copy">
        <div class="center title">HOSPITAL COPY</div>
        <table class="small">
          <tr><td>Refund</td><td class="right"><b>${escapeHtml(refund.refundNumber ?? '')}</b></td></tr>
          <tr><td>Bill of the returns</td><td class="right">${escapeHtml(refund.billNumber ?? '')}</td></tr>
          <tr><td>Paid</td><td class="right">${escapeHtml(refund.refundedAt ? formatDateTime(refund.refundedAt) : '')}</td></tr>
          <tr><td>Patient</td><td class="right">${escapeHtml(issue.patient.fullName)} (${escapeHtml(issue.patient.uhid)})</td></tr>
          <tr><td>Ward return</td><td class="right">${escapeHtml(ret.number)}</td></tr>
          <tr><td>Refunded in cash</td><td class="right"><b>${escapeHtml(formatInr(refund.amount))}</b></td></tr>
        </table>
        <div class="small" style="margin-top:22px">Received by (patient / attendant): ____________________</div>
      </div>
    </div>`;
  return printDocument(body, {
    title: `Refund ${refund.refundNumber ?? ret.number}`,
    pageSize: 'Receipt80',
    styles: RECEIPT_STYLES,
    template,
  });
}

/** The cash refund receipt of a ward return: straight to the receipt printer on HC360 Desktop, print dialog in a browser. */
export async function printIpReturnRefundReceipt(
  issue: IpIssueDetail,
  ret: WardReturnDto,
  letterhead: Letterhead,
  copyLabel?: string,
): Promise<void> {
  await printHtml(buildIpReturnRefundReceiptHtml(issue, ret, letterhead, { copyLabel }), {
    pageSize: 'Receipt80',
    silent: true,
  });
}

/** Counter receipt: straight to this computer's receipt printer on HC360 Desktop, print dialog in a browser. */
export async function printReceipt(
  sale: PharmacySaleDetail,
  letterhead: Letterhead,
  copyLabel?: string,
): Promise<void> {
  await printHtml(buildReceiptHtml(sale, letterhead, { copyLabel }), { pageSize: 'Receipt80', silent: true });
}

/** A medicine label as the server writes it for a ZPL or TSPL label printer: the same facts as the label page. */
export function dispensingLabelData(label: DrugLabel, hospitalName: string): DispensingLabel {
  return {
    patientName: label.patientName,
    medicine: label.drugName,
    quantity: formatQty(label.quantity, label.unit),
    directions: label.directions || null,
    batch: label.batchNumber || null,
    expiry: label.expiryDate ?? null,
    dispensedOn: label.dispensedOn,
    hospital: hospitalName || null,
  };
}

/** One label per medicine on this computer's label printer, without a dialog. */
export async function printLabels(labels: readonly DrugLabel[], hospitalName: string): Promise<void> {
  if (labels.length === 0) {
    return;
  }
  await printLabelJob({
    kind: 'dispensing',
    labels: labels.map((label) => dispensingLabelData(label, hospitalName)),
    page: () => buildLabelsHtml(labels, hospitalName),
  });
}

export async function printIpIssueSlip(issue: IpIssueDetail, letterhead: Letterhead, ward?: SlipWard): Promise<void> {
  await printHtml(buildIpIssueSlipHtml(issue, letterhead, ward), { pageSize: 'A5' });
}
