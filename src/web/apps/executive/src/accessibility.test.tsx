import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { configureAuth, useSession } from '@hc360/core';
import { expectNoAxeViolations } from '@hc360/ui/testing';
import { createFakeFetch, type FakeAnswers } from '@hc360/ui/testing/fake-api';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import { afterEach, beforeEach, describe, it, vi } from 'vitest';
import { App } from './App';
import { gatewayFetch } from './lib/gateway';
import { ANSWERS, MONTHLY_ONLY, signedIn } from './test/fixtures';

/**
 * Every part of the dashboard against axe-core in jsdom. Contrast, target sizes, focus and the width of a phone are
 * checked in a browser (a11y/pages.spec.ts).
 */

configureAuth({ clientType: 'executive', fetch: gatewayFetch });

function open(hash: string, answers: FakeAnswers = {}) {
  window.location.hash = hash;
  vi.stubGlobal('fetch', createFakeFetch({ 'POST /api/v1/auth/refresh': signedIn(), ...ANSWERS, ...answers }).fetch);
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <FluentProvider theme={webLightTheme}>
        <App />
      </FluentProvider>
    </QueryClientProvider>,
  );
}

describe('the parts of the dashboard, against WCAG 2.2 A/AA', () => {
  beforeEach(() => useSession.setState({ status: 'unknown', accessToken: null, user: null }));
  afterEach(() => {
    window.location.hash = '';
    vi.unstubAllGlobals();
  });

  it('the key figures', async () => {
    open('#figures');
    await screen.findByRole('button', { name: /^OP visits/ });
    await expectNoAxeViolations();
  });

  it('the list of reports', async () => {
    open('#reports');
    await screen.findByRole('button', { name: /^OP census/ });
    await expectNoAxeViolations();
  });

  it('a report with bars, filters and rows to open', async () => {
    open('#reports/op-census');
    await screen.findByRole('table', { name: 'OP census' });
    await expectNoAxeViolations();
  });

  it('a report by day', async () => {
    open('#reports/daily-revenue');
    await screen.findByRole('table', { name: 'Daily revenue' });
    await expectNoAxeViolations();
  });

  it('the monthly report, given alone', async () => {
    open('', { 'GET /api/v1/executive/access': MONTHLY_ONLY });
    await screen.findByRole('heading', { name: 'In-patients (IPD)' });
    await expectNoAxeViolations();
  });
});
