import { Button, makeStyles, Spinner } from '@fluentui/react-components';
import { ArrowDownloadRegular, ReceiptRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { ListRow, RowCard } from '@/components/ListRow';
import { useT } from '@/i18n';
import { useFormat } from '@/i18n/useFormat';
import { downloadServerPdf } from '@/lib/pdf';
import { useToast } from '@/lib/toast';
import type { PortalReceipt } from '@/lib/types';
import { receiptPdfPath } from '@/modules/bills/api';
import { RECEIPT_PURPOSE } from '@/modules/bills/labels';

const useStyles = makeStyles({
  list: { display: 'flex', flexDirection: 'column', gap: '8px' },
});

/**
 * Receipts the patient can keep (PP-02, SRS revision 2.3): the amount, what it paid for, when and how, the receipt
 * number (the counter's series) and, for an online payment, the gateway's payment id their bank also shows. Each has
 * the hospital's PDF of the receipt. On the bills page each names its appointment or bill; on the appointment's page
 * that would repeat the page (`showFor`).
 */
export function PaymentReceipts({ receipts, showFor }: { receipts: readonly PortalReceipt[]; showFor: boolean }) {
  const styles = useStyles();
  return (
    <div className={styles.list}>
      {receipts.map((receipt) => (
        <ReceiptRow key={receipt.id} receipt={receipt} showFor={showFor} />
      ))}
    </div>
  );
}

function ReceiptRow({ receipt, showFor }: { receipt: PortalReceipt; showFor: boolean }) {
  const t = useT();
  const f = useFormat();
  const toast = useToast();
  const [busy, setBusy] = useState(false);

  const download = async () => {
    setBusy(true);
    try {
      const result = await downloadServerPdf(receiptPdfPath(receipt.id), `receipt-${receipt.receiptNumber}`);
      if (result.status === 'unavailable') {
        toast.warning(t('document.pdfUnavailable.title'));
      } else {
        toast.success(t('document.pdfSaved'));
      }
    } catch (error) {
      toast.failure(error, t, 'document.pdfFailed');
    } finally {
      setBusy(false);
    }
  };

  const meta = [
    t('bills.receipt', { number: receipt.receiptNumber }),
    receipt.paymentReference ? t('receipts.paymentId', { id: receipt.paymentReference }) : null,
    showFor && receipt.appointmentNumber ? t('receipts.forAppointment', { number: receipt.appointmentNumber }) : null,
    showFor && !receipt.appointmentNumber && receipt.billNumber
      ? t('bills.receipt.for', { number: receipt.billNumber })
      : null,
    receipt.reversedAmount > 0 ? t('receipts.reversed', { amount: f.inr(receipt.reversedAmount) }) : null,
  ].filter((part): part is string => part !== null);

  return (
    <RowCard>
      <ListRow
        icon={<ReceiptRegular />}
        tone={receipt.reversedAmount > 0 ? 'warning' : 'success'}
        title={`${f.inr(receipt.amount)} · ${t(RECEIPT_PURPOSE[receipt.purpose])}`}
        subtitle={`${f.dateTime(receipt.receivedAt)} · ${receipt.paidOnline ? t('receipts.paidOnline') : receipt.modes}`}
        meta={meta.join(' · ')}
        chevron={false}
        trailing={
          // While busy the button stays focusable, so keyboard and screen-reader users keep their place.
          <Button
            icon={busy ? <Spinner size="tiny" aria-hidden /> : <ArrowDownloadRegular />}
            disabledFocusable={busy}
            aria-label={t('receipts.download', { number: receipt.receiptNumber })}
            onClick={() => void download()}
          >
            {busy ? t('document.preparingPdf') : t('document.downloadPdf')}
          </Button>
        }
      />
    </RowCard>
  );
}
