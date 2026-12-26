import {
  Button,
  Caption1,
  Checkbox,
  Dialog,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Field,
  makeStyles,
  SearchBox,
  Select,
  Text,
  tokens,
} from '@fluentui/react-components';
import { AddRegular, EditRegular, TargetArrowRegular } from '@fluentui/react-icons';
import { formatDateOnly, formatPhone, useDebouncedValue } from '@hc360/core';
import { DataTable, ErrorState, FilterBar, LoadingState, Page, PageHeader, Section, useNotify } from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute, useNavigate } from '@tanstack/react-router';
import { useState } from 'react';
import { Can } from '@/lib/permissions';
import {
  campChoice,
  campVisitorApi,
  campVisitorQueries,
  campVitalChips,
  formatCampAge,
  leadsAddedText,
  toValues,
  type CampVisitorDetail,
  type CampVisitorListItem,
} from '@/modules/camp-records/campVisitors';
import { CorrectVisitorDialog } from '@/modules/camp-records/CorrectVisitorDialog';
import { CAMP_RECORDS_PERMISSIONS as P } from '@/modules/camp-records/permissions';
import { crmKeys } from '@/modules/crm/api';
import { CRM_PERMISSIONS } from '@/modules/crm/labels';
import { VitalChipList } from '@/modules/emr/ChartSummary';
import { openPath } from '@/modules/patients/aadhaar';
import { OpenAadhaarButton } from '@/modules/patients/PatientAadhaar';

interface CampRecordsSearch {
  camp?: string;
  novitals?: boolean;
  past?: boolean;
  page?: number;
}

export const Route = createFileRoute('/_app/camp-records/')({
  validateSearch: (s: Record<string, unknown>): CampRecordsSearch => ({
    camp: typeof s.camp === 'string' && s.camp ? s.camp : undefined,
    novitals: s.novitals === true ? true : undefined,
    past: s.past === true ? true : undefined,
    page: typeof s.page === 'number' && s.page > 1 ? s.page : undefined,
  }),
  component: CampRecordsPage,
});

const useStyles = makeStyles({
  muted: { color: tokens.colorNeutralForeground3 },
  filters: { padding: '12px 16px' },
  stacked: { display: 'flex', flexDirection: 'column', minWidth: 0, overflowWrap: 'anywhere' },
});

