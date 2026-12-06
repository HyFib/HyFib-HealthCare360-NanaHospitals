// The real HC360 stack for the end-to-end tests (e2e/README.md). Each instance is a server of its own, run from one
// published build, with a PostgreSQL cluster of its own and a Redis of its own. The server and its database take their
// time from the instance's clock file (libfaketime), so a journey can move its hospital's clock without moving
// another's. Both run in the hospital's time zone, as a hospital's server does (deploy/windows/Install-PostgreSQL.ps1
// sets the database's).
//
// E2E_ROOT holds the instances, one folder each (it has no default: instancesFolder below), and E2E_SERVER the
// published server (E2E_ROOT/server by default):
//
//   dotnet publish src/server/HyFib.HealthCare360.Server -c Release -o $E2E_ROOT/server -p:UseAppHost=false
//
// That is done after `pnpm -r --filter './apps/**' build`: the build writes both apps into the server's wwwroot.

import { execFileSync, spawn } from 'node:child_process';
import {
  chmodSync,
  chownSync,
  existsSync,
  lstatSync,
  mkdirSync,
  openSync,
  readFileSync,
  readdirSync,
  realpathSync,
  rmSync,
  statSync,
  writeFileSync,
} from 'node:fs';
import { request } from 'node:https';
import { basename, dirname, join, resolve } from 'node:path';

/**
 * The instances' folder, E2E_ROOT, made if it is missing (not its parent). Each server runs a script from it (the PDF
 * browser's wrapper), so no one but the user may change what is in it: it must be the user's own, written to by no one
 * else, and each folder above it root's or the user's, one that others may write to (/var/tmp) keeping each entry to its
 * owner (the sticky bit), so that no one can put another folder in its place. Anything else is refused, not used. There
 * is no default: in the system's temporary folder anyone could make the folder first.
 */
function instancesFolder(path) {
  const refuse = (why) => {
    throw new Error(`E2E_ROOT${path ? ` ${path}` : ''} ${why}: see e2e/README.md, "Setting up".`);
  };
  if (!path) refuse('is not set');
  const me = process.getuid();
  const name = basename(resolve(path));
  let parent = '';
  try {
    parent = realpathSync(dirname(resolve(path)));
  } catch {
    refuse('is in a folder that does not exist');
  }
  for (let dir = parent; ; dir = dirname(dir)) {
    const { uid, mode } = statSync(dir);
    const othersMayChange = (uid !== 0 && uid !== me) || (mode & 0o022 && !(mode & 0o1000));
    if (othersMayChange) refuse(`is in ${dir}, which others could change`);
    if (dir === dirname(dir)) break;
  }
  const root = join(parent, name);
  try {
    mkdirSync(root, { mode: 0o755 });
    chmodSync(root, 0o755); // whatever the umask: PostgreSQL, as its own user, reaches it, and no one else writes to it
  } catch (error) {
    if (error.code !== 'EEXIST') throw error;
  }
  const folder = lstatSync(root);
  if (!folder.isDirectory()) refuse('is not a folder (a link to one is not taken)');
  if (folder.uid !== me) refuse('belongs to someone else');
  if (folder.mode & 0o022) refuse('can be written to by others');
  return root;
}

export const ROOT = instancesFolder(process.env.E2E_ROOT);
export const SERVER = process.env.E2E_SERVER ?? join(ROOT, 'server');
/** The demo accounts' password (the bootstrap administrator's). It must not contain the hospital's name. */
export const PASSWORD = process.env.E2E_PASSWORD ?? 'E2e-Test-Pass-2026!';
export const FACILITY = { code: 'TH', name: 'HC360 Test Hospital' };
export const ZONE = 'Asia/Kolkata';

const FAKETIME = process.env.E2E_FAKETIME_DIR ?? '/usr/lib/x86_64-linux-gnu/faketime';
const CHROMIUM = process.env.CHROMIUM_PATH ?? '/opt/pw-browsers/chromium';
const AS_ROOT = process.getuid?.() === 0;

