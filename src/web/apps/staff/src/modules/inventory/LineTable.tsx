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
import { lineTableMinWidth } from './lineTableWidth';

/** Below this the low-priority columns are hidden (`low`), so they take no room. */
const NARROW = '@media (max-width: 900px)';

const useStyles = makeStyles({
  wrap: { overflowX: 'auto', width: '100%' },
  // The table keeps its columns' room and the wrapper scrolls, rather than squeezing the flexible columns to nothing
  // (Fluent's table lays out fixed: the columns with a width take it first, the others share what is left).
  table: { minWidth: 'var(--line-table-min)', [NARROW]: { minWidth: 'var(--line-table-min-narrow)' } },
  end: { textAlign: 'end' },
  center: { textAlign: 'center' },
  low: { [NARROW]: { display: 'none' } },
  // A long word breaks inside its cell rather than running into the next one ("Paracetamol 500 mg tablet" over its
  // batch on a stock count at a 1024 px window, 15 Dec 2026).
  cell: { verticalAlign: 'top', paddingTop: '6px', paddingBottom: '6px', overflowWrap: 'anywhere' },
  footer: { backgroundColor: tokens.colorNeutralBackground2 },
  highlight: { backgroundColor: tokens.colorPaletteRedBackground1 },
});

export interface LineColumn<T> {
  key: string;
  header: ReactNode;
  render: (row: T, index: number) => ReactNode;
  width?: number | string;
  /**
   * For a column without a width (the item's name, an amount): the room it keeps before the table scrolls sideways.
   * Without it such a column takes only what the columns with a width leave, which can be nothing. The flexible
   * columns share that room equally, so each keeps the largest of their minimums.
   */
  minWidth?: number;
  align?: 'start' | 'end' | 'center';
  /** Hidden on tablets. */
  priority?: 'high' | 'low';
}

/**
 * Plain table for document lines that hold inputs (quantities, batches, prices). Unlike DataTable it does not
 * take the arrow keys, so typing and Tab between inputs behave normally.
 */
export function LineTable<T>({
  ariaLabel,
  columns,
  rows,
  getRowId,
  empty,
  footer,
  isFlagged,
}: {
  ariaLabel: string;
  columns: LineColumn<T>[];
  rows: readonly T[];
  getRowId: (row: T, index: number) => string;
  empty?: ReactNode;
  /** Totals row cells, keyed by column key. */
  footer?: Partial<Record<string, ReactNode>>;
  /** Highlight rows that need attention. */
  isFlagged?: (row: T) => boolean;
}) {
  const styles = useStyles();
  const cellClass = (column: LineColumn<T>) =>
    mergeClasses(
      styles.cell,
      column.align === 'end' && styles.end,
      column.align === 'center' && styles.center,
      column.priority === 'low' && styles.low,
    );
  const minWidths = {
    '--line-table-min': `${lineTableMinWidth(columns)}px`,
    '--line-table-min-narrow': `${lineTableMinWidth(columns, true)}px`,
  } as CSSProperties;
  return (
    <div className={styles.wrap}>
      <Table size="small" aria-label={ariaLabel} className={styles.table} style={minWidths}>
        <TableHeader>
          <TableRow>
            {columns.map((column) => (
              <TableHeaderCell
                key={column.key}
                className={cellClass(column)}
                style={column.width ? { width: column.width } : undefined}
              >
                {column.header}
              </TableHeaderCell>
            ))}
          </TableRow>
        </TableHeader>
        <TableBody>
          {rows.map((row, index) => (
            <TableRow key={getRowId(row, index)} className={isFlagged?.(row) ? styles.highlight : undefined}>
              {columns.map((column) => (
                <TableCell key={column.key} className={cellClass(column)}>
                  {column.render(row, index)}
                </TableCell>
              ))}
            </TableRow>
          ))}
          {footer && rows.length > 0 && (
            <TableRow className={styles.footer}>
              {columns.map((column) => (
                <TableCell key={column.key} className={cellClass(column)}>
                  {footer[column.key] ?? null}
                </TableCell>
              ))}
            </TableRow>
          )}
        </TableBody>
      </Table>
      {rows.length === 0 && empty}
    </div>
  );
}
