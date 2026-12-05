#!/usr/bin/env python3
"""Compares two builds' pictures of the same screens (shoot.mjs) and says where they differ.

    python3 -I visual/diff.py <reference-dir> <candidate-dir> <out-dir> <set>

<set> is `screens`, `places` or `fold` (the JSON shoot.mjs wrote in each folder). For each screen in both builds it
counts the pixels that changed at all and those that changed visibly (more than 24 of 255 in a channel), and finds the
changed regions on a grid of 8-pixel blocks. A change that shows in the same place on most of one role's kinds of screen
(its menu, its header) is that role's *shell* change and is reported once; what remains is the screen's own *content*
change. A kind of screen counts once however many of its records the walk opened. For each screen that changed it writes
a side-by-side picture (reference left, candidate right, changed regions boxed) and a full-size crop of the largest
content change, and it compares the two builds' layout checks (lib.mjs probe).

For `fold`, the scrolled pages, it also says whether a changed page only shows content that moved up or down: every
pixel row of it, in the columns that scroll, is found among the other build's pictures of the same screen (its top,
from `screens`, and its other pages). Such a page is `moved`, and `cause` names the screen's first earlier page with
rows the other build does not have. A run of plain rows counts as one row of its colour and height, so a gap that grew
is a change; a change that only reorders rows the screen already had would read as moved.

Writes <out-dir>/<set>-diffs.json. Needs Pillow and NumPy.
"""

import hashlib
import json
import re
import sys
from collections import Counter, defaultdict
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw

BLOCK = 8
VISIBLE = 24
SHELL_SHARE = 0.6
# Below this many kinds of screen a role has no shell: with a few, two unrelated changes that fall in one place pass for
# its menu. The fewest a role had in the full walk of 9 November was 15 (radiographer); a subset or `places` has fewer.
SHELL_KINDS = 10


def kind(path):
    """The kind of screen a path shows, its record ids and numbers taken out: /patients/:id, /rpm/enrollments/:id?alert=:id."""
    p = (path or '').split('#')[0]
    p = re.sub(r'[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}', ':id', p)
    return re.sub(r'(?<=[/=])\d+(?=[/&?]|$)', ':n', p)


def load(path):
    return np.asarray(Image.open(path).convert('RGB'), dtype=np.int16)


def regions(blocks):
    """Connected changed blocks (4-neighbours) as boxes in pixels, largest first."""
    seen = np.zeros_like(blocks, dtype=bool)
    found = []
    h, w = blocks.shape
    for y, x in zip(*np.nonzero(blocks)):
        if seen[y, x]:
            continue
        stack = [(y, x)]
        seen[y, x] = True
        ys, xs, n = [], [], 0
        while stack:
            cy, cx = stack.pop()
            ys.append(cy)
            xs.append(cx)
            n += 1
            for ny, nx in ((cy + 1, cx), (cy - 1, cx), (cy, cx + 1), (cy, cx - 1)):
                if 0 <= ny < h and 0 <= nx < w and blocks[ny, nx] and not seen[ny, nx]:
                    seen[ny, nx] = True
                    stack.append((ny, nx))
        found.append({
            'x': int(min(xs) * BLOCK), 'y': int(min(ys) * BLOCK),
            'w': int((max(xs) - min(xs) + 1) * BLOCK), 'h': int((max(ys) - min(ys) + 1) * BLOCK),
            'blocks': n,
        })
    return sorted(found, key=lambda r: -r['blocks'])


def block_grid(mask):
    h, w = mask.shape
    gh, gw = (h + BLOCK - 1) // BLOCK, (w + BLOCK - 1) // BLOCK
    padded = np.zeros((gh * BLOCK, gw * BLOCK), dtype=bool)
    padded[:h, :w] = mask
    return padded.reshape(gh, BLOCK, gw, BLOCK).any(axis=(1, 3))


