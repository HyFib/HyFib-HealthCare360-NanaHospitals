// The Worker's rules for required and optional videos, and the curriculum, run on the Worker itself (worker.mjs) with
// an in-memory SQLite (node:sqlite) standing in for D1 and a few bytes standing in for R2. The migrations are the real
// ones. The end-to-end test (e2e/portal.e2e.mjs) runs the same Worker under wrangler dev.
import assert from 'node:assert/strict';
import { readdirSync, readFileSync } from 'node:fs';
import { DatabaseSync } from 'node:sqlite';
import { before, describe, test } from 'node:test';
import { sha256Hex } from '../lib/crypto.mjs';
import { parseCsv } from '../scripts/roster.mjs';
import worker from '../worker.mjs';

const content = (name) => JSON.parse(readFileSync(new URL(`../content/${name}`, import.meta.url), 'utf8'));
const MODULES = new Map(content('modules.json').map((m) => [m.id, m]));
const QUIZ = content('quiz.json');
const ROLES = content('roles.json');
const DEPARTMENTS = content('departments.json');

// ---------------------------------------------------------------------------------------------------- D1 and R2

class Statement {
  constructor(db, sql, params = []) {
    Object.assign(this, { db, sql, params });
  }
  bind(...params) {
    return new Statement(this.db, this.sql, params);
  }
  prepared() {
    return this.db.prepare(this.sql);
  }
  async first() {
    return this.prepared().get(...this.params) ?? null;
  }
  async all() {
    return { results: this.prepared().all(...this.params), meta: {} };
  }
  async run() {
    const { changes } = this.prepared().run(...this.params);
    return { results: [], meta: { changes: Number(changes) } };
  }
}

/** The part of D1's interface the Worker uses; a batch is one transaction. */
function d1(sqlite) {
  const db = {
    prepare: (sql) => new Statement(sqlite, sql),
    async batch(statements) {
      const out = [];
      sqlite.exec('BEGIN');
      try {
        for (const s of statements) {
          const stmt = s.prepared();
          if (stmt.columns().length) out.push({ results: stmt.all(...s.params), meta: {} });
          else out.push({ results: [], meta: { changes: Number(stmt.run(...s.params).changes) } });
        }
        sqlite.exec('COMMIT');
      } catch (error) {
        sqlite.exec('ROLLBACK');
        throw error;
      }
      return out;
    },
  };
  return db;
}

const VIDEO_BYTES = new TextEncoder().encode('not really a video, but bytes');
const videos = {
  async head() {
    return { size: VIDEO_BYTES.length, httpEtag: '"v"' };
  },
  async get() {
    return { body: new Response(VIDEO_BYTES).body, size: VIDEO_BYTES.length, httpEtag: '"v"' };
  },
};

const sqlite = new DatabaseSync(':memory:');
const migrations = new URL('../migrations/', import.meta.url);
for (const file of readdirSync(migrations).sort()) sqlite.exec(readFileSync(new URL(file, migrations), 'utf8'));
const env = {
  DB: d1(sqlite),
  VIDEOS: videos,
  ASSETS: {
    // The pages of ui/, as the static assets serve them: their address is their body.
    fetch: async (target) => new Response(`page ${new URL(target instanceof Request ? target.url : target).pathname}`),
  },
};

// -------------------------------------------------------------------------------------------------------- people

const NOW = Date.now();
const HOUR = 3_600_000;
const tokens = new Map();
const ids = new Map();

