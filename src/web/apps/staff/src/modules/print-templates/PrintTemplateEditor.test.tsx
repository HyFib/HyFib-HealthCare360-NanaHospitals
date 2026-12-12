import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { zodResolver } from '@hookform/resolvers/zod';
import { ApiError } from '@hc360/core';
import type * as Ui from '@hc360/ui';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useForm } from 'react-hook-form';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import type * as PrintTemplatesApi from './api';
import {
  DEFAULT_TEMPLATE_OPTIONS,
  documentTemplatesApi,
  type DocumentTemplateCatalog,
  type DocumentTemplateDetail,
  type DocumentTypeDto,
} from './api';
import { templateFormSchema, toForm, type TemplateForm } from './form';
import { TemplateFields, TemplateTypeDrawer } from './PrintTemplateEditor';

// The server and the toasts are outside the test.
vi.mock('./api', async (importOriginal) => ({
  ...(await importOriginal<typeof PrintTemplatesApi>()),
  documentTemplatesApi: {
    create: vi.fn(),
    save: vi.fn(),
    makeDefault: vi.fn(),
    deactivate: vi.fn(),
    activate: vi.fn(),
    versionDetail: vi.fn(),
    preview: vi.fn(),
  },
}));
const notify = vi.hoisted(() => ({ success: vi.fn(), info: vi.fn(), warning: vi.fn(), error: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));

// Fluent's dialogs and drawers measure themselves; jsdom has no ResizeObserver.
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

beforeEach(() => {
  Object.values(documentTemplatesApi).forEach((fn) => vi.mocked(fn).mockReset());
  Object.values(notify).forEach((fn) => fn.mockClear());
});

const SECTIONS: DocumentTypeDto['sections'] = [
  { key: 'tax-ids', name: 'GSTIN and PAN of the hospital', statutory: true },
  { key: 'hsn-sac', name: 'HSN/SAC codes', statutory: true },
  { key: 'tax-breakup', name: 'GST breakup (CGST, SGST, IGST)', statutory: true },
  { key: 'payments', name: 'Payments received', statutory: false },
  { key: 'amount-in-words', name: 'Amount in words', statutory: false },
];

const opBills: DocumentTypeDto = {
  key: 'bill.op',
  name: 'OP bills',
  area: 'Billing',
  covers: 'Outpatient tax invoices and bills of supply, on A4.',
  kind: 'bill',
  papers: ['A4', 'Letter'],
  allowsPreprinted: true,
  sections: SECTIONS,
  statutoryCopies: 'Services',
  registered: true,
  printedByStaffApp: false,
  variants: [],
  printsWith: null,
};

const bills: DocumentTypeDto = {
  ...opBills,
  key: 'bill',
  name: 'Bills',
  kind: null,
  statutoryCopies: 'None',
  registered: false,
  covers: 'Tax invoices and bills of supply.',
};

const rateLists: DocumentTypeDto = {
  ...opBills,
  key: 'rate-list',
  name: 'Rate lists',
  kind: 'other',
  sections: [],
  statutoryCopies: 'None',
  registered: false,
  covers: 'The published rate list of services.',
};

const pharmacyInvoices: DocumentTypeDto = {
  ...opBills,
  key: 'invoice.pharmacy',
  name: 'Pharmacy sales invoices',
  kind: 'sales-invoice',
  papers: [],
  allowsPreprinted: false,
  statutoryCopies: 'Goods',
};

const catalog = (types: DocumentTypeDto[], facilityCount = 2): DocumentTemplateCatalog => ({
  facilityId: 'f1',
  facilityName: 'Nana Hospitals, Baner',
  facilityCount,
  types: [bills, ...types],
});

const standard = {
  id: 'v1',
  documentType: 'bill.op',
  name: 'Standard',
  forThisFacility: false,
  isDefault: true,
  isActive: true,
  currentVersion: 2,
  updatedAt: '2026-12-01T10:00:00Z',
  updatedBy: 'Meera Iyer',
  version: 7,
};

const detail: DocumentTemplateDetail = {
  variant: standard,
  template: { ...DEFAULT_TEMPLATE_OPTIONS, closingNote: 'Thank you.' },
  versions: [
    { id: 'n2', number: 2, createdAt: '2026-12-01T10:00:00Z', createdBy: 'Meera Iyer', note: 'Thank-you line' },
    { id: 'n1', number: 1, createdAt: '2026-11-01T10:00:00Z', createdBy: null, note: null },
  ],
};

const page = {
  title: 'Sample',
  fileName: 'sample',
  pageSize: 'A4',
  landscape: false,
  html: '<p>Sample page</p>',
} as const;

// The fields inside a form of the test's own: the drawer around them is tested below.
function Harness({ type, onSubmit = () => {} }: { type: DocumentTypeDto; onSubmit?: (values: TemplateForm) => void }) {
  const form = useForm<TemplateForm>({
    resolver: zodResolver(templateFormSchema),
    defaultValues: toForm(DEFAULT_TEMPLATE_OPTIONS, type, { name: 'Standard' }),
  });
  return (
    <FluentProvider theme={webLightTheme}>
      <form onSubmit={form.handleSubmit(onSubmit)} noValidate>
        <TemplateFields control={form.control} type={type} />
        <button type="submit">Submit</button>
      </form>
    </FluentProvider>
  );
}

function renderDrawer(type: DocumentTypeDto, types = [type], facilityCount = 2) {
  const onClose = vi.fn();
  // The variant opened is already loaded: nothing here reaches a server.
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
  queryClient.setQueryData(['admin', 'document-templates', 'variant', 'v1'], detail);
  render(
    <QueryClientProvider client={queryClient}>
      <FluentProvider theme={webLightTheme}>
        <TemplateTypeDrawer type={type} catalog={catalog(types, facilityCount)} onClose={onClose} />
      </FluentProvider>
    </QueryClientProvider>,
  );
  return { onClose };
}

/**
 * The frame of the preview dialog with this title, found by its title rather than the dialog by its role: jsdom leaves
 * a dialog that shows an iframe aria-hidden, and so nameless. Fluent's motion, with no Web Animations API here, updates
 * the dialog as it mounts, so React runs the dialog's first-focus effect before Tabster has registered the dialog.
 * Tabster then takes the iframe for part of the drawer, the active modal, and focuses it; the drawer stays the active
 * modal, and Tabster's next aria-hidden pass, within a quarter of a second, hides the dialog for good. A lookup by role
 * after that pass failed. In Chromium the dialog's Close button takes focus and the dialog stays shown.
 */
async function findPreview(title: string) {
  const frame = await screen.findByTitle(title);
  expect(frame.closest('[role="dialog"]')).toHaveTextContent(title);
  return frame;
}

describe('TemplateFields', () => {
  it('prints what the law asks for, always, and lets the optional sections be left out (TPL-02)', async () => {
    const onSubmit = vi.fn();
    render(<Harness type={opBills} onSubmit={onSubmit} />);

    for (const name of ['GSTIN and PAN of the hospital', 'HSN/SAC codes', 'GST breakup (CGST, SGST, IGST)']) {
      const box = screen.getByRole('checkbox', { name: `${name} (always printed)` });
      expect(box).toBeChecked();
      expect(box).toBeDisabled();
    }
    await userEvent.click(screen.getByRole('checkbox', { name: 'Amount in words' }));
    await userEvent.click(screen.getByRole('button', { name: 'Submit' }));

    await waitFor(() => expect(onSubmit).toHaveBeenCalled());
    expect(onSubmit.mock.calls[0]?.[0]).toMatchObject({ hiddenSections: ['amount-in-words'] });
  });

  it('asks for the blank space only for pre-printed stationery, within what a page can give', async () => {
    const onSubmit = vi.fn();
    render(<Harness type={bills} onSubmit={onSubmit} />);

    expect(screen.queryByRole('spinbutton', { name: /Space at the top/ })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('radio', { name: 'Pre-printed stationery' }));
    const top = screen.getByRole('spinbutton', { name: /Space at the top/ });
    await userEvent.clear(top);
    await userEvent.type(top, '90');
    await userEvent.click(screen.getByRole('button', { name: 'Submit' }));

    expect(await screen.findByText('Enter between 0 and 80 mm.')).toBeInTheDocument();
    expect(onSubmit).not.toHaveBeenCalled();

    await userEvent.clear(top);
    await userEvent.type(top, '38');
    await userEvent.click(screen.getByRole('button', { name: 'Submit' }));
    await waitFor(() => expect(onSubmit).toHaveBeenCalled());
    expect(onSubmit.mock.calls[0]?.[0]).toMatchObject({ letterhead: 'Preprinted', topSpaceMm: 38 });
  });

  it('keeps margins, text size and header lines within their bounds', async () => {
    const onSubmit = vi.fn();
    render(<Harness type={rateLists} onSubmit={onSubmit} />);

    await userEvent.type(screen.getByRole('spinbutton', { name: 'Top margin (mm)' }), '50');
    await userEvent.type(screen.getByRole('spinbutton', { name: /Text size/ }), '20');
    await userEvent.type(screen.getByRole('textbox', { name: 'Line 1' }), 'x'.repeat(121));
    await userEvent.click(screen.getByRole('button', { name: 'Submit' }));

    expect(await screen.findByText('Enter between 5 and 40 mm, or leave it blank.')).toBeInTheDocument();
    expect(screen.getByText('Enter between 8 and 14 points, or leave it blank.')).toBeInTheDocument();
    expect(screen.getByText('Keep a header line to 120 characters.')).toBeInTheDocument();
    expect(onSubmit).not.toHaveBeenCalled();
  });

  it('never offers pre-printed paper for 80 mm rolls, nor labels for copies the law names', () => {
    render(<Harness type={pharmacyInvoices} />);

    expect(screen.queryByRole('radio', { name: 'Pre-printed stationery' })).not.toBeInTheDocument();
    expect(screen.getByRole('radio', { name: 'No letterhead' })).toBeInTheDocument();
    expect(screen.queryByRole('combobox', { name: 'Paper' })).not.toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: 'Copy 1' })).not.toBeInTheDocument();
    expect(screen.getByText('The law names these copies; their labels cannot be changed.')).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Word across a reprint' })).toBeInTheDocument();
  });

  it('labels each copy of a document whose copies the law does not name, and has no reprint mark for it', async () => {
    render(<Harness type={rateLists} />);

    const copies = screen.getByRole('spinbutton', { name: 'Copies one print makes' });
    await userEvent.clear(copies);
    await userEvent.type(copies, '2');

    expect(screen.getByRole('textbox', { name: 'Copy 1' })).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Copy 2' })).toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: 'Word across a reprint' })).not.toBeInTheDocument();
  });

  it('refuses a reprint mark that says it is the original', async () => {
    const onSubmit = vi.fn();
    render(<Harness type={opBills} onSubmit={onSubmit} />);

    await userEvent.type(screen.getByRole('textbox', { name: 'Word across a reprint' }), 'Original copy');
    await userEvent.click(screen.getByRole('button', { name: 'Submit' }));

    expect(await screen.findByText('A reprint must not say it is the original.')).toBeInTheDocument();
    expect(onSubmit).not.toHaveBeenCalled();
  });

  it('adds signatories, each with a label, up to four', async () => {
    render(<Harness type={rateLists} />);

    for (let i = 0; i < 4; i++) {
      await userEvent.click(screen.getByRole('button', { name: 'Add signatory' }));
    }

    expect(screen.getAllByRole('textbox', { name: /^Label/ })).toHaveLength(4);
    expect(screen.queryByRole('button', { name: 'Add signatory' })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Remove signatory 4' }));
    expect(screen.getAllByRole('textbox', { name: /^Label/ })).toHaveLength(3);
  });
});

