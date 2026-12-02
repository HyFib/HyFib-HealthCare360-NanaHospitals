import { create } from 'zustand';

/**
 * The app's real-time connection as this window opened it (the `/hubs/events` connection of RealtimeProvider). A
 * connection keeps the claims of the token it opened with, the facility among them: after a facility switch it would go
 * on getting the previous facility's events, and the new facility's topics would be refused to it, until its token
 * expired (review W-7). So the window that switches opens it again, with the session's token as it is now.
 */
export const useRealtimeConnection = create<{ generation: number }>(() => ({ generation: 0 }));

/** Opens the app's real-time connection again, with the token the session holds now. */
export function reconnectRealtime(): void {
  useRealtimeConnection.setState((state) => ({ generation: state.generation + 1 }));
}
