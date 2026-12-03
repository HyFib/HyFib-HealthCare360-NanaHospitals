// The staff accounts page, for HR and the administrator: add one person or a list, print the sign-in slips, give a new
// temporary password, deactivate, change a person's department and roles, and read what has been done to the accounts.
// A temporary password is shown once, where it was made; nothing here keeps one.
import { api, dateTime, el, fill, fillBar, showMessage, videoCounts } from './common.js';

const $ = (id) => document.getElementById(id);
const PAGE = 50;

let data = null; // GET /staff: the signed-in person, the departments with their roles, every role, every account
let editing = null; // the user name of the account whose edit form is open
let events = [];
let moreEvents = false;

const roleLabels = () => new Map(data.roles.map((r) => [r.id, r.label]));
const labelsOf = (ids) => ids.map((id) => roleLabels().get(id) ?? id).join(', ');
const portalAddress = () => `${location.origin}/training`;
const tooLong = 'The list is too long. Add at most 100 people at a time.';

// ---------------------------------------------------------------------------------------------- roles and departments

/** A department select: a first line asking to choose, then each department. `keep` is a department to list besides. */
function departmentOptions(keep) {
  const names = Object.keys(data.departments);
  if (keep && !names.includes(keep)) names.unshift(keep);
  return [
    el('option', { value: '', text: 'Choose a department' }),
    ...names.map((d) => el('option', { value: d, text: d })),
  ];
}

/** Checkboxes of every role (not Patient), by label. `set` ticks the roles given; `get` lists the ticked ones. */
function rolePicker(selected = []) {
  const boxes = [...data.roles]
    .sort((a, b) => a.label.localeCompare(b.label))
    .map((role) => ({
      id: role.id,
      input: el('input', { type: 'checkbox', value: role.id, checked: selected.includes(role.id) }),
      label: role.label,
    }));
  return {
    node: el(
      'div',
      { class: 'roles' },
      ...boxes.map((b) => el('label', { class: 'check' }, b.input, el('span', { text: b.label }))),
    ),
    get: () => boxes.filter((b) => b.input.checked).map((b) => b.id),
    set: (ids) => boxes.forEach((b) => (b.input.checked = ids.includes(b.id))),
  };
}

// ------------------------------------------------------------------------------------------ passwords, slips, copying

/** The sign-in slips, one block for each person; printed on their own (the page's print style hides the rest). */
function printSlips(people) {
  fill(
    $('slips'),
    ...people.map((p) =>
      el(
        'div',
        { class: 'slip' },
        el('p', { class: 'slip-title', text: 'Nana Hospitals · HC360 training' }),
        el('p', { text: `Open ${portalAddress()}` }),
        el('p', {}, 'Name: ', el('strong', { text: p.name })),
        el('p', { text: `Department: ${p.department}` }),
        el('p', {}, 'User name: ', el('strong', { text: p.username })),
        el('p', {}, 'Temporary password: ', el('strong', { class: 'secret', text: p.temporaryPassword })),
        el('p', { text: 'Sign in within 3 days: then this password stops working. You will choose your own.' }),
      ),
    ),
  );
  document.body.classList.add('printing-slips');
  window.addEventListener(
    'afterprint',
    () => {
      document.body.classList.remove('printing-slips');
      fill($('slips'));
    },
    { once: true },
  );
  window.print();
}

async function copyText(button, text) {
  try {
    await navigator.clipboard.writeText(text);
    button.textContent = 'Copied';
  } catch {
    button.textContent = 'Not copied: select it and copy it yourself';
  }
}

/** A person's new temporary password, in `box`: shown once, with the buttons to print the slip and to copy it. */
function showPassword(box, intro, person) {
  const copy = el('button', { type: 'button', class: 'secondary', text: 'Copy' });
  copy.addEventListener('click', () => copyText(copy, person.temporaryPassword));
  showMessage(
    box,
    'ok',
    el('p', { text: intro }),
    el('p', {}, 'User name: ', el('strong', { text: person.username })),
    el('p', {}, 'Temporary password:'),
    el('p', { class: 'secret', text: person.temporaryPassword }),
    el('p', {
      text: 'This password is shown only now, and works for 3 days. Give it to the person yourself. They choose their own password when they sign in.',
    }),
    el(
      'div',
      { class: 'actions-row' },
      el('button', { type: 'button', class: 'secondary', text: 'Print slip', onclick: () => printSlips([person]) }),
      copy,
    ),
  );
}

// ---------------------------------------------------------------------------------------------------- add one person

