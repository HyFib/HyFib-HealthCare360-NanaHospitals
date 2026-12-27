import {
  Button,
  Caption1,
  Field,
  makeStyles,
  MessageBar,
  MessageBarBody,
  ProgressBar,
  SearchBox,
  Text,
  tokens,
  typographyStyles,
} from '@fluentui/react-components';
import { ArrowLeftRegular, ArrowUndoRegular, ChevronRightRegular } from '@fluentui/react-icons';
import {
  drillInputs,
  isApiError,
  isFeatureDisabled,
  withDefaults,
  type ReportCatalogueItem,
  type ReportInputs,
} from '@hc360/core';
import {
  EmptyState,
  ErrorState,
  LoadingState,
  ReportMeta,
  ReportParameterForm,
  ReportTable,
  Section,
  SummaryFigures,
} from '@hc360/ui';
import { useQuery } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { executiveQueries, useLookup, type ExecutiveCatalogue, type ReportPage } from '@/lib/api';
import { goTo } from '@/lib/place';
import { ReportChart } from './ReportChart';
import { FilterSelect } from './ViewBar';

const useStyles = makeStyles({
  filters: { display: 'flex', flexWrap: 'wrap', gap: '12px', alignItems: 'end' },
  search: { minWidth: '200px', flex: '1 1 240px', maxWidth: '420px' },
  list: {
    display: 'grid',
    gridTemplateColumns: 'repeat(auto-fill, minmax(min(100%, 300px), 1fr))',
    gap: '4px 12px',
    margin: 0,
    padding: 0,
    listStyleType: 'none',
  },
  item: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
    width: '100%',
    height: '100%',
    padding: '10px 8px',
    border: 'none',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: 'transparent',
    color: tokens.colorNeutralForeground1,
    font: 'inherit',
    textAlign: 'start',
    cursor: 'pointer',
    ':hover': { backgroundColor: tokens.colorNeutralBackground1Hover },
    ':focus-visible': { outline: `2px solid ${tokens.colorStrokeFocus2}`, outlineOffset: '-2px' },
  },
  itemText: { display: 'flex', flexDirection: 'column', minWidth: 0 },
  muted: { color: tokens.colorNeutralForeground3 },
  chevron: { flexShrink: 0, color: tokens.colorNeutralForeground3 },
  report: { display: 'flex', flexDirection: 'column', gap: '4px', alignItems: 'flex-start' },
  title: { ...typographyStyles.subtitle1, margin: 0, outlineStyle: 'none' },
  progress: { minHeight: '2px' },
  notes: { display: 'flex', flexDirection: 'column', gap: '2px', padding: '8px 16px 12px' },
});

const ALL = 'all';
const PAGE_SIZE = 50;

/**
 * The hospital's reports, except those that list patients: a list to search and choose from, and the one that is open.
 * The filters chosen for a report are kept while the reports show, for coming back to it.
 */
export function ReportsView({ reportId }: { reportId: string | undefined }) {
  const catalogue = useQuery(executiveQueries.catalogue());
  const [inputs, setInputs] = useState<Record<string, ReportInputs>>({});
  const [search, setSearch] = useState('');
  const [category, setCategory] = useState(ALL);
  const [last, setLast] = useState<string | null>(null);

  if (catalogue.isLoading) {
    return <LoadingState label="Loading the reports…" />;
  }
  if (!catalogue.data) {
    return (
      <ErrorState
        error={catalogue.error}
        onRetry={() => void catalogue.refetch()}
        title="Could not load the list of reports"
      />
    );
  }

  const { reports } = catalogue.data;
  const report = reports.find((r) => r.id === reportId);
  const open = (id: string, with_?: ReportInputs) => {
    if (with_) {
      setInputs((all) => ({ ...all, [id]: with_ }));
    }
    setLast(id);
    goTo({ view: 'reports', reportId: id });
  };

  return report ? (
    <Report
      key={report.id}
      report={report}
      catalogue={catalogue.data}
      inputs={inputs[report.id] ?? {}}
      onInputs={(next) => setInputs((all) => ({ ...all, [report.id]: next }))}
      onOpen={open}
    />
  ) : (
    <ReportList
      reports={reports}
      missing={reportId !== undefined}
      search={search}
      onSearch={setSearch}
      category={category}
      onCategory={setCategory}
      last={last}
      onOpen={(id) => open(id)}
    />
  );
}

