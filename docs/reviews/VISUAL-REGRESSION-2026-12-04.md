# Visual regression test, 4 December 2026

This compares how the staff app and the patient portal look at HEAD (app code as at `6ecb348f`) with the published demo,
which was built from `b8425c91` on 9 November. 1,400 commits, merges not counted, lie between the two. Both builds replay
the same recorded morning on a held clock, so every difference comes from code, styles or dependencies, never from data.

Claude only: 14 agents in two rounds sorted the differences against the git log. Independent agents then tried to refute
every regression claimed. The session checked the confirmed ones by hand, in Segoe UI's widths too. The harness is in
`src/web/visual/` (see its README) and can compare any two builds.

## Summary

- **4 regressions, 3 of them medium.** In each, text no longer fits after a change and now wraps. They wrap in Segoe UI's
  widths too, the font the users' Windows workstations have. Each fix is one line or a few.
- **19 changes traced to the commits that made them.** 16 render as their commits meant. The other 3 cause the 4
  regressions.
- **4 screens cannot be compared yet.** On each, HEAD asks the demo for something the 9 November recording does not hold.
  The demo needs re-recording.
- **The rest held steady.** No role's menu or header changed, and nothing changed only in dark, high contrast, tablet or
  phone. Every picture held still in both builds.

## How it was done

1. **Same data, same moment.**
   - The reference is `demo/site`. Rebuilding it from `b8425c91` reproduced it byte for byte.
   - The candidate is HEAD's apps, built around the same recorded data (`visual/build.mjs`).
   - Both builds run on a clock held at 11:10 IST on 9 November 2026, with motion off.
   - Screens that show their own address (the HR devices' push URL, and the QR codes of prescriptions and reports) were
     photographed on one port for both builds.
2. **Coverage.**
   - The demo's walk opened every screen each of the 12 roles can reach: 1,440 screens (456 addresses, 405 kinds of
     screen) at 1366×768, the SRS minimum. Per role: admin 425, hospital admin 350, nurse 157, doctor 123, front office
     73, pharmacist 64, billing 62, pathologist 47, lab 45, radiologist 34, radiographer 30 and patient 30.
   - The pages below each screen's first window: scrolled down 90% of the window at a time, up to three more times.
     That gave 1,052 pages in the reference and 1,060 at HEAD.
   - The demo's 30 guided places were also photographed at 1920×1080, dark, in Windows high contrast and on a 768 px
     tablet. The portal's places were taken on a 390 px phone instead of the tablet. That gave 146 pictures.
3. **Proof that the comparison sees changes, and only real ones.**
   - **Null test:** the same build, photographed twice, gave the same 1,440 screens at the visible threshold (24 of
     255). 518 screens differed by at most 3 of 255, in the menu's chevron icon.
   - **Null test below the fold:** 183 of 187 pages were the same. The other 4 held a QR code, and the two runs had
     been on different ports. On one port, the three portal pages among them were the same in both builds, to the
     pixel. The fourth, a staff report, differs only by regression 2.
   - **Planted change:** a stylesheet moved every badge by 3 px. It was flagged on all 136 screens where a badge could
     move, and on none of the 81 screens without one.
4. **Diff.**
   - A pixel counts as visibly changed above 24 of 255, and changes are boxed on an 8 px grid.
   - A change in the same place on most of a role's kinds of screen would be a change to its menu or header. There were
     none.
   - Each page below the fold is also checked for whether it only shows content that moved, and which page above caused
     the move.
   - Each screen's layout checks were compared: overlaps, clipped text, sideways scrolling and could-not-load messages.
5. **Triage, two rounds, 14 agents.**
   - **Round 1, the tops of screens and the places.** 5 agents sorted 22 groups of change by kind of screen against
     `git log b8425c91..HEAD`. 4 more agents, independent of them, tried to refute each of the 10 regressions claimed,
     measuring in the browser.
   - **Round 2, below the fold.** 4 agents sorted the changes and 1 more tried to refute the one new claim.
   - Of the 11 claims, 4 survived.
