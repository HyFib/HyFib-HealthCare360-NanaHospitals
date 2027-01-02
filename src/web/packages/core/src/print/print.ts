import { bridge, BridgeError, type PageSize, type PrintHtmlRequest, type PrintOutcome } from '../bridge/bridge';
import { escapeHtml } from './escape';
import {
  closingNoteHtml,
  LETTERHEAD_STYLES,
  stationeryMarginMm,
  templateMarginsMm,
  textScale,
  type PrintTemplate,
} from './letterhead';
import { loadPrinterSetup, printerFor, roleForPageSize } from './printers';

export type PrintOptions = Omit<PrintHtmlRequest, 'html'>;

export type { PrintOutcome };

type PrintQueuedListener = (outcome: PrintOutcome) => void;

const queuedListeners = new Set<PrintQueuedListener>();

/**
 * Calls `listener` whenever HC360 Desktop accepts a print that is waiting behind a paused, offline or faulty printer, so one
 * subscriber (the app shell) can tell the person for every screen that prints, whether or not that screen reads the result
 * of `printHtml`. Returns a function that unsubscribes.
 */
export function onPrintQueued(listener: PrintQueuedListener): () => void {
  queuedListeners.add(listener);
  return () => {
    queuedListeners.delete(listener);
  };
}

function announceQueued(outcome: PrintOutcome | undefined): void {
  if (!isQueuedBehindPrinter(outcome)) {
    return;
  }
  for (const listener of [...queuedListeners]) {
    try {
      listener(outcome);
    } catch {
      // One subscriber failing must not turn an accepted print into an error.
    }
  }
}

/** Whether a print was accepted but is waiting behind a paused or offline printer, which the screen must say. */
export function isQueuedBehindPrinter(outcome: PrintOutcome | undefined): outcome is PrintOutcome {
  return outcome !== undefined && outcome.status !== 'printed';
}

/**
 * Prints a self-contained HTML document. Inside HC360 Desktop it goes straight to the printer this computer uses for
 * that kind of page (labels, wristbands, 80 mm slips, A4/A5 documents); a kind with no printer set shows the print
 * dialog, so nothing lands on whichever printer happens to be the Windows default. `silent: false` always asks.
 * In a browser it opens the print dialog through a hidden iframe, then gives focus back to the element that had it
 * (the Print button, or a button in an open dialog), so keyboard users carry on from where they were.
 */
export async function printHtml(html: string, options: PrintOptions = {}): Promise<PrintOutcome | undefined> {
  if (bridge.isDesktop) {
    // Windows takes a job for a paused or offline printer and holds it: HC360 Desktop says so, and a screen that shows
    // the outcome (`isQueuedBehindPrinter`) tells the person to resume or reconnect the printer instead of "printed".
    const outcome = (await bridge.printHtml({ html, ...(await desktopTarget(options)) })) ?? undefined;
    announceQueued(outcome);
    return outcome;
  }

  return new Promise<undefined>((resolve) => {
    const frame = document.createElement('iframe');
    frame.setAttribute('aria-hidden', 'true');
    Object.assign(frame.style, { position: 'fixed', right: '0', bottom: '0', width: '0', height: '0', border: '0' });
    frame.onload = () => {
      setTimeout(() => {
        const focused = rememberFocus(frame);
        frame.contentWindow?.focus();
        frame.contentWindow?.print();
        setTimeout(() => {
          // Removing the frame while it has focus leaves focus on the page itself. Focus that moved meanwhile, even to
          // the page itself (a click on an empty part of it), stays where it is.
          const frameHadFocus = document.activeElement === frame;
          frame.remove();
          if (frameHadFocus) {
            returnFocus(focused);
          }
          resolve(undefined);
        }, 500);
      }, 150);
    };
    frame.srcdoc = html;
    document.body.appendChild(frame);
  });
}

/** The element each print frame took focus from. */
const focusTakenFrom = new WeakMap<Element, Element | null>();

/**
 * Remembers the element that has focus as the frame takes it, to give focus back to once the frame is gone. When two
 * prints overlap (a double click on Print), the second frame takes focus from the first: focus goes back to what the
 * first one took it from.
 */
function rememberFocus(frame: HTMLIFrameElement): Element | null {
  const focused = document.activeElement;
  const previous = focused !== null && focusTakenFrom.has(focused) ? (focusTakenFrom.get(focused) ?? null) : focused;
  focusTakenFrom.set(frame, previous);
  return previous;
}

/**
 * Gives focus back to the element that had it before printing, if that element is still there (`focus()` does nothing
 * for an element that can no longer take it, such as a disabled button).
 */
function returnFocus(previous: Element | null): void {
  if (previous instanceof HTMLElement && previous.isConnected) {
    previous.focus();
  }
}

/**
 * Where HC360 Desktop sends a page: the printer named by the caller, else the printer this computer uses for the
 * page's kind, silently; with neither, the print dialog. An HC360 Desktop too old to keep printers gets the options as
 * they were given.
 */
