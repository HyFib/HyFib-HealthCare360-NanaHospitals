import { describe, expect, it } from 'vitest';
import type { RosterConflictDto, RosterEntryDto } from './api';
import {
  cellKey,
  cellSeverity,
  cellsFromEntries,
  conflictNote,
  conflictsByCell,
  conflictsTitle,
  coverage,
  diffRoster,
  entryIdsByCell,
  MIN_ROSTER_OVERRIDE_REASON,
  needsOverrideReason,
  noteCell,
  paint,
  replacedEntries,
  ROSTER_REGISTRATION_LAPSED,
  rosterChanges,
  sameItems,
  type CellItem,
} from './roster';

const MOR: CellItem = { shiftId: 'mor', isWeekOff: false, notes: null };
const EVE: CellItem = { shiftId: 'eve', isWeekOff: false, notes: null };
const OFF: CellItem = { shiftId: null, isWeekOff: true, notes: null };

function entry(
  id: string,
  employeeId: string,
  date: string,
  shiftId: string | null,
  startTime: string | null,
): RosterEntryDto {
  return {
    id,
    employeeId,
    employeeCode: 'E',
    employeeName: 'Name',
    date,
    shiftId,
    shiftCode: shiftId?.toUpperCase() ?? null,
    shiftName: null,
    color: null,
    startTime,
    endTime: null,
    isWeekOff: shiftId === null,
    notes: null,
    version: Number(id) * 100,
  };
}

describe('roster cells', () => {
  it('groups saved entries by employee and day in shift order', () => {
    const entries = [
      entry('2', 'a', '2026-09-21', 'eve', '14:00:00'),
      entry('1', 'a', '2026-09-21', 'mor', '07:00:00'),
      entry('3', 'b', '2026-09-21', null, null),
    ];
    const cells = cellsFromEntries(entries);
    expect(cells[cellKey('a', '2026-09-21')]?.map((c) => c.shiftId)).toEqual(['mor', 'eve']);
    expect(cells[cellKey('b', '2026-09-21')]?.[0]?.isWeekOff).toBe(true);
    expect(entryIdsByCell(entries)[cellKey('a', '2026-09-21')]).toEqual(['2', '1']);
  });

  it('sends the entries a save replaces, with the versions the grid showed (REL-04)', () => {
    const entries = [
      entry('2', 'a', '2026-09-21', 'eve', '14:00:00'),
      entry('1', 'a', '2026-09-21', 'mor', '07:00:00'),
      entry('3', 'b', '2026-09-21', null, null),
      entry('4', 'a', '2026-09-22', 'mor', '07:00:00'),
    ];
    expect(replacedEntries(entries, [cellKey('a', '2026-09-21')])).toEqual([
      { id: '2', version: 200 },
      { id: '1', version: 100 },
    ]);
    expect(replacedEntries(entries, [])).toEqual([]);
  });

  it('saves on the entries as the planner first saw each cell, not as the roster was read since (REL-04)', () => {
    const monday = cellKey('a', '2026-09-21');
    const tuesday = cellKey('a', '2026-09-22');
    const before = [entry('1', 'a', '2026-09-21', 'mor', '07:00:00'), entry('4', 'a', '2026-09-22', 'mor', '07:00:00')];
    // The planner paints Monday evening and clears Tuesday…
    let seen = noteCell({}, before, monday);
    seen = noteCell(seen, before, tuesday);
    const draft = { [monday]: [EVE], [tuesday]: [] };
    // …and the roster is read again: someone else changed Monday meanwhile (entry 5 replaced entry 1).
    const after = [entry('5', 'a', '2026-09-21', null, null), before[1]!];
    seen = noteCell(noteCell(seen, after, monday), after, tuesday);

    const changes = rosterChanges(seen, draft);

    expect(changes.changedKeys).toEqual([monday, tuesday]);
    expect(changes.assignments).toEqual([
      { employeeId: 'a', date: '2026-09-21', shiftId: 'eve', isWeekOff: false, notes: null },
    ]);
    // Monday replaces what the planner saw, entry 1 at version 100, which the server refuses: entry 5 is there now.
    expect(changes.replacing).toEqual([
      { id: '1', version: 100 },
      { id: '4', version: 400 },
    ]);
    expect(changes.deleteIds).toEqual(['4']);
  });

  it('sees no change in a cell painted back to what the planner first saw there', () => {
    const monday = cellKey('a', '2026-09-21');
    const seen = noteCell({}, [entry('1', 'a', '2026-09-21', 'mor', '07:00:00')], monday);

    const changes = rosterChanges(seen, { [monday]: [MOR] });

    expect(changes.changedKeys).toEqual([]);
    expect(changes.replacing).toEqual([]);
    expect(changes.deleteIds).toEqual([]);
  });

  it('compares duties regardless of order', () => {
    expect(sameItems([MOR, EVE], [EVE, MOR])).toBe(true);
    expect(sameItems([MOR], [EVE])).toBe(false);
    expect(sameItems([], [])).toBe(true);
  });

  it('paints shifts, week offs and double duties', () => {
    expect(paint([], { kind: 'shift', shiftId: 'mor' })).toEqual([MOR]);
    expect(paint([EVE], { kind: 'shift', shiftId: 'mor' })).toEqual([MOR]);
    expect(paint([MOR], { kind: 'shift', shiftId: 'eve' }, true)).toEqual([MOR, EVE]);
    expect(paint([MOR], { kind: 'shift', shiftId: 'mor' }, true)).toEqual([MOR]);
    expect(paint([OFF], { kind: 'shift', shiftId: 'mor' }, true)).toEqual([MOR]);
    expect(paint([MOR, EVE], { kind: 'weekOff' })).toEqual([OFF]);
    expect(paint([MOR], { kind: 'clear' })).toEqual([]);
  });
});

