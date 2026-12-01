// The training videos as a folder per department of the hospital (content/departments.json): each department's
// required videos, numbered in the order to watch them, and its optional ones in Optional/, each with its captions
// (.srt) beside it so that a player shows them, and a README.txt. They are the videos the portal gives each person of
// that department, in the same order (lib/accounts.mjs, videosForRoles). Watching them here counts for nothing: the
// quizzes, and each person's progress, are in the portal.
//
//   node src/web/training/scripts/department-folders.mjs <videos> <out> [--copy]
//
// <videos> holds <id>.mp4 (and <id>.srt) for each module, in it or up to two folders down, as the portal looks for
// them (node/bindings.mjs): the unzipped video package, or training/out. The files in <out> are hard links to those,
// so the folders take no more disk space, however many departments share a video; where the disk has no hard links (a
// USB stick formatted FAT, a network share), or with --copy, they are copies. A department's folder copied elsewhere
// (a USB stick, a share) is a folder of ordinary files.
//
// <out> is made again on each run, emptied first: it must be a folder this script made (it leaves a mark in it), an
// empty one, or one that does not exist yet.

import {
  copyFileSync,
  existsSync,
  linkSync,
  mkdirSync,
  readdirSync,
  readFileSync,
  realpathSync,
  rmSync,
  writeFileSync,
} from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { videosForRoles } from '../lib/accounts.mjs';

const HERE = dirname(fileURLToPath(import.meta.url));
const CONTENT = resolve(HERE, '../content');
export const MARK = '.made-by-department-folders';
export const PORTAL = 'https://hc360.hyfib.com/training';

/**
 * A title or a department as a Windows file name: "Topic: details" as "Topic - details", none of \ / * ? " < > |, no
 * dot, space or dash at the end, and at most `max` characters, cut between words (the longest title is 88, and the
 * deepest path, under C:\hc360-training, stays far from Windows' 260).
 */
export function fileName(text, max = 100) {
  let name = Array.from(String(text), (c) => (c.charCodeAt(0) < 32 ? ' ' : c))
    .join('')
    .replace(/\s*:\s*/g, ' - ')
    .replace(/[\\/*?"<>|]/g, ' ')
    .replace(/\s+/g, ' ')
    .trim();
  if (name.length > max) {
    const space = name.lastIndexOf(' ', max);
    name = name.slice(0, space > max / 2 ? space : max);
  }
  return name.replace(/[ .-]+$/, '') || 'video';
}

/**
 * The .mp4 and .srt files in `root` and up to two folders down, by name: the first of each name, looking in a folder
 * before the folders in it, and those in name order, as the portal looks for a video (node/bindings.mjs, FolderR2).
 */
export function findFiles(root) {
  const found = new Map();
  const walk = (dir, depth) => {
    let entries;
    try {
      entries = readdirSync(dir, { withFileTypes: true });
    } catch {
      return;
    }
    for (const e of entries) {
      if ((e.isFile() || e.isSymbolicLink()) && /\.(mp4|srt)$/.test(e.name) && !found.has(e.name)) {
        found.set(e.name, join(dir, e.name));
      }
    }
    if (depth === 0) return;
    const folders = entries.filter((e) => e.isDirectory() && !e.name.startsWith('.'));
    for (const e of folders.sort((a, b) => (a.name < b.name ? -1 : 1))) walk(join(dir, e.name), depth - 1);
  };
  walk(root, 2);
  return found;
}

const minutes = (seconds) => `${Math.max(1, Math.round((seconds ?? 0) / 60))} min`;

/** A file as a hard link to `source` (a copy where the disk has none, or with `copy`). Says which it made. */
function place(source, target, copy) {
  const real = realpathSync(source);
  if (!copy) {
    try {
      linkSync(real, target);
      return 'linked';
    } catch (error) {
      if (!['EXDEV', 'EPERM', 'ENOTSUP', 'EOPNOTSUPP', 'EACCES', 'EMLINK'].includes(error.code)) throw error;
    }
  }
  copyFileSync(real, target);
  return 'copied';
}

/**
 * Makes `out` again: a folder per department with its videos. Returns what it did: { departments, linked, copied,
 * missing } (missing: the ids of videos not in `videos`, left out of the folders and named in their README.txt).
 */
export function makeDepartmentFolders({ videos, out, departments, roleModules, modules, copy = false }) {
  if (existsSync(out)) {
    const there = readdirSync(out);
    if (there.length && !there.includes(MARK)) {
      throw new Error(`${out} holds files this script did not make. Choose a new or empty folder.`);
    }
    rmSync(out, { recursive: true, force: true });
  }
  mkdirSync(out, { recursive: true });
  writeFileSync(
    join(out, MARK),
    'Made by src/web/training/scripts/department-folders.mjs, which empties this folder and makes it again.\n',
  );

  const files = findFiles(videos);
  const done = { departments: 0, linked: 0, copied: 0, missing: [] };
  for (const [department, roles] of Object.entries(departments)) {
    const folder = join(out, fileName(department));
    const { required, optional } = videosForRoles(roles, roleModules, modules);
    const lines = [
      `HC360 training videos for ${department} (HC360 roles: ${roles.join(', ')})`,
      '',
      'Watch them in this order. Each has its captions beside it (.srt), which most video players show.',
      `Watching them here does not count: the quizzes, and each person's progress, are in the portal,`,
      `${PORTAL} (sign in with your own user name).`,
    ];
    const put = (ids, into, heading) => {
      if (!ids.length) return;
      mkdirSync(into, { recursive: true });
      lines.push('', heading);
      ids.forEach((id, i) => {
        const module = modules.get(id);
        const name = `${String(i + 1).padStart(2, '0')} ${fileName(module.title)}`;
        const video = files.get(`${id}.mp4`);
        if (!video) {
          if (!done.missing.includes(id)) done.missing.push(id);
          lines.push(`  ${name} (${minutes(module.seconds)}): not in the video package yet`);
          return;
        }
        done[place(video, join(into, `${name}.mp4`), copy)]++;
        const captions = files.get(`${id}.srt`);
        if (captions) place(captions, join(into, `${name}.srt`), copy);
        lines.push(`  ${name} (${minutes(module.seconds)})`);
      });
    };
    mkdirSync(folder, { recursive: true });
    put(required, folder, 'Required, in this folder:');
    put(optional, join(folder, 'Optional'), 'Optional, in the folder Optional:');
    writeFileSync(join(folder, 'README.txt'), `${lines.join('\r\n')}\r\n`);
    done.departments++;
  }
  return done;
}

function content(name) {
  return JSON.parse(readFileSync(join(CONTENT, name), 'utf8'));
}

function main(argv) {
  const args = argv.filter((a) => !a.startsWith('--'));
  if (args.length !== 2) {
    console.error('Usage: node src/web/training/scripts/department-folders.mjs <videos> <out> [--copy]');
    return 2;
  }
  const [videos, out] = args.map((a) => resolve(a));
  const done = makeDepartmentFolders({
    videos,
    out,
    departments: content('departments.json'),
    roleModules: content('roles.json'),
    modules: new Map(content('modules.json').map((m) => [m.id, m])),
    copy: argv.includes('--copy'),
  });
  const how =
    done.copied === 0
      ? `${done.linked} videos, as links to those in ${videos} (no more disk space)`
      : `${done.linked} videos as links, ${done.copied} as copies`;
  console.log(`${done.departments} department folders in ${out}: ${how}.`);
  if (done.missing.length) {
    console.warn(`Not in ${videos}, so not in the folders yet: ${done.missing.join(', ')}`);
  }
  return 0;
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  process.exitCode = main(process.argv.slice(2));
}
