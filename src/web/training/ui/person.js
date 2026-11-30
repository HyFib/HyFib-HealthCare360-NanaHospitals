// One person's page of the training report, for HR and the training administrator: their totals, and for each video how
// much of it was watched and every quiz attempt, with the questions answered wrongly.
import { api, clock, date, dateTime, el, fillBar, showMessage } from './common.js';

const username = decodeURIComponent(location.pathname.split('/').filter(Boolean).pop());
const pct = (n) => (n == null ? '–' : `${n}%`);

function stat(value, label) {
  return el('span', {}, el('strong', { text: value }), ` ${label}`);
}

function attemptItem(a, number) {
  const when = `Attempt ${number} · started ${dateTime(a.startedAt)}`;
  if (a.submittedAt == null) {
    return el('li', { class: 'attempt' }, el('strong', { text: when }), ' · not sent yet');
  }
  const wrong = a.questions.filter((q) => !q.correct);
  return el(
    'li',
    { class: 'attempt', 'data-attempt': number },
    el('strong', { text: when }),
    ` · sent ${dateTime(a.submittedAt)} · `,
    el('span', {
      class: `badge ${a.passed ? 'ok' : 'bad'}`,
      text: `${a.score}% ${a.passed ? 'passed' : 'not passed'}`,
    }),
    wrong.length
      ? el(
          'ul',
          { class: 'wrong' },
          ...wrong.map((q) => el('li', { 'data-question': q.id, text: `Wrong: ${q.stem} (objective ${q.objective})` })),
        )
      : el('p', { class: 'muted', text: 'Every question right.' }),
  );
}

function moduleBlock(m, optional = false) {
  return el(
    'section',
    { class: 'panel module-block', 'data-module': m.id },
    el('h3', { text: m.title }),
    el('p', {
      class: 'muted',
      text: [m.roleLabel, optional ? 'Optional' : null, `${clock(m.seconds)} long`].filter(Boolean).join(' · '),
    }),
    el(
      'div',
      { class: 'summary' },
      stat(`${m.watchedPercent}%`, `watched (${clock(m.watchedSeconds)} of ${clock(m.seconds)})`),
      stat(String(m.attempts), m.attempts === 1 ? 'attempt' : 'attempts'),
      stat(pct(m.firstScore), 'first attempt'),
      stat(pct(m.bestScore), 'best score'),
    ),
    el('p', {
      text: [
        m.lastWatchedAt ? `Last watched ${dateTime(m.lastWatchedAt)}.` : 'Not watched yet.',
        m.complete
          ? `Passed on ${date(m.passedAt)}.`
          : m.passed
            ? `Quiz passed on ${date(m.passedAt)}; the video is not watched to 90% yet.`
            : 'Not passed yet.',
      ].join(' '),
    }),
    m.history.length
      ? el('ol', { class: 'attempts' }, ...m.history.map((a, i) => attemptItem(a, i + 1)))
      : el('p', { class: 'muted', text: 'No quiz attempts yet.' }),
  );
}

async function load() {
  const { ok, data } = await api(`/report/person/${encodeURIComponent(username)}`);
  if (!ok) {
    showMessage(document.getElementById('message'), 'error', data.message ?? 'This page could not be loaded.');
    return;
  }
  const { user, person, modules, optional = [] } = data;
  fillBar(user);
  document.title = `${person.name} · HC360 training`;
  document.getElementById('name').textContent = person.name;
  document.getElementById('who').textContent =
    `${person.department} · user name ${person.username}${person.active ? '' : ' · account deactivated'}`;
  const totals = document.getElementById('totals');
  totals.replaceChildren(
    el(
      'span',
      {},
      el('span', { class: `badge ${person.status === 'Completed' ? 'ok' : 'warn'}`, text: person.status }),
    ),
    stat(`${person.passed} of ${person.assigned}`, 'modules passed'),
    person.optionalAssigned
      ? el('span', { text: `Optional: ${person.optionalPassed} of ${person.optionalAssigned} passed` })
      : null,
    stat(pct(person.averageBest), 'average best score'),
    el('span', { text: `Account made ${date(person.createdAt)}` }),
    el('span', {
      text: person.lastSignIn ? `Last signed in ${dateTime(person.lastSignIn)}` : 'Never signed in',
    }),
    el('span', { text: person.lastActivity ? `Last active ${dateTime(person.lastActivity)}` : 'No activity yet' }),
  );
  totals.hidden = false;
  if (!modules.length) {
    document
      .getElementById('modules')
      .replaceChildren(el('p', { class: 'panel', text: 'No training modules are given to this account.' }));
  } else {
    document.getElementById('modules').replaceChildren(...modules.map((m) => moduleBlock(m)));
  }
  if (optional.length) {
    document.getElementById('optional-modules').replaceChildren(...optional.map((m) => moduleBlock(m, true)));
    document.getElementById('optional').hidden = false;
  }
  const print = document.getElementById('print');
  print.hidden = false;
  print.addEventListener('click', () => window.print());
}

load();
