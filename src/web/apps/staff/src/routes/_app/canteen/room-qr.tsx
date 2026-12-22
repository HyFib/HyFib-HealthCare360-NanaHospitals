import {
  Badge,
  Button,
  Caption1,
  Field,
  MessageBar,
  MessageBarBody,
  Select,
  Switch,
  Text,
  useRestoreFocusTarget,
} from '@fluentui/react-components';
import {
  AddRegular,
  ArrowSyncRegular,
  ArrowUndoRegular,
  DismissCircleRegular,
  PrintRegular,
  QrCodeRegular,
} from '@fluentui/react-icons';
import { formatDate, useSession } from '@hc360/core';
import {
  ConfirmDialog,
  DataTable,
  FilterBar,
  Page,
  PageHeader,
  Section,
  StatusBadge,
  useNotify,
  WholeText,
} from '@hc360/ui';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute, useNavigate } from '@tanstack/react-router';
import { useState } from 'react';
import { cardsOf, printRoomQrCards, type RoomQrCard } from '@/modules/canteen/roomQrCards';
import {
  placeLabel,
  roomOrderApi,
  roomOrderKeys,
  roomOrderQueries,
  type RoomQrBedDto,
} from '@/modules/canteen/roomOrders';
import { inpatientQueries } from '@/modules/inpatient/api';

interface RoomQrSearch {
  wardId?: string;
  /** Also list the ICU, HDU and neonatal beds, left out unless asked for. */
  criticalCare?: boolean;
}

export const Route = createFileRoute('/_app/canteen/room-qr')({
  validateSearch: (s: Record<string, unknown>): RoomQrSearch => ({
    wardId: typeof s.wardId === 'string' && s.wardId ? s.wardId : undefined,
    criticalCare: s.criticalCare === true ? true : undefined,
  }),
  component: RoomQrPage,
});

type Pending = { kind: 'rotate' | 'retire'; bed: RoomQrBedDto };

const plural = (count: number, one: string, many: string) => `${count} ${count === 1 ? one : many}`;

/**
 * The beds' food-ordering QR codes (CAN-05). Each bed has its own code, so whatever is ordered with it is charged to the
 * stay of whoever is admitted in that bed. The administrator makes a ward's codes at once and prints the cards four to an
 * A4 page; a bed whose card went missing gets a new code (the old card stops working), and a bed where food is not to be
 * ordered has its code retired.
 */
