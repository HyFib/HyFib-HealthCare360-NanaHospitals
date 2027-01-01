# HyFib HealthCare360 — Architecture

This document describes how HC360 is built. It covers the runtime topology on the dedicated WiFi-connected machine, the code organisation, the module boundaries, the cross-cutting mechanisms (security, audit, resilience) and the conventions every module follows. The decisions behind it are recorded in [DECISIONS.md](DECISIONS.md). Requirements are in [../requirements/SRS.md](../requirements/SRS.md).

---

## 1. Technology stack

| Layer | Choice | Version |
|---|---|---|
| Server runtime | .NET / ASP.NET Core (Minimal APIs, Kestrel, SignalR) hosted as a Windows Service | .NET 10 (LTS) |
| Persistence | PostgreSQL + EF Core + Npgsql (snake_case naming, `xmin` optimistic concurrency) | PostgreSQL 17, EF Core 10 |
| Validation | FluentValidation | 12 |
| Jobs | Hosted services + Quartz.NET (cron schedules) | Quartz 4 |
| Observability | Serilog (a rolling file of JSON events + Windows Event Log for errors), OpenTelemetry (OTLP optional) | — |
| Interop | HL7 FHIR R4 (Firely SDK), fo-dicom (DICOM modality worklist server), DICOMweb (QIDO-RS, WADO-RS), HL7 v2 + ASTM parsers | fo-dicom 5 |
| Desktop | WPF shell + Microsoft Edge **WebView2** (same model as the new Microsoft Teams/Outlook) | .NET 10, WebView2 1.0.4191+ |
| UI | React + TypeScript + **Fluent UI v9** (Fluent 2 / Windows 11 design), TanStack Router & Query, React Hook Form + Zod, ECharts | React 19.3, TS 6.0, Vite 8 |
| Portal | Same UI stack, mobile-first PWA, i18n (en, hi) | — |
| Tests | xUnit v3, Shouldly, NSubstitute, Testcontainers (PostgreSQL), Vitest, Testing Library, Playwright | — |

---

## 2. Runtime topology (dedicated machine on WiFi)

```mermaid
flowchart LR
  subgraph SN[HC360 Server Node — dedicated Windows machine on hospital WiFi]
    direction TB
    API[HC360 Server<br/>ASP.NET Core 10<br/>Windows Service :7360 HTTPS]
    WRK[Background jobs<br/>outbox · reminders · backups · WiFi monitor]
    GW[Integration gateway<br/>HL7/ASTM listeners · lab agent relays · DICOM worklist · Tally · PACS]
    DB[(PostgreSQL 17<br/>Windows Service)]
    FS[[Encrypted file store<br/>%ProgramData%\HyFib\HC360]]
    MDNS((mDNS<br/>_hc360._tcp))
    API --- DB
    WRK --- DB
    GW --- DB
    API --- FS
  end
  WS1[HC360 Desktop<br/>Front office] -- TLS + pinned cert --> API
  WS2[HC360 Desktop<br/>Doctor / Lab / Pharmacy] -- TLS --> API
  TAB[Tablet browser<br/>ward rounds] -- TLS --> API
  AN[Network lab analysers] -- HL7/ASTM TCP --> GW
  LA[HC360 lab agent<br/>Windows service on a lab PC] -- WSS relay, pinned CA --> GW
  SAN[Serial lab analysers] -- RS-232 --> LA
  MOD[Modalities<br/>CT · MR · X-ray · US] -- DICOM worklist C-FIND :11112 --> GW
  GW -- DICOMweb QIDO/WADO --> PACS[(PACS)]
  MOD -- images (DICOM) --> PACS
  API -- outbox, when internet up --> EXT[SMS · WhatsApp · Payment gateway · ICD-API · Claude API]
  PAT[Patients — Portal PWA] -- HTTPS via published URL --> API
  WS1 -. discover .-> MDNS
```

**Why this shape.** One dedicated machine keeps operation simple for a hospital IT team: two Windows services (HC360 + PostgreSQL), one data directory, one backup job. Workstations run the thin Desktop shell, which renders UI served by the Server Node, so upgrading the server upgrades every desk. The server keeps working when the internet is down. Only the outbound integrations queue up.

**WiFi-specific mechanisms** (SRS §3):

