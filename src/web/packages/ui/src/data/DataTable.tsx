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
   * stops narrowing and scrolls sideways in its box instead. Columns without a width share what is left equally, and a
   * column that needs more than its share is given what it needs (shareColumns): give the less important columns a width
   * (in pixels, or in per cent to grow with the table), and the one that matters takes the rest. 0 lets the column
   * narrow to nothing.
   */
  minWidth?: number;
  sortable?: boolean;
  align?: 'start' | 'end' | 'center';
  /** Hide on narrow screens (tablets on ward rounds). */
  priority?: 'high' | 'low';
  /**
   * The cell's text wraps onto more lines instead of being shortened to "…": for a column whose whole text matters more
   * than an even row height, such as a status with its detail ("Needs disinfection" on Dialysis machines).
   */
  wrap?: boolean;
  /**
   * Never shortened: the column is at least as wide as its widest cell, and the table scrolls sideways in its box before
   * the text is cut. For an identifier read whole, such as a UHID or a bill or registration number, where a cut last digit
   * reads as another record (the UHID on Retention at a 1280 px window, 19 Dec 2026). A column aligned to the end (an
   * amount, a count) is never shortened either, unless this is false: "₹0…" on Bills could be any amount.
   */
  fitContent?: boolean;
  /**
   * Kept in view at the table's right edge while the table scrolls sideways, beside the row buttons, which always are:
   * 'end'. A column keyed 'status' or headed "Status" is kept there unless this is false, so that a row's state is never
   * off the edge (Status and row buttons scrolled out of view on 25 screens at 1366x768 and 1280x720, 19 Dec 2026).
   * Kept columns are shown after the others, just before the row buttons.
   */
  pin?: 'end' | false;
}

/** Whether a column is kept in view at the right edge (Column.pin). */
const pinned = <T,>(column: Column<T>) =>
  column.pin === 'end' ||
  (column.pin === undefined &&
    (column.key === 'status' || (typeof column.header === 'string' && /^status$/i.test(column.header))));

/** The columns in the order they are shown: the kept ones (Column.pin) last, each group in its given order. */
export function endPinned<T>(columns: readonly Column<T>[]): Column<T>[] {
  return [...columns.filter((column) => !pinned(column)), ...columns.filter(pinned)];
}

/** Whether a column's text is never shortened (Column.fitContent). */
const keepsWhole = <T,>(column: Column<T>) => column.fitContent ?? column.align === 'end';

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

/**
 * Marks text in a cell that must be read whole, such as a UHID under a patient's name: its column is made at least as
 * wide as it needs, it is never shortened to "…", and the fit check fails a screen where it is cut. Two patients'
 * UHIDs cut to "NH260001…" read as the same patient (Births and Deaths at 1280x720, 19 Dec 2026).
 */
const WHOLE = 'data-whole';

/** Text in a table cell that is never shortened or cut, such as a UHID or a registration number (see WHOLE). */
export function WholeText({ children }: { children: ReactNode }) {
  return <span {...{ [WHOLE]: '' }}>{children}</span>;
}

