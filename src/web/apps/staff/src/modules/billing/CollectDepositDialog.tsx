import {
  Button,
  Caption1,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Field,
  Input,
  makeStyles,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  MessageBarTitle,
  Spinner,
  Text,
  Textarea,
  tokens,
} from '@fluentui/react-components';
import {
  CheckmarkCircleRegular,
  DoorArrowRightRegular,
  LinkRegular,
  PaymentRegular,
  PrintRegular,
} from '@fluentui/react-icons';
import { formatDateTime, formatInr, todayIso, useHotkey } from '@hc360/core';
import { useNotify, useUnsavedChanges } from '@hc360/ui';
import { useMutation, useQuery } from '@tanstack/react-query';
import { useRef, useState } from 'react';
import { usePermission } from '@/lib/permissions';
import { billingApi, billingQueries, type ReceiptDto } from './api';
import { isEnterToSubmit } from './enterSubmits';
import { useAttemptKey, useBillingPrint, useRefreshBilling } from './hooks';
import { ipApi } from './ipApi';
import { amountInputText, parseRupees } from './money';
import { PaymentLinkDialog } from './PaymentLinkDialog';
import { PaymentPanel } from './PaymentPanel';
import {
  checkPaymentLine,
  newPaymentLine,
  type PaymentLineDraft,
  paymentLinesChanged,
  summariseSplit,
} from './paymentRules';
import { PosSaleDialog } from './PosSaleDialog';
import { OpenShiftDialog } from './ShiftControls';
import { ActionError, Amount, KeyHint } from './ui';

const useStyles = makeStyles({
  body: { display: 'flex', flexDirection: 'column', gap: '14px' },
  head: { display: 'flex', justifyContent: 'space-between', alignItems: 'flex-end', gap: '16px', flexWrap: 'wrap' },
  label: { color: tokens.colorNeutralForeground3, textTransform: 'uppercase', letterSpacing: '0.5px' },
  total: {
    fontSize: '36px',
    lineHeight: '42px',
    fontWeight: tokens.fontWeightBold,
    color: tokens.colorBrandForeground1,
  },
  done: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    gap: '6px',
    padding: '8px 0',
    textAlign: 'center',
  },
  change: {
    fontSize: '40px',
    lineHeight: '48px',
    fontWeight: tokens.fontWeightBold,
    color: tokens.colorPaletteGreenForeground1,
  },
  muted: { color: tokens.colorNeutralForeground3 },
  row: { display: 'flex', gap: '8px', flexWrap: 'wrap' },
});

export interface DepositAccount {
  id: string;
  admissionNumber: string;
  patientName: string | null;
  uhid: string | null;
  depositBalance: number;
  estimatedAmount?: number;
  /** The surgery's approximate cost already on the stay. */
  surgeryEstimate?: number | null;
  /** The account as it was read, for a change of its surgery estimate. */
  version: number;
}

/**
 * In-patient advance (IPB-01) collected at the counter: any split of cash, card, UPI, cheque; or a card terminal, or a
 * payment link sent to the family. Prints the advance receipt on the counter printer.
 */
