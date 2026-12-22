import {
  Badge,
  Button,
  Caption1,
  Field,
  Input,
  Switch,
  Tab,
  TabList,
  Text,
  useRestoreFocusTarget,
} from '@fluentui/react-components';
import { DismissCircleRegular, FoodRegular, QrCodeRegular } from '@fluentui/react-icons';
import {
  formatDateOnly,
  formatInr,
  formatRelative,
  formatTime,
  todayIso,
  useRealtimeEvent,
  useSession,
} from '@hc360/core';
import {
  DataTable,
  FilterBar,
  Page,
  PageHeader,
  Section,
  StatusBadge,
  useNotify,
  WholeText,
  type StatusTone,
} from '@hc360/ui';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute, useNavigate } from '@tanstack/react-router';
import { useState, type ReactNode } from 'react';
import { usePermission } from '@/lib/permissions';
import { ReasonDialog } from '@/modules/billing/ui';
import {
  CANCEL_REASON_MAX,
  CANCELLATION_LABEL,
  nextStep,
  placeLabel,
  ROOM_ORDER_FOR_LABEL,
  ROOM_ORDER_STATUS_LABEL,
  roomOrderApi,
  roomOrderKeys,
  roomOrderQueries,
  type RoomOrderDto,
  type RoomOrderPlace,
  type RoomOrderStatus,
  type RoomOrderView,
} from '@/modules/canteen/roomOrders';
import { DIET_CATEGORY_LABEL } from '@/modules/dietary/api';
import { PREFERENCE_LABEL } from '@/modules/dietary/rules';

interface RoomOrdersSearch {
  view?: Exclude<RoomOrderView, 'Open'>;
  /** The day of the delivered or cancelled orders; today when not given. */
  date?: string;
}

export const Route = createFileRoute('/_app/canteen/room-orders')({
  validateSearch: (s: Record<string, unknown>): RoomOrdersSearch => ({
    view: s.view === 'Delivered' || s.view === 'Cancelled' ? s.view : undefined,
    date: typeof s.date === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(s.date) ? s.date : undefined,
  }),
  component: RoomOrdersPage,
});

/** The live event the server sends when an order is placed or moves on. */
export const ROOM_ORDER_CHANGED = 'canteen.roomOrder.changed';

const STATUS_TONE: Record<RoomOrderStatus, StatusTone> = {
  Placed: 'danger',
  Accepted: 'warning',
  OnTheWay: 'brand',
  Delivered: 'success',
  Cancelled: 'subtle',
};

const itemsOf = (order: RoomOrderDto) => order.lines.map((l) => `${l.quantity} × ${l.itemName}`).join(', ');

/** A place as `placeLabel` writes it, its bed in one piece: "GW-12-1" broken at its hyphen reads as another bed. */
function PlaceText({ place }: { place: RoomOrderPlace }) {
  const room = placeLabel({ ...place, bedLabel: null });
  const bed = placeLabel({ wardName: null, roomNumber: null, bedLabel: place.bedLabel });
  return (
    <>
      {room}
      {room && bed && ' · '}
      {bed && <WholeText>{bed}</WholeText>}
      {!room && !bed && '—'}
    </>
  );
}

/**
 * The canteen's board of the food ordered with the beds' QR codes (CAN-05). New orders arrive live; each is accepted,
 * sent out and handed over at the bed, and handing it over charges it to the patient's in-patient bill. An order for
 * the patient shows the diet the ward has them on, so nothing is taken to a patient it would harm.
 */