/** What keeps its own box inside a cell that shortens its text (DataTable's shortenedText). */
const KEEP_OWN_BOX = [
  '.fui-Badge',
  '.fui-CounterBadge',
  '.fui-PresenceBadge',
  '.fui-Avatar',
  '.fui-Button',
  '.fui-MenuButton',
  '.fui-ToggleButton',
  '.fui-Link',
  '.fui-Checkbox',
  '.fui-Switch',
  '.fui-Radio',
  '.fui-Spinner',
  '.fui-ProgressBar',
  'button',
  'a',
  '[role="button"]',
  '[data-whole]',
].join(', ');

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
  // A cell shortens its text to one line and "…", but the "…" is drawn only for text laid out straight in the cell. Text
  // in a box of its own (a status with its icon, a name over its detail) was cut mid-letter instead: "Needs disinfecti"
  // on Dialysis machines, "General med" on Doctors and clinical staff (19 Dec 2026). Each such box shortens its own text,
  // no wider than the cell. Controls, badges and avatars keep their own box: a badge column is made wide enough for its
  // badges, and a control's focus ring would be clipped.
  shortenedText: {
    [`& :is(span, div, p):not(:is(${KEEP_OWN_BOX}), :is(${KEEP_OWN_BOX}) *)`]: {
      overflow: 'hidden',
      textOverflow: 'ellipsis',
      maxWidth: '100%',
    },
  },
  // Kept in view at the right edge (Column.pin, the row buttons): drawn over the columns that scroll under it.
  pinned: {
    position: 'sticky',
    zIndex: 1,
    backgroundColor: tokens.colorNeutralBackground1,
  },
  // A kept cell is drawn over the row's own hover colour, so it takes it on itself.
  bodyRow: { '&:hover > [data-pinned]': { backgroundColor: tokens.colorSubtleBackgroundHover } },
  pinnedEdge: { boxShadow: `inset 1px 0 0 ${tokens.colorNeutralStroke2}` },
  wrappedText: {
    whiteSpace: 'normal',
    overflowWrap: 'anywhere',
    '& [data-whole]': { whiteSpace: 'nowrap', overflowWrap: 'normal' },
  },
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
 * The narrowest a column without a width is made once the table knows its own width, when its screen gave it no
 * minWidth: room for a patient's name or a UHID (shareColumns).
 */
export const SHARED_TEXT_WIDTH = 120;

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
 * The width each column needs for the badges in its cells, by column key: from the start of the cell's content to the
 * end of its last badge, in the widest row. A badge ends in no ellipsis, so a column narrower than its badge cuts the
 * label ("Awaiting app" on Purchase orders at a 1024 px window, 14 Dec 2026); such a column is given this width at least.
 * Columns hidden on a narrow screen, and cells without a badge, are not measured.
 */
function badgeColumnWidths(table: HTMLTableElement, keys: readonly string[]): Record<string, number> {
  const widths: Record<string, number> = {};
  for (const row of Array.from(table.querySelectorAll<HTMLTableRowElement>(':scope > tbody > tr'))) {
    Array.from(row.cells).forEach((cell, index) => {
      const key = keys[index];
      const badges = cell.querySelectorAll<HTMLElement>(
        `.fui-Badge, .fui-CounterBadge, [${WHOLE}]:not(.fui-TableCellLayout__main)`,
      );
      if (!key || badges.length === 0 || cell.offsetParent === null) {
        return;
      }
      const start = cell.getBoundingClientRect().left + (parseFloat(getComputedStyle(cell).paddingLeft) || 0);
      const end = Math.max(...Array.from(badges, (badge) => badge.getBoundingClientRect().right));
      // A pixel to spare: the table rounds its columns' widths, and a column a fraction too narrow cut the last letter.
      const needed = Math.ceil(end - start) + 1;
      if (needed > (widths[key] ?? 0)) {
        widths[key] = needed;
      }
    });
  }
  return widths;
}

/**
 * The width each heading needs to show whole, by column key: its label and sort icon at their natural width. A heading
 * ends in no ellipsis, so a column narrower than its heading cuts it ("Status" on Bills, "Registration no." on Deaths
 * at a 1024 px window, 15 Dec 2026). Headings hidden on a narrow screen are not measured.
 */
function headingColumnWidths(table: HTMLTableElement, keys: readonly string[]): Record<string, number> {
  const widths: Record<string, number> = {};
  const row = table.querySelector<HTMLTableRowElement>(':scope > thead > tr');
  Array.from(row?.cells ?? []).forEach((cell, index) => {
    const key = keys[index];
    const content = cell.firstElementChild;
    if (!key || !(content instanceof HTMLElement) || cell.offsetParent === null) {
      return;
    }
    const before = content.style.width;
    content.style.width = 'max-content';
    widths[key] = Math.ceil(content.getBoundingClientRect().width);
    content.style.width = before;
  });
  return widths;
}

