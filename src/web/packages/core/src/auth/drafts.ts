import { create } from 'zustand';

/*
 * Drafts (SRS DED-10): what a user has typed into a form and not yet saved, kept so that a WiFi drop, a crash or an
 * accidental close never loses it.
 *
 * Forms read and write them in memory. They are kept on this computer encrypted (audit P10): AES-GCM, under a key the
 * server gives each signed-in user (AuthResult.draftKey), with the draft's storage key as associated data so one draft
 * cannot stand in for another. The key is the same in each of the user's sessions, so a draft typed before a crash or an
 * outage opens again once they sign in again, even when their session ended meanwhile. It never leaves memory: the
 * computer holds only ciphertext, which someone else signed in on the same Windows account cannot read. Until the key
 * comes (a locked session, or a page without WebCrypto) drafts are kept in memory only.
 *
 * They go when their own user signs out, having been asked (`clearDrafts`). Nobody else takes them: not someone ending a
 * locked session for the computer ("Not Asha? Sign out"), and not another user signing in here, during an outage say.
 * They stay, sealed under their user's key, for that user's next sign-in. Another user's kept drafts go once they are
 * `DRAFT_KEPT_DAYS` old, or, oldest first, when the computer has no room to keep the signed-in user's.
 */

const DRAFT_PREFIX = 'hc360:draft:';

/** How long a user's drafts stay on this computer while they do not sign in here. */
export const DRAFT_KEPT_DAYS = 14;

const DAY_MS = 86_400_000;

/** Where a user's draft of one form is kept. */
export function draftStorageKey(userId: string, key: string): string {
  return `${DRAFT_PREFIX}${userId}:${key}`;
}

/** A draft as the computer holds it. */
interface SealedDraft {
  v: 2;
  iv: string;
  data: string;
  /** When it was kept, in ms since 1970: outside what is sealed, so another user's sign-in can expire it unopened. */
  at?: number;
}

interface OpenDrafts {
  userId: string;
  key: Promise<CryptoKey | null>;
}

let current: OpenDrafts | null = null;
const memory = new Map<string, string>();
const encoder = new TextEncoder();
const decoder = new TextDecoder();

/** Whose drafts are open: a form opened before they were looks again once they are. */
export const useDrafts = create<{ openFor: string | null }>(() => ({ openFor: null }));

/**
 * The drafts as forms use them, like localStorage: read from memory, and kept on the computer encrypted once the user's
 * key has come.
 */
export const draftStorage: Pick<Storage, 'getItem' | 'setItem' | 'removeItem'> = {
  getItem: (storageKey) => memory.get(storageKey) ?? null,
  setItem: (storageKey, value) => {
    memory.set(storageKey, value);
    void keep(storageKey, value);
  },
  removeItem: (storageKey) => {
    memory.delete(storageKey);
    // Until the user's drafts are open, the one kept on the computer has not been read: a form that found none in
    // memory may not take it away.
    const openFor = useDrafts.getState().openFor;
    if (openFor === null || !storageKey.startsWith(draftStorageKey(openFor, ''))) {
      return;
    }
    try {
      localStorage.removeItem(storageKey);
    } catch {
      // Storage unavailable: nothing to remove.
    }
  },
};

/**
 * Opens the user's drafts with the key the server gave them. Those kept on the computer are read into memory, any an
 * older HC360 kept unencrypted are kept again encrypted, and so are any typed before the key came. Another user's
 * drafts, if open, are closed first. Those another user left on the computer (their session ended without their signing
 * out, say during an outage, or someone signed them out of a locked screen) stay, sealed, for them: only those
 * `DRAFT_KEPT_DAYS` old go, and any an older HC360 kept for them unencrypted, which nobody else may read.
 */
export async function openDrafts(userId: string, draftKey: string): Promise<void> {
  if (current?.userId === userId) {
    return;
  }
  if (current) {
    closeDrafts();
  }
  const prefix = draftStorageKey(userId, '');
  for (const storageKey of [...memory.keys()]) {
    if (!storageKey.startsWith(prefix)) {
      memory.delete(storageKey);
    }
  }
  expireOthers(prefix, Date.now());
  const drafts: OpenDrafts = { userId, key: importKey(draftKey) };
  current = drafts;
  const key = await drafts.key;
  if (current !== drafts) {
    return;
  }
  if (!key) {
    // Without WebCrypto the kept drafts cannot be read, so they stay closed; new ones are kept in memory only.
    return;
  }
  for (const storageKey of storedKeys(prefix)) {
    // One typed since the app started is newer than the one kept.
    if (memory.has(storageKey)) {
      continue;
    }
    const value = await unseal(key, storageKey, stored(storageKey));
    if (current !== drafts) {
      return;
    }
    if (value !== null && !memory.has(storageKey)) {
      memory.set(storageKey, value);
    }
  }
  for (const [storageKey, value] of memory) {
    if (storageKey.startsWith(prefix)) {
      void keep(storageKey, value);
    }
  }
  useDrafts.setState({ openFor: userId });
}