6. **Checks by the session.**
   - Viewed every confirmed regression's pictures and read the code at each cited line in HEAD.
   - Photographed the 6 screens involved again, in both builds, with Selawik's regular, semibold and bold faces. Selawik
     is an open font with Segoe UI's widths. All 4 regressions still show. On Roles, "New role" stays at the top right,
     as its verifier found.
   - Checked the 160 changed patient-record pages below the fold with a script. Every band of rows that one build lacks
     is either the new mobile badge's line or the strip under the patient banner's shadow.

## Results

| Set | Pictures | Same to the pixel | Faint only (at most 3 of 255) | Content change | Kinds of screen with a content change |
|---|---|---|---|---|---|
| Screens, 1366×768 | 1,440 | 641 | 556 | 243 | 22 |
| Below the fold | 1,052 reference, 1,060 HEAD | 684 | 163 | 205, plus 8 pages only HEAD has | 13 |
| Guided places, all variants | 146 | 137 | 3 (one at 4 of 255) | 6 | 2 |

Faint changes sit mostly on the menu's chevron, as in the null test. None is visible.

## Regressions

All four are in the staff app.

| # | Severity | What | Where | Commit | Fix |
|---|---|---|---|---|---|
| 1 | Medium | On the lab result sheet, the flag **"↑ H" wraps inside its badge** on every high or low row. The arrow sits on the badge's top border and the H spills out below. The 48 px Flag column is too narrow for the new arrow and its ordinary space. ([picture](visual-2026-12-04/flag-wrap-worklist.png)) | `modules/lab/badges.tsx:25`, `modules/lab/flags.ts:55`; the column is at `ResultSheet.tsx:1037`. Screen: `/lab/worklist?sampleId=…` | 0430387f | Add `whiteSpace: 'nowrap'` to the `flag` style. Checked in the browser: the column takes 50.7 px and the chip is one line. Do not widen the column, because the sheet's table already scrolls sideways at 1366 px. Another way is a no-break space (U+00A0) in `flagText`, which also keeps "(↑ H)" together in AmendReportDialog, but `flags.test.ts` would change. |
| 2 | Medium | In the released lab report's **Lipid profile**, "↑ H" wraps on the Total cholesterol (226) and Triglycerides (212) rows, and those rows grow. "↓ L" (HDL) fits, and so do the Glucose and HbA1c tables. ([picture](visual-2026-12-04/flag-wrap-report.png)) | `modules/lab/LabReportPreview.tsx:198-200`, the same chip. Screen: `/lab/reports/:id` | 0430387f | Same one-line fix. Checked in the browser: both chips go on one line and the table returns to its 218 px. |
| 3 | Medium | On Doctor schedules, **every session card of every doctor wraps**: "9:00 am – 1:00 / pm", "16 × 15 min · / OPD-06", and "OPD- / 03" at the hyphen. The new bookings icon takes the text's width and the right padding went from 8 to 4 px. Cards grow by 1 or 2 lines, so the grid needs a fourth page. ([picture](visual-2026-12-04/schedules-time-wrap.png)) | `routes/_app/scheduling/schedules.tsx:77-89` (`session`), `:111` (`sessionAction`). Screen: `/scheduling/schedules`, for admin, hospital admin, front office and nurse | 39236d9d | Take the button out of the text's column. Give `session` `position: 'relative'` and padding `'6px 8px'` again, and make `sessionAction` `{ position: 'absolute', insetInlineEnd: '4px', insetBlockEnd: '4px' }`. Give the badge line `paddingInlineEnd: '24px'`, so it never runs under the button. Checked in Inter and in Segoe UI's widths: each card is back to one line per row and 73 px tall, not 97 px. `nowrap` on the time alone is not enough, because the time needs 101-106 px and the text column has 99. |
| 4 | Low | On Backups, **"Recovery key" and "Back up now" drop below the subtitle**, from the top right to a row of their own. The longer subtitle no longer fits beside them, and everything below moves down 48 px. ([picture](visual-2026-12-04/backups-actions-wrap.png)) | `routes/_app/admin/backups.tsx:68`; the header wraps at `packages/ui/src/layout/layout.tsx:26-33` | 3d48f6b0 | Shorten the subtitle, for example to "Encrypted copies of the database, on a second disk or NAS and off site. The recovery key stays offline." It is 627 px in Segoe UI and fits beside both buttons in every font tried. The advice to keep the key with two people is already in the recovery key dialog (`custodyAdvice`). A fix for every page: `flex: '1 1 480px'` on `headerText` in `layout.tsx:33`. Tried by stylesheet: the buttons stay top right and the subtitle takes two lines. |