def side_by_side(ref_path, cand_path, boxes, out_path, scale=0.6):
    a = Image.open(ref_path).convert('RGB')
    b = Image.open(cand_path).convert('RGB')
    for im in (a, b):
        d = ImageDraw.Draw(im)
        for r in boxes[:12]:
            d.rectangle([r['x'] - 2, r['y'] - 2, r['x'] + r['w'] + 2, r['y'] + r['h'] + 2], outline=(230, 0, 60), width=3)
    w = max(a.width, b.width)
    h = max(a.height, b.height)
    canvas = Image.new('RGB', (w * 2 + 24, h + 28), (255, 255, 255))
    canvas.paste(a, (0, 28))
    canvas.paste(b, (w + 24, 28))
    d = ImageDraw.Draw(canvas)
    d.text((8, 6), 'REFERENCE (published demo, b8425c91)', fill=(0, 0, 0))
    d.text((w + 32, 6), 'CANDIDATE (HEAD)', fill=(0, 0, 0))
    canvas = canvas.resize((int(canvas.width * scale), int(canvas.height * scale)), Image.LANCZOS)
    canvas.save(out_path, optimize=True)


def zoom(ref_path, cand_path, box, out_path, margin=40, max_w=900, max_h=700):
    a = Image.open(ref_path).convert('RGB')
    b = Image.open(cand_path).convert('RGB')
    x0 = max(0, box['x'] - margin)
    y0 = max(0, box['y'] - margin)
    x1 = min(max(a.width, b.width), box['x'] + box['w'] + margin, x0 + max_w)
    y1 = min(max(a.height, b.height), box['y'] + box['h'] + margin, y0 + max_h)
    ca, cb = a.crop((x0, y0, x1, y1)), b.crop((x0, y0, x1, y1))
    canvas = Image.new('RGB', (ca.width * 2 + 16, ca.height + 22), (255, 255, 255))
    canvas.paste(ca, (0, 22))
    canvas.paste(cb, (ca.width + 16, 22))
    d = ImageDraw.Draw(canvas)
    d.text((4, 4), f'reference  x={x0} y={y0}', fill=(0, 0, 0))
    d.text((ca.width + 20, 4), 'candidate', fill=(0, 0, 0))
    canvas.save(out_path, optimize=True)


def probe_summary(p):
    if not p:
        return None
    return {
        'title': p.get('title'),
        'broken': p.get('broken'),
        'sideways': p.get('sideways'),
        'clipped': p.get('clippedCount'),
        'ellipsized': p.get('ellipsizedCount'),
        'overlaps': len(p.get('overlaps') or []),
    }


def new_faults(ref_probe, cand_probe):
    """Layout faults the candidate has that the reference did not, matched by where they are and what they say."""
    if not cand_probe:
        return []
    ref_probe = ref_probe or {}
    faults = []
    rs, cs = ref_probe.get('sideways') or {}, cand_probe.get('sideways') or {}
    for k in ('page', 'main'):
        if (cs.get(k) or 0) > 2 and (cs.get(k) or 0) > (rs.get(k) or 0) + 2:
            faults.append({'kind': f'sideways-{k}', 'detail': f'{rs.get(k, 0)} px -> {cs.get(k)} px wider than the window'})
    before = {(c['where'], c['text']) for c in ref_probe.get('clipped') or []}
    for c in cand_probe.get('clipped') or []:
        if (c['where'], c['text']) not in before:
            faults.append({'kind': 'clipped', 'detail': f"{c['text']!r} cut by {c['over']} px at {c['where']}"})
    before = {(o['a'], o['b']) for o in ref_probe.get('overlaps') or []}
    for o in cand_probe.get('overlaps') or []:
        if (o['a'], o['b']) not in before:
            faults.append({'kind': 'overlap', 'detail': f"{o['a']} over {o['b']} ({o['w']}x{o['h']} px)"})
    if cand_probe.get('broken') and not ref_probe.get('broken'):
        faults.append({'kind': 'broken', 'detail': 'the screen shows a could-not-load message'})
    return faults