function ReportList({
  reports,
  missing,
  search,
  onSearch,
  category,
  onCategory,
  last,
  onOpen,
}: {
  reports: ReportCatalogueItem[];
  /** The address names a report that is not one of these. */
  missing: boolean;
  search: string;
  onSearch: (value: string) => void;
  category: string;
  onCategory: (value: string) => void;
  /** The report that was open: the focus goes back to it. */
  last: string | null;
  onOpen: (id: string) => void;
}) {
  const styles = useStyles();
  const back = useRef<HTMLButtonElement>(null);
  useEffect(() => back.current?.focus(), []);

  const categories = [...new Map(reports.map((r) => [r.category as string, r.categoryLabel]))];
  const words = search.trim().toLowerCase();
  const found = reports.filter(
    (r) =>
      (category === ALL || r.category === category) &&
      (!words || r.title.toLowerCase().includes(words) || r.description.toLowerCase().includes(words)),
  );

  if (reports.length === 0) {
    return (
      <Section>
        <EmptyState
          title="No reports for your account"
          description="Your account may open none of the hospital's reports here. Ask the hospital's administrator."
        />
      </Section>
    );
  }
  return (
    <>
      {missing && (
        <MessageBar intent="warning">
          <MessageBarBody>That report is not one you can open here. Choose one below.</MessageBarBody>
        </MessageBar>
      )}
      <div className={styles.filters}>
        <Field label="Find a report" className={styles.search}>
          <SearchBox value={search} onChange={(_, d) => onSearch(d.value)} />
        </Field>
        <FilterSelect
          label="Kind of report"
          value={category}
          choices={[{ value: ALL, label: 'All reports' }, ...categories.map(([value, label]) => ({ value, label }))]}
          onChange={onCategory}
        />
      </div>
      <Caption1 className={styles.muted} aria-live="polite">
        {found.length === 1 ? '1 report' : `${found.length} reports`}. Reports that list patients open only at the
        hospital.
      </Caption1>
      {categories.map(([id, label]) => {
        const items = found.filter((r) => r.category === id);
        return items.length === 0 ? null : (
          <Section key={id} title={label}>
            <ul className={styles.list}>
              {items.map((r) => (
                <li key={r.id}>
                  <button
                    ref={r.id === last ? back : undefined}
                    type="button"
                    className={styles.item}
                    onClick={() => onOpen(r.id)}
                  >
                    <span className={styles.itemText}>
                      <Text weight="semibold">{r.title}</Text>
                      <Caption1 className={styles.muted}>{r.description}</Caption1>
                    </span>
                    <ChevronRightRegular className={styles.chevron} aria-hidden />
                  </button>
                </li>
              ))}
            </ul>
          </Section>
        );
      })}
    </>
  );
}