| Concern | Mechanism | Where |
|---|---|---|
| Find the server without typing IPs | mDNS advertisement `_hc360._tcp.local` (TXT: `ver`, `fac`, `fp`=SHA-256 fingerprint of the hospital CA, `host`, `path`) + Desktop discovery, which reads the TXT record with the code the server writes it with, and tries a server that announces any CA the workstation holds (during a CA rollover, the next CA or the one it replaced) | `Platform/Networking/MdnsAdvertiser.cs`, `shared/WindowsInterop/Discovery/ServerAdvertisement.cs`, `Desktop/Services/ServerDiscovery.cs` |
| Eavesdropping on shared WiFi | TLS 1.2/1.3 always. A private hospital CA is generated on first start. Desktop pins the fingerprint after enrolment. A CA rollover goes in two steps: the server hands out the next CA with the current CA's signature on its key, HC360 Desktop and the lab agent hold it on that word as a second pin and report it, and the switch waits until every device seen holds it; after it, devices keep the CA it replaced as a second pin. Both apps check the server and follow the rollover with one copy of the code | `Platform/Networking/LanCertificateManager.cs`, `Platform/Networking/CaRolloverDevices.cs`, `Platform/Networking/HospitalHttps.cs`, `shared/WindowsInterop/Trust/HospitalCaPins.cs`, `shared/WindowsInterop/Trust/HospitalCaSuccession.cs`, `shared/WindowsInterop/Trust/HospitalCaFollow.cs`, `Desktop/MainWindow.xaml.cs` |
| Duplicate side effects from retries | `Idempotency-Key` on every POST/PUT/PATCH/DELETE. The server runs the first attempt to its end even if the client goes, records its outcome before sending the answer, and replays it to retries for 24 h. A retry while the first attempt runs is asked to wait (409 `idempotency.in_progress`); one whose first attempt never finished (the server stopped while it ran) is told to check (409 `idempotency.outcome_unknown`), and is never run again. The apps keep the key of a write whose outcome is not known (a network failure or timeout after their retries, or still running), so the same write sent again by the same user, with the same details, carries the same key | `Platform/Http/Idempotency.cs`, `web/packages/core/src/api/client.ts`, `web/packages/core/src/api/rememberedKeys.ts` |
| Lost typing on disconnect | Draft auto-save, per user and form (`useFormDraft` for forms, every 4 s; `useDraft`, every 5 s), offered again when the form is opened; kept through a WiFi drop, a crash, a start-up the server cannot answer or a session the server ended, for the same user's next sign-in; cleared on sign-out or when another user signs in on the computer. Drafts are held in memory and kept in local storage only encrypted (AES-GCM), under a key the server gives each signed-in user and the app holds in memory alone (`draftStorage`) | `web/apps/staff/src/lib/useFormDraft.ts`, `web/packages/core/src/hooks/hooks.ts`, `web/packages/core/src/auth/drafts.ts`, `web/packages/core/src/auth/session.ts` |
| Silent disconnects | Connection store (browser online/offline + heartbeat + SignalR state), banner and status pill. Desktop reports WiFi SSID/signal through the bridge | `web/apps/staff/src/app/connection/*` |
| Server link quality | `WifiMonitor` samples the WLAN API every 30 s, persists samples, raises alerts (in-app, and SMS, or WhatsApp too, to the on-call number) on a drop, a weak signal, a WiFi adapter that disappears (the WLAN AutoConfig service's state says why) and a link down at start-up when the last run was on WiFi | `Platform/Networking/WifiMonitor.cs` |
| Internet outage | Transactional outbox in two lanes. What stays inside the hospital (in-app and realtime alerts such as a fridge's or a critical result's, the analysers' order queue, Tally on the LAN) is on the local lane and never waits behind what goes to the internet (SMS, WhatsApp, e-mail, ABDM, e-invoicing); an alert's SMS copy is a message of its own on the internet lane. Each provider's messages go one at a time, the providers side by side, so a gateway that hangs holds up only its own messages. After 3 connection failures or timeouts in a row a provider cools down, 30 s doubling to 5 min, while the others carry on, and the integrations' HTTP clients give up on a connection that does not open within 5 s. Each message's outcome is committed on its own, so a restart sends again at most the one being sent, and a failed message is retried 10 s doubling to an hour after the try failed, until it is delivered or expires (7 days, or sooner when its sender says so: a sign-in code with the code, a reminder at the appointment); System health counts those that end unsent, failed or expired. After a restore, the internet lane's messages queued before it are held, since some may have gone out after the backup was made, until an administrator releases them (`messaging.outbox.hold`, DEPLOYMENT.md); messages queued since go as usual. Integrations never block clinical flows | `Platform/Messaging/Outbox*.cs`, `Platform/Networking/SystemHealthOutbox.cs` |
| Airtime efficiency | Brotli/Gzip response compression, paginated payloads, HTTP caching of static assets (immutable hashed files) | `Server/Program.cs` |

---

## 3. Code organisation

```
HyFib.HealthCare360.slnx                  .NET solution (server, desktop, tests)
Directory.Build.props / Directory.Packages.props   shared build settings, central package versions
src/
  server/
    HyFib.HealthCare360.SharedKernel/     Entity base types, Result/Error, paging, guards (no dependencies)
    HyFib.HealthCare360.Platform/         Cross-cutting: persistence, security, audit, numbering, outbox,
                                          idempotency, files, notifications, realtime, org masters, contracts
    HyFib.HealthCare360.Integrations/     Adapters: SMS, WhatsApp, Tally, payment gateway, POS, PACS,
                                          lab equipment (HL7/ASTM), biometric, barcode/ZPL, ICD-API
    Modules/
      HyFib.HealthCare360.Modules.<Name>/ One project per bounded context (see §4)
    HyFib.HealthCare360.Server/           Composition root: Program.cs, migrations, seeding, Windows Service
  desktop/
    HyFib.HealthCare360.Desktop/          WPF + WebView2 shell, native bridge, discovery, WiFi monitor
  web/                                    pnpm workspace
    apps/staff/                           Staff UI (Desktop + tablets)
    apps/portal/                          Patient Portal
    apps/executive/                       Executive dashboard outside the hospital (ADR-017)
    packages/core/                        API client, auth, bridge, hooks, formatting
    packages/ui/                          Fluent-based design-system components
tests/
  Modules/HyFib.HealthCare360.Modules.<Name>.Tests/   Each module's domain and service tests
  HyFib.HealthCare360.Platform.Tests/     Platform, Integrations and Desktop have their own test projects too
  HyFib.HealthCare360.IntegrationTests/   End-to-end journeys: the whole server in memory over PostgreSQL
  HyFib.HealthCare360.ArchitectureTests/  Module dependency rules and endpoint authorization
deploy/
  docker/                                 Developer PostgreSQL (and optional Orthanc PACS)
  windows/                                Server Node install, firewall, service, backup scripts
docs/                                     SRS, architecture, security, deployment, module guide
```

---

## 4. Modules (bounded contexts)

| Layer | Module project | Covers (SRS) | May depend on |
|---|---|---|---|
| 0 | SharedKernel | — | — |
| 1 | Platform | Identity, users/roles/permissions, devices, facilities, departments, specialities, practitioners, service catalogue, numbering, audit, settings, files, notifications, realtime, printable documents and PDFs | SharedKernel |
| 2 | Integrations (adapters) | SMS, WhatsApp, e-mail, payment gateway, POS, Tally, PACS (DICOMweb), the DICOM modality worklist server, lab analysers, labels, ICD, the PDF renderer (headless Edge) | Platform only. Modules never reference it; they use the Platform abstractions it implements |
| 2 | **Patients** | Front Office (FO), patient master/MPI, visits, queue tokens, enquiries, visitors, consents, documents, identity checks with the Aadhaar fingerprint, patient portal scope and family links | Platform |
| 2 | **SupplyChain** | Inventory (INV), purchase, stores, indents, vendors, Asset Management (AST) | Platform |
| 2 | **HR** | HRMS (HR), biometric attendance | Platform |
| 3 | **Scheduling** | PMS schedules/appointments, Online Doctor Appointment (OA) | Patients |
| 4 | **Clinical** | EHR, EMR – Physician Desktop, E-Prescribing, Medical Records – ICD (MRD), Master Health Checkup (MHC), clinical orders | Patients, Scheduling, SupplyChain |
| 5 | **Diagnostics** | LIS / Laboratory, Radiology / Medical Imaging, Cardiology | Clinical (+ lower) |
| 5 | **Pharmacy** | OP Pharmacy, IP Pharmacy, pharmacy management, refills | Clinical, SupplyChain (+ lower) |
| 5 | **Inpatient** | ADT, Ward & Bed management, nursing | Clinical (+ lower) |
| 5 | **VirtualCare** | Telehealth, Remote Patient Monitoring | Clinical, Scheduling (+ lower) |
| 6 | **SpecialtyCare** | Operation Theatre, Dialysis, Physiotherapy, Blood Bank | Inpatient, Clinical, SupplyChain (+ lower) |
| 6 | **SupportServices** | CSSD, Dietary, Canteen | Inpatient, HR, SupplyChain (+ lower) |
| 6 | **Engagement** | Healthcare CRM, Feedback, patient portal accounts, campaigns | Scheduling, Clinical, Pharmacy (+ lower) |
| 6 | **Quality** | IRMS (incidents, RCA, CAPA, risk register, quality indicators) | Patients, HR (+ lower) |
| 7 | **Billing** | OP Billing, IP Billing, Medical Billing, Insurance, Doctor Fee Accounting | any module of layers 2–6 |
| 8 | **Analytics** | MIS Reports, Managed BI Services; the patient journeys (where each patient is, read from every module's records) | any module |
| 8 | **AI** | AI Voice Assistant (commands + clinical dictation) | Patients, Scheduling, Clinical (+ lower) |
| 8 | **Interop** | HL7 FHIR R4 read API for other providers, with the patient's data-sharing consent (EHR-05); ABDM health records: NRCeS FHIR documents of discharge summaries, lab reports, consultations and prescriptions, and the (not yet live) ABDM gateway client (EHR-08, behind `features.abdm`) | Patients, Clinical, Diagnostics, Inpatient, VirtualCare (remote monitoring readings as FHIR observations), Billing (bills in the ABDM health records) |
| 8 | **Privacy** | DPDP Act 2023: data-principal requests, nominees, the breach register, the retention schedule and clean-up (PRV-01..04) | Patients, Clinical, Engagement, Billing |

**Rule:** a module may reference only modules in *lower* layers (enforced by `ArchitectureTests`). When a lower module needs something from a higher one (for example, Inpatient needs Billing's discharge clearance, or Pharmacy posts charges), it depends on a **contract interface in Platform** (`Platform/Contracts/*`) that the higher module implements:

| Contract | Implemented by | Used by |
|---|---|---|
| `IChargePoster` — post/cancel billable charges against a visit or admission | Billing | Clinical, Diagnostics, Pharmacy, Inpatient, SpecialtyCare, SupportServices |
| `IBillingStatusProvider` — paid status of order lines, outstanding dues, discharge clearance, the devices billed to a patient | Billing | Diagnostics, Inpatient, Front office, Quality (MvPI reports) |
| `IAdmissionDirectory` — whether a stay goes on, is discharged or was cancelled; its patient, facility and own visit; a patient's maternity stay on a day | Inpatient | Clinical (no order for a stay that has ended; the maternity early warning chart during a maternity stay), Pharmacy (indents and issues only on the patient's own stay, in its facility, while it goes on), Diagnostics (the stay's tests drawn and not resulted) |
| `EncounterLocks` — the transaction-scoped lock of a visit or a stay, taken by what orders on it and what closes it | Platform | Clinical (orders, check-ups), Diagnostics (work withdrawn when a visit or stay closes), Pharmacy (ward indents and issues to a stay) |
| `IDischargeHoldSource` — work that keeps the patient in the hospital (several sources may answer); a doctor may discharge over a clinical hold marked `Overridable`, with the reason | SpecialtyCare (a surgery in pre-op or under way, a transfusion running), Clinical (an unsigned discharge summary), Inpatient (an unanswered early-warning escalation), Diagnostics (tests drawn and not resulted) | Inpatient (discharge completion) |
| `IVerifiedCodingSource` — the medical records coding of an admission or visit, once a second coder has verified it | Clinical | Billing (insurance claims) |
| `IRegistrationStanding` — the standing of a practitioner's medical or nursing council registration on a day: the registration that has lapsed (at least one recorded, none valid that day), or none; no registration recorded is not a lapse. Platform's stand-in (`NullRegistrationStanding`) knows of none while HR is not loaded | HR (the credentials of the employee record that links the practitioner) | Clinical (e-prescription signing; ward medication orders through `IMedicationSafetyCheck`, for the ordering doctor), Pharmacy (refill authorisation and approval, `RefillService`) |
| `IDoctorDutySource` — a doctor's duty as HR has it: their approved leave, and the days a published roster period of a facility has them in it, with their duty on those days on shifts that allow OPD (`DoctorDuty.Allows`: no slot during leave; on a rostered day, slots only inside that duty; otherwise the weekly sessions); and who a published roster has on duty at a moment in a department, of a staff category. Platform's stand-in (`NullDoctorDutySource`) knows no roster and no leave while HR is not loaded, so the weekly sessions decide alone | HR (approved leave, published roster periods, shifts' `allowsOpd`) | Scheduling (slots, booking, reminders, the waitlist, stranded bookings); who is on duty: for task routing, no caller yet |
| `IDoctorDutyListener` — told inside HR's transaction, once saved, of each change to doctors' duty (a leave approved or an approved one cancelled, a roster period published or a published one changed), with the doctors and days | Scheduling (finds the bookings left outside duty under each doctor's lock, and tells their patients as for a leave) | HR |
| `IAntimicrobialStewardship` — the stewardship request of a ward order of a restricted antibiotic, and its withdrawal when the chart line stops; whether stewardship covers a medicine; whether a prescription line, or a restricted antibiotic for a patient (by approved request in force, or pending inside its first 24 hours), may be issued or charted as given; the request that covers a chart line | Clinical | Pharmacy (OP dispense, IP issue), Inpatient (ward orders, MAR) |
| `INotificationService` — patient/staff notifications (SMS, WhatsApp, e-mail, in-app) | Platform + Integrations | all |
| `IRealtimePublisher` — push events to SignalR groups | Platform | all |
| `IAuditLogger` — explicit PHI-access audit entries | Platform | all |

The "May depend on" column is what a module is allowed to reference, not what it does: each module's `.csproj` lists the
modules it actually references, often fewer (AI references only Patients; Pharmacy references Patients and SupplyChain,
not Clinical or HR: it reaches Clinical through `IAntimicrobialStewardship` and HR through `IRegistrationStanding`;
Scheduling references only Patients, and reaches HR's roster and leave through `IDoctorDutySource`).

Billing may reference any module below it, but it references only Patients, Scheduling and HR (HR for the deductor's TAN
and challans that the doctors' fee TDS shares with Form 24Q, and for PAN validation, in `DoctorTaxService`): it keeps its
own record of admissions from the integration events, and reads the verified coding through `IVerifiedCodingSource`
rather than from Clinical's tables.

### 4.1 Inside a module
```
HyFib.HealthCare360.Modules.<Name>/
  <Name>Module.cs            IModule: name, permissions, service registration, endpoint mapping, seeding
  <Name>Permissions.cs       permission constants + registry entries
  Domain/                    entities, enums, value objects, domain rules (no EF / HTTP types)
  Persistence/               IEntityTypeConfiguration<T> classes (schema = module name, snake_case)
  Features/<Feature>/        Endpoints + request/response records + validators + handler logic
  Services/                  module services shared by several features; contract implementations
  Seed/                      reference data seeders (idempotent)
```

---

## 5. Data architecture

* **One PostgreSQL database, one schema per module** (`patients`, `clinical`, `billing`, …), with a single `HospitalDbContext` composed from every module's configurations. Cross-module joins are possible for reporting, but only in the allowed dependency direction.
* **Identifiers:** time-ordered `Guid` v7 primary keys, which index well and are safe to generate on the client or server. An entity gets its `Id` when it is constructed, and `ModelConventions` tells EF Core the key is never generated, so a new child row added to a loaded aggregate (a claim's settlement, a shift's closing totals) is inserted rather than taken for an existing row. Human-facing numbers (UHID, bill no., accession no.) come from `platform.number_series`, which is allocated transactionally (gap-free, facility- and period-aware formats such as `NH-UH-2600123`).
* **Base types:** `Entity` (Id) → `AuditableEntity` (created/updated by/at UTC, soft delete, `Version` mapped to PostgreSQL `xmin` for optimistic concurrency; every edit sends back the version it loaded and gets 409 when it has moved on, REL-04: `.RequireVersion()` refuses an edit without one, `.FirstSaveCreates()` marks a record its first save creates, and an architecture test fails the build for a PUT or PATCH with neither). `IFacilityScoped` entities carry `FacilityId` and get a named EF Core global query filter.
* **Query filters:** soft delete (`soft_delete`) and facility (`facility`) are named query filters. EF Core applies `IgnoreQueryFilters` to the whole query, not to the source it is written on, so a lookup read without a filter inside a query (a removed account's name, another facility's department) takes that filter off every source of the query. `QueryFilterGuard`, an `IQueryExpressionInterceptor` on every `HospitalDbContext`, refuses such a query when EF compiles it, in every environment:
  * each source a query reads without a filter says so itself, on the source or around the whole query;
  * a lookup that must not lift the filter from the rest is read in a query of its own;
  * `NotRemoved()` keeps a source's removed rows out where another source of the same query reads its own.

  The guard sees the query's sources (`db.Set<T>()`, sub-queries and `IQueryable` variables included), not navigations.
* **Time:** all instants are `timestamptz` (UTC). Dates of birth and similar use `date`. The UI renders in the facility time zone (default `Asia/Kolkata`).
* **Money:** `numeric(18,2)` with `MidpointRounding.AwayFromZero`. Currency is a facility setting (INR).
* **Sensitive identifiers** (Aadhaar, ABHA, policy numbers): AES-256-GCM encrypted columns plus an HMAC-SHA256 blind index for exact-match search. Lists show masked values. A blind index comes from the current data key and moves with it after a rotation (`IsBlindIndexOf` names the encrypted column it is computed again from); searches look up every key's index (`BlindIndexes`). An Aadhaar number, encrypted like the others, is found by a `FixedBlindIndex` on the original key, since records made before HC360 kept the number have nothing to compute it again from (`AadhaarCustody`; SECURITY.md, "Aadhaar numbers").
* **Search:** `pg_trgm` GIN indexes on patient name/phone for fuzzy search, plus B-tree indexes on UHID and phone.
* **Audit:** `audit.audit_events` is append-only. A database trigger blocks UPDATE/DELETE. A background sealer computes a SHA-256 hash chain in sequence order, so any tampering is detectable (`/api/v1/admin/audit/verify`). Every server, as it starts, makes an audit trigger again only where it finds one missing, turned off or changed (`PlatformSql`, compared with `pg_get_triggerdef`, which locks no table for a trigger without a WHEN clause), so a node starting beside the others (SCAL-01) holds up none of their audit writes. Putting a trigger back waits at most 2 s for the lock (`lock_timeout`), and writes wait no longer behind it; start-up then stops, saying the audit trail is in use, rather than trying again.
* **Migrations:** EF Core migrations in `HyFib.HealthCare360.Server/Persistence/Migrations`. They are applied at start-up, after a verified backup of an existing database (`Backup:BeforeMigrations`, on by default); when that backup fails, the database is not changed. A database created by a pre-release build with EnsureCreated, which has no migration history, is adopted: whatever the first migration creates that it lacks and can be added safely is added, and the first migration is recorded as applied (`MigrationBaseline`). Otherwise start-up stops with the list of differences.
  * **Expand/contract.** A migration adds, and takes away nothing the previous release reads or writes, so that release still runs on the upgraded database: no table or column dropped or renamed, no schema or sequence dropped, no column narrowed (NOT NULL where NULL was allowed, shorter, another type), no default dropped from a required column, no required column added without a default. The code stops using the old in one release; a later release takes it away in a *contract* step, listed with its expand step and the reason in `MigrationPolicy.ContractSteps` (tests/HyFib.HealthCare360.ArchitectureTests), only once a published release (`MigrationPolicy.Releases`) carries the expand step. `MigrationPolicyTests` reads each migration's source (its `Up`, and the constants and helpers `Up` names; not `Down`) and fails the build on anything else; migrations up to `20261114110000_PatientPhoneVerification` came before the rule. A new value that the previous release cannot read in a column it reads (a new status) is a change of the same kind, which no test sees: its writing waits a release as well. Add a release to `MigrationPolicy.Releases` when it is tagged. A version stops on a database with migrations it does not know (a newer version applied them), unless `HealthCare360:Database:AcceptNewerMigrations` names every one of them: that is how the release just before is put back on the upgraded database, keeping what was entered since, with no restore (DEPLOYMENT.md, section 7, "Going back"; `NewerDatabaseTests`).
  * **Upgrades of populated databases.** `UpgradeTests` builds a database with the migrations, fills it with the seeders, steps it back with the newer migrations' own `Down` to the previous release's newest migration (ten back while none is published), and upgrades it as the server's start does: no row of a table the older schema had is lost, no number series goes back, the history holds every migration, EF Core reads every table, and the server answers on it. So every migration keeps a `Down` that runs on a populated database.

---

## 6. API conventions

* Base path `/api/v1/<module>/<resource>`, JSON (camelCase, enums as strings, ISO-8601 UTC).
* **Errors:** RFC 9457 Problem Details. Validation errors are `400` with an `errors` dictionary, then `401`/`403`/`404`, `409` (conflict/concurrency), `422` (business rule), `429` (rate limit).
* **Paging:** `?page=1&pageSize=25&search=&sort=field&desc=true` → `{ items, page, pageSize, totalCount }` (max page size 200).
* **Concurrency:** editable resources expose `version`. Updates send it back, and a mismatch returns `409` with the current state.
* **Idempotency:** the client sends an `Idempotency-Key` UUID for unsafe methods. The server replays stored responses for 24 h and returns `422` if the same key comes with a different payload. A retry never runs a request a second time, whatever became of the first attempt (DED-08):
  * A request with a key runs to its end even if the client goes: its `CancellationToken` is not cancelled by a disconnect. Its outcome is recorded before the answer is sent, so a client that went away as the answer was sent gets it on its retry.
  * A failure (an exception, or a 5xx answer) is not kept, so its retry runs again.
  * A retry while the first attempt still runs gets `409` `idempotency.in_progress` with `Retry-After: 2`; the client waits and asks again, up to 5 times.
  * A first attempt still marked as running after 2 minutes did not finish: the server stopped while it ran, and it may or may not have saved. It is marked abandoned, and every retry gets `409` `idempotency.outcome_unknown` ("check before trying again") until the record expires. An attempt that was only slow still records its outcome when it ends, and later retries get that.
  * The client keeps the key of a JSON write whose outcome is not known (a network failure or a timeout after its retries, or still in progress), in memory and in the tab's sessionStorage for 24 h, under a SHA-256 hash of the user, method, path and body. The same write sent again carries it; a definitive answer, an `outcome_unknown` answer and signing out forget it, while a refusal given before the store was asked (a locked screen, too many requests) keeps it. A screen's own key (`idempotencyKey`) wins, and a form upload gets a new key each time.
  * `IdempotencyTests` retries a registration with the same key and checks that the first answer comes back and no second patient is made, also when the answer was lost as it was sent and when the server stopped before recording the outcome. `IdempotencyMiddlewareTests` and `client.test.ts` cover the other cases.

  A request without a key is not held to this.
* **Authorisation:** every endpoint declares `.RequirePermission(Permissions.X)`. Anonymous endpoints are explicit (`AllowAnonymous`) and rate-limited.
* **OpenAPI:** `/openapi/v1.json`. There is an interactive reference at `/docs` (Scalar) when enabled.
* **FHIR:** `/fhir/r4/{resource}` read facade for interoperability (EHR-05); `/api/v1/abdm/bundles/*` exports one record
  as an ABDM FHIR document, a file staff download (EHR-08).
* **Realtime:** SignalR hub `/hubs/events` and `/hubs/telehealth` (WebRTC signalling).
  * Connections join `user:{id}` and `facility:{id}`.
  * Screens subscribe to module topics: `queue:{deptId}`, `patient:{id}`, `beds:{facilityId}`, `ward:{id}`,
    `lab:{facilityId}`, `pharmacy:{facilityId}`, `ot:{facilityId}`, `tele:{sessionId}`.
  * Each module registers a `RealtimeTopicPolicy` for its topics (permission, plus the facility or a record check).
    Topics without a policy cannot be followed.

---

## 7. Security architecture

```mermaid
sequenceDiagram
  participant D as HC360 Desktop (WebView2)
  participant S as HC360 Server
  D->>S: POST /api/v1/auth/login {username, password} (TLS, pinned cert)
  S-->>D: 200 {mfaRequired:true, challengeId} (if MFA enforced for role)
  D->>S: POST /api/v1/auth/mfa {challengeId, totp}
  S-->>D: 200 {accessToken (10 min, ES256 JWT)} + Set-Cookie hc360_rt (HttpOnly, Secure, SameSite=Strict, Path=/api/v1/auth)
  D->>S: GET /api/v1/... Authorization: Bearer <access>
  D->>S: POST /api/v1/auth/refresh (cookie + X-HC360-Client header)
  S-->>D: new access token + rotated refresh cookie (reuse ⇒ family revoked)
```

* **Identity:** local accounts (PBKDF2-SHA512 via ASP.NET Core Identity hasher). Password policy: at least 12 characters and a common-password deny list. Lockout uses exponential backoff. TOTP MFA can be enforced per role. The design leaves room for AD/Entra ID sign-in and fingerprint quick-unlock.
* **Tokens:** ES256-signed JWT access tokens (10 min) carrying user, facility, session and device IDs. **Permissions are resolved server-side** and cached, so revocation is immediate and tokens stay small. Refresh tokens are opaque, stored hashed, rotated on every use, and grouped by family for reuse detection. Sessions have a 12 h absolute limit. Start-up refuses settings beyond either ceiling (access tokens 15 min, sessions 12 h; SRS SEC-02).
* **Authorisation:** permission strings (`billing.op.create`, `clinical.notes.sign`, …) are declared by modules and grouped into seeded roles. Endpoints enforce them with a dynamic policy provider. Every query is facility-scoped by default.
* **Break-the-glass:** restricted-record access needs a reason and is time-boxed, flagged in the audit log and surfaced to the privacy officer.
* **Record history:** a record's *History* is read from the audit trail (`GET /api/v1/history/{type}/{id}`). The module
  that owns the record type declares it with an `IRecordHistorySource`: the read permissions, how to open the record by
  the rules its own screen uses (facility, restricted record), and its parts (a report's results, a bill's receipts)
  whose events are the record's history too. The platform adds the approvals asked for on the record, and discovers the
  sources as it does approval actions (see SECURITY.md, Audit).
* **Maker-checker:** a change that needs a second person is asked for through `IApprovals` (Platform). The request
  stores the change and its SHA-256 and the record's version; it waits in `/api/v1/approvals` for someone else who
  holds the kind's approving permission. On approval, the module that owns the record makes the change through its
  `IApprovalAction`, in the approval's transaction, and only on the record's version that was asked for. Modules
  declare their actions; the platform discovers them as it does seeders and handlers (see SECURITY.md, Maker-checker).
* **Transport:** TLS everywhere, including on the LAN, with HSTS. The Desktop shell pins the server certificate fingerprint captured at enrolment and blocks navigation outside the server origin.
* **At rest:** AES-GCM field encryption, an encrypted document store, and encrypted backups, each also uploaded, already encrypted, over https to an S3-compatible bucket in India where Object Lock keeps it from deletion (DEPLOYMENT.md §8). Data Protection keys are protected with machine DPAPI. The Server Node's disks are not encrypted: HC360 does not require BitLocker (SRS SEC-05), so whoever holds the disk can unlock those keys too, and the server's physical security takes its place (`docs/security/SECURITY.md`, "Disk encryption").
* **Web hardening:** strict CSP, `X-Content-Type-Options`, `Referrer-Policy`, `Permissions-Policy` (camera/microphone only for self), `frame-ancestors 'none'`, rate limiting, request size limits, and output encoding (React).
* **Logging hygiene:** every Serilog sink writes through `RedactingFormatter`, which masks the finished line with `SensitiveText` (phone, Aadhaar and ABHA numbers, e-mail and ABHA addresses, tokens and passwords, exception text included); provider error text is masked the same way before it is stored. Errors returned to clients are generic and carry a correlation ID.
* **Correlation IDs (OBS-04):** the web apps send `X-Correlation-Id` with every request (the same on each retry) and show the server's echo as the reference on errors. The server takes it, or makes one, before anything else runs, so the request log and the exception handler's entries carry it; it is stored on audit rows and outbox messages, and sent on the server's calls to outside services (`CorrelationIdForwardingHandler`), outbox sends included.
* See [../security/SECURITY.md](../security/SECURITY.md) for the threat model.

---

## 8. Desktop shell

`HyFib.HealthCare360.Desktop` is a small WPF application whose main surface is a WebView2 control.

1. **Start-up.** Single instance (a mutex plus a named pipe forwards `hc360://` deep links). Loads `%LocalAppData%\HyFib\HC360\desktop.json` (server URL, pinned fingerprint, device ID). The device secret is DPAPI-protected.
2. **Connect.** Uses the last server it set up. Setup finds servers through mDNS discovery and lists "This computer" when something listens on port 7360 locally (all-in-one; multicast does not always loop back to the sender), or takes a typed address. Shows a native connection screen with WiFi SSID/signal, discovered servers, manual address, and enrolment. The shell remembers the addresses the server answered on, newest first, with the others discovery found for it. When the staff app cannot load and three pinned checks in a row get no answer, it tries those, this computer (by name and `localhost`), and servers announcing the pinned CA over mDNS, once a minute, each over a connection pinned to the hospital CA with a trust of its own (a stranger at an old address is passed over rather than locking the window). The first where the server answers becomes the server, and the main window opens again on it (`ServerFallback`, SRS DED-03). Not when IT fixed the server in the machine policy, and not while the staff app is loaded.
3. **Host the UI.** Navigates to the server origin. The view accepts a server certificate only if it chains to the pinned hospital CA. WebView2 asks the shell only about certificates Windows rejects, so the shell also checks the connection with its own pinned client before it loads the staff app and every 10 seconds after; a certificate from any other CA, even one Windows trusts, unloads the staff app and locks the window until a check passes. Other origins open in the system browser after confirmation. A server page the staff app opens in a new window (the chart or the notes beside a video call) opens in a second HC360 window that shares the profile and follows the same rules, closes with the main window and when it locks; kiosks keep one window. Camera and microphone are granted only to the server origin.
4. **Native bridge.** JSON-RPC over `chrome.webview.postMessage`, with methods allow-listed:
   `device.info`, `device.enrol` (opens the shell's own window for a one-time enrolment code, and nothing else: the code and the secret it brings never pass through the page; refused on a kiosk), `network.status`, `printer.list`, `printer.getSetup` and `printer.saveSetup` (the workstation's printer for labels, wristbands, receipts and documents, or the IT policy's), `printer.choose` (the Windows print dialog, before there is a document), `printer.printHtml` (silent print to a named printer), `printer.printRaw` (ZPL, TSPL or ESC/POS); both print methods accept only printers installed on the workstation, `scanner.getSetup` and `scanner.saveSetup` (the workstation's serial barcode scanner, or the IT policy's), `speech.dictate` (offline Windows speech), `dsc.signPrescription` (a detached CMS signature of a prescription's canonical bytes with the doctor's DSC, chosen in the Windows certificate dialog from the "My" store; the token asks for its PIN), `fingerprint.status` and `fingerprint.capture` (a UIDAI-certified fingerprint reader through its RD service on `127.0.0.1`, ports 11100–11120; the capture comes back encrypted for UIDAI, for an Aadhaar identity check), `shell.openExternal`, `notifications.show`. Events pushed to the UI: `network.changed`, `scanner.scan`. Deep links reach the running window through the named pipe, not the bridge.
   Barcode scanners that work as keyboards need nothing. A scanner on a COM port is read by the shell, which hands each
   scan to the staff app to type into the focused field (`scanner.scan`). Serial lab analysers are relayed by the HC360
   lab agent (see §10), which keeps running when nobody is signed in.
5. **Kiosk mode.** `--kiosk --route=/display/queue` for queue display TVs and self check-in kiosks.

The UI detects the host (`window.chrome?.webview`) and degrades gracefully in a plain browser. For example, printing falls back to `window.print()`.

---

## 9. Web UI architecture (staff app)

* **Shell:** Fluent 2 layout (nav drawer grouped by domain, top bar with global patient search, facility switcher, connection pill, notifications, AI voice button, user menu), a command palette (Ctrl+K), keyboard shortcuts, theme (light/dark/high-contrast following Windows), and an idle lock screen that keeps the screens behind it as they were and unlocks with the PIN, the password or, where the hospital turns it on, Windows Hello (WebAuthn; SRS UX-11). Under the top bar, a banner says when the server cannot be reached, and another, which the user can hide, when the connection has stayed weak for 15 seconds (live updates off, or a WiFi signal under 40%) (DED-07).
* **Modules:** `src/modules/<module>/` contains `manifest.ts` (navigation entries, permissions, commands), `api.ts` (types + TanStack Query hooks), `components/` and `pages/`. Manifests are discovered with `import.meta.glob`, so adding a module needs no shared-file edits. Routes are file-based (`src/routes/_app/<area>/…`), which gives type-safe links.
* **Data:** TanStack Query (server cache, retries, refetch on reconnect), the `@hc360/core` API client (auth refresh, idempotency keys, backoff, Problem Details → form errors), SignalR for pushes. Minimal client state lives in Zustand (session, UI preferences, connection).
* **Forms:** React Hook Form + Zod schemas that mirror the server validators, with draft auto-save for long free-text forms.
* **Design system (`@hc360/ui`):** PageHeader, DataTable (server-side paging, sorting, row actions, keyboard navigation, skeleton/empty/error states), FormSection/FormGrid, typed field components, StatusBadge, KpiCard, PatientBanner, EntityDrawer, ConfirmDialog, Barcode/QR.
* **Printing (`@hc360/core`):** `printDocument` lays out a page (A4, A5, 80 mm, labels, wristbands), `letterheadHtml` puts the facility letterhead at its top, and both follow the print templates set in Hospital setup (pre-printed stationery, logo, closing note; HMS-04, UX-09). `printHtml` sends the page to this computer's printer for that kind of page inside HC360 Desktop, or to the print dialog in a browser. Documents patients receive are made on the server instead (ADR-012).
* **Accessibility (UX-10):** Fluent components (ARIA-complete), visible focus, a skip link, reduced-motion support, WCAG 2.2 AA contrast in all themes. axe-core checks the shared components, the staff shell, the main staff screens and the portal's main pages for WCAG 2.2 A/AA problems in the Vitest suites. Playwright checks the built apps' key screens in Chromium, in every theme, for what jsdom cannot measure: colour contrast, 24 px targets, and a visible, unobscured focus at every Tab stop (`pnpm test:a11y`, FRONTEND-GUIDE.md §6).

---

## 10. Integration architecture

Each integration is an **abstraction in Platform** (`ISmsSender`, `IWhatsAppSender`, `IPaymentGateway`, `IPosTerminal`, `IAttendanceTerminalClient`, `IAccountingExporter` (Tally), `IPacsClient`, `ILabelPrinterService`, `IIcdLookup`, `IAadhaarAuthenticator`). Lab analysers are the other way round: Diagnostics implements `IInstrumentResultSink` (results, host queries, orders to send) and asks for orders through the `lab.analyser.order` outbox message, and the analyser gateway in Integrations calls it. The DICOM modality worklist server likewise reads the studies to be done through `IModalityWorklistSource`, which Diagnostics implements. Biometric attendance terminals that can push send their punches to HR directly over the ZKTeco/eSSL ADMS protocol (INT-BIO); those that cannot are read by HR through `IAttendanceTerminalClient` (ZKTeco protocol on TCP 4370). A patient's identity is checked with their Aadhaar fingerprint through `IAadhaarAuthenticator`: HC360 Desktop captures it from the workstation's UIDAI-certified reader (RD service), already encrypted for UIDAI, and the server sends it to UIDAI under the hospital's AUA licence (Auth API 2.5, also INT-BIO). Each has one or more **providers** in `Integrations` (for example `Msg91SmsSender`, `TwilioSmsSender`, `SimulatorSmsSender`), selected per facility in configuration. Outbound calls go through the outbox dispatcher. Inbound calls (webhooks, analyser messages, device pushes) are authenticated (HMAC signatures, per-device keys, IP allow-lists) and logged to the platform's `integration_logs` with PHI masked.

**Lab analysers (INT-LAB).** The analyser protocols (HL7 v2 over MLLP, ASTM E1381/E1394) always run on the server, in the Integrations module. A network analyser connects to a port the gateway listens on. A serial analyser is cabled to a lab PC that runs the **HC360 lab agent** (`src/agent`, a Windows service separate from HC360 Desktop, enrolled as a device of kind `LabAgent`). The agent relays the COM port's bytes over a WebSocket (`/api/v1/integrations/lab/agent/relay/{code}`) that trusts only the pinned hospital CA, and never answers the analyser itself, so acknowledgements, host queries and orders behave the same on both transports. Orders for bidirectional analysers wait in `integrations.lab_order_downloads` until the analyser is connected. See [integrations.md](../modules/integrations.md#laboratory-analysers-int-lab).

**Patient notifications and WhatsApp STOP.** Modules queue patient and staff messages with `INotificationService.Queue(templateKey, recipient, values, channels)`. Each channel gets a `platform.notification_logs` row and an outbox message (`notify.sms`, `notify.whatsapp`, `notify.email`); the outbox handler renders the template and calls the channel's sender. A number that replied **STOP** to the hospital's WhatsApp number has a row in `platform.whatsapp_opt_outs` (one per E.164 number, for the whole group, kept by the `WhatsAppOptOutChanged` integration event that Integrations raises once per new reply; see [integrations.md](../modules/integrations.md#stop-and-start-replies)). Before every WhatsApp send, the `notify.whatsapp` handler checks it: a non-essential message to an opted-out number is not sent, and its log is marked **`Suppressed`** with the reason, instead of failing and retrying. The check runs at delivery time, so messages queued earlier stop too, whichever module queued them. `WhatsAppOptOutPolicy` classifies templates: only messages that must reach the person for security are essential (today `auth.otp`, the portal sign-in code); everything else stops on WhatsApp, including a video consultation's join link, because the patient still has SMS, e-mail and the portal. Template keys that are not listed (module or administrator templates) are non-essential, and a unit test fails when a built-in template is added to `DefaultNotificationTemplates` without a classification. **START** lifts the opt-out. SMS and e-mail are never affected by a WhatsApp reply. A template whose every version that fits a message is "Not in use" stops that message on that channel (`TemplateSwitch`: the log is marked **`Skipped`**, nothing is retried, and no PDF is made), so the hospital switches WhatsApp on message by message as Meta approves each template; sign-in codes always go. Patients are written to in their record's preferred language (`NotificationRecipient.Patient`), with that language's template when the hospital has one.

**Documents and PDFs (ADR-012).** Documents that leave the hospital (reports, the health check-up report, prescriptions, discharge summaries, A4 bills, MIS reports) are laid out on the server: each module builds a `PrintableDocument` from its own data with the encoding `Html` builder in `Platform/Documents`, with the letterhead, logo, signatures and QR codes from `DocumentAssets`. The staff app prints that HTML (`GET …/document`), and `IPdfRenderer` turns the same HTML into the PDF (`GET …/pdf`, portal downloads, MIS export). Its implementation, `EdgePdfRenderer` in Integrations, drives headless Microsoft Edge over a private pipe with scripts and network access off. A message can carry a document: `INotificationService.Queue(…, document: new NotificationDocument(kind, id))`, and the module's `INotificationDocumentSource` for that kind makes the PDF when the message is sent. E-mail attaches it; WhatsApp sends it in the template's document header when the template is marked as having one.

**Text for patients in their language (PP-06).** The text the server writes for patients is in English or Hindi, from
one catalogue per language (`Platform/Localization/Resources/patient-texts-{en,hi}.json`, `PatientTexts`; another
language is one more file). `RequestLanguageMiddleware` picks the language of a patient-facing request (portal, public
and OTP endpoints, the portal app, a patient's sign-in): the language chosen in the portal (`X-HC360-Language`, sent
with every portal call), else the preferred language on the signed-in patient's record, else Accept-Language, else
English. `ProblemLocalization` then writes that request's Problem
Details title, detail and field messages in it, matched on their English text, and keeps the machine `code`. Documents
take a `DocumentText` (their labels in one language): the portal's PDFs use the request's language, the copies sent
in messages the record's preference, the staff app English; the prescription is English with the patient's Tamil, or
Hindi for everyone else (ERX-04). A document with Devanagari or Tamil text in it embeds Noto Sans Devanagari or Noto
Sans Tamil (`DocumentFonts`), and the browser shapes it. Staff
answers are not touched.

---

## 11. Scaling path

1. **Single node** (default): API + jobs + gateway in one process, PostgreSQL on the same machine.
   * **Warm standby (optional, DED-20):** a second Server Node keeps a read-only copy of the database through PostgreSQL physical streaming replication, over TLS (`sslmode=verify-ca` against the primary's own certificate), as `hc360_replicator`, which pg_hba.conf and the firewall take from the standby's address alone. A replication slot keeps the WAL the standby still needs, up to `max_slot_wal_keep_size`. HC360 is installed there with its service disabled, and refuses to start on a database in recovery. Failover is manual: fence the old primary, promote the standby, put the data keys and documents back from the latest backup (they are not in the database), start HC360. The DSC trust folder (the CCA India roots, ERX-04) is in neither the database nor the backups: IT copies it to the standby at set-up, and System health warns while it is empty and DSC signing is on (Clinical adds that warning through Platform's `IHealthWarningSource`). The hospital CA is exported once with a password and imported on the standby (`certificates export-ca/import-ca`), so the standby issues itself a certificate workstations trust, and HC360 Desktop finds it by the CA it announces over mDNS (`ServerFallback`). Optional WAL archiving (`archive_timeout` 15 min) gives a recovery point within 15 minutes for point-in-time recovery (REL-02). System health warns from the slot and `pg_stat_archiver`, which the server's own account may read. Scripts: `deploy/windows/Enable-HC360Replication.ps1`, `New-HC360Standby.ps1`; runbook: [DEPLOYMENT.md §9](../deployment/DEPLOYMENT.md#9-warm-standby-and-failover-optional).
2. **Split roles (SCAL-05):** the same binary runs with `--role all|api|worker` (the setting `HealthCare360:Role`; the switch wins over the settings file, and an unknown role stops start-up). `api` serves the API, hubs and apps and runs no background jobs (outbox, audit sealing, partition upkeep, idempotency and cluster-store clean-up, backups, Wi-Fi monitor, analyser and worklist listeners). `worker` runs those jobs, maps no API endpoints, hubs, apps or API reference, and answers only `/health/live` and `/health/ready`; it does not advertise itself over mDNS. Run exactly one node that runs jobs (`all` or `worker`): nightly backups are not coordinated between nodes. There is no separate gateway role; integrations run in whichever node handles the request or the outbox.
3. **Several API nodes (SCAL-01, SCAL-02):** stateless API nodes behind a reverse proxy (IIS ARR, YARP or nginx), one worker, one database. Runbook: [DEPLOYMENT.md §10](../deployment/DEPLOYMENT.md#10-several-servers-behind-a-reverse-proxy-optional).
   * **Nothing per user lives in one node's memory.** Sessions, MFA challenges, one-time codes and lockouts were in the database already; break-the-glass grants (`patients.break_glass_grants`) moved there from the memory cache; a new backup recovery key waiting to be typed back is in the shared keys folder (`keys/backup-recovery.pending`, wrapped by the shared Data Protection ring, made and confirmed under the key advisory lock), so the confirmation may reach any node. Caches kept for speed (permissions 2 min, session state 30 s, settings 1 min) are expired on every node at once through PostgreSQL `LISTEN/NOTIFY` on channel `hc360_cache` (`IClusterSignals`, `IClusterCache`): a change publishes its topic and key once it is committed (published earlier, another node could re-read and cache the old row with nothing to expire it again), each node expires its entry, and a read that overlapped a change is not cached. Each node pings itself on the channel every 15 s; a node that has not heard itself for 45 s (database away, or PgBouncer in transaction mode, which drops notifications: point `ConnectionStrings:Signals` at PostgreSQL) bypasses the caches until it hears again, and expires everything when it does.
   * **Shared short-lived state: `IClusterStore`** (`Platform/Persistence/ClusterStore.cs`, table `platform.cluster_entries`). For what must hold whichever node answers: `TryAddAsync(key, lifetime)` adds a key once (true for exactly one caller on any node until it expires: spending a one-time token or a solved challenge), `IncrementAsync(key, window)` counts atomically in a fixed window (attempt counters, per-address limits) and returns the count and the window's end, `IncrementUntilQuietAsync(key, quiet)` counts until a quiet spell (each count moves the end on: failure counts), `GetCountAsync` and `RemoveAsync`. Each call is one `INSERT … ON CONFLICT` statement on a connection of its own, outside the caller's transaction; keys are the caller's, prefixed by purpose, at most 200 characters, with hashes instead of personal identifiers; the worker deletes expired rows every 10 minutes. The per-address limits on sign-in (10 a minute) and one-time codes (5 in 15 minutes) count there on a node of several (`ClusterRateLimits`, `RequireAddressRateLimit`), as well as in ASP.NET Core's in-memory limiter; the other rate limits (public, device, per user) stay per node. The portal's anti-automation (SEC-06) keeps its spent challenges (`pow:spent:`), failure counts (`pow:fail:`, keyed hashes of addresses and numbers) and audit throttle (`pow:audited:`) there on a node of several, so a challenge is spent once and failures count for the hospital; past the count that asks for the most work, a node writes a failure once a minute, so a flood of refusals is not a flood of statements. A single Server Node keeps the same entries in `MemoryClusterStore`, the same contract in memory (ScaleOutTests runs one script against both and compares the answers). It is PostgreSQL rather than Redis on purpose: every node already has the database, and these checks must not fail open when the optional Redis is away.
   * **Analyser and worklist status:** each node keeps its part in memory (`LabGatewayState`: the worker's network listeners, the relays and heartbeats of the lab agents an API node took; `ModalityWorklistState`: the worker's modality worklist server) and writes it to `integrations.lab_gateway_nodes` within seconds of a change and every minute, with a three-minute life by the database's clock, so that nodes whose clocks differ agree on it (`LabStatusSharing`); Lab setup and the integrations dashboard read every node's (`LabStatusBoard`) and show one status per analyser: a relay's or its agent's state over the gateway's, the latest of two that say as much, and every node's counts; and the worklist server's. The worklist's test on an API node reports what the worker shares of its worklist server, failed, not started or listening, since only the worker can send it the test echo (`ModalityWorklistSelfTest`), and that the worker is not reporting when `platform.server_nodes` has no reporting node that runs the jobs.
   * **System health:** an API node answers it, a different one from one request to the next, and the worker answers no requests, so each node writes what it reports of its own machine (the computer, network, data drive, certificate, power, and the warnings about them) to `platform.server_nodes` every minute (`ServerNodeSharing`, `ServerNodeBoard`), and removes it as it stops. The report's `servers` lists every node, the worker first, with when each last reported by the database's clock; a node silent for three minutes is shown as not reporting (critically for the worker), and a warning says when no node runs the jobs, or when more than one that reports does. A node's row is keyed by an id kept in its own data folder (`config/server-node-id.txt`) with the name of the machine it was made on, not by its process, so a node that starts again after a power cut writes over its own row instead of showing twice for a day; a data folder copied to another machine (a cloned machine) makes an id of its own there, two nodes on one machine, each with its data folder, keep one each, and a machine renamed starts a new row. Warnings about one machine name it (`HealthWarning.Server`); the database, backups, messages, integrations and keys are the hospital's. A single Server Node writes nothing and reports itself as before.
   * **Keys:** the keys (data encryption keys, token signing key, backup recovery key) and the stored documents live in `HealthCare360:Cluster:SharedDirectory` (a file share), and the Data Protection key ring that wraps the keys is there too, protected with a certificate every node holds (`KeyCertificateThumbprint` or `KeyCertificatePath`) instead of machine DPAPI. The ring is deliberately not in the database, so a database copy (backup, replica, standby) opens nothing without the share. Each node keeps its own TLS certificate and hospital CA under its own ring. A rotation on one node is picked up by the others within 10 s, at once for a token or value naming a key they do not know yet (a node notes how the key files looked before it reads them, so a rotation landing mid-read shows as a change at its next look); key changes take a PostgreSQL advisory lock. A node with its own data key refuses to start on a share without one. `/health/ready` checks the share.
   * **Real time:** with `ConnectionStrings:Redis`, SignalR uses the StackExchange.Redis backplane (channel prefix `hc360`), so an event raised on any node, the worker included, reaches clients on every other. Redis away does not stop a node: it connects in the background, `/health/ready` reports the backplane *Degraded* (still 200), and an event that cannot be sent is logged without failing the change that raised it (REL-03). But until Redis is back no client gets real-time updates, whichever node it is connected to (every event goes through Redis, to the clients of the node that raised it too), and a hub connection opened meanwhile is refused. A screen connected before stays connected throughout (its connection is to its node, not to Redis), so it neither reconnects nor refetches by itself: once one of a node's backplane connections is back after it failed, or is first handed over after Redis could not be reached, the node sends `resync` to every screen connected to it, on every hub, directly (it knows them by a hub filter), and tells the other nodes on a Redis channel to do the same for theirs, since the events it could not send were lost to their screens too and they may have been back first (`RealtimeResync`, watching what `RedisBackplaneConnections` hands over; requests within a second are sent once). The apps subscribe to their topics again and then refetch on `resync`, as after a reconnect, spread over three seconds; a telehealth call reads its consultation again (`Refresh`), which puts the connection back in its groups, instead of joining again. Subscribing again matters for a topic subscribed to while Redis was away: a node's first connection to join a group subscribes the node to the group's channel, which then fails, but SignalR has counted the connection in the group already and takes every later join as done, so the hubs undo a join that fails (`RealtimeGroups.JoinAsync`) and the join on `resync` joins. The backplane is handed its connection only once Redis answers (`RedisBackplaneConnections`): it subscribes to what the nodes share only once, so a node first used while Redis is down shares everything once Redis is back. The proxy keeps a client on one node for `/hubs/` (negotiate and connect must meet), and passes WebSockets.
   * **Client address:** behind the proxy, `X-Forwarded-For` and `X-Forwarded-Proto` are honoured only from `HealthCare360:Network:KnownProxies`/`KnownNetworks` (`ReverseProxy`), so rate limits, the audit trail and address allow-lists see the real client and nobody else can claim an address. Off when no proxy is named. Per-address limits and the proof of work count by `ClientAddresses`: an IPv6 address from outside the hospital by its /64 (a client holds the whole prefix), an IPv4 address carried in IPv6 as that address, and the hospital's own network (link-local, unique local, the server's own /64s, `Network:LocalNetworks`) address by address.
4. **Database:** PgBouncer, a read replica for MIS/BI (`ConnectionStrings:Analytics`, or the older `Reporting`, SCAL-03): every report, KPI and report look-up runs there through `ReportingDbContextFactory.RunAsync`, and on the primary when the replica cannot be reached or goes away during the read (not for a query error, nor for a query that runs past its time on the replica), labelled "Live database (reporting replica unavailable)" and not cached. **Monthly partitions (SCAL-04)** of `audit.audit_events` (`occurred_at`), `virtualcare.rpm_readings` (`measured_at`), `platform.notification_logs` and `integrations.integration_logs` (`created_at`): declarative range partitions per UTC month, named `<table>_YYYY_MM`, plus `<table>_default`. PostgreSQL wants the partition key in every primary key and unique index and allows no foreign key into a partitioned table, so the primary keys are `(id, <time>)`, in EF Core's model too, so every UPDATE it writes names the row's month and PostgreSQL reads that one partition (by the id alone it looks in every month's: with ten years of months the audit sealer took 2.3 to 2.7 s per 500 events, and takes 0.4 to 0.6 s with the time; `PartitionMaintenanceTests` checks the plan). Nothing references these rows by foreign key: campaign recipients and RPM alerts keep the id without one; `rpm_readings`' unique `(enrollment_id, type, measured_at)` already includes it, and the audit chain position is indexed but not unique; its uniqueness is enforced by the advisory lock the sealer takes and by the deferred chain-link trigger, which refuses a position already taken. That trigger looks the position up in every month's partition, twice per sealed event (some 0.8 ms each with ten years of months), which bounds sealing at about 1,000 events a second, far above a hospital's audit rate; the sealer reads the end of the chain only when something waits to be sealed. The migration `PartitionHighVolumeTables` rebuilds each table in one transaction (copy, count check, swap, indexes, foreign keys and triggers from the old table's own definitions, identity sequence carried over) and `Down` reverses it. The worker's `PartitionMaintenance` keeps partitions `HealthCare360:Partitions:MonthsAhead` (3) ahead, moves rows that waited in the default partition into a new month (detach, copy, attach, so the audit trail sees no UPDATE or DELETE), months gone by without a partition included (as far back as the migration went, 15 years), and gives each audit partition its TRUNCATE trigger. Making a partition locks its table ACCESS EXCLUSIVE until the month is made, its rows moved included, and inserts queue behind a lock request that waits, so each month has a transaction of its own with `lock_timeout` 2 s: a table something holds for long (a pg_dump, a report with its transaction open) is left to the next pass, six hours later and still months ahead, and an insert waits for one month's rows to move at most, not for a backlog of months (six months of a million messages each held inserts for 37 s in one transaction). A pass makes a table's months gone by first, oldest first, and spends at most a minute on them (`TableBudget`, at least one month), leaving the rest to the next pass; then it makes this month and the months ahead, whatever happened to those and whatever the time, so new rows do not go to the default partition while a backlog waits. That order holds inserts least: making any month holds the table while PostgreSQL reads the whole default partition (some 0.1 s a million rows there; moving a month's rows out holds it some 7 s a million), so each month gone by moved first leaves the months after it less to read, and one that fails leaves as much in either order. A month that fails for any other reason is logged and left to the next pass, which goes on with the table's other months and the other tables. The exception is a month gone by whose rows run out of time as they move (the 60 s command timeout, every insert into the table waiting all that while): it is not tried again while the server runs (`TimedOutPartitionMoves`), and its rows stay in the default partition, kept and read as before; the log says so, and that a restart at a quiet hour tries it once more. It never drops a partition: deleting stays with the Privacy module's `RetentionService` (legal minimums, medical records to review, an audited run), whose deletes by `created_at` the partitions keep to the months concerned. `PartitionMigrationTests` proves the migration keeps every row (count and md5 of every row in id order), routes rows by month and reverses cleanly.
5. **Multi-hospital:** facilities share the database with row-level facility scoping, or run one database per region. Modules can be extracted as services because they talk only through contracts and events.

---

## 12. Quality gates

* CI (`.github/workflows/ci.yml`) runs on every pull request and on main, and a pull request cannot merge until its two required checks pass, *Server and desktop (.NET)* and *Web apps (TypeScript)*. Each is a job that passes only when every job behind it passed; those run side by side, so a pull request's checks take about as long as the slowest of them (some 20 minutes) rather than the sum (an hour in December 2026):
  * **.NET:** the C# formatting check (`dotnet format whitespace`, from `.editorconfig`); restore, whose NuGet audit fails on any known-vulnerable package, direct or transitive; `dotnet build` with warnings as errors and every security analyzer rule on; `dotnet test` of every test project (unit, module and architecture) but the end-to-end journeys, and the deploy checks. The end-to-end journeys run in six parts on runners of their own (job `journeys`), each part a share of the test classes (`.github/scripts/journey_shards.py`), balanced by how long each class took in main's last passing run (job `journey-times`; in name order when no times can be had); the required check also checks that every class ran, in exactly one part, and shows each part's time in the run's summary.
  * **Web:** a gitleaks secret scan of every commit in the change's history, `pnpm audit`, the Prettier check (`pnpm format:check`), `pnpm typecheck`, `pnpm lint`, `pnpm test`, `pnpm build`. The staff app's unit tests run in four parts on runners of their own (job `staff-tests`, `vitest run --shard`).
  * **Accessibility in a browser (SRS UX-10):** `pnpm test:a11y` on Ubuntu with Playwright's Chromium: the key screens of the staff app, the portal and the executive dashboard, built and with canned data, in the light, dark and high-contrast themes, checked with axe-core (every WCAG 2.2 A/AA rule, contrast and target size included) and a walk with Tab. A failure keeps the HTML report, with screenshots and traces, as a build artifact.
* **CodeQL** code scanning analyses the C# apps, the web apps and the workflows on every pull request, on main and weekly.
* The daily **Security audit** workflow runs both package audits on main and scans every branch and tag for secrets in the commits main does not hold, and Dependabot proposes updates every week. `docs/security/SECURITY.md` ("Dependencies, secrets and code scanning") explains how an advisory is accepted and how a finding is handled.
* Every module ships domain unit tests for its rules (for example billing totals, bed state machine, Westgard rules, FEFO batch selection) and integration tests for its main workflow.
* **End-to-end journeys (SRS §9)** run in `HyFib.HealthCare360.IntegrationTests`.
  * They host the real server composition (`ServerComposition`: every module, the middleware, authorization and endpoints) on an in-memory test server.
  * The database is a new PostgreSQL database, built by the real migrations and seeded with the demonstration data and staff accounts.
  * Each journey signs in as the role that does each step: front office, doctor, lab, pharmacist, billing, nurse. The demonstration data has no pathologist, so the test host has the hospital administrator create that account through the admin API the first time a journey needs it.
  * `OutpatientJourneyTests`: register → appointment → consult → lab → pharmacy → bill.
  * `InpatientJourneyTests`: admit (with insurance and a pre-authorisation) → bed and transfer → charges → discharge bill → insurance claim and settlement.
  * `TeleconsultationJourneyTests`: video booking → join link → call and telehealth visit → e-prescription, which reaches the patient once on WhatsApp and once by SMS.
  * `MidnightInIndiaTests`: what the hospital keys to its day turns at midnight in India, crossed from 23:59:30 to 00:00:30 IST (still the day before in UTC) on a server of their own whose clock they set (`TestClock`, only forward): a night's bed and nursing charge, a department's queue tokens and today's queue, and New Year's Eve's last and the new year's first OP bill, numbered and printed by the calendar in India. The other journeys, on the real clock, start none near midnight in India (`AwayFromMidnightInIndiaAttribute`).
  * CI runs them in parts, each on its runner's own PostgreSQL. Locally they use Docker or `HC360_TEST_DATABASE` (see the README).