**A nit, not counted.** The new "Verify mobile" button on the patient record is a transparent button with no border, in
the field's own text colour, so it reads as plain text after the "Not verified" badge.
([picture](visual-2026-12-04/patient-mobile-badge.png))

**Refuted claims** (7):

- **From the harness's font:** three changes that look like regressions here do not show in Segoe UI's widths.
  - The Ward indents column "Ward / bed when raised" wraps.
  - On Roles, "New role" drops below the subtitle.
  - Role descriptions are cut shorter (the Description column lost 63 px to "In use").
- **From the Fluent icons upgrade:** the copy icon was redrawn 1-2 px larger on a dashboard and on Extracts. The app
  code did not change (7700159e, e4726336).
- **Intended:** the report table's columns move a few pixels as the flags widen.
- **From the recording:** the employee's "Disability (ESI ceiling): No" (see Data artifacts).

## Intended changes

| Screen | What changed | Commit |
|---|---|---|
| `/patients/:id` (11 roles) | A "Not verified" badge and a "Verify mobile" button beside the mobile number. The fields below move down 4 px. | bcba2971 |
| `/lab/worklist`, `/lab/reports/:id` | High and low flags read "↑ H" and "↓ L". The report's columns move a few pixels. Regressions 1 and 2. | 0430387f |
| `/scheduling/schedules` | A "Bookings the session takes away" icon on every session card. Regression 3. | 39236d9d |
| `/admin/backups` | An off-site copy section, an "Off site" column, two wider columns and a longer subtitle. Regression 4. | 3d48f6b0 |
| `/admin/roles` | An "In use" column with a switch for each role, and a longer subtitle. | 2b22c924 |
| `/admin/system` | An "Expired unsent (24 h)" row under Messages waiting to send. ([picture](visual-2026-12-04/admin-system-expired-row.png)) | 89f3107a |
| `/nursing` | A "Restrained patients" panel. "NEWS2 escalations" is now "Early-warning escalations". | 41f27267, 13b280cf |
| `/rpm/enrollments/:id` | An amber "Alerts page nobody by SMS" bar and a note on the care team card. | a8585788 |
| `/pharmacy/sale`, `/pharmacy/queue/:id` | A "Paper sale" card. | 804653fa |
| `/pharmacy/ndps` | The subtitle names every controlled (NDPS) and Schedule X drug. | 8cb823b8 |
| `/pharmacy/ward-indents` | The column "Ward / bed when raised". | 69e1abda |
| `/inventory/cold-chain` | A "Batches on hold" column. | 7d27dbc1 |
| `/cssd/recalls` | Longer empty-state text. The Cycle column grows from 180 to 200 px. | 22c453ef |
| `/bmw` | The Colour column grows from 110 to 200 px, to fit the yellow bag's sub-category. | db182bb4 |
| `/dialysis/patients` | The Sero status list is 17 px wider, to fit "Awaiting serology". | 2ab95dc9 |
| `/billing/tally` | A new subtitle, and the tab "Ledgers and voucher types". | 4a75b93d |
| `/hr/payroll` | "PF and ESI rates" and "Minimum wages" tabs. | c5c68dcd, 8851afdf |
| `/hr/employees/:id` | A "Disability (ESI ceiling)" field. "Doctor record" moves to a new row. | c5c68dcd |
| `/analytics/dashboards/:id`, `/analytics/extracts` | The Fluent icons upgrade redrew the copy icon. | 7700159e, e4726336 |

## Data artifacts

On these screens HEAD asks the demo for something the 9 November recording lacks. The new part of each screen could not
be compared, and the demo needs re-recording first (`demo/README.md`).