def main():
    ref_dir, cand_dir, out_dir, which = Path(sys.argv[1]), Path(sys.argv[2]), Path(sys.argv[3]), sys.argv[4]
    out_dir.mkdir(parents=True, exist_ok=True)
    (out_dir / 'pictures').mkdir(exist_ok=True)
    ref = {(r['role'], r['variant'], r.get('path')): r for r in json.loads((ref_dir / f'{which}.json').read_text())}
    cand = {(r['role'], r['variant'], r.get('path')): r for r in json.loads((cand_dir / f'{which}.json').read_text())}

    results = []
    masks = {}
    for key in sorted(set(ref) | set(cand), key=lambda k: (k[0], k[1], k[2] or '')):
        r, c = ref.get(key), cand.get(key)
        item = {'role': key[0], 'variant': key[1], 'path': key[2]}
        if not r or r.get('failed') or not c or c.get('failed'):
            item['status'] = 'only-candidate' if not r else 'only-reference' if not c else 'failed'
            failures = {'reference': (r or {}).get('failed'), 'candidate': (c or {}).get('failed')}
            if any(failures.values()):
                item['failed'] = failures
            for side, rec, d in (('reference', r, ref_dir), ('candidate', c, cand_dir)):
                if rec and not rec.get('failed'):
                    item[side] = str(d / rec['file'])
            results.append(item)
            continue
        item.update({
            'file': r['file'],
            'reference': str(ref_dir / r['file']),
            'candidate': str(cand_dir / c['file']),
            'landed': {'reference': r.get('landed'), 'candidate': c.get('landed')},
            'missed': {'reference': r.get('missed'), 'candidate': c.get('missed')},
            'errors': {'reference': r.get('errors'), 'candidate': c.get('errors')},
            'stable': {'reference': r.get('stable'), 'candidate': c.get('stable')},
            'probe': {'reference': probe_summary(r.get('probe')), 'candidate': probe_summary(c.get('probe'))},
            'newFaults': new_faults(r.get('probe'), c.get('probe')),
        })
        a, b = load(item['reference']), load(item['candidate'])
        if a.shape != b.shape:
            item['status'] = 'size'
            results.append(item)
            continue
        delta = np.abs(a - b).max(axis=2)
        item['changedPixels'] = int((delta > 0).sum())
        visible = delta > VISIBLE
        item['visiblePixels'] = int(visible.sum())
        item['status'] = 'same' if item['changedPixels'] == 0 else 'changed'
        if item['visiblePixels']:
            masks[key] = block_grid(visible)
        results.append(item)

    # Each role's shell change, per variant: blocks that changed on most of the kinds of screen photographed for the
    # role, changed or not (the menu is on all of them). Each kind brings the blocks that changed on most of its own
    # screens, so forty records of one kind (a patient's record) cannot pass their own change off as the menu's. Not
    # for `fold`: the menu and header do not scroll, and a change to them shows on the screens' tops.
    shells = {}
    compared = defaultdict(set)
    for item in results:
        if item['status'] in ('same', 'changed'):
            compared[(item['role'], item['variant'])].add(kind(item['path']))
    by_role = defaultdict(lambda: defaultdict(list))
    for key, m in masks.items():
        by_role[(key[0], key[1])][kind(key[2])].append(m)
    for rv, kinds in by_role.items() if which != 'fold' else ():
        if len(compared[rv]) < SHELL_KINDS:
            continue
        shape = Counter(m.shape for ms in kinds.values() for m in ms).most_common(1)[0][0]
        typical = [np.stack(same).mean(axis=0) >= 0.5
                   for same in ([m for m in ms if m.shape == shape] for ms in kinds.values()) if same]
        shells[rv] = np.stack(typical).sum(axis=0) / len(compared[rv]) >= SHELL_SHARE

    for item in results:
        key = (item['role'], item['variant'], item['path'])
        if key not in masks:
            continue
        m = masks[key]
        shell = shells.get((item['role'], item['variant']))
        content = m & ~shell if shell is not None and shell.shape == m.shape else m
        item['shellBlocks'] = int((m & shell).sum()) if shell is not None and shell.shape == m.shape else 0
        item['contentBlocks'] = int(content.sum())
        boxes = regions(content)
        item['regions'] = boxes[:8]
        if item['contentBlocks'] or item['newFaults']:
            stem = item['file'].replace('/', '__').removesuffix('.png')
            pair = out_dir / 'pictures' / f'{stem}.pair.png'
            side_by_side(item['reference'], item['candidate'], boxes, pair)
            item['pair'] = str(pair)
            if boxes:
                z = out_dir / 'pictures' / f'{stem}.zoom.png'
                zoom(item['reference'], item['candidate'], boxes[0], z)
                item['zoom'] = str(z)

    shell_out = {}
    for (role, variant), s in shells.items():
        boxes = regions(s)
        if boxes:
            shell_out[f'{role}/{variant}'] = boxes[:6]
            sample = next((i for i in results if i['role'] == role and i['variant'] == variant and i.get('shellBlocks')), None)
            if sample:
                stem = f'SHELL__{role}__{variant}'
                side_by_side(sample['reference'], sample['candidate'], boxes, out_dir / 'pictures' / f'{stem}.pair.png')
                zoom(sample['reference'], sample['candidate'], boxes[0], out_dir / 'pictures' / f'{stem}.zoom.png')
                shell_out[f'{role}/{variant}'] = {'regions': boxes[:6], 'example': sample['path'],
                                                  'pair': str(out_dir / 'pictures' / f'{stem}.pair.png'),
                                                  'zoom': str(out_dir / 'pictures' / f'{stem}.zoom.png')}

    moved = moved_pages(results, ref_dir, cand_dir) if which == 'fold' else None

    counts = Counter(i['status'] for i in results)
    content = sum(1 for i in results if i.get('contentBlocks'))
    faults = sum(1 for i in results if i.get('newFaults'))
    summary = {'counts': counts, 'withContentChange': content, 'withNewFaults': faults, 'shells': shell_out}
    if moved is not None:
        summary['moved'] = moved
    (out_dir / f'{which}-diffs.json').write_text(json.dumps({**summary, 'screens': results}, indent=1))
    print(f'{which}: {dict(counts)}; content changes on {content}; new layout faults on {faults}; '
          f'shell changes for {len(shell_out)} role/variant pairs' + (f'; {moved}' if moved is not None else ''))


