import {
  Badge,
  Button,
  Caption1,
  makeStyles,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  MessageBarTitle,
  Subtitle2,
  Text,
  tokens,
} from '@fluentui/react-components';
import {
  ArrowUndoRegular,
  CheckmarkRegular,
  EditRegular,
  FoodRegular,
  StopRegular,
  WarningRegular,
} from '@fluentui/react-icons';
import { formatDateOnly, formatDateTime, todayIso } from '@hc360/core';
import { DataTable, EmptyState, ErrorState, StatusBadge, useNotify } from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { usePermission } from '@/lib/permissions';
import { ReasonDialog } from '@/modules/inpatient/ReasonDialog';
import { DIET_SOURCE_LABEL, dietaryApi, dietaryKeys, dietaryQueries, type DietOrderDto } from './api';
import { DietOrderDialog, type DietAdmission } from './DietOrderDialog';
import {
  describeSlots,
  dietInForce,
  gainsDaysFrom,
  isScheduledChange,
  PREFERENCE_LABEL,
  stopDescription,
} from './rules';

const useStyles = makeStyles({
  current: {
    display: 'flex',
    flexDirection: 'column',
    gap: '6px',
    padding: '12px 14px',
    borderRadius: tokens.borderRadiusLarge,
    backgroundColor: tokens.colorNeutralBackground2,
    marginBottom: '16px',
  },
  head: { display: 'flex', alignItems: 'center', gap: '8px', flexWrap: 'wrap', justifyContent: 'space-between' },
  actions: { display: 'flex', gap: '8px', flexWrap: 'wrap' },
  allergy: { color: tokens.colorPaletteRedForeground1, fontWeight: tokens.fontWeightSemibold },
  muted: { color: tokens.colorNeutralForeground3 },
});

