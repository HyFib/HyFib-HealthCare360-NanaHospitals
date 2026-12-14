import type { LineColumn } from './LineTable';

/** A cell's padding on both sides (Fluent's small table cell), outside the width a column asks for. */
const CELL_PADDING = 16;

/**
 * The width a table of these columns needs before a flexible column (one without a width) is squeezed below its
 * minimum. Fluent's table lays out fixed, so the flexible columns share what the others leave in equal parts: each of
 * them keeps room for the largest flexible minimum, not only its own. A width given as text (a percentage) takes no
 * fixed room, and every cell adds its padding. `narrow` leaves out the low-priority columns, hidden on tablets.
 */
export function lineTableMinWidth(
  columns: readonly Pick<LineColumn<unknown>, 'width' | 'minWidth' | 'priority'>[],
  narrow = false,
) {
  const shown = columns.filter((column) => !(narrow && column.priority === 'low'));
  const flexible = shown.filter((column) => column.width === undefined);
  const share = Math.max(0, ...flexible.map((column) => column.minWidth ?? 0));
  let total = 0;
  for (const column of shown) {
    const fixed = typeof column.width === 'number' ? column.width : 0;
    total += (column.width === undefined ? share : fixed) + CELL_PADDING;
  }
  return total;
}
