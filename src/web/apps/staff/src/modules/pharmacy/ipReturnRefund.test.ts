import { describe, expect, it } from 'vitest';
import type { IpIssueDetail, WardReturnDto, WardReturnRefundDto } from './api';
import { wardReturnRefundText } from './ipReturnRefund';
import { buildIpReturnRefundReceiptHtml } from './print';

const refunded: WardReturnRefundDto = {
  state: 'Refunded',
  amount: 84,
  reason: null,
  refundNumber: 'NHRF260000042',
  billNumber: 'NHIP260000310',
  refundedAt: '2026-12-15T10:30:00Z',
};

const ret: WardReturnDto = {
  id: 'r1',
  number: 'WR-0007',
  returnedAt: '2026-12-15T10:00:00Z',
  reason: 'Fever settled, 3 days unused',
  creditAmount: 84,
  lines: [
    {
      ipIssueLineId: 'l1',
      itemName: 'Paracetamol 650',
      batchNumber: 'PCM9',
      quantity: 6,
      creditAmount: 84,
      restocked: true,
      chargeReversal: 'Credited',
    },
    {
      ipIssueLineId: 'l2',
      itemName: 'Pantoprazole 40',
      batchNumber: 'PAN7',
      quantity: 3,
      creditAmount: 0,
      restocked: true,
      chargeReversal: 'Cancelled',
    },
  ],
  refund: refunded,
};

const issue = {
  id: 'i1',
  number: 'IPI-0031',
  patient: { fullName: 'Asha <Rao>', uhid: 'NH0001234' },
} as unknown as IpIssueDetail;

describe('cash refund of paid IP medicine returned from the ward', () => {
  it('prints the refund and bill numbers, the credited medicine and the cash, escaped', () => {
    const html = buildIpReturnRefundReceiptHtml(issue, ret, { name: 'Nana Hospitals', gstin: '33AABCN1234F1Z3' });
    expect(html).toContain('REFUND RECEIPT');
    expect(html).toContain('NHRF260000042');
    expect(html).toContain('NHIP260000310');
    expect(html).toContain('WR-0007');
    expect(html).toContain('Paracetamol 650');
    // A line whose charge was cancelled before billing was never paid, so it is not part of the cash.
    expect(html).not.toContain('Pantoprazole 40');
    expect(html).toContain('Asha &lt;Rao&gt;');
    expect(html).toContain('Received by (patient / attendant)');

    // One paper for both: the patient's receipt, then the hospital's copy, which the patient signs.
    const [patients, hospitals] = html.split('HOSPITAL COPY') as [string, string];
    expect(patients).not.toContain('Received by (patient / attendant)');
    for (const kept of ['NHRF260000042', 'NHIP260000310', 'WR-0007', 'NH0001234', '84.00']) {
      expect(hospitals).toContain(kept);
    }
  });

  it('shows the discount the sale had when less cash goes back than the medicine is priced at', () => {
    const plain = buildIpReturnRefundReceiptHtml(issue, ret, { name: 'N' });
    expect(plain).not.toContain('Less the discount');
    const discounted = buildIpReturnRefundReceiptHtml(
      issue,
      { ...ret, refund: { ...refunded, amount: 76 } },
      { name: 'N' },
    );
    expect(discounted).toContain('Less the discount the sale had, and rounding');
    expect(discounted).toMatch(/-₹\s?8\.00/);
  });

  it('prints no receipt for a return that has not been refunded', () => {
    expect(() =>
      buildIpReturnRefundReceiptHtml(issue, { ...ret, refund: { ...refunded, state: 'Refundable' } }, { name: 'N' }),
    ).toThrow(/no cash refund/);
    expect(() => buildIpReturnRefundReceiptHtml(issue, { ...ret, refund: null }, { name: 'N' })).toThrow();
  });

  it('says where each return stands for a refund', () => {
    expect(wardReturnRefundText({ ...refunded, state: 'Refundable', refundNumber: null })).toMatch(/can be refunded/);
    expect(wardReturnRefundText(refunded)).toMatch(/refunded \(NHRF260000042\)/);
    expect(wardReturnRefundText({ ...refunded, state: 'OffTheBill' })).toMatch(/nothing to refund/);
    expect(wardReturnRefundText({ ...refunded, state: 'ToThePayer' })).toMatch(/insurer or company/);
    expect(wardReturnRefundText({ ...refunded, state: 'AtTheBillingDesk', reason: 'The stay still owes ₹200.' })).toBe(
      'Billing desk: The stay still owes ₹200.',
    );
    expect(wardReturnRefundText(undefined)).toBe('—');
  });
});
