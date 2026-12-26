# Engagement module (healthcare CRM, campaigns, feedback, portal preferences)

Project: `src/server/Modules/HyFib.HealthCare360.Modules.Engagement` · schema `engagement` · depends on Platform,
Patients, Clinical and Pharmacy (layer 6). It covers these SRS requirements:
* **CRM-01..05**: leads, follow-up calls (including those it creates and reminds by itself), consent-only SMS/WhatsApp
  campaigns, patient 360°, referring doctors.
* **FB-01..04**: feedback forms (QR, kiosk, portal, SMS link), low-score complaints, complaint handling and escalation,
  analytics.
* **PP-05/06**: portal feedback and communication preferences.

Patient consents are the Patients module's `PatientConsent` records, so each patient's consent history stays in
one place. Engagement never keeps its own copy.

## Permissions

| Permission | Default roles | Purpose |
|---|---|---|
| `crm.leads.manage` | CrmExecutive, HospitalAdmin, FrontOffice | Capture and work leads; convert them to patients and appointments |
| `crm.followups.manage` | CrmExecutive, HospitalAdmin | Follow-up call worklist, reminders, staff-captured feedback, feedback links |
| `crm.campaigns.manage` | CrmExecutive, HospitalAdmin | Draft campaigns, preview consented audiences, view delivery |
| `crm.campaigns.send` | CrmExecutive, HospitalAdmin | Ask to schedule a campaign, hold and cancel sending |
| `crm.campaigns.approve` | HospitalAdmin | Approve a campaign someone asked to schedule: never its author (who wrote or last edited it) nor the one who asked (MAKER-CHECKER.md, slice 14) |
| `crm.referrals.manage` | CrmExecutive, HospitalAdmin | Referring doctors and referral analytics |
| `crm.patient360.read` | CrmExecutive, HospitalAdmin | Patient 360° view |
| `feedback.read` | CrmExecutive, QualityManager, HospitalAdmin | Responses and analytics |
| `feedback.manage` | CrmExecutive, QualityManager, HospitalAdmin | Forms and QR codes, staff-captured feedback, feedback links |
| `feedback.complaints.manage` | CrmExecutive, QualityManager, HospitalAdmin | Complaint handling; receives new-complaint alerts |
| `feedback.complaints.escalations` | QualityManager, HospitalAdmin | Receives the alert when a complaint passes its deadline unresolved (an alert, not access) |

Portal endpoints use the Patients module's `portal.access` and are always limited by `PortalPatientScope`. Public
endpoints are anonymous and use the Platform's `"public"` rate limit (60 requests a minute per client).

## Endpoints

All list endpoints accept `page, pageSize, search` and return `{ items, page, pageSize, totalCount }`. Enum columns
are stored as text, so lists never sort by an enum in SQL; priorities and statuses are ranked explicitly.