async function addUser(username, { department = 'LAB', roles = [], report = 0, manage = 0, admin = 0 } = {}) {
  const row = sqlite
    .prepare(
      `INSERT INTO users (username, name, department, roles, is_admin, can_report, can_manage, password_hash, must_change, active, created_at, last_login_at)
       VALUES (?, ?, ?, ?, ?, ?, ?, 'x', 0, 1, ?, ?) RETURNING id`,
    )
    .get(
      username,
      username.toUpperCase(),
      department,
      JSON.stringify(roles),
      admin,
      report,
      manage,
      NOW - 5 * HOUR,
      NOW - 4 * HOUR,
    );
  const token = `t${row.id}`.padEnd(40, 'z');
  // Signed in three hours ago, so that the progress rule (twice the time since signing in) allows a whole video.
  sqlite
    .prepare('INSERT INTO sessions (token_hash, user_id, expires_at, created_at) VALUES (?, ?, ?, ?)')
    .run(await sha256Hex(token), row.id, NOW + 12 * HOUR, NOW - 3 * HOUR);
  tokens.set(username, token);
  ids.set(username, row.id);
}

async function call(username, method, path, body) {
  const headers = { Cookie: `hc360t=${tokens.get(username)}` };
  const init = { method, headers };
  if (body !== undefined) {
    headers['Content-Type'] = 'application/json';
    init.body = JSON.stringify(body);
  }
  const response = await worker.fetch(new Request(`https://hc360.test/training${path}`, init), env);
  const type = response.headers.get('Content-Type') ?? '';
  const data = type.includes('json') ? await response.json() : await response.text();
  return { status: response.status, data, headers: response.headers };
}
const api = (user, method, path, body) => call(user, method, `/api${path}`, body);
const get = (user, path) => api(user, 'GET', path);
const post = (user, path, body) => api(user, 'POST', path, body);

/** Watched to the end, without the API (the progress rule would make this a long test): what the player posts. */
function watched(username, id) {
  const { seconds } = MODULES.get(id);
  const user = ids.get(username);
  sqlite
    .prepare('INSERT INTO views (user_id, module, from_s, to_s, at) VALUES (?, ?, 0, ?, ?)')
    .run(user, id, seconds, NOW - 2 * HOUR);
  sqlite
    .prepare(
      `INSERT INTO progress (user_id, module, watched_seconds, duration, updated_at) VALUES (?, ?, ?, ?, ?)
       ON CONFLICT (user_id, module) DO UPDATE SET watched_seconds = excluded.watched_seconds`,
    )
    .run(user, id, seconds, seconds, NOW - 2 * HOUR);
}

/** Takes the quiz of a video through the API, answering every question right, or every one wrong. */
async function takeQuiz(username, id, { right }) {
  const started = await get(username, `/quiz/${id}/start`);
  assert.equal(started.status, 200, JSON.stringify(started.data));
  const answers = started.data.questions.map((q) => {
    const answer = QUIZ[id].find((b) => b.id === q.id).answer;
    return right ? answer : (answer + 1) % 4;
  });
  const sent = await post(username, `/quiz/${id}/submit`, { attemptId: started.data.attemptId, answers });
  assert.equal(sent.status, 200, JSON.stringify(sent.data));
  assert.equal(sent.data.passed, right);
  return sent.data;
}

/** The role every test is about: it has required and optional videos, and its department is in the catalogue. */
const ROLE = 'LabTechnician';
const { required: REQUIRED, optional: OPTIONAL } = ROLES[ROLE];
const OPTIONAL_ID = OPTIONAL[0];
const OWN = REQUIRED.find((id) => MODULES.get(id).role === ROLE);
/** A video of another role, neither required nor optional for the lab technician or the HR manager. */
const NOT_THEIRS = new Set([...REQUIRED, ...OPTIONAL, ...ROLES.HrManager.required, ...ROLES.HrManager.optional]);
const OTHER = [...MODULES.values()].find((m) => m.role !== '*' && !NOT_THEIRS.has(m.id)).id;