/** Forgets the key and the drafts in memory. Those kept on the computer stay, for their user's next sign-in. */
export function closeDrafts(): void {
  current = null;
  memory.clear();
  useDrafts.setState({ openFor: null });
}

/**
 * Removes a user's drafts, from memory and from the computer: when they sign out themselves, having been asked. By
 * default the user whose drafts are open. Other users' drafts stay, sealed under their own keys, for their next sign-in.
 * (A session the server ended, or that someone else signed out, keeps them, closed: `closeDrafts`.)
 */
export function clearDrafts(userId: string | null | undefined = current?.userId): void {
  closeDrafts();
  if (!userId) {
    return;
  }
  for (const storageKey of storedKeys(draftStorageKey(userId, ''))) {
    removeStored(storageKey);
  }
}

/**
 * Whether the user has drafts here: typed since the app started, open, or kept on the computer, sealed. Signing out
 * removes them (`clearDrafts`), so the app asks first, saying so, even when no form on the screen has changes: a form
 * left earlier was told its draft is kept (review W-6).
 */
export function hasDrafts(userId: string | null | undefined): boolean {
  if (!userId) {
    return false;
  }
  const prefix = draftStorageKey(userId, '');
  return [...memory.keys()].some((storageKey) => storageKey.startsWith(prefix)) || storedKeys(prefix).length > 0;
}

/**
 * Goes through the drafts other users left on the computer. Those older than `DRAFT_KEPT_DAYS` go, and so do any an older
 * HC360 kept unencrypted (clinical text nobody else may read, and which only its own user's key could seal again). Those
 * an older HC360 kept sealed without a time are given this one, so they go `DRAFT_KEPT_DAYS` from now.
 */
function expireOthers(ownPrefix: string, now: number): void {
  for (const storageKey of storedKeys(DRAFT_PREFIX)) {
    if (storageKey.startsWith(ownPrefix)) {
      continue;
    }
    const sealed = sealedOf(stored(storageKey));
    if (!sealed) {
      removeStored(storageKey);
    } else if (sealed.at === undefined) {
      try {
        localStorage.setItem(storageKey, JSON.stringify({ ...sealed, at: now }));
      } catch {
        // No room to stamp it: it stays as it is, and is stamped at the next sign-in.
      }
    } else if (now - sealed.at >= DRAFT_KEPT_DAYS * DAY_MS) {
      removeStored(storageKey);
    }
  }
}

/** A kept draft as the computer holds it, sealed; null when it is not one (absent, or kept unencrypted). */
function sealedOf(kept: string | null): SealedDraft | null {
  if (!kept) {
    return null;
  }
  try {
    const sealed = JSON.parse(kept) as Partial<SealedDraft> | null;
    return sealed?.v === 2 && typeof sealed.iv === 'string' && typeof sealed.data === 'string'
      ? { v: 2, iv: sealed.iv, data: sealed.data, at: typeof sealed.at === 'number' ? sealed.at : undefined }
      : null;
  } catch {
    return null;
  }
}

/**
 * Keeps a sealed draft on the computer. When there is no room, other users' kept drafts make room, oldest first: the
 * signed-in user is typing now, and theirs are older. Nothing is removed for any other failure (storage switched off,
 * say), which room would not cure.
 */
function storeMakingRoom(storageKey: string, value: string, ownPrefix: string): void {
  for (;;) {
    try {
      localStorage.setItem(storageKey, value);
      return;
    } catch (error) {
      const oldest = isQuotaExceeded(error) ? oldestOther(ownPrefix) : null;
      if (!oldest) {
        throw error;
      }
      removeStored(oldest);
    }
  }
}

/** The kept draft of another user that was kept longest ago; one kept without a time counts as the oldest. */
function oldestOther(ownPrefix: string): string | null {
  let oldest: { storageKey: string; at: number } | null = null;
  for (const storageKey of storedKeys(DRAFT_PREFIX)) {
    if (storageKey.startsWith(ownPrefix)) {
      continue;
    }
    const at = sealedOf(stored(storageKey))?.at ?? 0;
    if (!oldest || at < oldest.at) {
      oldest = { storageKey, at };
    }
  }
  return oldest?.storageKey ?? null;
}

