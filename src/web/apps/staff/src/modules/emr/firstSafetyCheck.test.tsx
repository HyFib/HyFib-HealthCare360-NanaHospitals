import type * as Core from '@hc360/core';
import type { PagedResult } from '@hc360/core';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { CLINICAL_ANSWERS, ENCOUNTER_ID } from '@/test/accessibility/fixtures/clinical';
import { fakeServer, openScreen, paged, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import type { PrescriptionDto, PrescriptionListItem } from './prescriptionsApi';
import type { SafetyCheckResponse } from './safety';

// N2 (functional review of 4 December 2026): the first "Check safety" on a new prescription saves it as a draft first.
// Saving refetched the patient's prescriptions, which then held the new draft; the consultation waited for that draft's
// details and, meanwhile, gave the editor's place to a spinner, so the editor and the check it had run went, and only a
// second press showed the result. Here the consultation's read of the new draft is held: the editor must stay, with the
// check on screen, before the answer comes and after.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const LIST_PATH = '/api/v1/clinical/prescriptions';
const LISTED = (CLINICAL_ANSWERS[`GET ${LIST_PATH}`] as PagedResult<PrescriptionListItem>).items;
const DRAFT_ITEM = LISTED.find((p) => p.status === 'Draft')!;
const DRAFT_PATH = `${LIST_PATH}/${DRAFT_ITEM.id}`;
/** The draft the server saves: the fixture's draft, as the first version of a new prescription. */
const SAVED: PrescriptionDto = { ...(CLINICAL_ANSWERS[`GET ${DRAFT_PATH}`] as PrescriptionDto), version: 1 };
const CLEAN: SafetyCheckResponse = {
  isBlocked: false,
  requiresAcknowledgement: false,
  hasControlledDrugs: false,
  alerts: [],
};

let letGo: () => void = () => undefined;

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
});

afterEach(() => {
  letGo();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('the first safety check of a new prescription', SCREEN_TESTS, () => {
  it('stays on screen while the consultation reads the draft it saved', async () => {
    const held = new Promise<PrescriptionDto>((resolve) => (letGo = () => resolve(SAVED)));
    let created = false;
    const server = fakeServer({
      ...CLINICAL_ANSWERS,
      // No draft in this consultation until the editor saves one.
      [`GET ${LIST_PATH}`]: () => paged(created ? LISTED : LISTED.filter((p) => p.status !== 'Draft')),
      [`POST ${LIST_PATH}`]: () => {
        created = true;
        return SAVED;
      },
      [`GET ${DRAFT_PATH}`]: () => held,
      [`POST ${DRAFT_PATH}/check`]: CLEAN,
    });
    const user = userEvent.setup();
    openScreen(`/emr/encounters/${ENCOUNTER_ID}`);

    await user.click(await screen.findByRole('button', { name: /^Template medicines/ }, SLOW));
    await user.click(screen.getByRole('button', { name: 'Check safety' }));

    // The draft is saved, the prescriptions are read again and now hold it, its details are asked for (and held), and
    // the check has run on the server.
    const asked = (method: string, path: string) =>
      server.requests.filter((r) => r.method === method && r.path === path).length;
    await waitFor(() => {
      expect(asked('POST', LIST_PATH)).toBe(1);
      expect(asked('GET', LIST_PATH)).toBeGreaterThanOrEqual(2);
      expect(asked('GET', DRAFT_PATH)).toBeGreaterThanOrEqual(1);
      expect(asked('POST', `${DRAFT_PATH}/check`)).toBe(1);
    }, SLOW);

    expect(await screen.findByText('Safety check passed', {}, { timeout: 10_000 })).toBeInTheDocument();
    expect(screen.queryByText('Loading the prescription…')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Sign prescription' })).toBeEnabled();

    letGo();
    await waitFor(() => expect(screen.queryByText('Loading the prescription…')).not.toBeInTheDocument());
    expect(screen.getByText('Safety check passed')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Sign prescription' })).toBeEnabled();
  });
});
