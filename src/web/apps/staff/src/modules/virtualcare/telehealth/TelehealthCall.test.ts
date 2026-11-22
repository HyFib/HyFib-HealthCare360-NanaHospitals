import type * as Core from '@hc360/core';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { TelehealthJoinResult, TelehealthMessageDto, TelehealthSessionDetail, WaitingParticipant } from './api';
import { TelehealthCall } from './TelehealthCall';

/** The telehealth hub as the call sees it: it answers each method as the test says, and sends what the test sends. */
class FakeHub {
  state = 'Disconnected';
  private readonly handlers = new Map<string, ((payload: unknown) => void)[]>();

  constructor(private readonly answer: (method: string) => unknown) {}

  readonly start = vi.fn(async () => {
    this.state = 'Connected';
  });
  readonly stop = vi.fn(async () => {
    this.state = 'Disconnected';
  });
  readonly invoke = vi.fn(async (method: string) => this.answer(method));
  readonly send = vi.fn(async () => undefined);

  on(event: string, handler: (payload: unknown) => void): () => void {
    this.handlers.set(event, [...(this.handlers.get(event) ?? []), handler]);
    return () =>
      this.handlers.set(
        event,
        (this.handlers.get(event) ?? []).filter((h) => h !== handler),
      );
  }

  onreconnecting(): () => void {
    return () => undefined;
  }

  onreconnected(): () => void {
    return () => undefined;
  }

  onclose(): () => void {
    return () => undefined;
  }

  /** The hub sends `event` to this connection. */
  receive(event: string, payload?: unknown): void {
    this.handlers.get(event)?.forEach((handler) => handler(payload));
  }
}

const fake = vi.hoisted(() => ({
  hub: null as unknown,
  /** Whether the staff app runs in HC360 Desktop, whose notifications the call shows while it is in the background. */
  desktop: false,
  notify: vi.fn(async (_title: string, _body: string) => undefined),
}));
vi.mock('@hc360/core', async (importOriginal) => {
  const core = await importOriginal<typeof Core>();
  return {
    ...core,
    createHubClient: () => fake.hub,
    bridge: {
      ...core.bridge,
      get isDesktop() {
        return fake.desktop;
      },
      notify: fake.notify,
    },
  };
});

function result(patch: Partial<TelehealthJoinResult> = {}): TelehealthJoinResult {
  return {
    sessionId: 'session-1',
    participantId: 'doctor-1',
    role: 'Clinician',
    status: 'WaitingRoom',
    admitted: true,
    scheduledStartAt: '2026-10-21T06:00:00Z',
    practitionerName: 'Dr. Rao',
    patientName: 'Asha Verma',
    iceServers: [],
    waiting: [],
    recentMessages: [],
    ...patch,
  };
}

const waiting: WaitingParticipant = {
  participantId: 'patient-1',
  role: 'Patient',
  displayName: 'Asha',
  joinedAt: '2026-10-21T06:01:00Z',
};
const missed: TelehealthMessageDto = {
  id: 'message-1',
  senderRole: 'Patient',
  senderName: 'Asha',
  text: 'I am in the waiting room',
  sentAt: '2026-10-21T06:01:30Z',
};