def scrolling_columns(pictures):
    """The columns in which one build's pictures of a screen differ visibly from one another: what scrolls, without
    the menu beside it (whose faint capture noise must not count)."""
    varying = None
    for a, b in zip(pictures, pictures[1:]):
        if a.shape == b.shape:
            v = (np.abs(a - b).max(axis=2) > VISIBLE).any(axis=0)
            varying = v if varying is None else varying | v
    return np.nonzero(varying)[0] if varying is not None else np.array([], dtype=int)


def row_tokens(picture):
    """Each pixel row as a token (kind, value, rows, y): a row's hash, or a run of plain rows as its colour and height."""
    plain = (picture == picture[:, :1]).all(axis=(1, 2))
    tokens = []
    for y in range(picture.shape[0]):
        if plain[y]:
            colour = tuple(int(v) for v in picture[y, 0])
            if tokens and tokens[-1][0] == 'plain' and tokens[-1][1] == colour:
                tokens[-1] = ('plain', colour, tokens[-1][2] + 1, tokens[-1][3])
            else:
                tokens.append(('plain', colour, 1, y))
        else:
            tokens.append(('row', hashlib.blake2b(picture[y].tobytes(), digest_size=8).digest(), 1, y))
    return tokens


class Rows:
    """Every row of one build's pictures of a screen. A row is found if that build has it exactly or within the
    visible threshold; a plain run, if that build has a run of a colour within the threshold at least as tall (the
    window can cut a run short, but cannot make it taller)."""

    def __init__(self, pictures_and_tokens):
        self.rows, self.runs, kept = set(), {}, []
        for picture, tokens in pictures_and_tokens:
            for k, v, n, y in tokens:
                if k == 'row':
                    if v not in self.rows:
                        kept.append(picture[y])
                    self.rows.add(v)
                else:
                    self.runs[v] = max(self.runs.get(v, 0), n)
        self.matrix = np.stack(kept) if kept else None
        self.means = self.matrix.mean(axis=(1, 2)) if kept else None
        self.colours = np.array(list(self.runs), dtype=np.int16).reshape(-1, 3)
        self.heights = np.array(list(self.runs.values()))

    def _near_row(self, pixels):
        if self.matrix is None:
            return False
        near = np.nonzero(np.abs(self.means - pixels.mean()) <= VISIBLE)[0]
        for i in range(0, len(near), 512):
            if (np.abs(self.matrix[near[i:i + 512]] - pixels).max(axis=(1, 2)) <= VISIBLE).any():
                return True
        return False

    def missing(self, picture, tokens):
        """How many of the tokens' rows this build has nowhere."""
        count = 0
        for k, v, n, y in tokens:
            if k == 'row':
                ok = v in self.rows or self._near_row(picture[y])
            else:
                ok = self.runs.get(v, 0) >= n or bool(len(self.colours) and (
                    (np.abs(self.colours - np.array(v)).max(axis=1) <= VISIBLE) & (self.heights >= n)).any())
            count += 0 if ok else n
        return count


