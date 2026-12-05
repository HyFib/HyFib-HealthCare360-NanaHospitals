// Builds this checkout's staff app and patient portal around the demo's recorded morning, for the visual regression
// (visual/README.md). The data files are the committed demo's (demo/site/data), unchanged, so this build and the
// published demo answer every screen with the same recording and differ only in the apps' code.
//
//   node visual/build.mjs <demo-site-dir> <out-dir>
//
// The app is built as demo/build.mjs builds it (the same Vite options, resolution and page); only the data step is
// left out. Keep the two in step: a change to how build.mjs builds or assembles the page belongs here too.

import { cpSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const HERE = dirname(fileURLToPath(import.meta.url));
const STAFF = resolve(HERE, '../apps/staff');
const STAFF_SRC = join(STAFF, 'src');
const PORTAL_SRC = resolve(HERE, '../apps/portal/src');
const DEMO_APP = resolve(HERE, '../demo/app');

const [SITE, OUT] = process.argv.slice(2, 4).map((p) => p && resolve(p));
if (!SITE || !OUT) {
  throw new Error('Usage: node visual/build.mjs <demo-site-dir> <out-dir>');
}

const fromStaff = createRequire(join(STAFF, 'package.json'));
const { build } = await import(pathToFileURL(fromStaff.resolve('vite')).href);
const { default: react } = await import(pathToFileURL(fromStaff.resolve('@vitejs/plugin-react')).href);

/** As demo/build.mjs: `@/` is each app's own source, and the demo's modules import packages as the app they start. */
function resolveLikeTheApps() {
  const source = { staff: STAFF_SRC, portal: PORTAL_SRC };
  const entry = { staff: join(STAFF_SRC, 'main.tsx'), portal: join(PORTAL_SRC, 'main.tsx') };
  const appOf = (importer) =>
    importer.startsWith(`${PORTAL_SRC}/`) || importer === join(DEMO_APP, 'portal.tsx') ? 'portal' : 'staff';
  return {
    name: 'hc360-visual:resolve-like-the-apps',
    enforce: 'pre',
    async resolveId(id, importer, options) {
      if (!importer) return null;
      const app = appOf(importer);
      if (id.startsWith('@/')) {
        return this.resolve(join(source[app], id.slice(2)), importer, { ...options, skipSelf: true });
      }
      if (!importer.startsWith(DEMO_APP) || /^[./\0]/.test(id)) return null;
      return this.resolve(id, entry[app], { ...options, skipSelf: true });
    },
  };
}

rmSync(OUT, { recursive: true, force: true });
await build({
  configFile: false,
  root: DEMO_APP,
  base: './',
  logLevel: 'warn',
  plugins: [resolveLikeTheApps(), react()],
  resolve: {
    alias: [{ find: /^@microsoft\/signalr$/, replacement: join(DEMO_APP, 'signalr.ts') }],
  },
  build: {
    outDir: OUT,
    emptyOutDir: true,
    sourcemap: false,
    chunkSizeWarningLimit: 20_000,
    cssCodeSplit: true,
    rollupOptions: {
      output: {
        entryFileNames: 'assets/[name]-[hash].js',
        chunkFileNames: 'assets/[name]-[hash].js',
        assetFileNames: 'assets/[name]-[hash][extname]',
      },
    },
  },
});

// The recording, exactly as published.
mkdirSync(join(OUT, 'data'), { recursive: true });
cpSync(join(SITE, 'data'), join(OUT, 'data'), { recursive: true });
const meta = JSON.parse(
  readFileSync(join(SITE, 'data/meta.js'), 'utf8')
    .replace(/^self\.HC360_DEMO = /, '')
    .replace(/;\s*$/, ''),
);

// The page, as demo/build.mjs writes it: what goes inside the Artifact's document.
const built = readFileSync(join(OUT, 'index.html'), 'utf8');
const scripts = [...built.matchAll(/<script type="module"[^>]*src="([^"]+)"[^>]*><\/script>/g)].map((m) => m[1]);
const styles = [...built.matchAll(/<link rel="stylesheet"[^>]*href="([^"]+)"[^>]*>/g)].map((m) => m[1]);
const css = styles.map((href) => readFileSync(join(OUT, href), 'utf8')).join('\n');
for (const href of styles) rmSync(join(OUT, href));
const page = `<title>HealthCare360 Demo</title>
<meta name="description" content="The HealthCare360 staff app and patient portal replaying a recorded morning at ${meta.facility}: choose a role and look around.">
<style>
${css}
/* The demo badge sits at the foot of the navigation: its last items can scroll up above it. */
.fui-NavDrawerBody { padding-bottom: 112px !important; }
#root:empty::before { content: "Loading the HealthCare360 demo…"; display: block; padding: 32px; font: 15px/1.5 "Segoe UI", system-ui, sans-serif; color: #42474a; }
</style>
<div id="root"></div>
<script src="data/meta.js"></script>
${scripts.map((src) => `<script type="module" src="${src}"></script>`).join('\n')}
`;
writeFileSync(join(OUT, 'index.html'), page);
console.log(`Built ${OUT} around ${SITE}/data (${meta.roles.length} roles, clock ${meta.clockStart}).`);
