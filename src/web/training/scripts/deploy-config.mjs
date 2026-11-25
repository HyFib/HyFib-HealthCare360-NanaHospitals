// Writes the Wrangler configuration that deploys the demo with the training portal (src/web/training/README.md). The
// Demo site workflow runs it when the repository variable TRAINING_D1_ID is set:
//
//   node src/web/training/scripts/deploy-config.mjs .github/demo-site/wrangler.jsonc <D1 database id> <out.json>
//
// It starts from the demo's own configuration (the Worker hc360-demo, its domain, its assets in dist/) and adds the
// portal: its script (worker.mjs), run first for /training and /training/* only, the assets as the binding ASSETS, the
// D1 database hc360-training (with this folder's migrations) as DB, and the R2 bucket hc360-training-videos as VIDEOS.
// Paths in the output are relative to it, as Wrangler reads them.

import { readFileSync, writeFileSync } from 'node:fs';
import { dirname, relative, resolve, sep } from 'node:path';
import { fileURLToPath } from 'node:url';

const HERE = dirname(fileURLToPath(import.meta.url));
const PORTAL = resolve(HERE, '..');

// JSON with comments (line and block comments) and trailing commas, as Wrangler's .jsonc files have them.
export function parseJsonc(text) {
  let out = '';
  let inString = false;
  for (let i = 0; i < text.length; i++) {
    const c = text[i];
    if (inString) {
      out += c;
      if (c === '\\') out += text[++i] ?? '';
      else if (c === '"') inString = false;
    } else if (c === '"') {
      inString = true;
      out += c;
    } else if (c === '/' && text[i + 1] === '/') {
      while (i < text.length && text[i] !== '\n') i++;
      out += '\n';
    } else if (c === '/' && text[i + 1] === '*') {
      i += 2;
      while (i < text.length && !(text[i] === '*' && text[i + 1] === '/')) i++;
      i++;
    } else out += c;
  }
  return JSON.parse(out.replace(/,(\s*[}\]])/g, '$1'));
}

const D1_ID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** The portal's configuration, from the demo's (`base`, read from `baseFile`), to be written at `outFile`. */
export function portalConfig(base, baseFile, outFile, databaseId) {
  if (!D1_ID.test(databaseId))
    throw new Error(`"${databaseId}" is not a D1 database id (8-4-4-4-12 hexadecimal digits)`);
  const outDir = dirname(resolve(outFile));
  const from = (path) => {
    const rel = relative(outDir, path).split(sep).join('/');
    return rel.startsWith('.') ? rel : `./${rel}`;
  };
  const baseDir = dirname(resolve(baseFile));
  const config = { ...base };
  if (base.$schema) config.$schema = from(resolve(baseDir, base.$schema));
  config.main = from(resolve(PORTAL, 'worker.mjs'));
  config.assets = {
    ...base.assets,
    directory: from(resolve(baseDir, base.assets.directory)),
    binding: 'ASSETS',
    run_worker_first: ['/training', '/training/*'],
  };
  config.d1_databases = [
    {
      binding: 'DB',
      database_name: 'hc360-training',
      database_id: databaseId,
      migrations_dir: from(resolve(PORTAL, 'migrations')),
    },
  ];
  config.r2_buckets = [{ binding: 'VIDEOS', bucket_name: 'hc360-training-videos' }];
  return config;
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const [baseFile, databaseId, outFile] = process.argv.slice(2);
  if (!baseFile || !databaseId || !outFile) {
    console.error(
      'Usage: node src/web/training/scripts/deploy-config.mjs <wrangler.jsonc> <D1 database id> <out.json>',
    );
    process.exit(2);
  }
  try {
    const config = portalConfig(parseJsonc(readFileSync(baseFile, 'utf8')), baseFile, outFile, databaseId.trim());
    writeFileSync(outFile, `${JSON.stringify(config, null, 2)}\n`);
    console.log(`${outFile}: ${config.name} with the training portal (D1 ${config.d1_databases[0].database_id})`);
  } catch (error) {
    console.error(error.message);
    process.exit(1);
  }
}
