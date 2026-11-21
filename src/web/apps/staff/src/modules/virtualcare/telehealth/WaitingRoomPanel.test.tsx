import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { formatTime } from '@hc360/core';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import type { AdmittedPerson, WaitingParticipant } from './api';
import { WaitingRoomPanel } from './WaitingRoomPanel';

// The SMS link works for whoever it reaches: the patient is in the call, and her son forwarded the link to a neighbour,
// who opened it. He waits here as a new person, by the name he gave, whom the doctor admits or declines; and the warning
// that he joined separately comes from the server's list of who is admitted, so it stays when her connection drops.

const lakshmi: AdmittedPerson = {
  participantId: 'guest-1',
  role: 'Guest',
  displayName: 'Lakshmi',
  admittedAt: '2026-10-21T06:03:00Z',
  inCall: true,
  leftAt: null,
};
const neighbour: WaitingParticipant = {
  participantId: 'guest-2',
  role: 'Guest',
  displayName: 'Ravi',
  joinedAt: '2026-10-21T06:12:00Z',
};
const pretending: WaitingParticipant = {
  participantId: 'guest-3',
  role: 'Guest',
  displayName: 'Lakshmi',
  joinedAt: '2026-10-21T06:14:00Z',
};

function showPanel(props: Partial<Parameters<typeof WaitingRoomPanel>[0]> = {}) {
  const onAdmit = vi.fn();
  const onAdmitEach = vi.fn();
  const onDecline = vi.fn();
  const onRemove = vi.fn();
  render(
    <FluentProvider theme={webLightTheme}>
      <WaitingRoomPanel
        waiting={[neighbour, pretending]}
        session={undefined}
        admitted={[lakshmi]}
        canAdmit
        admitting={false}
        onAdmit={onAdmit}
        onAdmitEach={onAdmitEach}
        declining={false}
        onDecline={onDecline}
        removing={false}
        onRemove={onRemove}
        canResend={false}
        resending={false}
        onResend={() => undefined}
        {...props}
      />
    </FluentProvider>,
  );
  return { onAdmit, onAdmitEach, onDecline, onRemove };
}

