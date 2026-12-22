import { Button, makeStyles, tokens } from '@fluentui/react-components';
import { DismissRegular } from '@fluentui/react-icons';
import { isApiError } from '@hc360/core';
import { useQueries, useQueryClient } from '@tanstack/react-query';
import { useEffect, useEffectEvent, useState } from 'react';
import { ConfirmDialog } from '@/components/ConfirmDialog';
import type { Tone } from '@/components/ListRow';
import { RowCard } from '@/components/ListRow';
import { Notice } from '@/components/States';
import { StatusPill } from '@/components/StatusPill';
import { useFormat } from '@/i18n/useFormat';
import { useT } from '@/i18n';
import { describeError } from '@/lib/errors';
import { roomOrderApi, roomOrderKeys, roomOrderQueries, type PublicRoomOrder, type RoomOrderStatus } from './api';
import { CANCELLED_KEY, FOR_KEY, STATUS_KEY } from './model';

const useStyles = makeStyles({
  list: { display: 'flex', flexDirection: 'column', gap: '12px', margin: 0, padding: 0, listStyle: 'none' },
  heading: { margin: '0 0 8px', fontSize: tokens.fontSizeBase500, fontWeight: tokens.fontWeightSemibold },
  order: { display: 'flex', flexDirection: 'column', gap: '6px' },
  top: { display: 'flex', flexWrap: 'wrap', alignItems: 'center', justifyContent: 'space-between', gap: '8px' },
  number: { fontWeight: tokens.fontWeightSemibold, fontSize: tokens.fontSizeBase400 },
  muted: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  lines: { margin: 0, paddingLeft: '18px' },
  actions: { display: 'flex', justifyContent: 'flex-end' },
});

const TONE: Record<RoomOrderStatus, Tone> = {
  Placed: 'brand',
  Accepted: 'warning',
  OnTheWay: 'brand',
  Delivered: 'success',
  Cancelled: 'neutral',
};

/**
 * The orders this phone placed from the bed (the ones it remembers, newest first) and where each has got to. An order
 * the server no longer answers for (the stay ended, the bed has a new card) is forgotten.
 */
export function YourOrders({
  token,
  orderIds,
  onForget,
}: {
  token: string;
  orderIds: readonly string[];
  onForget: (orderId: string) => void;
}) {
  const styles = useStyles();
  const t = useT();
  const orders = useQueries({ queries: orderIds.map((id) => roomOrderQueries.order(token, id)) });
  const gone = orderIds.filter((_, index) => {
    const error = orders[index]?.error;
    return isApiError(error) && error.status === 404;
  });
  const forget = useEffectEvent(onForget);
  const goneIds = gone.join(',');
  useEffect(() => {
    for (const id of goneIds ? goneIds.split(',') : []) {
      forget(id);
    }
  }, [goneIds]);

  const shown = orders.map((query) => query.data).filter((order): order is PublicRoomOrder => Boolean(order));
  if (shown.length === 0) {
    return null;
  }
  return (
    <section aria-labelledby="room-orders-mine">
      <h2 id="room-orders-mine" className={styles.heading}>
        {t('roomOrder.mine')}
      </h2>
      <ul className={styles.list}>
        {shown.map((order) => (
          <li key={order.id}>
            <OrderCard token={token} order={order} />
          </li>
        ))}
      </ul>
    </section>
  );
}

function OrderCard({ token, order }: { token: string; order: PublicRoomOrder }) {
  const styles = useStyles();
  const t = useT();
  const format = useFormat();
  const queryClient = useQueryClient();
  const [asking, setAsking] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);

  const cancel = async () => {
    setBusy(true);
    setError(null);
    try {
      const cancelled = await roomOrderApi.cancel(token, order.id);
      queryClient.setQueryData(roomOrderKeys.order(token, order.id), cancelled);
      setAsking(false);
    } catch (caught) {
      setError(caught);
      setAsking(false);
      void queryClient.invalidateQueries({ queryKey: roomOrderKeys.order(token, order.id) });
    } finally {
      setBusy(false);
    }
  };

  return (
    <RowCard>
      <div className={styles.order}>
        <span className={styles.top}>
          <span className={styles.number}>{order.orderNumber}</span>
          <StatusPill tone={TONE[order.status]}>{t(STATUS_KEY[order.status])}</StatusPill>
        </span>
        <span className={styles.muted}>
          {t('roomOrder.placedAt', { time: format.time(order.placedAt) })} · {t(FOR_KEY[order.for])}
        </span>
        <ul className={styles.lines}>
          {order.lines.map((line, index) => (
            <li key={index}>
              {line.quantity} × {line.name} · {format.inr(line.amount)}
            </li>
          ))}
        </ul>
        {order.notes && <span className={styles.muted}>{order.notes}</span>}
        <strong>
          {order.status === 'Delivered'
            ? t('roomOrder.charged', { amount: format.inr(order.chargedAmount ?? order.amount) })
            : `${t('roomOrder.total')}: ${format.inr(order.amount)}`}
        </strong>
        {order.status === 'Cancelled' && (
          <span className={styles.muted}>
            {order.cancelledAs ? `${t(CANCELLED_KEY[order.cancelledAs])}. ` : ''}
            {t('roomOrder.noCharge')}
          </span>
        )}
        {error !== null && <Notice intent="warning">{describeError(error, t, 'errors.saveTitle').message}</Notice>}
        {order.canCancel && (
          <span className={styles.actions}>
            <Button icon={<DismissRegular />} onClick={() => setAsking(true)}>
              {t('roomOrder.cancel')}
            </Button>
          </span>
        )}
      </div>
      <ConfirmDialog
        open={asking}
        title={t('roomOrder.cancel.title', { number: order.orderNumber })}
        confirmLabel={t('roomOrder.cancel')}
        dismissLabel={t('roomOrder.cancel.keep')}
        destructive
        busy={busy}
        onConfirm={() => void cancel()}
        onDismiss={() => setAsking(false)}
      >
        {t('roomOrder.cancel.body')}
      </ConfirmDialog>
    </RowCard>
  );
}
