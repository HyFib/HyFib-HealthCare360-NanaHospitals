// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type * as Bridge from '../bridge/bridge';
import type { ChosenPrinter, PrinterSetupInfo, PrintOutcome } from '../bridge/bridge';

const desktop = vi.hoisted(() => ({
  isDesktop: true,
  getPrinterSetup: vi.fn<() => Promise<PrinterSetupInfo>>(),
  printHtml: vi.fn<() => Promise<PrintOutcome | null | undefined>>(async () => undefined),
  printRaw: vi.fn(async () => undefined),
  choosePrinter: vi.fn<() => Promise<ChosenPrinter | null>>(),
}));

vi.mock('../bridge/bridge', async (importOriginal) => ({
  ...(await importOriginal<typeof Bridge>()),
  bridge: desktop,
}));

const { BridgeError } = await import('../bridge/bridge');
const { choosePrinter, desktopTarget, isQueuedBehindPrinter, onPrintQueued, printDocument, printHtml } =
  await import('./print');
const { roleForPageSize } = await import('./printers');

const counter: PrinterSetupInfo = {
  computerName: 'OPD-RECEPTION-2',
  lockedByPolicy: false,
  setup: {
    labels: { printer: 'ZDesigner GK420t', language: 'zpl', dpi: 203, widthMm: 50, heightMm: 25 },
    receipts: { printer: 'EPSON TM-T82 Receipt' },
  },
};

describe('choosing the printer before the document is made', () => {
  const chosen: ChosenPrinter = { printerName: 'EPSON L3250', copies: 2, duplex: 2, color: false, collate: true };

  beforeEach(() => {
    desktop.isDesktop = true;
    desktop.getPrinterSetup.mockReset().mockResolvedValue(counter);
    desktop.choosePrinter.mockReset();
    desktop.printHtml.mockClear();
  });

  afterEach(() => {
    desktop.isDesktop = true;
  });

  it('asks with the print dialog, and prints on what was chosen without asking again', async () => {
    desktop.choosePrinter.mockResolvedValue(chosen);

    const target = await choosePrinter();
    expect(target).toEqual({ ...chosen, silent: true });

    await printHtml('<p>bill</p>', { ...target, pageSize: 'A4' });
    expect(desktop.printHtml).toHaveBeenCalledExactlyOnceWith({
      ...chosen,
      silent: true,
      pageSize: 'A4',
      html: '<p>bill</p>',
    });
  });

  it('says the print was cancelled when the dialog is closed', async () => {
    desktop.choosePrinter.mockResolvedValue(null);
    expect(await choosePrinter()).toBeNull();
  });

  it('does not ask when this computer has a printer for documents', async () => {
    desktop.getPrinterSetup.mockResolvedValue({
      ...counter,
      setup: { documents: { printer: 'HP LaserJet M404' } },
    });
    expect(await choosePrinter()).toEqual({ printerName: 'HP LaserJet M404', silent: true });
    expect(desktop.choosePrinter).not.toHaveBeenCalled();
  });

  it('leaves the asking to the print itself on an HC360 Desktop too old to ask first, and in a browser', async () => {
    desktop.choosePrinter.mockRejectedValue(new BridgeError('method_not_found', 'not supported'));
    expect(await choosePrinter({ pageSize: 'A4' })).toEqual({ pageSize: 'A4' });

    desktop.isDesktop = false;
    desktop.choosePrinter.mockClear();
    expect(await choosePrinter({ pageSize: 'A4' })).toEqual({ pageSize: 'A4' });
    expect(desktop.choosePrinter).not.toHaveBeenCalled();
  });

  it('reports any other failure of the dialog instead of printing', async () => {
    desktop.choosePrinter.mockRejectedValue(new BridgeError('failed', 'no'));
    await expect(choosePrinter()).rejects.toThrow('no');
  });
});

