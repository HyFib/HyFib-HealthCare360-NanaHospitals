// The patient portal's API as a patient's phone reaches it, for the demo tools (story.mjs). It signs in with the code
// the server sent by SMS, read from the message it queued (lib/db.mjs), after the proof of work the portal's sign-in
// asks for (SRS SEC-06), then asks as the patient.

import { createHash, randomUUID } from 'node:crypto';
import { sentCodes } from './db.mjs';

/** The server's patients' port. */
export const PORTAL = process.env.HC360_PORTAL ?? 'https://localhost:7361';

/**
 * The portal's proof of work, solved as its solver does (apps/portal/src/lib/proofOfWork/solver.ts): a nonce for
 * which SHA-256 of the UTF-8 text `{challenge}{nonce}` starts with `bits` zero bits.
 */
export function solveProof(challenge, bits) {
  const limit = 2 ** Math.min(bits + 8, 40);
  for (let nonce = 0; nonce < limit; nonce++) {
    const hash = createHash('sha256').update(`${challenge}${nonce}`).digest();
    let zeros = 0;
    for (const byte of hash) {
      if (byte === 0) {
        zeros += 8;
        continue;
      }
      zeros += Math.clz32(byte) - 24;
      break;
    }
    if (zeros >= bits) return nonce;
  }
  throw new Error(`No proof of ${bits} bits found for the challenge`);
}

async function post(path, body, headers = {}) {
  const response = await fetch(`${PORTAL}${path}`, {
    method: 'POST',
    headers: { Accept: 'application/json', 'Content-Type': 'application/json', 'X-HC360-Client': 'portal', ...headers },
    body: JSON.stringify(body),
  });
  const text = await response.text();
  const json = text && (response.headers.get('content-type') ?? '').includes('json') ? JSON.parse(text) : undefined;
  if (!response.ok) {
    throw new Error(`POST ${path} answered ${response.status}: ${json?.detail ?? json?.title ?? text}`);
  }
  return json;
}

/** The proof header for a sign-in step: for `subject`, the number a code is asked for, or for none. */
async function proof(subject = null) {
  const challenge = await post('/api/v1/public/challenge', { action: 'otp', subject });
  if (!challenge.required || !challenge.challenge) return {};
  return { 'X-HC360-Proof': `${challenge.challenge}:${solveProof(challenge.challenge, challenge.bits)}` };
}

/** Signs in to the portal as the patient whose mobile number is `phone` (+91…): a client that posts as them. */
export async function portalSignIn(phone) {
  const earlier = new Set(sentCodes('auth.otp', phone).map(([id]) => id));
  const { challengeId } = await post('/api/v1/auth/otp/request', { phone }, await proof(phone));
  let code;
  for (let i = 0; i < 40 && !code; i++) {
    code = sentCodes('auth.otp', phone).find(([id]) => !earlier.has(id))?.[1];
    if (!code) await new Promise((resolve) => setTimeout(resolve, 250));
  }
  if (!code) throw new Error(`The server queued no sign-in code for ${phone}`);
  const { accessToken } = await post('/api/v1/auth/otp/verify', { challengeId, code }, await proof());
  return {
    post: (path, value) =>
      post(path, value, { Authorization: `Bearer ${accessToken}`, 'Idempotency-Key': randomUUID() }),
  };
}
