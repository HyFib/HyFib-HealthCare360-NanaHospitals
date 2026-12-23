# Feature switches

Parts of HealthCare360 an administrator can turn on or off for the whole hospital, under **Hospital setup > Features**
in the staff app: one switch for each department, so that the hospital can go live one department at a time
([MODULE-ROLLOUT-PLAN.md](../deployment/MODULE-ROLLOUT-PLAN.md)), and the patient portal, video consultations and the
other services outside the hospital. A switch that is off is enforced by the server wherever its endpoints carry it:
they refuse to work, and the staff app and the patient portal hide the feature and explain why instead of showing
errors. To keep something from some people rather than from the whole hospital, change their roles' permissions, turn
a whole role off, or deactivate an account ([ROLES.md](../security/ROLES.md)).

| | |
|---|---|
| Code | `src/server/HyFib.HealthCare360.Platform/Features` (catalogue, what each switch needs, changes and rollout profiles, reader, gate, admin endpoints); `src/server/HyFib.HealthCare360.Server/FeaturesCli.cs` (`features show`, `check`, `apply`) |
| Rollout profiles | `deploy/rollout/<site>/wave-<N>.json`, published in the deploy folder's `rollout`; `-RolloutProfile` of `deploy/windows/Install-HC360Server.ps1` and `Invoke-HC360Deployment.ps1` |
| Staff app | `src/web/apps/staff/src/lib/featureSwitches.ts`, `lib/features.ts`, `lib/FeatureOffState.tsx`, `modules/features`, route `/setup/features` |
| Portal | `src/web/apps/portal/src/lib/featureSwitches.ts`, `lib/features.ts`, `components/FeatureOff.tsx` |
| Tests | `FeatureFlagsTests`, `FeatureGateTests`, `FeatureRulesTests`, `RolloutProfileTests` (Platform.Tests); `FeatureSwitchTests` (ArchitectureTests: every portal, video and ABDM endpoint has its switch, and what must keep working has none); `DepartmentSwitchTests` (ArchitectureTests: every route group is under a switch, always on with a reason, or waiting for its switch on the baseline); `AbdmEndpointTests` (ArchitectureTests: every ABDM endpoint has its switch and permission); `PortalMessageTests` (ArchitectureTests: every refusal in the patient languages); `FeatureSwitchTests`, `FeatureNeedsTests`, `FeaturesCommandTests`, `ConcurrentEditTests`, `AbdmExportTests`, `DepartmentSwitchTests` (IntegrationTests: dialysis and the blood bank while off); `PublicDirectoryTests` (Scheduling.Tests); `tests/deploy/Test-InstallerRolloutProfile.ps1`, `Test-GuidedDeployment.ps1`; staff `lib/modules.test.ts`, `modules/features/*.test.*`, `modules/emr/AbdmRecordButton.test.tsx`, `modules/emr/abdmRecords.test.tsx`; portal `app.test.tsx` |

## The switches

Every department, the patient portal and video consultations worked before they had a switch, so each is **on** until
an administrator turns it off, and an upgrade changes nothing: the installed hospital, the training database and the
test server keep every department they had. ABDM health records are new, the hospital decides whether to use them,
and once the ABDM gateway is live they send records outside the hospital, so they are **off** until an administrator
turns them on. A new hospital database is given its first wave's switches by a rollout profile instead (below).

The Features screen lists the switches in the sections of the staff app's menu, in this order. "Needs" is what must be
on first (below).

