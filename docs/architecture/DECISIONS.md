# Architecture Decision Log

Each entry records a decision, its context, and the consequences. New decisions are appended; superseded ones are marked, never deleted.

---

## ADR-001 — Client-server on a dedicated WiFi-connected Windows machine
**Status:** Accepted (SRS rev 2.0)
**Context:** Nana Hospitals wants HC360 as a Windows application running on a dedicated machine that connects to the hospital WiFi. Workstations across departments must share one consistent dataset in real time.
**Decision:** A dedicated *Server Node* runs HC360 Server and PostgreSQL as Windows services. Workstations run *HC360 Desktop*, which connects to the Server Node over TLS on the WiFi LAN and finds it through mDNS. An all-in-one install (both on one machine) is supported.
**Consequences:** Operations stay on-premises and keep working through internet outages. The WiFi link becomes a critical dependency, which is mitigated by idempotent retries, auto-reconnect, draft auto-save, link monitoring and a recommended Ethernet fallback.

## ADR-002 — .NET 10 modular monolith for the server
**Status:** Accepted
**Context:** About 40 functional modules must share patient, visit and billing data transactionally, be maintainable by one team, and still be able to scale.
**Decision:** One ASP.NET Core 10 host composed of module projects with enforced layering. It uses Minimal APIs, a single EF Core `HospitalDbContext` with one schema per module, and contracts in Platform for upward calls.
**Consequences:** Transactions are simple and deployment is a single binary. Boundaries are enforced by project references and architecture tests. Modules can be split out later.

## ADR-003 — WebView2 hybrid desktop shell (WPF) instead of pure XAML UI or Electron
**Status:** Accepted
**Context:** The UI must be best-in-class and Windows-native in look, and also reachable from tablets and the patient portal. Hardware access (printers, scanners, biometrics, serial analysers) is required.
**Decision:** A thin .NET 10 WPF shell hosts WebView2, which renders the React + Fluent UI v9 application served by the Server Node. A JSON-RPC bridge exposes allow-listed native capabilities. This is the architecture used by the new Microsoft Teams and Outlook.
**Consequences:** There is one UI code base for desktop, tablets and portal, and server upgrades update every workstation instantly. The Evergreen WebView2 runtime is present on Windows 11. The installer footprint is small compared with Electron, and native device access stays in C#.

## ADR-004 — PostgreSQL 17
**Status:** Accepted
**Context:** A reliable RDBMS is needed with no per-core licence cost on a single Windows machine, and it must scale to millions of records.
**Decision:** PostgreSQL 17 running as a Windows service, using `pg_trgm` for fuzzy search, `xmin` for optimistic concurrency and partitioning for high-volume tables.
**Consequences:** No licence cost, strong JSON and full-text search, and streaming replication for a warm standby. SQL Server would need Standard edition for databases above 10 GB.
**Amended (October 2026):** partitioning was decided but not built: the audit, RPM-reading and message tables are plain tables (SCAL-04, see [TRACEABILITY.md](../requirements/TRACEABILITY.md)). PostgreSQL's declarative partitioning remains the plan when their volume calls for it.
**Amended again (October 2026):** built (SCAL-04, ADR-013): the four tables are declarative range partitions, one per UTC month.

