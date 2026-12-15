import { formatInr } from '@hc360/core';
import type { WardReturnRefundDto } from './api';

/**
 * What the Ward returns table says about a return's cash refund at the IP pharmacy counter, in the words the pharmacist
 * acts on: whether it can be handed back here, or who settles it instead and why.
 */
export function wardReturnRefundText(refund: WardReturnRefundDto | null | undefined): string {
  if (!refund) return '—';
  switch (refund.state) {
    case 'Refundable':
      return `${formatInr(refund.amount)} can be refunded in cash here`;
    case 'Refunded':
      return `${formatInr(refund.amount)} refunded${refund.refundNumber ? ` (${refund.refundNumber})` : ''}`;
    case 'OffTheBill':
      return 'Taken off the charges before billing: nothing to refund';
    case 'ToThePayer':
      return 'Goes back to the insurer or company that paid';
    case 'AtTheBillingDesk':
      return refund.reason ? `Billing desk: ${refund.reason}` : 'Settled at the billing desk';
  }
}
