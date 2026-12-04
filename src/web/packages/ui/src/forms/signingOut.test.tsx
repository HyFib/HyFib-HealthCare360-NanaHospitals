import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import {
  askToLeaveWith,
  confirmSigningOut,
  LEAVE_KEEPING_DRAFT,
  SIGN_OUT_DISCARDING_DRAFTS,
  useLeaveGuard,
  wouldLoseChanges,
  type LeaveGuardOptions,
  type LeaveQuestion,
} from './unsavedChanges';

// Signing out removes the user's drafts from this computer (SRS DED-10), so it never says a draft is kept: it asks its
// own question, which says they go, even when no form on the screen has changes but drafts are kept (review W-6).

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

let container: HTMLDivElement;
let root: Root;

beforeEach(() => {
  container = document.createElement('div');
  document.body.append(container);
  root = createRoot(container);
});

afterEach(() => {
  act(() => root.unmount());
  container.remove();
});

function Form(props: LeaveGuardOptions) {
  useLeaveGuard(props);
  return null;
}

/** The app's LeaveGuard as the staff app's asks: the question given, else the forms' own. */
function asking(answer: boolean) {
  const asked: (LeaveQuestion | undefined)[] = [];
  const stop = askToLeaveWith((_, question) => {
    asked.push(question);
    return Promise.resolve(answer);
  });
  return { asked, stop };
}

describe('confirmSigningOut', () => {
  it('asks a form that keeps a draft with the question that says the drafts go, not that a draft is kept', async () => {
    const { asked, stop } = asking(true);
    try {
      act(() => root.render(<Form dirty leaveQuestion={LEAVE_KEEPING_DRAFT} />));

      await expect(confirmSigningOut()).resolves.toBe(true);

      expect(asked).toEqual([SIGN_OUT_DISCARDING_DRAFTS]);
      expect(SIGN_OUT_DISCARDING_DRAFTS.destructive).toBe(true);
      expect(String(SIGN_OUT_DISCARDING_DRAFTS.body)).toContain('removes');
      // Chosen: the navigation to the sign-in page that follows does not ask again.
      expect(wouldLoseChanges()).toBe(false);
    } finally {
      stop();
    }
  });

  it('asks when drafts are kept though no form on the screen has changes', async () => {
    const { asked, stop } = asking(false);
    try {
      act(() => root.render(<Form dirty={false} />));

      await expect(confirmSigningOut(true)).resolves.toBe(false);

      expect(asked).toEqual([SIGN_OUT_DISCARDING_DRAFTS]);
    } finally {
      stop();
    }
  });

  it('goes on without asking when nothing is unsaved and no draft is kept', async () => {
    const { asked, stop } = asking(false);
    try {
      act(() => root.render(<Form dirty={false} />));

      await expect(confirmSigningOut(false)).resolves.toBe(true);

      expect(asked).toEqual([]);
    } finally {
      stop();
    }
  });
});
