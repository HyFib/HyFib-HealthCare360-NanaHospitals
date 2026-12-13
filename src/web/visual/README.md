# Visual regression

Compares how two builds of the staff app and the patient portal look, screen by screen, and says what changed. Both
builds replay the same recorded morning as the public demo (`demo/README.md`). The data is the same, so a difference
in the pictures comes from the apps' code, their styles or their dependencies, and never from the data.

- **Reference:** the published demo, `demo/site`, built from `7e19d3d7`. `build.mjs` on that commit reproduces it
  byte for byte from the same recordings.
- **Candidate:** this checkout's apps, built by `build.mjs` around the same `demo/site/data`.

## Steps

From `src/web`, after `pnpm install`. Where the browser of the pinned Playwright is not installed, name a Chromium.

```bash
export FONTCONFIG_FILE=$PWD/a11y/fonts.conf          # hides the theme's named fonts, as on the CI runner (see Fonts)
export CHROMIUM_PATH=/opt/pw-browsers/chromium        # only if Playwright's own browser is missing
OUT=/tmp/visual

node visual/build.mjs demo/site $OUT/cand                           # the candidate, about 15 s
node visual/inventory.mjs demo/site $OUT/inventory.json             # each role's screens, about 20 min
for set in screens places fold; do                                  # about 12 min a set and build
  node visual/shoot.mjs demo/site $OUT/inventory.json $OUT/ref $set
  node visual/shoot.mjs $OUT/cand $OUT/inventory.json $OUT/cand-shots $set
done
for set in screens places fold; do                                  # `fold` reads the `screens` pictures too
  python3 -I visual/diff.py $OUT/ref $OUT/cand-shots $OUT/diff $set
done
```

A subset of screens can be photographed again from a smaller inventory in the same shape, for example
`{"admin": {"app": "staff", "places": [], "screens": ["/admin/system"]}}`.

`diff.py` writes `<set>-diffs.json`. For each screen it has the pixels that changed, the changed regions, and the layout
faults the candidate has that the reference did not. For each screen with a visible change it also writes a
side-by-side picture (reference left, candidate right, regions boxed) and a full-size crop of the largest change.

### What is photographed

| Set       | Screens                                                                                                                                                                                                                         | Variants                                                                                                                                             |
| --------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------- |
| `screens` | Every screen the walk reaches for each of the 12 roles (1,711 with the 9 December recording)                                                                                                                                    | 1366×768, the SRS's minimum workstation                                                                                                              |
| `places`  | The 30 guided places of `demo/app/personas.ts`                                                                                                                                                                                  | 1366×768, 1920×1080 (recommended), dark, Windows high contrast (forced colours), a 768 px tablet; the portal on a 390 px phone instead of the tablet |
| `fold`    | The same screens' further pages: the screen's own scroll region (`#main` in the staff app) moved down 90% of its height at a time, up to 3 times (1,052 pages with the 9 November recording). Recorded as `<path>#page2` and on | 1366×768                                                                                                                                             |

### Holding the picture still

Each picture is taken the same way in every build:

- The recorded moment is held on a clock that does not move (`page.clock.setFixedTime`).
- Motion is reduced and CSS animation is off.
- The demo's badge is hidden.
- Overlays are closed, the page is scrolled to the top and focus is cleared.
- A picture is kept once two taken in a row are the same.

Both builds are served on the same port, 4790 unless `VISUAL_PORT` names another, one after the other. Some screens show
the page's own address: the HR devices' push URL, and the verification QR codes of prescriptions and reports (below the
fold). Builds photographed on two ports differ on those screens for that reason alone; a second run at the same time
fails until it is given its own port.

The layout checks (`lib.mjs` `probe`) are taken once per screen, in `screens` and `places`. They cover the whole screen,
below the fold too, and do not depend on where it is scrolled; `fold` does not repeat them.

### Fonts

`a11y/fonts.conf` hides the theme's named fonts (Segoe UI and the rest), so the pictures are painted in the machine's
`system-ui` font. That is DejaVu Sans on the CI runner, but a machine whose fontconfig prefers another font paints in that
one. The cloud container of 4 December prefers Inter (`/etc/fonts/conf.d/56-prefer-inter.conf`), and the file does not
remap `system-ui`, which comes before `sans-serif` in the theme's stack. Both builds are painted in the same font, so
the comparison holds. Whether a line wraps, though, depends on the font's widths.

