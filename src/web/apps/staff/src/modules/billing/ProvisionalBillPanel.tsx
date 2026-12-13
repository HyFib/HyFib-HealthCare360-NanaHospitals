import {
  Button,
  Caption1,
  Field,
  makeStyles,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  Select,
  Text,
  tokens,
} from '@fluentui/react-components';
import { ArrowDownloadRegular, SendRegular } from '@fluentui/react-icons';
import { formatDateTime, formatInr, isApiError } from '@hc360/core';
import { ConfirmDialog, DataTable, ErrorState, LoadingState, Section, useNotify } from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { DocumentButtons } from '@/lib/DocumentButtons';
import { isPdfUnavailable, notifyPdfFailure, useServerDocuments } from '@/lib/documents';
import { usePermission } from '@/lib/permissions';
import { insuranceKeys } from '@/modules/insurance/api';
import {
  ipApi,
  ipKeys,
  ipQueries,
  provisionalBillPath,
  sentProvisionalBillPath,
  type IpAccountDetail,
  type ProvisionalBillPreview,
} from './ipApi';
import { PROVISIONAL_BILL_PURPOSE_LABEL, PROVISIONAL_BILL_PURPOSES, type ProvisionalBillPurpose } from './labels';
import { Amount, SummaryList, SummaryRow } from './ui';

const useStyles = makeStyles({
  stack: { display: 'flex', flexDirection: 'column', gap: '16px' },
  row: { display: 'flex', gap: '8px', flexWrap: 'wrap', alignItems: 'flex-end' },
  muted: { color: tokens.colorNeutralForeground3 },
});

/**
 * The stay's provisional bill for its insurer or TPA (G11): the final bill as it would be now, under the cashless form's
 * heads, with A (the charges), B (not payable), C (presented), D (approved so far) and E (further approval asked). The
 * desk prints it as a preview, then records it as sent: numbered `{IP number}/PB/{n}`, its PDF kept with the stay and the
 * pre-auth's documents. It is a statement of the charges, not a bill: it takes no bill number and never enters the GST
 * invoice series.
 */
export function ProvisionalBillPanel({ account }: { account: IpAccountDetail }) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const canSend = usePermission(['billing.ip.manage', 'insurance.preauth.manage']);
  // As the server chooses when none is given: an enhancement during the stay, the final authorisation once discharge begins.
  const [purpose, setPurpose] = useState<ProvisionalBillPurpose>(
    account.status === 'Open' ? 'Enhancement' : 'FinalAuthorisation',
  );
  const [confirming, setConfirming] = useState(false);
  const preview = useQuery(ipQueries.provisionalBill(account.id, purpose));
  const sent = useQuery(ipQueries.provisionalBills(account.id));
  const { downloadPdf } = useServerDocuments();
  const record = useMutation({
    mutationFn: () => ipApi.recordProvisionalBill(account.id, purpose),
    onSuccess: (bill) => {
      setConfirming(false);
      notify.success(
        `Provisional bill ${bill.number} recorded`,
        'Download its PDF from the list below to send it to the insurer or TPA.',
      );
      void queryClient.invalidateQueries({ queryKey: [...ipKeys.account(account.id), 'provisional-bill'] });
      void queryClient.invalidateQueries({ queryKey: [...ipKeys.account(account.id), 'provisional-bills'] });
      // The PDF is one of the pre-auth's documents now.
      void queryClient.invalidateQueries({ queryKey: insuranceKeys.preAuths });
    },
    onError: (error) => {
      setConfirming(false);
      if (isPdfUnavailable(error)) {
        notifyPdfFailure(notify, error);
      } else {
        notify.error(error, 'Could not record the provisional bill');
      }
    },
  });

  const p = preview.data;
  return (
    <Section
      title="Provisional bill for the insurer"
      description="The stay's charges as its final bill would have them now, under the heads of the cashless form, for an enhancement or the final authorisation. Not a bill: it takes no bill number and no GST invoice number."
    >
      <div className={styles.stack}>
        <div className={styles.row}>
          <Field label="Sent for">
            <Select value={purpose} onChange={(_, d) => setPurpose(d.value as ProvisionalBillPurpose)}>
              {PROVISIONAL_BILL_PURPOSES.map((value) => (
                <option key={value} value={value}>
                  {PROVISIONAL_BILL_PURPOSE_LABEL[value]}
                </option>
              ))}
            </Select>
          </Field>
          <DocumentButtons
            path={provisionalBillPath(account.id)}
            query={{ purpose }}
            documentType="bill.provisional"
            documentName="provisional bill"
            printLabel="Print preview"
            printHint="The provisional bill as it would be sent now, stamped as a preview: nothing is recorded."
            disabled={!p}
          />
          {canSend && (
            <Button
              appearance="primary"
              icon={<SendRegular />}
              disabled={!p}
              disabledFocusable={record.isPending}
              onClick={() => setConfirming(true)}
            >
              Record as sent
            </Button>
          )}
        </div>
        {preview.isLoading ? (
          <LoadingState label="Working out the provisional bill…" />
        ) : preview.error ? (
          <PreviewRefused error={preview.error} onRetry={() => void preview.refetch()} />
        ) : (
          p && <PreviewFigures preview={p} />
        )}
        <DataTable
          ariaLabel="Provisional bills sent to the insurer"
          rows={sent.data}
          loading={sent.isLoading}
          error={sent.error}
          onRetry={() => void sent.refetch()}
          getRowId={(b) => b.id}
          size="small"
          columns={[
            { key: 'no', header: 'Sent', render: (b) => <Text font="monospace">{b.number}</Text> },
            { key: 'for', header: 'For', render: (b) => PROVISIONAL_BILL_PURPOSE_LABEL[b.purpose] },
            { key: 'at', header: 'As at', priority: 'low', render: (b) => formatDateTime(b.asAt) },
            {
              key: 'presented',
              header: 'Presented (C)',
              align: 'end',
              render: (b) => <Amount value={b.presented} />,
            },
            {
              key: 'approved',
              header: 'Approved so far (D)',
              align: 'end',
              priority: 'low',
              render: (b) => <Amount value={b.approvedSoFar} />,
            },
            {
              key: 'asked',
              header: 'Further asked (E)',
              align: 'end',
              render: (b) => <Amount value={b.furtherRequested} strong />,
            },
          ]}
          rowActions={(b) => (
            <Button
              size="small"
              appearance="subtle"
              icon={<ArrowDownloadRegular />}
              aria-label={`Download ${b.number} as sent`}
              disabledFocusable={downloadPdf.isPending}
              onClick={() => downloadPdf.mutate(sentProvisionalBillPath(account.id, b.id))}
            />
          )}
          emptyTitle="None sent yet"
          emptyDescription="Record the provisional bill as sent when it goes to the insurer or TPA: its PDF is kept here and with the pre-auth."
        />
      </div>
      {confirming && p && (
        <ConfirmDialog
          open
          title={`Record ${p.stay.admissionNumber}/PB/${p.sequence} as sent?`}
          confirmLabel="Record as sent"
          busy={record.isPending}
          onConfirm={() => record.mutate()}
          onCancel={() => setConfirming(false)}
        >
          For {PROVISIONAL_BILL_PURPOSE_LABEL[purpose].toLowerCase()} to {p.cover.payer ?? 'the payer'}
          {p.cover.tpa ? ` through ${p.cover.tpa}` : ''}: {formatInr(p.totals.presented)} presented, and{' '}
          {formatInr(p.totals.furtherRequested)} of further approval asked, as the charges stand when you record it. Its
          PDF is kept with the stay{p.cover.preAuth ? ` and with pre-auth ${p.cover.preAuth.number}` : ''}. A
          provisional bill recorded as sent keeps its number: it cannot be taken back.
        </ConfirmDialog>
      )}
    </Section>
  );
}

