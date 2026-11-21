import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import type * as Ui from '@hc360/ui';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import type * as CssdApi from './api';
import type { InstrumentSetDto } from './api';
import { SetDrawer } from './SetDrawer';

const updateSet = vi.hoisted(() => vi.fn());
vi.mock('./api', async (importOriginal) => {
  const actual = await importOriginal<typeof CssdApi>();
  return { ...actual, cssdApi: { ...actual.cssdApi, updateSet } };
});
vi.mock('@/lib/lookups', async (importOriginal) => ({
  ...(await importOriginal<object>()),
  useDepartments: () => ({ data: [] }),
}));
const notify = vi.hoisted(() => ({ success: vi.fn(), warning: vi.fn(), error: vi.fn(), info: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));

beforeAll(() => {
  vi.stubGlobal(
    'ResizeObserver',
    class {
      observe() {}
      unobserve() {}
      disconnect() {}
    },
  );
});

const implantSet: InstrumentSetDto = {
  id: 'ortho',
  code: 'ORTHO',
  name: 'Orthopaedic implant set',
  category: null,
  ownerDepartmentId: null,
  method: 'Steam',
  shelfLifeDays: 30,
  isActive: true,
  notes: null,
  items: [{ name: 'Plate', quantity: 2 }],
  instrumentCount: 2,
  packsAvailable: 0,
  version: 3,
  isImplantSet: true,
};

function renderDrawer(set: InstrumentSetDto) {
  render(
    <QueryClientProvider client={new QueryClient()}>
      <FluentProvider theme={webLightTheme}>
        <SetDrawer set={set} onClose={vi.fn()} />
      </FluentProvider>
    </QueryClientProvider>,
  );
}

describe('SetDrawer implant flag', () => {
  beforeEach(() => updateSet.mockReset());

  it('sends the flag as it is when it is not changed', async () => {
    updateSet.mockResolvedValue(undefined);
    renderDrawer(implantSet);
    expect(screen.queryByLabelText(/Reason for unmarking/)).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(updateSet).toHaveBeenCalledTimes(1));
    expect(updateSet.mock.calls[0]![1]).toMatchObject({ isImplantSet: true, implantUnmarkReason: null });
  });

  it('asks for a reason of at least 10 characters before unmarking an implant set, and sends it', async () => {
    updateSet.mockResolvedValue(undefined);
    renderDrawer(implantSet);
    await userEvent.click(screen.getByRole('switch', { name: /Implant set/ }));
    const reason = await screen.findByLabelText(/Reason for unmarking/);

    await userEvent.type(reason, 'too short');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText(/at least 10 characters/)).toBeInTheDocument();
    expect(updateSet).not.toHaveBeenCalled();

    await userEvent.type(reason, ' - set holds no implants any more');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(updateSet).toHaveBeenCalledTimes(1));
    expect(updateSet.mock.calls[0]![1]).toMatchObject({
      isImplantSet: false,
      implantUnmarkReason: 'too short - set holds no implants any more',
    });
  });
});
