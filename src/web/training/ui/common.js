// Shared by the training portal's pages: calling the API, building the page, and the words for times and states.
// Everything a page shows is set as text (never as HTML).

/** Calls /training/api<path>. Sends a signed-out person to the sign-in page, and one with a temporary password to change it. */
export async function api(path, { method = 'GET', body, keepalive = false } = {}) {
  const init = { method, credentials: 'same-origin', headers: { Accept: 'application/json' }, keepalive };
  if (body !== undefined) {
    init.headers['Content-Type'] = 'application/json';
    init.body = JSON.stringify(body);
  }
  let response;
  try {
    response = await fetch(`/training/api${path}`, init);
  } catch {
    return {
      ok: false,
      status: 0,
      data: { error: 'offline', message: 'There is no connection. Check the network and try again.' },
    };
  }
  let data = {};
  try {
    data = await response.json();
  } catch {
    // not JSON: the status says enough
  }
  if (response.status === 401 && path !== '/login') location.assign('/training');
  if (response.status === 403 && data.error === 'password_change_required')
    location.assign('/training/change-password');
  return { ok: response.ok, status: response.status, data };
}

/** An element: el('p', { class: 'muted', text: 'Hello' }, child, …). Attributes are set as text. */
export function el(tag, props = {}, ...children) {
  const node = document.createElement(tag);
  for (const [key, value] of Object.entries(props)) {
    if (value == null || value === false) continue;
    if (key === 'class') node.className = value;
    else if (key === 'text') node.textContent = value;
    else if (key.startsWith('on') && typeof value === 'function') node.addEventListener(key.slice(2), value);
    else node.setAttribute(key, value === true ? '' : String(value));
  }
  for (const child of children.flat()) {
    if (child == null || child === false) continue;
    node.append(child instanceof Node ? child : String(child));
  }
  return node;
}

/** Replaces what a node holds with the children given, leaving out null and false (replaceChildren would show "null"). */
export function fill(node, ...children) {
  node.replaceChildren(...children.flat().filter((c) => c != null && c !== false));
  return node;
}

/** "2:35" for 155.4 seconds. */
export function clock(seconds) {
  const s = Math.max(0, Math.floor(seconds));
  return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`;
}

/** "6 minutes" */
export const length = (seconds) => `${Math.max(1, Math.round(seconds / 60))} minutes`;

/** "6 required · 3 optional", from the numbers the staff routes give (`videos` is the required count). */
export const videoCounts = (r) => `${r.videos} required · ${r.optionalVideos ?? 0} optional`;

/** "2:35, 3:10 and 4:10" */
export const joinAnd = (items) =>
  items.length <= 1 ? items.join('') : `${items.slice(0, -1).join(', ')} and ${items[items.length - 1]}`;

/** Times are shown in India time, whatever the computer's own clock says (the report's CSV is in India time too). */
export const dateTime = (ms) =>
  ms
    ? new Date(ms).toLocaleString('en-IN', {
        timeZone: 'Asia/Kolkata',
        day: 'numeric',
        month: 'short',
        year: 'numeric',
        hour: 'numeric',
        minute: '2-digit',
      })
    : '';

export const date = (ms) =>
  ms
    ? new Date(ms).toLocaleDateString('en-IN', {
        timeZone: 'Asia/Kolkata',
        day: 'numeric',
        month: 'short',
        year: 'numeric',
      })
    : '';

/** Fills the top bar's links for the signed-in person. */
export function fillBar(user) {
  const nav = document.getElementById('nav');
  if (!nav) return;
  fill(
    nav,
    el('a', { href: '/training', text: 'My modules' }),
    user?.canReport ? el('a', { href: '/training/report', text: 'Report' }) : null,
    user?.canManage ? el('a', { href: '/training/staff', text: 'Staff accounts' }) : null,
    user?.canReport || user?.canManage ? el('a', { href: '/training/curriculum', text: 'Curriculum' }) : null,
    el('a', { href: '/training/change-password', text: 'Change password' }),
    el('button', { type: 'button', text: 'Sign out', onclick: signOut }),
  );
}

export async function signOut() {
  await api('/logout', { method: 'POST', body: {} });
  location.assign('/training');
}

/** A message box in `where` (replacing what it shows): kind is error, ok, warn or info. */
export function showMessage(where, kind, ...content) {
  where.replaceChildren(
    el('div', { class: `message ${kind}`, role: kind === 'error' ? 'alert' : 'status' }, ...content),
  );
  where.hidden = false;
}

/**
 * What a module card says, and the one thing to do next:
 *   Watch · Take the quiz · Watch again: 2:35 and 4:10 · Passed 100%
 */
export function nextStep(m) {
  const page = `/training/module/${encodeURIComponent(m.id)}`;
  if (m.complete) {
    return {
      kind: 'done',
      action: `Passed ${m.bestScore}%`,
      href: page,
      status: `Passed on ${date(m.passedAt)}. Best score ${m.bestScore}%.`,
    };
  }
  if (m.quiz === 'rewatch') {
    return {
      kind: 'rewatch',
      action: `Watch again: ${joinAnd(m.rewatch.map((p) => p.label))}`,
      href: `${page}#rewatch`,
      status: `Last score ${m.lastScore}%. Watch these parts of the video again, then try the quiz again.`,
    };
  }
  if (m.quiz === 'ready') {
    return {
      kind: 'quiz',
      action: 'Take the quiz',
      href: `${page}#quiz`,
      status: m.attempts
        ? `Last score ${m.lastScore}%. You need 80% to pass. You can try again now.`
        : `You have watched ${m.watchedPercent}%. The quiz is open.`,
    };
  }
  return {
    kind: 'watch',
    action: 'Watch',
    href: page,
    status: m.watchedPercent
      ? `You have watched ${m.watchedPercent}%. Watch 90% to open the quiz.`
      : 'Not started. Watch the video first.',
  };
}
