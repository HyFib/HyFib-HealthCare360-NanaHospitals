import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { act, render } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { useCallActivity } from '@/lib/sessionEnd';
import { CallScreen } from './CallScreen';
import type { CallPhase } from './PatientCall';

/**
 * The idle sign-out of a shared phone (P-1): a live consultation holds it off, and only while it is live. Once the call
 * has ended, or could not start, the session ends after a quiet spell again.
 */

/** The calls the screen makes, each one played by the phase the test sets. */
const calls = vi.hoisted(() => ({ current: null as null | { setPhase: (phase: string) => void } }));

vi.mock('./PatientCall', () => {
  class FakePatientCall {
    private state: Record<string, unknown>;
    private readonly listeners = new Set<() => void>();

    constructor() {
      this.state = {
        phase: 'connecting',
        joinError: null,
        hub: 'connected',
        admitted: false,
        sessionStatus: null,
        doctorName: 'Dr. Meera Iyer',
        scheduledStartAt: null,
        waitingSince: null,
        doctorPresent: false,
        messages: [],
        remoteStream: null,
        remoteAudioOnly: false,
        peer: 'idle',
        localStream: null,
        mediaProblem: null,
        micOn: false,
        cameraOn: false,
        audioOnly: false,
        quality: null,
        poorStreak: 0,
        endReason: null,
      };
      calls.current = {
        setPhase: (phase) => {
          this.state = { ...this.state, phase, endReason: phase === 'ended' ? 'Completed' : null };
          this.listeners.forEach((listener) => listener());
        },
      };
    }

    subscribe = (listener: () => void) => {
      this.listeners.add(listener);
      return () => this.listeners.delete(listener);
    };

    getSnapshot = () => this.state;
    start() {}
    stop() {}
    retry() {}
    leave() {}
  }
  return { PatientCall: FakePatientCall };
});

function openCall() {
  render(
    <FluentProvider theme={webLightTheme}>
      <CallScreen
        sessionId="0192a000-0000-7000-8000-0000000000aa"
        hubPath="/hubs/telehealth"
        identity={{ kind: 'patient' }}
        choice={{ audioDeviceId: null, videoDeviceId: null, audioOnly: false }}
        onRejoin={() => undefined}
      />
    </FluentProvider>,
  );
}

function enter(phase: CallPhase) {
  act(() => calls.current!.setPhase(phase));
}

const inCall = () => useCallActivity.getState().inCall;

beforeEach(() => {
  // The call's chat opens in a sheet, which asks how wide the screen is.
  vi.stubGlobal(
    'matchMedia',
    (query: string): MediaQueryList =>
      ({
        matches: false,
        media: query,
        onchange: null,
        addEventListener: () => undefined,
        removeEventListener: () => undefined,
        addListener: () => undefined,
        removeListener: () => undefined,
        dispatchEvent: () => false,
      }) as MediaQueryList,
  );
});

afterEach(() => {
  vi.unstubAllGlobals();
  useCallActivity.setState({ inCall: false });
});

describe('the idle sign-out around a video consultation', () => {
  it('is held off in the waiting room and during the call, and comes back once the call has ended', () => {
    openCall();
    expect(inCall()).toBe(false);

    enter('waiting');
    expect(inCall()).toBe(true);
    enter('in-call');
    expect(inCall()).toBe(true);

    enter('ended');
    expect(inCall()).toBe(false);
  });

  it('is not held off by a call that could not start', () => {
    openCall();

    enter('failed');

    expect(inCall()).toBe(false);
  });
});