| Section | Switch | Key (`features.<code>`) | Needs |
|---|---|---|---|
| Patient services | Front office: visits, check-in, the queue and its tokens, enquiries, visitors. The patient register has no switch | `frontOffice` | |
| | Appointments | `appointments` | Front office |
| | Health check-ups | `healthCheckups` | Front office, Billing |
| Pharmacy and stores | Stores and purchase | `stores` | |
| | Pharmacy | `pharmacy` | Stores and purchase |
| | Equipment and assets | `assets` | |
| Billing and finance | Billing | `billing` | |
| | Insurance and TPA | `insurance` | Billing |
| | Doctor fees | `doctorFees` | Billing |
| Clinical | EMR and e-prescribing | `emr` | |
| | Emergency | `emergency` | Front office, EMR and e-prescribing |
| | Medical records (MRD) | `mrd` | |
| | Antimicrobial stewardship | `ams` | EMR and e-prescribing |
| Diagnostics | Laboratory | `laboratory` | |
| | Radiology | `radiology` | |
| | Cardiology | `cardiology` | |
| | Blood bank | `bloodBank` | |
| In-patient | Wards, beds and nursing | `wards` | Billing |
| Theatre and therapies | Operation theatre | `operationTheatre` | |
| | Dialysis | `dialysis` | |
| | Physiotherapy | `physiotherapy` | |
| | MTP register | `mtp` | |
| Support services | CSSD · Dietary · Canteen · Linen · Housekeeping · Bio-medical waste · Mortuary · Ambulance | `cssd`, `dietary`, `canteen`, `linen`, `housekeeping`, `biomedicalWaste`, `mortuary`, `ambulance` | Dietary: Wards, beds and nursing |
| Engagement and quality | CRM · Feedback · Quality (IRMS) | `crm`, `feedback`, `quality` | |
| People | HR, attendance and payroll | `hr` | |
| Insights | MIS and BI · AI assistant | `mis`, `aiAssistant` | |
| Outside the hospital | Patient portal | `patientPortal` | |
| | Video consultations | `telehealth` | Appointments |
| | ABDM health records (off by default) | `abdm` | |
| | Remote monitoring | `remoteMonitoring` | |
| | FHIR API for other providers | `fhirApi` | |

**Always on, with no switch:** sign-in, users and roles, masters, number formats, print templates, printers,
approvals, the audit trail, backups, System health, the patient register (UHID, search, merge, downtime UHIDs) and
privacy (MODULE-ROLLOUT-PLAN.md, section 3.2).

