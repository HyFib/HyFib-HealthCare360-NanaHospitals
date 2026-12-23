import { Button, Caption1, Field, Input, tokens } from '@fluentui/react-components';
import { PrintRegular } from '@fluentui/react-icons';
import { formatDateTime, todayIso } from '@hc360/core';
import { DataTable, FilterBar, Page, PageHeader, Section, StatusBadge, WholeText } from '@hc360/ui';
import { useQuery } from '@tanstack/react-query';
import { createFileRoute, useNavigate } from '@tanstack/react-router';
import { useServerDocuments } from '@/lib/documents';
import { CAUSE_LABELS, erApi, erQueries, MLC_READERS, type MlcRegisterRow } from '@/modules/emergency/api';
import { RequirePermission } from '@/modules/hr/shared/NoAccess';

const DAY = /^\d{4}-\d{2}-\d{2}$/;

export const Route = createFileRoute('/_app/emergency/mlc')({
  validateSearch: (s: Record<string, unknown>): { from?: string; to?: string } => ({
    from: typeof s.from === 'string' && DAY.test(s.from) ? s.from : undefined,
    to: typeof s.to === 'string' && DAY.test(s.to) ? s.to : undefined,
  }),
  component: () => (
    <RequirePermission permission={MLC_READERS} what="the MLC register">
      <MlcRegisterPage />
    </RequirePermission>
  ),
});

function MlcRegisterPage() {
  const search = Route.useSearch();
  const navigate = useNavigate({ from: Route.fullPath });
  const register = useQuery(erQueries.register(search.from, search.to));
  const { print } = useServerDocuments();

  return (
    <Page>
      <PageHeader
        title="MLC register"
        subtitle="Medico-legal cases, their intimation to the police, and a sexual-assault examination's report to the investigating officer"
      />
      <Section flush>
        <div style={{ padding: '8px 16px 12px' }}>
          <FilterBar>
            <Field label="From">
              <Input
                type="date"
                value={search.from ?? ''}
                max={todayIso()}
                onChange={(_, d) =>
                  void navigate({ search: { ...search, from: DAY.test(d.value) ? d.value : undefined } })
                }
              />
            </Field>
            <Field label="To">
              <Input
                type="date"
                value={search.to ?? ''}
                max={todayIso()}
                onChange={(_, d) =>
                  void navigate({ search: { ...search, to: DAY.test(d.value) ? d.value : undefined } })
                }
              />
            </Field>
          </FilterBar>
        </div>
        <DataTable<MlcRegisterRow>
          ariaLabel="Medico-legal case register"
          rows={register.data}
          loading={register.isLoading}
          error={register.error}
          onRetry={() => void register.refetch()}
          getRowId={(r) => r.id}
          size="small"
          emptyTitle="No medico-legal cases in these days"
          columns={[
            // Nine columns needed some 1,460 px, and at a 1280 px window the print button covered "Police informed",
            // with the report and the doctor out of view past it (PC check of round 5, 20 Dec 2026). Each fact now sits
            // under the column it belongs with, as on Births and Deaths: the time identified under the MLC number, the
            // police's answer under the station, the report under the doctor.
            {
              key: 'number',
              header: 'MLC no.',
              width: 130,
              render: (r) => (
                <span>
                  <WholeText>{r.number}</WholeText>
                  <Caption1 block style={{ color: tokens.colorNeutralForeground3 }}>
                    {formatDateTime(r.identifiedAt)}
                  </Caption1>
                </span>
              ),
            },
            // The patient takes what the others leave; each of the others has a width of its own, so that none of them
            // is shared down to nothing when the register is narrower than its columns (they overlapped at 1024 px).
            {
              key: 'patient',
              header: 'Patient',
              minWidth: 140,
              wrap: true,
              render: (r) => (
                <span>
                  {r.patientName} · <WholeText>{r.uhid}</WholeText>
                </span>
              ),
            },
            {
              key: 'cause',
              header: 'Alleged cause',
              // Read whole (PC re-check, 19 Dec 2026).
              wrap: true,
              width: 130,
              render: (r) =>
                r.isPocso
                  ? `${CAUSE_LABELS[r.cause]} · a child (POCSO)${r.pocsoSafeguardsMissing ? ' · examined without the s.27 safeguards' : ''}`
                  : CAUSE_LABELS[r.cause],
            },
            {
              key: 'police',
              header: 'Police informed',
              wrap: true,
              width: 160,
              render: (r) => (
                <span>
                  {r.policeStation}
                  <Caption1 block>
                    {r.intimatedAt ? (
                      `${formatDateTime(r.intimatedAt)}${r.receivedBy ? ` · ${r.receivedBy}` : ''}`
                    ) : (
                      <StatusBadge
                        status="Pending"
                        tone={r.intimationOverdue ? 'danger' : 'warning'}
                        label={r.intimationOverdue ? 'Overdue' : 'Not yet'}
                      />
                    )}
                  </Caption1>
                </span>
              ),
            },
            {
              key: 'report',
              header: 'Doctor, report',
              wrap: true,
              width: 160,
              render: (r) => (
                <span>
                  {r.doctorName}
                  {r.reportForwardedAt ? (
                    <Caption1 block>Report sent {formatDateTime(r.reportForwardedAt)}</Caption1>
                  ) : (
                    r.reportDueAt && (
                      // The time is beside the badge, not in it: a badge does not wrap, and "Due" with its time took
                      // 190 px.
                      <Caption1 block>
                        <StatusBadge
                          status="Pending"
                          tone={r.reportOverdue ? 'danger' : 'warning'}
                          label={r.reportOverdue ? 'Overdue' : 'Due'}
                        />{' '}
                        {formatDateTime(r.reportDueAt)}
                      </Caption1>
                    )
                  )}
                </span>
              ),
            },
            {
              key: 'print',
              // Kept in view beside Status: it was past the table's edge at 1366 and 1280 (19 Dec 2026).
              pin: 'end',
              header: '',
              width: 60,
              render: (r) => (
                <Button
                  appearance="subtle"
                  icon={<PrintRegular />}
                  aria-label={`Print MLC ${r.number}`}
                  onClick={() => print.mutate(erApi.mlcDocument(r.caseId))}
                />
              ),
            },
          ]}
        />
      </Section>
    </Page>
  );
}