before(async () => {
  assert.ok(OPTIONAL.length >= 1, `${ROLE} has an optional video in the content`);
  assert.ok(DEPARTMENTS.LAB.includes(ROLE));
  await addUser('learner', { roles: [ROLE] }); // takes the rules through
  await addUser('finished', { roles: [ROLE] }); // every required video passed, an optional one failed
  await addUser('optional.only', { roles: [ROLE] }); // an optional video passed, nothing required
  await addUser('almost', { department: 'CSSD', roles: [ROLE] }); // all but one required, and an optional passed
  await addUser('both.roles', { department: 'PATHOLOGY', roles: [ROLE, 'Pathologist'] });
  await addUser('nobody', { department: 'ADMIN', roles: [] });
  await addUser('reader', { department: 'HR', roles: ['HrManager'], report: 1 });
  await addUser('manager', { department: 'HR', roles: ['HrManager'], manage: 1 });
  await addUser('admin', { department: 'ADMIN', roles: [], admin: 1 });
});

// -------------------------------------------------------------------------------------------------------- the rules

describe('who may open, watch and take the quiz of which video', () => {
  test('a learner’s own required and optional videos open, play and take progress, and no other video does', async () => {
    for (const id of [OWN, OPTIONAL_ID]) {
      const info = await get('learner', `/module/${id}`);
      assert.equal(info.status, 200, id);
      assert.equal(info.data.assigned, true, id);
      assert.equal(info.data.optional, id === OPTIONAL_ID, id);
      const stream = await call('learner', 'GET', `/videos/${id}.mp4`);
      assert.equal(stream.status, 200, id);
      const progress = await post('learner', '/progress', { module: id, ranges: [[0, 4]] });
      assert.equal(progress.status, 200, JSON.stringify(progress.data));
      assert.ok(progress.data.status.watchedSeconds >= 4, id);
    }
    assert.equal((await get('learner', `/module/${OTHER}`)).status, 403);
    assert.equal((await call('learner', 'GET', `/videos/${OTHER}.mp4`)).status, 403);
    assert.equal((await post('learner', '/progress', { module: OTHER, ranges: [[0, 10]] })).status, 403);
    assert.equal((await get('learner', `/quiz/${OTHER}/start`)).status, 403);
    assert.equal(
      (await post('learner', `/quiz/${OTHER}/submit`, { attemptId: 1, answers: [0, 0, 0, 0, 0] })).status,
      403,
    );
  });

  test('the quiz of an optional video has the same rules: 90% first, 5 questions, 80% to pass', async () => {
    await addUser('quiz.taker', { roles: [ROLE] });
    const early = await get('quiz.taker', `/quiz/${OPTIONAL_ID}/start`);
    assert.equal(early.status, 403);
    assert.equal(early.data.error, 'watch_more');
    watched('quiz.taker', OPTIONAL_ID);
    const started = await get('quiz.taker', `/quiz/${OPTIONAL_ID}/start`);
    assert.equal(started.status, 200);
    assert.equal(started.data.questions.length, 5);
    for (const q of started.data.questions) assert.deepEqual(Object.keys(q).sort(), ['id', 'options', 'stem']);
    // 3 of 5 is not a pass, 4 of 5 is.
    const bank = QUIZ[OPTIONAL_ID];
    const right = (q) => bank.find((b) => b.id === q.id).answer;
    const answers = (wrong) => started.data.questions.map((q, i) => (i < wrong ? (right(q) + 1) % 4 : right(q)));
    const failed = await post('quiz.taker', `/quiz/${OPTIONAL_ID}/submit`, {
      attemptId: started.data.attemptId,
      answers: answers(2),
    });
    assert.equal(failed.data.score, 60);
    assert.equal(failed.data.passed, false);
    assert.equal(failed.data.wrong.length, 2);
    // After a failure, the parts are to be watched again before the next attempt, as for a required video.
    const locked = await get('quiz.taker', `/quiz/${OPTIONAL_ID}/start`);
    assert.equal(locked.status, 403);
    assert.equal(locked.data.error, 'rewatch_required');
    assert.equal(
      (await post('quiz.taker', `/quiz/${OPTIONAL_ID}/submit`, { attemptId: 999, answers: [0, 0, 0, 0] })).status,
      400,
      'five answers are needed',
    );
  });

  test('a person with the report right may watch every video, and has none of their own', async () => {
    for (const id of [OWN, OPTIONAL_ID, OTHER]) {
      assert.equal((await get('reader', `/module/${id}`)).status, 200, id);
      assert.equal((await call('reader', 'GET', `/videos/${id}.mp4`)).status, 200, id);
    }
    assert.equal((await get('reader', `/module/${OTHER}`)).data.assigned, false);
    assert.equal((await post('reader', '/progress', { module: OTHER, ranges: [[0, 10]] })).status, 403);
    // The right to manage staff is not the right to watch.
    assert.equal((await call('manager', 'GET', `/videos/${OTHER}.mp4`)).status, 403);
  });

  test('a role that requires a video of another’s optional list gets it as required, once', async () => {
    const me = (await get('both.roles', '/me')).data;
    const required = ROLES.Pathologist.required;
    for (const id of required)
      assert.ok(
        me.modules.some((m) => m.id === id),
        id,
      );
    assert.equal(
      me.modules.length,
      new Set([...REQUIRED, ...required]).size,
      'the required lists are joined, without repeats',
    );
    assert.ok(!me.optional.some((m) => me.modules.some((r) => r.id === m.id)), 'nothing is both');
  });
});

