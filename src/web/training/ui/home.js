// The learner's home: each assigned module with its status and the next thing to do.
import { api, el, fillBar, length, nextStep, showMessage } from './common.js';

const list = document.getElementById('modules');

/** One video's card. `label` is what its small first line starts with: "Module 3", or "Optional video 1". */
function card(m, label) {
  const next = nextStep(m);
  const meter = el('span');
  meter.style.width = `${m.watchedPercent}%`;
  return el(
    'li',
    { class: `card ${next.kind === 'done' ? 'done' : ''}`, 'data-module': m.id },
    el('span', { class: 'number', text: `${label} · ${m.roleLabel} · ${length(m.seconds)}` }),
    el('h3', { text: m.title }),
    el('div', { class: 'meter', role: 'img', 'aria-label': `Watched ${m.watchedPercent}%` }, meter),
    el('p', { class: 'status', text: next.status }),
    el(
      'div',
      { class: 'actions' },
      next.kind === 'done'
        ? [
            el('span', { class: 'badge ok', text: next.action }),
            el('a', { class: 'button secondary', href: next.href, text: 'Watch or practise again' }),
          ]
        : el('a', { class: 'button', href: next.href, text: next.action }),
    ),
  );
}

async function load() {
  const { ok, data } = await api('/me');
  if (!ok) {
    showMessage(
      document.getElementById('message'),
      'error',
      data.message ?? 'Your training could not be loaded. Try again.',
    );
    return;
  }
  const { user, modules, optional = [], overall } = data;
  fillBar(user);
  document.getElementById('hello').textContent = `Hello, ${user.name}`;
  document.getElementById('who').textContent = `${user.department} · user name ${user.username}`;
  const summary = document.getElementById('summary');
  if (modules.length) {
    summary.replaceChildren(
      el('span', {}, el('strong', { text: `${overall.passed} of ${overall.assigned}` }), ' modules passed'),
      el(
        'span',
        {},
        el('strong', { text: overall.averageBest == null ? '–' : `${overall.averageBest}%` }),
        ' average best score',
      ),
    );
    summary.hidden = false;
    if (overall.passed === overall.assigned) {
      showMessage(document.getElementById('message'), 'ok', 'Well done. You have passed every module.');
    }
    list.replaceChildren(...modules.map((m, i) => card(m, `Module ${i + 1}`)));
  } else {
    document.getElementById('how').hidden = true;
    list.replaceChildren(el('li', { class: 'panel', text: 'No training modules are given to your account.' }));
    if (user.canReport) {
      list.append(
        el('li', { class: 'panel' }, el('a', { href: '/training/report', text: 'Open the training report' })),
      );
    }
  }
  // The optional videos: the same cards, in a box that stays closed until the learner opens it. They are not in the
  // summary above, and Well done does not wait for them.
  if (optional.length) {
    document.getElementById('optional-summary').textContent =
      optional.length === 1 ? '1 optional video' : `${optional.length} optional videos`;
    document
      .getElementById('optional-modules')
      .replaceChildren(...optional.map((m, i) => card(m, `Optional video ${i + 1}`)));
    document.getElementById('optional').hidden = false;
  }
}

load();