/**
 * The width each column that must not be shortened (Column.fitContent) needs for its widest cell, by column key: from
 * the start of the cell's content to the end of its text at full width. A cell's text, and each box in it, reports its
 * full width as its scroll width even while it is cut. Columns hidden on a narrow screen are not measured.
 */
function contentColumnWidths(
  table: HTMLTableElement,
  keys: readonly string[],
  fit: ReadonlySet<string>,
): Record<string, number> {
  const widths: Record<string, number> = {};
  if (fit.size === 0) {
    return widths;
  }
  for (const row of Array.from(table.querySelectorAll<HTMLTableRowElement>(':scope > tbody > tr'))) {
    Array.from(row.cells).forEach((cell, index) => {
      const key = keys[index];
      const main = cell.querySelector<HTMLElement>('.fui-TableCellLayout__main');
      if (!key || !fit.has(key) || !main || cell.offsetParent === null) {
        return;
      }
      const start = cell.getBoundingClientRect().left + (parseFloat(getComputedStyle(cell).paddingLeft) || 0);
      let end = main.getBoundingClientRect().left + main.scrollWidth;
      for (const inner of Array.from(main.querySelectorAll<HTMLElement>('*'))) {
        end = Math.max(end, inner.getBoundingClientRect().left + inner.scrollWidth);
      }
      // A pixel to spare, as for badges: the Deaths registration number was cut by less than one (19 Dec 2026).
      const needed = Math.ceil(end - start) + 1;
      if (needed > (widths[key] ?? 0)) {
        widths[key] = needed;
      }
    });
  }
  return widths;
}

/** The keys of the columns not shown at the table's present width (low priority on a narrow screen). */
function hiddenColumns(table: HTMLTableElement, keys: readonly string[]): Set<string> {
  const hidden = new Set<string>();
  const row = table.querySelector<HTMLTableRowElement>(':scope > thead > tr');
  Array.from(row?.cells ?? []).forEach((cell, index) => {
    const key = keys[index];
    if (key && getComputedStyle(cell).display === 'none') {
      hidden.add(key);
    }
  });
  return hidden;
}

/**
 * The width each column's widest cell would take on one line, by column key: from the start of the cell's content to
 * the end of its text at full width. A column of short values (a count, a date, "—", Yes) needs no more than that, so
 * it is not given a name's width (SHARED_TEXT_WIDTH) that it does not use. Columns hidden on a narrow screen are not
 * measured.
 */
function naturalColumnWidths(table: HTMLTableElement, keys: readonly string[]): Record<string, number> {
  const widths: Record<string, number> = {};
  const cells: { key: string; cell: HTMLTableCellElement; main: HTMLElement }[] = [];
  for (const row of Array.from(table.querySelectorAll<HTMLTableRowElement>(':scope > tbody > tr'))) {
    Array.from(row.cells).forEach((cell, index) => {
      const key = keys[index];
      const main = cell.querySelector<HTMLElement>('.fui-TableCellLayout__main');
      if (key && main && cell.offsetParent !== null) {
        cells.push({ key, cell, main });
      }
    });
  }
  // All at their full width at once, then all measured, then all put back: one layout, not one for each cell.
  for (const { main } of cells) {
    main.style.width = 'max-content';
    main.style.whiteSpace = 'nowrap';
  }
  for (const { key, cell, main } of cells) {
    const start = cell.getBoundingClientRect().left + (parseFloat(getComputedStyle(cell).paddingLeft) || 0);
    const needed = Math.ceil(main.getBoundingClientRect().right - start) + 1;
    if (needed > (widths[key] ?? 0)) {
      widths[key] = needed;
    }
  }
  for (const { main } of cells) {
    main.style.width = '';
    main.style.whiteSpace = '';
  }
  return widths;
}