describe('GET /me', () => {
  test('modules are the required videos, optional the optional ones, each in order, and overall counts required only', async () => {
    const me = (await get('finished', '/me')).data;
    assert.deepEqual(
      me.modules.map((m) => m.id),
      REQUIRED,
    );
    assert.deepEqual(
      me.optional.map((m) => m.id),
      OPTIONAL,
    );
    assert.deepEqual(me.overall, { assigned: REQUIRED.length, passed: 0, averageBest: null });
    for (const m of [...me.modules, ...me.optional]) {
      assert.deepEqual(
        Object.keys(m).sort(),
        Object.keys(me.modules[0]).sort(),
        'optional videos have the same status objects',
      );
      assert.equal(m.quiz, 'watch');
    }
  });

  test('a person with no videos has no optional ones either', async () => {
    const me = (await get('nobody', '/me')).data;
    assert.deepEqual([me.modules, me.optional], [[], []]);
  });
});

describe('completion counts the required videos only', () => {
  before(async () => {
    for (const id of REQUIRED) {
      watched('finished', id);
      await takeQuiz('finished', id, { right: true });
    }
    watched('finished', OPTIONAL_ID);
    await takeQuiz('finished', OPTIONAL_ID, { right: false });

    for (const id of REQUIRED.slice(0, -1)) {
      watched('almost', id);
      await takeQuiz('almost', id, { right: true });
    }
    watched('almost', OPTIONAL_ID);
    await takeQuiz('almost', OPTIONAL_ID, { right: true });

    watched('optional.only', OPTIONAL_ID);
    await takeQuiz('optional.only', OPTIONAL_ID, { right: true });
  });

  test('every required video passed and an optional one failed: the learner is complete', async () => {
    const me = (await get('finished', '/me')).data;
    assert.equal(me.overall.passed, REQUIRED.length);
    assert.equal(me.overall.assigned, REQUIRED.length);
    assert.equal(me.overall.averageBest, 100, 'the average best score is of the required videos');
    const optional = me.optional.find((m) => m.id === OPTIONAL_ID);
    assert.equal(optional.passed, false);
    assert.equal(optional.attempts, 1);
    assert.equal(optional.bestScore < 80, true);
  });

  test('only optional videos passed: the learner is at 0 of the required', async () => {
    const me = (await get('optional.only', '/me')).data;
    assert.equal(me.overall.passed, 0);
    assert.equal(me.overall.assigned, REQUIRED.length);
    assert.equal(me.overall.averageBest, null);
    assert.equal(me.optional.find((m) => m.id === OPTIONAL_ID).complete, true);
  });

  test('a passed optional video does not stand in for a required one', async () => {
    const me = (await get('almost', '/me')).data;
    assert.equal(me.overall.passed, REQUIRED.length - 1);
    assert.equal(me.optional.find((m) => m.id === OPTIONAL_ID).complete, true);
    const person = (await get('reader', '/report')).data.people.find((p) => p.username === 'almost');
    assert.equal(person.status, 'In progress');
    assert.equal(person.passed, REQUIRED.length - 1);
    assert.equal(person.assigned, REQUIRED.length);
    const csv = await call('reader', 'GET', '/api/report.csv?department=CSSD');
    const rows = parseCsv(csv.data.replace(/^\uFEFF/, '')).slice(1);
    assert.equal(rows.filter((r) => r[12] === 'Yes').length, REQUIRED.length - 1);
    assert.ok(rows.every((r) => r[5] === 'In progress'));
  });

  test('the report: each person’s counts, percentages, status and the department totals are of the required videos', async () => {
    const { data } = await get('reader', '/report');
    const person = (u) => data.people.find((p) => p.username === u);
    assert.equal(person('finished').status, 'Completed');
    assert.equal(person('finished').assigned, REQUIRED.length);
    assert.equal(person('finished').passed, REQUIRED.length);
    assert.equal(person('finished').averageBest, 100);
    assert.equal(person('finished').modules.length, REQUIRED.length);
    assert.equal(person('optional.only').passed, 0);
    assert.equal(person('optional.only').assigned, REQUIRED.length);
    assert.equal(person('optional.only').averageBest, null);
    assert.equal(person('optional.only').status, 'Not started', 'nothing required has been started');
    assert.equal(person('optional.only').modules.length, REQUIRED.length);
    assert.equal(person('learner').passed, 0);
    const lab = data.departments.find((d) => d.department === 'LAB');
    const labPeople = data.people.filter((p) => p.department === 'LAB' && p.active);
    assert.equal(lab.people, labPeople.length);
    assert.equal(lab.completed, labPeople.filter((p) => p.status === 'Completed').length);
    assert.equal(lab.completed, 1, 'only the learner who passed every required video');
    assert.equal(lab.modulesAssigned, labPeople.length * REQUIRED.length);
    assert.equal(lab.modulesPassed, REQUIRED.length, 'the optional videos passed add nothing');
    assert.equal(lab.averageBest, 100);
  });

  test('the report gives each person’s optional videos and how many were passed', async () => {
    const { data } = await get('reader', '/report');
    const person = (u) => data.people.find((p) => p.username === u);
    assert.equal(person('finished').optionalAssigned, OPTIONAL.length);
    assert.equal(person('finished').optionalPassed, 0);
    assert.equal(person('optional.only').optionalAssigned, OPTIONAL.length);
    assert.equal(person('optional.only').optionalPassed, 1);
    // Two roles: the optional videos of both, without any that either requires.
    const required = new Set([...REQUIRED, ...ROLES.Pathologist.required]);
    const optional = new Set([...OPTIONAL, ...ROLES.Pathologist.optional].filter((id) => !required.has(id)));
    assert.equal(person('both.roles').optionalAssigned, optional.size);
  });

  test('the CSV keeps its columns and gets the optional ones at the end, one row for each required video', async () => {
    const csv = await call('reader', 'GET', '/api/report.csv');
    assert.equal(csv.status, 200);
    const [header, ...rows] = parseCsv(csv.data.replace(/^\uFEFF/, ''));
    assert.equal(
      header.join(','),
      'Department,Name,User name,Roles,Account,Status,Module,Module title,Watched %,Attempts,Best score %,First attempt score %,Passed,Passed on (IST),Last activity (IST),Last sign-in (IST),Account created (IST),Optional videos,Optional videos passed',
    );
    const mine = rows.filter((r) => r[2] === 'finished');
    assert.equal(mine.length, REQUIRED.length);
    for (const cells of mine) {
      assert.equal(cells[5], 'Completed');
      assert.equal(cells[12], 'Yes');
      assert.deepEqual(cells.slice(-2), [String(OPTIONAL.length), '0']);
    }
    assert.ok(!rows.some((r) => r[6] === OPTIONAL_ID && r[2] === 'finished'));
    const only = rows.filter((r) => r[2] === 'optional.only');
    assert.equal(only.length, REQUIRED.length);
    for (const cells of only) {
      assert.equal(cells[12], 'No');
      assert.deepEqual(cells.slice(-2), [String(OPTIONAL.length), '1']);
    }
  });

  test('a person’s page lists the optional videos after the required ones, with the same detail', async () => {
    const { data } = await get('reader', '/report/person/finished');
    assert.deepEqual(
      data.modules.map((m) => m.id),
      REQUIRED,
    );
    assert.deepEqual(
      data.optional.map((m) => m.id),
      OPTIONAL,
    );
    assert.deepEqual(Object.keys(data.optional[0]).sort(), Object.keys(data.modules[0]).sort());
    const failed = data.optional.find((m) => m.id === OPTIONAL_ID);
    assert.equal(failed.attempts, 1);
    assert.equal(failed.passed, false);
    assert.equal(failed.history.length, 1);
    assert.ok(
      failed.history[0].questions.some((q) => !q.correct),
      'the questions answered wrongly',
    );
    assert.equal(failed.watchedPercent, 100);
    assert.equal(data.person.passed, REQUIRED.length);
    assert.equal(data.person.assigned, REQUIRED.length);
    assert.equal(data.person.optionalAssigned, OPTIONAL.length);
    assert.equal(data.person.optionalPassed, 0);
    assert.equal(data.person.status, 'Completed');
    // Nothing that gives an answer away.
    const text = JSON.stringify(data);
    assert.ok(!/"(answer|why|options)"/.test(text));
  });

  test('statistics of a video count every attempt, and "have" counts only those who are required to', async () => {
    const { data } = await get('reader', '/report');
    const stat = (id) => data.modules.find((m) => m.id === id);
    const optional = stat(OPTIONAL_ID);
    // Two failed attempts: by 'finished' and 'quiz.taker'; and one passed, by 'optional.only'.
    const attempts = sqlite
      .prepare('SELECT COUNT(*) AS n FROM attempts WHERE module = ? AND submitted_at IS NOT NULL')
      .get(OPTIONAL_ID).n;
    assert.equal(optional.attempts, attempts);
    assert.ok(attempts >= 3);
    const required = (await get('reader', '/report')).data.modules.find((m) => m.id === OWN);
    const have = data.people.filter((p) => p.active && p.modules.some((m) => m.id === OWN)).length;
    assert.equal(required.assigned, have);
    // The optional video is required of nobody here, unless a role requires it.
    const requiredOf = data.people.filter((p) => p.active && p.modules.some((m) => m.id === OPTIONAL_ID)).length;
    assert.equal(optional.assigned, requiredOf);
    assert.equal(
      optional.completed,
      data.people.filter((p) => p.modules.some((m) => m.id === OPTIONAL_ID && m.complete)).length,
    );
    // Every question of the video counts every attempt, whoever made it.
    const asked = optional.questions.reduce((n, q) => n + q.answered, 0);
    assert.equal(asked, attempts * 5);
  });
});

