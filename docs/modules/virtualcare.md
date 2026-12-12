# VirtualCare module

Telehealth video consultations (WebRTC signalling, waiting room, chat) and Remote Patient Monitoring.

| | |
|---|---|
| Project | `src/server/Modules/HyFib.HealthCare360.Modules.VirtualCare` (layer 5, references Patients and Scheduling) |
| Schema | `virtualcare` — `telehealth_sessions`, `telehealth_participants`, `telehealth_messages`, `rpm_programs`, `rpm_enrollments`, `rpm_devices`, `rpm_readings`, `rpm_thresholds`, `rpm_alerts` |
| Requirements | TEL-01..06, RPM-01..05 |
| Tests | `tests/Modules/HyFib.HealthCare360.Modules.VirtualCare.Tests` (join tokens, who goes straight back into a running call and whose waiting entry a browser takes over (`TelehealthRejoinTests`), a guest's name, judged character by character (`TelehealthGuestNameTests`), the server's list of who is admitted (`AdmittedPeopleTests`), the limit on failed guest joins (`GuestJoinLimiterTests`), session state machine, thresholds, units, adherence, FHIR and device parsers, device keys, ICE settings, alerts, the escalation clock and levels of unacknowledged critical alerts (`RpmEscalationTests`), a restricted patient's alert notices (`RpmRestrictedNoticeTests`), which hub calls a locked or ended session may make (`TelehealthSessionGateTests`), who of the care team an alert can page and what it records when it cannot (`CareTeamPagingTests`), readings measured before a device was assigned to the patient (`RpmDeviceReassignmentTests`), what the lists show of a patient whose chart the user may not open and how a family member is named (`WorkListPrivacyTests`), permissions, prescription notice channels); end to end, `TeleconsultationJourneyTests`, `TelehealthGuestRejoinTests` (a second guest with the same link waits, sent nothing of the call, while the first is admitted, and is declined; a guest admitted by mistake is removed and does not come straight back; a guest admitted by mistake sets up video only with the doctor, and each admission is audited with who let whom in; a guest removed as his browser comes back, or as his screen catches up, is told he is out of the call and given none of its chat (the hub's group join held at that moment, `TelehealthGroupJoins`); an Admit and a Decline of one person never both apply; the same browser joining again while it waits keeps its one entry, which the connection it left behind never takes out of the waiting room, and goes into the call with its credential when the doctor admits the entry at that moment; failed joins lock the link whatever connection they come from, but never keep the admitted patient out), `RpmAlertJourneyTests` (an alert sent to the care team by SMS and WhatsApp, and a failed send tried again), `RpmAlertEscalationTests` (an unacknowledged critical alert climbing once per level, each to someone new, driven through the job, and an acknowledged one not; a resolved alert and a paused enrolment not; two servers climbing at the same moment climbing once; another facility's own time and people; a reading saved as the job climbs its alert kept; the escalation page's own template and its fall back; an alert that pages nobody saying why and telling the alert handlers at once, a member with no mobile number named and told in-app), `DeviceReadingSharingTests` (readings shared with another provider through the FHIR API, and moved by a merge of duplicate records), `RpmDeviceReassignmentTests` (a reading queued on a device before it went to another patient not filed or alerted as theirs), `DeviceSilenceSweepTests` (a device silent for days alerting however many are merely quiet), `VirtualCareWorkListPrivacyTests` (the lists for a restricted and a sensitive-category patient, the administrator and break-the-glass, a cancellation answered without the details, a restricted patient's alert notices without name or reading, a second enrolment refused without the name, a start refused before anything starts and an end after break-the-glass ran out answered without the details), `TelehealthFamilyMemberTests` (a family member on a number of their own joining as a guest by their own name, removed from the call, and the patient joining as the patient), `TelehealthHubSessionTests` (a doctor's call over a WebSocket after the screen locks, still signalling but taking no new action, and after sign-out, only leaving; a portal account following a session's topic by the patients its number reaches, not its token's patient), and `AbdmExportTests` and `AbdmDataFlowTests` (home readings as ABDM wellness records, a month at a time) in `tests/HyFib.HealthCare360.IntegrationTests` |

## Telehealth

* **TelehealthSession** – appointment (optional), patient, practitioner, department, visit, status
  `Scheduled | WaitingRoom | InProgress | Completed | Cancelled | Missed`, scheduled start/end, waiting since,
  started/ended, duration, link sent (count), recording consent (who/when), audio-only used, quality notes.
* **Join link** – `{portal.baseUrl}/portal/telehealth/{sessionId}?t={token}` (server-relative when `portal.baseUrl`
  is not set or is not https). The 256-bit token is returned once; only `SHA-256("{sessionId}:{token}")` is stored, compared in
  constant time, so a token opens exactly one session. It expires two hours after the scheduled end, when the session
  closes, or when a new link is issued. Patients can join from `telehealth.earlyJoinMinutes` (default 30) before.
  The link works for whoever it reaches (a forwarded SMS, a shared phone), so it only lets a person ask to join: every
  guest waits in the waiting room until the doctor admits them, and says who they are first. The guest page asks for
  the joiner's own name (`TelehealthGuestName`: required, 2 to 60 characters once spaces are tidied, no control or
  invisible formatting characters, each character judged whole as a Unicode scalar so the tag characters and other
  formatting characters beyond the first 65 536 are refused too; never filled in with the patient's) and the doctor
  sees each person waiting by it. A guest is shown that name, never the patient's.