describe('TemplateTypeDrawer', () => {
  it('lists the variants of a type with what each is and what the type prints with', () => {
    renderDrawer({
      ...opBills,
      variants: [standard, { ...standard, id: 'v2', name: 'Pre-printed', isDefault: false, forThisFacility: true }],
      printsWith: { id: 'v1', name: 'Standard', documentType: 'bill.op', forThisFacility: false },
    });

    const table = screen.getByRole('table', { name: 'Templates for op bills' });
    expect(within(table).getByText('Standard')).toBeInTheDocument();
    expect(within(table).getByText('Default')).toBeInTheDocument();
    expect(within(table).getByText("This facility's own")).toBeInTheDocument();
    expect(screen.getByText(/the default of bills/)).toBeInTheDocument();
    expect(screen.getByText(/its first print is the original/)).toBeInTheDocument();
  });

  it('adds a variant, the default when the type has none in use, for this facility only', async () => {
    vi.mocked(documentTemplatesApi.create).mockResolvedValue({ ...detail, variant: { ...standard, name: 'Baner A4' } });
    renderDrawer(opBills);

    await userEvent.click(screen.getByRole('button', { name: 'New template' }));
    await userEvent.type(await screen.findByRole('textbox', { name: /^Name/ }), 'Baner A4');
    await userEvent.click(screen.getByRole('radio', { name: 'Only Nana Hospitals, Baner' }));
    expect(screen.getByRole('switch', { name: 'Make it the default' })).toBeChecked();
    await userEvent.type(screen.getByRole('textbox', { name: 'Footer' }), 'Regd. office: Pune');
    await userEvent.click(screen.getByRole('button', { name: 'Add template' }));

    await waitFor(() => expect(documentTemplatesApi.create).toHaveBeenCalled());
    const [type, request] = vi.mocked(documentTemplatesApi.create).mock.calls[0]!;
    expect(type).toBe('bill.op');
    expect(request).toMatchObject({
      name: 'Baner A4',
      forThisFacility: true,
      makeDefault: true,
      template: { footerText: 'Regd. office: Pune', copies: 1, copyLabels: null, hiddenSections: [] },
    });
    await waitFor(() => expect(notify.success).toHaveBeenCalled());
  });

  it('saves a new version of a variant with the version it was opened at, and keeps the name unless changed', async () => {
    vi.mocked(documentTemplatesApi.save).mockResolvedValue({ ...detail, variant: { ...standard, currentVersion: 3 } });
    renderDrawer({ ...opBills, variants: [standard] });

    await userEvent.click(screen.getByRole('button', { name: 'Edit Standard' }));
    expect(await screen.findByText(/Saving makes version 3/)).toBeInTheDocument();
    const note = screen.getByRole('textbox', { name: /Closing note/ });
    await userEvent.clear(note);
    await userEvent.type(note, 'Get well soon.');
    await userEvent.type(screen.getByRole('textbox', { name: /What changed/ }), 'New thank-you line');
    await userEvent.click(screen.getByRole('button', { name: 'Save new version' }));

    await waitFor(() => expect(documentTemplatesApi.save).toHaveBeenCalled());
    expect(vi.mocked(documentTemplatesApi.save).mock.calls[0]).toEqual([
      'v1',
      expect.objectContaining({
        name: null,
        note: 'New thank-you line',
        version: 7,
        template: expect.objectContaining({ closingNote: 'Get well soon.' }),
      }),
    ]);
  });

  it("shows the server's reason on the field it is about", async () => {
    vi.mocked(documentTemplatesApi.save).mockRejectedValue(
      new ApiError({
        status: 400,
        title: 'Validation failed',
        detail: 'GST breakup must print on these documents.',
        code: 'validation',
        errors: { hiddenSections: ['GST breakup must print on these documents.'] },
      }),
    );
    renderDrawer({ ...opBills, variants: [standard] });

    await userEvent.click(screen.getByRole('button', { name: 'Edit Standard' }));
    await userEvent.click(await screen.findByRole('checkbox', { name: 'Payments received' }));
    await userEvent.click(screen.getByRole('button', { name: 'Save new version' }));

    expect(await screen.findByText('GST breakup must print on these documents.')).toBeInTheDocument();
    expect(notify.error).toHaveBeenCalled();
  });

  it('previews the template as the server renders it, and a reprint of a financial document', async () => {
    vi.mocked(documentTemplatesApi.preview).mockResolvedValue(page);
    renderDrawer(opBills);

    await userEvent.click(screen.getByRole('button', { name: 'New template' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Preview a reprint' }));

    expect(await findPreview('OP bills: a reprint')).toHaveAttribute('sandbox', '');
    expect(vi.mocked(documentTemplatesApi.preview).mock.calls[0]?.[0]).toMatchObject({
      documentType: 'bill.op',
      reprint: true,
    });
  });

  it('makes a variant the default and takes another out of use, with the row versions seen', async () => {
    vi.mocked(documentTemplatesApi.makeDefault).mockResolvedValue(detail);
    vi.mocked(documentTemplatesApi.deactivate).mockResolvedValue(detail);
    const other = { ...standard, id: 'v2', name: 'Pre-printed', isDefault: false, version: 3 };
    renderDrawer({ ...opBills, variants: [standard, other] });

    await userEvent.click(screen.getByRole('button', { name: 'Make Pre-printed the default' }));
    await waitFor(() => expect(documentTemplatesApi.makeDefault).toHaveBeenCalledWith('v2', 3));
    await userEvent.click(screen.getByRole('button', { name: 'Take Standard out of use' }));
    await waitFor(() => expect(documentTemplatesApi.deactivate).toHaveBeenCalledWith('v1', 7));
  });

  it('shows the history of a variant, who saved each version and when, and what each printed', async () => {
    vi.mocked(documentTemplatesApi.versionDetail).mockResolvedValue({
      version: detail.versions[1]!,
      template: DEFAULT_TEMPLATE_OPTIONS,
    });
    vi.mocked(documentTemplatesApi.preview).mockResolvedValue(page);
    renderDrawer({ ...opBills, variants: [standard] });

    await userEvent.click(screen.getByRole('button', { name: 'History of Standard' }));
    const versions = await screen.findByRole('table', { name: 'Versions' });
    expect(within(versions).getByText('Thank-you line')).toBeInTheDocument();
    expect(within(versions).getByText('Meera Iyer')).toBeInTheDocument();
    await userEvent.click(within(versions).getByRole('button', { name: 'Preview version 1' }));

    await waitFor(() => expect(documentTemplatesApi.versionDetail).toHaveBeenCalledWith('v1', 1));
    expect(await findPreview('Standard, version 1')).toBeInTheDocument();
  });
});