| Screen | What HEAD asked for | What shows instead |
|---|---|---|
| `/nursing` (admin, doctor, nurse, and the nurse's place in every variant) | `GET /api/v1/nursing/wards/{id}/restraints` | The new "Restrained patients" panel shows "Not part of the demo recording" and Retry. The layout checks call the screen broken. ([picture](visual-2026-12-04/nursing-not-recorded.png)) |
| `/cssd/loads`, with or without `?biologicalPending=true` | `GET /api/v1/cssd/sterilizers` | Nothing. The bar for a sterilizer out of use cannot show. |
| `/scheduling/schedules` | `GET /api/v1/scheduling/schedules/stranded` | Nothing. The section "Sessions changed or deleted with bookings to move" cannot show. |
| `/pharmacy/queue/:id` | `POST /api/v1/pharmacy/queue/{id}/safety-check`. The replay refuses writes it has no recording for, so this one is not listed among the unrecorded requests. | "The allergy and interaction check could not be run now. It runs again when you dispense." It takes the Dispense button's place at the bottom of the window. |

Three recorded answers predate a new field, so the screen shows the code's default:

- On `/admin/roles`, every role reads "Off" with its switch disabled.
- On `/hr/employees/:id`, Disability reads "No".
- On `/admin/system`, Expired unsent reads 0.

## Below the fold and at other sizes

- **Below the fold.**
  - There was no new defect. Two intended changes show only below the fold: the dispensing screen's Paper sale card,
    and System health's new row.
  - Two regressions reach further than the first window shows. The flag wraps on every high or low row of the result
    sheet. The schedule wraps on every card of all five doctors.
  - 8 pages exist only at HEAD because a screen grew: Doctor schedules (4 roles), Nursing station (3 roles) and Backups
    (admin). The 3 Nursing station pages only show content that moved down.
- **At 1920×1080.** Nursing station's panels change columns, because the two-column grid has one more panel. That is how
  the grid flows. System health has the new row.
- **Dark, high contrast, tablet and phone.** Only Nursing station changed (the new panel), and it changed the same way in
  every variant.

**In both builds, not new and not triaged.** The layout checks flag overlaps on 9 kinds of screen and sideways scrolling
on `/feedback/forms/:id`. One overlap was looked at, on `/quality`: the Period list runs 11 px under the "Report an
incident" button.

## Coverage, noise floor and limitations

- **Noise floor.** Two photographs of the same build differ by at most 3 of 255, on the menu's chevron.
- **Font.** The pictures were painted in Inter, because this cloud container prefers it. The CI runner would paint DejaVu
  Sans, and the users have Segoe UI.
  - `a11y/fonts.conf` hides the theme's named fonts but does not remap `system-ui`, which comes first in the theme's stack.
  - Both builds were painted alike, so the comparison holds. Wrapping depends on the font, though: three claimed wraps
    came from Inter and were refuted, and the four regressions were checked again in Segoe UI's widths.
- **Variants.** Only the 30 guided places were photographed wide, dark, in high contrast and on a tablet or phone.
- **Long screens.** At most three pages below the first window were photographed per screen.
- **Browsers.** Chromium only, with Linux text rendering, not DirectWrite.
- **What the walk shows.** The walk opens each screen as it first appears. It opens no dialogs, fills in no forms, and
  does not hover or focus. The recording's empty tables (cold-chain excursions, backups, BMW bags) leave the new
  columns' cells unseen.
- **What the recording hides.** The data artifacts above hide 3 new panels or sections and the dispensing safety check's
  result.

## How to reproduce

`src/web/visual/README.md` has the steps. They take about 20 minutes for the inventory and about 12 minutes per set and
build. The pictures, about 290 MB per build, and the side-by-side comparisons were not committed. The crops in
`visual-2026-12-04/` show the reference above and HEAD below.

## Next steps

1. Fix the four regressions. Fixes 1 and 2 are one line between them, fix 3 is a few lines of style, and fix 4 changes
   one string.
2. Re-record the demo, then compare Nursing station, CSSD loads, Doctor schedules and dispensing again.
3. Make `a11y/fonts.conf` map `system-ui` to DejaVu Sans too. A machine that prefers another font will then paint like
   the CI runner.
4. Add a layout check for text that wraps inside a badge: none of the current checks caught regressions 1 and 2. For
   example, assert that each flag chip on the result sheet has one line box.

## Addendum, 9 December 2026: the screens compared on a new recording

Next step 2, done. The demo was recorded again on 9 December from the branch `hyfib/optimistic-fermi-g3akja`: its server
and apps as at `1171f46f`, its story and walk at `f3f077d0`. On that recording, the published demo's apps (`b8425c91`)
and the branch's apps (`7e19d3d7`) were compared on every screen of *Data artifacts*, for each role that reaches it:

- 23 screens at 1366×768, for admin, hospital admin, doctor, nurse, front office and pharmacist;
- the 27 pages below them;
- the two guided places among them, Nursing station and System health, in all five variants.

The harness and `a11y/fonts.conf` are unchanged, so the pictures are painted in Inter, as before. Next step 1 is done on
the same branch (`5e8b1434`, `38916e3e`, `888f89bc`, `cd70af2a`, `354b9075`).

**Every data artifact is gone.** No screen asked for anything the recording lacks, in either build, and none showed a
browser error. Every picture held still.

| Screen | 4 December | 9 December, the branch |
|---|---|---|
| `/nursing` | "Restrained patients" said "Not part of the demo recording" | No patient on the ward is restrained, so the panel draws nothing, as it should |
| `/cssd/loads` | The sterilizers were not recorded | Recorded. The demo has none, so no bar for one out of use can show |
| `/scheduling/schedules` | The bookings to move were not recorded | Recorded. There are none, so the section does not show |
| `/pharmacy/queue/:id` | "The allergy and interaction check could not be run now", in the Dispense button's place | The check answers with no alert, and "Dispense and bill" shows as in the published demo |
| `/admin/roles` | Every role read "Off", its switch disabled | Every role reads "On", its switch enabled |
| `/hr/employees/:id` | Disability read "No", the code's default | "No", from the record (`hasDisability: false`) |
| `/admin/system` | Expired unsent read 0, the code's default | 0, from the server (`expiredLast24Hours: 0`) |

**No regression.** Each difference is one that *Intended changes* lists, or one made since:

- Every staff menu has a "Tasks" item at the top of Patient services, and the items under it move down a row
  (`dfdce93f`, 5 December, after this review).
- Nursing station's "NEWS2 escalations" heading reads "Early-warning escalations" (`d2e45bf5`). The 9 November morning
  had no escalation waiting, so neither build showed that panel then.
- Doctor schedules: regression 3 is fixed (`888f89bc`). Each card keeps one line per row, with the bookings button in
  its bottom corner over no text. The cards are 5 px taller, so the nurse's schedule takes a fourth page below the fold.
  ([picture](visual-2026-12-09/schedules-bookings-corner.png))
- Roles' "In use" column, System health's "Expired unsent (24 h)" row and the employee's Disability field, as above.

**The layout checks flag 20 new overlaps on Doctor schedules**, for admin, hospital admin and front office. Each is a
card's bookings button, 20 × 14 px, over the card's own button. Fix 3 puts it there, and the pictures show no text under
it. The nurse's cards are not buttons, and the doctor's screen has neither button, so no overlap is counted for them.

**Not new, in both builds: the dispensing screen's medicine column.** At 1366×768 the table gives the Prescribed column
112 px, but the medicine's lines are at least 220 px wide (`minWidth: '220px'`,
`routes/_app/pharmacy/queue/$entryId.tsx:191`). They run under the Left to give column, and its "15 in stock" is drawn
over the strength, form and dose. The style sets that width, not the font, so Segoe UI shows it too. The batch also
wraps inside its chip, which may depend on the font. The layout checks do not catch text drawn over text.
([picture](visual-2026-12-09/dispensing-drug-overlap.png))

**Still unseen.** This morning's data shows the new parts only empty: no patient is restrained, no sterilizer is out of
use, no session has moved with bookings, and no medicine needs an alert. To see them filled, the story needs each.

**The recording also found a fault the comparison was not looking for.** Three pharmacy reports came to `main` on
5 December, after the published recording: Stock transaction, Stock update history and the Schedule H register. When
they had rows, the "Total" of their totals row sat in a date-and-time column. Formatting it threw, and the page said
"This page could not be shown". `7e19d3d7` fixes it.