/**
 * The width each column's widest word needs, by column key: from the start of the cell's content to the end of its
 * text laid out as narrow as it goes, breaking only between words. A column that wraps its text is never made narrower
 * than this (shareColumns), so that no word, a name or a number, is broken or runs over the column beside it. Columns
 * hidden on a narrow screen are not measured.
 */
function shortestColumnWidths(table: HTMLTableElement, keys: readonly string[]): Record<string, number> {
  const widths: Record<string, number> = {};
  const cells: { key: string; cell: HTMLTableCellElement; main: HTMLElement }[] = [];
  for (const row of Array.from(table.querySelectorAll<HTMLTableRowElement>(':scope > tbody > tr'))) {
    Array.from(row.cells).forEach((cell, index) => {
      const key = keys[index];
      const main = cell.querySelector<HTMLElement>('.fui-TableCellLayout__main');
      if (key && main && cell.offsetParent !== null) {
        cells.push({ key, cell, main });
      }
    });
  }
  // As for the full widths: all laid out at once, measured, and put back.
  for (const { main } of cells) {
    main.style.width = 'min-content';
    main.style.whiteSpace = 'normal';
    main.style.overflowWrap = 'normal';
  }
  for (const { key, cell, main } of cells) {
    const start = cell.getBoundingClientRect().left + (parseFloat(getComputedStyle(cell).paddingLeft) || 0);
    const needed = Math.ceil(main.getBoundingClientRect().right - start) + 1;
    if (needed > (widths[key] ?? 0)) {
      widths[key] = needed;
    }
  }
  for (const { main } of cells) {
    main.style.width = '';
    main.style.whiteSpace = '';
    main.style.overflowWrap = '';
  }
  return widths;
}

/**
 * How far from the table's right edge each kept column sits (Column.pin), in pixels by column key: the widths of the
 * row buttons' column and of the kept columns to its right.
 */
function pinOffsets(
  table: HTMLTableElement,
  keys: readonly string[],
  pins: ReadonlySet<string>,
): Record<string, number> {
  const offsets: Record<string, number> = {};
  const header = Array.from(table.querySelector<HTMLTableRowElement>(':scope > thead > tr')?.cells ?? []);
  let right = 0;
  for (let index = header.length - 1; index >= 0; index -= 1) {
    const key = keys[index];
    const cell = header[index]!;
    if (key === undefined) {
      // The row buttons' column, after the columns.
      right += cell.getBoundingClientRect().width;
    } else if (pins.has(key)) {
      offsets[key] = Math.round(right);
      right += cell.getBoundingClientRect().width;
    }
  }
  return offsets;
}

/** Marks a cell whose text this table gave its full text as a tooltip, so that it can take it away again. */
const FULL_TEXT = 'data-full-text';

/**
 * Gives every cell whose text is shortened ("…", or cut by a box of its own) its full text as a tooltip, so that it can
 * be read by pointing at it; a cell's own tooltip is left alone. Asked for with the Dec 2026 screen checks: long names,
 * reasons and departments were cut with no way to read the rest.
 */
function showShortenedText(table: HTMLTableElement) {
  for (const main of Array.from(
    table.querySelectorAll<HTMLElement>(':scope > tbody > tr > td .fui-TableCellLayout__main'),
  )) {
    const ours = main.hasAttribute(FULL_TEXT);
    const cut = [main, ...Array.from(main.querySelectorAll<HTMLElement>('*'))].some(
      (box) => box.scrollWidth > box.clientWidth && getComputedStyle(box).overflowX !== 'visible',
    );
    const text = (main.innerText ?? main.textContent ?? '').replace(/[ \t]+/g, ' ').trim();
    if (cut && text && (ours || !main.hasAttribute('title'))) {
      main.setAttribute('title', text);
      main.setAttribute(FULL_TEXT, '');
    } else if (!cut && ours) {
      main.removeAttribute('title');
      main.removeAttribute(FULL_TEXT);
    }
  }
}