describe('HR’s staff routes give the number of required and optional videos', () => {
  const LAB_PERSON = { name: 'Lakshmi', department: 'LAB' };

  test('check: each row has videos (required) and optionalVideos', async () => {
    const { status, data } = await post('manager', '/staff/check', {
      people: [LAB_PERSON, { name: 'Wrong', department: 'NO SUCH' }],
    });
    assert.equal(status, 200);
    assert.equal(data.rows[0].videos, REQUIRED.length);
    assert.equal(data.rows[0].optionalVideos, OPTIONAL.length);
    assert.equal(data.rows[1].videos, 0);
    assert.equal(data.rows[1].optionalVideos, 0);
  });

  test('create, update and the list say it too', async () => {
    const created = await post('manager', '/staff/create', { people: [LAB_PERSON] });
    assert.equal(created.status, 200, JSON.stringify(created.data));
    assert.equal(created.data.created[0].videos, REQUIRED.length);
    assert.equal(created.data.created[0].optionalVideos, OPTIONAL.length);
    const username = created.data.created[0].username;
    const list = (await get('manager', '/staff')).data.people.find((p) => p.username === username);
    assert.equal(list.videos, REQUIRED.length);
    assert.equal(list.optionalVideos, OPTIONAL.length);
    const none = (await get('manager', '/staff')).data.people.find((p) => p.username === 'nobody');
    assert.deepEqual([none.videos, none.optionalVideos], [0, 0]);
    const moved = await post('manager', '/staff/update', { username, department: 'PATHOLOGY' });
    assert.equal(moved.status, 200, JSON.stringify(moved.data));
    assert.equal(moved.data.videos, ROLES.Pathologist.required.length);
    assert.equal(moved.data.optionalVideos, ROLES.Pathologist.optional.length);
  });
});

