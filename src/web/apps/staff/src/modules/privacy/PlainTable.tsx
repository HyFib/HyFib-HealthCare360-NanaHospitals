import {
  makeStyles,
  mergeClasses,
  Table,
  TableBody,
  TableCell,
  TableHeader,
  TableHeaderCell,
  TableRow,
  tokens,
} from '@fluentui/react-components';
import type { CSSProperties, ReactNode } from 'react';

export interface PlainColumn<T> {
  key: string;
  header: ReactNode;
  render: (row: T) => ReactNode;
  width?: number | string;
  /** Hidden on tablets. */
  priority?: 'low';
  align?: 'end';
  /**
   * Kept in view at the table's right edge while the table scrolls sideways: for the last column, such as a row's
   * button (Change on the retention schedule was past the edge at 1366 and 1280, 19 Dec 2026).
   */
  pin?: 'end';
}

const useStyles = makeStyles({
  // As in the shared DataTable: a one-column grid that may shrink to nothing keeps the table's minimum width in here, so
  // the table scrolls sideways in its own box rather than widening the page.
  wrapper: { display: 'grid', gridTemplateColumns: 'minmax(0, 1fr)', overflowX: 'auto', width: '100%' },
  minWidth: {
    minWidth: 'var(--hc360-plain-min-width)',
    '@media (max-width: 900px)': { minWidth: 'var(--hc360-plain-min-width-narrow)' },
  },
  cell: { overflowWrap: 'anywhere', verticalAlign: 'top', paddingTop: '8px', paddingBottom: '8px' },
  low: { '@media (max-width: 900px)': { display: 'none' } },
  end: { textAlign: 'end' },
  pinned: {
    position: 'sticky',
    right: 0,
    zIndex: 1,
    backgroundColor: tokens.colorNeutralBackground1,
    boxShadow: `inset 1px 0 0 ${tokens.colorNeutralStroke2}`,
  },
});

/** The narrowest a column without a width gets: its text wraps, so less than the shared table's. */
const MIN_SHARED_WIDTH = 96;
/** A small cell's padding on its two sides. */
const CELL_PADDING = 16;

/**
 * The narrowest the table may get so that its columns without a width keep MIN_SHARED_WIDTH. The layout is fixed, so
 * without it columns with a width took all the table had and left the others none: on the retention schedule the
 * reason ran over the last clean-up beside it (15 Dec 2026).
 */
function plainMinWidth<T>(columns: PlainColumn<T>[]): number | undefined {
  const shared = columns.filter((column) => column.width === undefined).length;
  const pixels = columns.reduce((sum, column) => sum + (typeof column.width === 'number' ? column.width : 0), 0);
  const percent = columns.reduce(
    (sum, column) =>
      sum + (typeof column.width === 'string' && column.width.endsWith('%') ? parseFloat(column.width) : 0),
    0,
  );
  if (shared === 0 || percent >= 100) {
    return undefined;
  }
  return Math.ceil((pixels + shared * MIN_SHARED_WIDTH + CELL_PADDING * columns.length) / (1 - percent / 100));
}

/**
 * A small read-only table whose cells wrap (the shared DataTable truncates them): corrections, holds, summary items,
 * where the whole text matters.
 */
export function PlainTable<T>({
  ariaLabel,
  columns,
  rows,
  getRowId,
}: {
  ariaLabel: string;
  columns: PlainColumn<T>[];
  rows: readonly T[];
  getRowId: (row: T, index: number) => string;
}) {
  const styles = useStyles();
  const cellClass = (column: PlainColumn<T>) =>
    mergeClasses(
      styles.cell,
      column.priority === 'low' && styles.low,
      column.align === 'end' && styles.end,
      column.pin === 'end' && styles.pinned,
    );
  const minWidth = plainMinWidth(columns);
  const minWidthNarrow = plainMinWidth(columns.filter((column) => column.priority !== 'low'));
  return (
    <div className={styles.wrapper}>
      <Table
        aria-label={ariaLabel}
        size="small"
        className={minWidth === undefined ? undefined : styles.minWidth}
        style={
          minWidth === undefined
            ? undefined
            : ({
                '--hc360-plain-min-width': `${minWidth}px`,
                '--hc360-plain-min-width-narrow': `${minWidthNarrow ?? 0}px`,
              } as CSSProperties)
        }
      >
        <TableHeader>
          <TableRow>
            {columns.map((column) => (
              <TableHeaderCell
                key={column.key}
                className={mergeClasses(
                  column.priority === 'low' && styles.low,
                  column.align === 'end' && styles.end,
                  column.pin === 'end' && styles.pinned,
                )}
                style={column.width ? { width: column.width } : undefined}
              >
                {column.header}
              </TableHeaderCell>
            ))}
          </TableRow>
        </TableHeader>
        <TableBody>
          {rows.map((row, index) => (
            <TableRow key={getRowId(row, index)}>
              {columns.map((column) => (
                <TableCell key={column.key} className={cellClass(column)}>
                  {column.render(row)}
                </TableCell>
              ))}
            </TableRow>
          ))}
        </TableBody>
      </Table>
    </div>
  );
}
