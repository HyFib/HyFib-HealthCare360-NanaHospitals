import {
  Accordion,
  AccordionHeader,
  AccordionItem,
  AccordionPanel,
  Button,
  Caption1,
  Field,
  makeStyles,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  Text,
  Textarea,
  tokens,
} from '@fluentui/react-components';
import { ArrowSyncRegular, CheckmarkCircleRegular, OpenRegular } from '@fluentui/react-icons';
import { formatDateTime, formatInr } from '@hc360/core';
import { DataTable, Page, PageHeader, Section, StatusBadge, useNotify, WholeText } from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute, useNavigate } from '@tanstack/react-router';
import { useState } from 'react';
import { usePermission } from '@/lib/permissions';
import {
  foundText,
  openRecordLink,
  openText,
  signOffSimulatorRecords,
  simulatorRecordsQueries,
  sweepSimulatorRecords,
  sweepStatus,
  whenText,
} from '@/modules/admin/simulatorRecordsApi';

export const Route = createFileRoute('/_app/admin/simulator-records')({
  component: SimulatorRecordsPage,
});

const useStyles = makeStyles({
  muted: { color: tokens.colorNeutralForeground3 },
  signOff: { display: 'flex', flexDirection: 'column', alignItems: 'flex-start', gap: '8px', maxWidth: '640px' },
  note: { width: '100%' },
});

/**
 * Records the integrations' simulators made that look real (audit P6): payments and refunds that moved no money, card
 * sales nobody paid, Aadhaar links nobody's finger proved, images and results from nowhere. The server sweeps a live
 * server's database for them every day. Each critical record stays open until its current state shows it corrected,
 * listed under "To correct" with a link to the record; once none is open, an IT officer signs the sweep off, and until
 * then System health warns.
 */