/** The newest PostgreSQL on the machine (E2E_PG_BIN to choose another). */
function pgBin() {
  if (process.env.E2E_PG_BIN) return process.env.E2E_PG_BIN;
  const versions = readdirSync('/usr/lib/postgresql')
    .filter((v) => /^\d+$/.test(v))
    .sort((a, b) => Number(b) - Number(a));
  if (!versions.length) throw new Error('No PostgreSQL under /usr/lib/postgresql: set E2E_PG_BIN.');
  return `/usr/lib/postgresql/${versions[0]}/bin`;
}

/** Slot n's ports: the staff app 7400+10n, the portal 7401+10n, PostgreSQL 55400+n, Redis 63400+n. */
export function ports(slot) {
  return { staff: 7400 + slot * 10, portal: 7401 + slot * 10, pg: 55400 + slot, redis: 63400 + slot };
}

const dirOf = (name) => join(ROOT, name);
const instanceFile = (name) => join(dirOf(name), 'instance.json');

export function readInstance(name) {
  const file = instanceFile(name);
  if (!existsSync(file)) throw new Error(`No instance "${name}" in ${ROOT}: run node e2e/stack.mjs up ${name} <slot>.`);
  return JSON.parse(readFileSync(file, 'utf8'));
}

/** Runs a PostgreSQL tool as the postgres user (it refuses root), with the instance's clock. */
function asPostgres(dir, tool, args, { clock = true } = {}) {
  const env = clock ? ['env', ...faketimeEnv(dir, 'libfaketime.so.1').map(([k, v]) => `${k}=${v}`)] : [];
  const command = [...env, join(pgBin(), tool), ...args];
  return AS_ROOT
    ? execFileSync('runuser', ['-u', 'postgres', '--', ...command], { encoding: 'utf8', stdio: 'pipe' })
    : execFileSync(command[0], command.slice(1), { encoding: 'utf8', stdio: 'pipe' });
}

function faketimeEnv(dir, library) {
  return [
    ['LD_PRELOAD', join(FAKETIME, library)],
    ['FAKETIME_TIMESTAMP_FILE', join(dir, 'clock.txt')],
    ['FAKETIME_CACHE_DURATION', '1'],
    ['FAKETIME_DONT_FAKE_MONOTONIC', '1'],
    // libfaketime's fix for timed waits on the monotonic clock makes .NET's timer and finalizer threads spin, a core
    // each; without it they sleep as they should, and the clock still moves.
    ['FAKETIME_FORCE_MONOTONIC_FIX', '0'],
    ['TZ', ZONE],
  ];
}

const psql = (instance, sql) =>
  execFileSync(
    'psql',
    [`postgresql://postgres@127.0.0.1:${instance.ports.pg}/postgres`, '-v', 'ON_ERROR_STOP=1', '-Atc', sql],
    {
      encoding: 'utf8',
      stdio: 'pipe',
    },
  );

/** The hospital CA the instance's server makes in its data folder as it first starts; it signs the server's certificate. */
export const hospitalCa = (instance) => join(instance.dir, 'data', 'certs', 'hc360-hospital-ca.crt');

/**
 * GET over HTTPS to the instance, status and Date. Only the instance's hospital CA is trusted, as a hospital's workstation
 * trusts its server; until the server has made it, nothing answers (status 0).
 */
export function get(instance, path, timeout = 5000) {
  return new Promise((resolve) => {
    const ca = existsSync(hospitalCa(instance)) ? readFileSync(hospitalCa(instance)) : null;
    if (!ca) {
      resolve({ status: 0, date: null });
      return;
    }
    const req = request(`${instance.staff}${path}`, { method: 'GET', ca, timeout }, (res) => {
      res.resume();
      res.on('end', () =>
        resolve({ status: res.statusCode, date: res.headers.date ? new Date(res.headers.date) : null }),
      );
    });
    req.on('error', () => resolve({ status: 0, date: null }));
    req.on('timeout', () => req.destroy());
    req.end();
  });
}

