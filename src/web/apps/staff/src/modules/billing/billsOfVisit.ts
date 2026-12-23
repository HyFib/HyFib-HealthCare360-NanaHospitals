import type { BillDetail, VisitBillDto } from './api';
import { OP_BILL_KIND_LABEL } from './labels';

/** "consultation bill", "investigation bill", "OP bill": a bill of the visit in a sentence. */
export function visitBillName(bill: Pick<VisitBillDto, 'opKind'>): string {
  return bill.opKind === 'Whole' ? OP_BILL_KIND_LABEL.Whole : OP_BILL_KIND_LABEL[bill.opKind].toLowerCase();
}

/** The visit's other bill that got services while this one was worked on, and how many. */
export function grownVisitBill(before: BillDetail, after: BillDetail): { bill: VisitBillDto; added: number } | null {
  const had = new Map((before.visitBills ?? []).map((b) => [b.id, b.services]));
  for (const bill of after.visitBills ?? []) {
    const added = bill.services - (had.get(bill.id) ?? 0);
    if (bill.status === 'Draft' && added > 0) {
      return { bill, added };
    }
  }
  return null;
}
