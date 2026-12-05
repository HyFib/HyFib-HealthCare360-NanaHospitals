import {
  Button,
  Caption1,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Dropdown,
  Field,
  Input,
  MessageBar,
  MessageBarBody,
  Option,
  Spinner,
  Text,
} from '@fluentui/react-components';
import { formatDateOnly, formatInr, isApiError } from '@hc360/core';
import { DataTable, useNotify } from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import type { VendorListItem } from './api';
import {
  autoAllocate,
  paymentModeLabel,
  toPaise,
  VENDOR_PAYMENT_MODES,
  vendorPaymentApi,
  vendorPaymentKeys,
  vendorPaymentQueries,
  type VendorPaymentMode,
} from './payments';
import { VendorPicker } from './VendorPicker';

/** Today's date as the server reads it (yyyy-MM-dd, the hospital's calendar day is the browser's on the LAN). */
function today(): string {
  const now = new Date();
  return `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}-${String(now.getDate()).padStart(2, '0')}`;
}

/**
 * Records a payment to a supplier and sets it against the supplier's open purchase invoices. The amount is spread over the
 * oldest invoices first and can be changed invoice by invoice; what no invoice takes is kept as an advance. The server
 * checks every amount again.
 */
export function PaymentDialog({ onClose }: { onClose: () => void }) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [vendor, setVendor] = useState<VendorListItem | null>(null);
  const [paidOn, setPaidOn] = useState(today());
  const [mode, setMode] = useState<VendorPaymentMode>('BankTransfer');
  const [reference, setReference] = useState('');
  const [amount, setAmount] = useState('');
  const [remarks, setRemarks] = useState('');
  const [allocations, setAllocations] = useState<Record<string, number>>({});
  const invoices = useQuery({ ...vendorPaymentQueries.openInvoices(vendor?.id ?? ''), enabled: Boolean(vendor) });
  const open = invoices.data ?? [];

  const amountNumber = Number(amount);
  const valid = Number.isFinite(amountNumber) && amountNumber > 0;
  const allocated = Object.values(allocations).reduce((sum, v) => sum + toPaise(v), 0) / 100;
  const over = valid && toPaise(allocated) > toPaise(amountNumber);
  const overInvoice = open.some((i) => toPaise(allocations[i.goodsReceiptId] ?? 0) > toPaise(i.outstanding));

  const record = useMutation({
    mutationFn: () =>
      vendorPaymentApi.record({
        vendorId: vendor?.id ?? '',
        paidOn,
        mode,
        reference: reference.trim() || null,
        amount: amountNumber,
        remarks: remarks.trim() || null,
        allocations: Object.entries(allocations)
          .filter(([, v]) => v > 0)
          .map(([goodsReceiptId, v]) => ({ goodsReceiptId, amount: v })),
      }),
    onSuccess: (payment) => {
      void queryClient.invalidateQueries({ queryKey: vendorPaymentKeys.all });
      notify.success(`Payment ${payment.number} recorded`);
      onClose();
    },
  });

  const canSave = Boolean(vendor) && valid && !over && !overInvoice && paidOn !== '' && !record.isPending;

  return (
    <Dialog open modalType="modal" onOpenChange={(_, d) => !d.open && !record.isPending && onClose()}>
      <DialogSurface style={{ maxWidth: 760 }}>
        <form
          onSubmit={(event) => {
            event.preventDefault();
            if (canSave) {
              record.mutate();
            }
          }}
        >
          <DialogBody>
            <DialogTitle>Record a payment to a supplier</DialogTitle>
            <DialogContent style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
              <VendorPicker
                value={vendor ? { name: vendor.name, code: vendor.code } : null}
                onPick={(v) => {
                  setVendor(v);
                  setAllocations({});
                }}
                required
                autoFocus
              />
              <div style={{ display: 'flex', flexWrap: 'wrap', gap: 12 }}>
                <Field label="Paid on" required style={{ minWidth: 160 }}>
                  <Input type="date" value={paidOn} max={today()} onChange={(_, d) => setPaidOn(d.value)} />
                </Field>
                <Field label="Mode" required style={{ minWidth: 240 }}>
                  <Dropdown
                    value={paymentModeLabel[mode]}
                    selectedOptions={[mode]}
                    onOptionSelect={(_, d) => d.optionValue && setMode(d.optionValue as VendorPaymentMode)}
                  >
                    {VENDOR_PAYMENT_MODES.map((m) => (
                      <Option key={m} value={m}>
                        {paymentModeLabel[m]}
                      </Option>
                    ))}
                  </Dropdown>
                </Field>
                <Field label="Cheque no. or bank reference" style={{ minWidth: 220 }}>
                  <Input value={reference} maxLength={60} onChange={(_, d) => setReference(d.value)} />
                </Field>
                <Field
                  label="Amount paid (₹)"
                  required
                  validationMessage={amount !== '' && !valid ? 'Enter the amount paid.' : undefined}
                  validationState={amount !== '' && !valid ? 'error' : 'none'}
                >
                  <Input
                    type="number"
                    min={0}
                    step="0.01"
                    value={amount}
                    onChange={(_, d) => {
                      setAmount(d.value);
                      setAllocations(autoAllocate(open, Number(d.value)));
                    }}
                  />
                </Field>
              </div>
              {vendor && (
                <DataTable
                  ariaLabel="Open purchase invoices"
                  size="small"
                  rows={open}
                  loading={invoices.isLoading}
                  getRowId={(i) => i.goodsReceiptId}
                  emptyTitle="No invoice is waiting for payment"
                  emptyDescription="A payment with no invoice named is kept as an advance on the supplier's account."
                  columns={[
                    {
                      key: 'invoice',
                      header: 'Supplier invoice',
                      render: (i) => (
                        <span>
                          <Text weight="semibold">{i.vendorInvoiceNumber}</Text>
                          <Caption1 block>
                            {formatDateOnly(i.invoiceDate)} · {i.grnNumber}
                          </Caption1>
                        </span>
                      ),
                    },
                    { key: 'amount', header: 'Invoice', align: 'end', render: (i) => formatInr(i.amount) },
                    { key: 'left', header: 'Left to pay', align: 'end', render: (i) => formatInr(i.outstanding) },
                    {
                      key: 'pay',
                      header: 'Pay now',
                      align: 'end',
                      width: 140,
                      render: (i) => (
                        <Input
                          type="number"
                          size="small"
                          min={0}
                          step="0.01"
                          aria-label={`Amount for invoice ${i.vendorInvoiceNumber}`}
                          value={allocations[i.goodsReceiptId] ? String(allocations[i.goodsReceiptId]) : ''}
                          onChange={(_, d) =>
                            setAllocations((current) => ({ ...current, [i.goodsReceiptId]: Number(d.value) || 0 }))
                          }
                        />
                      ),
                    },
                  ]}
                />
              )}
              <Field label="Remarks">
                <Input value={remarks} maxLength={500} onChange={(_, d) => setRemarks(d.value)} />
              </Field>
              {valid && (
                <Caption1>
                  Set against invoices: {formatInr(allocated)}. Advance on account:{' '}
                  {formatInr(Math.max(0, amountNumber - allocated))}.
                </Caption1>
              )}
              {over && (
                <MessageBar intent="error">
                  <MessageBarBody>The invoices named take more than the amount paid.</MessageBarBody>
                </MessageBar>
              )}
              {overInvoice && (
                <MessageBar intent="error">
                  <MessageBarBody>An invoice is paid more than what is left on it.</MessageBarBody>
                </MessageBar>
              )}
              {record.isError && (
                <MessageBar intent="error" layout="multiline">
                  <MessageBarBody>
                    {isApiError(record.error) ? record.error.userMessage : 'The payment could not be saved. Try again.'}
                  </MessageBarBody>
                </MessageBar>
              )}
            </DialogContent>
            <DialogActions>
              <Button onClick={onClose} disabled={record.isPending}>
                Go back
              </Button>
              <Button
                type="submit"
                appearance="primary"
                disabled={!canSave}
                icon={record.isPending ? <Spinner size="tiny" aria-hidden /> : undefined}
              >
                Record payment
              </Button>
            </DialogActions>
          </DialogBody>
        </form>
      </DialogSurface>
    </Dialog>
  );
}
