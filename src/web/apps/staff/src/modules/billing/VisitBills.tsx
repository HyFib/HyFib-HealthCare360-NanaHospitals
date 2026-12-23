import { Button, MessageBar, MessageBarActions, MessageBarBody, MessageBarTitle } from '@fluentui/react-components';
import { OpenRegular } from '@fluentui/react-icons';
import { formatInr } from '@hc360/core';
import type { BillDetail, VisitBillDto } from './api';
import { visitBillName } from './billsOfVisit';
import { BILL_STATUS_LABEL } from './labels';

function standing(bill: VisitBillDto): string {
  if (bill.status === 'Draft') {
    return `Draft · ${bill.services} service${bill.services === 1 ? '' : 's'} · ${formatInr(bill.patientAmount)}`;
  }
  const due = bill.dueAmount > 0 ? ` · ${formatInr(bill.dueAmount)} to collect` : '';
  return `${bill.billNumber} · ${BILL_STATUS_LABEL[bill.status]}${due}`;
}

/** The visit's other OP bills, so that none is forgotten at the counter: the investigations' beside the consultation's. */
export function VisitBills({ bill, onOpen }: { bill: BillDetail; onOpen: (billId: string) => void }) {
  return (bill.visitBills ?? []).map((other) => (
    <MessageBar key={other.id} intent={other.status === 'Draft' || other.dueAmount > 0 ? 'warning' : 'info'}>
      <MessageBarBody>
        <MessageBarTitle>
          {bill.visitId ? 'This visit also has' : 'This patient also has'}{' '}
          {other.opKind === 'Consultation' ? 'a' : 'an'} {visitBillName(other)}
        </MessageBarTitle>
        {standing(other)}
      </MessageBarBody>
      <MessageBarActions>
        <Button icon={<OpenRegular />} onClick={() => onOpen(other.id)}>
          Open the {visitBillName(other)}
        </Button>
      </MessageBarActions>
    </MessageBar>
  ));
}