function RoomOrdersPage() {
  const search = Route.useSearch();
  const navigate = useNavigate({ from: Route.fullPath });
  const notify = useNotify();
  const queryClient = useQueryClient();
  const facilityId = useSession((s) => s.user?.facilityId);
  const canSetUpCodes = usePermission('canteen.roomqr.manage');
  const restoreFocusTarget = useRestoreFocusTarget();
  const view: RoomOrderView = search.view ?? 'Open';
  const today = todayIso();
  const date = search.date ?? today;
  const orders = useQuery(roomOrderQueries.list(view, view === 'Open' ? undefined : search.date));
  const open = useQuery({ ...roomOrderQueries.list('Open'), enabled: view !== 'Open' });
  const openCount = (view === 'Open' ? orders.data : open.data)?.length;
  const [busy, setBusy] = useState<string | null>(null);
  const [cancelling, setCancelling] = useState<RoomOrderDto | null>(null);
  const [notAccepted, setNotAccepted] = useState(false);
  const [cancelError, setCancelError] = useState<unknown>(null);

  const refresh = () => void queryClient.invalidateQueries({ queryKey: roomOrderKeys.orders });
  useRealtimeEvent(facilityId ? `facility:${facilityId}` : null, ROOM_ORDER_CHANGED, refresh);

  const set = (patch: Partial<RoomOrdersSearch>) =>
    void navigate({ search: (prev) => ({ ...prev, ...patch }), replace: true });

  const step = async (order: RoomOrderDto) => {
    const next = nextStep(order.status);
    if (!next) {
      return;
    }
    setBusy(order.id);
    try {
      const done = await roomOrderApi[next.step](order.id, order.version);
      if (next.step === 'deliver') {
        notify.success(
          `Order ${order.orderNumber} delivered`,
          `${formatInr(done.chargedAmount ?? done.amount)} added to the bill of ${order.patientName}.`,
        );
      }
      refresh();
    } catch (error) {
      notify.error(error, `Could not move order ${order.orderNumber} on`);
      refresh();
    } finally {
      setBusy(null);
    }
  };

  const startCancel = (order: RoomOrderDto) => {
    setNotAccepted(order.status === 'OnTheWay');
    setCancelError(null);
    setCancelling(order);
  };

  const cancel = async (reason: string) => {
    if (!cancelling) {
      return;
    }
    setBusy(cancelling.id);
    setCancelError(null);
    try {
      await roomOrderApi.cancel(cancelling.id, { reason, notAccepted, version: cancelling.version });
      notify.success(`Order ${cancelling.orderNumber} cancelled`, 'Nothing was charged for it.');
      setCancelling(null);
      refresh();
    } catch (error) {
      setCancelError(error);
    } finally {
      setBusy(null);
    }
  };

  const orderCell = (o: RoomOrderDto, when: string | null, whenLabel: string) => (
    <span>
      <Text weight="semibold" block>
        {o.orderNumber}
      </Text>
      <Caption1 block>
        {whenLabel} {formatTime(when)}
        {view === 'Open' && ` · ${formatRelative(o.placedAt)}`}
      </Caption1>
    </span>
  );

  // Who the food is for is shown with the bed, and the diet with the food: in columns of their own a narrow window would
  // hide them, and with them whom to serve and what to check first. The badges are short because a badge does not wrap:
  // a long one keeps its column too wide to fit beside the status and the buttons.
  const placeCell = (o: RoomOrderDto) => (
    <span>
      <Text weight="semibold" block>
        <PlaceText place={o.deliverTo} />
      </Text>
      <Text block>{o.patientName}</Text>
      <Caption1 block>
        {[o.uhid, o.admissionNumber].filter(Boolean).join(' · ')}
        {o.uhid || o.admissionNumber ? ' · ' : ''}
        {ROOM_ORDER_FOR_LABEL[o.for]}
      </Caption1>
      {o.orderedFrom && (
        <Caption1 block>
          Ordered from <PlaceText place={o.orderedFrom} />: the patient has moved
        </Caption1>
      )}
      {o.deliverTo.isIsolation && (
        <>
          <Badge appearance="tint" color="danger">
            Isolation
          </Badge>
          <Caption1 block>Follow the ward’s precautions</Caption1>
        </>
      )}
    </span>
  );

  const dietNote = (o: RoomOrderDto): ReactNode => {
    if (!o.diet) {
      return <Caption1 block>{o.for === 'Attendant' ? 'Attendant’s food' : 'No diet order'}</Caption1>;
    }
    const detail = [
      DIET_CATEGORY_LABEL[o.diet.category],
      PREFERENCE_LABEL[o.diet.preference],
      ...o.diet.restrictions,
      o.diet.allergyNotes ? `Allergies: ${o.diet.allergyNotes}` : null,
    ]
      .filter(Boolean)
      .join(' · ');
    return (
      <>
        {o.diet.check && (
          <Badge appearance="tint" color="warning">
            Check diet
          </Badge>
        )}
        <Caption1 block>
          {o.diet.check ? 'Ask the ward before serving: ' : 'Diet: '}
          {o.diet.dietName}
        </Caption1>
        <Caption1 block>{detail}</Caption1>
      </>
    );
  };

  const itemsCell = (o: RoomOrderDto) => (
    <span>
      <Text block>{itemsOf(o)}</Text>
      {o.notes && <Caption1 block>Note: {o.notes}</Caption1>}
    </span>
  );

  const toServeCell = (o: RoomOrderDto) => (
    <span>
      {itemsCell(o)}
      {dietNote(o)}
      <Caption1 block>{formatInr(o.amount)}</Caption1>
    </span>
  );

  const columns =
    view === 'Open'
      ? [
          {
            key: 'order',
            header: 'Order',
            wrap: true,
            render: (o: RoomOrderDto) => orderCell(o, o.placedAt, 'Placed'),
          },
          {
            key: 'status',
            header: 'Status',
            width: 100,
            render: (o: RoomOrderDto) => (
              <StatusBadge status={o.status} tone={STATUS_TONE[o.status]} label={ROOM_ORDER_STATUS_LABEL[o.status]} />
            ),
          },
          { key: 'place', header: 'Deliver to', render: placeCell, wrap: true },
          { key: 'items', header: 'Items and diet', render: toServeCell, wrap: true },
        ]
      : view === 'Delivered'
        ? [
            {
              key: 'order',
              header: 'Order',
              wrap: true,
              render: (o: RoomOrderDto) => orderCell(o, o.deliveredAt, 'Delivered'),
            },
            { key: 'place', header: 'Delivered to', render: placeCell, wrap: true },
            { key: 'items', header: 'Items', render: itemsCell, wrap: true },
            {
              key: 'by',
              header: 'Handed over by',
              priority: 'low' as const,
              render: (o: RoomOrderDto) => o.deliveredByName ?? '—',
            },
            {
              key: 'charged',
              header: 'Charged to the bill',
              width: 150,
              align: 'end' as const,
              render: (o: RoomOrderDto) => formatInr(o.chargedAmount ?? o.amount),
            },
          ]
        : [
            {
              key: 'order',
              header: 'Order',
              wrap: true,
              render: (o: RoomOrderDto) => orderCell(o, o.cancelledAt, 'Cancelled'),
            },
            { key: 'place', header: 'For', render: placeCell, wrap: true },
            { key: 'items', header: 'Items', render: itemsCell, wrap: true },
            {
              key: 'why',
              header: 'Why',
              wrap: true,
              render: (o: RoomOrderDto) => (
                <span>
                  <Text block>{o.cancelledAs ? CANCELLATION_LABEL[o.cancelledAs] : 'Cancelled'}</Text>
                  {o.cancelReason && <Caption1 block>{o.cancelReason}</Caption1>}
                  {o.cancelledByName && <Caption1 block>By {o.cancelledByName}</Caption1>}
                </span>
              ),
            },
            {
              key: 'amount',
              header: 'Amount',
              width: 110,
              align: 'end' as const,
              render: (o: RoomOrderDto) => formatInr(o.amount),
            },
          ];

  const delivered =
    view === 'Delivered' ? (orders.data ?? []).reduce((sum, o) => sum + (o.chargedAmount ?? o.amount), 0) : 0;

  return (
    <Page>
      <PageHeader
        title="Room orders"
        icon={<FoodRegular />}
        subtitle="Food ordered with the QR codes at the beds. Handing an order over at the bed adds it to the patient's in-patient bill."
        actions={
          canSetUpCodes ? (
            <Button icon={<QrCodeRegular />} onClick={() => void navigate({ to: '/canteen/room-qr' })}>
              Bed QR codes
            </Button>
          ) : undefined
        }
      />
      <TabList
        selectedValue={view}
        onTabSelect={(_, d) => set({ view: d.value === 'Open' ? undefined : (d.value as RoomOrdersSearch['view']) })}
      >
        <Tab value="Open">{openCount ? `To deliver (${openCount})` : 'To deliver'}</Tab>
        <Tab value="Delivered">Delivered</Tab>
        <Tab value="Cancelled">Cancelled</Tab>
      </TabList>
      <Section flush>
        {view !== 'Open' && (
          <div style={{ padding: '0 16px 12px' }}>
            <FilterBar>
              <Field label="Date">
                <Input
                  type="date"
                  value={date}
                  max={today}
                  onChange={(_, d) => d.value && set({ date: d.value === today ? undefined : d.value })}
                />
              </Field>
              {view === 'Delivered' && orders.data && (
                <Text style={{ alignSelf: 'end', paddingBottom: 6 }}>
                  {orders.data.length} delivered on {formatDateOnly(date)} · {formatInr(delivered)} charged to bills
                </Text>
              )}
            </FilterBar>
          </div>
        )}
        <DataTable
          ariaLabel={
            view === 'Open'
              ? 'Room orders to deliver'
              : view === 'Delivered'
                ? 'Delivered room orders'
                : 'Cancelled room orders'
          }
          rows={orders.data}
          loading={orders.isLoading}
          error={orders.error}
          onRetry={() => void orders.refetch()}
          getRowId={(o) => o.id}
          columns={columns}
          rowActions={
            view === 'Open'
              ? (o) => {
                  const next = nextStep(o.status);
                  const rowBusy = busy === o.id;
                  return (
                    <span style={{ display: 'inline-flex', gap: 4 }}>
                      {next && (
                        <Button
                          size="small"
                          appearance={next.step === 'deliver' ? 'primary' : 'secondary'}
                          onClick={() => void step(o)}
                          disabledFocusable={rowBusy}
                        >
                          {next.label}
                        </Button>
                      )}
                      <Button
                        size="small"
                        icon={<DismissCircleRegular />}
                        onClick={() => startCancel(o)}
                        disabledFocusable={rowBusy}
                        aria-label={`Cancel order ${o.orderNumber}`}
                        {...restoreFocusTarget}
                      >
                        Cancel
                      </Button>
                    </span>
                  );
                }
              : undefined
          }
          emptyTitle={
            view === 'Open' ? 'No orders to deliver' : view === 'Delivered' ? 'Nothing delivered' : 'Nothing cancelled'
          }
          emptyDescription={
            view === 'Open' ? 'New orders from the beds appear here as they are placed.' : `On ${formatDateOnly(date)}.`
          }
        />
      </Section>
      <ReasonDialog
        open={cancelling !== null}
        title={`Cancel order ${cancelling?.orderNumber ?? ''}?`}
        description={
          cancelling
            ? `${itemsOf(cancelling)} for ${placeLabel(cancelling.deliverTo) || cancelling.patientName}. Nothing is charged for a cancelled order, and whoever ordered sees it cancelled.`
            : undefined
        }
        label="Why is it cancelled?"
        placeholder={
          notAccepted ? 'e.g. The patient was asleep and the attendant did not want it' : 'e.g. Out of idli for the day'
        }
        confirmLabel="Cancel order"
        destructive
        minLength={3}
        maxLength={CANCEL_REASON_MAX}
        busy={cancelling !== null && busy === cancelling.id}
        error={cancelError}
        onConfirm={(reason) => void cancel(reason)}
        onCancel={() => setCancelling(null)}
      >
        {cancelling && cancelling.status !== 'Placed' && (
          <Switch
            checked={notAccepted}
            onChange={(_, d) => setNotAccepted(d.checked)}
            label="It was taken to the bed and turned down there"
          />
        )}
      </ReasonDialog>
    </Page>
  );
}