const alive = (pid) => {
  try {
    process.kill(pid, 0);
    return true;
  } catch {
    return false;
  }
};
const sleep = (ms) => new Promise((done) => setTimeout(done, ms));

function startDatabase(instance) {
  const dir = instance.dir;
  const data = join(dir, 'pg');
  if (!existsSync(join(data, 'PG_VERSION'))) {
    mkdirSync(data, { recursive: true });
    if (AS_ROOT) chownSync(data, uid('postgres'), gid('postgres'));
    asPostgres(dir, 'initdb', ['-D', data, '-U', 'postgres', '-A', 'trust', '-E', 'UTF8', '--no-instructions'], {
      clock: false,
    });
  }
  // A test database: nothing here needs to survive a power cut, so it does not wait for the disk.
  const options = [
    `-p ${instance.ports.pg}`,
    '-c listen_addresses=127.0.0.1',
    "-c unix_socket_directories=''",
    `-c timezone=${ZONE}`,
    `-c log_timezone=${ZONE}`,
    '-c fsync=off',
    '-c synchronous_commit=off',
    '-c full_page_writes=off',
    '-c shared_buffers=64MB',
    '-c max_connections=200',
  ].join(' ');
  asPostgres(dir, 'pg_ctl', ['-D', data, '-l', join(dir, 'logs', 'postgres.log'), '-o', options, '-w', 'start']);
}

function stopDatabase(instance) {
  const data = join(instance.dir, 'pg');
  if (!existsSync(join(data, 'postmaster.pid'))) return;
  try {
    asPostgres(instance.dir, 'pg_ctl', ['-D', data, '-m', 'fast', '-w', 'stop'], { clock: false });
  } catch {
    // Already stopped.
  }
}

function startRedis(instance) {
  execFileSync('redis-server', [
    '--port',
    String(instance.ports.redis),
    '--bind',
    '127.0.0.1',
    '--save',
    '',
    '--appendonly',
    'no',
    '--daemonize',
    'yes',
    '--pidfile',
    join(instance.dir, 'redis.pid'),
    '--logfile',
    join(instance.dir, 'logs', 'redis.log'),
    '--dir',
    instance.dir,
  ]);
}

function stopRedis(instance) {
  try {
    execFileSync('redis-cli', ['-p', String(instance.ports.redis), 'shutdown', 'nosave'], { stdio: 'pipe' });
  } catch {
    // Already stopped.
  }
}

const uid = (user) => Number(execFileSync('id', ['-u', user], { encoding: 'utf8' }).trim());
const gid = (user) => Number(execFileSync('id', ['-g', user], { encoding: 'utf8' }).trim());

/**
 * Chromium for the server's PDFs (ADR-009 prints them with Edge on Windows). The server hands the browser the two ends of
 * its DevTools pipes with --remote-debugging-io-pipes, which only Windows builds read; on Linux the browser reads fd 3
 * and writes fd 4, so the wrapper moves the inherited handles there. It also leaves the fake clock behind (the server
 * lays out each document, dates included, before the browser sees it), and, as root, turns off the sandbox, which
 * Chromium refuses to run as root with.
 */
function pdfBrowser() {
  const wrapper = join(ROOT, 'chromium-for-pdfs.sh');
  writeFileSync(
    wrapper,
    `#!/bin/bash
args=()
for arg in "$@"; do
  case "$arg" in
    --remote-debugging-io-pipes=*) pipes="\${arg#*=}" ;;
    *) args+=("$arg") ;;
  esac
done
if [ -n "$pipes" ]; then
  exec 10<&"\${pipes%,*}" 11>&"\${pipes#*,}"
  exec 3<&10 4>&11 10<&- 11>&-
fi
unset LD_PRELOAD FAKETIME_TIMESTAMP_FILE
exec ${CHROMIUM}${AS_ROOT ? ' --no-sandbox' : ''} "\${args[@]}"
`,
    { mode: 0o755 },
  );
  return wrapper;
}