export async function desktopTarget(options: PrintOptions): Promise<PrintOptions> {
  if (options.silent === false) {
    return options;
  }
  if (options.printerName) {
    return { ...options, silent: true };
  }
  const setup = await loadPrinterSetup();
  if (setup === null) {
    return options;
  }
  const printer = printerFor(setup, roleForPageSize(options.pageSize));
  return printer ? { ...options, printerName: printer.printer, silent: true } : { ...options, silent: false };
}

/**
 * Where to print a document that is not made yet, asked before it is: in HC360 Desktop the printer this computer uses for
 * the kind of page, or what the person chooses in the print dialog; null when they close the dialog. The server registers
 * a bill as printed when it makes the page, so a print cancelled here never reaches the register. A browser, and an HC360
 * Desktop too old to ask first, get the options back and ask once the document is there, as `printHtml` does.
 */
export async function choosePrinter(options: PrintOptions = {}): Promise<PrintOptions | null> {
  if (!bridge.isDesktop) {
    return options;
  }
  const target = await desktopTarget(options);
  if (target.silent && target.printerName) {
    return target;
  }
  try {
    const chosen = await bridge.choosePrinter({ printerName: options.printerName, copies: options.copies });
    return chosen && { ...options, ...chosen, silent: true };
  } catch (error) {
    if (error instanceof BridgeError && error.code === 'method_not_found') {
      return options;
    }
    throw error;
  }
}

/** The margin of A4 and A5 pages, to which pre-printed stationery adds its blank space. */
const DOCUMENT_MARGIN_MM = 12;

const PAGE_CSS: Record<PageSize, { size: string; margin: string; fontSize: string }> = {
  A4: { size: 'A4', margin: `${DOCUMENT_MARGIN_MM}mm`, fontSize: '12px' },
  A5: { size: 'A5', margin: `${DOCUMENT_MARGIN_MM}mm`, fontSize: '12px' },
  // The slips are 72 mm wide, the most an 80 mm printer prints, so 4 mm at each side centres them on the roll and keeps them
  // off the edge that an office printer cannot print.
  Receipt80: { size: '80mm auto', margin: '2mm 4mm', fontSize: '11px' },
  Label50x25: { size: '50mm 25mm', margin: '2mm', fontSize: '12px' },
  Wristband: { size: '25.4mm 279.4mm', margin: '0', fontSize: '12px' },
};

export interface PrintDocumentOptions {
  title: string;
  pageSize?: PageSize;
  styles?: string;
  /**
   * How this kind of document is printed (`templateFor`): on A4 and A5, the template's margins and room for pre-printed
   * stationery; on any paper, its text size, and its closing note and footer at the end.
   */
  template?: PrintTemplate;
}

/** Wraps body HTML with the page setup for the given paper size. */
export function printDocument(body: string, options: PrintDocumentOptions): string {
  const pageSize = options.pageSize ?? 'A4';
  const page = PAGE_CSS[pageSize];
  return `<!doctype html><html lang="en"><head><meta charset="utf-8"><title>${escapeHtml(options.title)}</title>
<style>
@page { size: ${page.size}; margin: ${pageMargin(pageSize, page.margin, options.template)}; }
* { box-sizing: border-box; }
body { font-family: "Segoe UI", system-ui, sans-serif; color: #111; font-size: ${fontSize(page.fontSize, options.template)}; margin: 0; }
h1, h2, h3 { margin: 0 0 4px; }
table { width: 100%; border-collapse: collapse; }
th, td { text-align: left; padding: 3px 4px; vertical-align: top; }
.muted { color: #555; }
.right { text-align: right; }
.center { text-align: center; }
.rule { border-top: 1px solid #999; margin: 6px 0; }
${LETTERHEAD_STYLES}
${pageSize === 'Receipt80' ? '.closing-note { margin-top: 6px; text-align: center; }' : ''}
${options.styles ?? ''}
</style></head><body>${body}${closingNoteHtml(options.template)}</body></html>`;
}

function pageMargin(pageSize: PageSize, margin: string, template: PrintTemplate | undefined): string {
  const space = stationeryMarginMm(template);
  const own = templateMarginsMm(template);
  const usual = space.top === 0 && space.bottom === 0 && own.top === null && own.side === null && own.bottom === null;
  if ((pageSize !== 'A4' && pageSize !== 'A5') || usual) {
    return margin;
  }
  const top = (own.top ?? DOCUMENT_MARGIN_MM) + space.top;
  const bottom = (own.bottom ?? DOCUMENT_MARGIN_MM) + space.bottom;
  return `${top}mm ${own.side ?? DOCUMENT_MARGIN_MM}mm ${bottom}mm`;
}

/** The page's text size, scaled as the template's text size is to the house style's 10 pt. */
function fontSize(base: string, template: PrintTemplate | undefined): string {
  const scale = textScale(template);
  return scale === 1 ? base : `calc(${base} * ${scale})`;
}
