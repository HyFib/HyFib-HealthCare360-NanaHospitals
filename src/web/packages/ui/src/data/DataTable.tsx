import {
  Button,
  makeStyles,
  mergeClasses,
  Skeleton,
  SkeletonItem,
  Table,
  TableBody,
  TableCell,
  TableCellLayout,
  TableHeader,
  TableHeaderCell,
  TableRow,
  Text,
  tokens,
  useArrowNavigationGroup,
} from '@fluentui/react-components';
import { ChevronLeftRegular, ChevronRightRegular } from '@fluentui/react-icons';
import {
  useCallback,
  useLayoutEffect,
  useRef,
  useState,
  type CSSProperties,
  type KeyboardEvent,
  type ReactNode,
} from 'react';
import { EmptyState, ErrorState } from '../feedback/feedback';

export interface Column<T> {
  key: string;
  header: ReactNode;
  render: (row: T) => ReactNode;
  width?: number | string;
  /**
   * For a column without a width, in pixels: the narrowest it gets, MIN_COLUMN_WIDTH unless given. Below that the table
   * stops narrowing and scrolls sideways in its box instead. Columns without a width share what is left equally, so
   * each of them is given the largest minimum among them: give the less important columns a width (in pixels, or in per
   * cent to grow with the table), and the one that matters takes the rest. 0 lets the column narrow to nothing.
   */
  minWidth?: number;
  sortable?: boolean;
  align?: 'start' | 'end' | 'center';
  /** Hide on narrow screens (tablets on ward rounds). */
  priority?: 'high' | 'low';
}

export interface SortState {
  key: string;
  desc: boolean;
}

export interface DataTableProps<T> {
  ariaLabel: string;
  columns: Column<T>[];
  rows: T[] | undefined;
  getRowId: (row: T) => string;
  loading?: boolean;
  error?: unknown;
  onRetry?: () => void;
  onRowClick?: (row: T) => void;
  rowActions?: (row: T) => ReactNode;
  sort?: SortState;
  onSortChange?: (sort: SortState) => void;
  emptyTitle?: string;
  emptyDescription?: string;
  emptyAction?: ReactNode;
  page?: number;
  pageSize?: number;
  totalCount?: number;
  onPageChange?: (page: number) => void;
  size?: 'small' | 'medium';
}

