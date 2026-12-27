import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { configureAuth, todayIso, useSession } from '@hc360/core';
import { createFakeFetch, type FakeAnswers } from '@hc360/ui/testing/fake-api';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { App } from './App';
import { gatewayFetch } from './lib/gateway';
import { periodRange } from './lib/periods';
import {
  ANSWERS,
  EVERYTHING,
  FACILITIES,
  KPIS,
  MONTHLY,
  MONTHLY_ONLY,
  OP_CENSUS_RESULT,
  signedIn,
} from './test/fixtures';

/**
 * The dashboard end to end in jsdom (session, sign-in, queries, cards), with the server replaced by a fake fetch: it signs
 * in with a password and then a code, says why the server refused, shows the figures, and forgets them when the session
 * ends.
 */

configureAuth({ clientType: 'executive', fetch: gatewayFetch });

function refusal(status: number, code: string, detail: string): Response {
  return new Response(JSON.stringify({ title: 'Refused', status, code, detail }), {
    status,
    headers: { 'content-type': 'application/problem+json' },
  });
}

/** What Cloudflare Access answers a request of the page's with once its sign-in has run out: nothing of HC360's in it. */
const gatewayAnswer = () =>
  new Response('Unauthorized', { status: 401, headers: { 'cf-ray': '8f1c2d3e4f5a6b7c-MAA' } });

/** The client each request said it came from (`X-HC360-Client`), by method and path. */
let clients: string[] = [];
/** The requests that did not ask Cloudflare Access for a 401 in place of its sign-in page. */
let unmarked: string[] = [];

function serve(answers: FakeAnswers) {
  const fake = createFakeFetch(answers);
  clients = [];
  unmarked = [];
  vi.stubGlobal('fetch', (input: RequestInfo | URL, init?: RequestInit) => {
    const url = new URL(
      typeof input === 'string' ? input : input instanceof URL ? input.href : input.url,
      'https://hc360.test',
    );
    const headers = new Headers(init?.headers);
    clients.push(`${(init?.method ?? 'GET').toUpperCase()} ${url.pathname} ${headers.get('X-HC360-Client')}`);
    if (headers.get('X-Requested-With') !== 'XMLHttpRequest') {
      unmarked.push(url.pathname);
    }
    return fake.fetch(input, init);
  });
  return fake;
}

