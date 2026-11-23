import {
  Badge,
  Button,
  Caption1,
  makeStyles,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  Tab,
  TabList,
  Text,
  tokens,
} from '@fluentui/react-components';
import {
  CheckmarkCircleRegular,
  DismissCircleRegular,
  FireRegular,
  PlayRegular,
  PrintRegular,
  TimerRegular,
} from '@fluentui/react-icons';
import { formatDateOnly, formatDateTime, isApiError, todayIso } from '@hc360/core';
import {
  ConfirmDialog,
  DataTable,
  ErrorState,
  KpiCard,
  LoadingState,
  Page,
  PageHeader,
  Section,
  StatusBadge,
  useNotify,
} from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute, useNavigate } from '@tanstack/react-router';
import { useState, type ReactNode } from 'react';
import { usePermission } from '@/lib/permissions';
import {
  cssdApi,
  cssdKeys,
  cssdQueries,
  EARLY_RELEASE_LABEL,
  ISSUE_STATUS_LABEL,
  LOAD_STATUS_LABEL,
  loadStatusTone,
  PACK_STATUS_LABEL,
  type LoadDto,
} from '@/modules/cssd/api';
import { IndicatorBadge } from '@/modules/cssd/IndicatorBadge';
import { BiologicalIndicatorDialog, CompleteLoadDialog } from '@/modules/cssd/LoadDialogs';
import { LoadFailureBanner } from '@/modules/cssd/LoadFailure';
import { LoadHoldBanner } from '@/modules/cssd/LoadHold';
import { printPackLabels } from '@/modules/cssd/print';
import { daysToExpiry, METHOD_LABEL } from '@/modules/cssd/rules';
import { ReasonDialog } from '@/modules/inpatient/ReasonDialog';

type TabId = 'packs' | 'recall';

export const Route = createFileRoute('/_app/cssd/loads/$loadId')({
  validateSearch: (s: Record<string, unknown>): { tab?: TabId } => ({ tab: s.tab === 'recall' ? 'recall' : undefined }),
  component: LoadPage,
});

const useStyles = makeStyles({
  rows: { display: 'grid', gridTemplateColumns: 'repeat(auto-fill, minmax(220px, 1fr))', gap: '12px 24px' },
  item: { display: 'flex', flexDirection: 'column', gap: '2px' },
  label: { color: tokens.colorNeutralForeground3 },
  actions: { display: 'flex', gap: '8px', flexWrap: 'wrap' },
  kpis: {
    display: 'grid',
    gap: '12px',
    gridTemplateColumns: 'repeat(auto-fill, minmax(170px, 1fr))',
    marginBottom: '12px',
  },
});

function Item({ label, children }: { label: string; children: ReactNode }) {
  const styles = useStyles();
  return (
    <div className={styles.item}>
      <Caption1 className={styles.label}>{label}</Caption1>
      <Text>{children || '—'}</Text>
    </div>
  );
}

type Action = 'complete' | 'bi' | 'release' | 'abort' | null;