describe('saving the roster', () => {
  it('sends only changed cells and deletes emptied ones', () => {
    const saved = { [cellKey('a', '2026-09-21')]: [MOR], [cellKey('b', '2026-09-21')]: [EVE] };
    const draft = {
      [cellKey('a', '2026-09-21')]: [MOR], // unchanged
      [cellKey('b', '2026-09-21')]: [], // cleared
      [cellKey('c', '2026-09-22')]: [MOR, EVE], // new double duty
      [cellKey('d', '2026-09-22')]: [], // empty before and after
    };
    const diff = diffRoster(saved, draft);
    expect(diff.changedKeys).toEqual([cellKey('b', '2026-09-21'), cellKey('c', '2026-09-22')]);
    expect(diff.clearedKeys).toEqual([cellKey('b', '2026-09-21')]);
    expect(diff.assignments).toEqual([
      { employeeId: 'c', date: '2026-09-22', shiftId: 'mor', isWeekOff: false, notes: null },
      { employeeId: 'c', date: '2026-09-22', shiftId: 'eve', isWeekOff: false, notes: null },
    ]);
  });

  it('maps conflicts to cells and counts coverage per day', () => {
    const byCell = conflictsByCell([
      {
        employeeId: 'a',
        employeeName: 'A',
        date: '2026-09-21',
        kind: 'OnLeave',
        severity: 'Warning',
        message: 'On leave',
      },
    ]);
    expect(byCell[cellKey('a', '2026-09-21')]).toHaveLength(1);
    const counts = coverage(
      {
        [cellKey('a', '2026-09-21')]: [MOR],
        [cellKey('b', '2026-09-21')]: [MOR, EVE],
        [cellKey('c', '2026-09-21')]: [OFF],
      },
      ['2026-09-21', '2026-09-22'],
    );
    expect(counts['2026-09-21']).toEqual({ mor: 2, eve: 1, off: 1 });
    expect(counts['2026-09-22']).toEqual({});
  });
});

describe('a lapsed council registration', () => {
  const conflict = (severity: RosterConflictDto['severity'], kind: RosterConflictDto['kind']): RosterConflictDto => ({
    employeeId: 'a',
    employeeName: 'Revathi Raman',
    date: '2026-11-23',
    kind,
    severity,
    message: 'message',
  });
  const lapsed = conflict('Override', 'RegistrationLapsed');
  const shortRest = conflict('Warning', 'InsufficientRest');
  const clash = conflict('Error', 'OverlappingShifts');

  it("needs the planner's reason, as the server refuses it without one", () => {
    expect(ROSTER_REGISTRATION_LAPSED).toBe('roster.registration_lapsed');
    expect(MIN_ROSTER_OVERRIDE_REASON).toBe(10);
    expect(needsOverrideReason([shortRest, lapsed])).toBe(true);
    expect(needsOverrideReason([shortRest, clash])).toBe(false);
    expect(conflictNote(lapsed)).toBe(' (needs your reason)');
    expect(conflictNote(shortRest)).toBe(' (warning)');
    expect(conflictNote(clash)).toBe('');
  });

  it('marks the cell as a stop, as a clash is, and says what to do over the list', () => {
    expect(cellSeverity([lapsed])).toBe('error');
    expect(cellSeverity([shortRest])).toBe('warning');
    expect(cellSeverity([])).toBeNull();
    expect(conflictsTitle([lapsed, shortRest])).toContain('your reason');
    expect(conflictsTitle([lapsed, clash])).toBe('1 clash(es) must be fixed before saving');
    expect(conflictsTitle([shortRest])).toBe('Warnings: you can save after confirming');
  });
});
