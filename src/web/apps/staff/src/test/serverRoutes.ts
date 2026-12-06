import { readFileSync } from 'node:fs';
import { join } from 'node:path';

// Every route of the server's API with its permission rules, as StaffAccessFixtureTests writes them into
// serverAccess.json, and the server's rule for a path. The role-access check (roleAccess.ts) and the check of the
// document addresses (lib/documentAddresses.test.ts) read them.

interface ServerAccess {
  roles: Record<string, string[]>;
  /**
   * "/api/v1/emr/templates/{id:guid} clinical.emr.read|clinical.templates.manage": every comma part must be held; "-" for a
   * route that asks for no permission (any signed-in user, or anyone).
   */
  reads: string[];
  /** "POST /api/v1/mrd/records/{id:guid}/complete mrd.records", as for reads. */
  writes: string[];
  /** Each kind of change a second person approves ("purchase.grn"), with the permission its approver holds. */
  approvals: Record<string, string>;
}

/** The rule of a route that asks for no permission (StaffAccessFixtureTests.NoPermission). */
const NO_PERMISSION = '-';

export const access = JSON.parse(readFileSync(join(import.meta.dirname, 'serverAccess.json'), 'utf8')) as ServerAccess;

export interface Rule {
  segments: string[];
  rules: string[][];
}

const rule = (path: string, rules: string): Rule => ({
  segments: path.split('/'),
  rules: rules === NO_PERMISSION ? [] : rules.split(',').map((r) => r.split('|')),
});

export const reads = access.reads.map((line) => {
  const [path, rules] = line.split(' ');
  return rule(path!, rules!);
});

export const writes = new Map<string, Rule[]>();
for (const line of access.writes) {
  const [method, path, rules] = line.split(' ');
  writes.set(method!, [...(writes.get(method!) ?? []), rule(path!, rules!)]);
}

/** The server's rule for a path among `rules`; a literal segment beats a {parameter}. */
export function ruleFor(rules: readonly Rule[], path: string) {
  const parts = path.replace(/\/$/, '').split('/');
  const literal = (segments: string[]) => segments.filter((s) => !s.startsWith('{')).length;
  return rules
    .filter(
      (r) =>
        r.segments.length === parts.length &&
        r.segments.every((s, i) => s === parts[i] || (s.startsWith('{') && s.endsWith('}'))),
    )
    .sort((a, b) => literal(b.segments) - literal(a.segments))[0];
}