/**
 * The equal share each column without a width gets of `room`, given what each needs (`needs`): the largest share for
 * which the columns that need more than it, each at its need, and the rest at the share, fill no more than the room. It
 * is never less than the smallest need, so when not even each column's own need fits, every column gets its need.
 */
export function shareLevel(needs: readonly number[], room: number): number {
  const sorted = [...needs].sort((a, b) => a - b);
  let rest = room;
  for (let count = sorted.length; count > 0; count -= 1) {
    const level = rest / count;
    if (level >= sorted[count - 1]!) {
      return level;
    }
    rest -= sorted[count - 1]!;
  }
  return sorted[0] ?? 0;
}

/**
 * Columns without a width share what the table has left equally (its layout is fixed), so each one had to be as wide as
 * the largest need among them: one long heading or identifier ("Underlying cause", "Registration no.") made every such
 * column that wide, and the table scrolled sideways long before its text needed it to (Deaths, Surgeries, MLC register
 * and others at 1366x768 and 1280x720, 19 Dec 2026). Given the width the table has (`available`), the columns that need
 * more than an equal share are given what they need, and the others still share the rest equally, the one that matters
 * taking the most. When not even each column's own need fits, every one is given its need and the table scrolls at the
 * sum of them. Columns not shown (`hidden`) take no part.
 */
export function shareColumns<T>(
  columns: Column<T>[],
  available: number,
  actionsWidth: number | undefined,
  hidden: ReadonlySet<string> = new Set(),
  givenMinimum: ReadonlySet<string> = new Set(),
  natural: Readonly<Record<string, number>> = {},
  shortest: Readonly<Record<string, number>> = {},
): Column<T>[] {
  const shown = columns.filter((column) => !hidden.has(column.key));
  const shared = shown.filter((column) => column.width === undefined);
  if (!(available > 0) || shared.length < 2) {
    return columns;
  }
  const pixels = shown.reduce((sum, column) => sum + (typeof column.width === 'number' ? column.width : 0), 0);
  const percent = shown.reduce(
    (sum, column) =>
      sum + (typeof column.width === 'string' && column.width.endsWith('%') ? parseFloat(column.width) : 0),
    0,
  );
  if (percent >= 100) {
    return columns;
  }
  const room = available * (1 - percent / 100) - pixels - CELL_PADDING * shown.length - (actionsWidth ?? 0);
  // A column whose minimum its screen did not give keeps SHARED_TEXT_WIDTH, the width of a name or a UHID: without it a
  // column with a short heading ("Patient", "Medicine") was squeezed to 80 px while the long headings took their width,
  // and names, medicines and UHIDs were cut (Stock, Births, Deaths, Privacy requests at 1280x720, 19 Dec 2026).
  // A column of short values (a count, a date, "—") is given no more than its widest value: given SHARED_TEXT_WIDTH,
  // such columns pushed Status and row buttons off the table's edge (25 screens, 19 Dec 2026).
  const floor = (column: Column<T>) => Math.min(natural[column.key] ?? SHARED_TEXT_WIDTH, SHARED_TEXT_WIDTH);
  const need = (column: Column<T>) =>
    givenMinimum.has(column.key)
      ? (column.minWidth ?? MIN_COLUMN_WIDTH)
      : Math.max(column.minWidth ?? MIN_COLUMN_WIDTH, floor(column));
  // When even each column's need does not fit, the table would scroll sideways, and the columns kept in view at its
  // right edge would cover the last ones: "Applied" on Leave, "Booking" on Health check-ups, "Billing" on Dialysis at a
  // 1280 px window (PC check of 21 Dec 2026, some 50 screens). Before that, a column of text its screen gave no minimum
  // wraps onto more lines, down to its widest word: a name or a date on two lines is read whole, where a column out of
  // view is not read at all. Identifiers, amounts and other text that must stay whole (Column.fitContent, end-aligned
  // columns) keep their width, and so does a minimum the screen gave. Its widest word is measured (shortestColumnWidths);
  // a column not yet measured keeps its need.
  const sum = (values: number[]) => values.reduce((total, value) => total + value, 0);
  // Only a column whose widest word is narrower than its need gains from wrapping: one whose text cannot break narrower
  // (a nowrap caption, a long word) would run over the column beside it when it wraps (the error on Scheduled e-mails at
  // a 1024 px window), so it keeps its need and is shortened to "…" as before.
  const squeezable = (column: Column<T>) =>
    !givenMinimum.has(column.key) &&
    !keepsWhole(column) &&
    shortest[column.key] !== undefined &&
    shortest[column.key]! < need(column);
  const squeeze = sum(shared.map(need)) > room && shared.some(squeezable);
  const least = (column: Column<T>) =>
    squeeze && squeezable(column) ? Math.max(column.minWidth ?? MIN_COLUMN_WIDTH, shortest[column.key]!) : need(column);
  const level = shareLevel(shared.map(least), room);
  const sharedKeys = new Set(shared.map((column) => column.key));
  return columns.map((column) => {
    if (!sharedKeys.has(column.key)) {
      return column;
    }
    const needed = least(column);
    // A squeezed column narrower than its text on one line wraps it, rather than shortening it to "…".
    const wraps =
      squeeze && squeezable(column) && (natural[column.key] ?? 0) > Math.max(needed, level) ? { wrap: true } : {};
    // More than an equal share: given what it needs. Otherwise it shares the rest, and keeps its need as its minimum,
    // so that the table scrolls before it is narrowed past it.
    return needed > level ? { ...column, ...wraps, width: needed } : { ...column, ...wraps, minWidth: needed };
  });
}

