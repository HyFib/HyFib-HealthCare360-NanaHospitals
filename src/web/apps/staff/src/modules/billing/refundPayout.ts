import { formatInr } from '@hc360/core';
import { queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';
import { billingKeys } from './api';
import { PAYMENT_MODE_LABEL, REFUND_PAYOUT_MODE_LABEL } from './labels';

/**
 * A refund goes back the way its money came in (the server holds each way to what came in by it, less what went back
 * that way): cash only for cash paid, a card, UPI or wallet reversal only for money paid that way, the online payment
 * reversed through the gateway; and a bank transfer or cheque to the patient for any of it. A refund is paid out one way.
 */
export type RefundPayoutMode = 'Cash' | 'Card' | 'Upi' | 'Wallet' | 'PaymentGateway' | 'NetBanking' | 'Cheque';

export const REFUND_PAYOUT_LABEL: Record<RefundPayoutMode, string> = {
  ...REFUND_PAYOUT_MODE_LABEL,
  Wallet: 'Back to the wallet',
};

/** Every way, for when the server's ways cannot be read: the server still refuses a way the money did not come in. */
export const ALL_PAYOUT_MODES: readonly RefundPayoutMode[] = [
  'Cash',
  'Card',
  'Upi',
  'Wallet',
  'PaymentGateway',
  'NetBanking',
  'Cheque',
];

/** One way a refund may go back (GET /refunds/{id}/payout-ways). */
export interface RefundPayoutWay {
  mode: RefundPayoutMode;
  /** What came in this way and was not paid back that way yet; null for a bank transfer or cheque, which take any of it. */
  left: number | null;
  /** The whole refund may go back this way. */
  covers: boolean;
}

export interface RefundPayoutWays {
  refundId: string;
  amount: number;
  /** The money is an admission's (its advances and bills), not one bill's. */
  stay: boolean;
  /** The ways the money came in, largest first, then a bank transfer and a cheque. */
  ways: RefundPayoutWay[];
  /** The first way the money came in that holds all of the refund, else a bank transfer. */
  preferred: RefundPayoutMode;
}

export const refundPayoutWaysQuery = (refundId: string) =>
  queryOptions({
    queryKey: [...billingKeys.all, 'refunds', refundId, 'payout-ways'],
    queryFn: ({ signal }) => api.get<RefundPayoutWays>(`/api/v1/billing/refunds/${refundId}/payout-ways`, { signal }),
  });

export interface RefundPayoutOption {
  mode: RefundPayoutMode;
  label: string;
  /** A way that does not hold all of the refund: shown, but not offered. */
  disabled: boolean;
}

export interface RefundPayoutChoices {
  options: RefundPayoutOption[];
  /** The way offered first: one that holds all of it, else a bank transfer. */
  preferred: RefundPayoutMode;
  /** How it came in, in words ("Card + UPI"); null when none of it came a way that can be reversed. */
  cameIn: string | null;
}

/** The dialog's choices from the server's ways: a way that cannot take the whole refund says how much it can. */
export function refundPayoutChoices(ways: RefundPayoutWays): RefundPayoutChoices {
  const reversible = ways.ways.filter((w) => w.left !== null);
  return {
    options: ways.ways.map((w) => ({
      mode: w.mode,
      label:
        w.covers || w.left === null
          ? REFUND_PAYOUT_LABEL[w.mode]
          : `${REFUND_PAYOUT_LABEL[w.mode]} (only ${formatInr(w.left)} came this way)`,
      disabled: !w.covers,
    })),
    preferred: ways.preferred,
    cameIn: reversible.length === 0 ? null : reversible.map((w) => PAYMENT_MODE_LABEL[w.mode]).join(' + '),
  };
}