describe('GET /api/curriculum', () => {
  test('is for those who read the report, those who manage staff and the administrator, not for a learner', async () => {
    for (const user of ['reader', 'manager', 'admin']) assert.equal((await get(user, '/curriculum')).status, 200, user);
    assert.equal((await get('learner', '/curriculum')).status, 403);
    assert.equal((await get('nobody', '/curriculum')).status, 403);
    const signedOut = await worker.fetch(new Request('https://hc360.test/training/api/curriculum'), env);
    assert.equal(signedOut.status, 401);
  });

  test('gives each department with its roles, and each staff role with its two lists of videos', async () => {
    const { data } = await get('reader', '/curriculum');
    assert.deepEqual(Object.fromEntries(data.departments.map((d) => [d.department, d.roles])), DEPARTMENTS);
    const roles = Object.fromEntries(data.roles.map((r) => [r.id, r]));
    assert.ok(!('Patient' in roles));
    assert.deepEqual(
      Object.keys(roles).sort(),
      Object.keys(ROLES)
        .filter((r) => r !== 'Patient')
        .sort(),
    );
    for (const [id, role] of Object.entries(roles)) {
      assert.equal(role.label, MODULES.get(ROLES[id].required.find((v) => MODULES.get(v).role === id)).roleLabel, id);
      assert.deepEqual(
        role.required.map((v) => v.id),
        ROLES[id].required,
        id,
      );
      assert.deepEqual(
        role.optional.map((v) => v.id),
        ROLES[id].optional,
        id,
      );
      for (const v of [...role.required, ...role.optional]) {
        const m = MODULES.get(v.id);
        assert.deepEqual(v, { id: m.id, title: m.title, roleLabel: m.roleLabel, wave: m.wave, seconds: m.seconds });
      }
    }
  });

  test('holds nothing about a person and nothing of the quiz', async () => {
    const text = JSON.stringify((await get('admin', '/curriculum')).data);
    for (const name of ['finished', 'FINISHED', 'quiz.taker', 'both.roles', 'optional.only', 'hc360.test']) {
      assert.ok(!text.includes(name), name);
    }
    assert.ok(!/"(answer|why|options|stem|objectives|steps|username|name)"/.test(text));
  });

  test('the curriculum page is for the same people: a learner gets the forbidden page', async () => {
    for (const user of ['reader', 'manager', 'admin']) {
      const page = await call(user, 'GET', '/curriculum');
      assert.equal(page.status, 200, user);
      assert.equal(page.data, 'page /training/static/curriculum.html');
    }
    const forbidden = await call('learner', 'GET', '/curriculum');
    assert.equal(forbidden.status, 403);
    assert.equal(forbidden.data, 'page /training/static/forbidden.html');
  });
});
