/** Pure roster-grid logic (painting cells, working out what to save or delete, day coverage). */
import type { RosterAssignmentInput, RosterConflictDto, RosterEntryDto, RosterEntryVersion } from './api';

/** One duty in a cell: a shift or a week off. Two shifts in one cell are a double duty. */
export interface CellItem {
  shiftId: string | null;
  isWeekOff: boolean;
  notes: string | null;
}

/** Cells keyed by `employeeId|date`. */
export type Cells = Record<string, CellItem[]>;

export type Brush = { kind: 'shift'; shiftId: string } | { kind: 'weekOff' } | { kind: 'clear' };

/** At most this many duties in one cell (a double duty plus one more is already exceptional). */
export const MAX_DUTIES_PER_DAY = 3;

export function cellKey(employeeId: string, date: string): string {
  return `${employeeId}|${date}`;
}

export function splitCellKey(key: string): { employeeId: string; date: string } {
  const [employeeId = '', date = ''] = key.split('|');
  return { employeeId, date };
}

/** Groups saved roster entries by cell, shifts in start-time order. */
export function cellsFromEntries(entries: RosterEntryDto[]): Cells {
  const sorted = [...entries].sort((a, b) => (a.startTime ?? '99').localeCompare(b.startTime ?? '99'));
  const cells: Cells = {};
  for (const entry of sorted) {
    const key = cellKey(entry.employeeId, entry.date);
    (cells[key] ??= []).push({ shiftId: entry.shiftId, isWeekOff: entry.isWeekOff, notes: entry.notes });
  }
  return cells;
}

/** Saved entry ids per cell (needed to delete a cell the planner cleared). */
export function entryIdsByCell(entries: RosterEntryDto[]): Record<string, string[]> {
  const ids: Record<string, string[]> = {};
  for (const entry of entries) {
    (ids[cellKey(entry.employeeId, entry.date)] ??= []).push(entry.id);
  }
  return ids;
}

/** The saved entries in the cells a save changes, as the grid showed them: the server refuses to replace others. */
export function replacedEntries(entries: RosterEntryDto[], keys: string[]): RosterEntryVersion[] {
  const changed = new Set(keys);
  return entries
    .filter((entry) => changed.has(cellKey(entry.employeeId, entry.date)))
    .map((entry) => ({ id: entry.id, version: entry.version }));
}

/** The saved entries of each cell the planner has changed, as they were when the planner first changed it. */
export type SeenCells = Record<string, RosterEntryDto[]>;

/**
 * Notes a cell's saved entries the first time the planner changes it. The roster read again later does not move them,
 * so a save replaces only what the planner saw there, and is refused if someone else changed the cell since (REL-04).
 */
export function noteCell(seen: SeenCells, entries: RosterEntryDto[], key: string): SeenCells {
  if (key in seen) {
    return seen;
  }
  return { ...seen, [key]: entries.filter((entry) => cellKey(entry.employeeId, entry.date) === key) };
}

export interface RosterChanges extends RosterDiff {
  /** The entries in the changed cells as the planner first saw them, with the versions seen then. */
  replacing: RosterEntryVersion[];
  /** The entries of the cells the planner cleared, as first seen. */
  deleteIds: string[];
}

/** What saving the planner's edits sends, worked out against the cells as the planner first saw them. */
export function rosterChanges(seen: SeenCells, draft: Cells): RosterChanges {
  const entries = Object.values(seen).flat();
  const diff = diffRoster(cellsFromEntries(entries), draft);
  const ids = entryIdsByCell(entries);
  return {
    ...diff,
    replacing: replacedEntries(entries, diff.changedKeys),
    deleteIds: diff.clearedKeys.flatMap((key) => ids[key] ?? []),
  };
}

function itemKey(item: CellItem): string {
  return item.isWeekOff ? 'off' : `shift:${item.shiftId ?? ''}`;
}

/** Same duties in a cell, ignoring order and notes. */
export function sameItems(a: CellItem[], b: CellItem[]): boolean {
  if (a.length !== b.length) {
    return false;
  }
  const left = a.map(itemKey).sort();
  const right = b.map(itemKey).sort();
  return left.every((key, index) => key === right[index]);
}

/**
 * Applies the selected brush to a cell. A shift replaces what is there, or with `append` (Shift+click) is added as a
 * double duty. A week off always stands alone.
 */