function RoomQrPage() {
  const search = Route.useSearch();
  const navigate = useNavigate({ from: Route.fullPath });
  const notify = useNotify();
  const queryClient = useQueryClient();
  const facilityName = useSession((s) => s.user?.facilityName) ?? 'Our hospital';
  const wards = useQuery(inpatientQueries.wards());
  const codes = useQuery(roomOrderQueries.codes(search.wardId));
  const [busy, setBusy] = useState<string | null>(null);
  const [pending, setPending] = useState<Pending | null>(null);
  // The row buttons that open the confirmation get focus back when it closes.
  const restoreFocusTarget = useRestoreFocusTarget();

  const all = codes.data?.beds ?? [];
  const beds = search.criticalCare ? all : all.filter((b) => !b.isCriticalCare);
  const hiddenCriticalCare = all.length - beds.length;
  const withoutCode = beds.filter((b) => !b.code);
  const cards = cardsOf(beds);
  const portalReady = codes.data?.portalReady ?? true;

  const set = (patch: Partial<RoomQrSearch>) =>
    void navigate({ search: (prev) => ({ ...prev, ...patch }), replace: true });
  const refresh = () => queryClient.invalidateQueries({ queryKey: roomOrderKeys.codes });

  const generate = async () => {
    setBusy('generate');
    try {
      await roomOrderApi.generateCodes(withoutCode.map((b) => b.bedId));
      notify.success(
        `Codes made for ${plural(withoutCode.length, 'bed', 'beds')}`,
        'Print the cards and put one up at each bed.',
      );
      await refresh();
    } catch (error) {
      notify.error(error, 'Could not make the codes');
    } finally {
      setBusy(null);
    }
  };

  const print = async (toPrint: RoomQrCard[], key: string) => {
    setBusy(key);
    try {
      await printRoomQrCards(facilityName, toPrint);
    } catch (error) {
      notify.error(error, 'Could not print the cards');
    } finally {
      setBusy(null);
    }
  };

  const change = async () => {
    const code = pending?.bed.code;
    if (!pending || !code) {
      return;
    }
    const { kind, bed } = pending;
    setBusy(`row:${bed.bedId}`);
    try {
      if (kind === 'rotate') {
        await roomOrderApi.rotateCode(code.id, code.version);
        notify.success(
          `New code for bed ${bed.bedLabel}`,
          'The card at the bed no longer works: print the new card and put it up.',
        );
      } else {
        await roomOrderApi.deactivateCode(code.id, code.version);
        notify.success(
          `Code of bed ${bed.bedLabel} retired`,
          'Its card opens nothing until the code is put back in use.',
        );
      }
      setPending(null);
      await refresh();
    } catch (error) {
      notify.error(error, kind === 'rotate' ? 'Could not renew the code' : 'Could not retire the code');
    } finally {
      setBusy(null);
    }
  };

  const reactivate = async (bed: RoomQrBedDto) => {
    if (!bed.code) {
      return;
    }
    setBusy(`row:${bed.bedId}`);
    try {
      await roomOrderApi.activateCode(bed.code.id, bed.code.version);
      notify.success(`Code of bed ${bed.bedLabel} back in use`, 'The card already printed for the bed works again.');
      await refresh();
    } catch (error) {
      notify.error(error, 'Could not put the code back in use');
    } finally {
      setBusy(null);
    }
  };

  return (
    <Page>
      <PageHeader
        title="Food ordering QR codes"
        icon={<QrCodeRegular />}
        subtitle="One code for each bed. Whoever is at the bed orders from the canteen menu, and what is delivered goes on the patient's in-patient bill."
        actions={
          <>
            <Button
              icon={<AddRegular />}
              onClick={() => void generate()}
              disabledFocusable={withoutCode.length === 0 || busy === 'generate'}
            >
              {withoutCode.length > 0
                ? `Make codes for ${plural(withoutCode.length, 'bed', 'beds')}`
                : 'Every bed has a code'}
            </Button>
            <Button
              appearance="primary"
              icon={<PrintRegular />}
              onClick={() => void print(cards, 'print')}
              disabledFocusable={cards.length === 0 || busy === 'print'}
            >
              {cards.length > 0 ? `Print ${plural(cards.length, 'card', 'cards')}` : 'Print cards'}
            </Button>
          </>
        }
      />
      {!portalReady && (
        <MessageBar intent="warning">
          <MessageBarBody>
            The codes need the hospital's public portal address before they can be printed. Set{' '}
            <strong>portal.baseUrl</strong> (an https address) in Administration, Settings.
          </MessageBarBody>
        </MessageBar>
      )}
      <Section flush>
        <div style={{ padding: '0 16px 12px' }}>
          <FilterBar>
            <Field label="Ward">
              <Select value={search.wardId ?? ''} onChange={(_, d) => set({ wardId: d.value || undefined })}>
                <option value="">All wards</option>
                {(wards.data ?? []).map((w) => (
                  <option key={w.id} value={w.id}>
                    {w.name}
                  </option>
                ))}
              </Select>
            </Field>
            <Field
              label="Critical care beds"
              hint={hiddenCriticalCare > 0 ? `${hiddenCriticalCare} not shown` : undefined}
            >
              <Switch
                checked={search.criticalCare === true}
                onChange={(_, d) => set({ criticalCare: d.checked ? true : undefined })}
                label="Show ICU, HDU and neonatal beds"
              />
            </Field>
          </FilterBar>
        </div>
        <DataTable
          ariaLabel="Beds and their food ordering QR codes"
          rows={codes.data ? beds : undefined}
          loading={codes.isLoading}
          error={codes.error}
          onRetry={() => void codes.refetch()}
          getRowId={(b) => b.bedId}
          columns={[
            {
              // One column, so that a narrow window has room for the bed's whole name beside the buttons that change its
              // code: cut short, GW-12-1 and GW-12-2 are the same bed.
              key: 'bed',
              header: 'Bed',
              wrap: true,
              render: (b) => (
                <span>
                  <Text weight="semibold" block>
                    <WholeText>{b.bedLabel}</WholeText>
                  </Text>
                  <Caption1 block>
                    {placeLabel({ wardName: b.wardName, roomNumber: b.roomNumber, bedLabel: null })}
                  </Caption1>
                  {(b.isCriticalCare || b.isIsolation) && (
                    <span style={{ display: 'inline-flex', gap: 6, flexWrap: 'wrap' }}>
                      {b.isCriticalCare && (
                        <Badge appearance="outline" color="warning" size="small">
                          Critical care
                        </Badge>
                      )}
                      {b.isIsolation && (
                        <Badge appearance="outline" color="danger" size="small">
                          Isolation
                        </Badge>
                      )}
                    </span>
                  )}
                </span>
              ),
            },
            {
              key: 'status',
              header: 'Code',
              width: 130,
              render: (b) =>
                !b.code ? (
                  <StatusBadge status="None" tone="subtle" label="No code" />
                ) : b.code.isActive ? (
                  <span>
                    <StatusBadge status="Active" tone="success" label="In use" />
                    <Caption1 block>Since {formatDate(b.code.issuedAt)}</Caption1>
                  </span>
                ) : (
                  <StatusBadge status="Retired" tone="danger" label="Retired" />
                ),
            },
          ]}
          rowActions={(b) => {
            const code = b.code;
            if (!code) {
              return null;
            }
            const rowBusy = busy === `row:${b.bedId}` || busy === `print:${b.bedId}`;
            return (
              <span style={{ display: 'inline-flex', gap: 4 }}>
                {code.isActive && code.url && (
                  <Button
                    size="small"
                    icon={<PrintRegular />}
                    onClick={() => void print(cardsOf([b]), `print:${b.bedId}`)}
                    disabledFocusable={rowBusy}
                  >
                    Print card
                  </Button>
                )}
                <Button
                  size="small"
                  icon={<ArrowSyncRegular />}
                  onClick={() => setPending({ kind: 'rotate', bed: b })}
                  disabledFocusable={rowBusy}
                  {...restoreFocusTarget}
                >
                  New code
                </Button>
                {code.isActive ? (
                  <Button
                    size="small"
                    icon={<DismissCircleRegular />}
                    onClick={() => setPending({ kind: 'retire', bed: b })}
                    disabledFocusable={rowBusy}
                    {...restoreFocusTarget}
                  >
                    Retire
                  </Button>
                ) : (
                  <Button
                    size="small"
                    icon={<ArrowUndoRegular />}
                    onClick={() => void reactivate(b)}
                    disabledFocusable={rowBusy}
                    {...restoreFocusTarget}
                  >
                    Put back in use
                  </Button>
                )}
              </span>
            );
          }}
          emptyTitle="No beds"
          emptyDescription={
            hiddenCriticalCare > 0 ? 'Only critical care beds here: switch them on above to list them.' : undefined
          }
          size="small"
        />
      </Section>
      <ConfirmDialog
        open={pending !== null}
        title={
          pending?.kind === 'rotate'
            ? `Give bed ${pending.bed.bedLabel} a new code?`
            : `Retire the code of bed ${pending?.bed.bedLabel ?? ''}?`
        }
        confirmLabel={pending?.kind === 'rotate' ? 'Make a new code' : 'Retire code'}
        destructive
        busy={pending !== null && busy === `row:${pending.bed.bedId}`}
        onConfirm={() => void change()}
        onCancel={() => setPending(null)}
      >
        {pending?.kind === 'rotate'
          ? 'The card now at the bed stops working at once. Use this when a card has gone missing or been copied, then print the new card and put it up in its place. Orders already placed go on.'
          : 'Food can no longer be ordered with the card at this bed until its code is put back in use. Orders already placed go on.'}
      </ConfirmDialog>
    </Page>
  );
}