describe('printing on HC360 Desktop', () => {
  beforeEach(() => {
    desktop.getPrinterSetup.mockReset();
    desktop.printHtml.mockClear();
  });

  it('sends each kind of page straight to the printer this computer uses for it', async () => {
    desktop.getPrinterSetup.mockResolvedValue(counter);

    await printHtml('<p>slip</p>', { pageSize: 'Receipt80', silent: true });

    expect(desktop.printHtml).toHaveBeenCalledWith({
      html: '<p>slip</p>',
      pageSize: 'Receipt80',
      printerName: 'EPSON TM-T82 Receipt',
      silent: true,
    });
  });

  it('hands the screen the outcome, so a job queued behind a paused or offline printer is not reported as printed', async () => {
    desktop.getPrinterSetup.mockResolvedValue(counter);

    desktop.printHtml.mockResolvedValueOnce({ status: 'printed', printer: 'EPSON TM-T82 Receipt', message: null });
    const printed = await printHtml('<p>slip</p>', { pageSize: 'Receipt80', silent: true });
    expect(isQueuedBehindPrinter(printed)).toBe(false);

    desktop.printHtml.mockResolvedValueOnce({
      status: 'queued_printer_paused',
      printer: 'EPSON TM-T82 Receipt',
      message: "The document is queued on 'EPSON TM-T82 Receipt', but the printer is paused in Windows.",
    });
    const queued = await printHtml('<p>slip</p>', { pageSize: 'Receipt80', silent: true });
    expect(isQueuedBehindPrinter(queued)).toBe(true);
    expect(queued?.message).toContain('paused');

    // An HC360 Desktop older than this answers nothing: as before, it is taken as printed.
    desktop.printHtml.mockResolvedValueOnce(null);
    expect(isQueuedBehindPrinter(await printHtml('<p>slip</p>', { pageSize: 'Receipt80', silent: true }))).toBe(false);
  });

  it('tells subscribers of a queued print, for screens that ignore the result, and not of one that printed', async () => {
    desktop.getPrinterSetup.mockResolvedValue(counter);
    const heard = vi.fn();
    const stop = onPrintQueued(heard);

    desktop.printHtml.mockResolvedValueOnce({ status: 'printed', printer: 'EPSON TM-T82 Receipt', message: null });
    await printHtml('<p>slip</p>', { pageSize: 'Receipt80', silent: true });
    expect(heard).not.toHaveBeenCalled();

    const queued = {
      status: 'queued_printer_offline',
      printer: 'EPSON TM-T82 Receipt',
      message: 'The printer is offline.',
    } as const;
    desktop.printHtml.mockResolvedValueOnce(queued);
    await printHtml('<p>slip</p>', { pageSize: 'Receipt80', silent: true });
    expect(heard).toHaveBeenCalledExactlyOnceWith(queued);

    stop();
    desktop.printHtml.mockResolvedValueOnce(queued);
    await printHtml('<p>slip</p>', { pageSize: 'Receipt80', silent: true });
    expect(heard).toHaveBeenCalledTimes(1);
  });

  it('asks with the print dialog when this computer has no printer for the kind of page', async () => {
    desktop.getPrinterSetup.mockResolvedValue(counter);

    expect(await desktopTarget({ pageSize: 'A4' })).toEqual({ pageSize: 'A4', silent: false });
    expect(await desktopTarget({ pageSize: 'Wristband', silent: true })).toEqual({
      pageSize: 'Wristband',
      silent: false,
    });
  });

  it('prints documents without asking once a document printer is set', async () => {
    desktop.getPrinterSetup.mockResolvedValue({
      ...counter,
      setup: { ...counter.setup, documents: { printer: 'HP LaserJet M404' } },
    });

    expect(await desktopTarget({ pageSize: 'A5', landscape: false })).toEqual({
      pageSize: 'A5',
      landscape: false,
      printerName: 'HP LaserJet M404',
      silent: true,
    });
  });

  it('always asks when the caller asks for the dialog, and uses a printer the caller names', async () => {
    desktop.getPrinterSetup.mockResolvedValue(counter);

    expect(await desktopTarget({ pageSize: 'Label50x25', silent: false })).toEqual({
      pageSize: 'Label50x25',
      silent: false,
    });
    expect(await desktopTarget({ pageSize: 'A4', printerName: 'Ward 3 printer' })).toEqual({
      pageSize: 'A4',
      printerName: 'Ward 3 printer',
      silent: true,
    });
    expect(desktop.getPrinterSetup).not.toHaveBeenCalled();
  });

  it('leaves an older HC360 Desktop, which keeps no printers, to print as it always did', async () => {
    desktop.getPrinterSetup.mockRejectedValue(
      new Error("'printer.getSetup' is not supported by this version of HC360 Desktop."),
    );

    expect(await desktopTarget({ pageSize: 'Label50x25', silent: true })).toEqual({
      pageSize: 'Label50x25',
      silent: true,
    });
  });
});