* **Back into a running call (TEL-03)** – a patient whose connection dropped goes straight back in, without the waiting
  room, only as the same patient (`TelehealthRejoin`): a portal user by their user id, a guest by the re-join credential
  its browser was given. Each guest join gets a credential of its own (256 random bits) in the answer to the join,
  `TelehealthJoinResult.rejoinToken`; the guest page keeps it in that tab's session storage, never in the link, and
  presents it with the link's token on its next join (the automatic reconnect included). The participant row keeps only
  `SHA-256("rejoin:{sessionId}:{credential}")` (`telehealth_participants.rejoin_token_hash`), compared in constant time,
  so a credential opens one consultation, only once the doctor has admitted the guest it was given to, and only while
  the call is in progress; a guest let back in keeps the same credential and the name the doctor admitted. A join whose
  credential matches is checked before the lock on failed joins (below), which never refuses it: the credential is 256
  random bits handed only to a join whose token was right, so nobody gets past the lock by guessing one, and somebody
  holding the session id cannot keep the patient out after a drop. Nor does a link sent again during the call: a resend
  replaces the link's token, and the tab still holds the one it joined with, so a join whose credential matches an admitted
  guest is not judged by its token at all (the credential proves the browser on its own; a guest admitted by mistake is
  removed by the doctor, which voids it). A guest still waiting needs the current link. Every other join of the link (a second person, the patient in a new tab, a wrong or made-up
  credential) waits, and the doctor sees it as a new person, by the name they gave and the time they joined, to admit or
  decline. A join back into the call is answered as in the call (`admitted`), with the call's recent chat, only when the
  database still has its seat in the call once the join is saved and the connection is in the room: a guest the doctor
  removes at that moment is told it waits, given none of the chat, and then that it was removed; `Refresh` answers the
  same way. The same browser joining again while it still waits (its connection dropped before the server noticed, or
  the page was reloaded) takes over its waiting entry, keeping the time it joined: one browser, one entry, and the
  connection it left behind can no longer act on it. Leaving (or that connection closing) marks left only the entry as
  that connection holds it, by a conditional update (`… WHERE id = … AND connection_id = … AND left_at IS NULL`), so the
  connection left behind never takes the entry out of the waiting room once the new one has taken it over. When the
  doctor admits the entry at the very moment the browser joins again, the take-over changes nothing and the browser goes
  into the call as that guest, keeping its credential, instead of waiting again on a new entry.
* **Admitting, declining and removing (TEL-03)** – `Admit` and `Decline` change a person only while they are still where
  the doctor's screen showed them, by conditional updates (`… WHERE admitted_at IS NULL AND left_at IS NULL`, acting
  only when the row changed), so an Admit and a Decline of one entry, from two screens or two quick clicks, never both
  apply. Each person admitted is audited as `telehealth.participant_admitted` (warning), saved with the admission: who
  admitted them, the name they gave, their role, when they joined and were admitted, and whether anyone else on the
  patient's side was in the call with them (`othersInCall`), so a person a forwarded link reached and the doctor let in
  despite the warning can be traced. Declining someone waiting is audited as `telehealth.participant_declined`; their
  screen is told, and joining again puts them back in the waiting room. A guest already in the call (one admitted by
  mistake) can be removed (`Decline` with `admitted`, "Remove from call"): every seat their browser has is marked left
  and loses its re-join credential (hash cleared), every connection of theirs leaves the room and is told (`declined`
  with `removed`), and only the doctor admitting them again brings them back; audited as
  `telehealth.participant_removed` (warning). A removal and the same guest coming back in on its credential take turns
  (a per-consultation advisory lock), so a guest removed at that moment stays out. A portal user comes back as the same
  user whatever is done, so only a guest can be removed; the doctor ends the consultation otherwise. A patient-side
  connection is checked in the database at every chat, signalling or media-mode call, so one declined, removed or taken
  over can send nothing more to the call even if its client ignores being told; the doctor's screen closes its video link
  to a guest it removes as soon as the server answers, without waiting for the room's `participantLeft`. A removed
  connection is also taken out of the room, so it receives nothing more; with several servers and Redis away at that
  moment (SCAL-02) the removal may not reach the server holding it, and until that connection catches up (`resync`) or
  disconnects it may still receive what the room is sent (chat, who joins and leaves), never the video. A patient-side connection's offers, answers
  and ICE candidates go only to the doctor's connections (the clinicians' group), never to anyone else on the patient's
  side, and each relayed message carries the sender's role from its seat; the patient's page (guest or signed in) takes
  signalling only from a clinician. So a person admitted by mistake cannot set up a video link of their own with the
  patient's browser and see or hear her. The doctor's screens show who is admitted from the server
  (`TelehealthSessionDetail.admitted`: one entry per guest browser and per portal user, in the call or not connected
  since when, a removed guest not among them), not from the live video: the warning that whoever waits joined separately
  stays when the patient's connection drops. The call screen lists everyone waiting, each by name and the time they
  joined, with Admit and Decline; "Admit everyone" names each person and admits only them.
* **Failed guest joins** (`GuestJoinLimiter`) – a join with a link that does not work (wrong or expired token, no such
  consultation) is counted per consultation link and per client address in the cluster store every server shares
  (`IClusterStore`), not per connection: 5 on a link, or 20 from one address (the patients of one mobile network can
  share one), refuse every further new guest join of that link, or from that address, the right token included, until
  15 minutes pass without another failure ("Too many attempts to join with this link…"). A guest the doctor admitted,
  coming back with its re-join credential, is never refused by it. A new link (resend) has a count of its own, but
  anyone holding the session id (it stays in the address bar and history of every forwarded link) can lock the current
  one again; the patient already admitted is not kept out, and a patient still to join waits out the 15 minutes or
  joins through the portal. The store keeps a hash of the link's stored hash and an HMAC of the address (key derived from the data
  key), never the address; reaching a limit is logged with the session id only. A connection refused 5 times is also
  closed, as tries on an open WebSocket are not requests the per-address rate limit sees.
