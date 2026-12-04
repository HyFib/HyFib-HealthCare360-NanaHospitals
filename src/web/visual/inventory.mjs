// Lists the screens each role reaches in a demo build, walking it as capture.mjs and verify.mjs walk it
// (demo/lib/walk.mjs): every item of the role's menu, every tab, the records its lists lead to, and every patient's
// record and chart it may read. The pictures are taken later (shoot.mjs), from this list, in both builds alike.
//
//   node visual/inventory.mjs <dist-dir> <out.json> [role,role,…]
//
// VISUAL_PARALLEL (3) roles at a time; VISUAL_WALK_MINUTES (40) for each.

import { writeFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { PERSONAS } from '../demo/app/personas.ts';
import { walkRole } from '../demo/lib/walk.mjs';
import { launch, openRole, pool, readMeta, serve } from './lib.mjs';

const [DIST, OUT] = process.argv.slice(2, 4).map((p) => p && resolve(p));
if (!DIST || !OUT) throw new Error('Usage: node visual/inventory.mjs <dist-dir> <out.json> [role,role,…]');
const PARALLEL = Number(process.env.VISUAL_PARALLEL ?? 3);
const MAX_MINUTES = Number(process.env.VISUAL_WALK_MINUTES ?? 40);

const meta = readMeta(DIST);
const roles = (process.argv[4] ?? meta.roles.map((r) => r.role).join(',')).split(',');
const { base, close } = await serve(DIST);
const browser = await launch();
const result = {};

await pool(roles, PARALLEL, async (role) => {
  const startedAt = Date.now();
  try {
    const session = await openRole(browser, base, meta, role, { viewport: { width: 1440, height: 900 } });
    const screens = [];
    const { menu, visited } = await walkRole(session.page, {
      here: session.here,
      go: session.go,
      quiet: session.quiet,
      user: session.user,
      patients: session.portal ? [] : meta.patients,
      outOfTime: () => Date.now() - startedAt > MAX_MINUTES * 60_000,
      onScreen: (path) => screens.push(path),
      app: session.portal ? 'portal' : 'staff',
    });
    await session.context.close();
    result[role] = {
      app: session.person.app,
      places: (PERSONAS.find((p) => p.role === role)?.places ?? []).map((p) => p.path),
      screens: [...new Set([...screens, ...visited])],
      menu: menu.map((m) => ({ category: m.category ?? null, label: m.label, path: m.path ?? null, error: !!m.error })),
      minutes: Math.round((Date.now() - startedAt) / 6000) / 10,
      outOfTime: Date.now() - startedAt > MAX_MINUTES * 60_000,
    };
    console.log(
      `${role}: ${result[role].screens.length} screens, ${result[role].menu.length} menu items, ${result[role].minutes} min`,
    );
  } catch (error) {
    result[role] = { failed: String(error.message ?? error).split('\n')[0] };
    console.log(`${role}: failed — ${result[role].failed}`);
  }
});

await browser.close();
close();
writeFileSync(OUT, JSON.stringify(result, null, 2));
