// The training report, for HR and the training administrator: everyone's progress, by department, and how each
// quiz question is answered. The administrator can also give a person a new temporary password, and deactivate an
// account.
import { api, date, dateTime, el, fillBar, showMessage } from './common.js';

const select = document.getElementById('department');
const csv = document.getElementById('csv');
let data = null;

const pct = (n) => (n == null ? '–' : `${n}%`);
const num = (text) => el('td', { class: 'number', text: String(text) });
const statusBadge = (s) =>
  el('span', { class: `badge ${s === 'Completed' ? 'ok' : s === 'In progress' ? 'warn' : ''}`, text: s });

function departments() {
  const tbody = document.querySelector('#departments tbody');
  const chosen = select.value;
  tbody.replaceChildren(
    ...data.departments
      .filter((d) => !chosen || d.department === chosen)
      .map((d) =>
        el(
          'tr',
          {},
          el('td', { text: d.department }),
          num(d.people),
          num(d.completed),
          num(d.inProgress),
          num(d.notStarted),
          num(`${d.modulesPassed} of ${d.modulesAssigned}`),
          num(pct(d.averageBest)),
        ),
      ),
  );
}

async function admin(path, person, confirmText, done) {
  if (!confirm(confirmText)) return;
  const { ok, data: answer } = await api(`/admin/${path}`, { method: 'POST', body: { username: person.username } });
  const box = document.querySelector(`[data-user="${CSS.escape(person.username)}"] .admin-result`);
  if (!ok) {
    showMessage(box, 'error', answer.message ?? 'That did not work. Try again.');
    return;
  }
  done(answer, box);
}

function personActions(person) {
  if (!data.user.isAdmin) return null;
  return el(
    'div',
    {},
    el(
      'div',
      { class: 'actions-row' },
      el('button', {
        type: 'button',
        class: 'secondary',
        text: 'Give a new temporary password',
        onclick: () =>
          admin(
            'reset-password',
            person,
            `Give ${person.name} (${person.username}) a new temporary password? Their current password stops working.`,
            (answer, box) =>
              showMessage(
                box,
                'ok',
                el('p', { text: `New temporary password for ${answer.name} (${answer.username}):` }),
                el('p', { class: 'secret', text: answer.temporaryPassword }),
                el('p', {
                  text: 'Give it to the person yourself. It is shown only this once. They choose their own password when they sign in.',
                }),
              ),
          ),
      }),
      el('button', {
        type: 'button',
        class: 'secondary',
        text: person.active ? 'Deactivate account' : 'Activate account',
        onclick: () =>
          admin(
            person.active ? 'deactivate' : 'activate',
            person,
            person.active
              ? `Deactivate ${person.name} (${person.username})? They can no longer sign in. Their training record is kept.`
              : `Activate ${person.name} (${person.username}) again?`,
            () => load(),
          ),
      }),
    ),
    el('div', { class: 'admin-result', hidden: true }),
  );
}

function people() {
  const chosen = select.value;
  const list = data.people.filter((p) => !chosen || p.department === chosen);
  const box = document.getElementById('people');
  if (!list.length) {
    box.replaceChildren(el('p', { class: 'panel', text: 'No staff in this department.' }));
    return;
  }
  box.replaceChildren(
    ...list.map((p) =>
      el(
        'details',
        { 'data-user': p.username },
        el(
          'summary',
          {},
          el('span', { class: 'who', text: p.name }),
          el('span', { text: `${p.department} · ${p.username}` }),
          statusBadge(p.status),
          el('span', { text: `Passed ${p.passed} of ${p.assigned}` }),
          el('span', { text: `Average best ${pct(p.averageBest)}` }),
          el('span', {
            class: 'muted',
            text: p.lastActivity ? `Last active ${dateTime(p.lastActivity)}` : 'No activity yet',
          }),
          p.active ? null : el('span', { class: 'badge', text: 'Deactivated' }),
        ),
        el(
          'div',
          { class: 'inside' },
          el('p', { class: 'muted', text: `Roles: ${p.roles.join(', ')}` }),
          el(
            'div',
            { class: 'scroll' },
            el(
              'table',
              {},
              el(
                'thead',
                {},
                el(
                  'tr',
                  {},
                  el('th', { text: 'Module' }),
                  el('th', { class: 'number', text: 'Watched' }),
                  el('th', { class: 'number', text: 'Attempts' }),
                  el('th', { class: 'number', text: 'Best score' }),
                  el('th', { class: 'number', text: 'First attempt' }),
                  el('th', { text: 'Passed on' }),
                ),
              ),
              el(
                'tbody',
                {},
                ...p.modules.map((m) =>
                  el(
                    'tr',
                    { 'data-module': m.id },
                    el('td', { text: m.title }),
                    num(pct(m.watchedPercent)),
                    num(m.attempts),
                    num(pct(m.bestScore)),
                    num(pct(m.firstScore)),
                    el('td', { text: m.complete ? date(m.passedAt) : m.passed ? 'Passed (video not finished)' : '–' }),
                  ),
                ),
              ),
            ),
          ),
          personActions(p),
        ),
      ),
    ),
  );
}

function modules() {
  document
    .getElementById('modules')
    .replaceChildren(
      ...data.modules.map((m) =>
        el(
          'details',
          { 'data-module': m.id },
          el(
            'summary',
            {},
            el('span', { class: 'who', text: m.title }),
            el('span', { text: m.roleLabel }),
            el('span', { text: `Passed ${m.completed} of ${m.assigned}` }),
            el('span', { text: `Attempts ${m.attempts}` }),
            el('span', { text: `Average best ${pct(m.averageBest)}` }),
            el('span', { text: `First-attempt pass rate ${pct(m.firstAttemptPassRate)}` }),
          ),
          el(
            'div',
            { class: 'inside scroll' },
            el(
              'table',
              {},
              el(
                'thead',
                {},
                el(
                  'tr',
                  {},
                  el('th', { text: 'Question' }),
                  el('th', { class: 'number', text: 'Objective' }),
                  el('th', { text: 'Step' }),
                  el('th', { class: 'number', text: 'Answered' }),
                  el('th', { class: 'number', text: 'Right' }),
                  el('th', { class: 'number', text: 'Share right' }),
                ),
              ),
              el(
                'tbody',
                {},
                ...m.questions.map((q) =>
                  el(
                    'tr',
                    { 'data-question': q.id },
                    el('td', { text: q.stem }),
                    num(q.objective),
                    el('td', { text: q.step }),
                    num(q.answered),
                    num(q.correct),
                    num(pct(q.shareCorrect)),
                  ),
                ),
              ),
            ),
          ),
        ),
      ),
    );
}

function render() {
  const chosen = select.value;
  csv.href = chosen ? `/training/api/report.csv?department=${encodeURIComponent(chosen)}` : '/training/api/report.csv';
  departments();
  people();
  modules();
}

async function load() {
  const { ok, data: answer } = await api('/report');
  if (!ok) {
    showMessage(document.getElementById('message'), 'error', answer.message ?? 'The report could not be loaded.');
    return;
  }
  data = answer;
  fillBar(data.user);
  document.getElementById('generated').textContent =
    `${data.people.length} staff · as of ${dateTime(data.generatedAt)} · pass mark ${data.rules.passPercent}%`;
  const chosen = select.value;
  select.replaceChildren(
    el('option', { value: '', text: 'All departments' }),
    ...data.departments.map((d) => el('option', { value: d.department, text: d.department })),
  );
  select.value = data.departments.some((d) => d.department === chosen) ? chosen : '';
  render();
}

select.addEventListener('change', render);
load();
