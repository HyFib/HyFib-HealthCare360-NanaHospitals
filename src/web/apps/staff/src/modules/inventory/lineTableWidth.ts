import type { LineColumn } from './LineTable';

/** A cell's padding on both sides (Fluent's small table cell), outside the width a column asks for. */
const CELL_PADDING = 16;

/**
 * The width a table of these columns needs before a flexible column (one without a width) is squeezed below its
 * minimum: each column's width, or a flexible column's minimum, with its cell padding. A width given as text (a
 * percentage) and a flexible column without a minimum take no fixed room. `narrow` leaves out the low-priority columns,
 * hidden on tablets.
 */
export function lineTableMinWidth(
  columns: readonly Pick<LineColumn<unknown>, 'width' | 'minWidth' | 'priority'>[],
  narrow = false,
) {
  let total = 0;
  for (const column of columns) {
    if (narrow && column.priority === 'low') {
      continue;
    }
    const fixed = typeof column.width === 'number' ? column.width : 0;
    total += (column.width === undefined ? (column.minWidth ?? 0) : fixed) + CELL_PADDING;
  }
  return total;
}