* **Media never touches the server** (peer-to-peer WebRTC); the server keeps metadata only. `TelehealthParticipant`
  rows record who joined, was admitted and left, plus worst round-trip time, packet loss, lowest bitrate and audio-only
  fallback (TEL-05). `TelehealthMessage` stores the in-call chat.
* **Visit for EMR (TEL-04)** – `POST …/start` creates a `Telehealth` visit through `VisitService` (no queue token) and
  moves the appointment to `InConsultation`; Clinical writes notes/prescriptions against that visit. When a
  prescription is signed for a teleconsultation visit, the patient is told it is on the portal (where the hospital
  requires the doctor's DSC, once it is signed with it: Clinical ERX-04). The call screen's
  "Open chart" and "Notes and prescription" open in a new browser tab, or in HC360 Desktop in a second window, so the
  call keeps running while the doctor writes.
* **Consent to a video consultation** – the Telemedicine Practice Guidelines 2020 (s.3.3) ask the doctor to have the
  patient's consent before a teleconsultation. It is the patient's `ConsentType.Telehealth` consent (Patients,
  `TelehealthConsents`), a standing permission in force until withdrawn or refused again. It is given on the portal when
  the patient books a video consultation (the booking is refused without it), at the desk (the consents panel), or by
  voice to the doctor at the start of the call, which the doctor records with what the patient was told
  (`POST …/telehealth-consent`, on the patient's consents as the doctor's). Without one in force, neither `POST …/start`
  (422 `telehealth.consent_required`) nor the hub's `Admit` starts a consultation not yet under way; a call already
  under way goes on if the consent is withdrawn, and the next one does not start. `TelehealthSessionDetail
  .telehealthConsentGivenAt` says whether one is on record; the call screen asks the doctor to record it before
  admitting.
* Sessions nobody started become `Missed` one hour after their scheduled end (job).
* **Switched off** ([features.md](features.md), `features.telehealth`): every `/api/v1/telehealth` and
  `/api/v1/portal/telehealth` endpoint answers 503 `feature.disabled`, except `end` and `cancel`, so a call already
  running can be closed and a booked one called off. `JoinAsClinician`, `JoinAsPatient` and `JoinAsGuest` refuse to
  join while video is off for the session's facility, and nothing else on the hub works without joining. The hub has no
  switch of its own, because guests and patients connect without a facility. A call already running is not cut off.
  `JoinAsPatient` also needs the patient portal to be on. Remote patient monitoring is not affected.

### Signalling hub — `/hubs/telehealth`

The hub accepts anonymous connections (guests have no JWT) and authorises every call itself. Each method says that any
caller may reach it (`[AllowAnonymousHubCall]`, a policy that lets through hub calls and no HTTP request) and checks its
caller: by the link's token or the browser's re-join credential, by the seat the connection joined with, or by a
signed-in caller's own permissions. So a call is refused in words the apps act on, never by SignalR itself: the portal
asks a patient whose sign-in has lapsed to sign in again ("Please sign in to the patient portal first."), and a guest who
calls the joins for staff and portal users, `Admit` or `Decline` is refused them, whether or not they have joined. SignalR
reads only a method's own attributes (the hub's `[AllowAnonymous]` lets a caller connect), and from ASP.NET Core 11 holds
an async method that states nothing to the fallback policy (signed-in users only), which is why each method states it.
`HubMethodAuthorizationTests` (ArchitectureTests) fails for a method that states nothing, and `TelehealthHubAuthorizationTests`
calls every method without signing in; CI runs the hub journeys on .NET 10 and on .NET 11.
SignalR sends the JWT as `access_token` for staff and portal users. The token is checked when the connection opens, and
a WebSocket outlives the
session it was opened in, so every call of a staff or portal connection checks that session again (`TelehealthSessionGate`,
a hub filter, with the API's `ISessionValidator`; review ID-5). A session that ended (signed out, revoked, expired) may
call only `Leave`: anything else is refused, "Your session has ended. Sign in again." A locked screen may take no new
action (join, admit, decline, chat, `Refresh`): "Your screen is locked. Unlock it to go on." The call it is already in
keeps running: the media goes between the browsers, and `SendOffer`, `SendAnswer`, `SendIceCandidate`, `ChangeMediaMode`,
`ReportQuality` and `Leave` still pass, so a doctor's screen locking mid-consultation does not cut the patient off. The hub
is not closed when the token expires (`CloseOnAuthenticationExpiration`), which would cut a consultation every few minutes.
A guest has no session and is not checked so.

| Method (client → server) | Who | Effect |
|---|---|---|
| `JoinAsClinician(sessionId)` → `TelehealthJoinResult` | staff with `telehealth.consult` at the session's facility | joins the room; sees who is waiting; PHI access audited |
| `JoinAsPatient(sessionId)` → `TelehealthJoinResult` | portal user with `portal.access` whose `PortalPatientScope` covers the patient | on the account's own number (the patient, or family sharing it): waiting room, re-admitted automatically to a running call after a reconnect, as the same user. A family member who reaches the patient only through a family link, from a number of their own, joins as a `Guest` under their own account's name followed by "(family member)", never the patient's, waits for the doctor every time, and can be removed from the call |
| `JoinAsGuest(sessionId, token, rejoinToken, name)` → `TelehealthJoinResult` | holder of the SMS/WhatsApp link | waiting room under the `name` they give (refused without one: "Please enter your name…"), unless `rejoinToken` is this browser's credential and the doctor admitted it (re-admitted to a running call, checked before the lock on failed joins); a browser still waiting takes over its entry; the answer carries the credential to keep; sees only the name they gave; failed new joins limited per link and per address (5 / 20, 15 minutes), and a connection refused 5 times is closed |
| `Admit(sessionId, participantId?)` | clinician | admits one/all waiting, each only while still waiting (conditional update); starts the clock; refused while the patient's consent to a video consultation is not on record and the call is not yet under way. Each person admitted is audited `telehealth.participant_admitted` (warning: who admitted whom, the name they gave, role, joined and admitted at, `othersInCall`). The call screen always names the people it admits |
| `Decline(sessionId, participantId, admitted)` | clinician | `admitted: false`: turns away one person still waiting (conditional update; left time recorded, `declined` sent to their screen, waiting room cleared if empty), audited `telehealth.participant_declined`. `admitted: true` ("Remove from call"): removes a guest in the call (every seat of their browser left, credential cleared, connections out of the room and sent `declined` with `removed`), audited `telehealth.participant_removed`. Each refuses a person no longer where the doctor's screen showed them |
| `SendOffer` / `SendAnswer(sessionId, sdp)`, `SendIceCandidate(sessionId, candidate)` | participants in the call | relayed with the sender's participant id and role: a clinician's to the others in the room, a patient-side connection's only to the doctor's connections; a patient-side connection is checked in the database at every call |
| `SendChat(sessionId, text)` → `TelehealthMessageDto` | participants in the call | stored and broadcast (max 2 000 chars); the reply shows it to the sender even if the broadcast could not be sent |
| `ChangeMediaMode(sessionId, audioOnly)` | participants in the call | audio-only fallback, recorded |
| `ReportQuality(sessionId, ConnectionQualitySample)` | joined participants | worst stats stored (at most every 15 s) |
| `Refresh(sessionId)` → `TelehealthJoinResult` | joined participants | the consultation as joining shows it, for a screen told to catch up (`resync`); puts the connection back in its seat's groups, takes it out of the room when its seat is not in the call (a removal that could not reach its server), and changes nothing else; admitted, with the chat, only when the seat is still in the call once the connection is back in the room; a connection whose entry the same browser took over has no seat |
| `Leave(sessionId)` / disconnect | anyone | left time recorded on the entry as this connection holds it (conditional update: never an entry the same browser took over on a new connection); waiting room cleared if empty |

Server → client events: `participantJoined`, `participantLeft`, `waitingRoomChanged` (a new entry, or an entry the same
browser took over), `waitingRoomLeft`, `admitted`, `declined` (`{ sessionId, removed }`, to a guest turned away or
removed from the call), `offer`, `answer`, `iceCandidate` (`{ from, role, data }`: the sender's participant id and role,
set by the hub), `chatMessage`,
`mediaModeChanged`, `sessionUpdated`, `sessionEnded`, and `resync` when events were lost while the connection stayed
open (with several servers, Redis was away): both consoles then call `Refresh` and show what changed, the doctor's
connecting to an admitted patient and the patient's going into the call or ending it. `TelehealthJoinResult` = session
id, participant id, role, status, admitted (in the call now, as the database has it once the connection is in the room),
scheduled start, practitioner/patient names (a guest's own
name for a guest), ICE servers, waiting list (clinicians: each person with their name, role and the time they joined)
and the last 50 chat messages (only for a participant in the call: not one waiting, declined or removed), and for a
guest its re-join credential (`rejoinToken`). A waiting connection is in no group the call's chat, signalling or
session updates go to, so it is sent nothing of the call.
Presence is stored with connection ids, so with the Redis backplane any API node can admit a patient. A session change
or chat message is saved before it is pushed; a push that cannot be sent (Redis away, SCAL-02) is logged and the
request or hub call that saved it still succeeds (REL-03), so nobody sends a chat message twice.

A session's topic on `/hubs/events`, `tele:{sessionId}` (`VirtualCareRealtimeTopics`), is followed by staff with a
telehealth permission at the session's facility, and by a portal account whose number reaches the session's patient now
(`PortalPatientScope.CanAccessAsync`), as `JoinAsPatient` checks it, not by the patient the account's token was issued for:
that patient may no longer be the account's (a family link revoked, a number changed), and the account may reach others
(review ID-6, `TelehealthHubSessionTests`).

### Endpoints — `/api/v1/telehealth`

| Method | Path | Permission | Request → Response |
|---|---|---|---|
| GET | `/config` | `telehealth.sessions.read` or `portal.access` | → `TelehealthConfig { iceServers[], earlyJoinMinutes, hubPath }` |
| GET | `/sessions?date&to&practitionerId&status&mine` | `telehealth.sessions.read` | ≤ 31 days → `TelehealthSessionListItem[]`; a patient whose chart the caller may not open as on the doctor's worklist (see [Lists and restricted records](#lists-and-restricted-records)) |
| GET | `/sessions/{id}` | `telehealth.sessions.read` | → `TelehealthSessionDetail` (participants with quality, who is admitted to a call in progress (`admitted`: `AdmittedPerson { participantId, role, displayName, admittedAt, inCall, leftAt }`), message count, link info); guard + PHI audit |
| POST | `/sessions` | `telehealth.sessions.manage` | `CreateTelehealthSessionRequest` (appointmentId **or** patientId + practitionerId + scheduledStartAt, durationMinutes 5–120, sendLink) → 201 `TelehealthLinkIssued { sessionId, joinUrl, expiresAt, sent }` |
| POST | `/sessions/{id}/start` | `telehealth.consult` | → `TelehealthSessionDetail` (visit created, appointment InConsultation); 422 `telehealth.consent_required` without the patient's consent to a video consultation; 403 `patient.restricted` (naming no category) before anything is started, for a doctor who may not open the patient's chart: they could neither join the call nor write its notes |
| POST | `/sessions/{id}/end` | `telehealth.consult` | `EndTelehealthSessionRequest` (qualityNotes) → `TelehealthSessionDetail` |
| POST | `/sessions/{id}/cancel` | `telehealth.sessions.manage` | `CancelTelehealthSessionRequest` (reason) → `TelehealthSessionDetail`; end and cancel answer 204 instead to a caller who may not open the patient's chart (the change is made, its details not shown): the front desk cancelling from the list, or a doctor ending a call after their break-the-glass ran out, whose screen then reads the consultation again |
| POST | `/sessions/{id}/resend-link` | `telehealth.sessions.manage` | → `TelehealthLinkIssued` (old link stops working) |
| POST | `/sessions/{id}/recording-consent` | `telehealth.consult` | `RecordingConsentRequest { granted }` → 204 |
| POST | `/sessions/{id}/telehealth-consent` | `telehealth.consult` | `TelehealthConsentRequest { notes }` (what the patient was told and agreed to, by voice; required, ≤ 800) → `TelehealthSessionDetail`; adds a `Telehealth` consent unless one is in force; 403 `patient.restricted` first, and nothing recorded, for a doctor who may not open the patient's chart |
| GET | `/sessions/{id}/messages` | `telehealth.sessions.read` | → `TelehealthMessageDto[]` (PHI audit) |
| POST | `/sessions/{id}/messages` | `telehealth.consult` | `PostTelehealthMessageRequest { text }` → 201 `TelehealthMessageDto` |

### Patient portal — `/api/v1/portal/telehealth`

Permission `portal.access`, scoped by `PortalPatientScope`.

| Method | Path | Response |
|---|---|---|
| GET | `/sessions` | `PortalTelehealthSession[]` (upcoming and last 30 days; `joinOpensAt`, `canJoinNow`) |
| GET | `/sessions/{id}/join` | `TelehealthJoinInfo` (doctor, department, times, `canJoinNow`, hub path, ICE servers) |
| GET | `/sessions/{id}/messages` | `TelehealthMessageDto[]` |

## Remote Patient Monitoring

* **RpmProgram** (`HTN`, `DM`, `CARD`, `POSTDC` seeded) with kind and expected readings per day.
* **RpmEnrollment** – patient, programme, care team (practitioner ids, primary), status
  `Active | Paused | Completed | Withdrawn` (paused keeps readings but raises no alerts), start/end, goals, notes.
  A new enrolment gets the programme's default limits (`DefaultThresholds`).
* **RpmDevice** – serial (unique), type `BpMonitor | Glucometer | PulseOximeter | WeightScale | Thermometer |
  EcgPatch`, assignment, last seen, API key hash (`rpm_{deviceId:N}.{secret}`, shown once, SHA-256 stored, constant-time
  check). Devices may only report what they measure.
* **RpmReading** (`[NotAudited] Entity`) – type `SystolicBp | DiastolicBp | HeartRate | SpO2 | Glucose | Weight |
  Temperature | EcgRhythm`, value in canonical units (mmHg, bpm, %, mg/dL, kg, °C; °F, mmol/L, lb, kPa converted),
  text (ECG interpretation), measured/received at, severity, out-of-range flag, source `Device | Fhir | Manual`.
  Implausible values are rejected; retries are de-duplicated (unique enrolment + type + measurement second).
  `rpm_readings` is partitioned by month of `measured_at` (SCAL-04): its primary key is (id, measured_at) in the
  database, the de-duplicating unique index already includes the month, and nothing has a foreign key to a reading
  (an alert keeps the reading's id). The platform keeps the months ahead and never drops a month: readings are part of
  the medical record, which the Privacy retention schedule sends for review rather than deleting (PRV-02).
* **RpmThreshold** – per enrolment and type: min/max and critical min/max (validated order).
* **RpmAlert** – `Threshold | DeviceSilence`, severity `Warning | Critical`, status `Open | Acknowledged | Resolved`,
  occurrences, acknowledged/resolved by/at, notes. One active alert per enrolment and type; repeats are counted,
  a warning that turns critical is escalated, reopened and re-notified. It records why the care team was not all paged
  (`pagingGap`, `nobodyPaged`) and how far up the escalation ladder it climbed while nobody acknowledged it
  (`escalationLevel` 0–2: none, the head of department, the escalation contacts; `escalatedAt`, and `escalations`, one line per level: when, who was told, who could not be
  reached).

### Endpoints — `/api/v1/rpm`

| Method | Path | Permission | Request → Response |
|---|---|---|---|
| GET | `/dashboard` | `rpm.read` | → `RpmDashboard` (active/paused enrolments, open/critical alerts, silent devices, readings last 24 h, enrolments without a reading today) |
| GET | `/programs?activeOnly` | `rpm.read` | → `RpmProgramDto[]` |
| POST / PUT | `/programs`, `/programs/{id}` | `rpm.manage` | `SaveRpmProgramRequest` → 201 `{ id }` / 204 |
| GET | `/enrollments?status&programId&practitionerId&search` | `rpm.read` | → `PagedResult<RpmEnrollmentListItem>` (critical alerts first; a patient whose chart the caller may not open as on the doctor's worklist) |
| GET | `/enrollments/{id}` | `rpm.read` | → `RpmEnrollmentDetail` (care team: each member's `isPrimary`, `isActive`, `hasMobile`, so the screen shows who alerts cannot page; thresholds, devices, open alerts); guard + PHI audit |
| POST | `/enrollments` | `rpm.manage` | `EnrollPatientRequest` (patientId, programId, careTeamPractitionerIds, primaryPractitionerId, startDate, goals, notes) → 201 `{ id }`; 409 `rpm.already_enrolled` "This patient is already enrolled in {programme}." (not by name: whoever enrols may not open a restricted patient's record) |
| PUT | `/enrollments/{id}` | `rpm.manage` | `UpdateEnrollmentRequest` (care team, status, statusReason — required to withdraw, goals, notes, **version**) → 204 |
| DELETE | `/enrollments/{id}` | `rpm.manage` | only while it has no readings or alerts → 204 |
| PUT | `/enrollments/{id}/thresholds` | `rpm.manage` | `SetThresholdsRequest { thresholds[{ type, min, max, criticalMin, criticalMax }], version }` → 204 |
| GET | `/enrollments/{id}/readings?type&from&to` | `rpm.read` | → `PagedResult<RpmReadingDto>` |
| POST | `/enrollments/{id}/readings` | `rpm.manage` | `RecordReadingsRequest` (≤ 50 manual readings) → `IngestResult` |
| GET | `/enrollments/{id}/trends?types=SystolicBp,DiastolicBp&from&to` | `rpm.read` | ≤ 366 days (default 30) → `RpmTrend[] { type, label, unit, threshold, points[], daily[{ date, min, max, average, count }] }` |
| GET | `/enrollments/{id}/adherence?days=30` | `rpm.read` | → `RpmAdherenceDto { windowDays, daysWithReadings, percent, missedDates, expectedReadingsPerDay, readingsPerDay[] }` |
| GET | `/devices?enrollmentId&activeOnly&unassigned` | `rpm.read` | → `RpmDeviceDto[]` |
| POST | `/devices` | `rpm.manage` | `RegisterDeviceRequest` (serialNumber, type, manufacturer, model, enrollmentId?) → 201 `DeviceKeyIssued { deviceId, serialNumber, apiKey, ingestPath, headerName }` |
| POST | `/devices/{id}/rotate-key` | `rpm.manage` | → `DeviceKeyIssued` |
| POST | `/devices/{id}/assign` | `rpm.manage` | `AssignDeviceRequest { enrollmentId? }` (null = unassign) → 204 |
| POST | `/devices/{id}/deactivate` | `rpm.manage` | → 204 (key stops working) |
| GET | `/alerts?status&severity&enrollmentId&patientId` | `rpm.read` | active by default, critical first → `PagedResult<RpmAlertDto>` (with `escalationLevel`, `escalatedAt`, `escalations`, `pagingGap`, `nobodyPaged`); an alert of a patient whose chart the caller may not open without its reading, message or notes |
| POST | `/alerts/{id}/acknowledge` | `rpm.alerts.manage` | `AlertActionRequest { notes }` → 204 |
| POST | `/alerts/{id}/resolve` | `rpm.alerts.manage` | `AlertActionRequest { notes }` → 204 |
| POST | `/ingest` | anonymous, `RequireRateLimiting(RateLimitPolicies.Device)` (120 a minute per device key), header `X-Device-Key` | see below → `IngestResult { accepted, duplicates, rejected[], alertsRaised }` |

**Device ingestion (`POST /api/v1/rpm/ingest`).** Unknown or wrong keys get the same 401; bodies over 1 MB are
refused. A reading the device measured before it was assigned to the patient (`RpmDevice.MeasuredForCurrentPatient`,
to the second) is rejected: a device given to another patient keeps its key, and a store-and-forward device sends what
it queued, so it was someone else's (enter it by hand if it was this patient's). Assigning a device again to the
enrolment it already reports for keeps the time it was assigned. Bodies accepted (≤ 500 readings):

```json
{ "readings": [ { "type": "SystolicBp", "value": 128, "unit": "mmHg", "measuredAt": "2026-09-26T08:15:00+05:30" },
                { "type": "BloodPressure", "systolic": 142, "diastolic": 91, "pulse": 78 },
                { "type": "ecg", "text": "Normal sinus rhythm" } ] }
```

or a FHIR R4 `Observation` / `Bundle` of Observations identified by LOINC (`8480-6`, `8462-4`, `85354-9` panel
components, `8867-4`, `59408-5`/`2708-6`, `2339-0`/`2345-7`/`41653-7`/`15074-8`, `29463-7`, `8310-5`, `8601-7`/`8884-9`
with `valueCodeableConcept`). A quantity's unit is read from its UCUM `code` when it has one (`/min`, `Cel`, `mm[Hg]`),
else from its `unit` label: a label is worded for a person ("beats/minute" in ABDM's own heart rate example) and once
had such a reading refused as an unsupported unit. 422 when the device is not assigned; 400 when nothing could be
accepted.

**Shared with other providers.** The readings are served by the FHIR API as Observations (`rpm-{readingId}`), coded as
the clinic's vital signs are, under the patient's record-sharing consent: vital signs with the vital signs, a glucose
with the lab results, an ECG patch's rhythm with the heart tests ([interop.md](interop.md#observation--home-monitoring-rpm--remote-patient-monitoring)).
What HC360 serves, this intake reads back as the reading it was (`DeviceReadingObservationsTests`). Through ABDM, an
enrolment is one care context on the patient's ABHA, sent under a consent for wellness records as a document for each
month of readings in the dates the consent asks for; staff download a month's, or link the programme, from the
enrolment ([interop.md](interop.md#abdm-health-records-ehr-08)).

**Alert routing (RPM-03).** New or escalated alerts: SMS/WhatsApp `rpm.alert` to the active care-team practitioners with
a mobile number (first name + UHID only), queued in the outbox in the ingestion transaction; in-app notification to every
holder of `rpm.alerts.manage` in the facility after commit. A send that fails is tried again until it goes, for 6 hours,
and the alert stays open in the queue meanwhile (`RpmAlertJourneyTests`). Every alert handler reads the in-app notices,
whoever may open the record, so a restricted (VIP) patient, or one merged into a restricted record
(`PatientAccessGuard.RestrictedPatientsAsync`), is named there only `Restricted patient (<UHID>)`, and the notice carries
no reading: its body is `Restricted record` (`RpmAlertNotices`); the alert shows the reading to whoever may open the
record. The escalation notices below do the same. The care team's pages still name the patient by first name and UHID
(`RpmRestrictedNoticeTests`, `VirtualCareWorkListPrivacyTests`).

**Who could not be paged (RPM-03).** Paging no longer skips anyone in silence (`CareTeamPaging`). The alert records why
the care team was not all paged (`pagingGap`): `Nobody was paged by SMS: no care team on file.`, `… nobody in the care team
is still active.`, `… no mobile number for <names>.`, or, when the others were paged, `No mobile number for <names>: not
paged by SMS.`; `nobodyPaged` says when nobody was. An alert that paged nobody tells the facility's alert handlers at once
in-app, its notice saying so (`Critical alert, nobody paged: <first name> (<UHID>)`, body the reading and the reason). A
member with no mobile number is still told in-app, on the HC360 accounts linked to their practitioner record that work in
the facility. The enrolment screen names the gaps under the care team (no care team, no mobile number for X, X no longer
active), with a warning when alerts page nobody by SMS (`RpmAlertEscalationTests`).

**Escalation of unacknowledged critical alerts (RPM-03).** A critical alert left open (neither acknowledged nor resolved)
for the facility's escalation time, `rpm.alertEscalationMinutes` (15 minutes unless set, kept to 5–240), climbs a level,
and again each escalation time after it was raised, up to the last (`RpmEscalation`, `RpmEscalationService`):

| Level | When (default) | Who is told |
|---|---|---|
| 0 | raised | the care team (above) |
| 1 | 15 min | the **head of the primary clinician's department** (`Department.HeadPractitionerId` of the department on the primary clinician's practitioner record; the primary clinician is `PrimaryPractitionerId`, the care-team member responsible for the monitoring), when there is one, still active and not already paged with the care team: SMS and WhatsApp to the mobile in the practitioner master, in-app on their HC360 accounts in the facility |
| 2, the last | 30 min | the facility's **escalation contacts**, the holders of `rpm.alerts.escalation` there, in-app as critical. Nobody holds it in the facility: the holders of `rpm.alerts.manage` there instead (a Super Administrator, who holds every permission, is not counted as a holder, or the fall back would never come) |

Each level reaches someone the alert has not reached: the care team and the alert handlers (holders of `rpm.alerts.manage`,
by default doctors and nurses) were told when it was raised, so neither is told again as an escalation. A level that reaches
nobody (no primary clinician on file, the primary clinician without a department, a department without a head, a head no
longer active or already paged with the care team, or one with neither a mobile number nor an account) does not hold the
alert back: the next level is climbed at once, and the alert records why (`escalations`). No level pages the care team
again. The last level is in-app only.

**Who holds `rpm.alerts.escalation`.** The permission is given to the hospital administrator by default. HC360 has no medical
superintendent or medical director role, so a hospital whose oversight of clinical operations sits with another role (a
medical superintendent's, a coordinator's) gives the permission to that role in Administration › Roles and permissions, and
may take it from the hospital administrator. No endpoint asks for it; it only names who is told, so giving it opens nothing
else. The permission and the roles that get it are in `docs/security/ROLES.md`.

**The page.** An escalation's SMS and WhatsApp use the template `rpm.alert_escalation` where the hospital has set it up for
the channel, with the patient (first name and UHID), the reading without its "Critical: " (`Systolic BP 192 mmHg`, at most 29
characters), the minutes (`31`) and the time of the last reading as separate variables. It is not built in: the hospital
registers it with its SMS operator (its DLT template; Indian operators commonly cap each variable at 30 characters, which
is why the reading and the minutes are separate and short) and, for WhatsApp, with Meta, then adds it under Administration ›
Notification templates with the key `rpm.alert_escalation`, for example
`HC360 RPM: {{patient}} {{reading}}, unacknowledged {{minutes}} min, last at {{time}}.` On a channel where it is not set up
(or switched off) the page goes in the care team's `rpm.alert` with the reading alone, as the care team was paged; whether
that template is registered with the operator or approved by Meta is the hospital's to check, not something HC360 knows.
The in-app notice reads `Critical alert not acknowledged: <first name> (<UHID>)`, its body saying how long and to whom;
for a restricted patient `Critical alert not acknowledged: Restricted patient (<UHID>)`, with no reading.

A job that was stopped climbs straight to the level due. Each level is recorded on the alert (`escalations`) and audited
(`rpm.alert_escalated`, Critical, with the level, how long, how many were paged and told, and who could not be reached; the
summary is cut to the audit column's 1000 characters). Acknowledging or resolving the alert stops it, and so do pausing and
ending the enrolment; a warning that turns critical starts the clock then. An alert raised more than a day ago is not
escalated (older than the ladder, or the jobs were down a day); it stays first in the queue.

Each level is claimed in the database, never in memory: the alert's new level is saved with the version it was read at
(`xmin`), in the transaction that queues the level's SMS and WhatsApp, stores its in-app notices (`user_notifications`, the
same database) and writes its audit entries. A second server climbing the same alert, or an acknowledgement or a reading
saved meanwhile, makes that save fail and nothing of the level is kept or sent; the next pass reads the alert again. A
restarted server finds the level on the alert and its notices stored: only the live push to the bell follows the commit. One
alert that fails in a pass is logged by its id (never with patient data) and the pass goes on with the others.

A reading saved while the job climbs the same alert (readings recur on the alert, and so change its row version) is not
refused: ingestion evaluates the batch again against what is stored, up to 3 times, before it answers 409
(`RpmIngestionService.MaxAttempts`). A nurse's acknowledgement made at the same moment as a climb still gets the platform's
409 and is repeated.

**On upgrade.** The first pass after an upgrade climbs the alerts that are open and critical at that moment, raised in the
last day, as an alert unacknowledged for that long deserves: they are unacknowledged critical alerts, and each goes to the
level its age calls for. The demo seed's critical alerts are stored as already escalated (level 2), so a demo or test server
never pages whatever the time of day. If a hospital does not want the burst on upgrade, it acknowledges or resolves what is
open first.

## Lists and restricted records

The video consultation list, the monitoring worklist and the alert queue show a patient whose chart the caller may not
open (`PatientAccessGuard.WithheldChartsAsync`) as the doctor's worklist and the bed board do (EHR-07,
`WorkListPrivacy`): a restricted (VIP) record as "Restricted patient"; a record in a sensitive category the caller does
not hold by name. Either way an alert's reading goes (`readingType`, `value`, `unit` and `notes` empty, `message`
"Restricted record" or "Confidential record"); the UHID, times, status, kind and severity stay, so the work is seen and
done. Opening the consultation, the enrolment, its readings or trends follows the chart's rule as before,
break-the-glass included (`VirtualCareWorkListPrivacyTests`).

## Events handled

| Event | Effect |
|---|---|
| `AppointmentBooked` (`IsTelehealth`) | creates the session and queues `telehealth.link` in the booking's transaction (idempotent per appointment) |
| `AppointmentCancelled` | cancels the not-yet-started session, invalidates the link, tells waiting clients |
| `VisitCreated` (Patients) | links the visit to the appointment's session |
| `PrescriptionSharedWithPatient` (Clinical) | for a teleconsultation visit: `prescription.shared` to the patient by SMS, at the moment Clinical sends the WhatsApp message it sends for every OP prescription — at signing, or, where the hospital requires the doctor's DSC, once signed with it; once per prescription |
| `PatientsMerged` (Patients) | in the merge's transaction, across facilities: the duplicate's enrolments with their readings and alerts, the devices assigned to it and its telehealth sessions move to the surviving record, so its charts, alerts and shared record (FHIR) hold everything measured under the duplicate and its devices go on filing readings under the survivor. Set-based statements (readings run to thousands), so one audit entry `virtualcare.records_moved` names the enrolments, alerts, devices and sessions moved and the number of readings (a reading belongs to its enrolment). An enrolment moves as it is: if both records were enrolled in one programme, the survivor has two open enrolments in it for the care team to close one |

No events are raised. Real time: `telehealth.changed` on `Topics.Facility(facilityId)` (`{ id, status, practitionerId }`).

## Notifications

| Template | Channels | Recipient |
|---|---|---|
| `telehealth.link` | SMS, WhatsApp | patient — values name, doctor, time, link, hospital; not sent when the record is in a protected category and another active patient shares the mobile number (`sent` is false; the patient joins from the patient portal) |
| `rpm.alert` | SMS (default), WhatsApp (seeded here) | care team — patient, reading, time; also an escalation's page to the head of department on a channel where `rpm.alert_escalation` is not set up, with the reading alone |
| `rpm.alert_escalation` | SMS, WhatsApp (not built in: the hospital registers it, see Escalation) | head of department — patient, reading (at most 29 characters), minutes, time |
| `rpm.device_silent` | SMS, WhatsApp (seeded here) | patient — name, device, since |
| `prescription.shared` | SMS (seeded here); WhatsApp (default) is sent by Clinical | patient — name, doctor, date |

## Background job

`VirtualCareJobs` (only when `PlatformOptions.RunsJobs`). Every minute: climbs the escalation levels due of critical
alerts nobody acknowledged (`VirtualCareMonitor.EscalateUnacknowledgedAsync`, across facilities, each level claimed in
the database, above). Every 15 minutes: marks unstarted sessions `Missed` one hour after their end; raises a
`DeviceSilence` alert once per silence for assigned devices of active enrolments with no contact for
`rpm.deviceSilenceHours`, nudges the patient and notifies the care team in-app. Each facility's threshold is applied in
the query, the longest silent first, at most 200 a round (the rest at the next round), so devices merely quiet for a
while never fill the batch and keep a real silence from alerting (`DeviceSilenceSweepTests`).

Audit: `rpm.alert_escalated` (Critical) for each level an unacknowledged critical alert climbs, beside the alert's own data
audit.

## Settings

| Key | Default | Meaning |
|---|---|---|
| `telehealth.iceServers` | `[{"urls":["stun:stun.l.google.com:19302"]}]` | RTCIceServer array (STUN/TURN with username/credential); may be stored as a secret |
| `telehealth.earlyJoinMinutes` | 30 | waiting room opens this long before the start |
| `rpm.deviceSilenceHours` | 24 | silence alert threshold (1–720) |
| `rpm.alertEscalationMinutes` | 15 | minutes a critical alert may stay unacknowledged before each level of its escalation (5–240); lengthening it, or clearing it, waits for a second administrator (`SettingGuard`) |
| `portal.baseUrl` | — | the hospital's public https address, base of the join link |

`portal.baseUrl` is the hospital's public https address (for example `https://care.nanahospitals.in`); patient links are `{base}/portal/...`.
It is read through the Platform helper `PortalAddress`, shared with Engagement, Scheduling and printed QR codes.

## Permissions

| Permission | Default roles |
|---|---|
| `telehealth.sessions.read` | Doctor, Nurse, FrontOffice, HospitalAdmin |
| `telehealth.sessions.manage` | Doctor, Nurse, FrontOffice |
| `telehealth.consult` | Doctor |
| `rpm.read` | Doctor, Nurse |
| `rpm.manage` | Doctor, Nurse, HospitalAdmin |
| `rpm.alerts.manage` | Doctor, Nurse |
| `rpm.alerts.escalation` | HospitalAdmin |

## Seed data

* Always: programmes `HTN`, `DM`, `CARD`, `POSTDC`; templates listed above.
* `SeedDemoData` only: video sessions for demo telehealth appointments (no SMS); two monitored patients —
  hypertension with a BP monitor (two weeks, twice daily, one critical reading) and cardiac care with a pulse oximeter
  and weighing scale (SpO2 dipping to 91 % today) — with their alerts. Demo device keys are discarded; rotate a key to
  connect a real device.
