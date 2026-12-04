import { HubConnectionBuilder, HubConnectionState, type HubConnection } from '@microsoft/signalr';
import { useQueryClient } from '@tanstack/react-query';
import { createContext, useContext, useEffect, useEffectEvent, useState, type ReactNode } from 'react';
import { useConnection } from '../connection/connection';
import { hubLogger, RESYNC } from './hub';

export interface RealtimeEnvelope<T = unknown> {
  topic: string;
  name: string;
  payload: T;
  at: string;
}

type Handler = (envelope: RealtimeEnvelope) => void;

/** Refetches the server asks for are spread over this long, so the screens told together do not all refetch at once. */
const RESYNC_SPREAD_MS = 3_000;

/**
 * One SignalR connection per app (/hubs/events). Reconnects forever with backoff (hospital WiFi drops are
 * normal), re-subscribes topics after reconnecting and asks React Query to refetch everything so screens
 * never show stale queues or bed boards (SRS DED-09). That includes starting again after the connection closed
 * for good, which SignalR does not count as a reconnect, and the server saying events were lost while the connection
 * stayed open (`resync`: with several servers, Redis, through which every event passes, was away, SCAL-02), when it
 * re-subscribes topics first too: one subscribed to meanwhile was not joined.
 */
export class RealtimeClient {
  private readonly connection: HubConnection;
  private readonly topics = new Map<string, number>();
  private readonly handlers = new Set<Handler>();
  private startPromise: Promise<void> | null = null;
  /** A stop under way: a start waits for it, so the connection it closes is not taken for one dropped. */
  private stopping: Promise<void> | null = null;
  private stopped = false;
  // Each stop() moves it on, so a start still waiting for an earlier stop gives way to a later one.
  private generation = 0;
  /** Events may have been missed: the connection closed, or a start failed, since it was last connected. */
  private missedEvents = false;
  private resyncTimer: ReturnType<typeof setTimeout> | null = null;

  constructor(
    url: string,
    accessTokenFactory: () => string | Promise<string>,
    private readonly onReconnected: () => void,
  ) {
    this.connection = new HubConnectionBuilder()
      .withUrl(url, { accessTokenFactory })
      .withAutomaticReconnect({
        nextRetryDelayInMilliseconds: (context) => {
          const steps = [0, 2000, 5000, 10000, 20000];
          return (steps[context.previousRetryCount] ?? 30000) + Math.random() * 1000;
        },
      })
      .configureLogging(hubLogger)
      .build();

    this.connection.on('event', (envelope: RealtimeEnvelope) => this.handlers.forEach((handler) => handler(envelope)));
    this.connection.on(RESYNC, () => this.resyncSoon());
    this.connection.onreconnecting(() => useConnection.getState().setRealtime('reconnecting'));
    this.connection.onreconnected(async () => {
      useConnection.getState().setRealtime('connected');
      await this.resubscribe();
      this.onReconnected();
    });
    this.connection.onclose(() => {
      useConnection.getState().setRealtime('disconnected');
      if (!this.stopped) {
        this.missedEvents = true;
      }
      this.retryLater();
    });
  }

  start(): Promise<void> {
    this.startPromise ??= (async () => {
      const generation = this.generation;
      await this.stopping;
      if (generation !== this.generation) {
        // Stopped again while this start waited (the screen locked during a facility switch): stay stopped.
        this.startPromise = null;
        return;
      }
      this.stopped = false;
      try {
        useConnection.getState().setRealtime('connecting');
        await this.connection.start();
        useConnection.getState().setRealtime('connected');
        await this.resubscribe();
        // Started again after the connection closed (automatic reconnection gave up, or the first start failed):
        // events sent meanwhile were missed, so screens refresh as they do after a reconnect.
        if (this.missedEvents) {
          this.missedEvents = false;
          this.onReconnected();
        }
      } catch {
        useConnection.getState().setRealtime('disconnected');
        if (!this.stopped) {
          this.missedEvents = true;
        }
        this.retryLater();
      } finally {
        this.startPromise = null;
      }
    })();
    return this.startPromise;
  }

  async stop(): Promise<void> {
    this.stopped = true;
    this.generation++;
    if (this.resyncTimer !== null) {
      clearTimeout(this.resyncTimer);
      this.resyncTimer = null;
    }
    const stopping = this.connection.stop();
    this.stopping = stopping;
    try {
      await stopping;
    } finally {
      if (this.stopping === stopping) {
        this.stopping = null;
      }
    }
  }

