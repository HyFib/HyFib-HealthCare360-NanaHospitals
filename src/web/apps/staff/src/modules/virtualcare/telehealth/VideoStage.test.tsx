import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { formatTime } from '@hc360/core';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import type { AdmittedPerson, WaitingParticipant } from './api';
import type { CallState } from './TelehealthCall';
import { VideoStage } from './VideoStage';

// The console's main control while nobody is in the call: before it starts, and once the patient's connection dropped.
// The SMS link reaches whoever it is forwarded to, so the overlay lists everyone waiting, each by the name they gave and
// the time they joined, to admit or decline one by one, and warns, from the server's list of who is admitted, that they
// joined separately.

const lakshmi: WaitingParticipant = {
  participantId: 'guest-1',
  role: 'Guest',
  displayName: 'Lakshmi',
  joinedAt: '2026-10-21T06:02:00Z',
};
const neighbour: WaitingParticipant = {
  participantId: 'guest-2',
  role: 'Guest',
  displayName: 'Lakshmi',
  joinedAt: '2026-10-21T06:12:00Z',
};
const admittedEarlier: AdmittedPerson = {
  participantId: 'guest-1',
  role: 'Guest',
  displayName: 'Lakshmi',
  admittedAt: '2026-10-21T06:03:00Z',
  inCall: false,
  leftAt: '2026-10-21T06:11:00Z',
};

function callState(patch: Partial<CallState> = {}): CallState {
  return {
    phase: 'joined',
    joinError: null,
    hub: 'connected',
    participantId: 'doctor-1',
    sessionStatus: 'WaitingRoom',
    waiting: [],
    messages: [],
    remote: null,
    remoteStream: null,
    remoteAudioOnly: false,
    peer: 'idle',
    localStream: null,
    media: { status: 'unsupported', message: null, hasAudio: false, hasVideo: false },
    micOn: false,
    cameraOn: false,
    audioOnly: false,
    quality: null,
    poorStreak: 0,
    ...patch,
  };
}

function showStage(state: CallState, admitted: AdmittedPerson[] = []) {
  const onAdmit = vi.fn();
  const onDecline = vi.fn();
  render(
    <FluentProvider theme={webLightTheme}>
      <VideoStage
        state={state}
        patientName="Lakshmi Devi"
        earlyJoinMinutes={15}
        admitted={admitted}
        admitting={false}
        onAdmit={onAdmit}
        declining={false}
        onDecline={onDecline}
        onRetryJoin={() => undefined}
        onReconnectVideo={() => undefined}
      />
    </FluentProvider>,
  );
  return { onAdmit, onDecline };
}

describe('VideoStage', () => {
  it('lists everyone waiting, each by name and the time they joined, with Admit and Decline', () => {
    showStage(callState({ waiting: [lakshmi, neighbour] }));

    const queue = screen.getByRole('group', { name: 'Waiting to join' });
    expect(within(queue).getByText('2 people are waiting to join')).toBeInTheDocument();
    expect(within(queue).getByText(`Guest (SMS link) · joined ${formatTime(lakshmi.joinedAt)}`)).toBeInTheDocument();
    expect(within(queue).getByText(`Guest (SMS link) · joined ${formatTime(neighbour.joinedAt)}`)).toBeInTheDocument();
    for (const person of [lakshmi, neighbour]) {
      const when = formatTime(person.joinedAt);
      expect(within(queue).getByRole('button', { name: `Admit Lakshmi, joined ${when}` })).toBeInTheDocument();
      expect(within(queue).getByRole('button', { name: `Decline Lakshmi, joined ${when}` })).toBeInTheDocument();
    }
  });

  it('never offers one anonymous "Admit and start" for the first in the queue', () => {
    showStage(callState({ waiting: [lakshmi, neighbour] }));

    expect(screen.queryByRole('button', { name: /Admit and start/ })).not.toBeInTheDocument();
    expect(screen.queryByText(/is in the waiting room/)).not.toBeInTheDocument();
  });

  it('admits or declines the person chosen', async () => {
    const { onAdmit, onDecline } = showStage(callState({ waiting: [lakshmi, neighbour] }));

    await userEvent.click(
      screen.getByRole('button', { name: `Decline Lakshmi, joined ${formatTime(neighbour.joinedAt)}` }),
    );
    await userEvent.click(
      screen.getByRole('button', { name: `Admit Lakshmi, joined ${formatTime(lakshmi.joinedAt)}` }),
    );

    expect(onDecline).toHaveBeenCalledWith('guest-2');
    expect(onAdmit).toHaveBeenCalledWith('guest-1');
  });

  it('after the patient dropped, warns from the server that whoever waits joined separately', () => {
    // She was admitted at 06:03 and her mobile data dropped at 06:11; a second join of the link arrived at 06:12.
    showStage(callState({ sessionStatus: 'InProgress', waiting: [neighbour] }), [admittedEarlier]);

    expect(screen.getByText('1 person is waiting to join')).toBeInTheDocument();
    expect(
      screen.getByText(/Already admitted to this call: Lakshmi \(admitted .*, not connected since/),
    ).toBeInTheDocument();
    expect(screen.getByText(/comes back by themselves when it returns, without waiting/)).toBeInTheDocument();
  });

  it('says a patient who dropped comes back by themselves, while nobody waits', () => {
    showStage(callState({ sessionStatus: 'InProgress' }), [admittedEarlier]);

    expect(screen.getByText('Waiting for Lakshmi to reconnect')).toBeInTheDocument();
    expect(screen.getByText(/you do not need to admit them/)).toBeInTheDocument();
  });

  it('waits for the patient before anyone has joined', () => {
    showStage(callState());

    expect(screen.getByText('Waiting for Lakshmi Devi to join')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Admit/ })).not.toBeInTheDocument();
  });
});
