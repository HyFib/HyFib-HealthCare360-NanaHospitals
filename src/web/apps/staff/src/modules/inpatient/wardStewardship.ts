import type { MedicationOrderDto, WardAntimicrobialRequest } from './nursingApi';

/**
 * Where the stewardship request that covers a chart line of a restricted antibiotic stands, in words for the order form and
 * the chart; null for a line with no request (not a restricted antibiotic). The first doses go for 24 hours while it waits;
 * then, once the team rejects it, or once an approval is over (its days passed, or stopped at its review), the pharmacy
 * issues none and no dose is charted as given. A request withdrawn when its order stopped covers nothing.
 */
export function stewardshipState(request: WardAntimicrobialRequest | null | undefined): {
  label: string;
  tone: 'danger' | 'warning' | 'success' | 'informative';
  detail: string;
} | null {
  if (!request) {
    return null;
  }
  if (request.status === 'Rejected') {
    return {
      label: 'Not approved',
      tone: 'danger',
      detail: `Stewardship rejected ${request.antimicrobial}: no dose is issued or charted.${request.decisionNotes ? ` ${request.decisionNotes}` : ''}`,
    };
  }
  if (request.status === 'Withdrawn') {
    return {
      label: 'Request withdrawn',
      tone: 'informative',
      detail:
        request.doseRefusal ??
        `The stewardship request for ${request.antimicrobial} was withdrawn when its order ended, before the team decided.`,
    };
  }
  if (request.status === 'Approved' && request.doseRefusal) {
    return { label: 'Approval over', tone: 'danger', detail: request.doseRefusal };
  }
  if (request.status === 'Pending') {
    return request.approvalOverdue
      ? {
          label: 'Approval overdue',
          tone: 'danger',
          detail: request.doseRefusal
            ? `${request.doseRefusal} The pharmacy issues no more and no dose is charted until it is approved.`
            : `${request.antimicrobial} has waited more than 24 hours for stewardship approval: the pharmacy issues no more and no dose is charted until it is approved.`,
        }
      : {
          label: 'Awaiting stewardship approval',
          tone: 'warning',
          detail: `${request.antimicrobial} (${request.group}) is a restricted antibiotic: only the first doses go until the stewardship team approves it.`,
        };
  }
  return request.reviewDue
    ? {
        label: 'Review due',
        tone: 'informative',
        detail: `${request.antimicrobial}: the stewardship review of the course is due.`,
      }
    : { label: 'Approved', tone: 'success', detail: `${request.antimicrobial} is approved by the stewardship team.` };
}

/**
 * What the toast says once an order is on the chart: what the stewardship request means for its doses and, for a verbal or
 * telephone order, what the doctor's countersignature means, both, as an order can be both (a restricted antibiotic ordered
 * by phone). `formatDateTime` shows a time as the screens do.
 */
export function orderAddedMessage(order: MedicationOrderDto, formatDateTime: (iso: string) => string): string {
  const antimicrobial = stewardshipState(order.stewardship);
  const parts: string[] = [];
  if (antimicrobial) {
    parts.push(
      order.stewardship?.status === 'Pending' && !order.stewardship.approvalOverdue
        ? `${antimicrobial.detail} Approval due by ${formatDateTime(order.stewardship.approvalDueBy)}.`
        : antimicrobial.detail,
    );
  }
  if (order.awaitingCountersignature) {
    parts.push(
      order.dosesHeld
        ? `No dose is given until ${order.orderedByName ?? 'the doctor'} countersigns it.`
        : `${order.orderedByName ?? 'The doctor'} countersigns it by ${formatDateTime(order.countersignDueAt ?? order.startAt)}.`,
    );
  } else if (!antimicrobial) {
    parts.push(order.isAsNeeded ? 'Record each dose when it is given.' : 'The next 24 hours of doses are scheduled.');
  }
  return parts.join(' ');
}