function isQuotaExceeded(error: unknown): boolean {
  return (
    error instanceof DOMException &&
    (error.name === 'QuotaExceededError' || error.name === 'NS_ERROR_DOM_QUOTA_REACHED')
  );
}

function removeStored(storageKey: string): void {
  try {
    localStorage.removeItem(storageKey);
  } catch {
    // Storage unavailable: nothing to remove.
  }
}

/** Keeps a draft on the computer encrypted, unless a newer one replaced it meanwhile or the drafts were closed. */
async function keep(storageKey: string, value: string): Promise<void> {
  const drafts = current;
  if (!drafts) {
    return;
  }
  const ownPrefix = draftStorageKey(drafts.userId, '');
  const key = storageKey.startsWith(ownPrefix) ? await drafts.key : null;
  if (!key) {
    return;
  }
  try {
    const sealed = await seal(key, storageKey, value);
    if (current === drafts && memory.get(storageKey) === value) {
      storeMakingRoom(storageKey, JSON.stringify({ ...sealed, at: Date.now() }), ownPrefix);
    }
  } catch {
    // No room even so, or private mode: the draft is kept in memory only.
  }
}

async function seal(key: CryptoKey, storageKey: string, value: string): Promise<SealedDraft> {
  const iv = crypto.getRandomValues(new Uint8Array(12));
  const data = await crypto.subtle.encrypt(
    { name: 'AES-GCM', iv, additionalData: encoder.encode(storageKey) },
    key,
    encoder.encode(value),
  );
  return { v: 2, iv: toBase64(iv), data: toBase64(new Uint8Array(data)) };
}

/** A kept draft, decrypted, or as an older HC360 kept it, unencrypted. Null when it cannot be read with this key. */
async function unseal(key: CryptoKey, storageKey: string, kept: string | null): Promise<string | null> {
  if (!kept) {
    return null;
  }
  try {
    const sealed = JSON.parse(kept) as Partial<SealedDraft> | null;
    if (sealed?.v !== 2) {
      return kept;
    }
    const value = await crypto.subtle.decrypt(
      { name: 'AES-GCM', iv: fromBase64(sealed.iv ?? ''), additionalData: encoder.encode(storageKey) },
      key,
      fromBase64(sealed.data ?? ''),
    );
    return decoder.decode(value);
  } catch {
    return null;
  }
}

async function importKey(draftKey: string): Promise<CryptoKey | null> {
  try {
    return await crypto.subtle.importKey('raw', fromBase64(draftKey), 'AES-GCM', false, ['encrypt', 'decrypt']);
  } catch {
    // No WebCrypto (a page not served over HTTPS), or not a key: drafts are kept in memory only.
    return null;
  }
}

/** Another of the app's windows kept or removed one of the user's drafts: the same here. */
async function fromAnotherWindow(event: StorageEvent): Promise<void> {
  const drafts = current;
  if (!drafts || (event.key !== null && !event.key.startsWith(draftStorageKey(drafts.userId, '')))) {
    return;
  }
  if (event.key === null) {
    // The other window cleared everything it keeps.
    memory.clear();
    return;
  }
  if (event.newValue === null) {
    memory.delete(event.key);
    return;
  }
  const key = await drafts.key;
  const value = key ? await unseal(key, event.key, event.newValue) : null;
  if (value !== null && current === drafts) {
    memory.set(event.key, value);
  }
}

if (typeof window !== 'undefined') {
  window.addEventListener('storage', (event) => void fromAnotherWindow(event));
}

function storedKeys(prefix: string): string[] {
  const keys: string[] = [];
  try {
    for (let i = 0; i < localStorage.length; i++) {
      const storageKey = localStorage.key(i);
      if (storageKey?.startsWith(prefix)) {
        keys.push(storageKey);
      }
    }
  } catch {
    // Storage unavailable: nothing kept.
  }
  return keys;
}

function stored(storageKey: string): string | null {
  try {
    return localStorage.getItem(storageKey);
  } catch {
    return null;
  }
}

function toBase64(bytes: Uint8Array): string {
  let binary = '';
  for (const byte of bytes) {
    binary += String.fromCharCode(byte);
  }
  return btoa(binary);
}

function fromBase64(text: string): Uint8Array<ArrayBuffer> {
  const binary = atob(text);
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) {
    bytes[i] = binary.charCodeAt(i);
  }
  return bytes;
}
