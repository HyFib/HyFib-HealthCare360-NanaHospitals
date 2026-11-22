import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { expectNoAxeViolations } from '@hc360/ui/testing';
import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import type { OpenOrderLine } from './api';
import { OpenOrdersNotice } from './OpenOrdersNotice';

const ORDERS: OpenOrderLine[] = [
  {
    orderId: '0192a000-0000-7000-8000-00000000b001',
    orderNumber: 'PO2600142',
    itemId: '0192a000-0000-7000-8000-00000000c001',
    itemName: 'Paracetamol 500 mg tablet',
    pendingQuantity: 100,
    netCost: 45,
  },
  {
    orderId: '0192a000-0000-7000-8000-00000000b002',
    orderNumber: 'PO2600150',
    itemId: '0192a000-0000-7000-8000-00000000c001',
    itemName: 'Paracetamol 500 mg tablet',
    pendingQuantity: 20,
    netCost: 90.9091,
  },
];

describe('the notice on a receipt with no purchase order', () => {
  it("names the vendor's open orders for the same items with their unit cost", async () => {
    render(
      <FluentProvider theme={webLightTheme}>
        <OpenOrdersNotice orders={ORDERS} />
      </FluentProvider>,
    );

    expect(screen.getByText('This vendor has orders open for these items')).toBeInTheDocument();
    expect(screen.getByText(/PO2600142: Paracetamol 500 mg tablet at ₹45 a unit/)).toBeInTheDocument();
    expect(screen.getByText(/PO2600150: Paracetamol 500 mg tablet at ₹90.9091 a unit/)).toBeInTheDocument();
    await expectNoAxeViolations();
  });

  it('says nothing when there are none', () => {
    const { container } = render(
      <FluentProvider theme={webLightTheme}>
        <OpenOrdersNotice orders={[]} />
      </FluentProvider>,
    );
    expect(container.querySelector('[role="group"], [role="alert"]')).toBeNull();
    expect(screen.queryByText(/orders open/)).not.toBeInTheDocument();
  });
});
