import {
  AnnounceProvider,
  FluentProvider,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
} from '@fluentui/react-components';
import { act, type ReactNode } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { expectNoAxeViolations } from '../testing/axe';
import { hc360LightTheme } from '../theme/theme';

/**
 * Fluent's MessageBar, as patched (patches/@fluentui__react-message-bar.patch): a group named by its MessageBarTitle when
 * it shows one, and by nothing it does not show. Unpatched, every bar points aria-labelledby at its title's id, and a
 * bar without a title (about half of the app's) points it at no element, which axe-core reports (aria-valid-attr-value).
 */

let container: HTMLDivElement;
let root: Root;

beforeEach(() => {
  (globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;
  // Fluent's MessageBar measures itself; jsdom has no ResizeObserver.
  vi.stubGlobal(
    'ResizeObserver',
    class {
      observe() {}
      unobserve() {}
      disconnect() {}
    },
  );
  container = document.createElement('div');
  document.body.append(container);
  root = createRoot(container);
});

afterEach(() => {
  act(() => root.unmount());
  container.remove();
  vi.unstubAllGlobals();
});

async function show(ui: ReactNode) {
  await act(async () => root.render(<FluentProvider theme={hc360LightTheme}>{ui}</FluentProvider>));
}

const bar = () => container.querySelector<HTMLElement>('[role="group"]')!;

/** A title a screen puts in a component of its own, inside the bar's body. */
function DischargeTitle() {
  return <MessageBarTitle>Discharge summary pending</MessageBarTitle>;
}

describe('MessageBar', () => {
  it('is named by its title, wherever in the bar the title is rendered', async () => {
    await show(
      <MessageBar intent="warning">
        <MessageBarBody>
          <MessageBarTitle>Payment failed</MessageBarTitle>
          The card was declined. Take another payment mode.
        </MessageBarBody>
      </MessageBar>,
    );
    const title = container.querySelector('.fui-MessageBarTitle')!;
    expect(title.id).not.toBe('');
    expect(bar().getAttribute('aria-labelledby')).toBe(title.id);
    expect(title.textContent).toBe('Payment failed');
    await expectNoAxeViolations(container);

    await show(
      <MessageBar intent="info">
        <MessageBarBody>
          <DischargeTitle /> The ward has not signed it yet.
        </MessageBarBody>
      </MessageBar>,
    );
    const ownTitle = container.querySelector('.fui-MessageBarTitle')!;
    expect(bar().getAttribute('aria-labelledby')).toBe(ownTitle.id);
    await expectNoAxeViolations(container);
  });

  it('looks its title up where the id is resolved: in its own tree, a shadow root included', async () => {
    const host = document.createElement('div');
    document.body.append(host);
    const shadowRoot = createRoot(host.attachShadow({ mode: 'open' }).appendChild(document.createElement('div')));
    await act(async () =>
      shadowRoot.render(
        <MessageBar intent="info">
          <MessageBarBody>
            <MessageBarTitle>Lab results ready</MessageBarTitle> Three reports were released.
          </MessageBarBody>
        </MessageBar>,
      ),
    );

    const shadowBar = host.shadowRoot!.querySelector('[role="group"]')!;
    expect(shadowBar.getAttribute('aria-labelledby')).toBe(host.shadowRoot!.querySelector('.fui-MessageBarTitle')!.id);
    act(() => shadowRoot.unmount());
    host.remove();
  });

  it('points at nothing when it has no title, rather than at a title that is not there', async () => {
    await show(
      <MessageBar intent="info">
        <MessageBarBody>The fee is billed to the patient at the facility that booked the check-up.</MessageBarBody>
      </MessageBar>,
    );

    expect(bar().hasAttribute('aria-labelledby')).toBe(false);
    await expectNoAxeViolations(container);
  });

  it('follows a title that comes and goes', async () => {
    const withTitle = (title: boolean) =>
      show(
        <MessageBar intent="error">
          <MessageBarBody>
            {title && <MessageBarTitle>Could not save</MessageBarTitle>}
            The server did not answer.
          </MessageBarBody>
        </MessageBar>,
      );

    await withTitle(false);
    expect(bar().hasAttribute('aria-labelledby')).toBe(false);

    await withTitle(true);
    expect(bar().getAttribute('aria-labelledby')).toBe(container.querySelector('.fui-MessageBarTitle')!.id);
    await expectNoAxeViolations(container);

    await withTitle(false);
    expect(bar().hasAttribute('aria-labelledby')).toBe(false);
    await expectNoAxeViolations(container);
  });

  it('keeps a name the screen gives it', async () => {
    await show(
      <MessageBar intent="success" aria-label="Upload">
        <MessageBarBody>All 12 reports were uploaded.</MessageBarBody>
      </MessageBar>,
    );
    expect(bar().getAttribute('aria-label')).toBe('Upload');
    expect(bar().hasAttribute('aria-labelledby')).toBe(false);
    await expectNoAxeViolations(container);

    await show(
      <>
        <h2 id="claims-heading">Claims</h2>
        <MessageBar intent="warning" aria-labelledby="claims-heading">
          <MessageBarBody>Three claims wait for documents.</MessageBarBody>
        </MessageBar>
      </>,
    );
    expect(bar().getAttribute('aria-labelledby')).toBe('claims-heading');
    await expectNoAxeViolations(container);
  });

  it('announces each bar once, as before, though a bar with a title renders again to take its name', async () => {
    const announce = vi.fn();
    await show(
      <AnnounceProvider value={{ announce }}>
        <MessageBar intent="info">
          <MessageBarBody>
            <MessageBarTitle>Payment failed</MessageBarTitle> The card was declined.
          </MessageBarBody>
        </MessageBar>
        <MessageBar intent="warning">
          <MessageBarBody>The patient has an open bill at another facility.</MessageBarBody>
        </MessageBar>
      </AnnounceProvider>,
    );

    const groups = container.querySelectorAll('[role="group"]');
    expect(groups).toHaveLength(2);
    const [titled, untitled] = [...groups] as [Element, Element];
    expect(titled.getAttribute('aria-labelledby')).toBe(titled.querySelector('.fui-MessageBarTitle')!.id);
    expect(untitled.hasAttribute('aria-labelledby')).toBe(false);
    expect(announce.mock.calls).toEqual([
      ['Payment failed The card was declined.', { polite: true, alert: false }],
      ['The patient has an open bill at another facility.', { polite: false, alert: true }],
    ]);
  });
});
