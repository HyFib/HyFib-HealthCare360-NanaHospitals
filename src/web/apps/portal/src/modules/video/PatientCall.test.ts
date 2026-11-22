import type * as Core from '@hc360/core';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { TelehealthJoinResult, TelehealthMessageDto } from '@/lib/types';
import { PatientCall } from './PatientCall';
import { readRejoinCredential } from './rejoin';

/** The telehealth hub as the call sees it: it answers each method as the test says, and sends what the test sends. */
class FakeHub {
  state = 'Disconnected';
  private readonly handlers = new Map<string, ((payload: unknown) => void)[]>();
  private readonly reconnected: (() => void)[] = [];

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

  onreconnected(handler: () => void): () => void {
    this.reconnected.push(handler);
    return () => undefined;
  }

  onclose(): () => void {
    return () => undefined;
  }

  /** The hub sends `event` to this connection. */
  receive(event: string, payload?: unknown): void {
    this.handlers.get(event)?.forEach((handler) => handler(payload));
  }

  /** The connection dropped and SignalR connected again (a new connection on the server). */
  reconnect(): void {
    this.reconnected.forEach((handler) => handler());
  }
}

const fake = vi.hoisted(() => ({ hub: null as unknown }));
vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  createHubClient: () => fake.hub,
}));

function result(patch: Partial<TelehealthJoinResult> = {}): TelehealthJoinResult {
  return {
    sessionId: 'session-1',
    participantId: 'guest-1',
    role: 'Guest',
    status: 'WaitingRoom',
    admitted: false,
    scheduledStartAt: '2026-10-21T06:00:00Z',
    practitionerName: 'Dr. Rao',
    patientName: 'Asha',
    iceServers: [],
    waiting: [],
    recentMessages: [],
    ...patch,
  };
}

const missed: TelehealthMessageDto = {
  id: 'message-1',
  senderRole: 'Clinician',
  senderName: 'Dr. Rao',
  text: 'I will be with you in a minute',
  sentAt: '2026-10-21T06:02:00Z',
};

describe('PatientCall', () => {
  let call: PatientCall | null = null;

  afterEach(() => {
    call?.stop();
    sessionStorage.clear();
  });

  function start(...refreshed: TelehealthJoinResult[]): FakeHub {
    const answers = [...refreshed];
    const hub = new FakeHub((method) => (method === 'JoinAsGuest' ? result() : answers.shift()));
    fake.hub = hub;
    call = new PatientCall({
      sessionId: 'session-1',
      hubPath: '/hubs/telehealth',
      identity: { kind: 'guest', token: 't', name: 'Lakshmi' },
    });
    call.start();
    return hub;
  }

  it('goes into the call when told it missed being admitted, without joining again', async () => {
    const hub = start(result({ status: 'InProgress', admitted: true, recentMessages: [missed] }));
    await vi.waitFor(() => expect(call?.getSnapshot().phase).toBe('waiting'));

    // With several servers, Redis was away while the patient waited, and the doctor admitted them meanwhile.
    hub.receive('resync');

    await vi.waitFor(() => expect(call?.getSnapshot().phase).toBe('in-call'));
    expect(call?.getSnapshot().admitted).toBe(true);
    expect(call?.getSnapshot().messages).toEqual([missed]);
    expect(hub.invoke.mock.calls.map(([method]) => method)).toEqual(['JoinAsGuest', 'Refresh']);
  });

  it('ends the call when the consultation ended meanwhile', async () => {
    const hub = start(result({ status: 'Completed' }));
    await vi.waitFor(() => expect(call?.getSnapshot().phase).toBe('waiting'));

    hub.receive('resync');

    await vi.waitFor(() => expect(call?.getSnapshot().phase).toBe('ended'));
    expect(call?.getSnapshot().endReason).toBe('Completed');
  });
});

