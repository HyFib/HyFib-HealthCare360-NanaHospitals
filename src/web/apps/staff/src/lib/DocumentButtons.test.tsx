import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { dropFocusIfDisabled } from '@/test/busyButtons';
import { api } from './api';
import type { DocumentTemplateChoices } from './documentChoice';
import { DocumentButtons } from './DocumentButtons';
import { useServerDocuments } from './documents';

// The fetching, printing and toasts are tested in documents.test.ts; here only the buttons' behaviour.
vi.mock('./documents', () => ({ useServerDocuments: vi.fn() }));
vi.mock('./api', () => ({ api: { get: vi.fn() } }));

const print = { mutate: vi.fn(), isPending: false };
const downloadPdf = { mutate: vi.fn(), isPending: false };

function renderButtons(props: Partial<Parameters<typeof DocumentButtons>[0]> = {}) {
  const ui = () => (
    <FluentProvider theme={webLightTheme}>
      <DocumentButtons path="/api/v1/clinical/prescriptions/p1" {...props} />
    </FluentProvider>
  );
  const view = render(ui());
  // The hook is a stub: after changing isPending, render again to show it.
  return { ...view, update: () => view.rerender(ui()) };
}

describe('DocumentButtons', () => {
  beforeEach(() => {
    print.mutate.mockReset();
    downloadPdf.mutate.mockReset();
    print.isPending = false;
    downloadPdf.isPending = false;
    vi.mocked(useServerDocuments).mockReturnValue({ print, downloadPdf } as unknown as ReturnType<
      typeof useServerDocuments
    >);
  });

  it('prints the server document', async () => {
    renderButtons({ printLabel: 'Print (A5)' });

    await userEvent.click(screen.getByRole('button', { name: 'Print (A5)' }));

    expect(print.mutate).toHaveBeenCalledWith('/api/v1/clinical/prescriptions/p1');
    expect(downloadPdf.mutate).not.toHaveBeenCalled();
  });

  it('downloads the same document as a PDF', async () => {
    renderButtons();

    await userEvent.click(screen.getByRole('button', { name: 'Download PDF' }));

    expect(downloadPdf.mutate).toHaveBeenCalledWith('/api/v1/clinical/prescriptions/p1');
    expect(print.mutate).not.toHaveBeenCalled();
  });

  it('prints and downloads the document with its own query, such as what a provisional bill is for', async () => {
    renderButtons({ path: '/api/v1/billing/ip-accounts/a1/provisional-bill', query: { purpose: 'Enhancement' } });

    await userEvent.click(screen.getByRole('button', { name: 'Print' }));
    await userEvent.click(screen.getByRole('button', { name: 'Download PDF' }));

    const request = { path: '/api/v1/billing/ip-accounts/a1/provisional-bill', query: { purpose: 'Enhancement' } };
    expect(print.mutate).toHaveBeenCalledWith(request);
    expect(downloadPdf.mutate).toHaveBeenCalledWith(request);
  });

  it('can be switched off, for example while there are unsaved changes', () => {
    renderButtons({ printLabel: 'Print (A4)', disabled: true });

    expect(screen.getByRole('button', { name: 'Print (A4)' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Download PDF' })).toBeDisabled();
  });

  it('waits for a print before allowing another, without blocking the download', async () => {
    print.isPending = true;
    renderButtons();
    const printButton = screen.getByRole('button', { name: 'Print' });

    expect(printButton).toHaveAttribute('aria-disabled', 'true');
    printButton.focus();
    await userEvent.keyboard('{Enter}');
    expect(print.mutate).not.toHaveBeenCalled();
    expect(screen.getByRole('button', { name: 'Download PDF' })).not.toHaveAttribute('aria-disabled');
  });

  it('waits for a download before allowing another, without blocking printing', async () => {
    downloadPdf.isPending = true;
    renderButtons();
    const download = screen.getByRole('button', { name: 'Download PDF' });

    expect(download).toHaveAttribute('aria-disabled', 'true');
    download.focus();
    await userEvent.keyboard('{Enter}');
    expect(downloadPdf.mutate).not.toHaveBeenCalled();
    expect(screen.getByRole('button', { name: 'Print' })).not.toHaveAttribute('aria-disabled');
  });

  it.each([
    { name: 'Print', mutation: print },
    { name: 'Download PDF', mutation: downloadPdf },
  ])('keeps focus on $name while it waits, so keyboard users carry on from there', async ({ name, mutation }) => {
    const view = renderButtons();
    const button = screen.getByRole('button', { name });
    button.focus();
    await userEvent.keyboard('{Enter}');
    expect(mutation.mutate).toHaveBeenCalledTimes(1);

    mutation.isPending = true;
    view.update();
    dropFocusIfDisabled(button);

    expect(button).toHaveFocus();
    expect(button).toHaveAttribute('aria-disabled', 'true');

    mutation.isPending = false;
    view.update();

    expect(button).toHaveFocus();
    expect(button).not.toHaveAttribute('aria-disabled');
  });
});

// TPL-04: with the document's type, staff choose the template and the copy, where there is a choice to make.
describe('DocumentButtons with a choice of template and copy', () => {
  const BILL = '/api/v1/billing/bills/b1';

  const choices = (overrides: Partial<DocumentTemplateChoices>): DocumentTemplateChoices => ({
    documentType: 'bill.op',
    name: 'OP bills',
    variants: [{ id: 'v1', name: 'Standard', documentType: 'bill.op', isDefault: true, forThisFacility: false }],
    copies: [{ key: '1', label: 'Copy 1' }],
    registered: false,
    ...overrides,
  });

  function renderChoosing(answer: DocumentTemplateChoices) {
    vi.mocked(api.get).mockResolvedValue(answer);
    return render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <FluentProvider theme={webLightTheme}>
          <DocumentButtons path={BILL} documentType="bill.op" documentName="bill" />
        </FluentProvider>
      </QueryClientProvider>,
    );
  }

  beforeEach(() => {
    print.mutate.mockReset();
    downloadPdf.mutate.mockReset();
    vi.mocked(api.get).mockReset();
    vi.mocked(useServerDocuments).mockReturnValue({ print, downloadPdf } as unknown as ReturnType<
      typeof useServerDocuments
    >);
  });

  it('asks the server what the document may print with', async () => {
    renderChoosing(choices({}));

    await vi.waitFor(() => expect(api.get).toHaveBeenCalled());
    expect(vi.mocked(api.get).mock.calls[0]![0]).toBe('/api/v1/print/templates/bill.op');
  });

  it('offers no choice with one template and one copy, and prints with the usual ones', async () => {
    renderChoosing(choices({}));
    await vi.waitFor(() => expect(api.get).toHaveBeenCalled());

    await userEvent.click(screen.getByRole('button', { name: 'Print' }));

    expect(screen.queryByRole('combobox')).not.toBeInTheDocument();
    expect(print.mutate).toHaveBeenCalledWith({ path: BILL, choice: { template: undefined, copy: undefined } });
  });

  it('prints with the template chosen when two or more are in use', async () => {
    renderChoosing(
      choices({
        variants: [
          { id: 'v1', name: 'Standard', documentType: 'bill.op', isDefault: true, forThisFacility: false },
          { id: 'v2', name: 'Pre-printed', documentType: 'bill.op', isDefault: false, forThisFacility: true },
        ],
      }),
    );
    const picker = await screen.findByRole('combobox', { name: 'Template for the bill' });

    expect(screen.getByRole('option', { name: 'Standard (usual)' })).toBeInTheDocument();
    await userEvent.selectOptions(picker, 'Pre-printed');
    await userEvent.click(screen.getByRole('button', { name: 'Print' }));
    await userEvent.click(screen.getByRole('button', { name: 'Download PDF' }));

    expect(print.mutate).toHaveBeenCalledWith({ path: BILL, choice: { template: 'v2', copy: undefined } });
    expect(downloadPdf.mutate).toHaveBeenCalledWith({ path: BILL, choice: { template: 'v2', copy: undefined } });
  });

  it('prints the copy chosen, or every copy, of a document the law names copies for', async () => {
    renderChoosing(
      choices({
        copies: [
          { key: 'recipient', label: 'ORIGINAL FOR RECIPIENT' },
          { key: 'supplier', label: 'DUPLICATE FOR SUPPLIER' },
        ],
        registered: true,
      }),
    );
    const picker = await screen.findByRole('combobox', { name: 'Copies for the bill' });

    expect(screen.queryByRole('combobox', { name: 'Template for the bill' })).not.toBeInTheDocument();
    await userEvent.selectOptions(picker, 'Duplicate for supplier');
    await userEvent.click(screen.getByRole('button', { name: 'Print' }));
    await userEvent.selectOptions(picker, 'All copies');
    await userEvent.click(screen.getByRole('button', { name: 'Print' }));

    expect(print.mutate).toHaveBeenNthCalledWith(1, { path: BILL, choice: { template: undefined, copy: 'supplier' } });
    expect(print.mutate).toHaveBeenNthCalledWith(2, { path: BILL, choice: { template: undefined, copy: 'all' } });
  });

  it('prints with the usual template and copies when the choices cannot be read', async () => {
    vi.mocked(api.get).mockRejectedValue(new Error('offline'));
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <FluentProvider theme={webLightTheme}>
          <DocumentButtons path={BILL} documentType="bill.op" />
        </FluentProvider>
      </QueryClientProvider>,
    );
    await vi.waitFor(() => expect(api.get).toHaveBeenCalled());

    await userEvent.click(screen.getByRole('button', { name: 'Print' }));

    expect(print.mutate).toHaveBeenCalledWith({ path: BILL, choice: { template: undefined, copy: undefined } });
  });
});