function Report({
  report,
  catalogue,
  inputs,
  onInputs,
  onOpen,
}: {
  report: ReportCatalogueItem;
  catalogue: ExecutiveCatalogue;
  inputs: ReportInputs;
  onInputs: (next: ReportInputs) => void;
  onOpen: (id: string, inputs: ReportInputs) => void;
}) {
  const styles = useStyles();
  const [page, setPage] = useState<ReportPage>({ page: 1, pageSize: PAGE_SIZE });
  const title = useRef<HTMLHeadingElement>(null);
  // Said by a screen reader, and brought to the top of a phone that was far down the list.
  useEffect(() => title.current?.focus(), []);

  const values = withDefaults(report.parameters, inputs);
  const run = useQuery(executiveQueries.run(report.id, values, page));
  const result = !isFeatureDisabled(run.error) && run.data?.reportId === report.id ? run.data : undefined;
  const errors =
    isApiError(run.error) && run.error.isValidation
      ? Object.fromEntries(Object.entries(run.error.fieldErrors).map(([key, messages]) => [key, messages[0]]))
      : undefined;
  const knownNames = Object.fromEntries(
    report.parameters.flatMap((p) => {
      const filter = result?.filters.find((f) => f.label === p.label);
      return filter ? [[p.key, filter.value]] : [];
    }),
  );
  const change = (next: ReportInputs) => {
    // A different "show by" changes the columns, so the old sort no longer applies.
    setPage((p) => (next.groupBy === values.groupBy ? { ...p, page: 1 } : { page: 1, pageSize: p.pageSize }));
    onInputs(next);
  };
  const truncated = result?.truncated ? result.notes.at(-1) : undefined;
  const notes = result?.truncated ? result.notes.slice(0, -1) : (result?.notes ?? []);

  return (
    <>
      <div className={styles.report}>
        <Button appearance="subtle" icon={<ArrowLeftRegular />} onClick={() => goTo({ view: 'reports' })}>
          All reports
        </Button>
        <h2 ref={title} tabIndex={-1} className={styles.title}>
          {report.title}
        </h2>
        <Text className={styles.muted}>{report.description}</Text>
      </div>
      <Section>
        <ReportParameterForm
          parameters={report.parameters}
          useLookup={useLookup}
          values={values}
          onChange={change}
          periods={catalogue.periods}
          errors={errors}
          canConsolidate={catalogue.canConsolidate}
          range={result ? { from: result.from, to: result.to } : null}
          knownNames={knownNames}
          maxDays={report.maxDays}
        />
        {Object.keys(inputs).length > 0 && (
          <Button appearance="subtle" icon={<ArrowUndoRegular />} onClick={() => change({})}>
            Clear the filters
          </Button>
        )}
      </Section>
      <div className={styles.progress}>
        {run.isFetching && <ProgressBar thickness="medium" aria-label="Reading the report" />}
      </div>

      {run.error && !errors && !result ? (
        <ErrorState error={run.error} onRetry={() => void run.refetch()} title="Could not load the report" />
      ) : result ? (
        <>
          <ReportMeta result={result} />
          {truncated && (
            <MessageBar intent="warning" layout="multiline">
              <MessageBarBody>{truncated}</MessageBarBody>
            </MessageBar>
          )}
          <SummaryFigures figures={result.summary} />
          {result.chart && result.chart.categories.length > 1 && result.chart.series.length > 0 && (
            <Section title="Chart">
              <ReportChart chart={result.chart} />
            </Section>
          )}
          <Section title="Table" flush>
            <ReportTable
              result={result}
              onSort={(sort, desc) => setPage((p) => ({ ...p, page: 1, sort, desc }))}
              onPage={(next) => setPage((p) => ({ ...p, page: next }))}
              onPageSize={(pageSize) => setPage((p) => ({ ...p, page: 1, pageSize }))}
              onDrill={(key) => {
                if (result.drillDown) {
                  // A row may lead to the same report, narrowed (departments to their doctors): from its first page.
                  setPage((p) => ({ page: 1, pageSize: p.pageSize }));
                  onOpen(result.drillDown.reportId, drillInputs(result.parameters, result.drillDown, key));
                }
              }}
            />
            {notes.length > 0 && (
              <div className={styles.notes}>
                {notes.map((note) => (
                  <Caption1 key={note} className={styles.muted}>
                    {note}
                  </Caption1>
                ))}
              </div>
            )}
          </Section>
          <Section title="How it is calculated">
            <Text className={styles.muted}>{report.definition}</Text>
          </Section>
        </>
      ) : (
        !errors && <LoadingState label="Reading the report…" />
      )}
    </>
  );
}