/** One sterilizer load: its cycle record, indicators, packs with expiry and, after a failure, the recall report. */
function LoadPage() {
  const styles = useStyles();
  const { loadId } = Route.useParams();
  const { tab = 'packs' } = Route.useSearch();
  const navigate = useNavigate({ from: Route.fullPath });
  const notify = useNotify();
  const queryClient = useQueryClient();
  const canProcess = usePermission('cssd.process');
  const canRelease = usePermission('cssd.release');
  const load = useQuery(cssdQueries.load(loadId));
  const [action, setAction] = useState<Action>(null);

  const refresh = () => void queryClient.invalidateQueries({ queryKey: cssdKeys.all });
  const start = useMutation({
    mutationFn: () => cssdApi.startLoad(loadId),
    onSuccess: (l) => {
      notify.success(`Cycle ${l.cycleNumber} started`);
      refresh();
    },
    onError: (error) => notify.error(error, 'Could not start the cycle'),
  });
  const release = useMutation({
    mutationFn: () => cssdApi.releaseLoad(loadId),
    onSuccess: (l) => {
      notify.success(
        `Load ${l.cycleNumber} released`,
        `${l.packs.length} packs are on the shelf. Reprint labels to show the use-by date.`,
      );
      setAction(null);
      refresh();
    },
  });
  const abort = useMutation({
    mutationFn: (reason: string) => cssdApi.abortLoad(loadId, reason),
    onSuccess: () => {
      notify.warning('Cycle aborted', 'Send the packs back for reprocessing.');
      setAction(null);
      refresh();
    },
  });

  if (load.isLoading) {
    return <LoadingState label="Loading the load…" />;
  }
  if (load.error || !load.data) {
    return (
      <Page maxWidth={900}>
        <ErrorState
          error={load.error}
          onRetry={() => void load.refetch()}
          title="Could not load this sterilizer load"
        />
      </Page>
    );
  }

  const l = load.data;
  const canBi =
    canRelease && (l.status === 'Completed' || l.status === 'Released') && l.biologicalIndicator === 'Pending';
  const testCycle = l.packs.length === 0;
  // Held by the biological monitoring rules: the banner says why, and offers the early release where there is one.
  const releaseBlocked = l.status === 'Completed' && l.hold !== null;
  const outOfUse = l.sterilizer?.outOfUse ?? null;
  const startBlocked = outOfUse !== null && !testCycle;

  const print = () => printPackLabels(l).catch((error: unknown) => notify.error(error, 'Printing failed'));

  return (
    <Page>
      <PageHeader
        title={`Load ${l.cycleNumber}`}
        icon={<FireRegular />}
        subtitle={`${l.sterilizerName} · ${METHOD_LABEL[l.method]}${l.program ? ` · ${l.program}` : ''} · ${testCycle ? 'BI test cycle (no packs)' : `${l.packs.length} packs`}`}
        breadcrumbs={[
          { label: 'Sterilizer loads', onClick: () => void navigate({ to: '/cssd/loads' }) },
          { label: l.cycleNumber },
        ]}
        actions={
          <div className={styles.actions}>
            <Button icon={<PrintRegular />} onClick={() => void print()}>
              Print pack labels
            </Button>
            {canProcess && l.status === 'Loaded' && (
              <Button
                appearance="primary"
                icon={<PlayRegular />}
                disabled={start.isPending || startBlocked}
                onClick={() => start.mutate()}
              >
                Start cycle
              </Button>
            )}
            {canProcess && l.status === 'Running' && (
              <Button appearance="primary" icon={<CheckmarkCircleRegular />} onClick={() => setAction('complete')}>
                Record cycle result
              </Button>
            )}
            {canRelease && l.status === 'Completed' && !testCycle && (
              <Button
                appearance="primary"
                icon={<CheckmarkCircleRegular />}
                disabled={releaseBlocked}
                onClick={() => setAction('release')}
              >
                Release packs
              </Button>
            )}
            {canBi && (
              <Button icon={<TimerRegular />} onClick={() => setAction('bi')}>
                Biological indicator
              </Button>
            )}
            {canProcess && (l.status === 'Loaded' || l.status === 'Running' || l.status === 'Completed') && (
              <Button icon={<DismissCircleRegular />} onClick={() => setAction('abort')}>
                Abort
              </Button>
            )}
          </div>
        }
      />

      <LoadFailureBanner
        load={l}
        onOpenLoad={(id) =>
          void navigate({ to: '/cssd/loads/$loadId', params: { loadId: id }, search: { tab: 'recall' } })
        }
      />
      {outOfUse && (l.status === 'Loaded' || l.status === 'Running') && (
        <MessageBar intent="error" layout="multiline">
          <MessageBarBody>
            <MessageBarTitle>
              {outOfUse.failedLoadId ? 'Sterilizer out of use' : `No passed BI test cycle on ${l.sterilizerName}`}
            </MessageBarTitle>
            {outOfUse.message}
            {startBlocked ? ' This load cannot start until then.' : ''}
          </MessageBarBody>
        </MessageBar>
      )}
      <LoadHoldBanner load={l} canRelease={canRelease} />
      {l.earlyRelease && (
        <MessageBar intent="warning" layout="multiline">
          <MessageBarBody>
            <MessageBarTitle>Released early, {EARLY_RELEASE_LABEL[l.earlyRelease]}</MessageBarTitle>
            {l.releasedByName ? `${l.releasedByName}: ` : ''}
            {l.earlyReleaseReason} Record the patient each pack is used on.
          </MessageBarBody>
        </MessageBar>
      )}

      <Section title="Cycle record">
        <div className={styles.rows}>
          <Item label="Status">
            <StatusBadge status={l.status} label={LOAD_STATUS_LABEL[l.status]} tone={loadStatusTone(l.status)} />
          </Item>
          <Item label="Loaded">{`${formatDateTime(l.loadedAt)}${l.operatorName ? ` by ${l.operatorName}` : ''}`}</Item>
          <Item label="Started">{l.startedAt ? formatDateTime(l.startedAt) : null}</Item>
          <Item label="Completed">{l.completedAt ? formatDateTime(l.completedAt) : null}</Item>
          <Item label="Temperature">{l.temperatureC !== null ? `${l.temperatureC} °C` : null}</Item>
          <Item label="Exposure">{l.exposureMinutes !== null ? `${l.exposureMinutes} min` : null}</Item>
          <Item label="Pressure">{l.pressureKpa !== null ? `${l.pressureKpa} kPa` : null}</Item>
          <Item label="Indicators">
            <span style={{ display: 'inline-flex', gap: 4, flexWrap: 'wrap' }}>
              <IndicatorBadge result={l.chemicalIndicator} label="Chemical" />
              <IndicatorBadge result={l.biologicalIndicator} label="Biological" />
            </span>
          </Item>
          {l.biologicalReadAt && (
            <Item label="Biological read">{`${formatDateTime(l.biologicalReadAt)}${l.biologicalIndicatorLot ? ` · lot ${l.biologicalIndicatorLot}` : ''}`}</Item>
          )}
          <Item label="Released">
            {l.releasedAt
              ? `${formatDateTime(l.releasedAt)}${l.releasedByName ? ` by ${l.releasedByName}` : ''}`
              : null}
          </Item>
          <Item label="Implants">
            {l.containsImplants ? 'Yes (released once its biological indicator passes)' : 'No'}
          </Item>
          <Item label="Biological indicator in the load">
            {testCycle
              ? 'Yes (BI test cycle, no packs)'
              : l.carriesBiologicalIndicator === null
                ? 'Not recorded (loaded before HC360 recorded it)'
                : l.carriesBiologicalIndicator
                  ? 'Yes'
                  : 'No'}
          </Item>
          {l.class5Integrator && (
            <Item label="Class 5 integrator">{l.class5Integrator === 'Pass' ? 'Passed' : 'Failed'}</Item>
          )}
          {l.sterilizer?.lastBiTest && (
            <Item label="Sterilizer's last BI test">
              {`${l.sterilizer.lastBiTest.cycleNumber} · ${formatDateTime(l.sterilizer.lastBiTest.startedAt)} · ${
                l.sterilizer.lastBiTest.result === 'Pass'
                  ? 'passed'
                  : l.sterilizer.lastBiTest.result === 'Fail'
                    ? 'failed'
                    : 'pending'
              }`}
            </Item>
          )}
          {l.notes && <Item label="Notes">{l.notes}</Item>}
        </div>
      </Section>

      <Section flush>
        <div style={{ padding: '0 8px' }}>
          <TabList
            selectedValue={tab}
            onTabSelect={(_, d) =>
              void navigate({ search: { tab: d.value === 'recall' ? 'recall' : undefined }, replace: true })
            }
          >
            <Tab value="packs">Packs ({l.packs.length})</Tab>
            <Tab value="recall">Where the packs went</Tab>
          </TabList>
        </div>
        <div style={{ padding: 16 }}>{tab === 'packs' ? <Packs load={l} /> : <RecallTab loadId={l.id} />}</div>
      </Section>

      {action === 'complete' && <CompleteLoadDialog load={l} onClose={() => setAction(null)} />}
      {action === 'bi' && <BiologicalIndicatorDialog load={l} onClose={() => setAction(null)} />}
      <ConfirmDialog
        open={action === 'release'}
        title={`Release load ${l.cycleNumber}?`}
        confirmLabel="Release packs"
        busy={release.isPending}
        onConfirm={() => release.mutate()}
        onCancel={() => {
          setAction(null);
          release.reset();
        }}
      >
        The {l.packs.length} packs go on the shelf, dated today plus each set's shelf life. The chemical indicator
        passed and the parameters are within range.
        {release.error && (
          <MessageBar intent="error" style={{ marginTop: 12 }}>
            <MessageBarBody>
              {isApiError(release.error) ? release.error.userMessage : 'The load could not be released.'}
            </MessageBarBody>
          </MessageBar>
        )}
      </ConfirmDialog>
      <ReasonDialog
        open={action === 'abort'}
        title={`Abort cycle ${l.cycleNumber}?`}
        description="The load fails and its packs go back for reprocessing."
        placeholder="e.g. Power failure at 12 minutes, door seal fault"
        confirmLabel="Abort cycle"
        destructive
        busy={abort.isPending}
        error={abort.error}
        onConfirm={(reason) => abort.mutate(reason)}
        onCancel={() => {
          setAction(null);
          abort.reset();
        }}
      />
    </Page>
  );
}