/** The admission's diet: the current order with its rounds and restrictions, changes and history (DIET-01). */
export function AdmissionDietPanel({ admission, canOrder }: { admission: DietAdmission; canOrder: boolean }) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const canManage = usePermission('dietary.orders.manage') && canOrder;
  const orders = useQuery(dietaryQueries.admissionOrders(admission.admissionId));
  const [editing, setEditing] = useState<'new' | DietOrderDto | null>(null);
  const [stopping, setStopping] = useState<DietOrderDto | null>(null);
  const [withdrawing, setWithdrawing] = useState<DietOrderDto | null>(null);
  const today = todayIso();
  // The diet served today; a change from a later day waits beside it until then.
  const { current, next } = dietInForce(orders.data ?? [], today);
  const dietOf = (o: DietOrderDto) => o.dietName ?? o.dietCode ?? 'Another diet';

  const refresh = () => void queryClient.invalidateQueries({ queryKey: dietaryKeys.all });
  const review = useMutation({
    mutationFn: (order: DietOrderDto) => dietaryApi.reviewOrder(order.id),
    onSuccess: () => {
      notify.success('Diet reviewed');
      refresh();
    },
    onError: (error) => notify.error(error, 'Could not mark the diet as reviewed'),
  });
  const stop = useMutation({
    mutationFn: ({ order, reason }: { order: DietOrderDto; reason: string }) => dietaryApi.stopOrder(order.id, reason),
    onSuccess: () => {
      notify.success('Diet stopped', 'Meals not yet served were cancelled.');
      setStopping(null);
      refresh();
    },
  });
  // A change withdrawn before its day: the order before it stays in force on the days the change would have had.
  const keptOnWithdrawal = (withdrawn: DietOrderDto) => gainsDaysFrom(orders.data ?? [], withdrawn);
  const withdrawingKept = withdrawing ? keptOnWithdrawal(withdrawing) : null;
  const withdraw = useMutation({
    mutationFn: ({ order, reason }: { order: DietOrderDto; reason: string }) => dietaryApi.stopOrder(order.id, reason),
    onSuccess: (_, { order }) => {
      const kept = keptOnWithdrawal(order);
      notify.success(
        'Change withdrawn',
        kept
          ? `${dietOf(kept)} stays in force from ${formatDateOnly(order.startDate)} as well.`
          : `${dietOf(order)} will not start on ${formatDateOnly(order.startDate)}.`,
      );
      setWithdrawing(null);
      refresh();
    },
  });

  if (orders.error) {
    return <ErrorState error={orders.error} onRetry={() => void orders.refetch()} />;
  }

  return (
    <div>
      {current ? (
        <section className={styles.current} aria-label="Current diet">
          <div className={styles.head}>
            <Subtitle2 as="h3">
              {current.dietName ?? current.dietCode} · {PREFERENCE_LABEL[current.preference]}
            </Subtitle2>
            {canManage && (
              <div className={styles.actions}>
                {current.needsReview && (
                  <Button
                    size="small"
                    appearance="primary"
                    icon={<CheckmarkRegular />}
                    disabled={review.isPending}
                    onClick={() => review.mutate(current)}
                  >
                    Mark reviewed
                  </Button>
                )}
                <Button size="small" icon={<EditRegular />} onClick={() => setEditing(current)}>
                  Change diet
                </Button>
                {isScheduledChange(current, today) ? (
                  <Button size="small" icon={<ArrowUndoRegular />} onClick={() => setWithdrawing(current)}>
                    Withdraw
                  </Button>
                ) : (
                  <Button size="small" icon={<StopRegular />} onClick={() => setStopping(current)}>
                    Stop
                  </Button>
                )}
              </div>
            )}
          </div>
          {current.needsReview && (
            <MessageBar intent="warning">
              <MessageBarBody>
                <MessageBarTitle>Needs a dietitian's review</MessageBarTitle>
                {current.source === 'ClinicalOrder' && next && current.endDate
                  ? `Created from a clinical order. ${dietOf(next)} is scheduled from ${formatDateOnly(next.startDate)} and replaces it then: confirm that change still stands, or withdraw it.`
                  : 'Created from a clinical order with a default diet. Confirm or change it.'}
              </MessageBarBody>
            </MessageBar>
          )}
          <Text>{describeSlots(current.meals)}</Text>
          {current.restrictions.length > 0 && <Text>Restrictions: {current.restrictions.join(', ')}</Text>}
          {current.allergyNotes && (
            <Text className={styles.allergy}>
              <WarningRegular aria-hidden /> Food allergies: {current.allergyNotes}
            </Text>
          )}
          {(current.fluidRestrictionMl || current.calorieTargetKcal) && (
            <Text>
              {current.fluidRestrictionMl ? `Fluids up to ${current.fluidRestrictionMl} ml/day` : ''}
              {current.fluidRestrictionMl && current.calorieTargetKcal ? ' · ' : ''}
              {current.calorieTargetKcal ? `${current.calorieTargetKcal} kcal/day` : ''}
            </Text>
          )}
          {current.instructions && <Text>Kitchen: {current.instructions}</Text>}
          <Caption1 className={styles.muted}>
            From {formatDateOnly(current.startDate)}
            {current.endDate ? ` until ${formatDateOnly(current.endDate)}` : ''} · ordered by{' '}
            {current.orderedByName ?? DIET_SOURCE_LABEL[current.source]} ({DIET_SOURCE_LABEL[current.source]})
          </Caption1>
          {next && (
            <MessageBar intent="info">
              <MessageBarBody>
                From {formatDateOnly(next.startDate)} the diet changes to {dietOf(next)}; meals until then are served as
                above.
              </MessageBarBody>
              {canManage && (
                <MessageBarActions>
                  <Button size="small" icon={<ArrowUndoRegular />} onClick={() => setWithdrawing(next)}>
                    Withdraw change
                  </Button>
                </MessageBarActions>
              )}
            </MessageBar>
          )}
        </section>
      ) : orders.data && orders.data.length > 0 ? (
        <MessageBar intent="info" style={{ marginBottom: 12 }}>
          <MessageBarBody>No diet is active now, so no meals are planned.</MessageBarBody>
          {canManage && (
            <MessageBarActions>
              <Button size="small" onClick={() => setEditing('new')}>
                Order diet
              </Button>
            </MessageBarActions>
          )}
        </MessageBar>
      ) : orders.data ? (
        <EmptyState
          icon={<FoodRegular />}
          title="No diet ordered"
          description="The patient gets no hospital meals until a diet is ordered."
          action={
            canManage ? (
              <Button appearance="primary" icon={<FoodRegular />} onClick={() => setEditing('new')}>
                Order diet
              </Button>
            ) : undefined
          }
        />
      ) : null}

      {orders.data && orders.data.length > 0 && (
        <DataTable
          ariaLabel="Diet history"
          rows={orders.data}
          getRowId={(o) => o.id}
          size="small"
          columns={[
            {
              key: 'diet',
              header: 'Diet',
              render: (o) => `${o.dietName ?? o.dietCode ?? ''} · ${PREFERENCE_LABEL[o.preference]}`,
            },
            { key: 'from', header: 'From', width: 130, render: (o) => formatDateOnly(o.startDate) },
            { key: 'to', header: 'Until', width: 130, render: (o) => (o.endDate ? formatDateOnly(o.endDate) : '—') },
            {
              key: 'by',
              header: 'Ordered',
              priority: 'low',
              render: (o) => `${o.orderedByName ?? ''} · ${formatDateTime(o.createdAt)}`,
            },
            {
              key: 'status',
              header: 'Status',
              width: 150,
              render: (o) => (
                <span>
                  {isScheduledChange(o, today) ? (
                    <Badge size="small" appearance="tint" color="informative">
                      Scheduled
                    </Badge>
                  ) : (
                    <StatusBadge status={o.status} tone={o.status === 'Active' ? 'success' : 'informative'} />
                  )}
                  {o.needsReview && (
                    <Badge size="small" appearance="tint" color="warning" style={{ marginLeft: 4 }}>
                      Review
                    </Badge>
                  )}
                  {o.stopReason && <Caption1 block>{o.stopReason}</Caption1>}
                </span>
              ),
            },
          ]}
          emptyTitle="No diet orders"
        />
      )}
      {orders.isLoading && <Caption1 className={styles.muted}>Loading diet orders…</Caption1>}

      {editing && (
        <DietOrderDialog
          admission={admission}
          current={editing === 'new' ? null : editing}
          onClose={() => setEditing(null)}
        />
      )}
      <ReasonDialog
        open={stopping !== null}
        title="Stop this diet?"
        description={stopDescription(
          next ? `${dietOf(next)} still starts on ${formatDateOnly(next.startDate)}.` : null,
        )}
        placeholder="e.g. Diet no longer needed; patient eats home food"
        confirmLabel="Stop diet"
        destructive
        busy={stop.isPending}
        error={stop.error}
        onConfirm={(reason) => stopping && stop.mutate({ order: stopping, reason })}
        onCancel={() => {
          setStopping(null);
          stop.reset();
        }}
      />
      <ReasonDialog
        open={withdrawing !== null}
        title={
          withdrawing
            ? `Withdraw the change to ${dietOf(withdrawing)} from ${formatDateOnly(withdrawing.startDate)}?`
            : 'Withdraw this change?'
        }
        description={
          withdrawingKept
            ? `${dietOf(withdrawingKept)} stays in force on that day and after, until another change.`
            : 'The change will not start. Order a diet for the days after if the patient needs one.'
        }
        placeholder="e.g. Surgery postponed"
        confirmLabel="Withdraw change"
        busy={withdraw.isPending}
        error={withdraw.error}
        onConfirm={(reason) => withdrawing && withdraw.mutate({ order: withdrawing, reason })}
        onCancel={() => {
          setWithdrawing(null);
          withdraw.reset();
        }}
      />
    </div>
  );
}