describe('printing in a browser', () => {
  /** What had focus each time a page was printed. */
  let focusedWhilePrinting: (Element | null)[];

  beforeEach(() => {
    desktop.isDesktop = false;
    focusedWhilePrinting = [];
    vi.useFakeTimers();
    // As in a browser: focusing the frame's window focuses the frame in the page.
    vi.spyOn(HTMLIFrameElement.prototype, 'contentWindow', 'get').mockImplementation(function (
      this: HTMLIFrameElement,
    ) {
      return {
        focus: () => this.focus(),
        print: () => focusedWhilePrinting.push(document.activeElement),
      } as unknown as Window;
    });
  });

  afterEach(() => {
    desktop.isDesktop = true;
    vi.useRealTimers();
    vi.restoreAllMocks();
    document.body.replaceChildren();
  });

  function button(label: string): HTMLButtonElement {
    const element = document.createElement('button');
    element.textContent = label;
    return document.body.appendChild(element);
  }

  it('gives focus back to the Print button once the print frame is gone', async () => {
    const print = button('Print token slip');
    print.focus();

    const printing = printHtml('<p>slip</p>', { pageSize: 'Receipt80' });
    await vi.runAllTimersAsync();
    await printing;

    expect(focusedWhilePrinting).toEqual([expect.any(HTMLIFrameElement)]);
    expect(document.querySelector('iframe')).toBeNull();
    expect(document.activeElement).toBe(print);
  });

  it('gives focus back to the Print button after two prints that overlap (a double click)', async () => {
    const print = button('Print token slip');
    print.focus();

    const printing = [printHtml('<p>slip</p>'), printHtml('<p>slip</p>')];
    await vi.runAllTimersAsync();
    await Promise.all(printing);

    expect(focusedWhilePrinting).toHaveLength(2);
    expect(document.activeElement).toBe(print);
  });

  it('leaves focus where it was moved after the print dialog closed', async () => {
    const print = button('Print token slip');
    const done = button('Done');
    print.focus();

    const printing = printHtml('<p>slip</p>');
    await vi.advanceTimersByTimeAsync(200);
    expect(focusedWhilePrinting).toHaveLength(1);
    done.focus();
    await vi.runAllTimersAsync();
    await printing;

    expect(document.activeElement).toBe(done);
  });

  it('leaves focus on the page itself when it was moved there after the print dialog closed', async () => {
    const print = button('Print token slip');
    print.focus();

    const printing = printHtml('<p>slip</p>');
    await vi.advanceTimersByTimeAsync(200);
    // A click on an empty part of the page takes focus from the frame to the page itself, as focusing <html> does here.
    document.documentElement.focus();
    expect(document.activeElement).toBe(document.body);
    await vi.runAllTimersAsync();
    await printing;

    expect(document.activeElement).toBe(document.body);
  });
});

describe('page sizes', () => {
  it('maps each page size to the printer that prints it', () => {
    expect(roleForPageSize('Label50x25')).toBe('labels');
    expect(roleForPageSize('Wristband')).toBe('wristbands');
    expect(roleForPageSize('Receipt80')).toBe('receipts');
    expect(roleForPageSize('A4')).toBe('documents');
    expect(roleForPageSize('A5')).toBe('documents');
    expect(roleForPageSize(undefined)).toBe('documents');
  });

  it('lays a wristband page out as an adult band with no margin', () => {
    const html = printDocument('<div>band</div>', { title: 'Wristband <NH1>', pageSize: 'Wristband' });

    expect(html).toContain('@page { size: 25.4mm 279.4mm; margin: 0; }');
    expect(html).toContain('<title>Wristband &lt;NH1&gt;</title>');
  });
});