function renderApp() {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={queryClient}>
      <FluentProvider theme={webLightTheme}>
        <App />
      </FluentProvider>
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  window.location.hash = '';
  localStorage.clear();
  sessionStorage.clear();
  useSession.setState({
    status: 'unknown',
    accessToken: null,
    expiresAt: null,
    user: null,
    locked: false,
    idleMinutes: null,
  });
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('executive dashboard', () => {
  it('signs in with the password and then a code, and shows the figures', async () => {
    const fake = serve({
      'POST /api/v1/auth/refresh': refusal(401, 'auth.session_ended', 'Your session has ended. Please sign in again.'),
      'POST /api/v1/auth/login': { mfaRequired: true, challengeId: 'challenge-1' },
      'POST /api/v1/auth/mfa': signedIn(),
      'GET /api/v1/executive/access': EVERYTHING,
      'GET /api/v1/executive/facilities': FACILITIES,
      'GET /api/v1/executive/kpis': KPIS,
    });
    const user = userEvent.setup();
    renderApp();

    await user.type(await screen.findByLabelText(/User name/), 'md');
    await user.type(screen.getByLabelText(/Password/), 'correct horse');
    await user.click(screen.getByRole('button', { name: 'Continue' }));
    await user.type(await screen.findByLabelText(/^Code/), '123 456');
    await user.click(screen.getByRole('button', { name: 'Sign in' }));

    const card = await screen.findByRole('button', { name: /^OP visits\s*2,480/ });
    expect(card).toHaveAttribute('aria-pressed', 'true');
    expect(within(card).getByText('Needs attention')).toBeInTheDocument();
    expect(within(card).getByText('+12.2%')).toBeInTheDocument();
    // Named by what it shows, so that it can be chosen by voice, and described in full.
    expect(card).toHaveAccessibleDescription(
      /^2,480\. Up 12\.2% on the previous period, which is better\. Needs attention: 2,480 against a target of 2,600/,
    );
    expect(screen.getByRole('button', { name: /^Revenue\s*₹1\.23 Cr/ })).toHaveAccessibleDescription(
      /^₹1,23,45,678\.00\. Down 5% on the previous period, which is worse\. /,
    );
    expect(
      screen.getByRole('img', { name: /^OP visits by day, .* against a daily target of 850\.$/ }),
    ).toBeInTheDocument();
    expect(screen.getByText(/Nana Hospitals, Main · 01 Dec 2026 – 03 Dec 2026/)).toBeInTheDocument();

    expect(fake.requests.find((r) => r.path === '/api/v1/auth/login')?.body).toEqual({
      userName: 'md',
      password: 'correct horse',
    });
    expect(fake.requests.find((r) => r.path === '/api/v1/auth/mfa')?.body).toEqual({
      challengeId: 'challenge-1',
      code: '123456',
    });
    const thisMonth = periodRange('thisMonth', todayIso());
    const kpis = fake.requests.find((r) => r.path === '/api/v1/executive/kpis');
    expect(kpis?.url.searchParams.get('from')).toBe(thisMonth.from);
    expect(kpis?.url.searchParams.get('to')).toBe(thisMonth.to);
    // Every request says it is the executive dashboard's, so the server knows whose cookie and limits apply.
    expect(clients.length).toBeGreaterThan(0);
    expect(clients.filter((c) => !c.endsWith(' executive'))).toEqual([]);
    expect(unmarked).toEqual([]);
    expect(fake.unanswered).toEqual([]);
  });

  it("says why the server refused the sign-in, in the server's words", async () => {
    serve({
      'POST /api/v1/auth/refresh': refusal(401, 'auth.session_ended', 'Your session has ended. Please sign in again.'),
      'POST /api/v1/auth/login': refusal(
        403,
        'auth.executive_mfa_required',
        'The executive dashboard asks for a code from your authenticator app at every sign-in. Set up two-step verification in HC360 at the hospital first.',
      ),
    });
    const user = userEvent.setup();
    renderApp();

    await user.type(await screen.findByLabelText(/User name/), 'md');
    await user.type(screen.getByLabelText(/Password/), 'correct horse');
    await user.click(screen.getByRole('button', { name: 'Continue' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      /Set up two-step verification in HC360 at the hospital first/,
    );
    expect(screen.queryByLabelText(/^Code/)).not.toBeInTheDocument();
  });

  it('asks for the password again when the code has expired', async () => {
    serve({
      'POST /api/v1/auth/refresh': refusal(401, 'auth.session_ended', 'Your session has ended. Please sign in again.'),
      'POST /api/v1/auth/login': { mfaRequired: true, challengeId: 'challenge-1' },
      'POST /api/v1/auth/mfa': refusal(
        401,
        'auth.challenge_expired',
        'This sign-in attempt has expired. Please start again.',
      ),
    });
    const user = userEvent.setup();
    renderApp();

    await user.type(await screen.findByLabelText(/User name/), 'md');
    await user.type(screen.getByLabelText(/Password/), 'correct horse');
    await user.click(screen.getByRole('button', { name: 'Continue' }));
    await user.type(await screen.findByLabelText(/^Code/), '000000');
    await user.click(screen.getByRole('button', { name: 'Sign in' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('This sign-in attempt has expired. Please start again.');
    expect(screen.getByLabelText(/Password/)).toHaveFocus();
  });

  it('keeps the focus on the field to correct after a refusal', async () => {
    serve({
      'POST /api/v1/auth/refresh': refusal(401, 'auth.session_ended', 'Your session has ended. Please sign in again.'),
      'POST /api/v1/auth/login': ({ body }: { body: unknown }) =>
        (body as { password: string }).password === 'correct horse'
          ? { mfaRequired: true, challengeId: 'challenge-1' }
          : refusal(401, 'auth.invalid_credentials', 'The user name or password is incorrect.'),
      'POST /api/v1/auth/mfa': refusal(401, 'auth.mfa_invalid', 'The code is incorrect.'),
    });
    const user = userEvent.setup();
    renderApp();
    const password = await screen.findByLabelText(/Password/);
    // Not on opening: a phone's keyboard would cover the page.
    expect(document.body).toHaveFocus();
    // Nothing to send yet: Enter, and the button, do nothing.
    await user.type(password, '{Enter}');
    await user.click(screen.getByRole('button', { name: 'Continue' }));
    expect(clients.filter((c) => c.startsWith('POST /api/v1/auth/login'))).toEqual([]);

    await user.type(screen.getByLabelText(/User name/), 'md');
    await user.type(password, 'wrong');
    await user.click(screen.getByRole('button', { name: 'Continue' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('The user name or password is incorrect.');
    expect(password).toHaveFocus();

    // What was typed is selected: typing takes its place.
    await user.keyboard('correct horse{Enter}');
    const code = await screen.findByLabelText(/^Code/);
    expect(code).toHaveFocus();
    await user.keyboard('000000{Enter}');
    expect(await screen.findByRole('alert')).toHaveTextContent('The code is incorrect.');
    expect(code).toHaveFocus();
    expect(code).toHaveValue('');
  });

  it('takes up the session from its cookie, shows another facility, and signs out', async () => {
    const fake = serve({
      'POST /api/v1/auth/refresh': signedIn(),
      'POST /api/v1/auth/logout': null,
      'GET /api/v1/executive/access': EVERYTHING,
      'GET /api/v1/executive/facilities': FACILITIES,
      'GET /api/v1/executive/kpis': KPIS,
    });
    const user = userEvent.setup();
    renderApp();

    await screen.findByRole('button', { name: /^OP visits\s*2,480/ });
    await user.selectOptions(screen.getByLabelText('Facility'), 'All facilities');
    await waitFor(() =>
      expect(
        fake.requests.some(
          (r) => r.path === '/api/v1/executive/kpis' && r.url.searchParams.get('facilityId') === 'all',
        ),
      ).toBe(true),
    );
    await user.selectOptions(screen.getByLabelText('Period'), 'Last month');
    const lastMonth = periodRange('lastMonth', todayIso());
    await waitFor(() =>
      expect(
        fake.requests.some(
          (r) => r.path === '/api/v1/executive/kpis' && r.url.searchParams.get('from') === lastMonth.from,
        ),
      ).toBe(true),
    );

    await user.click(screen.getByRole('button', { name: 'Sign out' }));

    expect(await screen.findByText('You are signed out.')).toBeInTheDocument();
    expect(screen.getByLabelText(/User name/)).toBeInTheDocument();
    expect(fake.requests.some((r) => r.method === 'POST' && r.path === '/api/v1/auth/logout')).toBe(true);
  });

  it('says so when the session ends, and keeps none of the figures', async () => {
    serve({
      'POST /api/v1/auth/refresh': signedIn(),
      'GET /api/v1/executive/access': EVERYTHING,
      'GET /api/v1/executive/facilities': FACILITIES,
      'GET /api/v1/executive/kpis': KPIS,
    });
    renderApp();
    await screen.findByRole('button', { name: /^OP visits\s*2,480/ });

    // Ended at the hospital, say: the next answer says the session is over.
    act(() => useSession.getState().clear());

    expect(await screen.findByText('Your session has ended. Sign in again to see the figures.')).toBeInTheDocument();
    expect(screen.queryByText('OP visits')).not.toBeInTheDocument();
  });

  it('signs out once nobody has used it for as long as the server allows, and keeps none of the figures', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const fake = serve({
      'POST /api/v1/auth/refresh': () => signedIn(),
      'POST /api/v1/auth/logout': null,
      'GET /api/v1/executive/access': EVERYTHING,
      'GET /api/v1/executive/facilities': FACILITIES,
      'GET /api/v1/executive/kpis': KPIS,
    });
    const pass = (minutes: number) => act(() => vi.advanceTimersByTimeAsync(minutes * 60_000));
    const sent = (path: string) => fake.requests.filter((r) => r.path === path).length;
    renderApp();
    await screen.findByRole('button', { name: /^OP visits\s*2,480/ });

    // A key pressed is use of the page: the 15 minutes start again.
    await pass(14);
    fireEvent.keyDown(document.body, { key: 'Tab' });
    await pass(14);
    expect(screen.getByRole('button', { name: /^OP visits\s*2,480/ })).toBeInTheDocument();
    // Reading the figures again and renewing the session, as the page has done by itself all along, is not.
    expect(sent('/api/v1/executive/kpis')).toBeGreaterThan(4);
    expect(sent('/api/v1/auth/refresh')).toBeGreaterThan(1);
    expect(sent('/api/v1/auth/logout')).toBe(0);

    await pass(1.5);
    expect(screen.getByText('You were signed out after 15 minutes without use.')).toBeInTheDocument();
    expect(screen.getByLabelText(/User name/)).toBeInTheDocument();
    expect(screen.queryByText('OP visits')).not.toBeInTheDocument();
    expect(sent('/api/v1/auth/logout')).toBe(1);
  });

  it('signs out a page left open on a phone that slept, before anyone can read or renew it', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const fake = serve({
      'POST /api/v1/auth/refresh': () => signedIn(),
      'POST /api/v1/auth/logout': null,
      'GET /api/v1/executive/access': EVERYTHING,
      'GET /api/v1/executive/facilities': FACILITIES,
      'GET /api/v1/executive/kpis': KPIS,
    });
    renderApp();
    await screen.findByRole('button', { name: /^OP visits\s*2,480/ });

    // Hours pass in which none of the page's timers run; then someone picks the phone up.
    vi.setSystemTime(Date.now() + 3 * 3_600_000);
    fireEvent.touchStart(document.body);

    expect(await screen.findByText('You were signed out after 15 minutes without use.')).toBeInTheDocument();
    expect(screen.queryByText('OP visits')).not.toBeInTheDocument();
    expect(fake.requests.filter((r) => r.path === '/api/v1/auth/logout')).toHaveLength(1);
    expect(fake.requests.filter((r) => r.path === '/api/v1/auth/refresh')).toHaveLength(1);
  });

  it('explains an account given none of the reports the figures come from', async () => {
    serve({
      'POST /api/v1/auth/refresh': signedIn(),
      'GET /api/v1/executive/access': EVERYTHING,
      'GET /api/v1/executive/facilities': {
        ...FACILITIES,
        facilities: FACILITIES.facilities.slice(0, 1),
        allFacilities: false,
      },
      'GET /api/v1/executive/kpis': refusal(403, 'auth.forbidden', 'You do not have permission to do this.'),
    });
    renderApp();

    expect(await screen.findByText('No headline figures for your account')).toBeInTheDocument();
    // One facility: nothing to choose.
    expect(screen.queryByLabelText('Facility')).not.toBeInTheDocument();
  });

  it('keeps the figures it has when they cannot be read again, and says so', async () => {
    const answers: FakeAnswers = {
      'POST /api/v1/auth/refresh': signedIn(),
      'GET /api/v1/executive/access': EVERYTHING,
      'GET /api/v1/executive/facilities': FACILITIES,
      'GET /api/v1/executive/kpis': KPIS,
    };
    serve(answers);
    const user = userEvent.setup();
    renderApp();
    await screen.findByRole('button', { name: /^OP visits\s*2,480/ });

    answers['GET /api/v1/executive/kpis'] = refusal(500, 'server.error', 'Something went wrong.');
    await user.click(screen.getByRole('button', { name: 'Read the figures again' }));

    expect(await screen.findByText(/^The figures could not be read again: these were updated /)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /^OP visits\s*2,480/ })).toBeInTheDocument();
  });

  it('takes the figures away once MIS is switched off at the hospital', async () => {
    const answers: FakeAnswers = {
      'POST /api/v1/auth/refresh': signedIn(),
      'GET /api/v1/executive/access': EVERYTHING,
      'GET /api/v1/executive/facilities': FACILITIES,
      'GET /api/v1/executive/kpis': KPIS,
    };
    serve(answers);
    const user = userEvent.setup();
    renderApp();
    await screen.findByRole('button', { name: /^OP visits\s*2,480/ });

    answers['GET /api/v1/executive/kpis'] = refusal(
      503,
      'feature.disabled',
      'MIS and BI are turned off for this hospital.',
    );
    await user.click(screen.getByRole('button', { name: 'Read the figures again' }));

    expect(await screen.findByText('MIS and BI are turned off for this hospital.')).toBeInTheDocument();
    expect(screen.queryByText('OP visits')).not.toBeInTheDocument();
  });

  it('shows a figure with no daily trend, and says why', async () => {
    serve({
      'POST /api/v1/auth/refresh': signedIn(),
      'GET /api/v1/executive/access': EVERYTHING,
      'GET /api/v1/executive/facilities': FACILITIES,
      'GET /api/v1/executive/kpis': KPIS,
    });
    const user = userEvent.setup();
    renderApp();

    const scrolled = vi.spyOn(Element.prototype, 'scrollIntoView');
    await user.click(await screen.findByRole('button', { name: /^Revenue\s/ }));

    // On a phone what was chosen shows far below the card: it is brought into view, and nothing was before.
    expect(scrolled).toHaveBeenCalledOnce();
    expect(scrolled.mock.contexts[0]).toHaveTextContent('Billed revenue, net of discounts.');
    expect(screen.getByRole('button', { name: /^Revenue\s/ })).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByText('Billed revenue, net of discounts.')).toBeInTheDocument();
    expect(screen.getByText('Choose a period of two days or more to see the daily trend.')).toBeInTheDocument();
  });

  it('says that there is no earlier figure only when there is none', async () => {
    const [first, ...others] = KPIS.kpis;
    serve({
      'POST /api/v1/auth/refresh': signedIn(),
      'GET /api/v1/executive/access': EVERYTHING,
      'GET /api/v1/executive/facilities': FACILITIES,
      'GET /api/v1/executive/kpis': {
        ...KPIS,
        // From 0 there is no percentage to give, but there is the figure.
        kpis: [
          { ...first, previous: 0, changePercent: null },
          ...others.map((k) => ({ ...k, previous: null, changePercent: null })),
        ],
      },
    });
    renderApp();

    const visits = await screen.findByRole('button', { name: /^OP visits/ });
    expect(visits).toHaveTextContent('Previous period 0');
    expect(visits).not.toHaveTextContent('No earlier figure');
    expect(screen.getByRole('button', { name: /^Revenue\s/ })).toHaveTextContent('No earlier figure');
  });

  it('opens a report from the list, narrows it with its filters, and goes back to the list', async () => {
    const fake = serve({ 'POST /api/v1/auth/refresh': signedIn(), ...ANSWERS });
    const user = userEvent.setup();
    renderApp();
    const run = (key: string) =>
      fake.requests
        .filter((r) => r.path.endsWith('/run'))
        .at(-1)
        ?.url.searchParams.get(key) ?? null;

    await user.click(await screen.findByRole('tab', { name: 'Reports' }));
    await user.type(await screen.findByLabelText('Find a report'), 'census');
    expect(screen.queryByRole('button', { name: /^Daily revenue/ })).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /^OP census/ }));

    expect(await screen.findByRole('heading', { name: 'OP census' })).toHaveFocus();
    const table = await screen.findByRole('table', { name: 'OP census' });
    expect(within(table).getByRole('row', { name: /^Total 2,480 37\.9%/ })).toBeInTheDocument();
    expect(run('period')).toBe('thisMonth');
    // The chart's figures are written beside its bars, one measure at a time.
    const bars = screen.getByRole('list', { name: 'Visits by department' });
    expect(within(bars).getAllByRole('listitem')[0]).toHaveTextContent('General Medicine1,480');
    await user.selectOptions(screen.getByLabelText('Show in the chart'), 'New patients');
    expect(screen.getByRole('list', { name: 'New patients by department' })).toHaveTextContent('42.5%');

    await user.selectOptions(screen.getByLabelText('Period'), 'Last month');
    await waitFor(() => expect(run('period')).toBe('lastMonth'));
    await user.click(screen.getByRole('combobox', { name: 'Department' }));
    await user.click(await screen.findByRole('option', { name: 'Orthopaedics' }));
    await waitFor(() => expect(run('departmentId')).toBe('d-ort'));
    await user.click(within(table).getByRole('button', { name: 'Visits' }));
    await waitFor(() => expect([run('sort'), run('desc')]).toEqual(['visits', 'true']));

    // Back, as a phone's own button does it: the list as it was left, and then the filters as they were.
    act(() => window.history.back());
    const item = await screen.findByRole('button', { name: /^OP census/ });
    expect(item).toHaveFocus();
    expect(screen.getByLabelText('Find a report')).toHaveValue('census');
    await user.click(item);
    expect(await screen.findByLabelText('Period')).toHaveValue('lastMonth');
    await user.click(screen.getByRole('button', { name: 'Clear the filters' }));
    expect(screen.getByLabelText('Period')).toHaveValue('thisMonth');
    expect(fake.unanswered).toEqual([]);
  });

  it('opens the report a row leads to, for that row', async () => {
    const fake = serve({ 'POST /api/v1/auth/refresh': signedIn(), ...ANSWERS });
    const user = userEvent.setup();
    window.location.hash = '#reports/op-census';
    renderApp();

    await user.click(await screen.findByRole('row', { name: 'Orthopaedics: Open its days' }));

    expect(await screen.findByRole('heading', { name: 'Daily revenue' })).toBeInTheDocument();
    expect(await screen.findByRole('img', { name: /^Net revenue by day/ })).toBeInTheDocument();
    expect(fake.requests.some((r) => r.path === '/api/v1/executive/reports/daily-revenue/run')).toBe(true);
  });

  it('starts at the first page when a row leads to the same report, narrowed', async () => {
    const fake = serve({
      'POST /api/v1/auth/refresh': signedIn(),
      ...ANSWERS,
      'GET /api/v1/executive/reports/op-census/run': ({ url }: { url: URL }) => ({
        ...OP_CENSUS_RESULT,
        page: Number(url.searchParams.get('page')),
        totalRows: 120,
        drillDown: { ...OP_CENSUS_RESULT.drillDown, reportId: 'op-census' },
      }),
    });
    const user = userEvent.setup();
    window.location.hash = '#reports/op-census';
    renderApp();
    const last = () => fake.requests.filter((r) => r.path.endsWith('/run')).at(-1)?.url.searchParams;

    await user.click(await screen.findByRole('button', { name: /next page/i }));
    await waitFor(() => expect(last()?.get('page')).toBe('2'));
    await user.click(await screen.findByRole('row', { name: /^Orthopaedics: / }));

    await waitFor(() => expect(last()?.get('departmentId')).toBe('d-ort'));
    expect(last()?.get('page')).toBe('1');
  });

  it("puts the server's message beside the filter it is about", async () => {
    serve({
      'POST /api/v1/auth/refresh': signedIn(),
      ...ANSWERS,
      'GET /api/v1/executive/reports/op-census/run': new Response(
        JSON.stringify({ title: 'Check the inputs', status: 400, errors: { period: ['Choose at most 366 days.'] } }),
        { status: 400, headers: { 'content-type': 'application/problem+json' } },
      ),
    });
    window.location.hash = '#reports/op-census';
    renderApp();

    expect(await screen.findByText('Choose at most 366 days.')).toBeInTheDocument();
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
  });

  it('says so when the address names a report that cannot be opened here', async () => {
    serve({ 'POST /api/v1/auth/refresh': signedIn(), ...ANSWERS });
    window.location.hash = '#reports/adverse-discharges';
    renderApp();

    expect(await screen.findByText(/That report is not one you can open here/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /^OP census/ })).toBeInTheDocument();
  });

  it('shows someone given the monthly report that alone, and asks the server for nothing else', async () => {
    const fake = serve({
      'POST /api/v1/auth/refresh': signedIn(),
      ...ANSWERS,
      'GET /api/v1/executive/access': MONTHLY_ONLY,
      'GET /api/v1/executive/monthly': ({ url }: { url: URL }) => ({
        ...MONTHLY,
        departmentName: url.searchParams.get('departmentId') ? 'Orthopaedics' : null,
      }),
    });
    const user = userEvent.setup();
    // Not even when the address asks for it.
    window.location.hash = '#reports/op-census';
    renderApp();
    const asked = (key: string) =>
      fake.requests
        .filter((r) => r.path === '/api/v1/executive/monthly')
        .at(-1)
        ?.url.searchParams.get(key) ?? null;

    expect(await screen.findByRole('button', { name: /^Discharges\s*61/ })).toHaveTextContent('−12.9%');
    expect(screen.queryByRole('tab')).not.toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Out-patients (OPD)' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'In-patients (IPD)' })).toBeInTheDocument();
    expect(screen.getByText(/01 Dec 2026 – 03 Dec 2026, compared with 01 Nov 2026 – 03 Nov 2026/)).toBeInTheDocument();
    const today = todayIso();
    expect(asked('month')).toBe(`${today.slice(0, 7)}-01`);

    const months = screen.getByLabelText('Month');
    const before = within(months).getAllByRole<HTMLOptionElement>('option')[1]!;
    await user.selectOptions(months, before);
    await waitFor(() => expect(asked('month')).toBe(before.value));
    await user.click(screen.getByRole('combobox', { name: 'Department' }));
    await user.click(await screen.findByRole('option', { name: 'Orthopaedics' }));
    await waitFor(() => expect(asked('departmentId')).toBe('d-ort'));
    expect(await screen.findByText(/^Nana Hospitals, Main · Orthopaedics · /)).toBeInTheDocument();
    // A department belongs to a facility.
    await user.selectOptions(screen.getByLabelText('Facility'), 'Nana Hospitals, East');
    await waitFor(() => expect([asked('facilityId'), asked('departmentId')]).toEqual(['f-east', null]));

    const paths = new Set(fake.requests.map((r) => r.path).filter((path) => path.startsWith('/api/v1/executive/')));
    expect([...paths].sort()).toEqual([
      '/api/v1/executive/access',
      '/api/v1/executive/facilities',
      '/api/v1/executive/lookups/departments',
      '/api/v1/executive/monthly',
    ]);
  });

  it('says so when the account was given the sign-in and nothing to see', async () => {
    serve({
      'POST /api/v1/auth/refresh': signedIn(),
      'GET /api/v1/executive/access': { reports: false, monthly: false },
    });
    renderApp();

    expect(await screen.findByText('Nothing to show for your account')).toBeInTheDocument();
    expect(screen.queryByRole('tab')).not.toBeInTheDocument();
  });

  it("says so when HC360 did not take the token of the address's own sign-in", async () => {
    // ListenerGateMiddleware's refusal: no words, but HC360's (its correlation id).
    const refused = () => new Response(null, { status: 403, headers: { 'X-Correlation-Id': 'c-1' } });
    serve({ 'POST /api/v1/auth/refresh': refused, 'POST /api/v1/auth/login': refused });
    const user = userEvent.setup();
    renderApp();

    await user.type(await screen.findByLabelText(/User name/), 'md');
    await user.type(screen.getByLabelText(/Password/), 'x');
    await user.click(screen.getByRole('button', { name: 'Continue' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(/This address refused the sign-in/);
  });

  it("says that the hospital's server cannot be reached when the tunnel answers in its place", async () => {
    serve({
      'POST /api/v1/auth/refresh': refusal(401, 'auth.session_ended', 'Your session has ended. Please sign in again.'),
      // Cloudflare's answer while no cloudflared runs at the hospital: a page of its own.
      'POST /api/v1/auth/login': new Response('<html>error code: 1033</html>', {
        status: 530,
        headers: { 'content-type': 'text/html' },
      }),
    });
    const user = userEvent.setup();
    renderApp();

    await user.type(await screen.findByLabelText(/User name/), 'md');
    await user.type(screen.getByLabelText(/Password/), 'correct horse');
    await user.click(screen.getByRole('button', { name: 'Continue' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(/The hospital's server cannot be reached/);
  });

  it('asks for the page to be opened again once the sign-in in front of the address has run out', async () => {
    const answers: FakeAnswers = {
      'POST /api/v1/auth/refresh': signedIn(),
      'GET /api/v1/executive/access': EVERYTHING,
      'GET /api/v1/executive/facilities': FACILITIES,
      'GET /api/v1/executive/kpis': KPIS,
    };
    serve(answers);
    const user = userEvent.setup();
    renderApp();
    await screen.findByRole('button', { name: /^OP visits\s*2,480/ });

    answers['GET /api/v1/executive/kpis'] = gatewayAnswer;
    await user.click(screen.getByRole('button', { name: 'Read the figures again' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Your sign-in to this address has run out.');
    expect(screen.getByRole('button', { name: 'Open again' })).toHaveFocus();
    expect(screen.queryByText('OP visits')).not.toBeInTheDocument();
    expect(screen.queryByLabelText(/User name/)).not.toBeInTheDocument();
  });

  it('keeps a sign-out that the sign-in in front stopped, to tell HC360 later', async () => {
    const answers: FakeAnswers = {
      'POST /api/v1/auth/refresh': signedIn(),
      'GET /api/v1/executive/access': EVERYTHING,
      'GET /api/v1/executive/facilities': FACILITIES,
      'GET /api/v1/executive/kpis': KPIS,
      'POST /api/v1/auth/logout': gatewayAnswer,
    };
    const fake = serve(answers);
    const user = userEvent.setup();
    const page = renderApp();
    await user.click(await screen.findByRole('button', { name: 'Sign out' }));
    await screen.findByRole('button', { name: 'Open again' });
    page.unmount();

    // Opened again, past the sign-in in front: the session is still open on the server, and must not be taken up.
    answers['POST /api/v1/auth/logout'] = null;
    fake.requests.length = 0;
    useSession.setState({ status: 'unknown', accessToken: null, expiresAt: null, user: null, locked: false });
    renderApp();

    expect(await screen.findByLabelText(/User name/)).toBeInTheDocument();
    expect(fake.requests.map((r) => r.path)).toEqual(['/api/v1/auth/logout']);
  });

  it("does not take HC360's own refusals for the sign-in in front", async () => {
    const answers: FakeAnswers = {
      'POST /api/v1/auth/refresh': signedIn(),
      'GET /api/v1/executive/access': EVERYTHING,
      'GET /api/v1/executive/facilities': FACILITIES,
      'GET /api/v1/executive/kpis': KPIS,
    };
    serve(answers);
    const user = userEvent.setup();
    renderApp();
    await screen.findByRole('button', { name: /^OP visits\s*2,480/ });

    // An access token no longer taken: the bearer handler's answer has no words, only HC360's correlation id.
    answers['GET /api/v1/executive/kpis'] = () =>
      new Response(null, { status: 401, headers: { 'X-Correlation-Id': 'c-2' } });
    answers['POST /api/v1/auth/refresh'] = refusal(401, 'auth.session_ended', 'Your session has ended.');
    await user.click(screen.getByRole('button', { name: 'Read the figures again' }));

    expect(await screen.findByText('Your session has ended. Sign in again to see the figures.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Open again' })).not.toBeInTheDocument();
  });
});
