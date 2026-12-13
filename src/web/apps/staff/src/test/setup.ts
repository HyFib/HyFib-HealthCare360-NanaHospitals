import '@testing-library/jest-dom/vitest';

// jsdom does no layout: offsetParent is always null and every box is empty. Tabster, which Fluent uses to move focus,
// reads both to tell whether an element is shown, and without them it finds nothing to focus. A dialog would then
// focus its own surface instead of its first field; Tabster makes a dialog the active modal only when focus is inside
// it, so its next aria-hidden pass (due within 250 ms of any DOM change) would hide the open dialog. Menus could not
// focus their first item either, and arrow keys would move nothing. So shown elements are reported as laid out, as in
// a browser.
function isShown(element: Element): boolean {
  if (!element.isConnected) {
    return false;
  }
  for (let current: Element | null = element; current; current = current.parentElement) {
    if (getComputedStyle(current).display === 'none') {
      return false;
    }
  }
  return true;
}
Object.defineProperty(HTMLElement.prototype, 'offsetParent', {
  configurable: true,
  get(this: HTMLElement): Element | null {
    const { body, documentElement } = this.ownerDocument;
    return this !== body && this !== documentElement && isShown(this) ? this.parentElement : null;
  },
});
HTMLBodyElement.prototype.getBoundingClientRect = function getBoundingClientRect() {
  const box = { x: 0, y: 0, top: 0, left: 0, right: 1280, bottom: 800, width: 1280, height: 800 };
  return { ...box, toJSON: () => box } as DOMRect;
};

// jsdom moves focus into an iframe without the focus and focusin events a browser fires on it: it takes the frame's own
// document as the new focus and passes over the iframe element. Tabster learns where focus went only from focusin, so a
// dialog whose first focusable element is an iframe (a print preview, a document viewer) would be entered without its
// knowing. The modal under it, such as the drawer that opened it, would stay the active one, and its aria-hidden pass
// would hide the dialog just opened, sooner or later as the machine is loaded. So focus moving into an iframe fires
// both events on it, as in a browser. This is patched before Fluent starts, so Keyborg's wrapper, added then, still
// marks the focus as programmatic, as it would be.
const focusWithoutFrameEvents = HTMLElement.prototype.focus;
HTMLElement.prototype.focus = function focus(this: HTMLElement, options?: FocusOptions) {
  const { activeElement: previous, body } = this.ownerDocument;
  focusWithoutFrameEvents.call(this, options);
  if (this instanceof HTMLIFrameElement && previous !== this && this.ownerDocument.activeElement === this) {
    const init = { composed: true, relatedTarget: previous === body ? null : previous };
    this.dispatchEvent(new FocusEvent('focus', init));
    this.dispatchEvent(new FocusEvent('focusin', { ...init, bubbles: true }));
  }
};