describe('PatientCall re-join credential', () => {
  let call: PatientCall | null = null;

  afterEach(() => {
    call?.stop();
    sessionStorage.clear();
  });

  /** A guest's call whose hub answers each JoinAsGuest with the next of `joins`. */
  function startGuest(...joins: TelehealthJoinResult[]): FakeHub {
    const answers = [...joins];
    const hub = new FakeHub((method) => (method === 'JoinAsGuest' ? answers.shift() : undefined));
    fake.hub = hub;
    call = new PatientCall({
      sessionId: 'session-1',
      hubPath: '/hubs/telehealth',
      identity: { kind: 'guest', token: 't', name: 'Lakshmi' },
    });
    call.start();
    return hub;
  }

  const joinArguments = (hub: FakeHub) =>
    hub.invoke.mock.calls.filter(([method]) => method === 'JoinAsGuest').map((args) => (args as unknown[]).slice(1));

  it('keeps the credential the hub gives this tab and presents it when it joins again after a drop', async () => {
    const hub = startGuest(
      result({ rejoinToken: 'her-credential' }),
      result({ participantId: 'guest-2', status: 'InProgress', admitted: true, rejoinToken: 'her-credential' }),
    );
    await vi.waitFor(() => expect(call?.getSnapshot().phase).toBe('waiting'));

    // Kept for this tab only, never in the address.
    expect(readRejoinCredential('session-1')).toBe('her-credential');
    expect(window.location.href).not.toContain('her-credential');

    // The doctor admitted her, then her mobile data dropped: SignalR connects again and the call joins again.
    hub.receive('admitted');
    hub.reconnect();

    await vi.waitFor(() => expect(joinArguments(hub)).toHaveLength(2));
    expect(joinArguments(hub)).toEqual([
      ['session-1', 't', null, 'Lakshmi'],
      ['session-1', 't', 'her-credential', 'Lakshmi'],
    ]);
    await vi.waitFor(() => expect(call?.getSnapshot().phase).toBe('in-call'));
  });

  it('presents a credential this tab kept from before, and keeps the new one a wait in the waiting room brings', async () => {
    sessionStorage.setItem('hc360:portal:tele-rejoin:session-1', 'old-credential');
    const hub = startGuest(result({ rejoinToken: 'new-credential' }));

    await vi.waitFor(() => expect(call?.getSnapshot().phase).toBe('waiting'));

    expect(joinArguments(hub)).toEqual([['session-1', 't', 'old-credential', 'Lakshmi']]);
    expect(readRejoinCredential('session-1')).toBe('new-credential');
  });

  it('tells a guest the doctor turned away, and forgets the credential', async () => {
    const hub = startGuest(result({ rejoinToken: 'his-credential' }));
    await vi.waitFor(() => expect(call?.getSnapshot().phase).toBe('waiting'));

    hub.receive('declined', { sessionId: 'session-1' });

    await vi.waitFor(() => expect(call?.getSnapshot().phase).toBe('ended'));
    expect(call?.getSnapshot().endReason).toBe('declined');
    expect(readRejoinCredential('session-1')).toBeNull();
  });

  it('tells a guest the doctor removed from the call, and keeps nothing of the call or the credential', async () => {
    const hub = startGuest(result({ status: 'InProgress', admitted: true, rejoinToken: 'his-credential' }));
    await vi.waitFor(() => expect(call?.getSnapshot().phase).toBe('in-call'));
    hub.receive('chatMessage', missed);
    expect(call?.getSnapshot().messages).toEqual([missed]);

    hub.receive('declined', { sessionId: 'session-1', removed: true });

    await vi.waitFor(() => expect(call?.getSnapshot().phase).toBe('ended'));
    expect(call?.getSnapshot().endReason).toBe('removed');
    expect(call?.getSnapshot().messages).toEqual([]);
    expect(readRejoinCredential('session-1')).toBeNull();
  });

  it('forgets the credential when the consultation ends', async () => {
    const hub = startGuest(result({ status: 'InProgress', admitted: true, rejoinToken: 'her-credential' }));
    await vi.waitFor(() => expect(call?.getSnapshot().phase).toBe('in-call'));

    hub.receive('sessionEnded', { status: 'Completed' });

    await vi.waitFor(() => expect(call?.getSnapshot().phase).toBe('ended'));
    expect(readRejoinCredential('session-1')).toBeNull();
  });
});

