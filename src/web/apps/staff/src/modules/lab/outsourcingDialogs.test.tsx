import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import type * as Ui from '@hc360/ui';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import type { ReactNode } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { ReceiveReportDialog } from './ReceiveReportDialog';
import { SendOutDialog } from './SendOutDialog';

// The server, the permissions and the toasts are outside the test: what is tested is how the dialog names the patient.
vi.mock('@/lib/permissions', () => ({ usePermission: () => true }));
vi.mock('@/lib/api', () => ({ api: { get: vi.fn(() => new Promise(() => {})) } }));
const notify = vi.hoisted(() => ({ success: vi.fn(), warning: vi.fn(), error: vi.fn(), info: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));

function wrap(children: ReactNode) {
  return render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <FluentProvider theme={webLightTheme}>{children}</FluentProvider>
    </QueryClientProvider>,
  );
}

// A restricted patient's name reaches the department lists as "Restricted patient" (EHR-07): the dialogs opened from them
// show the UHID beside it, so the outside report, and the sample sent, are checked against the patient by UHID.
describe('the outsourcing dialogs name the patient by UHID too', () => {
  it('shows the UHID when receiving an outside report', () => {
    wrap(
      <ReceiveReportDialog
        target={{
          itemId: 'i1',
          testName: 'Vitamin D, 25-hydroxy',
          patientId: 'p1',
          patientName: 'Restricted patient',
          uhid: 'NH26000188',
          referralLabName: 'Metro Reference Lab',
        }}
        onClose={() => {}}
      />,
    );
    expect(screen.getByText(/Restricted patient/)).toHaveTextContent('UHID NH26000188');
  });

  it('shows the UHID when sending a sample out', () => {
    wrap(
      <SendOutDialog
        target={{
          itemId: 'i1',
          testName: 'Vitamin D, 25-hydroxy',
          patientName: 'Restricted patient',
          uhid: 'NH26000188',
          barcode: '1000012342',
        }}
        onClose={() => {}}
      />,
    );
    expect(screen.getByText(/Restricted patient/)).toHaveTextContent('UHID NH26000188');
  });
});