function Packs({ load }: { load: LoadDto }) {
  const today = todayIso();
  return (
    <DataTable
      ariaLabel="Packs in this load"
      rows={load.packs}
      getRowId={(p) => p.id}
      size="small"
      columns={[
        { key: 'number', header: 'Pack', width: 200, render: (p) => <Text font="monospace">{p.packNumber}</Text> },
        { key: 'set', header: 'Set', render: (p) => p.setName ?? '—' },
        {
          key: 'wash',
          header: 'Washed in',
          width: 170,
          priority: 'low',
          render: (p) => (p.washCycleNumber ? <Text font="monospace">{p.washCycleNumber}</Text> : 'Not recorded'),
        },
        {
          key: 'expiry',
          header: 'Use by',
          width: 150,
          render: (p) => {
            if (!p.sterileUntil) {
              return '—';
            }
            const days = daysToExpiry(p.sterileUntil, today);
            return (
              <span>
                {formatDateOnly(p.sterileUntil)}
                {p.isExpired ? (
                  <Badge size="small" color="danger" appearance="tint" style={{ marginLeft: 6 }}>
                    Expired
                  </Badge>
                ) : days !== null && days <= 2 ? (
                  <Badge size="small" color="warning" appearance="tint" style={{ marginLeft: 6 }}>
                    {days === 0 ? 'Today' : `${days} d`}
                  </Badge>
                ) : null}
              </span>
            );
          },
        },
        {
          key: 'status',
          header: 'Status',
          width: 140,
          render: (p) => (
            <StatusBadge
              status={p.status}
              label={PACK_STATUS_LABEL[p.status]}
              tone={
                p.status === 'Available'
                  ? 'success'
                  : p.status === 'Recalled' || p.status === 'Reprocess'
                    ? 'danger'
                    : undefined
              }
            />
          ),
        },
      ]}
      emptyTitle="No packs in this load"
    />
  );
}