/** Everyone recorded at every camp, for the administration: found by a phone number or name, and corrected. */
function CampRecordsPage() {
  const styles = useStyles();
  const search = Route.useSearch();
  const navigate = useNavigate({ from: Route.fullPath });
  // Not in the address, unlike other lists: a phone or Aadhaar number would stay in this computer's browsing history.
  const [term, setTerm] = useState('');
  const wanted = useDebouncedValue(term.trim());
  const [editing, setEditing] = useState<string | null>(null);
  const camps = useQuery(campVisitorQueries.camps());
  const visitors = useQuery(
    campVisitorQueries.list({
      search: wanted || undefined,
      camp: search.camp,
      withoutVitals: search.novitals,
      pastPeriod: search.past,
      page: search.page,
    }),
  );
  const filtered = Boolean(wanted || search.camp || search.novitals || search.past);

  return (
    <Page>
      <PageHeader
        title="Camp records"
        subtitle="Everyone recorded at a medical camp. Find a person by their mobile number."
        actions={
          <>
            {search.camp && (
              <Can permission={CRM_PERMISSIONS.leadsManage}>
                <AddToCrm campId={search.camp} />
              </Can>
            )}
            <Can permission={P.enter}>
              <Button icon={<AddRegular />} onClick={() => void navigate({ to: '/camp-records/enter' })}>
                Record visitors
              </Button>
            </Can>
          </>
        }
      />
      <Section flush>
        <div className={styles.filters}>
          <FilterBar>
            <Field label="Mobile number, name or Aadhaar number" style={{ flex: '1 1 260px' }}>
              <SearchBox
                value={term}
                autoFocus
                autoComplete="off"
                onChange={(_, d) => {
                  setTerm(d.value);
                  if (search.page) {
                    void navigate({ search: (prev) => ({ ...prev, page: undefined }), replace: true });
                  }
                }}
              />
            </Field>
            <Field label="Camp" style={{ flex: '1 1 260px', minWidth: 0 }}>
              <Select
                value={search.camp ?? ''}
                onChange={(_, d) =>
                  void navigate({ search: (prev) => ({ ...prev, camp: d.value || undefined, page: undefined }) })
                }
              >
                <option value="">All camps</option>
                {(camps.data ?? []).map((c) => (
                  <option key={c.id} value={c.id}>
                    {campChoice(c)}
                  </option>
                ))}
              </Select>
            </Field>
            <Checkbox
              label="Without vital signs"
              checked={search.novitals ?? false}
              onChange={(_, d) =>
                void navigate({
                  search: (prev) => ({ ...prev, novitals: d.checked === true || undefined, page: undefined }),
                })
              }
            />
            <Checkbox
              label="Past the period kept"
              checked={search.past ?? false}
              onChange={(_, d) =>
                void navigate({
                  search: (prev) => ({ ...prev, past: d.checked === true || undefined, page: undefined }),
                })
              }
            />
          </FilterBar>
        </div>
        <DataTable<CampVisitorListItem>
          ariaLabel="People recorded at camps"
          rows={visitors.data?.items}
          loading={visitors.isLoading}
          error={visitors.error}
          onRetry={() => void visitors.refetch()}
          getRowId={(v) => v.id}
          onRowClick={(v) => setEditing(v.id)}
          size="small"
          columns={[
            {
              key: 'person',
              header: 'Person',
              wrap: true,
              minWidth: 180,
              render: (v) => (
                <span className={styles.stacked}>
                  <Text weight="semibold">{v.name}</Text>
                  <Caption1 className={styles.muted}>
                    {formatCampAge(v)}, {v.phone ? formatPhone(v.phone) : 'no phone'}
                  </Caption1>
                  {v.alternatePhone && (
                    <Caption1 className={styles.muted}>Alternate {formatPhone(v.alternatePhone)}</Caption1>
                  )}
                  {v.aadhaarLast4 && (
                    <Caption1 className={styles.muted}>
                      Aadhaar ending {v.aadhaarLast4}{' '}
                      {v.aadhaarInFull && <OpenAadhaarButton path={openPath.campVisitor(v.id)} whose={v.name} />}
                    </Caption1>
                  )}
                  {v.mayContact && <Caption1 className={styles.muted}>Agreed to a call</Caption1>}
                </span>
              ),
            },
            {
              key: 'camp',
              header: 'Camp',
              wrap: true,
              minWidth: 170,
              render: (v) => (
                <span className={styles.stacked}>
                  <Text>
                    {formatDateOnly(v.campDate)}, No. {v.serialNumber}
                  </Text>
                  <Caption1 className={styles.muted}>{v.campName}</Caption1>
                  <Caption1 className={styles.muted}>Kept until {formatDateOnly(v.keepUntil)}</Caption1>
                </span>
              ),
            },
            {
              key: 'vitals',
              header: 'Vital signs',
              wrap: true,
              minWidth: 260,
              render: (v) =>
                v.hasVitals ? (
                  <VitalChipList chips={campVitalChips(v)} />
                ) : (
                  <Caption1 className={styles.muted}>Not taken yet</Caption1>
                ),
            },
          ]}
          rowActions={(v) => (
            <Button
              size="small"
              appearance="subtle"
              icon={<EditRegular />}
              aria-label={`Edit No. ${v.serialNumber}, ${v.name}`}
              onClick={() => setEditing(v.id)}
            />
          )}
          emptyTitle={filtered ? 'Nobody matches' : 'Nobody recorded yet'}
          emptyDescription={
            filtered
              ? 'Try the alternate number or the name, or clear the filters.'
              : 'People entered at a camp are listed here.'
          }
          page={search.page ?? 1}
          pageSize={25}
          totalCount={visitors.data?.totalCount}
          onPageChange={(p) => void navigate({ search: (prev) => ({ ...prev, page: p > 1 ? p : undefined }) })}
        />
      </Section>
      {editing && <EditVisitor id={editing} onClose={() => setEditing(null)} />}
    </Page>
  );
}

/** The chosen camp's people who agreed to a call become CRM leads: those entered one by one, or after a file was uploaded. */
function AddToCrm({ campId }: { campId: string }) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const add = useMutation({
    mutationFn: () => campVisitorApi.addToCrm(campId),
    onSuccess: (done) => {
      if (done.added > 0) {
        notify.success('Added to the CRM', leadsAddedText(done));
      } else {
        notify.info('Nobody to add', leadsAddedText(done));
      }
      void queryClient.invalidateQueries({ queryKey: crmKeys.leads });
    },
    onError: (error) => notify.error(error, 'Nobody was added to the CRM'),
  });
  return (
    <Button icon={<TargetArrowRegular />} onClick={() => add.mutate()} disabledFocusable={add.isPending}>
      Add to CRM
    </Button>
  );
}

function EditVisitor({ id, onClose }: { id: string; onClose: () => void }) {
  const visitor = useQuery(campVisitorQueries.detail(id));
  // The form keeps the person as first read: a refetch behind it must not overwrite what is being typed.
  const [opened, setOpened] = useState<CampVisitorDetail | null>(null);
  if (visitor.data && opened === null) {
    setOpened(visitor.data);
  }
  if (opened) {
    return (
      <CorrectVisitorDialog
        visitor={{
          id: opened.id,
          serialNumber: opened.serialNumber,
          version: opened.version,
          values: toValues(opened),
          aadhaarLast4: opened.aadhaarLast4,
        }}
        canTakeOff={opened.campStatus === 'Open'}
        onClose={onClose}
      />
    );
  }
  return (
    <Dialog open onOpenChange={(_, d) => !d.open && onClose()}>
      <DialogSurface style={{ maxWidth: 880 }}>
        <DialogBody>
          <DialogTitle>Edit person</DialogTitle>
          <DialogContent>
            {visitor.error ? (
              <ErrorState error={visitor.error} onRetry={() => void visitor.refetch()} />
            ) : (
              <LoadingState />
            )}
          </DialogContent>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
