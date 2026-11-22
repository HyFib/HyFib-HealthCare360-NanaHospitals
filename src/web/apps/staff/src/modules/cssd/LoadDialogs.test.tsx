import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import type * as Ui from '@hc360/ui';
import { QueryClient, QueryClientProvider, queryOptions } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import type * as CssdApi from './api';
import type { InstrumentSetDto, LoadDto, SterilizerStatusDto } from './api';
import { CompleteLoadDialog, CreateLoadDialog } from './LoadDialogs';

// The server and the toasts are outside the test; what the dialogs show and send is what is tested.
const createLoad = vi.hoisted(() => vi.fn());
const completeLoad = vi.hoisted(() => vi.fn());
const answers = vi.hoisted(() => ({ sets: [] as unknown[], sterilizers: [] as unknown[] }));
vi.mock('./api', async (importOriginal) => {
  const actual = await importOriginal<typeof CssdApi>();
  return {
    ...actual,
    cssdApi: { ...actual.cssdApi, createLoad, completeLoad },
    cssdQueries: {
      ...actual.cssdQueries,
      sets: () =>
        queryOptions({ queryKey: ['cssd', 'sets', false], queryFn: () => answers.sets as InstrumentSetDto[] }),
      sterilizers: () =>
        queryOptions({
          queryKey: ['cssd', 'sterilizers'],
          queryFn: () => answers.sterilizers as SterilizerStatusDto[],
        }),
      washes: () =>
        queryOptions({
          queryKey: ['cssd', 'washes'],
          queryFn: () => ({ items: [], page: 1, pageSize: 50, totalCount: 0 }),
        }),
    },
  };
});
const notify = vi.hoisted(() => ({ success: vi.fn(), warning: vi.fn(), error: vi.fn(), info: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));

// Fluent's MessageBar measures itself; jsdom has no ResizeObserver.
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

const set = (id: string, name: string, isImplantSet: boolean): InstrumentSetDto => ({
  id,
  code: id.toUpperCase(),
  name,
  category: null,
  ownerDepartmentId: null,
  method: 'Steam',
  shelfLifeDays: 30,
  isActive: true,
  notes: null,
  items: [{ name: 'Item', quantity: 1 }],
  instrumentCount: 1,
  packsAvailable: 0,
  version: 1,
  isImplantSet,
});

const MAJOR = set('major', 'Major surgical tray', false);
const IMPLANTS = set('ortho', 'Orthopaedic implant set', true);

const sterilizer = (overrides: Partial<SterilizerStatusDto> = {}): SterilizerStatusDto => ({
  name: 'Autoclave 1',
  key: 'AUTOCLAVE1',
  method: 'Steam',
  lastLoadedAt: '2026-11-19T03:00:00Z',
  lastBiTest: null,
  biTestDue: false,
  outOfUse: null,
  biIntervalDays: 1,
  requalificationPasses: 1,
  biMaxIncubationHours: 48,
  ...overrides,
});

const created = { id: 'l1', cycleNumber: 'NHCS26000301', packs: [] } as unknown as LoadDto;

function renderDialog(ui: React.ReactElement) {
  render(
    <QueryClientProvider client={new QueryClient()}>
      <FluentProvider theme={webLightTheme}>{ui}</FluentProvider>
    </QueryClientProvider>,
  );
}

/** The sterilizer is typed, or picked from the ones its loads name (an input with a list is a combobox). */
async function chooseSterilizer(name: string) {
  const field = screen.getByRole('combobox', { name: /Sterilizer/ });
  await userEvent.clear(field);
  await userEvent.type(field, name);
}

describe('CreateLoadDialog', () => {
  beforeEach(() => {
    createLoad.mockReset();
    localStorage.clear();
    answers.sets = [MAJOR, IMPLANTS];
    answers.sterilizers = [sterilizer()];
  });

  it('makes a load with an implant set an implant load carrying a biological indicator, whatever is ticked', async () => {
    createLoad.mockResolvedValue(created);
    renderDialog(<CreateLoadDialog onCreated={vi.fn()} onClose={vi.fn()} />);
    await chooseSterilizer('Autoclave 1');
    await screen.findByRole('option', { name: /Orthopaedic implant set/ });
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Set 1' }), 'ortho');

    const implants = screen.getByRole('switch', { name: /Load contains implants: Orthopaedic implant set/ });
    expect(implants).toBeChecked();
    expect(implants).toBeDisabled();
    const bi = screen.getByRole('switch', { name: /Biological indicator in this load/ });
    expect(bi).toBeChecked();
    expect(bi).toBeDisabled();

    // No wash cycle is named for the set: optional, so it does not stop the load being created.
    await userEvent.click(screen.getByRole('button', { name: 'Create load (1 packs)' }));

    await waitFor(() => expect(createLoad).toHaveBeenCalledTimes(1));
    expect(createLoad.mock.calls[0]![0]).toMatchObject({
      sterilizerName: 'Autoclave 1',
      containsImplants: true,
      carriesBiologicalIndicator: true,
      packs: [{ instrumentSetId: 'ortho', quantity: 1, washCycleId: null }],
    });
  });

  it('warns when the sterilizer has had no BI test today and the load carries none', async () => {
    answers.sterilizers = [sterilizer({ biTestDue: true })];
    renderDialog(<CreateLoadDialog onCreated={vi.fn()} onClose={vi.fn()} />);
    await chooseSterilizer('autoclave-1');

    expect(await screen.findByText('No BI test on Autoclave 1 for this load')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('switch', { name: /Biological indicator in this load/ }));
    expect(screen.queryByText('No BI test on Autoclave 1 for this load')).not.toBeInTheDocument();
  });

  it('takes only an empty BI test cycle into a sterilizer no load has named yet, a new spelling of a name included', async () => {
    createLoad.mockResolvedValue(created);
    renderDialog(<CreateLoadDialog onCreated={vi.fn()} onClose={vi.fn()} />);
    await chooseSterilizer('Autoclave 01');

    expect(await screen.findByText('New sterilizer: Autoclave 01')).toBeInTheDocument();
    expect(screen.getByText(/check\s+the spelling of its name/)).toBeInTheDocument();
    const testCycle = screen.getByRole('switch', { name: /BI test cycle with no packs/ });
    expect(testCycle).toBeChecked();
    expect(testCycle).toBeDisabled();
    expect(screen.queryByText(/No BI test on/)).not.toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Create BI test cycle' }));

    await waitFor(() => expect(createLoad).toHaveBeenCalledTimes(1));
    expect(createLoad.mock.calls[0]![0]).toMatchObject({
      sterilizerName: 'Autoclave 01',
      packs: [],
      carriesBiologicalIndicator: true,
    });
  });

  it('takes only an empty BI test cycle into a sterilizer with no passed BI test cycle on record', async () => {
    answers.sterilizers = [
      sterilizer({
        outOfUse: {
          failedLoadId: null,
          failedCycleNumber: null,
          failedAt: null,
          passes: 0,
          passesNeeded: 1,
          message:
            'Autoclave 1 has no passed biological indicator test cycle on record. Only a BI test cycle (an empty chamber with a BI) may run in it until one passes.',
        },
      }),
    ];
    renderDialog(<CreateLoadDialog onCreated={vi.fn()} onClose={vi.fn()} />);
    await chooseSterilizer('Autoclave 1');

    expect(await screen.findByText('No passed BI test cycle on Autoclave 1')).toBeInTheDocument();
    const testCycle = screen.getByRole('switch', { name: /BI test cycle with no packs/ });
    expect(testCycle).toBeChecked();
    expect(testCycle).toBeDisabled();
  });

  it('takes only an empty BI test cycle into a sterilizer out of use after a failed BI', async () => {
    createLoad.mockResolvedValue(created);
    const message =
      'Autoclave 1 is out of use: the biological indicator of load NHCS26000299 failed. Only a BI test cycle (an empty chamber with a BI) may run in it until one passes.';
    answers.sterilizers = [
      sterilizer({
        outOfUse: {
          failedLoadId: 'f1',
          failedCycleNumber: 'NHCS26000299',
          failedAt: null,
          passes: 0,
          passesNeeded: 1,
          message,
        },
      }),
    ];
    renderDialog(<CreateLoadDialog onCreated={vi.fn()} onClose={vi.fn()} />);
    await chooseSterilizer('Autoclave 1');

    expect(await screen.findByText('Sterilizer out of use')).toBeInTheDocument();
    expect(screen.getByText(new RegExp('the biological indicator of load NHCS26000299 failed'))).toBeInTheDocument();
    const testCycle = screen.getByRole('switch', { name: /BI test cycle with no packs/ });
    expect(testCycle).toBeChecked();
    expect(testCycle).toBeDisabled();

    await userEvent.click(screen.getByRole('button', { name: 'Create BI test cycle' }));

    await waitFor(() => expect(createLoad).toHaveBeenCalledTimes(1));
    expect(createLoad.mock.calls[0]![0]).toMatchObject({
      packs: [],
      carriesBiologicalIndicator: true,
      containsImplants: false,
    });
  });
});

describe('CompleteLoadDialog', () => {
  const load = {
    id: 'l2',
    cycleNumber: 'NHCS26000302',
    method: 'Steam',
    containsImplants: true,
    carriesBiologicalIndicator: true,
    packs: [{ id: 'p1' }],
  } as unknown as LoadDto;

  beforeEach(() => completeLoad.mockReset());

  it('records the Class 5 integrator of the load, and a failed one fails the cycle', async () => {
    completeLoad.mockResolvedValue({ ...load, status: 'Failed', failureReason: 'Class 5 integrator failed.' });
    renderDialog(<CompleteLoadDialog load={load} onClose={vi.fn()} />);
    await userEvent.type(screen.getByRole('spinbutton', { name: /Exposure/ }), '4');
    await userEvent.click(screen.getByRole('radio', { name: 'Passed (colour changed)' }));
    await userEvent.click(screen.getByRole('radio', { name: 'Integrator failed' }));

    await userEvent.click(screen.getByRole('button', { name: 'Record as failed' }));

    await waitFor(() =>
      expect(completeLoad).toHaveBeenCalledWith('l2', {
        temperatureC: 134,
        pressureKpa: null,
        exposureMinutes: 4,
        chemicalIndicator: 'Pass',
        class5Integrator: 'Fail',
      }),
    );
  });
});
