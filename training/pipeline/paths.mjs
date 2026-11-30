// The one place that says who gets which video. A role is given (required) the shared videos, the videos recorded as
// its own role, and the videos that name it in `alsoFor`; it is offered any other video that teaches a screen of its
// menu. coverage.mjs, curriculum.mjs and package.mjs use these functions, so that the rule is written once. The
// functions are pure; only loadCurriculum reads files.

import { readFileSync, readdirSync } from 'node:fs';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';

// Whether a storyboard's `covers` entry teaches the link `to`; an entry ending in /* covers what is under it.
export const matches = (cover, to) => cover === to || (cover.endsWith('/*') && to.startsWith(cover.slice(0, -1)));

// The role-menus file, the plan and every storyboard, read from the checkout at `root`.
export async function loadCurriculum(root) {
  const curriculum = join(root, 'training/curriculum');
  const { modules, roles } = JSON.parse(readFileSync(join(curriculum, 'role-menus.json'), 'utf8'));
  const plan = JSON.parse(readFileSync(join(curriculum, 'plan.json'), 'utf8'));
  const dir = join(root, 'training/storyboards');
  const boards = [];
  for (const file of readdirSync(dir)
    .filter((f) => f.endsWith('.mjs'))
    .sort()) {
    boards.push((await import(pathToFileURL(join(dir, file)).href)).default);
  }
  return { modules, roles, boards, plan };
}

// Every video, made or planned, in one shape. A made video that the plan will record again gets the extra links in
// `covers`, and lists them in `extended` so that a caller can tell what is promised from what is recorded.
export function allVideos(boards, plan) {
  const made = boards.map((b) => {
    const extended = (plan.extend ?? []).filter((e) => e.id === b.id).flatMap((e) => e.add);
    return {
      id: b.id,
      role: b.role,
      wave: b.wave ?? 0,
      alsoFor: b.alsoFor ?? [],
      covers: [...(b.covers ?? []), ...extended],
      extended,
      made: true,
      title: b.title,
    };
  });
  const planned = (plan.planned ?? []).map((p) => ({
    id: p.id,
    role: p.role,
    wave: p.wave ?? 0,
    alsoFor: p.alsoFor ?? [],
    covers: p.covers ?? [],
    extended: [],
    made: false,
    title: p.title,
  }));
  return [...made, ...planned];
}

const linksOf = (role) => role.menu.flatMap((m) => m.links);
const teaches = (video, to) => video.covers.some((c) => matches(c, to));
// Whether the video teaches the link as it is recorded today: it is made, and the link is not one the plan adds to it.
const teachesToday = (video, to) =>
  video.made && video.covers.some((c) => matches(c, to) && !video.extended.includes(c));
const byWaveThenId = (a, b) => a.wave - b.wave || a.id.localeCompare(b.id);

// The videos a role is given (required) and the others it is offered, as two lists.
export function pathFor(role, videos) {
  if (role.role === 'Patient')
    return {
      required: videos.filter((v) => v.role === 'Patient').sort(byWaveThenId),
      offered: [],
    };
  // 02 shows how to find a patient, which only the roles that have a patient list can do.
  const patientLists = linksOf(role).some((l) => l.to === '/patients' || l.to === '/front-office/visits');
  const shared = videos.filter((v) => v.role === '*' && (v.id !== '02-find-patient' || patientLists));
  const own = videos.filter((v) => v.role !== '*' && (v.role === role.role || v.alsoFor.includes(role.role)));
  const required = [...shared.sort((a, b) => a.id.localeCompare(b.id)), ...own.sort(byWaveThenId)];
  const links = linksOf(role);
  const offered = videos
    .filter((v) => v.role !== '*' && v.role !== 'Patient' && !required.includes(v))
    .filter((v) => links.some((l) => teaches(v, l.to)))
    .sort(byWaveThenId);
  return { required, offered };
}

// For each link of the role's menu, in menu order: how the role gets to it. `by` is 'required' when a required video
// teaches it, else 'offered', else 'waived' when the plan waives it, else 'none'. `video` is the first video that
// teaches it (one that does so today when there is one, as the learner can watch that) and `made` says whether it
// does so today: a planned video does not, nor does a made one for a link the plan adds to it.
export function roleCoverage(role, videos, waivedSet = new Set()) {
  const { required, offered } = pathFor(role, videos);
  const links = [];
  const n = { required: 0, offered: 0, waived: 0, none: 0 };
  for (const m of role.menu) {
    for (const l of m.links) {
      let by = 'none';
      let list = [];
      for (const [name, group] of [
        ['required', required],
        ['offered', offered],
      ]) {
        list = group.filter((v) => teaches(v, l.to));
        if (list.length) {
          by = name;
          break;
        }
      }
      if (by === 'none' && waivedSet.has(l.to)) by = 'waived';
      const video = list.find((v) => teachesToday(v, l.to)) ?? list[0];
      n[by]++;
      links.push({
        module: m.module,
        moduleTitle: m.title,
        label: l.label,
        to: l.to,
        by,
        video: video?.id ?? null,
        made: video ? teachesToday(video, l.to) : false,
      });
    }
  }
  return { links, ...n };
}