  subscribe(topic: string): () => void {
    this.topics.set(topic, (this.topics.get(topic) ?? 0) + 1);
    if (this.connection.state === HubConnectionState.Connected && this.topics.get(topic) === 1) {
      void this.connection.invoke('Subscribe', topic).catch(() => undefined);
    }
    return () => {
      const count = (this.topics.get(topic) ?? 1) - 1;
      if (count <= 0) {
        this.topics.delete(topic);
        if (this.connection.state === HubConnectionState.Connected) {
          void this.connection.invoke('Unsubscribe', topic).catch(() => undefined);
        }
      } else {
        this.topics.set(topic, count);
      }
    };
  }

  onEvent(handler: Handler): () => void {
    this.handlers.add(handler);
    return () => this.handlers.delete(handler);
  }

  /**
   * The server said events were lost though this connection stayed open (`resync`): catch up as after a reconnect, within a
   * few seconds at a moment of this screen's own, and once for several said close together (every server says so).
   */
  private resyncSoon(): void {
    if (this.resyncTimer !== null || this.stopped) {
      return;
    }
    this.resyncTimer = setTimeout(() => {
      this.resyncTimer = null;
      void this.resync();
    }, Math.random() * RESYNC_SPREAD_MS);
  }

  /**
   * Subscribes again, then refreshes. A topic this screen subscribed to while Redis was away was not joined (the server
   * undoes a subscription that fails, and the screen took no notice): subscribing again first means its events arrive
   * from then on, and the refresh shows what was missed before.
   */
  private async resync(): Promise<void> {
    if (this.stopped) {
      return;
    }
    await this.resubscribe();
    if (!this.stopped) {
      this.onReconnected();
    }
  }

  /** Starts again in 5 seconds, unless the app stopped the connection (signed out) before or during the wait. */
  private retryLater(): void {
    if (this.stopped) {
      return;
    }
    setTimeout(() => {
      if (!this.stopped) {
        void this.start();
      }
    }, 5000);
  }

  private async resubscribe(): Promise<void> {
    await Promise.all(
      [...this.topics.keys()].map((topic) => this.connection.invoke('Subscribe', topic).catch(() => undefined)),
    );
  }
}

const RealtimeContext = createContext<RealtimeClient | null>(null);

/**
 * `accessTokenFactory` is called on every (re)connect and must return the *current* token (read it from the
 * session store, as the shell does); it is captured once when the provider mounts. A change of `connectionKey` (the
 * session's facility, say) stops the connection and opens it again with the token as it is then, so it carries the new
 * claims; the screens below stay as they are, with what was typed in them, and keep what they follow.
 */
export function RealtimeProvider({
  accessTokenFactory,
  enabled,
  connectionKey,
  children,
}: {
  accessTokenFactory: () => string;
  enabled: boolean;
  connectionKey?: string;
  children: ReactNode;
}) {
  const queryClient = useQueryClient();
  const [client] = useState(
    () => new RealtimeClient('/hubs/events', accessTokenFactory, () => void queryClient.invalidateQueries()),
  );

  useEffect(() => {
    if (!enabled) {
      return;
    }
    void client.start();
    return () => void client.stop();
  }, [client, enabled, connectionKey]);

  return <RealtimeContext.Provider value={client}>{children}</RealtimeContext.Provider>;
}

/** Runs `handler` for events on `topic` (and optionally a specific event name) while the component is mounted. */
export function useRealtimeEvent<T = unknown>(
  topic: string | null | undefined,
  eventName: string | null,
  handler: (payload: T, envelope: RealtimeEnvelope<T>) => void,
): void {
  const client = useContext(RealtimeContext);
  const onEnvelope = useEffectEvent(handler);

  useEffect(() => {
    if (!client || !topic) {
      return;
    }
    const unsubscribe =
      topic.startsWith('user:') || topic.startsWith('facility:') ? () => undefined : client.subscribe(topic);
    const off = client.onEvent((envelope) => {
      if (envelope.topic === topic && (!eventName || envelope.name === eventName)) {
        onEnvelope(envelope.payload as T, envelope as RealtimeEnvelope<T>);
      }
    });
    return () => {
      off();
      unsubscribe();
    };
  }, [client, topic, eventName]);
}