/** A–E of the provisional bill as it would be now, the family's estimated share, and the heads that carry charges. */
function PreviewFigures({ preview: p }: { preview: ProvisionalBillPreview }) {
  const styles = useStyles();
  const excluded = p.lines.filter((l) => l.nonPayableReason !== null).length;
  const heads = p.heads.filter((h) => h.net !== 0 || h.nonPayable !== 0);
  return (
    <>
      <Caption1 className={styles.muted}>
        {p.stay.admissionNumber}/PB/{p.sequence} as at {formatDateTime(p.asAt)}, if recorded now
      </Caption1>
      <SummaryList>
        <SummaryRow label="Charges so far (A)" hint="As the final bill would have them now">
          <Amount value={p.totals.netCharges} />
        </SummaryRow>
        <SummaryRow
          label="Not payable by the insurer (B)"
          hint={
            excluded > 0
              ? `${excluded} item${excluded === 1 ? '' : 's'}, each with the payer's reason on the print`
              : undefined
          }
        >
          <Amount value={p.totals.nonPayable} />
        </SummaryRow>
        <SummaryRow label="Presented to the insurer (C = A − B)" strong>
          <Amount value={p.totals.presented} strong />
        </SummaryRow>
        <SummaryRow
          label="Approved so far (D)"
          hint={
            p.cover.preAuth
              ? `Pre-auth ${p.cover.preAuth.number}`
              : 'No pre-auth with this payer is recorded for the stay'
          }
        >
          <Amount value={p.totals.approvedSoFar} />
        </SummaryRow>
        <SummaryRow label="Further approval to ask (E = C − D)" strong>
          <Amount
            value={p.totals.furtherRequested}
            strong
            tone={p.totals.furtherRequested > 0 ? 'negative' : 'muted'}
          />
        </SummaryRow>
        <SummaryRow
          label="Family's estimated share"
          hint={`Not payable, and the co-pay of ${p.patientShare.coPayPercent}% on what is presented; the room-rent deduction is not estimated`}
        >
          <Amount value={p.patientShare.estimated} />
        </SummaryRow>
      </SummaryList>
      <DataTable
        ariaLabel="Charges by head of the cashless form"
        rows={heads}
        getRowId={(h) => h.head}
        size="small"
        columns={[
          { key: 'head', header: 'Head', render: (h) => h.name },
          { key: 'net', header: 'Charges (A)', align: 'end', render: (h) => <Amount value={h.net} /> },
          {
            key: 'np',
            header: 'Not payable (B)',
            align: 'end',
            render: (h) => <Amount value={h.nonPayable} tone={h.nonPayable > 0 ? 'neutral' : 'muted'} />,
          },
          {
            key: 'presented',
            header: 'Presented (C)',
            align: 'end',
            render: (h) => <Amount value={h.presented} strong />,
          },
        ]}
        emptyTitle="No charges yet"
      />
    </>
  );
}

/** Why there is no provisional bill now (a rule of the stay, such as its final bill being out), or the load failure. */
function PreviewRefused({ error, onRetry }: { error: unknown; onRetry: () => void }) {
  if (isApiError(error) && error.status === 422) {
    return (
      <MessageBar intent="info" layout="multiline">
        <MessageBarBody>
          <MessageBarTitle>No provisional bill now</MessageBarTitle>
          {error.userMessage}
        </MessageBarBody>
      </MessageBar>
    );
  }
  return <ErrorState error={error} onRetry={onRetry} title="Could not work out the provisional bill" />;
}