const useStyles = makeStyles({
  // Overflow alone does not stop the table's minimum width (its fixed columns) from widening the section and the page
  // around it. A one-column grid whose column may shrink to nothing keeps that width in here, so the table scrolls
  // sideways in its own box, while a container sized to its content still gets the table's full width.
  wrapper: { display: 'grid', gridTemplateColumns: 'minmax(0, 1fr)', overflowX: 'auto', width: '100%' },
  row: { cursor: 'pointer' },
  lowPriority: { '@media (max-width: 900px)': { display: 'none' } },
  // The narrowest the table gets for its columns' minWidth (tableMinWidth), without its low-priority columns where they
  // are hidden.
  minWidth: {
    minWidth: 'var(--hc360-table-min-width)',
    '@media (max-width: 900px)': { minWidth: 'var(--hc360-table-min-width-narrow)' },
  },
  alignEnd: { textAlign: 'end', justifyContent: 'flex-end' },
  footer: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    padding: '8px 16px',
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`,
    gap: '8px',
    flexWrap: 'wrap',
  },
  muted: { color: tokens.colorNeutralForeground3 },
  actionsCell: { width: '1%', whiteSpace: 'nowrap' },
});

/**
 * Width of the actions column: the widest row's buttons at their natural width, plus the cell's padding. Undefined
 * when there is nothing to measure (no row has buttons, or the table is not on screen).
 */
function actionsColumnWidth(table: HTMLTableElement): number | undefined {
  const contents = Array.from(table.querySelectorAll<HTMLElement>(':scope > tbody > tr > td > [data-row-actions]'));
  // A row's buttons fill their cell, so that a table can line them up at its end. They are measured at their natural
  // width instead, so that the column narrows again when the widest buttons go.
  for (const content of contents) {
    content.style.width = 'max-content';
  }
  const widest = Math.max(0, ...contents.map((content) => parseFloat(getComputedStyle(content).width) || 0));
  for (const content of contents) {
    content.style.width = '';
  }
  const cell = contents[0]?.parentElement;
  if (!cell || widest === 0) {
    return undefined;
  }
  const padding = getComputedStyle(cell);
  return Math.ceil(widest) + parseFloat(padding.paddingLeft) + parseFloat(padding.paddingRight);
}

/** A cell's padding on its two sides (Fluent's spacingHorizontalS), outside the width a column is given. */
const CELL_PADDING = 16;

/**
 * The narrowest a column without a width gets when it names no minWidth: about eight characters, so that its heading
 * and an ellipsis still show. Without it, columns with a width that take more than the table has leave the others
 * nothing, and their headings are drawn over each other (the MLC register at 1024 px, 14 Dec 2026).
 */
export const MIN_COLUMN_WIDTH = 64;

/**
 * The narrowest the table may get so that its columns without a width keep their minWidth (MIN_COLUMN_WIDTH unless
 * given), or undefined when every column has a width or every minimum is 0. The table's layout is fixed: a column with
 * a width in pixels keeps it, one in per cent takes that share of the table, and the others share the rest equally, so
 * each of those needs as much as the largest minimum among them. Then the actions column, and every cell's padding.
 */
function tableMinWidth<T>(columns: Column<T>[], actionsWidth: number | undefined): number | undefined {
  const shared = columns.filter((column) => column.width === undefined);
  const share = Math.max(0, ...shared.map((column) => column.minWidth ?? MIN_COLUMN_WIDTH));
  if (share === 0) {
    return undefined;
  }
  const pixels = columns.reduce((sum, column) => sum + (typeof column.width === 'number' ? column.width : 0), 0);
  const percent = columns.reduce(
    (sum, column) =>
      sum + (typeof column.width === 'string' && column.width.endsWith('%') ? parseFloat(column.width) : 0),
    0,
  );
  const rest = pixels + share * shared.length + CELL_PADDING * columns.length + (actionsWidth ?? 0);
  return percent < 100 ? Math.ceil(rest / (1 - percent / 100)) : undefined;
}

/**
 * The table takes its column widths from the header row (fixed layout), whatever the cells hold, so the actions
 * header is given the width that the row buttons need. It is measured when the rows or their buttons change, and when
 * the table is resized or comes into view.
 */
function useActionsColumnWidth(rows: unknown, rowActions: unknown) {
  const tableRef = useRef<HTMLTableElement | null>(null);
  const [width, setWidth] = useState<number>();

  useLayoutEffect(() => {
    if (tableRef.current) {
      setWidth(actionsColumnWidth(tableRef.current));
    }
  }, [rows, rowActions]);

  const ref = useCallback((table: HTMLTableElement | null) => {
    tableRef.current = table;
    if (!table || typeof ResizeObserver === 'undefined') {
      return;
    }
    const observer = new ResizeObserver(() => setWidth(actionsColumnWidth(table)));
    observer.observe(table);
    return () => {
      observer.disconnect();
      tableRef.current = null;
    };
  }, []);

  return [ref, width] as const;
}

/**
 * Server-paged table with sorting, keyboard navigation (arrow keys between cells, Enter opens the row),
 * skeleton loading, empty and error states (SRS UX-02/07/12). Row buttons get a column as wide as they need.
 */
export function DataTable<T>(props: DataTableProps<T>) {
  const styles = useStyles();
  const navigation = useArrowNavigationGroup({ axis: 'grid' });
  const [tableRef, actionsWidth] = useActionsColumnWidth(props.rows, props.rowActions);
  const { columns, rows, loading, error } = props;

  if (error && !rows) {
    return <ErrorState error={error} onRetry={props.onRetry} />;
  }

  const showSkeleton = loading && !rows;
  const minWidth = tableMinWidth(columns, actionsWidth);
  const minWidthNarrow = tableMinWidth(
    columns.filter((column) => column.priority !== 'low'),
    actionsWidth,
  );
  const colClass = (column: Column<T>) =>
    mergeClasses(column.priority === 'low' && styles.lowPriority, column.align === 'end' && styles.alignEnd);

  // Only Enter on the row itself opens it: buttons in the row, and menus opened from them, keep their own Enter.
  const onRowKey = (event: KeyboardEvent, row: T) => {
    if (event.key === 'Enter' && props.onRowClick && event.target === event.currentTarget) {
      event.preventDefault();
      props.onRowClick(row);
    }
  };

  return (
    <div>
      <div className={styles.wrapper}>
        <Table
          ref={tableRef}
          className={minWidth === undefined ? undefined : styles.minWidth}
          style={
            minWidth === undefined
              ? undefined
              : ({
                  '--hc360-table-min-width': `${minWidth}px`,
                  '--hc360-table-min-width-narrow': `${minWidthNarrow ?? 0}px`,
                } as CSSProperties)
          }
          aria-label={props.ariaLabel}
          size={props.size ?? 'medium'}
          sortable={Boolean(props.onSortChange)}
          {...navigation}
        >
          <TableHeader>
            <TableRow>
              {columns.map((column) => {
                const active = props.sort?.key === column.key;
                const sortable = Boolean(column.sortable && props.onSortChange);
                return (
                  // Only a column that sorts is a button: in a sortable table Fluent makes every header one otherwise,
                  // each a tab stop that does nothing (and the actions column's an empty one, without a name).
                  <TableHeaderCell
                    key={column.key}
                    className={colClass(column)}
                    style={column.width ? { width: column.width } : undefined}
                    sortable={sortable}
                    sortDirection={active ? (props.sort?.desc ? 'descending' : 'ascending') : undefined}
                    onClick={
                      sortable
                        ? () => props.onSortChange?.({ key: column.key, desc: active ? !props.sort?.desc : false })
                        : undefined
                    }
                  >
                    {column.header}
                  </TableHeaderCell>
                );
              })}
              {props.rowActions && (
                <TableHeaderCell
                  className={styles.actionsCell}
                  style={actionsWidth === undefined ? undefined : { width: actionsWidth, boxSizing: 'border-box' }}
                  sortable={false}
                  aria-label="Actions"
                />
              )}
            </TableRow>
          </TableHeader>
          <TableBody>
            {showSkeleton &&
              Array.from({ length: 6 }, (_, index) => (
                <TableRow key={`skeleton-${index}`}>
                  {columns.map((column) => (
                    <TableCell key={column.key} className={colClass(column)}>
                      <Skeleton aria-label="Loading">
                        <SkeletonItem />
                      </Skeleton>
                    </TableCell>
                  ))}
                  {props.rowActions && <TableCell />}
                </TableRow>
              ))}
            {!showSkeleton &&
              rows?.map((row) => (
                <TableRow
                  key={props.getRowId(row)}
                  className={props.onRowClick ? styles.row : undefined}
                  onClick={props.onRowClick ? () => props.onRowClick?.(row) : undefined}
                  onKeyDown={(event) => onRowKey(event, row)}
                  tabIndex={props.onRowClick ? 0 : undefined}
                >
                  {columns.map((column) => (
                    <TableCell key={column.key} className={colClass(column)}>
                      <TableCellLayout truncate>{column.render(row)}</TableCellLayout>
                    </TableCell>
                  ))}
                  {props.rowActions && (
                    <TableCell className={styles.actionsCell} onClick={(event) => event.stopPropagation()}>
                      <div data-row-actions="">{props.rowActions(row)}</div>
                    </TableCell>
                  )}
                </TableRow>
              ))}
          </TableBody>
        </Table>
      </div>

      {!showSkeleton && rows && rows.length === 0 && (
        <EmptyState
          title={props.emptyTitle ?? 'Nothing here yet'}
          description={props.emptyDescription}
          action={props.emptyAction}
        />
      )}

      {props.onPageChange && props.totalCount !== undefined && props.totalCount > 0 && (
        <Pagination
          page={props.page ?? 1}
          pageSize={props.pageSize ?? 25}
          totalCount={props.totalCount}
          onPageChange={props.onPageChange}
        />
      )}
    </div>
  );
}

export function Pagination({
  page,
  pageSize,
  totalCount,
  onPageChange,
}: {
  page: number;
  pageSize: number;
  totalCount: number;
  onPageChange: (page: number) => void;
}) {
  const styles = useStyles();
  const totalPages = Math.max(1, Math.ceil(totalCount / pageSize));
  const from = (page - 1) * pageSize + 1;
  const to = Math.min(page * pageSize, totalCount);
  return (
    <div className={styles.footer}>
      <Text size={200} className={styles.muted}>
        Showing {from.toLocaleString('en-IN')}–{to.toLocaleString('en-IN')} of {totalCount.toLocaleString('en-IN')}
      </Text>
      <div>
        <Button
          appearance="subtle"
          icon={<ChevronLeftRegular />}
          disabled={page <= 1}
          onClick={() => onPageChange(page - 1)}
          aria-label="Previous page"
        />
        <Text size={200} style={{ margin: '0 8px' }}>
          Page {page} of {totalPages}
        </Text>
        <Button
          appearance="subtle"
          icon={<ChevronRightRegular />}
          disabled={page >= totalPages}
          onClick={() => onPageChange(page + 1)}
          aria-label="Next page"
        />
      </div>
    </div>
  );
}