export function paint(current: CellItem[], brush: Brush, append = false): CellItem[] {
  switch (brush.kind) {
    case 'clear':
      return [];
    case 'weekOff':
      return [{ shiftId: null, isWeekOff: true, notes: null }];
    case 'shift': {
      const item: CellItem = { shiftId: brush.shiftId, isWeekOff: false, notes: null };
      const shifts = current.filter((existing) => !existing.isWeekOff);
      if (append && shifts.length > 0) {
        if (shifts.some((existing) => existing.shiftId === brush.shiftId) || shifts.length >= MAX_DUTIES_PER_DAY) {
          return shifts;
        }
        return [...shifts, item];
      }
      if (shifts.length === 1 && current.length === 1 && shifts[0]?.shiftId === brush.shiftId) {
        return current;
      }
      return [item];
    }
  }
}

export interface RosterDiff {
  /** Cells to send to PUT /roster (they replace whatever is saved for those employee-days). */
  assignments: RosterAssignmentInput[];
  /** Cells emptied by the planner: their saved entries are deleted. */
  clearedKeys: string[];
  changedKeys: string[];
}

/** Compares the planner's edits with the saved roster. */
export function diffRoster(saved: Cells, draft: Cells): RosterDiff {
  const assignments: RosterAssignmentInput[] = [];
  const clearedKeys: string[] = [];
  const changedKeys: string[] = [];
  for (const [key, items] of Object.entries(draft)) {
    const before = saved[key] ?? [];
    if (sameItems(before, items)) {
      continue;
    }
    changedKeys.push(key);
    const { employeeId, date } = splitCellKey(key);
    if (items.length === 0) {
      if (before.length > 0) {
        clearedKeys.push(key);
      }
      continue;
    }
    for (const item of items) {
      assignments.push({
        employeeId,
        date,
        shiftId: item.isWeekOff ? null : item.shiftId,
        isWeekOff: item.isWeekOff,
        notes: item.notes,
      });
    }
  }
  return { assignments, clearedKeys, changedKeys };
}

/** The refusal of a save that puts someone on a shift on a day their council registration has lapsed, with no reason. */
export const ROSTER_REGISTRATION_LAPSED = 'roster.registration_lapsed';

/** The fewest characters the planner's reason for rostering someone whose registration has lapsed may have (server rule). */
export const MIN_ROSTER_OVERRIDE_REASON = 10;

/**
 * Whether the conflicts include a shift on a day someone's medical or nursing council registration has lapsed: the
 * roster saves only with the planner's reason for rostering them anyway.
 */
export function needsOverrideReason(conflicts: readonly RosterConflictDto[]): boolean {
  return conflicts.some((c) => c.severity === 'Override');
}

/** How the grid marks a cell with these conflicts: a clash or a lapsed registration stops the save, a warning asks. */
export function cellSeverity(conflicts: readonly RosterConflictDto[]): 'error' | 'warning' | null {
  if (conflicts.some((c) => c.severity === 'Error' || c.severity === 'Override')) {
    return 'error';
  }
  return conflicts.length > 0 ? 'warning' : null;
}

/** The heading over the conflicts found, saying what the planner has to do before the roster saves. */
export function conflictsTitle(conflicts: readonly RosterConflictDto[]): string {
  const errors = conflicts.filter((c) => c.severity === 'Error').length;
  if (errors > 0) {
    return `${errors} clash(es) must be fixed before saving`;
  }
  if (needsOverrideReason(conflicts)) {
    return 'A council registration has lapsed: the roster saves only with your reason for rostering them anyway';
  }
  return 'Warnings: you can save after confirming';
}

/** What a conflict in a list asks of the planner, after its message ("" for a clash, which is fixed instead). */
export function conflictNote(conflict: RosterConflictDto): string {
  switch (conflict.severity) {
    case 'Warning':
      return ' (warning)';
    case 'Override':
      return ' (needs your reason)';
    default:
      return '';
  }
}

export function conflictsByCell(conflicts: RosterConflictDto[]): Record<string, RosterConflictDto[]> {
  const byCell: Record<string, RosterConflictDto[]> = {};
  for (const conflict of conflicts) {
    (byCell[cellKey(conflict.employeeId, conflict.date)] ??= []).push(conflict);
  }
  return byCell;
}

/** Staff on each shift per day (and week offs under the key "off"), for the coverage row under the grid. */
export function coverage(cells: Cells, dates: string[]): Record<string, Record<string, number>> {
  const result: Record<string, Record<string, number>> = Object.fromEntries(dates.map((date) => [date, {}]));
  for (const [key, items] of Object.entries(cells)) {
    const { date } = splitCellKey(key);
    const day = result[date];
    if (!day) {
      continue;
    }
    for (const item of items) {
      const bucket = item.isWeekOff ? 'off' : (item.shiftId ?? 'unknown');
      day[bucket] = (day[bucket] ?? 0) + 1;
    }
  }
  return result;
}

/** Merges the saved roster with the planner's edits (edits win). */
export function mergeCells(saved: Cells, draft: Cells): Cells {
  return { ...saved, ...draft };
}