export function CollectDepositDialog({
  account,
  open,
  onClose,
  onCollected,
}: {
  account: DepositAccount;
  open: boolean;
  onClose: () => void;
  onCollected?: (receipt: ReceiptDto) => void;
}) {
  const styles = useStyles();
  const notify = useNotify();
  const refresh = useRefreshBilling();
  const { prefs, printReceipt, printReceiptById } = useBillingPrint();
  const canShift = usePermission('billing.shifts');
  const [attemptKey, renewAttempt] = useAttemptKey();
  const [lines, setLines] = useState<PaymentLineDraft[]>(() => [newPaymentLine('Cash', null)]);
  const [cashTendered, setCashTendered] = useState('');
  const [notes, setNotes] = useState('');
  const [estimate, setEstimate] = useState(amountInputText(account.surgeryEstimate));
  // What the stay's estimate is now: as it was read, then as this dialog saved it for the terminal or the link.
  const [savedEstimate, setSavedEstimate] = useState(account.surgeryEstimate ?? 0);
  const [showErrors, setShowErrors] = useState(false);
  const [done, setDone] = useState<{ receipt: ReceiptDto; change: number | null } | null>(null);
  const [side, setSide] = useState<'pos' | 'link' | 'shift' | null>(null);
  const [wasOpen, setWasOpen] = useState(open);
  const today = todayIso();
  if (open !== wasOpen) {
    setWasOpen(open);
    if (open) {
      setLines([newPaymentLine('Cash', null)]);
      setCashTendered('');
      setNotes('');
      setEstimate(amountInputText(account.surgeryEstimate));
      setSavedEstimate(account.surgeryEstimate ?? 0);
      setShowErrors(false);
      setDone(null);
    }
  }

  const shift = useQuery({ ...billingQueries.currentShift(), enabled: open && canShift });
  const summary = summariseSplit(lines, null, cashTendered);

  // Left empty, no surgery is estimated; as it was, nothing is sent.
  const parsedEstimate =
    estimate.trim() === '' ? { ok: true as const, rupees: 0 } : parseRupees(estimate, { allowZero: true });
  const estimateChanged = parsedEstimate.ok && parsedEstimate.rupees !== savedEstimate;
  const newEstimate = estimateChanged ? parsedEstimate.rupees : null;

  const editLines = (next: PaymentLineDraft[]) => {
    setLines(next);
    renewAttempt();
  };

  const collect = useMutation({
    mutationFn: () => {
      const payments = lines.map((line) => checkPaymentLine(line, today)).flatMap((c) => (c.ok ? [c.input] : []));
      return billingApi.collectDeposit(
        account.id,
        { payments, notes: notes.trim() || null, surgeryEstimate: newEstimate },
        { idempotencyKey: attemptKey },
      );
    },
    onSuccess: (receipt) => {
      renewAttempt();
      setDone({ receipt, change: summary.change });
      void refresh();
      onCollected?.(receipt);
      if (prefs.autoPrint) {
        void printReceipt(receipt);
      }
    },
  });

  // The terminal and the payment link print the stay's estimate, so a new one is saved before either opens.
  const payElsewhere = useMutation({
    mutationFn: async (next: 'pos' | 'link') => {
      if (newEstimate !== null) {
        await ipApi.estimateSurgery(account.id, newEstimate, account.version);
        setSavedEstimate(newEstimate);
        void refresh();
      }
      return next;
    },
    onSuccess: setSide,
    onError: (error) => notify.error(error, 'Could not save the surgery estimate'),
  });

  // What the cashier typed is not thrown away without asking (SRS UX-08); once collected there is nothing to lose.
  const guard = useUnsavedChanges({
    dirty:
      !done &&
      (cashTendered !== '' ||
        notes.trim() !== '' ||
        estimateChanged ||
        !parsedEstimate.ok ||
        paymentLinesChanged(lines, 'Cash', null)),
    busy: collect.isPending,
    open,
    onClose,
  });

  const problems = lines.map((line) => checkPaymentLine(line, today)).filter((c) => !c.ok);
  const canCollect = !collect.isPending && summary.total > 0 && !summary.shortTendered && parsedEstimate.ok;
  const submit = () => {
    if (problems.length > 0) {
      setShowErrors(true);
      return;
    }
    if (canCollect) {
      collect.mutate();
    }
  };
  const surface = useRef<HTMLDivElement>(null);
  useHotkey('mod+enter', submit, { enabled: open && !done && side === null, allowInInputs: true, within: surface });

  return (
    <>
      <Dialog open={open && side === null} onOpenChange={guard.onOpenChange}>
        <DialogSurface
          ref={surface}
          style={{ maxWidth: 820, width: '100%' }}
          onKeyDown={(event) => {
            // Enter in the amount or another typing box saves the advance, as the Collect button does (and Ctrl+Enter).
            if (!done && isEnterToSubmit(event)) {
              event.preventDefault();
              submit();
            }
          }}
        >
          <DialogBody>
            <DialogTitle>{done ? 'Advance received' : 'Collect IP advance'}</DialogTitle>
            <DialogContent className={styles.body}>
              {done ? (
                <div className={styles.done} role="status">
                  <CheckmarkCircleRegular fontSize={44} color={tokens.colorPaletteGreenForeground1} />
                  <Text size={500} weight="semibold">
                    {formatInr(done.receipt.amount)} advance received
                  </Text>
                  <Text>
                    Receipt {done.receipt.receiptNumber} · {formatDateTime(done.receipt.receivedAt)}
                  </Text>
                  {done.change !== null && done.change > 0 && (
                    <>
                      <Caption1 className={styles.muted}>Give back as change</Caption1>
                      <span className={styles.change}>{formatInr(done.change)}</span>
                    </>
                  )}
                </div>
              ) : (
                <>
                  <div className={styles.head}>
                    <div>
                      <Text weight="semibold">{account.patientName}</Text>
                      <Caption1 block className={styles.muted}>
                        {account.uhid} · Admission {account.admissionNumber} · advance held{' '}
                        <Amount value={account.depositBalance} />
                        {account.estimatedAmount ? ` · estimate ${formatInr(account.estimatedAmount)}` : ''}
                      </Caption1>
                    </div>
                    <div style={{ textAlign: 'end' }}>
                      <Caption1 block className={styles.label}>
                        Advance amount
                      </Caption1>
                      <span className={styles.total}>{formatInr(summary.total)}</span>
                    </div>
                  </div>
                  {canShift && shift.data === null && (
                    <MessageBar intent="warning">
                      <MessageBarBody>
                        <MessageBarTitle>No open shift</MessageBarTitle>
                        Open your cash counter shift so this advance is counted in your drawer.
                      </MessageBarBody>
                      <MessageBarActions>
                        <Button icon={<DoorArrowRightRegular />} onClick={() => setSide('shift')}>
                          Open shift
                        </Button>
                      </MessageBarActions>
                    </MessageBar>
                  )}
                  <PaymentPanel
                    due={null}
                    lines={lines}
                    onLinesChange={editLines}
                    cashTendered={cashTendered}
                    onCashTenderedChange={setCashTendered}
                    showErrors={showErrors}
                    today={today}
                    disabled={collect.isPending}
                  />
                  {/* Before the terminal and the link, which take the advance too: the receipt has to know it by then. */}
                  <Field
                    label="Estimated surgery cost (approx.)"
                    hint={
                      estimate.trim() === ''
                        ? 'For a surgery, type it here: left empty, the receipt shows no surgery cost.'
                        : 'Prints on the receipt with the advance paid so far and the balance.'
                    }
                    validationMessage={parsedEstimate.ok ? undefined : 'Type an amount in rupees'}
                  >
                    <Input
                      value={estimate}
                      onChange={(_, data) => setEstimate(data.value)}
                      inputMode="decimal"
                      contentBefore="₹"
                      disabled={collect.isPending}
                    />
                  </Field>
                  <div className={styles.row}>
                    <Button
                      icon={<PaymentRegular />}
                      onClick={() => payElsewhere.mutate('pos')}
                      disabled={collect.isPending || payElsewhere.isPending || !parsedEstimate.ok}
                    >
                      Card / UPI terminal
                    </Button>
                    <Button
                      icon={<LinkRegular />}
                      onClick={() => payElsewhere.mutate('link')}
                      disabled={collect.isPending || payElsewhere.isPending || !parsedEstimate.ok}
                    >
                      Send payment link
                    </Button>
                  </div>
                  <Field label="Note on the receipt" hint="Optional">
                    <Textarea
                      value={notes}
                      onChange={(_, data) => setNotes(data.value)}
                      maxLength={500}
                      rows={1}
                      resize="vertical"
                    />
                  </Field>
                  <ActionError error={collect.error} />
                </>
              )}
            </DialogContent>
            <DialogActions>
              {done ? (
                <>
                  <Button icon={<PrintRegular />} onClick={() => void printReceipt(done.receipt, 'Receipt80')}>
                    Receipt printer
                  </Button>
                  <Button icon={<PrintRegular />} onClick={() => void printReceipt(done.receipt, 'A4')}>
                    A4 receipt
                  </Button>
                  <Button appearance="primary" onClick={onClose} autoFocus>
                    Done
                  </Button>
                </>
              ) : (
                <>
                  <Button onClick={guard.requestClose} disabled={collect.isPending}>
                    Cancel
                  </Button>
                  <Button
                    appearance="primary"
                    size="large"
                    onClick={submit}
                    disabled={!canCollect}
                    icon={collect.isPending ? <Spinner size="tiny" aria-hidden /> : undefined}
                  >
                    Collect {formatInr(summary.total)}
                    <KeyHint>Enter</KeyHint>
                  </Button>
                </>
              )}
            </DialogActions>
          </DialogBody>
          {guard.dialogs}
        </DialogSurface>
      </Dialog>
      {side === 'pos' && (
        <PosSaleDialog
          open
          target={{ kind: 'ip', ipAccountId: account.id }}
          defaultAmount={summary.total > 0 ? summary.total : null}
          onClose={() => setSide(null)}
          onApproved={(sale) => {
            setSide(null);
            if (sale.receiptId) {
              void printReceiptById(sale.receiptId);
              notify.success('Advance received on the terminal', formatInr(sale.amount));
            } else {
              notify.warning(
                'Paid on the terminal, but no receipt yet',
                `${formatInr(sale.amount)}: do not take the money again.`,
              );
            }
            onClose();
          }}
        />
      )}
      {side === 'link' && (
        <PaymentLinkDialog open target={{ kind: 'ip', ipAccountId: account.id }} onClose={() => setSide(null)} />
      )}
      <OpenShiftDialog open={side === 'shift'} onClose={() => setSide(null)} onOpened={() => setSide(null)} />
    </>
  );
}