The staff app's users have Segoe UI (WebView2 on Windows). To check a wrap in its metrics, photograph the screens in
question again with Selawik, Microsoft's open font (SIL OFL) made to Segoe UI's widths, under the name "Segoe UI". Its
regular, semibold and bold faces are in the npm package `winstrap`:

```bash
(cd $OUT && npm pack winstrap@0.5.12 && tar xzf winstrap-0.5.12.tgz)
font() { printf '@font-face{font-family:"Segoe UI";font-weight:%s;src:url(data:font/ttf;base64,%s)}\n' "$1" "$(base64 -w0 "$OUT/package/dist/fonts/$2")"; }
{ font '100 500' selawk.ttf; font '501 650' selawksb.ttf; font '651 900' selawkb.ttf; } > $OUT/segoe.css
VISUAL_CSS=$OUT/segoe.css node visual/shoot.mjs demo/site $OUT/some-screens.json $OUT/ref-segoe screens
```

Selawik has Segoe UI's widths, not its exact shapes: confirm a wrap it shows on Windows before calling it a defect there.

### Proving the comparison

Run both checks whenever the harness changes:

- **Null test.** Photograph the same build twice and compare. On 4 December, all 1,440 screens were the same at the
  visible threshold (no pixel changed by more than 24 of 255). At the exact-pixel level, 518 screens differed only in
  the menu's chevron icon, by at most 3 of 255. That is the noise floor. Below the fold, 183 of 187 further pages
  (doctor, pharmacist and patient) were the same. The other 4 held a verification QR code, and the two runs had been on
  different ports. On one port, the portal's QR pages were the same even between the two builds, to the pixel.
- **Planted change.** `VISUAL_CSS=<file>` adds a stylesheet to every page, and `VISUAL_COUNT=<selector>` counts that
  selector's elements in the window. Moving every `.fui-Badge` by 3 px flagged all 136 screens where a badge could
  move, and none of the 81 screens without one. On 27 screens the only badge was the bell's count, which is placed
  absolutely by both edges, so the margin cannot move it.

### Reading a difference

A change in the same place on most of one role's kinds of screen (its menu, its header) is that role's _shell_ change,
reported once in `shells`. A kind of screen counts once however many records of it the walk opened, so forty patient
records cannot pass their own change off as the menu's. A role needs 10 kinds of screen compared before it has a shell,
so `places` and a small subset have none. What remains is each screen's own _content_ change.

On a scrolled page (`fold`), content can differ only because something higher up the screen changed height. For each
changed page, `rows` counts the pixel rows, in the columns that scroll, that the other build has nowhere in its pictures
of the same screen (exactly or within the visible threshold): `new` in the candidate, `gone` from the reference. When both
are 0 the page is `moved`, and `cause` names the screen's first earlier page with such rows. A run of plain rows counts
as one row of its colour and height, so a gap that grew is a change. A change that only reorders rows the screen already
had would read as moved.

A difference is one of three things:

- An intended change: a commit meant it, and it renders well.
- A regression: unintended, or intended but rendering badly.
- A data artifact. The candidate asked for an answer the recording does not have (`missedRequests` in the
  `screens.json`). The screen then shows "Not part of the demo recording". A new endpoint needs a new recording
  (`demo/README.md`) before that screen can be compared. The replay refuses a write it has no recording for (403,
  read-only) and does not list it, so a screen that checks something with a POST shows its own "could not be run now"
  message instead.

A page only one build has (`only-candidate`, `only-reference`) is the end of a screen that grew or shrank.

### What it does not catch

- **Wraps inside a box.** The layout checks find overlaps, clipped text, sideways scrolling and could-not-load messages.
  A label that wraps inside its own badge or card breaks none of those rules. It shows only as a picture difference, so
  read every changed screen's pictures.
- **Other sizes for most screens.** Only the guided places are photographed wide, dark, in high contrast and on a tablet
  or phone. Every other screen is photographed at 1366×768 only.
- **The end of a long screen.** `fold` photographs up to 3 further pages.
- **Reordered rows.** The moved test reads rows the screen already had, in another order, as moved. Columns that stay
  still within the scrolling range make it cautious: such a page reads as changed rather than moved.
- **Other browsers and Windows text.** Only Chromium is used, and text is drawn with Linux's rasterizer, not
  DirectWrite. See Fonts for Segoe UI's widths.
- **What the recording hides.** A screen that shows "Not part of the demo recording" in the candidate hides what it
  would show there. Re-record the demo before comparing it.
