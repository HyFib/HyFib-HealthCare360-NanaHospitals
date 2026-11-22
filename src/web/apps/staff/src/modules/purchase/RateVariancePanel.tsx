import {
  Button,
  Caption1,
  Field,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  Spinner,
  Table,
  TableBody,
  TableCell,
  TableHeader,
  TableHeaderCell,
  TableRow,
  Text,
  Textarea,
  tokens,
} from '@fluentui/react-components';
import { isApiError, formatInr } from '@hc360/core';
import { Section } from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { approvalKeys, approvalQueries, approvalsApi, type ApprovalRequestDto } from '@/modules/approvals/api';
import { formatQty } from '@/modules/inventory/format';
import { purchaseApi, type CreateGoodsReceiptRequest, type RateAboveOrder } from './api';
import { formatNetCost, MIN_VARIANCE_REASON, rateWithDiscount, varianceReasonProblem } from './rateVariance';

/** How often a request still waiting is looked at again. */
const POLL_MS = 20_000;

/**
 * A receipt against a purchase order that costs more than the order: the lines above it (the order's rate and discount, the
 * receipt's, and the difference), and the way to go on. The store asks, with a reason, for a second person who approves
 * purchases (never the one asking, nor whoever raised the order) to accept those quantities and rates; once they have, the
 * receipt is entered as it stands. A change to a quantity, rate or discount is not covered by the approval and is refused
 * again, so this shows again with what is above the order then.
 */