function SimulatorRecordsPage() {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const canManage = usePermission('admin.system.manage');
  const view = useQuery(simulatorRecordsQueries.view());
  const [note, setNote] = useState('');
  const refresh = () => void queryClient.invalidateQueries({ queryKey: simulatorRecordsQueries.view().queryKey });

  const sweep = useMutation({
    mutationFn: sweepSimulatorRecords,
    onSuccess: (result) => {
      notify.info(
        'Swept',
        result.total === 0 ? 'No records made by simulators.' : `${result.total} record(s) made by simulators.`,
      );
      refresh();
    },
    onError: (error) => notify.error(error, 'The database was not swept'),
  });

  const signOff = useMutation({
    mutationFn: ({ sweptAt, text }: { sweptAt: string; text: string }) => signOffSimulatorRecords(sweptAt, text),
    onSuccess: () => {
      setNote('');
      notify.success('Signed off', 'System health stops warning about these records.');
      refresh();
    },
    onError: (error) => notify.error(error, 'Not signed off'),
  });

  const data = view.data;
  const status = data ? sweepStatus(data) : null;
  const found = data?.latest?.findings.filter((f) => f.count > 0) ?? [];
  const clear = data?.latest?.findings.filter((f) => f.count === 0) ?? [];
  const toCorrect = data?.latest?.findings.filter((f) => (f.open ?? 0) > 0) ?? [];
  const criticalOpen = data?.latest?.criticalOpen ?? 0;

  return (
    <Page>
      <PageHeader
        title="Simulator records"
        subtitle="Records the integrations' simulators made while this database was used for training. They look real."
        actions={
          canManage && (
            <Button
              appearance="primary"
              icon={<ArrowSyncRegular />}
              disabled={sweep.isPending}
              onClick={() => sweep.mutate()}
            >
              {sweep.isPending ? 'Sweeping…' : 'Sweep now'}
            </Button>
          )
        }
      />
      {status && (
        <MessageBar intent={status.intent} layout="multiline">
          <MessageBarBody>
            <MessageBarTitle>{status.title}</MessageBarTitle>
            {status.text}
          </MessageBarBody>
        </MessageBar>
      )}
      <Section flush>
        <DataTable
          ariaLabel="Records made by simulators"
          rows={data ? found : undefined}
          loading={view.isLoading}
          error={view.error}
          onRetry={() => void view.refetch()}
          getRowId={(f) => f.code}
          // Every column had a width, 1,326 px in all, so at a 1280 px window "Made" was half out of view and "Newest" past
          // the edge (PC check of 21 Dec 2026, 1280 px window). The kind of record now takes what the others leave and
          // wraps, the dates wrap, and the newest records are listed one under another.
          columns={[
            {
              key: 'what',
              header: 'Records',
              wrap: true,
              render: (f) => (
                <span>
                  <Text weight="semibold">{f.title}</Text>
                  <Caption1 block className={styles.muted}>
                    {f.guidance}
                  </Caption1>
                </span>
              ),
            },
            {
              key: 'severity',
              header: 'Severity',
              width: 90,
              render: (f) => (
                <StatusBadge
                  status={f.severity}
                  tone={f.severity === 'critical' ? 'danger' : f.severity === 'warning' ? 'warning' : 'informative'}
                />
              ),
            },
            { key: 'found', header: 'Found', width: 110, render: (f) => foundText(f) },
            { key: 'open', header: 'Still open', width: 100, render: (f) => openText(f) },
            { key: 'when', header: 'Made', width: 170, wrap: true, priority: 'low', render: (f) => whenText(f) },
            {
              key: 'examples',
              header: 'Newest',
              width: 130,
              priority: 'low',
              render: (f) =>
                f.examples.length > 0 ? (
                  <span>
                    {f.examples.map((example) => (
                      <Text key={example} font="monospace" block>
                        <WholeText>{example}</WholeText>
                      </Text>
                    ))}
                  </span>
                ) : (
                  '—'
                ),
            },
          ]}
          emptyTitle={data?.latest ? 'Nothing made by a simulator' : 'Not swept yet'}
          emptyDescription={
            data?.latest ? 'No kind of record a simulator makes is in this database.' : 'Sweep now to see what is here.'
          }
          size="small"
        />
        {clear.length > 0 && (
          <Caption1 block className={styles.muted}>
            None found: {clear.map((f) => f.title.toLowerCase()).join('; ')}.
          </Caption1>
        )}
      </Section>
      {toCorrect.length > 0 && (
        <Section title="To correct">
          <Caption1 block className={styles.muted}>
            As the latest sweep found them. Each list is read again when it is opened, so a record corrected since is
            gone from it.
          </Caption1>
          <Accordion multiple collapsible>
            {toCorrect.map((f) => (
              <AccordionItem key={f.code} value={f.code}>
                <AccordionHeader>
                  {f.title}: {openText(f)} still open
                </AccordionHeader>
                <AccordionPanel>
                  <OpenRecords code={f.code} title={f.title} />
                </AccordionPanel>
              </AccordionItem>
            ))}
          </Accordion>
        </Section>
      )}
      {data?.latest && data.outstanding && canManage && (
        <Section title="Sign off">
          <div className={styles.signOff}>
            {criticalOpen > 0 ? (
              <MessageBar intent="warning" layout="multiline">
                <MessageBarBody>
                  {criticalOpen.toLocaleString('en-IN')} critical {criticalOpen === 1 ? 'record is' : 'records are'} not
                  corrected yet. Correct each under &quot;To correct&quot;, sweep again, and sign off that sweep: no
                  sign-off is taken before.
                </MessageBarBody>
              </MessageBar>
            ) : (
              <Text>
                Sign off once each kind above has been dealt with as it says. The sign-off covers the records this sweep
                found; one a simulator makes later brings the warning back.
              </Text>
            )}
            <Field label="What was done" hint="10 to 1000 characters. It is kept in the audit trail." required>
              <Textarea
                className={styles.note}
                value={note}
                maxLength={1000}
                onChange={(_, d) => setNote(d.value)}
                resize="vertical"
              />
            </Field>
            <Button
              icon={<CheckmarkCircleRegular />}
              disabled={criticalOpen > 0 || note.trim().length < 10 || signOff.isPending}
              onClick={() => signOff.mutate({ sweptAt: data.latest!.sweptAt, text: note.trim() })}
            >
              Sign off this sweep
            </Button>
          </div>
        </Section>
      )}
    </Page>
  );
}

/** The records of a kind still open now, each with a link to the record it is corrected on. */
function OpenRecords({ code, title }: { code: string; title: string }) {
  const navigate = useNavigate();
  const records = useQuery(simulatorRecordsQueries.open(code));
  return (
    <DataTable
      ariaLabel={`${title}: still open`}
      rows={records.data?.map((record, index) => ({ ...record, key: `${index}` }))}
      loading={records.isLoading}
      error={records.error}
      onRetry={() => void records.refetch()}
      getRowId={(r) => r.key}
      columns={[
        { key: 'reference', header: 'Record', width: 220, render: (r) => <Text font="monospace">{r.reference}</Text> },
        { key: 'at', header: 'Made', width: 200, render: (r) => (r.at ? formatDateTime(r.at) : '—') },
        {
          key: 'amount',
          header: 'Amount',
          width: 140,
          align: 'end',
          render: (r) => (r.amount != null ? formatInr(r.amount) : '—'),
        },
      ]}
      rowActions={(r) => {
        const link = openRecordLink(r);
        return (
          <Button
            size="small"
            appearance="subtle"
            icon={<OpenRegular />}
            aria-label={`${link.label}: ${r.reference}`}
            onClick={() => void navigate({ to: link.to, search: link.search })}
          />
        );
      }}
      emptyTitle="Nothing left to correct"
      emptyDescription="Every record of this kind now shows it was corrected. Sweep again to sign off."
      size="small"
    />
  );
}