function serverEnv(instance) {
  const { ports: p, dir } = instance;
  return {
    ...process.env,
    ASPNETCORE_ENVIRONMENT: 'Development', // makes the demo accounts, one per role
    DOTNET_ROLL_FORWARD: 'Major', // the build targets .NET 10; a machine with only a newer runtime runs it on that
    DOTNET_CLI_TELEMETRY_OPTOUT: '1',
    HC360_ConnectionStrings__Hospital: `Host=127.0.0.1;Port=${p.pg};Database=hc360;Username=postgres;Maximum Pool Size=60`,
    HC360_ConnectionStrings__Redis: `127.0.0.1:${p.redis}`,
    HC360_HealthCare360__DataDirectory: join(dir, 'data'),
    HC360_HealthCare360__HttpsPort: String(p.staff),
    HC360_HealthCare360__PortalHttpsPort: String(p.portal),
    HC360_HealthCare360__ApiReferencePort: String(p.staff + 2),
    HC360_HealthCare360__EnableApiReference: 'false',
    HC360_HealthCare360__SeedDemoData: 'true',
    HC360_HealthCare360__DefaultFacilityCode: FACILITY.code,
    HC360_HealthCare360__DefaultFacilityName: FACILITY.name,
    HC360_HealthCare360__Bootstrap__AdminPassword: PASSWORD,
    HC360_HealthCare360__Bootstrap__RequirePasswordChange: 'false',
    HC360_HealthCare360__Security__EnforceMfa: 'false',
    HC360_HealthCare360__Security__AdministrationRequiresDesktop: 'false',
    // The tests sign in often and open many screens quickly.
    HC360_HealthCare360__RateLimits__SignIn__PermitLimit: '2000',
    HC360_HealthCare360__RateLimits__PerUser__TokenLimit: '4000',
    HC360_HealthCare360__RateLimits__PerUser__TokensPerPeriod: '2000',
    // Nothing on a test machine to advertise to, no WiFi to watch, no national time server to compare a moved clock
    // with, and nothing worth a backup.
    HC360_HealthCare360__Network__EnableMdns: 'false',
    HC360_HealthCare360__Network__EnableWifiMonitor: 'false',
    HC360_HealthCare360__TimeSync__Enabled: 'false',
    HC360_HealthCare360__Backup__Enabled: 'false',
    HC360_HealthCare360__Backup__BeforeMigrations: 'false',
    HC360_HealthCare360__Pdf__BrowserPath: pdfBrowser(),
    HC360_Serilog__MinimumLevel__Default: 'Information',
    ...Object.fromEntries(faketimeEnv(dir, 'libfaketimeMT.so.1')),
  };
}

async function startServer(instance) {
  const out = openSync(join(instance.dir, 'logs', 'server.out'), 'a');
  const child = spawn('dotnet', [join(instance.server, 'HyFib.HealthCare360.Server.dll')], {
    cwd: instance.server,
    env: serverEnv(instance),
    detached: true, // its own process group, so stopping it stops the browser it prints PDFs with
    stdio: ['ignore', out, out],
  });
  child.unref();
  writeFileSync(join(instance.dir, 'server.pid'), String(child.pid));
  // Migrations and the demo seed run before the web server listens, so a ready answer means a seeded hospital.
  const started = Date.now();
  while (Date.now() - started < 300_000) {
    if (!alive(child.pid)) {
      throw new Error(`The server stopped while starting: see ${join(instance.dir, 'logs', 'server.out')}`);
    }
    if ((await get(instance, '/health/ready')).status === 200) {
      return Math.round((Date.now() - started) / 100) / 10;
    }
    await sleep(1000);
  }
  throw new Error(`The server was not ready in 5 minutes: see ${join(instance.dir, 'logs', 'server.out')}`);
}