**Enforced so far.** The patient portal, video consultations, ABDM health records, dialysis and the blood bank are
enforced as the next table says. Food ordered from the beds was put under the canteen switch when it was built: while
the canteen is off, the beds' QR codes (`/api/v1/canteen/room-qr`), the room orders (`/api/v1/canteen/room-orders`) and
the page a bed's card opens (`/api/v1/public/room-orders`) answer 503, but the counter, the menu and staff credit still
wait for the switch and keep working. As the canteen now has endpoints under its switch, the Features screen no longer
says "Not enforced yet" under it. The other department switches are recorded, keep what they need and are audited from
the start, but their endpoints are put under them module by module (MODULE-ROLLOUT-PLAN.md, section 9, item 2): until
a switch's endpoints carry it, its screens and API keep working while it is off, and the Features screen says so under
it ("Not enforced yet", from `endpoints` of the admin list). `DepartmentSwitchTests` lists the route groups that wait
for their switch ([Putting a department under its switch](#putting-a-department-under-its-switch)). Turning a
department off never touches its tables, its reference data, its permissions or what was recorded: it stops new work,
and what was recorded shows again when it is turned back on. The staff app's menu does not hide a department's screens
yet (section 9, item 3): while dialysis or the blood bank is off, their screens stay in the menu, and each answers with
the department's words ("Dialysis is turned off. An administrator can turn this on under Hospital setup, Features.")
instead of its list, and refuses a save with them.

| Key | Name | While it is off | Keeps working |
|---|---|---|---|
| `features.patientPortal` | Patient portal | Patients cannot sign in or register (`/api/v1/auth/otp/*`), a portal session cannot be refreshed, every `/api/v1/portal/*` API and the public doctor directory (`/api/v1/public/doctors/*`, online booking) answer 503, and a patient's sign-in opens no endpoint that needs one. A signed-in patient cannot join a video consultation from the portal. The portal shows "The patient portal is not available right now. Please contact the hospital." instead of sign-in and every signed-in page | Report and prescription checks from printed QR codes, feedback and unsubscribe links from SMS, the privacy notice, video consultation links sent by SMS (while video consultations are on), payment-gateway webhooks, and everything the staff app uses |
| `features.telehealth` | Video consultations | Every `/api/v1/telehealth/*` and `/api/v1/portal/telehealth/*` endpoint answers 503, except ending and cancelling a consultation. Nobody joins a consultation on the hub `/hubs/telehealth`: every way to join checks the switch for the consultation's facility (the hub has no switch of its own, as guests and patients connect without a facility). Nothing new is booked, rescheduled or waitlisted as a video consultation (422 `feature.disabled`), and the public directory offers no video (`offersTelehealth: false`, in-person times only). The staff app hides video links, quick actions and the widget, the worklist's Video action and the video option when booking; the portal hides video consultations | Remote patient monitoring. Video appointments already booked stay in the diary: staff move them to an in-person visit (reschedule) or cancel them. A call already running is not cut off |
| `features.abdm` | ABDM health records (EHR-08, off by default) | Every `/api/v1/abdm/*` endpoint answers 503: no discharge summary, lab report, consultation note or prescription is exported as an ABDM document, and the ABDM gateway's set-up cannot be read; the gateway's callbacks answer 503 too (no linking, consent, transfer of records or scan and share); the staff app offers neither **Download ABDM record** nor **Link to patient's ABHA** on any record, nor the ABHA scan-and-share queue, nor ABHA checks on the patient's Identity tab, nor the ABDM records tab where doctors ask for a patient's records at other providers and read those received; providers' pushes of records answer 503 ([interop.md](interop.md#abdm-health-records-ehr-08)) | ABHA numbers and addresses: captured at registration, edited on the patient record, searched and shown masked. Discharge summaries, lab reports, consultations and prescriptions, their printouts and PDFs, and the FHIR API (`/fhir/r4`) |
| `features.dialysis` | Dialysis | Every `/api/v1/dialysis/*` endpoint answers 503: the machines, the patients, their dialysis profiles and infection status, the schedule and the sessions. Nobody is enrolled and no session is booked or recorded in HC360 | The blood bank, the operation theatre and every other department. Admissions, discharges and cancelled stays are still followed: the sessions booked before a stay join it, so the copy of who is in a bed is whole when dialysis is turned back on |
| `features.bloodBank` | Blood bank | Every `/api/v1/blood-bank/*` endpoint answers 503: donors and donations, the stock, requests, grouping, cross-matches and issues, the bedside check, transfusions and reactions. A doctor's blood order in the EMR is saved and printed but makes no request on the blood bank's list, and none is made for it when the blood bank is turned back on (MODULE-ROLLOUT-PLAN.md, section 3.4) | Dialysis, the operation theatre and every other department. Cancelling a blood order still ends the request it made before (closes it, if some of its units were issued) and frees its reserved units, and admissions are still followed: blood asked for before a stay joins it. A unit being transfused still holds its patient's discharge, and the ward can end it only while the blood bank is on: end the units running before turning it off |

## What a switch needs

A switch can need others (`FeatureDefinition.Needs`, from what the department's code calls on: a check-in opens the
front office's visit, a ward stay and a check-up package are charged through Billing, a sale takes the stores' stock, a
diet order is for an admitted patient). `FeatureRules` keeps every set of switches whole:

* A switch is **not turned on** while something it needs is off: 422 `feature.needs`, "Wards, beds and nursing needs
  Billing: turn it on first.", `data: { feature: "wards", needs: ["billing"] }`.
* A switch is **not turned off** while something that needs it is on: 422 `feature.needed`, "Billing cannot be turned off
  while Insurance and TPA; and Wards, beds and nursing need it: turn them off first.", `data: { feature, neededBy }`.
* Nothing is turned on or off on the administrator's behalf: the refusal names what to change first, and changes
  nothing.
* The same rule holds **at each branch**. A branch's own `false`, saved under Administration > Settings for its
  facility, is refused while something that needs that switch is on there ("Stores and purchase cannot be turned off at
  Theni while Pharmacy needs it"), and a hospital-wide change is refused when it would leave a branch with a switch on
  without what it needs ("Pharmacy needs Stores and purchase at Theni: turn it on first."). Saving a switch in the
  settings store hospital-wide is checked the same way as on the Features screen.
* Every change, from the Features screen, the settings store or a rollout profile, is checked by `FeatureSwitches` in
  the transaction that saves it, under one lock on every server node
  (`pg_advisory_xact_lock(hashtextextended('features', 0))`), so two administrators cannot each turn off what the
  other's change needs. The Features screen and a rollout profile audit each switch they change as `feature.changed`,
  in that transaction; the settings store audits its save as it does any setting's.

The Features screen shows "Needs …" and "Needed by …" under each switch, and holds a switch that would be refused with
the reason beside it ("Turn on Billing first."); if the switches changed elsewhere meanwhile, a refusal makes it read
them again.

## Rollout profiles

The state of a rollout is a small file in the repository, changed by pull request (MODULE-ROLLOUT-PLAN.md, section
3.5). It lists the switches that are on hospital-wide; whatever it does not list is off. It names switches only: no
secret and no personal data.

```json
{
  "site": "nana-theni",
  "wave": 1,
  "needsVersion": "1.0.0",
  "on": ["stores", "pharmacy"]
}
```

* **Checked before anything changes** (`RolloutProfile.Read`): `site` in lower case with dashes, `wave` from 0,
  `needsVersion` as MAJOR.MINOR.PATCH and not newer than the running version (a release candidate of 1.1.0 counts as
  1.1.0), each code a switch of this version named by its code (not `features.…`) and once, and each switch on with
  everything it needs on. Every problem is given, not only the first. Comments and a trailing comma are allowed.
* **Checksum.** The first 16 hexadecimal digits of the SHA-256 of the codes that are on, sorted, one to a line: the
  same set gives the same checksum whatever the order of the file. `features show` prints the checksum of what is on,
  to compare with the profile's.
* **The release's profiles** are in `deploy/rollout/<site>/wave-<N>.json`: for Nana Hospitals, Theni, wave 0 (nothing
  on) to wave 7 (every switch on), each wave keeping what the one before turned on (MODULE-ROLLOUT-PLAN.md, section 5).
  `RolloutProfileTests` reads each one and checks that the last wave lists every switch, so a switch a release adds is
  given a wave.

### On the Server Node

```powershell
HyFib.HealthCare360.Server.exe features show [--profile <file>]
HyFib.HealthCare360.Server.exe features check --profile <file>
HyFib.HealthCare360.Server.exe features apply --profile <file> [--dry-run]
```

* `features show` lists the switches by section, each on or off hospital-wide with what it needs, then each branch
  that has turned a switch off for itself, and the checksum. With `--profile` it also says what applying the profile
  would turn on and off. Exit code 0; with `--profile`, 0 when the hospital matches it and 1 when it does not, 2 when
  it cannot be used. 3 when the database cannot be reached or is not up to date.
* `features check` reads a profile against this version without the database. Exit code 0, or 2 when it cannot be used.
* `features apply` sets every switch hospital-wide to match the profile, as one change: it is refused as a whole, with
  nothing changed, when a branch's own switch would leave something there without what it needs. Each switch changed
  is audited as on the Features screen, under "Server console (DOMAIN\user)", with the profile's site, wave and
  checksum in the details; every HC360 server on the database is told at once (`pg_notify`). `--dry-run` says what
  would change and changes nothing. Exit code 0 done, 1 refused, 2 the profile cannot be used, 3 the database cannot be
  reached or is not up to date (pending changes: start the service once).
* **Windows sign-in.** Once the service signs in to PostgreSQL with its Windows account (DEPLOYMENT.md, "How the server
  signs in to the database"), the database takes `hc360_app` from that account only, so these commands, like
  `catalogue import`, cannot sign in from an administrator's prompt. The installer applies a new database's profile
  before it changes the sign-in; afterwards, change switches on the Features screen.

### When installing

`Install-HC360Server.ps1 -CreateDatabase -RolloutProfile .\rollout\nana-theni\wave-0.json` creates a new hospital with
only the switches the profile lists on. The installer checks the profile with `features check` before it changes
anything, and applies it once the service has started for the first time (the database's tables are made then) and
before it changes the database sign-in. A database that was there already keeps its switches, with a warning: only a
database made in this run takes the profile. `-RolloutProfile` needs `-CreateDatabase`, and is refused with `-Standby`
(the standby follows the primary) and `-NoStart`. A profile that cannot be applied leaves every switch at its default,
with a warning repeated at the end; set them on the Features screen.

The guided deployment (`Invoke-HC360Deployment.ps1`) passes the release's first wave
(`rollout\nana-theni\wave-0.json`) in Live mode unless `-RolloutProfile <file>` names another, and none with
`-RolloutProfile ''` or in TestServer mode (the load test needs every department). Without the file in the release,
its install step stops and says what to pass.

## How a switch is read

* The setting store holds the switch (`features.<code>`, JSON `true` or `false`).
  `IFeatureFlags.IsEnabledAsync(feature, facilityId)` reads the hospital-wide value, else the catalogue default. It is
  the master switch: while it is off, the feature is off everywhere. While it is on, a facility's own `false` turns the
  feature off for that facility; a facility's `true` changes nothing. Any value other than `true` or `false` (`"no"`,
  `null`, a number) is ignored, so a typo never turns a feature off.
* **Facility.** Requests use the signed-in user's facility. Patients, guests and anonymous callers have none, so they
  get the hospital-wide value, which is right for them because no branch can be on while it is off. Where the facility
  becomes known, its own switch is checked as well: the public directory uses the branch the patient asks for
  (`facilityId`), a booking the facility of the slot, a waitlist request the facility it waits at, and the telehealth hub
  the consultation's facility. The Features screen sets the hospital-wide value; `false` saved for one facility under
  Administration > Settings (same key) turns the feature off for that branch alone, if nothing that needs it is on there.
* **When a change applies.** Settings are cached for a minute, but saving a key expires every cached value of that key
  on this server at once (hospital-wide and every facility), and on every other server on the database through its
  notifications (SCAL-01), once the change is committed. The staff app asks for the switches again when they are five minutes old and the window is next used, and at
  once when a screen meets a refusal; the portal does the same with `GET /api/v1/system/info`.

## Server

* `FeatureCatalog` lists each feature with its section, plain name, description, what happens while it is off, what it
  needs, its default, and the words of the refusal for staff and for patients.
* `.RequireFeature(FeatureKeys.Telehealth)` on an endpoint, group or hub adds `RequiresFeatureMetadata`.
  `FeatureGateMiddleware` (after authorization, before the idempotency store) answers 503 for an endpoint whose feature
  is off, before its handler runs:

  ```json
  { "status": 503, "title": "Video consultations are turned off", "detail": "Book an in-person visit instead. …",
    "code": "feature.disabled", "data": { "feature": "telehealth" } }
  ```

  The detail is worded for staff, or for patients and anonymous callers. `.RequireFeature(feature, request => …)` applies
  the switch to some requests only (the portal's own session refreshes). The gate also adds the patient portal to every
  endpoint that needs a sign-in when the caller is a patient. The apps do not retry a `feature.disabled` answer.
* An option of a request that otherwise works (a video appointment) is refused with
  `FeatureProblems.DisabledError(...)`: 422, the same code and data.
* `GET /api/v1/system/info` (anonymous) includes `features: { patientPortal, telehealth }`, the hospital-wide values,
  for the sign-in page and the portal. `GET /api/v1/settings/public` (any signed-in user) gives every switch as the
  server enforces it for the user's facility (`"features.telehealth": false`).

### Putting a department under its switch

A department is put under its switch where its routes are mapped: `.RequireFeature(FeatureKeys.Dialysis)` on each of
its `MapGroup`s. Every endpoint in the group, and in the groups inside it, then answers 503 `feature.disabled` before
its handler while the switch is off; a caller who may not use it still gets 401 or 403 first. An endpoint that must
stay open while its department is off (ending a video consultation already open) stays in the outer group, and the
rest go in a group inside it that carries the switch (`TelehealthEndpoints`).

`DepartmentSwitchTests` (architecture tests) reads every route group the server maps, a group inside another as one of
its own and an endpoint mapped outside any group as a group of its own, and fails for one that is neither under a
switch nor listed:

* `AlwaysOn`: the groups that stay on whatever is switched off, each with why (78): what section 3.2 of the rollout
  plan keeps on, what every department uses (settings, documents, notifications, tasks, the downtime kit), and what is
  reached from outside by something sent or printed before (QR checks, providers' callbacks).
* `NotYetSwitched`: the baseline, the groups of a department that are not under its switch yet, each with the switch it
  is to be put under (239). It only gets shorter: a group put under its switch comes off it, and `StillToSwitch` goes
  down with it. A new group gets its switch, or a reason in `AlwaysOn`.

A group is named by the module and class that map it and its prefix (`SpecialtyCare.DonorEndpoints /api/v1/blood-bank`),
an endpoint outside a group by its method and route as well. A switch on a group stops its API only. Its screens, its
background jobs and the work other modules hand it are items 3 to 5 of section 9 of the rollout plan.

Dialysis and the blood bank are the first departments under their switches, with the work handed to them (section
3.4): `BloodOrderHandler` makes a request from an EMR blood order only while the blood bank is on for the order's
facility, and what keeps a copy in step (cancelling an order, admissions, discharges, merges) runs whatever the switch.
`DepartmentSwitchTests` in the integration tests proves it over the API: each endpoint group refused while off and
working again when on, the other department and the theatre beside them working, a blood order while off making no
request then or later, and cancelling, admitting and the hold of a running unit on the discharge going on while off.

### Admin endpoints — `/api/v1/admin/features`

Permission `admin.settings.manage`.

| Method | Path | Request → Response |
|---|---|---|
| GET | `/` | → `FeatureDto[] { key, code, name, description, whenOff, defaultEnabled, enabled, section, sectionName, needs, neededBy, endpoints, version }`, in the catalogue's order. `enabled` is the hospital-wide value; `needs` and `neededBy` are codes; `endpoints` is how many of the server's endpoints answer 503 while it is off (0: not enforced yet) |
| PUT | `/{key}` | `SetFeatureRequest { enabled, version }` (`enabled` required) → `FeatureDto`. `key` is `features.telehealth` or `telehealth`. Saves the hospital-wide setting and the audit entry `feature.changed` (category admin, details `{ feature, enabled, wasEnabled }`, warning when turned off) in one transaction. 422 `feature.needs` or `feature.needed` when it would break what a switch needs, here or at a branch; 409 when the switch changed since `version` (REL-04) |

`PUT /api/v1/admin/settings/{key}` with a `features.<code>` key, hospital-wide or for a facility, keeps the same rule
(422, same codes) in the transaction that saves it.

## Apps

* **Staff app.** `NavLink`, `QuickAction` and `DashboardWidget` take an optional `feature`.
  `visibleModules(user, manifests, features)` drops what is switched off, for the menu, the home quick actions and
  widgets, the Ctrl+K palette and the voice assistant (which says "Video consultations are turned off.").
  `useFeatureOn('telehealth')` hides options inside screens. Until the switches are known, a feature is at the
  server's default (`isFeatureOn`): on, except ABDM health records. A screen opened while its feature is off shows
  `FeatureOffState`, a plain explanation with the way to the Features screen for administrators, and `ErrorState` shows
  any `feature.disabled` answer as information without a retry. The Features screen lists the switches by section,
  asks before turning anything off and says what will stop. The department switches name no links yet
  (MODULE-ROLLOUT-PLAN.md, section 9, item 3): a department's screens stay in the menu while it is off, and those whose
  endpoints are under its switch (dialysis, the blood bank) show its `feature.disabled` answer through `ErrorState`
  instead of their lists.
* **Portal.** It reads the switches from `GET /api/v1/system/info`, and records any `feature.disabled` answer
  (`onFeatureDisabled` of the API client). While the portal is off, sign-in, the signed-in pages and the doctor
  directory show the not-available page, with "Try again"; while video consultations are off, video pages, links,
  options and the join link say they are not available. A call already on screen is never cut off.

## Adding a feature

1. Add a `FeatureDefinition` to `FeatureCatalog` (and its key to `FeatureKeys`), in its section: name, description,
   what happens while it is off, what it needs, default (on, unless the feature is new and must start off), and the
   refusal for staff and patients. Add its code to `A_switch_code_is_never_renamed_or_removed` (`FeatureRulesTests`),
   and its refusal's title, in English, Hindi and Tamil, to `patient-texts-*.json` (`message.feature.<name>_off_title`,
   checked by `PortalMessageTests`) and to the review lists in `docs/requirements`.
2. Give it a wave: list it in `deploy/rollout/<site>/wave-<N>.json` from its wave on, and in the last wave.
3. Put `.RequireFeature(FeatureKeys.X)` on its endpoint groups and hubs, and take the groups off `NotYetSwitched` in
   `DepartmentSwitchTests` (above). Check options inside shared requests with `IFeatureFlags` and refuse them with
   `FeatureProblems.DisabledError`. A switch that stops only some endpoints of a group, as the patient portal and video
   consultations do, has its endpoints listed in `FeatureSwitchTests` in the architecture tests.
4. Staff app: add the code to `FEATURE_KEYS`, `FEATURE_DEFAULTS` and `FEATURE_OFF_TEXT` (`lib/featureSwitches.ts`)
   and its icon to `FeatureOffState`, set `feature` on its links, quick actions and widgets, and show
   `FeatureOffState` on its screens. Portal: add it to `PortalFeature`, `SystemFeatures` on the server and the
   portal's `SystemInfo` if patients see it.
5. Document it in the tables above. The Features screen lists it without a change.
