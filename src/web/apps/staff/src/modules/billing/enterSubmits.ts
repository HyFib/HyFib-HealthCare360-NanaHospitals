import type { KeyboardEvent } from 'react';

const NOT_TEXT = new Set(['checkbox', 'radio', 'button', 'submit', 'reset', 'file', 'image', 'range', 'color']);

/**
 * Whether a key press is a plain Enter in one of the counter's typing boxes (amount, cash handed over, reference), which
 * then saves the entry as the Collect button does. At Nana Hospitals' reception an advance saved only on Ctrl+Enter, and
 * the cashier pressed Enter after typing the amount, as at every other counter (December 2026). Enter keeps its own
 * meaning everywhere else: on a button it presses that button, in a note it starts a new line, and in a list that is
 * open (a combobox) it picks the option.
 */
export function isEnterToSubmit(
  event: Pick<KeyboardEvent, 'key' | 'ctrlKey' | 'metaKey' | 'altKey' | 'shiftKey' | 'target'>,
): boolean {
  if (event.key !== 'Enter' || event.ctrlKey || event.metaKey || event.altKey || event.shiftKey) {
    return false;
  }
  const target = event.target as HTMLElement | null;
  if (!(target instanceof HTMLInputElement)) {
    return false;
  }
  if (NOT_TEXT.has(target.type) || target.readOnly || target.disabled) {
    return false;
  }
  // A combobox's Enter chooses the highlighted option.
  return target.getAttribute('role') !== 'combobox' && target.getAttribute('aria-expanded') !== 'true';
}