/** The larger of two needs for each column. */
function widest(a: Record<string, number>, b: Record<string, number>): Record<string, number> {
  const widths = { ...a };
  for (const [key, width] of Object.entries(b)) {
    widths[key] = Math.max(widths[key] ?? 0, width);
  }
  return widths;
}

const sameWidths = (a: Record<string, number>, b: Record<string, number>) =>
  Object.keys(a).length === Object.keys(b).length && Object.entries(a).every(([key, width]) => b[key] === width);

/**
 * The table takes its column widths from the header row (fixed layout), whatever the cells hold, so the actions
 * header is given the width that the row buttons need, and every column at least the width its heading and its badges
 * need (headingColumnWidths, badgeColumnWidths). Both are measured when the rows or their buttons change, and when the table is resized or comes
 * into view.
 */
function useMeasuredWidths(
  rows: unknown,
  rowActions: unknown,
  keys: readonly string[],
  fitKeys: readonly string[],
  pinKeys: readonly string[],
) {
  const tableRef = useRef<HTMLTableElement | null>(null);
  const keyList = keys.join('\u0000');
  const fitList = fitKeys.join('\u0000');
  const pinList = pinKeys.join('\u0000');
  const pinRef = useRef<ReadonlySet<string>>(new Set());
  const [natural, setNatural] = useState<Record<string, number>>({});
  const [shortest, setShortest] = useState<Record<string, number>>({});
  const [offsets, setOffsets] = useState<Record<string, number>>({});
  const keysRef = useRef<readonly string[]>([]);
  const fitRef = useRef<ReadonlySet<string>>(new Set());
  const [width, setWidth] = useState<number>();
  const [needs, setNeeds] = useState<Record<string, number>>({});
  const [room, setRoom] = useState<{ available: number; hidden: ReadonlySet<string> }>({
    available: 0,
    hidden: new Set(),
  });

  const measure = useCallback((table: HTMLTableElement) => {
    setWidth(actionsColumnWidth(table));
    const measured = widest(
      widest(badgeColumnWidths(table, keysRef.current), headingColumnWidths(table, keysRef.current)),
      contentColumnWidths(table, keysRef.current, fitRef.current),
    );
    setNeeds((known) => (sameWidths(known, measured) ? known : measured));
    const full = naturalColumnWidths(table, keysRef.current);
    setNatural((known) => (sameWidths(known, full) ? known : full));
    const words = shortestColumnWidths(table, keysRef.current);
    setShortest((known) => (sameWidths(known, words) ? known : words));
    const pins = pinOffsets(table, keysRef.current, pinRef.current);
    setOffsets((known) => (sameWidths(known, pins) ? known : pins));
    // The width the table's box gives it, and which columns a narrow screen hides, for shareColumns.
    const available = table.parentElement?.clientWidth ?? 0;
    const hidden = hiddenColumns(table, keysRef.current);
    setRoom((known) =>
      known.available === available &&
      known.hidden.size === hidden.size &&
      [...hidden].every((key) => known.hidden.has(key))
        ? known
        : { available, hidden },
    );
  }, []);

  useLayoutEffect(() => {
    keysRef.current = keyList.split('\u0000');
    fitRef.current = new Set(fitList ? fitList.split('\u0000') : []);
    pinRef.current = new Set(pinList ? pinList.split('\u0000') : []);
    if (tableRef.current) {
      measure(tableRef.current);
    }
  }, [rows, rowActions, keyList, fitList, pinList, measure]);

  // Once the columns are laid out at their new widths, the kept columns' places follow them (DataTable calls this).
  const placePins = useCallback(() => {
    const table = tableRef.current;
    if (table) {
      const pins = pinOffsets(table, keysRef.current, pinRef.current);
      setOffsets((known) => (sameWidths(known, pins) ? known : pins));
    }
  }, []);

  // After every change the cells' widths may have changed, and with them which texts are shortened.
  useLayoutEffect(() => {
    if (tableRef.current) {
      showShortenedText(tableRef.current);
    }
  });

  const ref = useCallback(
    (table: HTMLTableElement | null) => {
      tableRef.current = table;
      if (!table || typeof ResizeObserver === 'undefined') {
        return;
      }
      const observer = new ResizeObserver(() => {
        measure(table);
        showShortenedText(table);
      });
      observer.observe(table);
      // The table's box: it narrows with the window while the table may stay at its narrowest and scroll.
      if (table.parentElement) {
        observer.observe(table.parentElement);
      }
      return () => {
        observer.disconnect();
        tableRef.current = null;
      };
    },
    [measure],
  );

  return [ref, width, needs, room, natural, shortest, offsets, placePins] as const;
}

