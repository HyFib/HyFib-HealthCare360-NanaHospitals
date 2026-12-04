import type * as Core from '@hc360/core';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { CLINICAL_ANSWERS, ENCOUNTER_ID } from '@/test/accessibility/fixtures/clinical';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import type { EncounterDetail } from './api';

// The consultation of an open note the signed-in doctor may not write (maker-checker, slice 15): a colleague's, which
// only its author or a doctor covering for them writes and signs. The server says so (mayWrite, maySign); the workspace
// shows the note to read, offers no Save or Sign, and starts the doctor's own note for the patient's visit instead.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const ENCOUNTER_KEY = `GET /api/v1/emr/encounters/${ENCOUNTER_ID}`;
const OWN_NOTE = '0192a000-0000-7000-8000-00000000f0e1';
const theNote = CLINICAL_ANSWERS[ENCOUNTER_KEY] as EncounterDetail;

let server: ReturnType<typeof fakeServer>;

function serve(encounter: EncounterDetail) {
  server = fakeServer({
    ...CLINICAL_ANSWERS,
    [ENCOUNTER_KEY]: encounter,
    'POST /api/v1/emr/encounters': { ...theNote, id: OWN_NOTE, practitionerName: 'Dr. Meera Iyer', version: 1 },
  });
}

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe("another doctor's open note", SCREEN_TESTS, () => {
  it('is shown to read, without Save or Sign, and the doctor starts their own note for the visit', async () => {
    serve({ ...theNote, practitionerName: 'Dr. Rahul Verma', mayWrite: false, maySign: false });
    const { router } = openScreen(`/emr/encounters/${ENCOUNTER_ID}`);

    expect(await screen.findByText("This note is Dr. Rahul Verma's", {}, SLOW)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Sign encounter' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Saved?$/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Dictate with AI' })).not.toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Start my own note' }));

    await waitFor(() => expect(router.state.location.pathname).toBe(`/emr/encounters/${OWN_NOTE}`), SLOW);
    const started = server.requests.filter((r) => r.method === 'POST' && r.path === '/api/v1/emr/encounters');
    expect(started).toHaveLength(1);
    expect(started[0]!.body).toMatchObject({
      patientId: theNote.patientId,
      visitId: theNote.visitId,
      type: 'OutPatient',
    });
  });

  it('is written, not signed, by an account that writes for its doctor', async () => {
    serve({ ...theNote, mayWrite: true, maySign: false });
    openScreen(`/emr/encounters/${ENCOUNTER_ID}`);

    expect(
      await screen.findByText(`You write this note for ${theNote.practitionerName}, who signs it.`, {}, SLOW),
    ).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Saved' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Sign encounter' })).not.toBeInTheDocument();
  });
});