const oneForm = $('one-form');
let onePicker;

function setupOne() {
  const department = $('one-department');
  fill(department, ...departmentOptions());
  onePicker = rolePicker();
  fill(
    $('one-roles-box'),
    el('legend', { text: 'Roles (they decide which videos the person watches)' }),
    onePicker.node,
  );
  department.addEventListener('change', () => onePicker.set(data.departments[department.value] ?? []));
}

/** The one person's account, asking first when the same name already has an account in that department. */
async function createOne(allowDuplicate = false) {
  const message = $('one-message');
  const person = {
    name: $('one-name').value,
    department: $('one-department').value,
    roles: onePicker.get(),
    allowDuplicate,
  };
  if (!person.department) return showMessage(message, 'error', 'Choose a department.');
  if (!person.roles.length) return showMessage(message, 'error', 'Tick at least one role.');
  const { ok, data: answer } = await api('/staff/create', { method: 'POST', body: { people: [person] } });
  if (ok) {
    message.hidden = true;
    const [made] = answer.created;
    oneForm.reset();
    onePicker.set([]);
    showPassword($('one-result'), `${made.name} can sign in now. Their videos: ${videoCounts(made)}.`, made);
    await refresh();
    return undefined;
  }
  const row = answer.rows?.[0];
  if (answer.error === 'check_failed' && row && !row.problem && row.duplicateOf && !allowDuplicate) {
    if (
      confirm(`${row.name} already has an account in ${row.department} (${row.duplicateOf}). Create a second account?`)
    ) {
      return createOne(true);
    }
    return showMessage(message, 'info', 'No account was made.');
  }
  return showMessage(
    message,
    'error',
    row?.problem ?? (answer.error === 'too_large' ? tooLong : answer.message) ?? 'The account was not made. Try again.',
  );
}

oneForm.addEventListener('submit', async (event) => {
  event.preventDefault();
  const button = oneForm.querySelector('button[type="submit"]');
  button.disabled = true;
  $('one-result').hidden = true;
  await createOne();
  button.disabled = false;
});

// ------------------------------------------------------------------------------------------------ add several people

let checked = []; // the rows /staff/check gave for the list in the text area
const allowed = new Set(); // the lines of repeated people to be made anyway

const clearChecked = () => {
  checked = [];
  allowed.clear();
  $('many-checked').hidden = true;
  $('many-message').hidden = true;
};

function renderChecked() {
  const rows = checked;
  const problems = rows.filter((r) => r.problem).length;
  const waiting = rows.filter((r) => r.duplicateOf && !allowed.has(r.line)).length;
  fill(
    $('many-table').querySelector('tbody'),
    ...rows.map((r) =>
      el(
        'tr',
        { 'data-line': r.line, class: r.problem ? 'row-bad' : null },
        el('td', { class: 'number', text: String(r.line) }),
        el('td', { text: r.name }),
        el('td', { text: r.department }),
        el('td', { text: r.problem ? '' : labelsOf(r.roles) }),
        el('td', { text: r.username ?? '' }),
        el('td', { text: r.problem ? '' : videoCounts(r) }),
        el(
          'td',
          {},
          r.problem
            ? el('span', { class: 'problem', text: r.problem })
            : r.duplicateOf
              ? el(
                  'label',
                  { class: 'check' },
                  el('input', {
                    type: 'checkbox',
                    checked: allowed.has(r.line),
                    onchange: (event) => {
                      if (event.target.checked) allowed.add(r.line);
                      else allowed.delete(r.line);
                      renderChecked();
                    },
                  }),
                  el('span', { text: `Same name and department as ${r.duplicateOf}: create anyway` }),
                )
              : el('span', { class: 'badge ok', text: 'Ready' }),
        ),
      ),
    ),
  );
  const create = $('many-create');
  create.textContent = `Create ${rows.length} account${rows.length === 1 ? '' : 's'}`;
  create.disabled = !rows.length || problems > 0 || waiting > 0;
  const note = $('many-message');
  if (problems) {
    showMessage(
      note,
      'error',
      `${problems} line${problems === 1 ? ' needs' : 's need'} a change. Correct the list and check it again.`,
    );
  } else if (waiting) {
    showMessage(
      note,
      'warn',
      'Some people already have an account in their department. Tick "create anyway" for each one you want.',
    );
  } else {
    showMessage(note, 'ok', 'The list is right. Nothing has been made yet.');
  }
  $('many-checked').hidden = false;
}