### Leads (`/api/v1/crm/leads`, `crm.leads.manage`)
| Method | Path | Body → Response |
|---|---|---|
| GET | `/` | filters `status, source, ownerUserId, mine, dueOnly, includeClosed` (default: open leads only). `search` matches the lead number, name or the last digits of the mobile number. Due call-backs come first, then the newest → `LeadListItem` (phone masked, `isFollowUpDue`) |
| GET | `/{id}` | → `LeadDetail` with activities (newest first) |
| POST | `/` | `SaveLeadRequest {name, phone, email, gender, ageYears, city, source, sourceDetail, campaignId, referringDoctorId, interestDepartmentId, interestPackage, notes, ownerUserId, nextFollowUpAt, confirmedNotDuplicate}` → 201 `LeadCreated {id, leadNumber, existingPatientId}`. Returns 409 `lead.duplicate` `{leadId}` when an open lead already has this mobile number. `existingPatientId` hints that the caller is already registered |
| PUT | `/{id}` | same body with `version` → 204 |
| POST | `/{id}/activities` | `AddLeadActivityRequest {type: Call\|Sms\|WhatsApp\|Email\|Visit\|Note, occurredAt, outcome, notes, nextFollowUpAt}` → 201. Any contact except a note moves a New lead to Contacted |
| POST | `/{id}/status` | `ChangeLeadStatusRequest {status, lostReason}` → 204. Lost needs a reason. A lost lead reopens only as New or Contacted. Converted is reached only through `/convert` |
| POST | `/{id}/convert` | `ConvertLeadRequest {patientId \| registerPatient {gender, dateOfBirth \| ageYears, confirmedNotDuplicate, notDuplicateReason, notDuplicateOf[]}, appointmentId}` → `LeadConversion {leadId, patientId, uhid, appointmentId}`. Registering a patient goes through `PatientRegistrationService`, which applies its duplicate check under its lock (409 with candidates); confirming the lead is somebody else takes a reason of at least 10 characters and names the records shown (`notDuplicateOf`; without them the matches are shown again, 409), audited with those records ([patients.md](patients.md#registration-and-likely-duplicates)). It also needs `patients.register`, so the CRM screen is never a side door around Patients |
| POST | `/from-camp/{campId}` | also `camps.records.manage` → `CampLeadsAdded {added, alreadyInCrm, notAgreed, withoutPhone}`. Follows the pharmacy feature's switch |

**From a medical camp** (`CampLeadService`). The people of a camp who agreed to be called become leads of source *Health
camp*, with the camp's name, place and day as the source detail, and no owner yet. A lead gets the name, age and phone
numbers. Vital signs and the Aadhaar number stay in the camp's records, since whoever works leads (the front office too) may
not see those. Each person is added once (`leads.camp_visitor_id`), whatever became of the lead since, and not at all while an
open lead has the same name and mobile number. It can be run again as more people are recorded.

### Follow-up calls (`/api/v1/crm/follow-ups`, `crm.followups.manage`)
| Method | Path | Body → Response |
|---|---|---|
| GET | `/` | filters `status, type, priority, assigneeUserId, mine, overdueOnly, includeClosed, dueFrom, dueTo`. `search` matches the UHID or the name. High priority first, then due date → `FollowUpListItem` (phone masked, `reminderSentAt`). A restricted (VIP) patient the user may not open is named by initials, "R. K. S. (restricted)", the UHID kept (EHR-07, FO-3) |
| GET | `/{id}` | → `FollowUpDetail` with the full number to call, `source` and `reminderSentAt`. Applies the restricted-record (VIP) guard and writes a patient-record-access audit |
| POST | `/` | `CreateFollowUpRequest {patientId, visitId, type, dueDate, assigneeUserId, priority, notes}` → 201. The due date cannot be in the past, and the visit must belong to the patient |
| PUT | `/{id}` | `UpdateFollowUpRequest {dueDate, assigneeUserId, priority, notes, version}` → 204 |
| POST | `/{id}/attempts` | `FollowUpAttemptRequest {outcome, notes, nextDueDate}` → 204 |
| POST | `/{id}/cancel` | `{reason}` → 204 |
| POST | `/{id}/remind` | sends the `followup.reminder` message now (SMS, and WhatsApp to a number that opted in once its WhatsApp template is switched on; again, if the job already sent it) and records `reminderSentAt`. It needs an open task, a living patient, an active SMS-updates consent and a mobile number |

Types: `PostConsultation, PostDischarge, Vaccination, ChronicReview, HealthCheckupDue, PaymentDue, Feedback`. Sources:
`Manual` (staff), `Discharge` and `System` (see "Automatic follow-ups" below). The call rules:
* Reached, AppointmentBooked, NotInterested, WrongNumber, Deceased and Other complete the task. `Visited` is set only
  automatically, when the patient came back (the API refuses it as a call outcome).
* NotReachable and CallBackLater keep it open. The next call defaults to tomorrow or the date the patient asked for.
* The **third** NotReachable closes the task, so dead numbers do not clog worklists.
* CallBackLater never uses up the attempts.

### Referring doctors (`/api/v1/crm`, `crm.referrals.manage`)
| Method | Path | Body → Response |
|---|---|---|
| GET | `/referring-doctors` | `activeOnly, from, to, search` → `ReferringDoctorListItem` with `referrals` and `lastReferralAt` in the period, most referrals first |
| GET | `/referring-doctors/{id}` | → `ReferringDoctorDetail` |
| GET | `/referring-doctors/{id}/stats` | `from, to` → `ReferralStats` (counts by IST month, department and visit type). Counts only, never the referred patients |
| GET | `/referrals/unmatched` | `from, to` → the 100 most frequent "referred by" texts that match no doctor, as candidates for a new doctor or an extra spelling |
| POST/PUT | `/referring-doctors[/{id}]` | `SaveReferringDoctorRequest {name, clinic, phone, email, specialty, city, registrationNumber, alternateNames[≤10], notes, isActive, version}`. Returns 409 when the registration number is already used |

Visits record the referrer as free text, so referral counts come from matching that text:
1. The distinct texts of the period (default: the last 12 months, at most 3 years) are grouped in SQL.
2. Each text is matched in memory by `ReferralAttribution`, using the doctor's name and alternate names:
   * Honorifics and punctuation are ignored.
   * A multi-word name may appear inside a longer text ("Dr. R. Kumar, Anna Nagar").
   * A single-word name must match the whole text.
3. Each text counts for **one** doctor: the most specific (longest) matching name wins, then the lowest id.

### Campaigns (`/api/v1/crm/campaigns`)
| Method | Path | Permission | Body → Response |
|---|---|---|---|
| GET | `/` · `/{id}` | manage or send | filters `status, channel`, `search` by name → `CampaignListItem` / `CampaignDetail` |
| GET | `/{id}/delivery` | manage or send | → `CampaignDelivery {recipients, queued, sent, failed, skipped, optedOut}` from the notification logs. `skipped` includes messages the platform suppressed because the number replied STOP on WhatsApp, or never opted in to WhatsApp |
| POST | `/audience-preview?channel=` | campaigns.manage | `SegmentInput {minAge, maxAge, gender, city, lastVisitFrom, lastVisitTo, departmentIds[≤50]}` → `AudiencePreview {count, sample[5] (UHID, masked name, age, city)}`. With `channel=WhatsApp` only patients whose number opted in to WhatsApp, with no STOP in force, count |
| POST/PUT | `/[{id}]` | campaigns.manage | `SaveCampaignRequest {name, channel: Sms\|WhatsApp, templateKey, message (SMS ≤ 480 chars), segment, version}`. Only drafts can be edited |
| POST | `/{id}/schedule` | campaigns.send | `{scheduledAt}` → 202 with the approval (`engagement.campaign_schedule`) after the scheduling checks; the campaign stays a draft until someone other than its author approves (`campaign.author_approves` refuses its author), then it is scheduled and audited `crm.campaign.scheduled`. Editing the draft meanwhile, or the time passing, makes it stale. `CampaignDetail.scheduleAskedAt` while it waits |
| POST | `/{id}/unschedule` | campaigns.send | back to draft before sending starts |
| POST | `/{id}/cancel` | campaigns.send | `{reason}`. Messages already queued are still delivered |

**Consent gate (DPDP Act 2023).** `CampaignAudienceQuery` is always applied, and it is not part of the segment. A
patient is in the audience only when all of these hold:
* They hold a granted, unrevoked `MarketingCommunication` consent, and no later refusal supersedes it.
  `SmsWhatsAppUpdates` consent does **not** count.
* They are active, not deceased, not merged, and have a mobile number.
* They are registered at the facility or have visited it.

The segment filters are then applied:
* Ages are inclusive, and an unknown date of birth is excluded.
* City matching is case-insensitive.
* The "last visit" range uses the patient's most recent non-cancelled visit at this facility, on IST dates.
* Departments match any visit to them at this facility.

Consent is re-checked **at send time**, not only when the campaign is scheduled.

**Scheduling** needs all of the following:
* a future time;
* at least one consenting patient;
* an active English template of the campaign's key and channel, for this facility or for all facilities (messages
  use the facility's own template when it has one). Every version of that template must contain `{{optout}}`;
* the `portal.baseUrl` setting set to an https address.

**Sending.** `CampaignDispatcher` runs every minute on job nodes (`PlatformOptions.RunsJobs`):
* It sends only inside the TRAI promotional window, 10:00–21:00 IST, and that is checked when a message goes, not
  only when it is queued (FO-8): each message lives until the window closes that day (`CampaignSendWindow.TimeLeft`),
  so one the outbox could not send in time (the internet down, a provider failing) is dropped at 21:00, never sent late
  at night; and no batch starts in the window's last 15 minutes (`CampaignDispatcher.LastBatchBefore`). A campaign still
  sending carries on when the window opens the next morning. A message the outbox dropped at the close has its log
  marked not sent (`Suppressed`, "Not sent: it could not go before the promotional window closed…") 15 minutes after,
  so the campaign's delivery report does not count it as still queued.
* It works under a cluster-wide advisory lock.
* Each batch has up to 200 patients and runs in its own transaction, with at most 5 batches per campaign each minute.
* Every message goes through `INotificationService`, the outbox, so it survives internet outages.
* Every message carries a personal opt-out link. A `CampaignRecipient` row records the NotificationLog id and the
  SHA-256 hash of the opt-out token.
* A campaign completes when a batch finds nobody left.

### Patient 360° and opt-out (`/api/v1/crm/patients/{patientId}`)
| Method | Path | Permission | Response |
|---|---|---|---|
| GET | `/360` | crm.patient360.read | `Patient360View` (see below). Applies the restricted-record (VIP) guard, and each view writes a patient-record-access audit |
| GET | `/communications` | crm.patient360.read | `page, pageSize, kind (Message\|Campaign\|FollowUpCall)` → `PagedResult<CommunicationEntry>`, newest first (see below). Same VIP guard, and each page read is audited as patient-record access ("Viewed the CRM communications history") |
| POST | `/marketing-opt-out` | any of crm.campaigns.manage, crm.followups.manage, crm.leads.manage, crm.patient360.read, patients.consents | `{reason}` → 204. It revokes every active marketing grant and records the refusal, even for a patient who never opted in |

`Patient360View` contains:
* identity, with the phone masked;
* visits at this facility: total, last 12 months, first and last visit, last "referred by", visit types, top 5 departments;
* spend across the group: billed, paid, billed in the last 12 months, bill count, last bill;
* feedback: count, average rating, last NPS and sentiment, low scores;
* the last 5 complaints and the open follow-ups;
* communication: marketing and updates consent, when marketing consent last changed, campaigns received, opted out
  by link;
* the lead the patient converted from.

The communications history (CRM-04) merges three sources into one paged timeline:
* **Messages** from the platform notification log (`platform.notification_logs`, read through its
  `(PatientId, CreatedAt)` index): appointment reminders, report-ready and other service messages, with the channel,
  template key, the template's description as its purpose, status, sent and delivered times, and the recipient masked
  as the log stores it. Message text is never returned; the log does not keep it. Logs are limited to the viewer's
  facility (and group-wide ones).
* **Campaigns**: a log row a campaign recipient points to is shown as a campaign message with the campaign's name; a
  recipient the campaign skipped (no log) is shown with status `Skipped` and its skip reason.
* **Follow-up calls**: one line per follow-up task with at least one call attempt, with the attempts, last outcome and
  task status, dated by completion or last change. Attempts are not stored one by one, so this is the latest state.

Each source is read newest first only as far as the end of the requested page, and the rows are merged in
`Patient360Service.Page`; the total is the sum of the sources' counts.

The staff app shows it as the *Communications* section of `/crm/patients/$patientId`, with a kind filter and paging.

### Feedback forms (`/api/v1/feedback/forms`)
| Method | Path | Permission | Body → Response |
|---|---|---|---|
| GET | `/` · `/{id}` | feedback.read or .manage | `activeOnly, type` → `FeedbackFormDto` including `publicToken` and `qrUrl` (`{portal.baseUrl}/portal/feedback/form/{token}`) |
| POST/PUT | `/[{id}]` | feedback.manage | `SaveFeedbackFormRequest {code, title, type: OP\|IP\|Portal\|General, aspects[Doctor\|Nursing\|FrontDesk\|Billing\|Cleanliness\|Food\|Overall], includesNps, allowsComment, introText, thankYouText, departmentId, isActive, version}`. The code must be unique in the facility (409 otherwise), and a form must ask at least one question |
| POST | `/{id}/rotate-token` | feedback.manage | issues a new public token, which retires the old QR posters |

### Feedback responses, links and analytics (`/api/v1/feedback`)
| Method | Path | Permission | Body → Response |
|---|---|---|---|
| GET | `/responses` | feedback.read | filters `formId, departmentId, patientId, channel, sentiment, lowOnly, from, to` → `FeedbackResponseListItem` (average rating, sentiment, low flag, complaint number, `isAnonymous`; the comment is not included) |
| GET | `/responses/{id}` | feedback.read | → `FeedbackResponseDetail`. A linked patient's UHID and name are shown, and the view is audited. A restricted (VIP) patient's response opens only to staff who may open the record (403 `patient.restricted`, FO-3) |
| POST | `/responses` | feedback.manage or crm.followups.manage | `StaffFeedbackRequest {formId, patientId, visitId, ratings, nps, comment, wantsCallback, contactPhone}` → 201. The channel is Staff, for example during a follow-up call |
| POST | `/invitations` | feedback.manage or crm.followups.manage | `SendFeedbackLinkRequest {patientId, visitId, formId}` → 202 `{invitationId}`. Sends a personal link for one of the patient's visits here. The OP or IP form is chosen from the visit type |
| GET | `/analytics` | feedback.read | `from, to, formId, departmentId` → `FeedbackAnalytics` |

`FeedbackAnalytics` contains:
* responses and NPS;
* the average rating: the mean of each response's own average, so every response weighs the same;
* low scores;
* the average of each aspect;
* counts by sentiment and by channel;
* a monthly IST trend of responses, NPS, average and low scores;
* scores by department;
* complaints: raised, open, overdue, resolved, average turnaround hours, and the percentage resolved within the SLA.

### Complaints (`/api/v1/feedback/complaints`, `feedback.complaints.manage`)
| Method | Path | Body → Response |
|---|---|---|
| GET | `/` | filters `status, priority, source, departmentId, ownerUserId, mine, openOnly, overdueOnly, from, to`. `search` matches the complaint number. Open first, then high priority, then the nearest deadline → `ComplaintListItem` (`isOverdue`, `turnaroundHours`, `escalatedAt`) |
| GET | `/{id}` | → `ComplaintDetail` (`escalatedAt`). Audited when a patient is linked |
| POST | `/` | `CreateComplaintRequest {source: WalkIn\|Phone\|Email\|Portal, patientId, departmentId, category, description, contactName, contactPhone, priority, ownerUserId}` → 201. Feedback complaints are only raised automatically |
| PUT | `/{id}` | `UpdateComplaintRequest {ownerUserId, priority, departmentId, category, version}`. A new owner is notified in-app |
| POST | `/{id}/status` | `{status, note}`. Allowed moves: Open → InProgress; Open or InProgress → Resolved (a resolution note is required); Resolved → Closed; Resolved → InProgress (reopen, a reason is required, and the reopen is counted) |

The resolution SLA is **24 h for High and 72 h for Normal** priority, counted from when the complaint is raised.
Raising the priority tightens the deadline, and lowering it never extends a deadline already promised. Turnaround is
measured from raised to resolved.

**Escalation (FB-03).** A complaint still Open or InProgress after its deadline is escalated once, by the background
job within 15 minutes: `escalatedAt` is set, the holders of `feedback.complaints.escalations` at the facility get a
warning ("Complaint … escalated: past its deadline"), its owner is told too, and `feedback.complaint.escalated`
refreshes open screens. The alerts carry the number, source and area, never the description. A complaint reopened
after an escalation is not escalated again.

### Public, anonymous (`/api/v1/public`, `"public"` rate limit)
| Method | Path | Behaviour |
|---|---|---|
| GET | `/feedback/forms/{token}` | QR or kiosk form → `PublicFeedbackForm {title, introText, aspects, includesNps, allowsComment, hospital}` |
| POST | `/feedback/forms/{token}?kiosk=` | header `X-HC360-Proof` (below); `SubmitFeedbackRequest {ratings, nps, comment, wantsCallback, contactPhone}` → `FeedbackReceipt {thankYou, complaintNumber}`. Anonymous (channel QrCode or Kiosk); the complaint number is returned only when a call-back was requested |
| GET | `/feedback/invitations/{token}` | the form of a personal link. Returns 422 `feedback.link_used` or `feedback.link_expired` (14 days) |
| POST | `/feedback/invitations/{token}` | header `X-HC360-Proof` (below); submits once, linked to the patient and the stay (channel SmsLink). The link is used up in the same transaction, and a unique index turns a double submit into a 409 |
| GET | `/unsubscribe/{token}` | → `{alreadyOptedOut}`. GET never changes anything, because SMS apps and link scanners pre-fetch links |
| POST | `/unsubscribe/{token}` | revokes marketing consent and marks the campaign message as opted out. Repeating it is harmless (204) |

Sending feedback (both POSTs above) needs a solved proof-of-work challenge (SRS SEC-06): `POST /api/v1/public/challenge
{action: "feedback"}`, solved, in `X-HC360-Proof: {challenge}:{nonce}`. A missing, wrong, spent or too easy proof gets
403 `request.check_failed` ("We could not complete this request. Please try again."), and the portal then solves a fresh
challenge and tries once more. The body is validated first: a 400 neither spends the proof nor counts as a failure,
while an unknown, used or expired link does, and every 3 failures from an address ask more work of it (SECURITY.md,
"Anti-automation on the portal"). Opting out does not ask for a proof.

What the public endpoints never do:
* They never return anything about a patient: no name, UHID or number.
* An unknown or malformed token gets one generic 404 ("This link is not valid."). Tokens are checked for shape
  (16–64 URL-safe characters) before any database lookup.

### Patient portal (`/api/v1/portal`, `portal.access`)
| Method | Path | Body → Response |
|---|---|---|
| GET | `/feedback/forms` | active Portal forms of every active facility (form, hospital name) |
| POST | `/feedback` | `PortalFeedbackRequest {patientId, formId (Portal or General), visitId, ratings, nps, comment, wantsCallback, contactPhone}` → `{responseId, thankYou, complaintNumber}`. The visit must be the patient's own visit at that hospital |
| GET | `/feedback?patientId=` | the patient's feedback with complaint number and status (latest 100) |
| GET | `/communication-preferences?patientId=` | → `CommunicationPreferences {marketing, updates, marketingChangedAt, updatesChangedAt, whatsApp, whatsAppChangedAt, whatsAppEditable}`. `whatsApp` is the number's WhatsApp choice (opted in, no STOP in force); `whatsAppEditable` is true only when signed in with the patient's own number |
| PUT | `/communication-preferences` | `{patientId, marketing, updates, whatsApp?}` → 204. Only actual changes are recorded (given or withdrawn "via patient portal"). `whatsApp` true records a portal opt-in for the number and lifts a STOP it sent; false records an opt-out, as a STOP does; left out, nothing changes. Changing it from another number is 422 `portal.whatsapp_not_holder`. Consent is given only by the patient (FO-5): switching marketing or updates on needs a sign-in that identifies the patient (`PortalPatientScope.SignInIdentifiesAsync`: their verified number, no other patient on it), otherwise 422 `portal.consent_patient_only` and nothing changes; switching off works from any account that sees the patient, as easily as giving it |

Every patient id is checked with `PortalPatientScope`: the verified mobile number's family records only. Any other id
gets 403 `portal.patient_denied`.

## Feedback rules (unit-tested)
* **Low score** (FB-03): any aspect rated 2 or less, or an NPS of 6 or less. A low score automatically creates a
  complaint (source Feedback) in the same transaction and alerts `feedback.complaints.manage` holders. Priority is
  **High** for a 1-star rating or an NPS of 3 or less, otherwise Normal. The complaint is routed to the visit's
  department, else the form's department.
* **Call-back.** When the patient asked for a call-back, their number is stored on the response and the complaint, and
  the `complaint.acknowledged` SMS gives them the complaint number. Anonymous feedback stores nothing else about the
  person.
* **NPS** is % promoters (9–10) minus % detractors (0–6), to one decimal.
* **Sentiment** (`SentimentAnalyzer`) is rule-based and offline, so comments never leave the server:
  * An English and common Hinglish/Tamil word list scores ±2 per word.
  * A negation ("not", "nahi", "illa") flips the next sentiment word within three words.
  * The ratings add (average − 3) × 2, and the NPS adds +2 (9–10) or −2 (0–6).
  * A total of 2 or more is Positive, −2 or less is Negative, and anything between is Neutral.
* **Answers must fit the form.** Only the form's aspects can be rated, each 1–5. NPS and comment are accepted only
  when the form asks for them, and at least one question must be answered.

## Automation (domain event handlers, run inside the raiser's transaction)
| Event (raised by) | Handler effect |
|---|---|
| `PatientDischarged` (Inpatient) | See "After a discharge" below |
| `AppointmentBooked` (Scheduling) | Open leads with the patient's mobile number are marked converted, but only when the names match (`LeadMatching`: same first name, or the same initial plus a shared word), because families share numbers. Open PostConsultation, Vaccination, ChronicReview and HealthCheckupDue follow-ups complete as AppointmentBooked when the appointment is no more than 30 days before their due date (or after it); an earlier appointment, likely for something else, leaves them open. This is not counted as a call attempt |
| `EncounterSigned` (Clinical) | See "Automatic follow-ups": settles reviews, adds the consultation's follow-up and the chronic review |
| `EncounterAmended` (Clinical) | See "Automatic follow-ups": keeps the consultation's follow-up in step with the amended date |
| `ImmunizationRecorded`, `ImmunizationEnteredInError` (Clinical) | See "Automatic follow-ups": the next dose's reminder |
| `HealthCheckupCompleted` (Clinical) | See "Automatic follow-ups": settles "check-up due" tasks and schedules the next check-up |
| `BillFinalized`, `BillCancelled`, `PaymentReceived`, `RefundPaid` (Billing) | Append-only `PatientSpendEntry` rows (with the facility), one per bill, cancellation, receipt or refund, idempotent, for the net 360° spend |
| `PatientsMerged` (Patients) | Follow-ups, feedback, invitations, complaints, spend, converted leads and campaign recipients are re-pointed to the surviving patient in all facilities. Where the survivor already received a campaign, the duplicate's row is kept |
| `WhatsAppOptOutChanged` (Integrations, once per new STOP or START reply) | Marketing consent of every patient registered with the number (not merged duplicates) changes as described in "WhatsApp STOP and START" below. The number's WhatsApp opt-out itself is kept by the platform |

**WhatsApp STOP and START** (`WhatsAppReplyConsent`, unit-tested). A reply comes from a number, not from a patient, and
families share numbers, so only real changes are recorded, dated when the reply was sent, with no staff user:
* **STOP** withdraws an active `MarketingCommunication` consent: every grant is revoked (reason "Withdrawn via WhatsApp
  STOP reply") and a refusal with the same note is recorded. A patient with no active marketing consent gets no
  record. `SmsWhatsAppUpdates` consent is not changed: SMS updates continue, and the platform stops WhatsApp messages.
* **START** records a grant ("Given again via WhatsApp START reply") only when the patient's latest marketing record is
  the refusal a STOP recorded. So START gives back exactly what a STOP took: it never creates marketing consent the
  patient had not given, and never overrides a choice made another way (portal, staff, the campaign opt-out link).
  Marketing consent is otherwise given only through the portal or by staff with the patient.
* **Idempotent and order-safe.** A marketing record dated after the reply wins over it, so a replayed or late webhook
  changes nothing; handling the same reply twice records nothing more.

**After a discharge.** The handler never fails the discharge for an Engagement reason. A missing form, consent,
mobile number or portal address only skips the survey, and the reason is logged. The handler does two things:
* **Follow-up call.** It adds a PostDischarge call due **2 days after the IST discharge date**:
  * The call is idempotent per admission (`discharge:{admissionId}`).
  * The priority is High for LAMA, DAMA and absconded patients.
  * No call is made for Expired discharges or deceased patients.
* **Feedback link.** It sends a personal IP feedback link by SMS, and on WhatsApp to a number that opted in once that
  template is switched on (`feedback.request`). The link is single use, valid
  for 14 days, and at most one is sent per form and stay. It is sent only when all of these hold:
  * the patient has an active SMS-updates consent and a mobile number;
  * the discharge is not Expired or Absconded;
  * `portal.baseUrl` is set.

No events are raised by this module.

## Automatic follow-ups (CRM-02, `FollowUpAutomation`, unit-tested)
Clinical events start follow-ups with source `System`, each keyed by what started it (one per consultation, dose,
chronic-care visit or check-up), so a replayed event adds nothing. They go to the facility's worklist unassigned, for
a lead to assign. Nothing is started for a deceased, inactive or merged patient. Task notes carry no clinical details
(no diagnosis, no advice), because the CRM team does not see the chart; a vaccination note names the vaccine.
* **After a consultation.** A signed encounter (not an in-patient note) with a follow-up date after the visit adds a
  PostConsultation task due on that date, linked to the visit so the reminder names the doctor. An amendment keeps it
  in step: a date added starts the task, a changed date moves it, and a removed date cancels it. A closed task is never
  reopened.
* **Vaccination.** A dose with a next-due date after today adds a Vaccination task due then. A later dose of the same
  vaccine (same card code, or the same name without codes) completes it as `Visited`; a dose transcribed out of order
  closes only reminders of older doses. A dose marked as entered in error cancels the reminder it started.
* **Chronic review.** When a patient with a chronic problem (a non-differential diagnosis with status Chronic) is seen,
  any earlier automatic chronic review is cancelled as replaced, and the next one is due `crm.chronicReviewMonths`
  (3) months after the visit, unless the doctor asked to see the patient on or after that date.
* **Check-up due.** A completed health check-up completes the patient's open "check-up due" tasks and adds the next
  one `crm.healthCheckupRecallMonths` (12) months later. Corporate check-ups start no recall: the employer arranges them.
* **A visit settles reviews.** A signed encounter completes open PostConsultation and ChronicReview tasks falling due
  within 30 days as `Visited`. A vaccination needs its dose and a check-up the check-up, so a visit leaves those open.

**Reminders.** Once a day, in the campaign window (10:00–21:00 IST), the job sends the `followup.reminder` message (SMS,
and WhatsApp as the feedback link) for open
PostConsultation, Vaccination, ChronicReview and HealthCheckupDue tasks due within `crm.followUpReminderDays` (2) days,
whoever created them. It is sent once per task (`reminderSentAt`, also set by the staff "remind" action), as one
message per patient when several tasks fall due together, naming the earliest date. Moving a task to a new date, by
staff or by an amended note, makes it due for a new reminder. It needs a living patient, a
mobile number and an active SMS-updates consent; otherwise the task stays for the call, and the patient is checked
again the next day.

## Background jobs
* `CampaignDispatcher`: see Campaigns above.
* `EngagementJobs`, every 15 minutes: complaint escalation (see Complaints) and, once a day, the follow-up reminders.
  Each pass holds a PostgreSQL advisory lock for its transaction, so two job nodes never act twice.

Both return immediately on API-only nodes.

## Notifications
| Template key | Channel | When |
|---|---|---|
| `campaign.message` | SMS, WhatsApp | campaign messages: `{{message}}` plus the mandatory `{{optout}}` link. Seeded here |
| `complaint.acknowledged` | SMS, WhatsApp | a low-score complaint when the patient asked for a call-back: `{{reference}}`. Seeded here; the WhatsApp template not in use until Meta approves it |
| `feedback.request` | SMS, WhatsApp | personal feedback link: `{{link}}` = `{base}/portal/feedback/{token}`. Platform default; the WhatsApp template not in use until Meta approves it, and then sent only to numbers that opted in |
| `followup.reminder` | SMS, WhatsApp | follow-up due, from staff or the reminder job: `{{doctor}}, {{date}}, {{link}}` (`{base}/portal/`, the portal home). Platform default; on WhatsApp as `feedback.request` |

All of them are written in the patient's language (Hindi or Tamil, with that language's template when the hospital has
one), English otherwise. The complaint acknowledgement names no one: it goes to the number the person typed.

Campaign opt-out links are `{base}/portal/unsubscribe/{token}` and form QR codes `{base}/portal/feedback/form/{token}`.

In-app notifications: a new complaint goes to `feedback.complaints.manage` holders (a warning when the complaint is
High priority), a complaint assignment goes to the new owner, and an escalation goes to `feedback.complaints.escalations`
holders and the owner. Real-time: `feedback.complaint.created` and `feedback.complaint.escalated` to the facility.
Notifications carry the complaint number and area, never the patient's comment.

## Settings
| Key | Default | Meaning |
|---|---|---|
| `crm.followUpReminderDays` | 2 | days before a follow-up's due date when the patient is reminded (0–14) |
| `crm.chronicReviewMonths` | 3 | months from a chronic patient's visit to the next review (1–12) |
| `crm.healthCheckupRecallMonths` | 12 | months from a health check-up to the next one (3–36) |
| `portal.baseUrl` | — | the hospital's public https address, base of patient links |

The follow-up settings are per facility or global; a value out of range is clamped, and one that is not a number is
ignored.

`portal.baseUrl` is the hospital's public https address (for example `https://care.nanahospitals.in`); patient links are `{base}/portal/...`.

It is set per facility or globally and read through the Platform helper `PortalAddress`, shared with Scheduling,
Telehealth and the QR codes of printed prescriptions and reports: a bare host name is read as https, a trailing
`/portal` is ignored, and a plain http, credential-bearing or malformed value reads as "not configured".

## Number series
| Key | Format | Reset |
|---|---|---|
| `crm.lead` | `{FAC}LD{YY}{SEQ:5}` | yearly |
| `feedback.complaint` | `{FAC}CMP{YY}{SEQ:5}` | yearly |

## Seed data (`EngagementSeeder`, order 130, idempotent, never re-creates deleted rows)
* Per active facility, four forms with NPS and comment:
  * `OPD`: out-patient; Doctor, Nursing, Front desk, Billing, Cleanliness, Overall.
  * `IPD`: in-patient; Doctor, Nursing, Food, Cleanliness, Billing, Overall.
  * `PORTAL`: Doctor, Front desk, Billing, Overall.
  * `QR-GEN`: general QR posters; Cleanliness, Front desk, Overall.
* All-facility English templates `campaign.message` (SMS and WhatsApp) and `complaint.acknowledged` (SMS, and
  WhatsApp stored "Not in use" until the hospital switches it on).
* **Before go-live**, set each SMS template's DLT template id and each WhatsApp template name.

## Tables (`engagement` schema)
`leads`, `lead_activities`, `follow_up_tasks`, `referring_doctors`, `campaigns`, `campaign_recipients`,
`feedback_forms`, `feedback_responses`, `feedback_invitations`, `complaints`, `patient_spend_entries`.

Notable columns and constraints:
* `follow_up_tasks`: unique (source, source_reference, type) for automatic tasks; `reminder_sent_at`.
* `complaints`: `escalated_at`.
* `campaign_recipients`: unique (campaign, patient) and unique opt-out token hash.
* `feedback_forms`: unique public token.
* `feedback_invitations`: unique token hash.
* `feedback_responses`: unique `invitation_id`.
* `patient_spend_entries`: unique (kind, source id).

Append-only tables are `[NotAudited]`: `campaign_recipients`, `feedback_invitations`, `patient_spend_entries`. Schema
changes come with an EF migration in `src/server/HyFib.HealthCare360.Server/Persistence/Migrations` (the last one here:
`FollowUpRemindersAndComplaintEscalation`).

## Security and privacy
* Marketing is consent-only, enforced in one tested query and re-checked at send time. Withdrawing is one tap: the
  SMS opt-out link, the portal, or a STOP reply on WhatsApp. Staff can also record an opt-out. Every change is a
  consent record with its source. A campaign message already queued when the number replies STOP is not sent on
  WhatsApp either (the platform suppresses it at delivery).
* **WhatsApp needs an opt-in on top of consent** (INT-WA). A WhatsApp campaign's audience (`CampaignAudienceQuery.
  ReachableOnWhatsApp`) includes only patients whose number has a recorded WhatsApp opt-in (desk, portal or START) and
  no STOP in force; follow-up reminders and feedback requests check the patient's `SmsWhatsAppUpdates` consent here,
  and the platform sends them on WhatsApp only to opted-in numbers (the SMS still goes). Bills, reports and other
  messages about the patient's own care need no opt-in. The rule and its sources are in
  [integrations.md](integrations.md#opt-in-tracking).
* Personal feedback and opt-out tokens are 128-bit random values and are stored only as SHA-256 hashes. QR tokens
  identify a form, never a person, and can be rotated.
* Lists show masked mobile numbers, and the follow-up worklist names a restricted (VIP) patient the user may not open
  by initials (FO-3). Opening a follow-up, a linked feedback response, a linked complaint or the 360° view is audited as
  patient-record access, and follow-ups, linked feedback responses and the 360° view apply the VIP restricted-record
  guard.
* When a patient's death is recorded (`PatientDeceased`), their open follow-up calls are cancelled ("Closed when the
  patient's death was recorded.", audited as `crm.followups_closed_at_death`), so the call centre does not ring the
  family (FO-4).
* A family member on a number the family shares, or seeing a patient through a family link, can withdraw the patient's
  messaging consent in the portal but not give it (FO-5): the sign-in says someone in the family holds the phone, not
  that the patient is the one asking.
* All data is facility-scoped except Patients' group-wide identity and the spend read model. Leads, campaigns,
  complaints and so on of another facility return 404.

## Known limitations (for maintainers)
* Spend is net: cancelled bills (`BillCancelled`) drop out and refunds paid out (`RefundPaid`) reduce the amount
  paid. Rows record the facility, but the 360° view shows the patient's spend across all facilities, like the
  patient's identity.
* Lead conversion with a new registration saves the patient, through the Patients service's own transaction, before
  the lead. If the second save fails, the patient exists and the conversion can be retried with `patientId`.
* Automatic follow-ups:
  * A dose marked as entered in error cancels its own reminder but does not reopen the earlier reminder it closed.
  * An amended note moves or cancels its open follow-up, but does not reopen a closed one or revisit the chronic
    review, which the next visit reschedules.
  * A discharge summary's follow-up date starts nothing yet; the post-discharge call covers the first days.
  * Reminders run once a day: a task created after that day's pass, due within the reminder days, is reminded the next
    day, or on its due date.
  * The escalation alert is sent after the escalation is saved, so a failure in between loses the alert but never
    alerts for an escalation that did not happen.
