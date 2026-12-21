import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  DataTable,
  endPinned,
  MIN_COLUMN_WIDTH,
  SHARED_TEXT_WIDTH,
  shareColumns,
  shareLevel,
  WholeText,
  type Column,
} from './DataTable';

interface Row {
  id: string;
  name: string;
  /** Natural widths of the row's buttons, in px. */
  buttons: number[];
}

const columns: Column<Row>[] = [{ key: 'name', header: 'Name', render: (row) => row.name }];

// jsdom does no layout: the fake gives each row's buttons their natural width, but only while they are measured at
// their natural width (max-content), and the cells their padding.
function fakeLayout() {
  const real = window.getComputedStyle.bind(window);
  return vi.spyOn(window, 'getComputedStyle').mockImplementation((element, pseudo) => {
    if (element instanceof HTMLElement && element.matches('[data-row-actions]')) {
      const natural = [...element.querySelectorAll('button')].reduce((sum, b) => sum + Number(b.dataset.width), 0);
      return { width: element.style.width === 'max-content' ? `${natural}px` : '999px' } as CSSStyleDeclaration;
    }
    if (element instanceof HTMLTableCellElement) {
      return { paddingLeft: '8px', paddingRight: '8px' } as CSSStyleDeclaration;
    }
    return real(element, pseudo);
  });
}

describe('DataTable row actions', () => {
  let container: HTMLDivElement;
  let root: Root;

  beforeEach(() => {
    (globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;
    container = document.createElement('div');
    document.body.append(container);
    root = createRoot(container);
  });

  afterEach(() => {
    act(() => root.unmount());
    container.remove();
    vi.restoreAllMocks();
  });

  const render = (rows: Row[]) =>
    act(() =>
      root.render(
        <DataTable
          ariaLabel="Patients"
          columns={columns}
          rows={rows}
          getRowId={(row) => row.id}
          rowActions={(row) =>
            row.buttons.map((width, index) => (
              <button key={index} type="button" data-width={width}>
                Action {index + 1}
              </button>
            ))
          }
        />,
      ),
    );

  const actionsHeader = () => container.querySelector<HTMLTableCellElement>('thead th[aria-label="Actions"]');

  it('makes the actions column as wide as the widest row of buttons, with the cell padding', () => {
    fakeLayout();

    render([
      { id: '1', name: 'Asha Devi', buttons: [60] },
      { id: '2', name: 'Ravi Shankar', buttons: [64.2, 82] },
    ]);

    expect(actionsHeader()?.style.width).toBe('163px');
    expect(actionsHeader()?.style.boxSizing).toBe('border-box');
    // Measured, the buttons go back to filling their cell.
    expect(container.querySelector<HTMLElement>('[data-row-actions]')?.style.width).toBe('');
  });

  it('narrows the column again when the widest buttons go', () => {
    fakeLayout();
    render([
      { id: '1', name: 'Asha Devi', buttons: [60] },
      { id: '2', name: 'Ravi Shankar', buttons: [64.2, 82] },
    ]);

    render([{ id: '1', name: 'Asha Devi', buttons: [60] }]);

    expect(actionsHeader()?.style.width).toBe('76px');
  });

  it('leaves the width alone when there is nothing to measure', () => {
    render([{ id: '1', name: 'Asha Devi', buttons: [60] }]);

    // Without layout every width is 0, as for a table that is not on screen.
    expect(actionsHeader()?.style.width).toBe('');
  });
});

describe('DataTable rows that open', () => {
  let container: HTMLDivElement;
  let root: Root;

  beforeEach(() => {
    (globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;
    container = document.createElement('div');
    document.body.append(container);
    root = createRoot(container);
  });

  afterEach(() => {
    act(() => root.unmount());
    container.remove();
  });

  const pressEnter = (element: Element) => {
    const event = new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true });
    act(() => {
      element.dispatchEvent(event);
    });
    return event;
  };

  it('opens a row on Enter only when the row itself has focus, not a button in it', () => {
    const onRowClick = vi.fn();
    act(() =>
      root.render(
        <DataTable
          ariaLabel="Patients"
          columns={columns}
          rows={[{ id: '1', name: 'Asha Devi', buttons: [] }]}
          getRowId={(row) => row.id}
          onRowClick={onRowClick}
          rowActions={() => <button type="button">More actions</button>}
        />,
      ),
    );
    const row = container.querySelector('tbody tr')!;

    // The button's own Enter (which opens its menu) still happens.
    expect(pressEnter(row.querySelector('button')!).defaultPrevented).toBe(false);
    expect(onRowClick).not.toHaveBeenCalled();

    pressEnter(row);
    expect(onRowClick).toHaveBeenCalledWith({ id: '1', name: 'Asha Devi', buttons: [] });
  });
});