describe('WaitingRoomPanel', () => {
  it('shows each person waiting by the name they gave and when they joined, to admit or decline', () => {
    showPanel();

    const room = screen.getByRole('group', { name: 'Waiting room' });
    expect(within(room).getByText('Ravi')).toBeInTheDocument();
    expect(within(room).getByText(new RegExp(`joined ${formatTime(neighbour.joinedAt)}`))).toBeInTheDocument();
    expect(within(room).getByText(new RegExp(`joined ${formatTime(pretending.joinedAt)}`))).toBeInTheDocument();
    expect(screen.getByRole('button', { name: `Admit Ravi, joined ${formatTime(neighbour.joinedAt)}` })).toBeEnabled();
    expect(
      screen.getByRole('button', { name: `Decline Lakshmi, joined ${formatTime(pretending.joinedAt)}` }),
    ).toBeEnabled();
  });

  it('declines or admits the one person chosen', async () => {
    const { onAdmit, onDecline } = showPanel();

    await userEvent.click(
      screen.getByRole('button', { name: `Decline Ravi, joined ${formatTime(neighbour.joinedAt)}` }),
    );
    await userEvent.click(
      screen.getByRole('button', { name: `Admit Lakshmi, joined ${formatTime(pretending.joinedAt)}` }),
    );

    expect(onDecline).toHaveBeenCalledWith('guest-2');
    expect(onAdmit).toHaveBeenCalledWith('guest-3');
  });

  it('warns, from the server, that whoever waits joined separately from the person admitted', () => {
    showPanel();

    expect(screen.getByText(/Already admitted to this call: Lakshmi/)).toBeInTheDocument();
    expect(screen.getByText(/Whoever is waiting joined separately/)).toBeInTheDocument();
  });

  it('keeps the warning once the patient has lost the connection, and says she comes back by herself', () => {
    showPanel({ admitted: [{ ...lakshmi, inCall: false, leftAt: '2026-10-21T06:15:00Z' }] });

    expect(
      screen.getByText(new RegExp(`Lakshmi \\(admitted ${formatTime(lakshmi.admittedAt)}, not connected since`)),
    ).toBeInTheDocument();
    expect(screen.getByText(/comes back by themselves when it returns, without waiting/)).toBeInTheDocument();
  });

  it('says nothing of the call when nobody has been admitted', () => {
    showPanel({ admitted: [], waiting: [neighbour] });

    expect(screen.queryByText(/Already admitted/)).not.toBeInTheDocument();
    expect(screen.queryByRole('group', { name: 'In this call' })).not.toBeInTheDocument();
  });

  it('admits everyone only once the doctor has seen each of them named, and only them', async () => {
    const { onAdmit, onAdmitEach } = showPanel();

    await userEvent.click(screen.getByRole('button', { name: 'Admit everyone…' }));

    const question = screen.getByRole('alertdialog', { name: 'Admit all 2 people waiting?' });
    expect(
      within(question).getByText(`Ravi · Guest (SMS link) · joined ${formatTime(neighbour.joinedAt)}`),
    ).toBeInTheDocument();
    expect(
      within(question).getByText(`Lakshmi · Guest (SMS link) · joined ${formatTime(pretending.joinedAt)}`),
    ).toBeInTheDocument();
    expect(onAdmitEach).not.toHaveBeenCalled();

    await userEvent.click(within(question).getByRole('button', { name: 'Admit all 2' }));

    expect(onAdmitEach).toHaveBeenCalledWith(['guest-2', 'guest-3']);
    expect(onAdmit).not.toHaveBeenCalled();
  });

  it('admits nobody when the doctor cancels "Admit everyone"', async () => {
    const { onAdmitEach } = showPanel();

    await userEvent.click(screen.getByRole('button', { name: 'Admit everyone…' }));
    await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));

    expect(onAdmitEach).not.toHaveBeenCalled();
  });

  it('offers no "Admit everyone" for one person waiting', () => {
    showPanel({ waiting: [neighbour] });

    expect(screen.queryByRole('button', { name: 'Admit everyone…' })).not.toBeInTheDocument();
  });

  it('removes a guest admitted by mistake from the call, once the doctor confirms', async () => {
    const intruder: AdmittedPerson = { ...lakshmi, participantId: 'guest-9', admittedAt: '2026-10-21T06:13:00Z' };
    const { onRemove } = showPanel({ admitted: [lakshmi, intruder], waiting: [] });

    const inCall = screen.getByRole('group', { name: 'In this call' });
    expect(within(inCall).getAllByText('Lakshmi')).toHaveLength(2);
    await userEvent.click(
      screen.getByRole('button', {
        name: `Remove Lakshmi, admitted ${formatTime(intruder.admittedAt)}, from the call`,
      }),
    );
    const question = screen.getByRole('alertdialog', { name: 'Remove Lakshmi from the call?' });
    expect(within(question).getByText(/comes back only if you admit them again/)).toBeInTheDocument();
    await userEvent.click(within(question).getByRole('button', { name: 'Remove from call' }));

    expect(onRemove).toHaveBeenCalledWith('guest-9');
  });

  it('offers no removal of a patient signed in to the portal, who comes back by themselves', () => {
    showPanel({ admitted: [{ ...lakshmi, role: 'Patient', displayName: 'Lakshmi Devi' }], waiting: [] });

    expect(screen.getByText('Lakshmi Devi')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Remove/ })).not.toBeInTheDocument();
  });

  it('offers neither admitting, declining nor removing to a screen not in the consultation', () => {
    showPanel({ canAdmit: false });

    expect(screen.queryByRole('button', { name: /Admit|Decline|Remove/ })).not.toBeInTheDocument();
  });
});