def moved_pages(results, ref_dir, cand_dir):
    """Marks each changed scrolled page `moved` or not (see the module's notes) and returns how many were which."""
    tops = {}
    for d, side in ((ref_dir, 'reference'), (cand_dir, 'candidate')):
        f = d / 'screens.json'
        for r in json.loads(f.read_text()) if f.exists() else []:
            if not r.get('failed'):
                tops[(side, r['role'], r['path'])] = str(d / r['file'])
    screens = defaultdict(dict)
    for item in results:
        base, _, n = item['path'].partition('#page')
        screens[(item['role'], base)][int(n)] = item

    tally = Counter()
    for (role, base), pages in screens.items():
        files = {side: {1: tops.get((side, role, base))} for side in ('reference', 'candidate')}
        for n, item in pages.items():
            for side in files:
                files[side][n] = item.get(side)
        pictures = {side: {n: load(f) for n, f in sorted(fs.items()) if f} for side, fs in files.items()}
        xs = np.union1d(*(scrolling_columns(list(p.values())) for p in pictures.values()))
        x0, x1 = (int(xs[0]), int(xs[-1]) + 1) if len(xs) else (0, None)
        cut = {side: {n: p[:, x0:x1] for n, p in ps.items()} for side, ps in pictures.items()}
        tokens = {side: {n: row_tokens(p) for n, p in ps.items()} for side, ps in cut.items()}
        found = {side: Rows((cut[side][n], t) for n, t in ts.items()) for side, ts in tokens.items()}
        own = {}
        for n in sorted(set(tokens['reference']) | set(tokens['candidate'])):
            own[n] = tuple(found[other].missing(cut[side][n], tokens[side][n]) if n in tokens[side] else 0
                           for side, other in (('candidate', 'reference'), ('reference', 'candidate')))
        for n, item in pages.items():
            if not (item.get('contentBlocks') or item['status'] in ('only-candidate', 'only-reference')):
                continue
            new, gone = own[n]
            item['rows'] = {'new': new, 'gone': gone, 'columns': [x0, x1 if x1 is not None else 'end']}
            item['moved'] = new == 0 and gone == 0
            if item['moved']:
                earlier = [k for k in sorted(own) if k < n and any(own[k])]
                item['cause'] = (base if earlier[0] == 1 else f'{base}#page{earlier[0]}') if earlier else None
                tally['moved, cause found' if earlier else 'moved, no cause found'] += 1
            else:
                tally['changed'] += 1
    return dict(tally)


if __name__ == '__main__':
    main()
