import { describe, expect, it } from 'vitest';
import { isEnterToSubmit } from './enterSubmits';

function press(target: HTMLElement, init: KeyboardEventInit = {}) {
  return { key: 'Enter', ctrlKey: false, metaKey: false, altKey: false, shiftKey: false, ...init, target } as never;
}

function input(attrs: Record<string, string> = {}) {
  const el = document.createElement('input');
  Object.entries(attrs).forEach(([name, value]) => el.setAttribute(name, value));
  return el;
}

describe('Enter saves from a typing box (Nana reception, Dec 2026)', () => {
  it('saves from an amount or text box', () => {
    expect(isEnterToSubmit(press(input()))).toBe(true);
    expect(isEnterToSubmit(press(input({ type: 'number' })))).toBe(true);
    expect(isEnterToSubmit(press(input({ inputmode: 'decimal' })))).toBe(true);
  });

  it('leaves other keys, modifiers and other controls alone', () => {
    expect(isEnterToSubmit(press(input(), { key: 'Tab' }))).toBe(false);
    expect(isEnterToSubmit(press(input(), { ctrlKey: true }))).toBe(false);
    expect(isEnterToSubmit(press(input(), { shiftKey: true }))).toBe(false);
    expect(isEnterToSubmit(press(input({ type: 'checkbox' })))).toBe(false);
    expect(isEnterToSubmit(press(document.createElement('textarea')))).toBe(false);
    expect(isEnterToSubmit(press(document.createElement('button')))).toBe(false);
  });

  it('leaves an open picker to choose its option', () => {
    expect(isEnterToSubmit(press(input({ role: 'combobox' })))).toBe(false);
    expect(isEnterToSubmit(press(input({ 'aria-expanded': 'true' })))).toBe(false);
    const readOnly = input();
    readOnly.readOnly = true;
    expect(isEnterToSubmit(press(readOnly))).toBe(false);
  });
});