describe('PatientCall signalling', () => {
  let call: PatientCall | null = null;

  afterEach(() => {
    call?.stop();
    sessionStorage.clear();
    vi.unstubAllGlobals();
  });

  /** A guest the doctor has admitted, in the call. */
  function startInCall(): FakeHub {
    const hub = new FakeHub((method) =>
      method === 'JoinAsGuest'
        ? result({ status: 'InProgress', admitted: true, rejoinToken: 'her-credential' })
        : undefined,
    );
    fake.hub = hub;
    call = new PatientCall({
      sessionId: 'session-1',
      hubPath: '/hubs/telehealth',
      identity: { kind: 'guest', token: 't', name: 'Lakshmi' },
    });
    call.start();
    return hub;
  }

  it("takes the doctor's offer, and nothing another person on the patient's side sends", async () => {
    const peers = stubPeerConnection();
    const hub = startInCall();
    await vi.waitFor(() => expect(call?.getSnapshot().phase).toBe('in-call'));

    // A neighbour the doctor admitted by mistake tries to link to her browser, to see and hear her: ignored.
    hub.receive('offer', { from: 'guest-9', role: 'Guest', data: 'v=0 his offer' });
    hub.receive('iceCandidate', {
      from: 'guest-9',
      role: 'Guest',
      data: '{"candidate":"candidate:1 1 udp 1 192.0.2.9 50000 typ host","sdpMid":"0","sdpMLineIndex":0}',
    });
    hub.receive('offer', { from: 'doctor-1', role: 'Clinician', data: 'v=0 the doctor offers' });

    await vi.waitFor(() => expect(hub.send).toHaveBeenCalledWith('SendAnswer', 'session-1', 'v=0 her answer'));
    expect(peers).toHaveLength(1);
    expect(peers[0]?.remote).toEqual([{ type: 'offer', sdp: 'v=0 the doctor offers' }]);
    expect(peers[0]?.candidates).toEqual([]);
    expect(hub.send.mock.calls.filter((args) => (args as unknown[])[0] === 'SendAnswer')).toHaveLength(1);
  });
});

/** What a peer connection the call made was given: the offers it applied and the ICE candidates it added. */
interface FakePeer {
  remote: RTCSessionDescriptionInit[];
  candidates: RTCIceCandidateInit[];
}

/** Peer connections that take what the patient's side does when it answers an offer, and keep it for the test. */
function stubPeerConnection(): FakePeer[] {
  const peers: FakePeer[] = [];
  vi.stubGlobal(
    'RTCPeerConnection',
    class {
      onicecandidate = null;
      ontrack = null;
      onconnectionstatechange = null;
      signalingState = 'stable';
      connectionState = 'new';
      remoteDescription: RTCSessionDescriptionInit | null = null;
      localDescription: RTCSessionDescriptionInit | null = null;
      readonly remote: RTCSessionDescriptionInit[] = [];
      readonly candidates: RTCIceCandidateInit[] = [];

      constructor() {
        peers.push(this);
      }

      setRemoteDescription = vi.fn(async (description: RTCSessionDescriptionInit) => {
        this.remote.push(description);
        this.remoteDescription = description;
      });
      setLocalDescription = vi.fn(async () => {
        this.localDescription = { type: 'answer', sdp: 'v=0 her answer' };
      });
      addIceCandidate = vi.fn(async (candidate: RTCIceCandidateInit) => {
        this.candidates.push(candidate);
      });
      getTransceivers = () => [];
      getStats = vi.fn(async () => new Map());
      close = vi.fn();
    },
  );
  return peers;
}
