// The curriculum, for HR and the training team: for each department, each role's required and optional videos, in the
// order a learner takes them, with how long they are. It holds nothing about a person.
import { api, el, fillBar, length, showMessage } from './common.js';

const select = document.getElementById('department');
let data = null;

/** The videos of one list: numbered in order, with the title and length, and the total time. */
function videoList(heading, videos, { other = false } = {}) {
  const total = videos.reduce((n, v) => n + v.seconds, 0);
  return el(
    'section',
    { class: 'video-group', 'data-group': heading.split(' ')[0].toLowerCase() },
    el('h3', { text: heading }),
    videos.length
      ? [
          el('p', {
            class: 'muted',
            text: `${videos.length} ${videos.length === 1 ? 'video' : 'videos'} · ${length(total)} in all`,
          }),
          el(
            'ol',
            { class: 'videos' },
            ...videos.map((v) =>
              el(
                'li',
                { 'data-module': v.id },
                el('span', { class: 'title', text: v.title }),
                el('span', { class: 'muted', text: ` · ${other ? `${v.roleLabel} · ` : ''}${length(v.seconds)}` }),
              ),
            ),
          ),
        ]
      : el('p', { class: 'muted', text: `No ${heading.toLowerCase()}.` }),
  );
}

function roleBlock(role) {
  return el(
    'section',
    { class: 'panel role-block', 'data-role': role.id },
    el('h2', { text: role.label }),
    videoList('Required videos', role.required),
    videoList('Optional videos', role.optional, { other: true }),
  );
}

function render() {
  const chosen = select.value;
  const names = chosen ? (data.departments.find((d) => d.department === chosen)?.roles ?? []) : null;
  const roles = names ? names.map((id) => data.roles.find((r) => r.id === id)).filter(Boolean) : data.roles;
  document.getElementById('roles').replaceChildren(...roles.map(roleBlock));
  try {
    history.replaceState(null, '', chosen ? `#${encodeURIComponent(chosen)}` : location.pathname);
  } catch {
    // the address stays as it is
  }
}

async function load() {
  const [me, curriculum] = await Promise.all([api('/me'), api('/curriculum')]);
  if (me.ok) fillBar(me.data.user);
  if (!curriculum.ok) {
    showMessage(
      document.getElementById('message'),
      'error',
      curriculum.data.message ?? 'The curriculum could not be loaded. Try again.',
    );
    return;
  }
  data = curriculum.data;
  select.replaceChildren(
    el('option', { value: '', text: 'All roles' }),
    ...data.departments.map((d) => el('option', { value: d.department, text: d.department })),
  );
  const wanted = decodeURIComponent(location.hash.slice(1));
  if (data.departments.some((d) => d.department === wanted)) select.value = wanted;
  render();
  const print = document.getElementById('print');
  print.hidden = false;
  print.addEventListener('click', () => window.print());
}

select.addEventListener('change', render);
load();
