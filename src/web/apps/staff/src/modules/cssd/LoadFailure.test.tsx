import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeAll, describe, expect, it, vi } from 'vitest';
import type { LoadDto } from './api';
import { LoadFailureBanner } from './LoadFailure';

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

function failed(overrides: Partial<LoadDto>): LoadDto {
  return {
    id: 'l1',
    cycleNumber: 'NHCS26000501',
    sterilizerName: 'Autoclave 1',
    status: 'Failed',
    releasedAt: null,
    failureReason: 'Biological indicator failed.',
    packs: [],
    recalledByLoadId: null,
    recalledByCycleNumber: null,
    loadsRecalledInLookBack: 0,
    ...overrides,
  } as unknown as LoadDto;
}

function renderBanner(load: LoadDto, onOpenLoad = vi.fn()) {
  render(
    <FluentProvider theme={webLightTheme}>
      <LoadFailureBanner load={load} onOpenLoad={onOpenLoad} />
    </FluentProvider>,
  );
  return onOpenLoad;
}

describe('LoadFailureBanner', () => {
  it('shows the recall a failed empty BI test cycle made in its look-back, though it was never released itself', () => {
    renderBanner(failed({ loadsRecalledInLookBack: 3 }));

    expect(screen.getByText('Recall: the biological indicator of this BI test cycle failed')).toBeInTheDocument();
    expect(
      screen.getByText(
        /3 other loads run on Autoclave 1 since its last passing biological indicator were recalled or failed with it\./,
      ),
    ).toBeInTheDocument();
    expect(screen.queryByText(/never released: send them back/)).not.toBeInTheDocument();
  });

  it('says a released load whose BI failed is recalled and every issue flagged', () => {
    renderBanner(failed({ releasedAt: '2026-11-19T04:00:00Z', packs: [{ id: 'p1' }] as LoadDto['packs'] }));

    expect(screen.getByText('Recall: this load failed after release')).toBeInTheDocument();
    expect(screen.getByText(/Every issue of this load has been flagged\./)).toBeInTheDocument();
  });

  it('names and opens the load whose look-back recalled this one', async () => {
    const onOpenLoad = renderBanner(
      failed({
        releasedAt: '2026-11-18T04:00:00Z',
        packs: [{ id: 'p1' }] as LoadDto['packs'],
        recalledByLoadId: 'f1',
        recalledByCycleNumber: 'NHCS26000499',
        failureReason: 'Look-back: the biological indicator of load NHCS26000499 on this sterilizer failed.',
      }),
    );

    expect(screen.getByText('Recall: in the look-back of load NHCS26000499')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Open load NHCS26000499' }));
    expect(onOpenLoad).toHaveBeenCalledWith('f1');
  });

  it('sends the packs of a load that failed before release back for reprocessing, with no recall', () => {
    renderBanner(failed({ failureReason: 'Chemical indicator failed.', packs: [{ id: 'p1' }] as LoadDto['packs'] }));

    expect(screen.getByText('Load failed')).toBeInTheDocument();
    expect(screen.getByText(/The packs were never released: send them back for reprocessing\./)).toBeInTheDocument();
    expect(screen.queryByText(/^Recall/)).not.toBeInTheDocument();
  });

  it('shows nothing for a load that has not failed', () => {
    renderBanner(failed({ status: 'Released' }));

    expect(screen.queryByText(/Recall|Load failed/)).not.toBeInTheDocument();
  });
});
