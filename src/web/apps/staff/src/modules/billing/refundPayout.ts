import type { ReceiptFilters, ReceiptListItem, RefundDto } from './api';
import { PAYMENT_MODE_LABEL, REFUND_PAYOUT_MODE_LABEL, type PaymentMode } from './labels';

/**
 * A refund goes back the way its money came in (the server holds each way to what came in by it): cash only for cash paid,
 * a card, UPI or wallet reversal only for money paid that way, the online payment reversed through the gateway; and a bank
 * transfer or cheque to the patient for any of it.
 */
export type RefundPayoutMode = 'Cash' | 'Card' | 'Upi' | 'Wallet' | 'PaymentGateway' | 'NetBanking' | 'Cheque';

/** The ways that return any of the money: into the patient's bank account. */
const TO_THE_BANK: RefundPayoutMode[] = ['NetBanking', 'Cheque'];

const FOLLOWS_PAYMENT: readonly PaymentMode[] = ['Cash', 'Card', 'Upi', 'Wallet', 'PaymentGateway'];

export const REFUND_PAYOUT_LABEL: Record<RefundPayoutMode, string> = {
  ...REFUND_PAYOUT_MODE_LABEL,
  Wallet: 'Back to the wallet',
};

/** Every way, for when how the money came in cannot be read: the server still refuses a way it did not come in. */
export const ALL_PAYOUT_MODES: readonly RefundPayoutMode[] = [
  'Cash',
  'Card',
  'Upi',
  'Wallet',
  'PaymentGateway',
  'NetBanking',
  'Cheque',
];

/** The receipts whose money the refund returns: the stay's (an advance, or a bill of the stay), else the bill's; none for a patient advance. */
export function refundReceiptFilters(
  refund: Pick<RefundDto, 'purpose' | 'billId' | 'ipAccountId'>,
): ReceiptFilters | null {
  if (refund.purpose === 'Advance') {
    return null;
  }
  if (refund.ipAccountId) {
    return { ipAccountId: refund.ipAccountId, pageSize: 100 };
  }
  return refund.billId ? { billId: refund.billId, pageSize: 100 } : null;
}

export interface RefundPayoutChoices {
  /** The ways it may go back, the way most of the money came in first. */
  modes: RefundPayoutMode[];
  /** The way to offer first: how most of it came in, or a bank transfer when none of it came a way that can be reversed. */
  preferred: RefundPayoutMode;
  /** How it came in, in words ("Card + UPI"); null when not known. */
  cameIn: string | null;
}

/**
 * The ways a refund may be paid out, from how its money came in: a patient advance came in online; a bill's or a stay's
 * money as its receipts say (money not received taken off; an advance adjusted on an out-patient bill came in online,
 * and on a stay's bill it is the stay's advance, counted with the advance itself).
 */
export function refundPayoutChoices(
  refund: Pick<RefundDto, 'purpose' | 'ipAccountId'>,
  receipts: readonly ReceiptListItem[],
): RefundPayoutChoices {
  const cameIn = new Map<PaymentMode, number>();
  if (refund.purpose === 'Advance') {
    cameIn.set('PaymentGateway', 1);
  }
  for (const receipt of receipts) {
    const kept = receipt.amount - (receipt.reversedAmount ?? 0);
    if (kept <= 0) {
      continue;
    }
    for (const part of receipt.modes.split('+').map((m) => m.trim() as PaymentMode)) {
      const mode = part === 'Advance' && !refund.ipAccountId ? 'PaymentGateway' : part;
      if (FOLLOWS_PAYMENT.includes(mode)) {
        cameIn.set(mode, (cameIn.get(mode) ?? 0) + kept);
      }
    }
  }
  const ways = [...cameIn.entries()].sort((a, b) => b[1] - a[1]).map(([mode]) => mode as RefundPayoutMode);
  const modes = [...ways, ...TO_THE_BANK];
  return {
    modes,
    preferred: ways[0] ?? 'NetBanking',
    cameIn: ways.length === 0 ? null : ways.map((mode) => PAYMENT_MODE_LABEL[mode]).join(' + '),
  };
}