export function RateVariancePanel({
  variance,
  request,
  onEnter,
  entering,
  changed,
}: {
  variance: RateAboveOrder;
  /** The receipt as entered now: what is asked about, and what is entered. */
  request: () => CreateGoodsReceiptRequest;
  /** Enters the receipt again, now that it is approved. */
  onEnter: () => void;
  entering: boolean;
  /**
   * The receipt on the form is no longer the one the lines above were worked out for: asking is held until it is saved again,
   * which checks it with the server and shows what is above the order now, so what is asked for is what is shown.
   */
  changed: boolean;
}) {
  const [reason, setReason] = useState('');
  const [asked, setAsked] = useState<ApprovalRequestDto | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const ask = useMutation({
    mutationFn: () => purchaseApi.askRateVarianceApproval({ ...request(), rateVarianceReason: reason.trim() }),
    onSuccess: (approval) => {
      setAsked(approval);
      setProblem(null);
    },
  });
  const queryClient = useQueryClient();
  const withdraw = useMutation({
    mutationFn: (approval: ApprovalRequestDto) => approvalsApi.withdraw(approval.id, approval.version),
    onSuccess: (approval) => {
      setAsked(approval);
      queryClient.setQueryData(approvalKeys.detail(approval.id), approval);
    },
  });
  const state = useQuery({
    ...approvalQueries.detail(asked?.id ?? ''),
    enabled: Boolean(asked),
    refetchInterval: (query) => (query.state.data?.status === 'Pending' ? POLL_MS : false),
  });
  const current = state.data ?? asked;
  const waiting = current?.status === 'Pending';
  const approved = current?.status === 'Approved';
  const decidedAgainst = current !== null && !waiting && !approved;
  const askedAgain = ask.isPending;
  const withdrawError = withdraw.error
    ? isApiError(withdraw.error)
      ? withdraw.error.userMessage
      : 'Try again.'
    : null;
  const askError = ask.error ? (isApiError(ask.error) ? ask.error.userMessage : 'Try again.') : null;

  return (
    <Section
      title={`Priced above purchase order ${variance.purchaseOrder}`}
      description="What each unit costs (the rate less the discount, over the quantity and the free goods) is above what the order says. A second person who approves purchases accepts it, or the receipt follows the order."
    >
      <Table size="small" aria-label="Lines above the purchase order">
        <TableHeader>
          <TableRow>
            <TableHeaderCell>Item</TableHeaderCell>
            <TableHeaderCell>On the order</TableHeaderCell>
            <TableHeaderCell>On this receipt</TableHeaderCell>
            <TableHeaderCell>Above the order</TableHeaderCell>
          </TableRow>
        </TableHeader>
        <TableBody>
          {variance.lines.map((line) => (
            <TableRow key={line.orderLineId}>
              <TableCell>
                <Text weight="semibold">{line.itemName}</Text>
              </TableCell>
              <TableCell>
                <Text block>{rateWithDiscount(line.orderRate, line.orderDiscountPercent, formatInr)}</Text>
                <Caption1 block style={{ color: tokens.colorNeutralForeground3 }}>
                  {formatQty(line.orderQuantity)}
                  {line.orderFreeQuantity > 0 ? ` + ${formatQty(line.orderFreeQuantity)} free` : ''} ·{' '}
                  {formatNetCost(line.orderNetCost)} a unit
                </Caption1>
              </TableCell>
              <TableCell>
                <Text block>{rateWithDiscount(line.rate, line.discountPercent, formatInr)}</Text>
                <Caption1 block style={{ color: tokens.colorNeutralForeground3 }}>
                  {formatQty(line.quantity)}
                  {line.freeQuantity > 0 ? ` + ${formatQty(line.freeQuantity)} free` : ''} ·{' '}
                  {formatNetCost(line.netCost)} a unit
                </Caption1>
              </TableCell>
              <TableCell>
                <Text weight="semibold" style={{ color: tokens.colorPaletteRedForeground1 }}>
                  {formatInr(line.excessAmount)}
                </Text>
                <Caption1 block style={{ color: tokens.colorNeutralForeground3 }}>
                  {formatNetCost(line.netCost - line.orderNetCost)} a unit
                </Caption1>
                <Caption1 block style={{ color: tokens.colorNeutralForeground3 }}>
                  {line.why}
                </Caption1>
              </TableCell>
            </TableRow>
          ))}
        </TableBody>
      </Table>

      <div style={{ display: 'flex', flexDirection: 'column', gap: 12, marginTop: 12 }}>
        {waiting && current && (
          <MessageBar intent="info" layout="multiline">
            <MessageBarBody>
              <MessageBarTitle>Waiting for approval</MessageBarTitle>
              Asked for by {current.requestedByName}. Someone who approves purchases, who is neither the one who asked
              nor the one who raised the order, decides it in Approvals. Check again here, then enter the receipt.
            </MessageBarBody>
          </MessageBar>
        )}
        {approved && current && (
          <MessageBar intent="success" layout="multiline">
            <MessageBarBody>
              <MessageBarTitle>Accepted by {current.decidedByName ?? 'a second person'}</MessageBarTitle>
              These quantities and rates may be entered for this invoice, once. Change any of them and it must be asked
              for again.
            </MessageBarBody>
          </MessageBar>
        )}
        {decidedAgainst && current && (
          <MessageBar intent="warning" layout="multiline">
            <MessageBarBody>
              <MessageBarTitle>
                {current.status === 'Rejected'
                  ? 'Not accepted'
                  : current.status === 'Withdrawn'
                    ? 'Withdrawn'
                    : 'Not made'}
              </MessageBarTitle>
              {current.decisionNote ?? current.outcome ?? 'Ask again, or change the receipt to follow the order.'}
            </MessageBarBody>
          </MessageBar>
        )}
        {changed && (
          <MessageBar intent="warning" layout="multiline">
            <MessageBarBody>
              <MessageBarTitle>The receipt has changed since these lines were checked</MessageBarTitle>
              Save it again to check it against the order, so that what is asked for is what is shown here.
              {waiting
                ? ' A request already waiting was asked for the receipt as it was: withdraw it, or wait for its decision.'
                : ''}
            </MessageBarBody>
          </MessageBar>
        )}
        {withdrawError && (
          <MessageBar intent="error" layout="multiline">
            <MessageBarBody>
              <MessageBarTitle>Not withdrawn</MessageBarTitle>
              {withdrawError}
            </MessageBarBody>
          </MessageBar>
        )}
        {askError && (
          <MessageBar intent="error" layout="multiline">
            <MessageBarBody>
              <MessageBarTitle>Not asked</MessageBarTitle>
              {askError}
            </MessageBarBody>
          </MessageBar>
        )}

        {approved ? (
          <div>
            <Button
              appearance="primary"
              disabled={entering}
              icon={entering ? <Spinner size="tiny" aria-hidden /> : undefined}
              onClick={onEnter}
            >
              Enter the receipt
            </Button>
          </div>
        ) : waiting ? (
          <div style={{ display: 'flex', gap: 8 }}>
            <Button disabled={state.isFetching} onClick={() => void state.refetch()}>
              Check for a decision
            </Button>
            {current?.canWithdraw && (
              <Button disabled={withdraw.isPending} onClick={() => withdraw.mutate(current)}>
                Withdraw the request
              </Button>
            )}
          </div>
        ) : (
          <>
            <Field
              label="Why did the supplier invoice above the order?"
              required
              hint={`At least ${MIN_VARIANCE_REASON} characters; the approver reads it.`}
              validationMessage={problem ?? undefined}
            >
              <Textarea
                value={reason}
                rows={2}
                maxLength={500}
                onChange={(_, d) => {
                  setReason(d.value);
                  setProblem(null);
                }}
              />
            </Field>
            <div>
              <Button
                appearance="primary"
                disabled={askedAgain || changed}
                icon={askedAgain ? <Spinner size="tiny" aria-hidden /> : undefined}
                onClick={() => {
                  const missing = varianceReasonProblem(reason);
                  if (missing) {
                    setProblem(missing);
                    return;
                  }
                  ask.mutate();
                }}
              >
                Ask for approval of these rates
              </Button>
            </div>
          </>
        )}
      </div>
    </Section>
  );
}