describe('TelehealthCall', () => {
  let call: TelehealthCall | null = null;

  afterEach(() => {
    call?.stop();
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
    fake.desktop = false;
    fake.notify.mockClear();
  });

  function start(refreshed: TelehealthJoinResult): FakeHub {
    const hub = new FakeHub((method) => (method === 'JoinAsClinician' ? result() : refreshed));
    fake.hub = hub;
    call = new TelehealthCall({
      sessionId: 'session-1',
      hubPath: '/hubs/telehealth',
      iceServers: [],
      loadSession: vi.fn(),
      onSessionChanged: vi.fn(),
    });
    call.start();
    return hub;
  }

  it('reads the consultation again when told it missed messages, without joining again', async () => {
    const hub = start(result({ waiting: [waiting], recentMessages: [missed] }));
    await vi.waitFor(() => expect(call?.getSnapshot().phase).toBe('joined'));

    // With several servers, Redis was away while the call stayed connected.
    hub.receive('resync');

    await vi.waitFor(() => expect(call?.getSnapshot().messages).toEqual([missed]));
    expect(call?.getSnapshot().waiting).toEqual([waiting]);
    expect(hub.invoke.mock.calls.map(([method]) => method)).toEqual(['JoinAsClinician', 'Refresh']);
  });

  it('hangs up when the consultation ended meanwhile', async () => {
    const hub = start(result({ status: 'Completed' }));
    await vi.waitFor(() => expect(call?.getSnapshot().phase).toBe('joined'));

    hub.receive('resync');

    await vi.waitFor(() => expect(call?.getSnapshot().phase).toBe('ended'));
    expect(call?.getSnapshot().sessionStatus).toBe('Completed');
  });

  it('shows a second join of the link as a new person waiting, and turns them away', async () => {
    const hub = start(result());
    await vi.waitFor(() => expect(call?.getSnapshot().phase).toBe('joined'));

    // The patient is in the call; somebody else opens the forwarded link.
    const neighbour: WaitingParticipant = {
      participantId: 'guest-2',
      role: 'Guest',
      displayName: 'Asha',
      joinedAt: '2026-10-21T06:12:00Z',
    };
    hub.receive('waitingRoomChanged', waiting);
    hub.receive('waitingRoomChanged', neighbour);
    expect(call?.getSnapshot().waiting).toEqual([waiting, neighbour]);

    await call?.decline('guest-2');

    // Declined as someone waiting: someone another screen admitted meanwhile is not removed from the call by it.
    expect(hub.invoke).toHaveBeenLastCalledWith('Decline', 'session-1', 'guest-2', false);
    expect(call?.getSnapshot().waiting).toEqual([waiting]);
  });

  it('tells the doctor in the background that someone is waiting, never that it is the patient', async () => {
    const hub = start(result());
    await vi.waitFor(() => expect(call?.getSnapshot().phase).toBe('joined'));
    fake.desktop = true;
    vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('hidden');

    // Whoever opens the link waits, the patient or a neighbour it was forwarded to: the toast cannot tell which.
    hub.receive('waitingRoomChanged', { ...waiting, participantId: 'guest-2', role: 'Guest', displayName: 'Ravi' });

    expect(fake.notify).toHaveBeenCalledExactlyOnceWith(
      'Waiting room',
      'Someone is in the waiting room for your video consultation.',
    );
    expect(fake.notify.mock.calls.flat().join(' ')).not.toMatch(/patient|Ravi/i);
  });

  it('removes a guest admitted by mistake from the call', async () => {
    const hub = start(result());
    await vi.waitFor(() => expect(call?.getSnapshot().phase).toBe('joined'));

    await call?.removeFromCall('guest-2');

    expect(hub.invoke).toHaveBeenLastCalledWith('Decline', 'session-1', 'guest-2', true);
  });

  it('admits each person "Admit everyone" named, one by one, and nobody else', async () => {
    const hub = start(result());
    await vi.waitFor(() => expect(call?.getSnapshot().phase).toBe('joined'));
    // The second person left while the doctor read the list.
    hub.invoke.mockImplementation(async (...args: unknown[]) => {
      if (args[0] === 'Admit' && args[2] === 'guest-2') {
        throw new Error('Nobody is waiting to be admitted.');
      }
      return undefined;
    });

    await call?.admitEach(['patient-1', 'guest-2', 'guest-3']);

    const admits = hub.invoke.mock.calls.filter(([method]) => method === 'Admit');
    expect(admits).toEqual([
      ['Admit', 'session-1', 'patient-1'],
      ['Admit', 'session-1', 'guest-2'],
      ['Admit', 'session-1', 'guest-3'],
    ]);
    expect(admits.some((call) => (call as unknown[])[2] === null)).toBe(false);
  });

  it('fails "Admit everyone" only when nobody could be admitted', async () => {
    const hub = start(result());
    await vi.waitFor(() => expect(call?.getSnapshot().phase).toBe('joined'));
    hub.invoke.mockImplementation(async (...args: unknown[]) => {
      if (args[0] === 'Admit') {
        throw new Error('Nobody is waiting to be admitted.');
      }
      return undefined;
    });

    await expect(call?.admitEach(['guest-2', 'guest-3'])).rejects.toThrow('Nobody is waiting');
  });

  it('keeps an entry the same browser took over where it was in the queue, under the name it gives now', async () => {
    const hub = start(result());
    await vi.waitFor(() => expect(call?.getSnapshot().phase).toBe('joined'));
    const neighbour: WaitingParticipant = {
      participantId: 'guest-2',
      role: 'Guest',
      displayName: 'Ravi',
      joinedAt: '2026-10-21T06:12:00Z',
    };
    hub.receive('waitingRoomChanged', waiting);
    hub.receive('waitingRoomChanged', neighbour);

    hub.receive('waitingRoomChanged', { ...waiting, displayName: 'Asha Verma' });

    expect(call?.getSnapshot().waiting).toEqual([{ ...waiting, displayName: 'Asha Verma' }, neighbour]);
  });

  it('shows the patient still in the call again once the guest it was showing is removed', async () => {
    // The doctor admitted a second "Lakshmi" by mistake, whose video replaced hers, then removed him from the call.
    const stillIn = { participants: [seat('guest-1', null), seat('guest-9', '2026-10-21T06:20:00Z')] };
    const loadSession = vi
      .fn()
      .mockRejectedValueOnce(new Error('offline'))
      .mockResolvedValue(stillIn as unknown as TelehealthSessionDetail);
    const hub = new FakeHub((method) => (method === 'JoinAsClinician' ? result({ status: 'InProgress' }) : undefined));
    fake.hub = hub;
    stubPeerConnection();
    call = new TelehealthCall({ sessionId: 'session-1', hubPath: '/hubs/telehealth', iceServers: [], loadSession });
    call.start();
    await vi.waitFor(() => expect(call?.getSnapshot().phase).toBe('joined'));
    hub.receive('participantJoined', { participantId: 'guest-9', role: 'Guest', name: 'Lakshmi' });
    expect(call.getSnapshot().remote?.participantId).toBe('guest-9');

    hub.receive('participantLeft', { participantId: 'guest-9', role: 'Guest' });

    await vi.waitFor(() => expect(call?.getSnapshot().remote?.participantId).toBe('guest-1'));
  });

  it("closes the video link to a guest it removed at once, without waiting for the room's word", async () => {
    // With several servers and the backplane away, participantLeft never comes: the removed guest must not go on seeing
    // and hearing the doctor meanwhile.
    const stillIn = { participants: [seat('guest-1', null), seat('guest-9', '2026-10-21T06:20:00Z')] };
    const loadSession = vi
      .fn()
      .mockRejectedValueOnce(new Error('offline'))
      .mockResolvedValue(stillIn as unknown as TelehealthSessionDetail);
    const hub = new FakeHub((method) => (method === 'JoinAsClinician' ? result({ status: 'InProgress' }) : undefined));
    fake.hub = hub;
    const closed = stubPeerConnection();
    call = new TelehealthCall({ sessionId: 'session-1', hubPath: '/hubs/telehealth', iceServers: [], loadSession });
    call.start();
    await vi.waitFor(() => expect(call?.getSnapshot().phase).toBe('joined'));
    hub.receive('participantJoined', { participantId: 'guest-9', role: 'Guest', name: 'Lakshmi' });
    expect(call.getSnapshot().remote?.participantId).toBe('guest-9');
    const before = closed();

    await call.removeFromCall('guest-9');

    expect(hub.invoke).toHaveBeenLastCalledWith('Decline', 'session-1', 'guest-9', true);
    expect(closed()).toBe(before + 1);
    await vi.waitFor(() => expect(call?.getSnapshot().remote?.participantId).toBe('guest-1'));
  });

  it("reads the server's list of who is admitted again when a patient comes into the call or drops out of it", async () => {
    const onSessionChanged = vi.fn();
    const hub = new FakeHub((method) => (method === 'JoinAsClinician' ? result({ status: 'InProgress' }) : undefined));
    fake.hub = hub;
    call = new TelehealthCall({
      sessionId: 'session-1',
      hubPath: '/hubs/telehealth',
      iceServers: [],
      loadSession: vi.fn().mockRejectedValue(new Error('offline')),
      onSessionChanged,
    });
    stubPeerConnection();
    call.start();
    await vi.waitFor(() => expect(call?.getSnapshot().phase).toBe('joined'));
    onSessionChanged.mockClear();

    hub.receive('participantJoined', { participantId: 'guest-1', role: 'Guest', name: 'Asha' });
    expect(onSessionChanged).toHaveBeenCalledTimes(1);

    hub.receive('participantLeft', { participantId: 'guest-1', role: 'Guest' });
    expect(onSessionChanged).toHaveBeenCalledTimes(2);
    expect(call.getSnapshot().remote).toBeNull();
  });
});

/**
 * A peer connection that only takes the calls the doctor's side makes before the patient answers. Returns how many peer
 * connections have been closed so far.
 */
function stubPeerConnection(): () => number {
  let closed = 0;
  vi.stubGlobal(
    'RTCPeerConnection',
    class {
      onicecandidate = null;
      ontrack = null;
      onconnectionstatechange = null;
      onnegotiationneeded = null;
      addTransceiver = vi.fn(() => ({ sender: { replaceTrack: vi.fn() } }));
      close = vi.fn(() => {
        closed++;
      });
    },
  );
  return () => closed;
}

/** A patient-side seat of the session as the server lists it: in the call, or gone at `leftAt`. */
function seat(id: string, leftAt: string | null) {
  return {
    id,
    role: 'Guest',
    displayName: 'Lakshmi',
    joinedAt: id === 'guest-1' ? '2026-10-21T06:02:00Z' : '2026-10-21T06:12:00Z',
    admittedAt: id === 'guest-1' ? '2026-10-21T06:03:00Z' : '2026-10-21T06:13:00Z',
    leftAt,
  };
}