/**
 * The columns as laid out, each at least as wide as its heading and badges need: a column with a width in pixels is
 * widened to that, and a column without a width gets it as its minWidth, so that it still shares what the table has
 * with the others and the table scrolls sideways before it is cut. A width in per cent is left as it is.
 */
function withNeededWidths<T>(columns: Column<T>[], needs: Record<string, number>): Column<T>[] {
  return columns.map((column) => {
    const needed = needs[column.key];
    if (!needed || (typeof column.width === 'string' && column.width.endsWith('%'))) {
      return column;
    }
    if (column.width === undefined) {
      return needed > (column.minWidth ?? MIN_COLUMN_WIDTH) ? { ...column, minWidth: needed } : column;
    }
    const given = typeof column.width === 'number' ? column.width : parseFloat(column.width) || 0;
    return needed > given ? { ...column, width: needed } : column;
  });
}

/**
 * Server-paged table with sorting, keyboard navigation (arrow keys between cells, Enter opens the row),
 * skeleton loading, empty and error states (SRS UX-02/07/12). Row buttons get a column as wide as they need.
 */
export function DataTable<T>(props: DataTableProps<T>) {
  const styles = useStyles();
  const navigation = useArrowNavigationGroup({ axis: 'grid' });
  const { rows, loading, error } = props;
  // Kept columns are shown last, beside the row buttons, where they are kept: a kept Status between other columns sat
  // on top of the columns after it, which then could not be read at any scroll (Reason on Recalls, the Overdue badge on
  // Births at 1280x720, PC re-check of 32f00273, 19 Dec 2026).
  const ordered = endPinned(props.columns);
  const [tableRef, actionsWidth, neededWidths, room, natural, shortest, offsets, placePins] = useMeasuredWidths(
    props.rows,
    props.rowActions,
    ordered.map((column) => column.key),
    ordered.filter(keepsWhole).map((column) => column.key),
    ordered.filter(pinned).map((column) => column.key),
  );
  const columns = shareColumns(
    withNeededWidths(ordered, neededWidths),
    room.available,
    actionsWidth,
    room.hidden,
    new Set(ordered.filter((column) => column.minWidth !== undefined).map((column) => column.key)),
    natural,
    shortest,
  );
  const layout = `${columns.map((column) => `${column.key}:${column.width ?? ''}:${column.minWidth ?? ''}`).join('|')}|${actionsWidth ?? ''}|${room.available}`;
  useLayoutEffect(() => placePins(), [placePins, layout]);

  if (error && !rows) {
    return <ErrorState error={error} onRetry={props.onRetry} />;
  }

  const showSkeleton = loading && !rows;
  const minWidth = tableMinWidth(columns, actionsWidth);
  const minWidthNarrow = tableMinWidth(
    columns.filter((column) => column.priority !== 'low'),
    actionsWidth,
  );
  const firstPinned = columns.find(pinned)?.key;
  const colClass = (column: Column<T>) =>
    mergeClasses(
      column.priority === 'low' && styles.lowPriority,
      column.align === 'end' && styles.alignEnd,
      pinned(column) && styles.pinned,
      column.key === firstPinned && styles.pinnedEdge,
    );
  const pinStyle = (column: Column<T>): CSSProperties | undefined =>
    pinned(column) ? { right: offsets[column.key] ?? 0 } : undefined;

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
                    style={column.width ? { width: column.width, ...pinStyle(column) } : pinStyle(column)}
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
                  className={mergeClasses(styles.actionsCell, styles.pinned, !firstPinned && styles.pinnedEdge)}
                  style={
                    actionsWidth === undefined
                      ? { right: 0 }
                      : { width: actionsWidth, boxSizing: 'border-box', right: 0 }
                  }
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
                    <TableCell key={column.key} className={colClass(column)} style={pinStyle(column)}>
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
                  className={mergeClasses(styles.bodyRow, props.onRowClick && styles.row)}
                  onClick={props.onRowClick ? () => props.onRowClick?.(row) : undefined}
                  onKeyDown={(event) => onRowKey(event, row)}
                  tabIndex={props.onRowClick ? 0 : undefined}
                >
                  {columns.map((column) => (
                    <TableCell
                      key={column.key}
                      className={colClass(column)}
                      style={pinStyle(column)}
                      {...(pinned(column) ? { 'data-pinned': '' } : {})}
                    >
                      {column.wrap ? (
                        <TableCellLayout main={{ className: styles.wrappedText }}>{column.render(row)}</TableCellLayout>
                      ) : (
                        <TableCellLayout
                          truncate
                          main={{ className: styles.shortenedText, ...(keepsWhole(column) ? { [WHOLE]: '' } : {}) }}
                        >
                          {column.render(row)}
                        </TableCellLayout>
                      )}
                    </TableCell>
                  ))}
                  {props.rowActions && (
                    <TableCell
                      className={mergeClasses(styles.actionsCell, styles.pinned, !firstPinned && styles.pinnedEdge)}
                      style={{ right: 0 }}
                      data-pinned=""
                      onClick={(event) => event.stopPropagation()}
                    >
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