## ADR-005 — Private hospital CA with certificate pinning on the LAN
**Status:** Accepted
**Context:** Traffic crosses shared WiFi. Public certificates need a public DNS name and internet access.
**Decision:** On first start the server creates a private CA and a server certificate (SANs: host, host.local, IPs). The Desktop pins the SHA-256 fingerprint during enrolment. Browsers or tablets install the CA from `/api/v1/system/ca-certificate`. An administrator may supply a corporate or public certificate instead.
**Consequences:** Encryption and server authentication work with no internet dependency. The server certificate renews itself 30 days before it expires. The CA, valid for ten years, never renews itself, and System health warns a year ahead (critical in the last 90 days). In its last year it is rolled over in two steps. `certificates prepare-ca` makes the next CA, of the same name with a new key, for which the current CA signs a self-issued certificate (RFC 4210 4.4, as Windows certificate services renew a CA with a new key; self-issued, so the CA's path length of 0 holds); the server keeps serving with the current CA and hands both out. HC360 Desktop and the lab agent hold the next CA as a second pin, over the connection pinned to the current CA and only on its signature on the next key, and report the CAs they hold in their heartbeats, so System health names each one that does not hold it. `certificates switch-ca` is refused while any device seen in the last 30 days does not; it then makes the next CA the server's, and devices keep the CA it replaced as a second pin until it expires. The server only ever sends its own certificate: Windows' TLS (Schannel) sends with it only a chain it builds from the Server Node's stores to a root the Server Node trusts, and in testing never sent the self-issued certificate at all, so the design depends on nothing it would send, and puts nothing in the Server Node's stores. A CA whose key may have been seen is replaced instead (`certificates new-ca`), which means setting each device up again: whoever holds the old key could sign a successor of their own. [CA-ROLLOVER.md](../deployment/CA-ROLLOVER.md) is the procedure, and `certificates probe` checks the served certificate from another machine. Tablets and browsers cannot say which CAs they hold, so the switch cannot wait for them: IT gives them the next CA before it.

## ADR-006 — Access tokens + rotating refresh cookies, server-side permissions
**Status:** Accepted
**Decision:** 10-minute ES256 JWT access tokens are held in memory, and refresh tokens are `HttpOnly; Secure; SameSite=Strict` cookies scoped to `/api/v1/auth`, rotated with reuse detection. Permissions are resolved per request from a cache instead of being embedded in the token.
**Consequences:** Revocation is immediate, XSS cannot read refresh tokens, and CSRF is mitigated by SameSite plus a required custom header on refresh.

## ADR-007 — Idempotency keys for all unsafe requests
**Status:** Accepted
**Context:** On WiFi, a request may succeed on the server while the response is lost, and the client then retries.
**Decision:** Every unsafe request carries `Idempotency-Key`. The server persists a key → response snapshot for 24 h and replays it on retry.
**Consequences:** Retries never duplicate bills, payments, dispenses or orders. It costs one small table and a filter.
**Amended (November 2026):** a retry never runs a request a second time, whatever became of the first attempt. The first attempt runs to its end even if the client goes and its outcome is recorded before the answer is sent; one that never finished (the server stopped while it ran) is answered 409 `idempotency.outcome_unknown`, telling the user to check, instead of being run again. The apps keep the key of a write whose outcome is not known, so the user pressing Save again sends the same key.

## ADR-008 — Transactional outbox for integrations
**Status:** Accepted
**Decision:** Modules write integration messages (SMS, WhatsApp, Tally postings, webhook calls) to `platform.outbox_messages` in the same transaction as the business change. A dispatcher delivers them with exponential backoff and a dead-letter state.
**Consequences:** Messages survive internet outages and are delivered at least once. Providers must handle duplicates, which is done with a message ID passed as the provider reference.

## ADR-009 — No commercial-licence runtime dependencies
**Status:** Accepted
**Context:** MediatR, AutoMapper and MassTransit moved to commercial licences, and QuestPDF needs a paid licence above $1M revenue.
**Decision:** Use plain Minimal API handlers and hand-written mapping. PDFs are rendered from HTML: WebView2 `PrintToPdf` on the Desktop, and headless Microsoft Edge (installed on every Windows machine) on the server.
**Consequences:** No licence exposure for the hospital, at the cost of slightly more explicit code.

## ADR-010 — Hash-chained, append-only audit log
**Status:** Accepted
**Decision:** Audit rows are inserted without locks, and a sealer job computes a SHA-256 chain in sequence order. A database trigger forbids UPDATE (except sealing a null hash) and DELETE. Each sealed row also carries an HMAC of its hash under a key kept outside the database (escrowed in backups), and the chain's end is anchored, at most hourly, in an append-only file outside the database and in the server log.
**Consequences:** It is tamper-evident without serialising business transactions. Verification is available on demand. Whoever can write the database cannot compute new seals over changed rows, and a chain cut short or made again no longer matches the anchors. An export of the chain can be checked by an auditor without the database (`audit verify-export`). A database restored from a backup older than the latest anchor fails verification: the records after the backup are gone, which is what it should say.

## ADR-015 — The audit trail is kept permanently, unless super administrators set 8 years at the least
**Status:** Accepted (the hospital's decision, 6 November 2026; the period and the purge, 7 November 2026)
**Context:** SRS SEC-04 asked for the audit trail to be kept 10 years. The hospital chose to keep it permanently, and to say so in what patients are told about their data. It then asked for the option of a period, set by the super administrators, and found 8 years acceptable. The audit trail also records changes to bills and payments, and books of account with their audit trail are kept 8 years (Companies Act 2013 s.128(5), Companies (Accounts) Rules 2014 r.3(1)), as the retention schedule keeps bills and payments; the DPDP Rules' year of logs is less.
**Decision:** The audit trail is kept permanently by default. Holders of `admin.system.manage` (by default only the Super Administrator) may set a period of whole years, never fewer than 8 and at most 99, or set it back to permanently: one asks with a reason, another approves (approval `audit.retention`), and the request says the period in force, the one asked for, and the earliest month a purge could then remove. Nobody changes it otherwise: the retention schedule's own editing and the settings API refuse its setting (`privacy.retention.audit`). A period removes nothing by itself. Old months are removed only by a purge, asked for by one holder of `admin.system.manage` and approved by another (approval `audit.purge`): whole monthly partitions entirely before the cut-off month (today less the period, rounded down to the month), only while a period is set, never the default partition, and only when every record in them is sealed and their chain positions are the start of the chain (each before every position kept). The request records the months, the records, the first and last positions and the hash at the last; the approval is refused if any of that changed. Approved, in one transaction: the records are exported in the auditor's format (`hc360-audit-export/1`) to the audit archive outside the database (`audit/archive`, or `HealthCare360:Audit:ArchiveDirectory`) and the file is checked as an auditor would; a purge record (`audit.audit_purges`, append-only) of the boundary position and hash, the months, the records, the export's name and SHA-256, who asked and who approved, is sealed with the audit seal key, and an anchor of the boundary is appended to the anchor file; the partitions are detached and dropped (the only partitions ever dropped); and `audit.purged` is audited as critical. The data summary (staff app and patient portal, in English, Hindi and Tamil) and the answer to an erasure request say that the record access log is kept permanently, or for the years set, and never edited. An erasure request is not held back by it: the audit trail is never erased by a request, so the request keeps the medical records, bills and message log until their own periods end.
**Consequences:** While permanent, the audit table grows without end; its monthly partitions and indexes keep the recent months fast. After a purge, verification starts from the latest purge record, at the position after its boundary and linked to its hash, once the record's seal and its anchor outside the database are checked: rows removed behind a made-up purge record fail it. The removed months are then only in the export, which the hospital keeps (and copies off the server) for as long as an auditor may ask for them; an auditor checks it with `audit verify-export`.

## ADR-011 — AI assistant is provider-pluggable, off by default, human-in-the-loop
**Status:** Accepted
**Decision:** Speech-to-text providers are Windows offline speech (Desktop) or a configured cloud/on-prem service. Text structuring and intent parsing go through an `IAiTextService` whose default provider is Anthropic Claude. Prompts strip direct identifiers. Output is always a draft that the clinician must accept, and every call is audited.
**Consequences:** Hospitals can choose on-prem or cloud AI according to their data-processing agreements. Nothing clinical is committed without human review.

## ADR-012 — Documents patients receive are made on the server
**Status:** Accepted (implements the server half of ADR-009)
**Context:** Lab reports must reach patients as PDFs with QR verification, on the portal, by WhatsApp and by e-mail
(LIS-07); the portal offers prescriptions, reports, discharge summaries and bills as PDF downloads (PP-02); MIS reports
export to PDF. Until now every document was laid out in the browser, so the server had nothing to send, and the portal
kept its own copies of the templates.
**Decision:** Documents that leave the hospital (lab, radiology and cardiology reports, the health check-up report,
prescriptions, discharge summaries, A4 bills, MIS reports) are laid out once, on the server, as HTML built through an
encoding builder (`Platform/Documents`). The staff app prints that HTML; the server turns the same HTML into a PDF with
headless Microsoft Edge, driven over a private pipe (`Integrations/Pdf`). Page size, margins and the running footer
(who and what the page belongs to, page X of Y) are CSS in the document, so the printed copy and the PDF match. Slips,
labels, 80 mm receipts and internal lists stay in the browser.
**Consequences:** One template per document, and the copy a patient receives is the one the hospital printed. Each
module owns its document templates next to its data. The Server Node needs Edge (present on Windows 10/11 and Server
2022); without it PDFs are unavailable and printing still works. A PDF costs about a third of a second once the browser
is running, and the browser takes about 250 MB of memory while it runs; it closes when idle.
**Amended (December 2026):** every document HC360 prints, the server's and the staff app's own (labels, wristbands and
cards aside), prints with a template the hospital sets in Hospital setup › Print templates (TPL-01 to TPL-08), and the
layout stays in the code, one per document: a template holds only bounded, typed options, never markup or styles. Those options are the letterhead
(printed, the hospital's pre-printed stationery, or none), the paper, orientation, margins and text size, plain-text
header, footer and closing lines, the optional sections each document lists (never the sections the law asks for),
signatories, the copies and their labels, and the word printed across a reprint; every text is escaped where it prints.
Templates are named variants for each type of document, and every save is a new version that is never changed. A
financial document is entered in an issued-document register when it is first printed, its original; every later print
uses the version the original printed with and is marked as a reprint, so a copy can always be told from the original
and matched to it.

## ADR-013 — Several API nodes share state through PostgreSQL and a file share
**Status:** Accepted (SRS SCAL-01 to SCAL-04)
**Context:** A larger hospital runs several API nodes behind a reverse proxy, with one node running the jobs. Any node may
answer any request, so nothing that decides access may live in one node's memory, and the keys that wrap identifiers
and sign tokens must be the same on every node. Redis is optional (it carries real-time updates only), and the audit
trail, RPM readings and message logs grow by millions of rows a year.
**Decision:** Shared state stays in the PostgreSQL every node already uses: sessions, challenges and break-the-glass
grants are rows; caches kept for speed are expired on every node through `LISTEN/NOTIFY`, and bypassed while a node
cannot hear them; one-time tokens and attempt counters use a small store with expiry and atomic increment
(`IClusterStore`, `platform.cluster_entries`). The keys and documents live in a shared folder, and the Data Protection
ring that wraps the keys there is protected with a certificate every node holds, never in the database. Redis is used
only as the SignalR backplane: while it is away no screen gets real-time updates, on any node, but no request fails. The busiest
tables are partitioned by month in the database itself (declarative range partitions), with primary keys that include
the month and no foreign keys into them.
**Consequences:** No new infrastructure is needed to be correct with several nodes; a security check never fails open
because Redis is away. Each cluster-store call is one statement on the database, so it suits sign-in-rate traffic, not
every request. A copy of the database alone opens no encrypted value. The shared folder and the cluster key
certificate become things to back up and protect. Partitioned tables cannot be the target of a foreign key, and the
audit chain position is kept unique by its trigger and the sealer's lock rather than by an index.

## ADR-014 — A witness proves who they are at another user's screen
**Status:** Accepted (maker-checker at the bedside: controlled drugs and high-alert medicines on the MAR, `mar.dose`; the bedside transfusion check, `blood.bedside_check`)
**Context:** A controlled drug given, or a unit of blood checked at the bedside, needs a second person there and then:
an approval in an inbox later is too late. Until now the MAR took the witness's name as typed, so anyone could write
any name. The second person is at the first one's screen, which is signed in as the first one. A password sent with the
record itself would pass through a clinical module, and the idempotency store keeps a fast, unsalted hash of every
keyed request body for a day.
**Decision:** The witness gives their own user name and password at that screen, and their authenticator code when
their account has one, to `POST /api/v1/auth/witness`. It is checked as sign-in checks it: the same answer for an
unknown, inactive or locked account; a wrong password or code counted towards their lockout under the account's row
lock; codes not reused; an account that must change its password or set up two-step sign-in refused. It is audited
against the witness's account. They must hold the purpose's permission (the module registers the purpose,
`WitnessPurpose`), may work in the facility, and are never the signed-in user. Nothing is signed in: no session, cookie
or token. The answer is a `WitnessConfirmation`, a random id good once, for the signed-in user, the facility, the purpose
and the patient, for five minutes. The module uses it in its own save (`IWitnessConfirmations.UseAsync`), so it is spent
only when the record is, and its row version stops a second use. The app sends no idempotency key on `/api/v1/auth/*`,
so the password is never hashed into the idempotency store.
**Consequences:** A witness's identity on a record is as good as a sign-in, and the records name an account, not a typed
name. Witnessing adds one step at the bedside, typing a password on a colleague's screen. Wrong passwords there lock the
witness's account like wrong passwords at sign-in, so someone guessing cannot use it, and every attempt is in the audit
trail. A PIN or a badge could later replace the password for this step, behind a facility setting; the confirmation
model stays the same.

## ADR-016 — A doctor's OPD slots follow HR's published roster where there is one
**Status:** Accepted (SRS ROS-07)
**Context:** HR rosters every member of staff, doctors included, and approves their leave; Scheduling gives OPD slots from
each doctor's weekly sessions and the leave entered in Scheduling. Two sources of the same truth disagree as soon as HR
rosters a doctor on nights or approves their leave. Not every hospital rosters its doctors: those that do not must not
lose a slot. HR (layer 2) may not reference Scheduling (layer 3), and Scheduling should not read HR's tables.
**Decision:** HR answers a Platform contract, `IDoctorDutySource`: a doctor's approved leave, and the days a published (or
locked) roster period of a facility has the doctor in it, with their duty on those days on shifts marked as allowing OPD
(`Shift.AllowsOpd`, true unless HR says otherwise). Scheduling applies it in the slot engine, the booking path (the slot
recomputed under the doctor's lock, so a time outside duty is refused whatever the client sends), reminders, the waitlist
and stranded bookings: approved leave always takes slots away; on a rostered day slots exist only inside OPD duty, at
the roster's facility; on any other day the weekly sessions apply unchanged. A draft roster changes nothing. HR tells
Scheduling of each change through a second contract, `IDoctorDutyListener`, inside HR's transaction, so the bookings a
leave or a roster change leaves outside duty are flagged and their patients told in the same commit, under the doctor's
lock that bookings take.
**Consequences:** A hospital that rosters its doctors keeps the weekly sessions as the template and the roster as the
truth for the days it covers; one that does not sees no change. A doctor rostered at one branch keeps their sessions at
another. A shift whose hours or OPD flag change does not look again at bookings already made. The front office's stranded
lists stay per Scheduling leave and session: bookings HR's changes strand are told and stop getting reminders, but are
not listed there yet.

## ADR-017 — The executive dashboard leaves the hospital through a tunnel, on an address of its own
**Status:** Accepted (SRS BI-01, away from the hospital)
**Context:** The hospital's leaders want the Executive dashboard's figures away from the hospital. HC360 runs on one server
on the hospital network (ADR-001), often behind an internet line with no fixed address. Its staff app opens every patient
record and must not leave that network. Forwarding a port to it would put every endpoint within anyone's reach. A copy of
the figures in a cloud would be a second system to secure and keep in step.
**Decision:** The server serves the dashboard as a small web app of its own, at an address of its own
(`Listener.Executive`, port 7363), listening on the server machine alone and off by default. That address answers the
app, its read-only endpoints and the five sign-in endpoints it needs, and nothing else. A tunnel's agent on the same
machine publishes it by calling out to its provider, so nothing is opened on the router or in the firewall. Cloudflare
Tunnel with Cloudflare Access in front is the recommended way: a visitor needs only a browser, and HC360 checks Access's
signed token on every request itself, so a mistake in Cloudflare's settings opens nothing. Tailscale is the other way,
for a hospital that wants no third party able to read what passes. Signing in there takes a permission given by name
(`analytics.executive.remote`), which a Super Admin's right to everything does not cover, and an authenticator code every
time. Its sessions are a client type of their own: their cookie and tokens work at that address alone, and they end after
15 minutes unused.
**Consequences:** Patient records and the staff app stay on the hospital network whatever happens to this address: whoever
gets past everything in front of it reaches one account's view of the dashboard. Through Cloudflare, the provider
can read what passes, which the hospital must accept first. Its settings there are the hospital's to make; HC360 checks
only their result. The tunnel's agent is one more program on the server to keep up to date. The app repeats some of the
staff app's dashboard; the words and numbers both show are made in one place (`@hc360/core`), so they cannot differ.
Anything else wanted from outside is a new decision, not one more path at this address.

## ADR-018 — The executive dashboard shows reports that name no patient, and what each person was given
**Status:** Accepted (SRS BI-01, MIS-01..05, away from the hospital)
**Context:** The hospital's leaders want the MIS reports, with their filters, on the dashboard of ADR-017 as well as the
headline figures. Some of them are to have a monthly report of out-patients, in-patients and discharges and nothing else.
A leader may hold wider roles at the hospital than what they are to see on a phone outside it.
**Decision:** Two permissions, given by name on top of the sign-in's, say what is shown there: `analytics.executive.reports`
(the figures and the reports) and `analytics.executive.monthly` (the monthly report). Neither a Super Admin's right to
everything nor any other role widens them. The first still asks for each report's own permission. The reports are the
catalogue's own, run by the same code, and leave the hospital without patients: those that list patients are answered as if
they did not exist, and the columns staff type words into are taken out by a mark on the column. Nothing is exported there.
**Consequences:** A new report is on the dashboard as soon as it is in the catalogue, unless it lists patients; whoever adds
one marks its typed columns (`C.Note`), which a unit test looks for. The dashboard and the staff app show reports with the
same components (`@hc360/ui`). Whoever gets past everything in front of the address reaches one account's reports, which
through Cloudflare the provider can read as well, so the monthly report alone is the better choice where it is enough.
