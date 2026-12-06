// The instance's database, asked directly: the end-to-end tests' oracle for what a screen claims it saved (README.md,
// "Judging a step"). psql reads the query from stdin, so `:'name'` stands for a value passed in `values`, quoted as a
// literal, and `:name` for one put in as it is.

import { execFileSync } from 'node:child_process';

export class Db {
  /** @param {string} uri a connection URI, such as the instance's `db` */
  constructor(uri) {
    this.uri = uri;
  }

  /** The rows `sql` returns, as objects keyed by column name (json_agg, so numbers, booleans and json keep their types). */
  rows(sql, values = {}) {
    const query = `select coalesce(json_agg(t), '[]'::json) from (${sql.trim().replace(/;$/, '')}) t;`;
    const variables = Object.entries(values).flatMap(([name, value]) => ['-v', `${name}=${value}`]);
    const out = execFileSync('psql', [this.uri, '-At', '-v', 'ON_ERROR_STOP=1', ...variables], {
      input: query,
      encoding: 'utf8',
      maxBuffer: 64 * 1024 * 1024,
    });
    return JSON.parse(out);
  }

  /** The first row, or undefined. */
  one(sql, values = {}) {
    return this.rows(sql, values)[0];
  }

  /** The first column of the first row, or undefined. */
  value(sql, values = {}) {
    const row = this.one(sql, values);
    return row === undefined ? undefined : Object.values(row)[0];
  }

  /** Runs statements that return nothing (setup only: a test judges, it does not arrange, through SQL). */
  exec(sql, values = {}) {
    const variables = Object.entries(values).flatMap(([name, value]) => ['-v', `${name}=${value}`]);
    execFileSync('psql', [this.uri, '-q', '-v', 'ON_ERROR_STOP=1', ...variables], { input: sql, encoding: 'utf8' });
  }

  /** Audit events since `since` (a Date or ISO string), oldest first, optionally of one action or for one patient. */
  audit({ since, action, patientId, entityId } = {}) {
    const where = ['true'];
    const values = {};
    if (since) {
      where.push(`occurred_at >= :'since'::timestamptz`);
      values.since = new Date(since).toISOString();
    }
    if (action) {
      where.push(`action like :'action'`);
      values.action = action;
    }
    if (patientId) {
      where.push(`patient_id = :'patientId'::uuid`);
      values.patientId = patientId;
    }
    if (entityId) {
      where.push(`entity_id = :'entityId'`);
      values.entityId = String(entityId);
    }
    return this.rows(
      `select id, occurred_at, category, action, severity, entity_type, entity_id, patient_id, user_name, summary, details
       from audit.audit_events where ${where.join(' and ')} order by id`,
      values,
    );
  }

  /** Messages the server queued (SMS, e-mail, WhatsApp, integrations) since `since`, oldest first. */
  outbox({ since, type } = {}) {
    const where = ['true'];
    const values = {};
    if (since) {
      where.push(`created_at >= :'since'::timestamptz`);
      values.since = new Date(since).toISOString();
    }
    if (type) {
      where.push(`type like :'type'`);
      values.type = type;
    }
    return this.rows(
      `select id, type, payload, status, attempts, created_at, last_error from platform.outbox_messages
       where ${where.join(' and ')} order by created_at, id`,
      values,
    );
  }

  /** The codes the server queued by SMS from template `templateKey` to `phone` (+91…), newest last, as {id, code}. */
  sentCodes(templateKey, phone) {
    return this.rows(
      `select id, payload->'values'->>'code' as code from platform.outbox_messages
       where payload->>'templateKey' = :'templateKey' and payload->>'to' = :'phone' order by created_at, id`,
      { templateKey, phone },
    );
  }
}