$('many-text').addEventListener('input', clearChecked);
$('many-file').addEventListener('change', async (event) => {
  const file = event.target.files[0];
  if (!file) return;
  $('many-result').hidden = true;
  clearChecked();
  const text = await file.text();
  if (new Blob([text]).size > 40000) {
    showMessage($('many-message'), 'error', tooLong);
    return;
  }
  $('many-text').value = text;
});

$('many-check').addEventListener('click', async () => {
  $('many-result').hidden = true;
  const text = $('many-text').value;
  if (!text.trim()) return showMessage($('many-message'), 'error', 'Paste the list or choose a file first.');
  const { ok, data: answer } = await api('/staff/check', { method: 'POST', body: { text } });
  if (!ok) {
    clearChecked();
    return showMessage(
      $('many-message'),
      'error',
      answer.error === 'too_large' ? tooLong : (answer.message ?? tooLong),
    );
  }
  checked = answer.rows;
  allowed.clear();
  return renderChecked();
});

/** A cell of the passwords file, quoted when it must be, and never taken by a spreadsheet for a formula. */
function csvCell(value) {
  let s = value == null ? '' : String(value);
  if (/^[=+\-@\t\r]/.test(s)) s = `'${s}`;
  return /[",\r\n]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s;
}

/** The passwords of the accounts just made, as a file for the computer, made here: the server keeps no copy. */
function downloadPasswords(created) {
  const header = ['Name', 'Department', 'Sign in at', 'User name', 'Temporary password'];
  const lines = [
    header,
    ...created.map((c) => [c.name, c.department, portalAddress(), c.username, c.temporaryPassword]),
  ];
  const text = `\uFEFF${lines.map((line) => line.map(csvCell).join(',')).join('\r\n')}\r\n`;
  const url = URL.createObjectURL(new Blob([text], { type: 'text/csv;charset=utf-8' }));
  const link = el('a', {
    href: url,
    download: `hc360-new-accounts-${new Date(Date.now() + 5.5 * 3600 * 1000).toISOString().slice(0, 10)}.csv`,
  });
  document.body.append(link);
  link.click();
  link.remove();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}

$('many-create').addEventListener('click', async () => {
  const button = $('many-create');
  button.disabled = true;
  const people = checked.map((r) => ({
    name: r.name,
    department: r.department,
    roles: r.roles,
    allowDuplicate: allowed.has(r.line),
  }));
  const { ok, data: answer } = await api('/staff/create', { method: 'POST', body: { people } });
  if (!ok) {
    if (answer.rows) {
      checked = answer.rows;
      renderChecked();
    }
    showMessage(
      $('many-message'),
      'error',
      (answer.error === 'too_large' ? tooLong : answer.message) ??
        'The accounts were not made. Check the list and try again.',
    );
    return;
  }
  const { created } = answer;
  clearChecked();
  $('many-text').value = '';
  $('many-file').value = '';
  showMessage(
    $('many-result'),
    'ok',
    el('p', { text: `${created.length} account${created.length === 1 ? ' is' : 's are'} made.` }),
    el('p', {
      text: 'The temporary passwords are shown only now, and each works for 3 days. Download them or print the slips before you leave this page, and give each person their own.',
    }),
    el(
      'div',
      { class: 'actions-row' },
      el('button', { type: 'button', text: 'Download the passwords (CSV)', onclick: () => downloadPasswords(created) }),
      el('button', { type: 'button', class: 'secondary', text: 'Print slips', onclick: () => printSlips(created) }),
    ),
    el(
      'div',
      { class: 'scroll' },
      el(
        'table',
        { id: 'many-made' },
        el(
          'thead',
          {},
          el('tr', {}, ...['Name', 'Department', 'User name', 'Temporary password'].map((h) => el('th', { text: h }))),
        ),
        el(
          'tbody',
          {},
          ...created.map((c) =>
            el(
              'tr',
              { 'data-user': c.username },
              el('td', { text: c.name }),
              el('td', { text: c.department }),
              el('td', { text: c.username }),
              el('td', { class: 'secret-cell', text: c.temporaryPassword }),
            ),
          ),
        ),
      ),
    ),
  );
  await refresh();
});

// ------------------------------------------------------------------------------------------------------------ everyone

const filterDepartment = $('filter-department');
const search = $('search');

const neverSignedIn = (p) => !p.lastSignIn && p.mustChange;

function badges(p) {
  return el(
    'div',
    { class: 'badges' },
    p.isAdmin ? el('span', { class: 'badge', text: 'Administrator' }) : null,
    !p.isAdmin && p.canReport ? el('span', { class: 'badge ok', text: 'Report' }) : null,
    !p.isAdmin && p.canManage ? el('span', { class: 'badge ok', text: 'Staff accounts' }) : null,
    p.active ? null : el('span', { class: 'badge bad', text: 'Deactivated' }),
    neverSignedIn(p) ? el('span', { class: 'badge warn', text: 'Never signed in' }) : null,
  );
}

async function accountAction(p, path, confirmText, done) {
  if (!confirm(confirmText)) return;
  const box = $('people-message');
  const { ok, data: answer } = await api(`/staff/${path}`, { method: 'POST', body: { username: p.username } });
  if (!ok) return showMessage(box, 'error', answer.message ?? 'That did not work. Try again.');
  await done(answer, box);
  return undefined;
}

async function setRights(p, change) {
  const body = { username: p.username, canReport: p.canReport, canManage: p.canManage, ...change };
  const { ok, data: answer } = await api('/staff/rights', { method: 'POST', body });
  if (!ok) showMessage($('people-message'), 'error', answer.message ?? 'That did not work. Try again.');
  await refresh();
}

function actions(p) {
  if (!p.manageable && !(data.user.isAdmin && !p.isAdmin)) return el('span', { class: 'muted', text: '–' });
  const buttons = p.manageable
    ? [
        el('button', {
          type: 'button',
          class: 'secondary small',
          text: 'Reset password',
          onclick: () =>
            accountAction(
              p,
              'reset-password',
              `Give ${p.name} (${p.username}) a new temporary password? Their current password stops working.`,
              (answer, box) =>
                showPassword(box, `New temporary password for ${answer.name} (${answer.username}):`, {
                  name: answer.name,
                  department: p.department,
                  username: answer.username,
                  temporaryPassword: answer.temporaryPassword,
                }),
            ),
        }),
        el('button', {
          type: 'button',
          class: 'secondary small',
          text: p.active ? 'Deactivate' : 'Activate',
          onclick: () =>
            accountAction(
              p,
              p.active ? 'deactivate' : 'activate',
              p.active
                ? `Deactivate ${p.name} (${p.username})? They can no longer sign in. Their training record is kept.`
                : `Activate ${p.name} (${p.username}) again?`,
              () => refresh(),
            ),
        }),
        el('button', {
          type: 'button',
          class: 'secondary small',
          text: 'Edit',
          onclick: () => {
            editing = editing === p.username ? null : p.username;
            renderPeople();
          },
        }),
      ]
    : [];
  const rights =
    data.user.isAdmin && !p.isAdmin
      ? el(
          'div',
          { class: 'rights' },
          el(
            'label',
            { class: 'check' },
            el('input', {
              type: 'checkbox',
              checked: p.canReport,
              'aria-label': `Report: ${p.name}`,
              onchange: (event) => setRights(p, { canReport: event.target.checked }),
            }),
            el('span', { text: 'Report' }),
          ),
          el(
            'label',
            { class: 'check' },
            el('input', {
              type: 'checkbox',
              checked: p.canManage,
              'aria-label': `Staff accounts: ${p.name}`,
              onchange: (event) => setRights(p, { canManage: event.target.checked }),
            }),
            el('span', { text: 'Staff accounts' }),
          ),
        )
      : null;
  return el('div', {}, el('div', { class: 'actions-row tight' }, ...buttons), rights);
}

/** The form that changes a person's name, department and roles, under their row. */
function editForm(p) {
  const picker = rolePicker(p.roles);
  const department = el('select', { id: 'edit-department' }, ...departmentOptions(p.department));
  department.value = p.department;
  department.addEventListener('change', () => picker.set(data.departments[department.value] ?? []));
  const name = el('input', { id: 'edit-name', type: 'text', value: p.name, autocomplete: 'off' });
  const message = el('div', { hidden: true });
  const save = el('button', { type: 'submit', text: 'Save' });
  const form = el(
    'form',
    { class: 'compact', novalidate: true },
    el('p', { class: 'muted', text: `User name ${p.username} stays as it is.` }),
    el(
      'div',
      { class: 'fields' },
      el('div', {}, el('label', { for: 'edit-name', text: 'Name' }), name),
      el('div', {}, el('label', { for: 'edit-department', text: 'Department' }), department),
    ),
    el('fieldset', {}, el('legend', { text: 'Roles' }), picker.node),
    message,
    el(
      'div',
      { class: 'actions-row' },
      save,
      el('button', {
        type: 'button',
        class: 'secondary',
        text: 'Cancel',
        onclick: () => {
          editing = null;
          renderPeople();
        },
      }),
    ),
  );
  form.addEventListener('submit', async (event) => {
    event.preventDefault();
    if (!department.value) return showMessage(message, 'error', 'Choose a department.');
    if (!picker.get().length) return showMessage(message, 'error', 'Tick at least one role.');
    save.disabled = true;
    const body = { username: p.username, name: name.value, department: department.value, roles: picker.get() };
    const { ok, data: answer } = await api('/staff/update', { method: 'POST', body });
    save.disabled = false;
    if (!ok) return showMessage(message, 'error', answer.message ?? 'That did not work. Try again.');
    editing = null;
    showMessage(
      $('people-message'),
      'ok',
      `${answer.name} (${answer.username}) is saved. Their videos: ${videoCounts(answer)}.`,
    );
    return refresh();
  });
  return form;
}

function personRows(p) {
  const row = el(
    'tr',
    { 'data-user': p.username },
    el('td', {}, el('div', { class: 'who', text: p.name }), el('div', { class: 'muted', text: p.username })),
    el('td', { text: p.department }),
    el('td', { text: labelsOf(p.roles) || '–' }),
    el('td', {}, badges(p)),
    el('td', { text: p.lastSignIn ? dateTime(p.lastSignIn) : 'Never signed in' }),
    el('td', {}, actions(p)),
  );
  if (editing !== p.username) return [row];
  return [row, el('tr', { 'data-edit': p.username }, el('td', { colspan: 6 }, editForm(p)))];
}

function renderPeople() {
  const query = search.value.trim().toLowerCase();
  const chosen = filterDepartment.value;
  const list = data.people.filter(
    (p) =>
      (!chosen || p.department === chosen) &&
      (!query || p.name.toLowerCase().includes(query) || p.username.toLowerCase().includes(query)),
  );
  $('count').textContent = `${list.length} of ${data.people.length} accounts`;
  const body = $('people').querySelector('tbody');
  if (!list.length) {
    fill(body, el('tr', {}, el('td', { colspan: 6, text: 'No account matches.' })));
    return;
  }
  fill(body, ...list.flatMap(personRows));
}

search.addEventListener('input', renderPeople);
filterDepartment.addEventListener('change', renderPeople);

// ----------------------------------------------------------------------------------------------- recent account activity

const WHAT = {
  created: 'Made the account',
  updated: 'Changed the account',
  password_reset: 'Gave a new temporary password',
  deactivated: 'Deactivated the account',
  activated: 'Activated the account',
  rights_changed: 'Changed the rights',
};

function renderEvents() {
  fill(
    $('events').querySelector('tbody'),
    ...(events.length
      ? events.map((e) =>
          el(
            'tr',
            { 'data-event': e.id, 'data-action': e.action },
            el('td', { text: dateTime(e.at) }),
            el('td', { text: e.actor }),
            el('td', { text: WHAT[e.action] ?? e.action }),
            el('td', { text: e.target }),
            el('td', { text: e.detail }),
          ),
        )
      : [el('tr', {}, el('td', { colspan: 5, text: 'Nothing has been done yet.' }))]),
  );
  $('events-more').hidden = !moreEvents;
}

async function loadEvents({ more = false } = {}) {
  const before = more && events.length ? `&before=${events.at(-1).id}` : '';
  const { ok, data: answer } = await api(`/staff/events?limit=${PAGE}${before}`);
  if (!ok) return showMessage($('message'), 'error', answer.message ?? 'The activity could not be loaded.');
  events = more ? [...events, ...answer.events] : answer.events;
  moreEvents = answer.more;
  return renderEvents();
}

$('events-more').addEventListener('click', () => loadEvents({ more: true }));

// ------------------------------------------------------------------------------------------------------------- loading

async function loadPeople() {
  const { ok, data: answer } = await api('/staff');
  if (!ok) {
    showMessage($('message'), 'error', answer.message ?? 'The accounts could not be loaded. Try again.');
    return false;
  }
  const first = data === null;
  data = answer;
  fillBar(data.user);
  const chosen = filterDepartment.value;
  const names = [...new Set(data.people.map((p) => p.department))].sort();
  fill(
    filterDepartment,
    el('option', { value: '', text: 'All departments' }),
    ...names.map((d) => el('option', { value: d, text: d })),
  );
  filterDepartment.value = names.includes(chosen) ? chosen : '';
  if (first) setupOne();
  renderPeople();
  return true;
}

async function refresh() {
  if (await loadPeople()) await loadEvents();
}

refresh();
