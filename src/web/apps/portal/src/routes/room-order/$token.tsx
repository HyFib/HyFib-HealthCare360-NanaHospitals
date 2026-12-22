import { Button, makeStyles, tokens } from '@fluentui/react-components';
import { ArrowClockwiseRegular } from '@fluentui/react-icons';
import { isApiError } from '@hc360/core';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute } from '@tanstack/react-router';
import { useEffect, useState } from 'react';
import { CheckingBrowser } from '@/components/CheckingBrowser';
import { PortalPage } from '@/components/PortalPage';
import { ErrorBlock, Notice, PageSpinner } from '@/components/States';
import { useT } from '@/i18n';
import { isWellFormedLinkToken } from '@/lib/linkToken';
import { prepareProof } from '@/lib/proofOfWork';
import {
  isOver,
  ROOM_CLOSED_NO_PATIENT,
  roomOrderApi,
  roomOrderKeys,
  roomOrderQueries,
  type PlaceRoomOrderRequest,
  type PublicRoomOrder,
} from '@/modules/roomOrder/api';
import { forgetOrder, rememberedOrders, rememberOrder } from '@/modules/roomOrder/model';
import { RoomMenu } from '@/modules/roomOrder/RoomMenu';
import { YourOrders } from '@/modules/roomOrder/YourOrders';
import { PortalFrame } from '@/shell/PortalFrame';

/**
 * Food ordered to the bed with the QR card at the bed (CAN-05): {portal}/portal/room-order/{token}. No sign-in. The
 * token names the bed, not a person, so it stays in the address (the card is scanned again at the bed); what is ordered
 * is charged to the stay of whoever is admitted in the bed, and only once the canteen hands it over there.
 */
export const Route = createFileRoute('/room-order/$token')({
  component: RoomOrderPage,
});

/** The server's code when the hospital has turned the canteen off (FeatureGate). */
const FEATURE_OFF = 'feature.disabled';

const useStyles = makeStyles({
  place: { margin: 0, fontSize: tokens.fontSizeBase400, fontWeight: tokens.fontWeightSemibold },
  // In one piece on a narrow phone: "GW-12-1" broken at its hyphen over two lines reads as another bed.
  bed: { display: 'inline-block' },
  hospital: { margin: 0, color: tokens.colorNeutralForeground2 },
  page: { display: 'flex', flexDirection: 'column', gap: '24px' },
  heading: { margin: '0', fontSize: tokens.fontSizeBase500, fontWeight: tokens.fontWeightSemibold },
});

function RoomOrderPage() {
  const styles = useStyles();
  const { token } = Route.useParams();
  const t = useT();
  const queryClient = useQueryClient();
  const valid = isWellFormedLinkToken(token);
  const menu = useQuery({ ...roomOrderQueries.menu(token), enabled: valid });
  const [orderIds, setOrderIds] = useState<string[]>(() => (valid ? rememberedOrders(token) : []));
  const [placed, setPlaced] = useState<PublicRoomOrder | null>(null);
  const [lateInvalid, setLateInvalid] = useState(false);
  const [checking, setChecking] = useState(false);
  // "The canteen will bring it" is said only while it is true: not once the order is delivered, cancelled or gone.
  const latest = useQuery({ ...roomOrderQueries.order(token, placed?.id ?? ''), enabled: placed !== null });
  const coming = placed && orderIds.includes(placed.id) && !isOver((latest.data ?? placed).status) ? placed : null;
  const open = Boolean(menu.data) && menu.data?.closed === null;
  // Solved while the order is put together, so placing it does not wait (SRS SEC-06); again after each order.
  useEffect(() => {
    if (open) {
      prepareProof('roomorder');
    }
  }, [open, placed]);

  const invalid =
    !valid || lateInvalid || (isApiError(menu.error) && menu.error.status === 404 && menu.error.code !== FEATURE_OFF);
  const off = isApiError(menu.error) && menu.error.code === FEATURE_OFF;

  const place = async (request: PlaceRoomOrderRequest) => {
    const order = await roomOrderApi.place(token, request, setChecking);
    rememberOrder(token, order.id);
    queryClient.setQueryData(roomOrderKeys.order(token, order.id), order);
    // Not read back from the phone's storage: a phone that keeps nothing still follows the order while the page is open.
    setOrderIds((ids) => [order.id, ...ids.filter((id) => id !== order.id)]);
    setPlaced(order);
    // What has sold out may have changed with this order.
    void queryClient.invalidateQueries({ queryKey: roomOrderKeys.menu(token) });
    window.scrollTo({ top: 0 });
    return order;
  };

  let content;
  if (invalid) {
    content = (
      <Notice intent="warning" title={t('roomOrder.invalid.title')}>
        {t('roomOrder.invalid.body')}
      </Notice>
    );
  } else if (off) {
    content = (
      <Notice intent="info" title={t('roomOrder.off.title')}>
        {t('roomOrder.off.body')}
      </Notice>
    );
  } else if (menu.isPending) {
    content = <PageSpinner />;
  } else if (!menu.data) {
    content = <ErrorBlock error={menu.error} onRetry={() => void menu.refetch()} />;
  } else {
    const data = menu.data;
    content = (
      <div className={styles.page}>
        <div>
          <p className={styles.place}>
            {data.ward} · {data.room ? `${t('roomOrder.room', { room: data.room })} · ` : ''}
            <span className={styles.bed}>{t('roomOrder.bed', { bed: data.bed })}</span>
          </p>
          <p className={styles.hospital}>{t('roomOrder.at', { hospital: data.hospital })}</p>
        </div>
        {coming && (
          <Notice intent="success" title={t('roomOrder.placed.title', { number: coming.orderNumber })}>
            {t('roomOrder.placed.body')}
          </Notice>
        )}
        <YourOrders
          token={token}
          orderIds={orderIds}
          onForget={(id) => {
            forgetOrder(token, id);
            setOrderIds((ids) => ids.filter((kept) => kept !== id));
          }}
        />
        {data.closed !== null ? (
          // Nobody is admitted in the bed (the only reason today); any other reason reads as ordering being off.
          <Notice
            intent="warning"
            title={t(data.closed === ROOM_CLOSED_NO_PATIENT ? 'roomOrder.noPatient.title' : 'roomOrder.off.title')}
            action={
              <Button icon={<ArrowClockwiseRegular />} onClick={() => void menu.refetch()}>
                {t('common.retry')}
              </Button>
            }
          >
            {t(data.closed === ROOM_CLOSED_NO_PATIENT ? 'roomOrder.noPatient.body' : 'roomOrder.off.body')}
          </Notice>
        ) : (
          <section aria-labelledby="room-order-menu" className={styles.page}>
            <h2 id="room-order-menu" className={styles.heading}>
              {t('roomOrder.menu')}
            </h2>
            <RoomMenu
              menu={data}
              status={<CheckingBrowser active={checking} />}
              onPlace={place}
              onError={(error) => {
                if (isApiError(error) && error.status === 404) {
                  setLateInvalid(true);
                  return true;
                }
                if (isApiError(error) && error.status === 422) {
                  // Sold out, off the menu, or nobody admitted any more: the menu as it is now.
                  void menu.refetch();
                }
                return false;
              }}
            />
          </section>
        )}
      </div>
    );
  }

  return (
    <PortalFrame navigation={false} brandTarget="/sign-in">
      <PortalPage title={t('roomOrder.title')} width="narrow">
        {content}
      </PortalPage>
    </PortalFrame>
  );
}
