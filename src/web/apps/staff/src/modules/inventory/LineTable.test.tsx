import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { LineTable, type LineColumn } from './LineTable';
import { lineTableMinWidth } from './lineTableWidth';

interface Line {
  id: string;
  name: string;
}

const cell = (row: Line) => row.name;

/**
 * A purchase order's lines as the order form lays them out: only the item has no width of its own, so it alone takes
 * what the inputs leave (PC check of 21 Dec 2026, 1280 px window).
 */
const ORDER_COLUMNS: LineColumn<Line>[] = [
  { key: 'item', header: 'Item', minWidth: 160, render: cell },
  { key: 'qty', header: 'Qty', width: 80, render: cell },
  { key: 'free', header: 'Free', width: 80, priority: 'low', render: cell },
  { key: 'rate', header: 'Rate', width: 110, render: cell },
  { key: 'disc', header: 'Disc. %', width: 80, priority: 'low', render: cell },
  { key: 'gst', header: 'GST', width: 130, render: cell },
  { key: 'amount', header: 'Amount', align: 'end', width: 130, render: cell },
  { key: 'remove', header: '', width: 44, render: cell },
];

describe('the width a line table keeps', () => {
  it("keeps the item's room beside the inputs, with every cell's padding", () => {
    // 160 + 80 + 80 + 110 + 80 + 130 + 130 + 44, and 16 px of padding in each of the 8 cells: under the 970 px or so
    // the lines have at a 1280 px window, with the totals under them.
    expect(lineTableMinWidth(ORDER_COLUMNS)).toBe(942);
  });

  it('leaves out the free quantity and the discount on a tablet, where they are hidden', () => {
    expect(lineTableMinWidth(ORDER_COLUMNS, true)).toBe(942 - (80 + 16) - (80 + 16));
  });

  it('gives every flexible column the largest flexible minimum, since they share the room equally', () => {
    const columns = [{ minWidth: 200 }, { minWidth: 120 }, { width: 100 }];
    expect(lineTableMinWidth(columns)).toBe(200 + 16 + 200 + 16 + 100 + 16);
  });

  it('gives a flexible column without a minimum, or a width in percent, no fixed room', () => {
    const columns = [{ width: undefined }, { width: '30%' }, { width: 120, minWidth: 999 }];
    expect(lineTableMinWidth(columns)).toBe(16 + 16 + 120 + 16);
  });
});

describe('LineTable', () => {
  it('scrolls sideways rather than squeezing the item name under the quantity', () => {
    render(
      <FluentProvider theme={webLightTheme}>
        <LineTable
          ariaLabel="Order lines"
          rows={[{ id: '1', name: 'Paracetamol 650 mg Tablet' }]}
          getRowId={(row) => row.id}
          columns={ORDER_COLUMNS}
        />
      </FluentProvider>,
    );

    const table = screen.getByRole('table', { name: 'Order lines' });
    expect(table.style.getPropertyValue('--line-table-min')).toBe('942px');
    expect(table.style.getPropertyValue('--line-table-min-narrow')).toBe('750px');
  });
});