function RecallTab({ loadId }: { loadId: string }) {
  const styles = useStyles();
  const navigate = useNavigate();
  const report = useQuery(cssdQueries.recall(loadId));
  const r = report.data;
  if (report.error) {
    return <ErrorState error={report.error} onRetry={() => void report.refetch()} />;
  }
  return (
    <div>
      {r && (
        <div className={styles.kpis}>
          <KpiCard
            label={r.loads && r.loads.length > 1 ? 'Issues in this recall' : 'Issues of this load'}
            value={r.issues.length}
          />
          <KpiCard
            label="Flagged for recall"
            value={r.issuesFlagged}
            hint={r.recallRequired ? 'Recall in progress' : 'No recall needed'}
          />
          <KpiCard label="Acknowledged" value={`${r.issuesAcknowledged}/${r.issuesFlagged}`} />
          <KpiCard label="Patients exposed" value={r.patientsExposed} hint="For infection-control review" />
          <KpiCard label="Shelf packs withdrawn" value={r.packsOnShelfRecalled} />
        </div>
      )}
      {r?.loads && r.loads.length > 1 && (
        <div style={{ marginBottom: 12 }}>
          <Text weight="semibold" block>
            Look-back: {r.loads.length} loads on {r.sterilizerName ?? 'this sterilizer'} since its last passing
            biological indicator
          </Text>
          <DataTable
            ariaLabel="Loads in this recall"
            rows={r.loads}
            getRowId={(x) => x.loadId}
            size="small"
            onRowClick={(x) =>
              void navigate({ to: '/cssd/loads/$loadId', params: { loadId: x.loadId }, search: { tab: 'recall' } })
            }
            columns={[
              {
                key: 'cycle',
                header: 'Load',
                width: 190,
                render: (x) => <Text font="monospace">{x.cycleNumber}</Text>,
              },
              { key: 'started', header: 'Ran', render: (x) => (x.startedAt ? formatDateTime(x.startedAt) : '—') },
              {
                key: 'what',
                header: 'In the recall',
                render: (x) => (
                  <span>
                    {x.failedItsBi
                      ? 'Its biological indicator failed'
                      : x.releasedAt
                        ? 'Recalled'
                        : 'Failed before release'}
                    {x.earlyRelease && (
                      <Badge appearance="tint" color="warning" style={{ marginLeft: 6 }}>
                        Released early
                      </Badge>
                    )}
                  </span>
                ),
              },
              { key: 'packs', header: 'Packs withdrawn', width: 140, render: (x) => x.packsRecalled },
            ]}
          />
        </div>
      )}
      <DataTable
        ariaLabel="Where the packs of this load went"
        rows={r?.issues}
        loading={report.isLoading}
        getRowId={(i) => i.issueId}
        size="small"
        columns={[
          {
            key: 'pack',
            header: 'Pack',
            width: 190,
            render: (i) => (
              <span>
                <Text font="monospace">{i.packNumber ?? '—'}</Text>
                {i.releasedEarly && (
                  <Badge size="small" appearance="tint" color="warning" style={{ marginLeft: 6 }}>
                    Released early
                  </Badge>
                )}
              </span>
            ),
          },
          {
            key: 'dept',
            header: 'Department',
            render: (i) => `${i.departmentName ?? '—'} · ${formatDateTime(i.issuedAt)}`,
          },
          {
            key: 'patient',
            header: 'Used on',
            render: (i) =>
              i.patientId ? (
                <Button
                  size="small"
                  appearance="transparent"
                  onClick={() => void navigate({ to: '/patients/$patientId', params: { patientId: i.patientId! } })}
                >
                  {i.patientName ?? 'Patient'} ({i.patientUhid ?? ''})
                </Button>
              ) : (
                '—'
              ),
          },
          {
            key: 'status',
            header: 'Status',
            width: 130,
            render: (i) => <StatusBadge status={i.status} label={ISSUE_STATUS_LABEL[i.status]} />,
          },
          {
            key: 'recall',
            header: 'Recall',
            render: (i) =>
              i.recallFlaggedAt ? (
                i.recallAcknowledgedAt ? (
                  <span>
                    <Badge appearance="tint" color="success">
                      Acknowledged
                    </Badge>
                    {i.recallAction && <Caption1 block>{i.recallAction}</Caption1>}
                  </span>
                ) : (
                  <Badge appearance="tint" color="danger">
                    Open
                  </Badge>
                )
              ) : (
                '—'
              ),
          },
        ]}
        emptyTitle="No packs of this load were issued"
      />
    </div>
  );
}