describe('DataTable width', () => {
  let container: HTMLDivElement;
  let root: Root;

  beforeEach(() => {
    (globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;
    container = document.createElement('div');
    document.body.append(container);
    root = createRoot(container);
  });

  afterEach(() => {
    act(() => root.unmount());
    container.remove();
  });

  it('keeps a wide table in its own scroll box instead of widening the page around it', () => {
    act(() =>
      root.render(
        <DataTable
          ariaLabel="Backups"
          columns={[
            { key: 'started', header: 'Started', width: 900, render: (row: Row) => row.name },
            { key: 'file', header: 'File', width: 900, render: (row: Row) => row.name },
          ]}
          rows={[{ id: '1', name: 'Asha Devi', buttons: [] }]}
          getRowId={(row) => row.id}
        />,
      ),
    );

    // jsdom does no layout, so the rule that does it is checked. With overflow alone, the table's minimum width still
    // widens the section, the page and the window frame; a grid column that may shrink to nothing keeps it in the box.
    const box = getComputedStyle(container.querySelector('table')!.parentElement!);
    expect(box.overflowX).toBe('auto');
    expect(box.display).toBe('grid');
    // jsdom 31 writes the zero with its unit, as browsers do: minmax(0px, 1fr).
    expect(box.gridTemplateColumns).toMatch(/^minmax\(0(px)?, 1fr\)$/);
  });

  const renderColumns = (columns: Column<Row>[], buttons: number[] = []) =>
    act(() =>
      root.render(
        <DataTable
          ariaLabel="Patients"
          columns={columns}
          rows={[{ id: '1', name: 'Asha Devi', buttons }]}
          getRowId={(row) => row.id}
          rowActions={
            buttons.length > 0
              ? (row) =>
                  row.buttons.map((width, index) => (
                    <button key={index} type="button" data-width={width}>
                      Action {index + 1}
                    </button>
                  ))
              : undefined
          }
        />,
      ),
    );

  const minWidths = () => {
    const table = container.querySelector('table')!;
    return [
      table.style.getPropertyValue('--hc360-table-min-width'),
      table.style.getPropertyValue('--hc360-table-min-width-narrow'),
    ];
  };

  it('stops narrowing where a column would get less than its minimum width, with and without low-priority columns', () => {
    fakeLayout();
    renderColumns(
      [
        { key: 'uhid', header: 'UHID', width: 120, render: (row) => row.id },
        { key: 'name', header: 'Name', minWidth: 160, render: (row) => row.name },
        { key: 'reason', header: 'Reason', width: '20%', priority: 'low', render: (row) => row.name },
        { key: 'visit', header: 'Last visit', width: 100, priority: 'low', render: (row) => row.name },
      ],
      [60],
    );

    // 120 + 160 + 100 px, every cell's padding (4 × 16) and the actions (60 + 16): 520 px for the 80 % left besides
    // the reason's 20 %. On a tablet, without the reason and the last visit: 120 + 160 + 2 × 16 + 76.
    expect(minWidths()).toEqual(['650px', '388px']);
  });

  it('gives each column without a width the largest minimum, as they share the rest equally', () => {
    renderColumns([
      { key: 'name', header: 'Name', minWidth: 200, render: (row) => row.name },
      { key: 'reason', header: 'Reason', render: (row) => row.name },
      { key: 'status', header: 'Status', width: 112, render: (row) => row.name },
    ]);

    expect(minWidths()).toEqual(['560px', '560px']);
  });

  it('keeps a column without a width or a minimum at least MIN_COLUMN_WIDTH wide, so headings never overlap', () => {
    // The MLC register's columns with a width took 740 px of a 716 px table at a 1024 px window, and the patient, the
    // alleged cause, the police station and the doctor got nothing: their headings were drawn over each other.
    renderColumns([
      { key: 'number', header: 'MLC no.', width: 140, render: (row) => row.name },
      { key: 'patient', header: 'Patient', render: (row) => row.name },
      { key: 'station', header: 'Police station', render: (row) => row.name },
      { key: 'informed', header: 'Police informed', width: 600, render: (row) => row.name },
    ]);

    // 140 + 600 px, two columns of 64 px, every cell's padding (4 × 16).
    expect(MIN_COLUMN_WIDTH).toBe(64);
    expect(minWidths()).toEqual(['932px', '932px']);
  });

  it('lets the table narrow to nothing when every column has a width, or a minimum of 0', () => {
    renderColumns([
      { key: 'name', header: 'Name', width: '60%', render: (row) => row.name },
      { key: 'status', header: 'Status', width: 112, render: (row) => row.name },
    ]);
    expect(minWidths()).toEqual(['', '']);

    renderColumns([
      { key: 'name', header: 'Name', minWidth: 0, render: (row) => row.name },
      { key: 'status', header: 'Status', width: 112, render: (row) => row.name },
    ]);
    expect(minWidths()).toEqual(['', '']);
  });
});

describe('shareColumns', () => {
  const column = (key: string, more: Partial<Column<Row>> = {}): Column<Row> => ({
    key,
    header: key,
    render: (row) => row.name,
    ...more,
  });
  const find = (columns: Column<Row>[], key: string) => columns.find((c) => c.key === key)!;
  const given = (...keys: string[]) => new Set(keys);

  it('shares equally while every column fits its share', () => {
    expect(shareLevel([64, 90, 120], 600)).toBe(200);
    const shared = shareColumns(
      [column('a'), column('b', { minWidth: 90 }), column('c')],
      1000,
      undefined,
      new Set(),
      given('b'),
    );
    expect(shared.map((c) => c.width)).toEqual([undefined, undefined, undefined]);
  });

  it('gives a column that needs more than an equal share what it needs, and the others the rest', () => {
    // Room for the shared columns: 700 - 150 - 3 * 16 = 502. Equal would be 251; "cause" needs 300.
    const columns = [column('serial', { width: 150 }), column('cause', { minWidth: 300 }), column('name')];
    expect(shareLevel([300, SHARED_TEXT_WIDTH], 502)).toBe(202);
    const shared = shareColumns(columns, 700, undefined, new Set(), given('cause'));
    expect(find(shared, 'cause').width).toBe(300);
    expect(find(shared, 'name').width).toBeUndefined();
    expect(find(shared, 'serial').width).toBe(150);
  });

  it('never squeezes a column its screen gave no minimum below the width of a name or a UHID', () => {
    // A long heading ("Registration no.") needs 130; "Patient" needs only its heading, 64. Room 248 - 48 = 200.
    const columns = [column('registration', { minWidth: 130 }), column('patient'), column('cause')];
    const shared = shareColumns(columns, 248, undefined);
    expect(find(shared, 'registration').width).toBe(130);
    // Each keeps SHARED_TEXT_WIDTH as its minimum, and the table scrolls rather than cut a name.
    expect(find(shared, 'patient').minWidth).toBe(SHARED_TEXT_WIDTH);
    expect(find(shared, 'cause').minWidth).toBe(SHARED_TEXT_WIDTH);
    expect(SHARED_TEXT_WIDTH).toBeGreaterThanOrEqual(120);
  });

  it('gives a column of short values (a count, a date, "—") no more than its widest value', () => {
    // "Day" holds numbers up to 40 px wide and "Patient" names wider than SHARED_TEXT_WIDTH. Room 248 - 48 = 200.
    const columns = [column('day'), column('patient'), column('payer')];
    const natural = { day: 40, patient: 210, payer: 90 };
    const shared = shareColumns(columns, 248, undefined, new Set(), new Set(), natural);
    expect(find(shared, 'day').minWidth ?? find(shared, 'day').width).toBe(MIN_COLUMN_WIDTH);
    expect(find(shared, 'payer').minWidth ?? find(shared, 'payer').width).toBe(90);
    expect(find(shared, 'patient').minWidth ?? find(shared, 'patient').width).toBe(SHARED_TEXT_WIDTH);
  });

  it('keeps a minimum the screen gave, even below SHARED_TEXT_WIDTH', () => {
    const columns = [column('a', { minWidth: 120 }), column('b', { minWidth: 0 }), column('c', { minWidth: 90 })];
    expect(shareLevel([120, 0, 90], 200)).toBe(0);
    const shared = shareColumns(columns, 248, undefined, new Set(), given('a', 'b', 'c'));
    expect(find(shared, 'a').width).toBe(120);
    expect(find(shared, 'c').width).toBe(90);
    expect(find(shared, 'b').width).toBeUndefined();
    expect(MIN_COLUMN_WIDTH).toBe(64);
  });

  it('leaves columns as they are before the table is measured, and leaves hidden columns out', () => {
    const columns = [column('a', { minWidth: 300 }), column('b'), column('c', { minWidth: 400, priority: 'low' })];
    expect(shareColumns(columns, 0, undefined)).toBe(columns);
    const shared = shareColumns(columns, 500, undefined, new Set(['c']));
    expect(find(shared, 'a').width).toBe(300);
    expect(find(shared, 'c').width).toBeUndefined();
  });

  it('wraps text columns down to their widest word before the table scrolls, and keeps whole what must stay whole', () => {
    // Room 600 - 4 * 16 = 536. Needs: 120 each for the three text columns and 160 for the UHID: 520 fits.
    const columns = [
      column('name'),
      column('reason'),
      column('applied'),
      column('uhid', { fitContent: true, minWidth: 160 }),
    ];
    const natural = { name: 150, reason: 300, applied: 140, uhid: 160 };
    const shortest = { name: 70, reason: 90, applied: 80, uhid: 160 };
    const roomy = shareColumns(columns, 600, undefined, new Set(), given('uhid'), natural, shortest);
    expect(roomy.some((c) => c.wrap)).toBe(false);

    // Room 500 - 64 = 436: the needs (520) no longer fit. The three text columns share what the UHID leaves, each no
    // narrower than its widest word, and wrap; the UHID keeps its 160 and does not wrap.
    const tight = shareColumns(columns, 500, undefined, new Set(), given('uhid'), natural, shortest);
    expect(find(tight, 'uhid').width ?? find(tight, 'uhid').minWidth).toBe(160);
    expect(find(tight, 'uhid').wrap).toBeUndefined();
    for (const key of ['name', 'reason', 'applied']) {
      expect(find(tight, key).wrap).toBe(true);
      expect(find(tight, key).minWidth ?? find(tight, key).width).toBeLessThan(SHARED_TEXT_WIDTH);
    }
    expect(find(tight, 'reason').minWidth ?? find(tight, 'reason').width).toBeGreaterThanOrEqual(90);
  });

  it('does not wrap a column whose text cannot break narrower than its need', () => {
    // "error" holds a caption that never wraps, 200 px wide: wrapped at 120 it would run over the next column.
    const columns = [column('name'), column('error')];
    const natural = { name: 300, error: 200 };
    const shared = shareColumns(columns, 200, undefined, new Set(), new Set(), natural, { name: 80, error: 200 });
    expect(find(shared, 'error').wrap).toBeUndefined();
    expect(find(shared, 'error').minWidth ?? find(shared, 'error').width).toBe(SHARED_TEXT_WIDTH);
    expect(find(shared, 'name').wrap).toBe(true);
  });

  it('leaves a column it has not measured, or whose minimum the screen gave, as it was when the table is short of room', () => {
    const columns = [column('name'), column('reason', { minWidth: 120 })];
    const shared = shareColumns(columns, 200, undefined, new Set(), given('reason'), { name: 200, reason: 200 }, {});
    expect(shared.some((c) => c.wrap)).toBe(false);
    expect(find(shared, 'name').minWidth ?? find(shared, 'name').width).toBe(SHARED_TEXT_WIDTH);
  });

  it('counts the actions column and per-cent widths out of the room', () => {
    // 1000 * 0.8 - 3 * 16 - 100 = 652 for a and b: each would get 326, a needs 400.
    const columns = [column('pct', { width: '20%' }), column('a', { minWidth: 400 }), column('b')];
    expect(find(shareColumns(columns, 1000, 100), 'a').width).toBe(400);
    expect(find(shareColumns(columns, 1200, 100), 'a').width).toBeUndefined();
  });
});

describe('DataTable shortened text', () => {
  let container: HTMLDivElement;
  let root: Root;

  beforeEach(() => {
    (globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;
    container = document.createElement('div');
    document.body.append(container);
    root = createRoot(container);
  });

  afterEach(() => {
    act(() => root.unmount());
    container.remove();
    vi.restoreAllMocks();
  });

  // jsdom does no layout: a cell's text is "cut" when its row's name is long, as a 100 px cell would cut it.
  function fakeWidths() {
    const cut = (element: HTMLElement) =>
      element.classList.contains('fui-TableCellLayout__main') && (element.textContent ?? '').length > 12;
    vi.spyOn(HTMLElement.prototype, 'scrollWidth', 'get').mockImplementation(function (this: HTMLElement) {
      return cut(this) ? 240 : 100;
    });
    vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockImplementation(() => 100);
  }

  const render = (rows: Row[], extra: Partial<Column<Row>> = {}) =>
    act(() =>
      root.render(
        <DataTable
          ariaLabel="Patients"
          columns={[{ ...columns[0]!, ...extra }]}
          rows={rows}
          getRowId={(row) => row.id}
        />,
      ),
    );
  const mains = () => [...container.querySelectorAll<HTMLElement>('tbody .fui-TableCellLayout__main')];

  it('gives a cell whose text is cut its full text to read on pointing, and takes it away once it fits', () => {
    fakeWidths();
    render([
      { id: '1', name: 'Needs disinfection after HBsAg session', buttons: [] },
      { id: '2', name: 'Ready', buttons: [] },
    ]);
    expect(mains().map((main) => main.getAttribute('title'))).toEqual(['Needs disinfection after HBsAg session', null]);

    render([{ id: '1', name: 'Disinfected', buttons: [] }]);
    expect(mains()[0]!.getAttribute('title')).toBeNull();
  });

  it('marks a UHID and a column that must not be shortened, so that the column is measured for them', () => {
    act(() =>
      root.render(
        <DataTable
          ariaLabel="Patients"
          columns={[
            { key: 'name', header: 'Patient', render: (row) => <WholeText>{row.name}</WholeText> },
            { key: 'number', header: 'Registration no.', fitContent: true, render: (row) => row.id },
          ]}
          rows={[{ id: 'TNMC 45120', name: 'NH26000123', buttons: [] }]}
          getRowId={(row) => row.id}
        />,
      ),
    );
    expect(container.querySelector('tbody [data-whole]')?.textContent).toBe('NH26000123');
    expect(mains()[1]!.hasAttribute('data-whole')).toBe(true);
    expect(mains()[0]!.hasAttribute('data-whole')).toBe(false);
  });

  it('keeps Status and the row buttons in view at the right edge, Status beside the buttons', () => {
    act(() =>
      root.render(
        <DataTable
          ariaLabel="Patients"
          columns={[
            { key: 'name', header: 'Patient', render: (row) => row.name },
            { key: 'status', header: 'Status', width: 120, render: () => 'Open' },
            { key: 'state', header: 'Status', pin: false, render: () => 'x' },
          ]}
          rows={[{ id: '1', name: 'A', buttons: [] }]}
          getRowId={(row) => row.id}
          rowActions={() => <button type="button">Open</button>}
        />,
      ),
    );
    const heads = [...container.querySelectorAll<HTMLElement>('thead th')];
    // Status is shown last, after the column that followed it, so that nothing comes between it and the buttons.
    expect(heads.map((head) => head.textContent)).toEqual(['Patient', 'Status', 'Status', '']);
    expect(heads.map((head) => head.style.right)).toEqual(['', '', '0px', '0px']);
    expect(getComputedStyle(heads[2]!).position).toBe('sticky');
    expect(getComputedStyle(heads[1]!).position).not.toBe('sticky');
    expect(getComputedStyle(heads[3]!).position).toBe('sticky');
    expect(container.querySelector<HTMLTableRowElement>('tbody tr')?.cells[1]?.textContent).toBe('x');
  });

  it('shows the kept columns last, each group in its given order', () => {
    const column = (key: string, pin?: 'end' | false): Column<{ id: string }> => ({
      key,
      header: key,
      pin,
      render: () => key,
    });
    expect(
      endPinned([column('print', 'end'), column('name'), column('status'), column('due'), column('mlc', 'end')]).map(
        (c) => c.key,
      ),
    ).toEqual(['name', 'due', 'print', 'status', 'mlc']);
  });

  it('lets a wrapping column wrap its text instead of shortening it', () => {
    render([{ id: '1', name: 'Needs disinfection', buttons: [] }], { wrap: true });
    const main = mains()[0]!;
    expect(getComputedStyle(main).whiteSpace).not.toBe('nowrap');
  });
});