async function stopServer(instance) {
  const file = join(instance.dir, 'server.pid');
  if (!existsSync(file)) return;
  const pid = Number(readFileSync(file, 'utf8'));
  for (const [signal, wait] of [
    ['SIGTERM', 20_000],
    ['SIGKILL', 5_000],
  ]) {
    if (!alive(pid)) break;
    try {
      process.kill(-pid, signal);
    } catch {
      process.kill(pid, signal);
    }
    const until = Date.now() + wait;
    while (alive(pid) && Date.now() < until) await sleep(250);
  }
  rmSync(file, { force: true });
}

/** An empty database, an empty data folder (keys, certificate, documents), an empty Redis, and the clock at now. */
function wipe(instance) {
  psql(instance, 'DROP DATABASE IF EXISTS hc360 WITH (FORCE)');
  psql(instance, "CREATE DATABASE hc360 ENCODING 'UTF8'");
  execFileSync('redis-cli', ['-p', String(instance.ports.redis), 'flushall'], { stdio: 'pipe' });
  rmSync(join(instance.dir, 'data'), { recursive: true, force: true });
  mkdirSync(join(instance.dir, 'data'), { recursive: true });
  writeFileSync(join(instance.dir, 'clock.txt'), '+0\n', { mode: 0o644 });
}

/** Starts instance `name` in slot `slot` from an empty database, which the server migrates and seeds as it starts. */
export async function up(name, slot, { server = SERVER } = {}) {
  if (!existsSync(join(server, 'HyFib.HealthCare360.Server.dll'))) {
    throw new Error(`No published server in ${server}: see e2e/README.md, "Setting up".`);
  }
  const dir = dirOf(name);
  if (existsSync(instanceFile(name))) await down(name);
  // PostgreSQL runs as its own user: it must reach the folder, and write its log beside the server's.
  mkdirSync(join(dir, 'logs'), { recursive: true, mode: 0o755 });
  if (AS_ROOT) chownSync(join(dir, 'logs'), uid('postgres'), gid('postgres'));
  writeFileSync(join(dir, 'clock.txt'), '+0\n', { mode: 0o644 });
  const p = ports(slot);
  const instance = {
    name,
    slot,
    dir,
    server,
    ports: p,
    staff: `https://localhost:${p.staff}`,
    portal: `https://localhost:${p.portal}`,
    db: `postgresql://postgres@127.0.0.1:${p.pg}/hc360`,
    clockFile: join(dir, 'clock.txt'),
    password: PASSWORD,
    facility: FACILITY,
    zone: ZONE,
  };
  startDatabase(instance);
  startRedis(instance);
  wipe(instance);
  const seconds = await startServer(instance);
  instance.startedAt = new Date().toISOString();
  writeFileSync(instanceFile(name), JSON.stringify(instance, null, 2));
  return { instance, seconds };
}

/** The same instance again from an empty database, the clock back at now. */
export async function fresh(name) {
  const instance = readInstance(name);
  await stopServer(instance);
  wipe(instance);
  const seconds = await startServer(instance);
  instance.startedAt = new Date().toISOString();
  writeFileSync(instanceFile(name), JSON.stringify(instance, null, 2));
  return { instance, seconds };
}

/** Stops the server, Redis and PostgreSQL; the folder stays, with its logs. */
export async function down(name) {
  const file = instanceFile(name);
  if (!existsSync(file)) return;
  const instance = JSON.parse(readFileSync(file, 'utf8'));
  await stopServer(instance);
  stopRedis(instance);
  stopDatabase(instance);
  rmSync(file, { force: true });
}

export async function status(name) {
  const instance = readInstance(name);
  const ready = await get(instance, '/health/ready');
  return {
    name,
    staff: instance.staff,
    portal: instance.portal,
    db: instance.db,
    ready: ready.status,
    now: ready.date,
  };
}
