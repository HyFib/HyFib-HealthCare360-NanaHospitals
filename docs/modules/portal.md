# Patient Portal (web app)

Project: `src/web/apps/portal` · package `@hc360/portal` · served at `/portal/` by the HC360 server, on an address of its
own: port 7361 (`HealthCare360:PortalHttpsPort`), where the staff app's is 7360. That address serves the portal and its
API only, and the staff app's address sends `/portal/...` there (SECURITY.md, "Separate addresses"). The build goes to
`src/server/HyFib.HealthCare360.Server/wwwroot/portal`, and the server's fallback `/portal/{**path}` returns its
`index.html`. It covers the SRS Patient Portal requirements **PP-01..06**, patient-side telehealth (**TEL-01..05**)
the public checks of printed documents (**ERX-04**, **LIS-07**), and food ordered to the bed from the QR card at the bed
(**CAN-05**).

It is mobile-first, in English, Hindi and Tamil (switchable at any time) and built to WCAG 2.2 AA: 44 px or larger
tap targets, visible focus, headings that take focus after navigation, status never shown by colour alone, and
reduced motion respected.

## Stack and layout

It uses the same stack as the staff console: React 19, TanStack Router (file routes, `basepath: '/portal'`), TanStack
Query, Fluent UI 9, react-hook-form with zod, and `@hc360/core` and `@hc360/ui`. It adds no third-party packages; the
i18n is a small typed dictionary.

| Folder | Contents |
|---|---|
| `src/routes` | File routes. `_auth` holds the signed-in pages. `_open` holds pages anyone can open, which show the signed-in frame when a patient is signed in. `feedback`, `unsubscribe`, `telehealth` and `room-order` are standalone link pages |
| `src/shell` | Frame (header, bottom or side navigation, footer), family-member switcher, language menu, connection banner |
| `src/modules/<feature>` | API query options, labels, pure helpers, feature components, print templates |
| `src/components` | Shared building blocks: links, list rows, notices, sheets, choice cards, document actions |
| `src/i18n` | `messages/<feature>.ts` (English, Hindi and Tamil side by side), formatters in hospital time (IST) with Indian digit grouping |
| `src/lib` | API client (`clientType: 'portal'`), session, errors, payments, printing, PDF downloads, link tokens |

Commands (run from `src/web`): `pnpm --filter @hc360/portal dev` (port 5361, proxies `/api`, `/hubs` and `/health` to
`HC360_PORTAL_SERVER` or `https://localhost:7361`, the portal's address of the local server), `build`, `typecheck`, `test`,
and `npx eslint apps/portal`.

## Sign-in, session and family members

* **Anti-automation (SRS SEC-06).** Asking for a code, giving it, sending feedback from a poster, kiosk or personal
  link, and placing a food order from a bed's QR card need a proof of work (`src/lib/proofOfWork`). The page asks `POST /api/v1/public/challenge` for a challenge as
  soon as the form appears, solves it in a Web Worker with WebCrypto (`solver.worker.ts`; SHA-256 with 14 leading zero
  bits by default, well under a second on a mid-range phone), and sends the answer in `X-HC360-Proof` with the request.
  Nothing shows unless it takes longer than 1.5 seconds; then a polite status says "Checking your browser…". When the
  server refuses a proof (403 `request.check_failed`, for instance because it asks more work of the number after
  failures), the page solves a fresh challenge, for the mobile number when it asks for a code, and tries once more. The
  challenge solved when the sign-in form appeared cannot name the number, so for a number that failed lately it is too
  easy: the server refuses it without counting that against the patient's address or number, and the retry gets in.
  Giving the code sends no number: its work depends on the address only, and the server finds the number from the
  challenge when a code is wrong. There is no puzzle and no third party. The server side, its settings and the
  reasoning behind the difficulty are in SECURITY.md, "Anti-automation on the portal".

* **OTP sign-in.** `auth.requestOtp` → `POST /api/v1/auth/otp/request`, then `auth.verifyOtp` →
  `POST /api/v1/auth/otp/verify`. The page never says whether a number is registered. The resend button backs off
  (30 s, 60 s, 2 min, then 5 min), so patients do not hit the server limit. A code that seems to expire implausibly (a
  wrong phone clock) falls back to a five-minute countdown.
* **A link sent to the patient's number (PP-01).** Staff send a link to the portal from the patient's record (the staff
  console's "Portal access" tab, "Send portal link") by SMS, WhatsApp or both, to the mobile number registered for the
  patient: `{portal.baseUrl}/portal/link/{token}`. The page (`/link/{token}`) shows the hospital and the number masked
  and changes nothing when it opens. "Send code" asks for a code through the link (`POST
  /api/v1/public/portal-links/{token}/otp`, with the same proof of work as the sign-in page's request and its limit of
  three codes per number in 15 minutes); the code goes to the same registered number, and the patient enters it in the
  sign-in page's own code step (`modules/signIn/CodeStep`, shared with `/sign-in`), checked by
  `POST /api/v1/auth/otp/verify`. Once signed in, the patient is where the sign-in goes (home) and the page forgets the
  token. The link itself signs nobody in: whoever holds it can only send a code to the patient's own number. A link
  works for 7 days, until a newer one is sent, and only while the record still has the number it went to and is in no
  protected category; anything else shows "This link no longer works" with a button to the normal sign-in. Someone
  already signed in on the phone goes straight to home. For a record in a protected category the desk is told what to
  do, not why (as the chart's refusal, C-2): `portal.link_desk_only`, "A portal link is not sent for this record. Give
  portal access at the front desk after checking that the number is the patient's own."
* **A change of the registered number (PP-01).** The portal signs in with the mobile number on the patient's record, so
  staff cannot change it alone: the edit (`PUT /api/v1/patients/{id}`) refuses a new number (400 on `phone`,
  `patient.phone_needs_code`). The staff console's edit screen shows the number read-only with "Change number", which
  sends a 6-digit code by SMS to the new number (`POST /api/v1/patients/{id}/phone-change`, template
  `patients.phone_code`); nothing goes to the old number. The number changes when staff enter the code the patient reads
  out (`POST …/phone-change/{changeId}/confirm`). In the same transaction the links sent to the old number stop; the
  family members the old number's account saw move to the new number's account when no other patient in use keeps the
  old number (a relative the new number sees already, or the patient themself, ends instead); and when the old number
  then reaches no patient at all, its portal account is signed out everywhere and forgets the patient's name, so whoever
  gets the number next (a recycled SIM) sees nothing of the patient. The new number is verified with the change (below).
* **A number nobody has verified (ASVS V6.6.1).** Holding the number the desk typed is not proof of being the patient:
  a digit typed wrong, or a disconnected number the telco gave to someone new, puts the number in a stranger's hands. So
  each record keeps when its number was verified and which number that was (`patients.phone_verified_at`,
  `phone_verified_number`); the verification holds only while the record still has that number. A number is verified
  three ways:
  * **at the desk**, with "Verify mobile" on the patient's profile and on the registration's result: a 6-digit code goes
    to the number (template `patients.verify_code`, by SMS, and on WhatsApp once the hospital switches that template
    on), and staff enter it as the patient reads it out (`POST /api/v1/patients/{id}/phone-verification`, then
    `…/phone-verification/{verificationId}/confirm`). The code is the number change's, with its limits: 10 minutes, 5
    tries, 3 codes to a number in 15 minutes whether they change a number or verify one. It is optional: a quick
    registration is saved without it;
  * **by a change of number** with a code to the new number (above);
  * **in the portal**, as below.

  The portal shows a record on the account's own number only once its number is verified. Until then the record waits
  for the account to confirm it: after sign-in the portal says that records on this number are not confirmed yet (a
  count, nothing else of the record, not even a name) and asks for the patient's date of birth, or the UHID printed on
  their hospital card, bills and receipts. Each record the details match is shown from then on, and its number is
  verified. A date of birth worked out from an age at registration matches nothing (the patient does not know the desk's
  estimate; they give the UHID). Wrong details count per number: 5 in 24 hours, then every try is refused, the right one
  too, until the oldest of them is a day old (422 `portal.confirm_throttled` with `retryAfterSeconds`). Tries for one
  number take turns under a lock on it, so tries sent together cannot get past the limit; every try is in the audit
  trail (`portal.record_confirm_failed`, `portal.record_confirm_throttled`, and `patient.phone_verified` on each record
  confirmed), and nothing typed is kept. The front desk can always verify the number instead. Family links are not
  affected: they were made with a code to the patient's own number. Records in a protected category on a shared number
  stay hidden as before, and are not offered for confirming. An account that sees nobody yet shows the confirm step in
  place of "No hospital records use this number yet"; one that sees someone shows a notice on the home page with
  "Confirm details". A new portal account takes its name from a verified record only.

  After the upgrade that brought this, only numbers that were given with a code (a number change) count as verified:
  every other record waits for its date of birth or UHID in the portal, or for "Verify mobile" at the desk, and its
  reports, prescriptions, bills and discharge summaries go to its number without the document until then.
* **Tokens.** The access token stays in memory (core session). The refresh token is the server's HttpOnly cookie. The
  portal and the staff console have addresses of their own, but browsers send a host's cookies to all its ports, so each
  keeps its own refresh cookie and each address reads only its own app's: signing in to one never signs the other out,
  and nothing on the portal's address can renew a staff session.
* **Family.** `GET /api/v1/portal/profiles` returns everyone registered with the number whose number is verified (above), then the family
  members on other numbers that the account sees through a family link (below). A date of birth worked out from the
  age given at registration (`isDateOfBirthEstimated`) is shown as estimated, not as the patient's birthday. The patient chooses whose records to
  see, and the switcher is always in the header. Every query key starts `['portal', patientId, …]`, and family-wide
  lists are filtered to the person being viewed. A record that belongs to another family member shows "This belongs
  to …" with a switch button.
* **Protected records on a shared number.** A record in a protected category (HIV, mental health, MTP, sexual violence)
  is left out of the profiles, and of every portal endpoint (they all go through `PortalPatientScope`), when another
  patient is registered with the same number, and always for a family member on another number. The patient sees it
  when signed in with a number that is theirs alone; otherwise the hospital gives it in person (`SharedNumberTests`).
* **Family on other numbers (PP-01).** A family member with their own mobile number joins the account in one of two
  ways. In the portal (`/profile/family`), the account holder enters the relative's UHID, mobile number and relation;
  the server sends a 6-digit code to that number when the UHID and the number belong to the same active patient whose
  number is verified, and the relative agrees by passing the code on. At the front desk, staff check both people's
  identity documents, record who agreed (the patient or their guardian), and ask to share the records with the family
  member's number (the staff console's "Portal access" tab on the patient's profile): a 6-digit code goes by SMS to the
  patient's own registered number (`portal.family_code_desk`) and another to the family member's number
  (`patients.verify_code`, the message that confirms a number at the hospital, which names neither the patient nor the
  records), and the link is made only when staff enter both, as the patient and the family member read them out
  (MAKER-CHECKER.md, slice 14). Five tries for the pair; a wrong one is named (`code` or `memberCode`), so the desk can
  tell a number typed wrong from a code read out wrong. A patient with no mobile number of their own cannot share this
  way. Either side can end a link: the account holder removes the relative, and anyone signed in with the patient's own
  number sees "Who else sees your records" and stops sharing. Staff end links at the front desk too. A link in force
  gives the account the same access as a patient on its own number, and ending it takes effect on the next request.
* **A link shows nothing until the family member's number is proved (FO-1).** The desk types the family member's
  number, and any number can sign in to the portal: a digit typed wrong would have given a stranger the patient's
  reports, prescriptions, bills and discharge summaries. So a link is in force only once its number is proved
  (`PortalFamilyLink.AccountPhoneConfirmedAt`, read by `PortalPatientScope` through `PortalFamilyLink.InForce`): at the
  desk by the family member's code, in the portal by the account holder's own sign-in. A link without it gives the
  account nothing: no profile, no record, no name in the family page, and the number reaches nobody. The desk links made
  before the second code was asked for were never proved, so migration `20261202100000_ProveFamilyMembersNumber` ended
  them, with the reason on each ("Share again at the front desk") and a warning on the patient's audit trail
  (`portal.family.ended`, one per link); the family member is added again with both codes, or in the portal with a code
  from the patient. **Upgrade note:** after this upgrade the front office should look up those entries (Audit, action
  `portal.family.ended`, summary "ended by the upgrade") and ask the families to be shared again. A link still in force
  but never proved, which a server not yet upgraded could make during a rolling update, counts as no link: the panel
  shows it as not in force, and the desk's new link replaces it. A family link that follows its holder's change of number stays in force
  (the new number was proved by the change's own code).
* **Realtime topics follow the same rule (ID-6).** A portal token may follow a patient's topic on `/hubs/events`
  (`patient:{id}`, which says when the patient's vitals or alerts change) only for a record the portal shows the account
  (`PortalPatientScope.CanAccessAsync`, checked in `PatientsRealtimeTopics` as the video waiting room checks it), not
  for the account's patient claim: that is the record the account first signed in as, which may have moved to another
  number since, the old one now someone else's. A client that asks for any other patient's topic is refused.
* **Clearing.** Signing out, idle sign-out (after 20 minutes, never during a video call) and switching family members
  clear the query cache.
* **Unsaved changes (SRS UX-08).** A sheet with a form asks "Discard your changes?" before *Not now*, its close button,
  Esc or a tap outside throw what was typed away, and leaving a page with a form being filled in (a link, Back, signing
  out) asks "Leave without saving?", in the patient's language; closing the tab has the browser ask. Idle sign-out does
  not wait for an answer. How a form gets the guard: *Unsaved changes* in `docs/architecture/FRONTEND-GUIDE.md`.

## Routes

The paths below are router paths. In the address bar they sit under `/portal`.

| Path | Sign-in | Purpose |
|---|---|---|
| `/sign-in` | no | Phone number, then OTP. `?redirect=` accepts same-app paths only |
| `/link/{token}` | no | A link to the portal sent to the patient's registered number: the hospital and the number masked, "Send code", then the sign-in page's code step |
| `/home` | yes | Greeting; video consultation ready to join; records on this number waiting to be confirmed ("Confirm details"); quick actions; next appointment; amount due; recent reports and prescriptions. An account that sees nobody yet gets the confirm step here instead, when records on its number wait |
| `/doctors`, `/doctors/{practitionerId}` | no | Find a doctor and book. The list takes `?q=`, `?specialtyId=`, `?facilityId=`, `?language=` and `?video=true`. The doctor page takes `?mode=video`, `?branch=`, `?reschedule={appointmentId}` and `?slot=`. Choosing a time while signed out goes to sign-in and returns to the same time |
| `/appointments`, `/appointments/{id}` | yes | Upcoming and past, waiting list, pay, reschedule, cancel, join video; for an appointment paid online, its *Payment receipt* with the gateway's payment ID and Download PDF (PP-02) |
| `/video`, `/video/{sessionId}` | yes | Video consultations: device check, waiting room, call, chat, audio-only |
| `/telehealth/{sessionId}?t={joinToken}` | no | The SMS or WhatsApp join link (guest join) |
| `/reports`, `/reports/{lab\|radiology\|cardiology}/{id}` | yes | Lab values with ranges and flags in plain words, and radiology and cardiology text. Download PDF (the hospital's official copy) or print |
| `/prescriptions`, `/prescriptions/{id}` | yes | Prescriptions with verification QR code; Download PDF or print; refill requests. Where the hospital requires the doctor's DSC (ERX-04) and the prescription has no valid one yet, it shows no print, PDF or QR code and says, in English and Hindi, that the doctor has not digitally signed it yet; a PDF the server refuses for that reason is worded by its code in the patient's language |
| `/bills`, `/bills/{id}` | yes | Bills, amount due, online payment; Download PDF or print a bill; a bill's receipts (print); *Online payments*: the receipt of every payment made in the portal, an appointment's prepayment included, with what it paid for, the gateway's payment ID and Download PDF (PP-02); refunds, where each stands and the reference to trace it by |
| `/records`, `/records/discharge/{id}`, `/records/request` | yes | Health summary, discharge summaries (Download PDF or print), request a copy of records |
| `/my-feedback`, `/my-feedback/{formId}` | yes | Feedback forms and the patient's feedback with complaint status |
| `/profile`, `/profile/preferences` | yes | Details, family, language, SMS and WhatsApp choices, sign out. "Messages on WhatsApp" records the number's WhatsApp opt-in (or opt-out, as a STOP would), and lifts a STOP the number sent; it can be changed only when signed in with the patient's own number, and is shown read-only, with the reason, to a family member on another number. Health offers and updates are switched on only by the patient, signed in with a verified number that is theirs alone (FO-5); from a number the family shares or a family link they can be switched off, and switching one on shows the server's refusal (`portal.consent_patient_only`) |
| `/profile/family` | yes | Family on other numbers: the relatives the account sees (Remove), add a relative with a code sent to their number, and the accounts that see the records of someone on this number (Stop sharing) |
| `/feedback/{token}` | no | Personal feedback link (SMS after a visit or stay) |
| `/feedback/form/{token}` | no | QR poster form. Add `?kiosk=true` on a kiosk tablet, which then resets itself after each response |
| `/unsubscribe/{token}` | no | Opt-out link in campaign messages. Opening it changes nothing; the patient confirms with one tap |
| `/room-order/{token}` | no | The food-ordering QR card at a bed (CAN-05): the bed's ward, room and bed and the canteen's menu by section (veg or non-veg, price with "+ 5% GST" where GST is added, sold out); a quantity for each item, who the food is for (the patient, or the attendant staying with them), a note for the kitchen (up to 200 characters) and the total, which says nothing is paid now and what is delivered is added to the patient's hospital bill. Placing it takes a proof of work (`roomorder`). The orders placed from this phone follow below it with their status (sent, being made, on the way, delivered with what was added to the bill, or cancelled and why), refreshed every 30 seconds while open; one the kitchen has not taken on can be cancelled. The phone keeps only the orders' ids, for a day (`hc360:portal:room-orders:{token}` in local storage), and forgets one the server no longer answers for. A bed with nobody in it, a card no longer in use and a canteen turned off each get a plain notice instead of the menu. Leaving with an order put together asks first |
| `/verify`, `/verify/prescription/{token}`, `/verify/{lab\|radiology\|cardiology}/{code}` | no | Check that a printed prescription or report is genuine. Shows authenticity details only, never results. A prescription signed with the doctor's DSC also shows the signer, whether the certificate chains to the CCA India root (a licensed CA's DSC; "the signature checks out" only then, else a warning not to rely on it as a digital signature), the certificate serial and issuer, the SHA-256 of the signed prescription (as the server re-checked them), that revocation is not checked, and a .p7s download |
| `/privacy` | no | Privacy notice (DPDP Act 2023) in plain language, with the grievance officer and the reply period from the server |
| `/rates` | no | The rate list each facility displays at its counter (Clinical Establishments Rules 2012, r.9(i)): what a patient who pays for themselves is charged, with each service's name in the facility's language too (marked with `lang`). Takes `?facilityId=` and `?q=` (a search). Download PDF (the list the counter prints) or print. Linked from sign-in and *Bills*; see billing.md, "On the portal" |
| `/my-privacy` | yes | "Your privacy": breach notices first, then see your data, correct, erase, raise a concern, your requests, your nominee, messages you get, and whom to contact |
| `/my-privacy/data` | yes | The summary of the data held about the person (DPDP Act s11): details, each kind of record with counts and dates, purpose, basis and how long it is kept, consents, who received it, service providers. Print or save as PDF |
| `/my-privacy/requests`, `/my-privacy/requests/new?type=correction\|erasure\|grievance`, `/my-privacy/requests/{id}` | yes | Requests: list, a new correction, erasure or concern (for yourself, your child, or a family member), and each request with its history, the reply, and withdraw |
| `/my-privacy/nominee` | yes | Name, replace or remove the person's nominee (DPDP Act s14). Only the patient does it, signed in with a verified number that is theirs alone (FO-5); from a number the family shares or a family link the server refuses (422 `portal.nominee_patient_only`) and the sheet shows why |
| `/my-privacy/consents` | yes | Consents given through a consent manager (DPDP Act s6(7)): what each is for, what it covers, its end date, and whether it is in force, withdrawn ("Withdrawn on"), ended ("Ended on") or not started yet ("From {validFrom}": it shares nothing until then). Withdraw one here |
| `/my-privacy/notices/{id}` | yes | A personal data breach notice in full (DPDP Rules 2025, rule 7(1)) |

### Links the server sends or prints

| Link | Page | Token handling |
|---|---|---|
| `{portal.baseUrl}/portal/feedback/{token}` | `/feedback/{token}` | Kept in this tab's session storage and replaced by `_` in the address bar before the page renders |
| `{portal.baseUrl}/portal/feedback/form/{token}` | `/feedback/form/{token}` | Stays in the address bar. It names a form, not a person, and kiosks bookmark and reload it |
| `{portal.baseUrl}/portal/unsubscribe/{token}` | `/unsubscribe/{token}` | Same as the personal feedback link |
| `{portal.baseUrl}/portal/link/{token}` | `/link/{token}` | Same as the personal feedback link, and forgotten once the patient has signed in |
| `{portal.baseUrl}/portal/room-order/{token}` | `/room-order/{token}` | Stays in the address bar, as the poster form's: it names a bed, not a person, and the card is scanned again at the bed. What it orders is charged to the stay of whoever is admitted there, and only once the canteen hands it over at the bed |
| `{portal.baseUrl}/portal/doctors/{practitionerId}` | `/doctors/{practitionerId}` | No token |
| `{portal.baseUrl}/portal/telehealth/{sessionId}?t={token}` | `/telehealth/{sessionId}` | Moved from `?t=` to this tab's session storage. The address bar keeps the session id only. The re-join credential the hub gives this tab, and the name the guest gave, are kept beside it in session storage, never in the address |
| `{portal.baseUrl}/portal/verify/prescription/{token}` | `/verify/prescription/{token}` | Stays: a printed QR code is meant to be shared, and the answer holds no personal data |
| `{portal.baseUrl}/portal/verify/{kind}/{code}` | `/verify/{kind}/{code}` | Same as the prescription check |

## APIs used

| Area | Endpoints |
|---|---|
| System | `GET /api/v1/system/info` (hospital name, and whether the portal and video consultations are switched on), `GET /health/live` (connection check) |
| Anti-automation | `POST /api/v1/public/challenge {action: otp\|feedback\|roomorder, subject?}` → `{required, challenge, bits, expiresAt, algorithm}`; the proof goes in `X-HC360-Proof: {challenge}:{nonce}` |
| Link to the portal (public) | `GET /api/v1/public/portal-links/{token}` → `{hospital, maskedPhone, expiresAt}`; `POST …/{token}/otp` (proof of work, action `otp`, no subject) → `{challengeId, expiresAt, maskedPhone}` as the sign-in's code request answers (422 `auth.otp_throttled` after three codes to the number in 15 minutes); 404 "This link no longer works." for any token that does not work now. Then `POST /api/v1/auth/otp/verify` |
| Profiles | `GET /api/v1/portal/profiles` |
| Records to confirm | `GET /api/v1/portal/records-to-confirm` → `{unconfirmed, attemptsLeft, retryAfterSeconds}`; `POST /api/v1/portal/records-to-confirm {dateOfBirth, uhid}` (one of the two; with both, a record must match both) → `{confirmed, unconfirmed}`; 422 `portal.confirm_no_match` with `data.attemptsLeft`, `portal.confirm_throttled` with `data.retryAfterSeconds`, `portal.confirm_nothing` |
| Family on other numbers | `GET /api/v1/portal/family/` → `{linked[{linkId, patientId, fullName, uhid, relation, source, linkedAt}], sharedWith[{linkId, patientId, patientName, accountPhoneMasked, relation, linkedAt}]}`; `POST /api/v1/portal/family/codes {uhid, phone, relation}` → `{codeId, expiresAt}` (the same answer whether or not they match; 422 `portal.family_code_throttled`, `portal.family_own_number`; 409 `portal.family_already_linked`); `POST …/codes/{codeId}/verify {code}` → the relative (400 on a wrong code, 422 `portal.family_code_expired` once it is used up); `POST …/links/{linkId}/end` → 204 |
| Doctors (public) | `GET /api/v1/public/doctors/filters`, `GET /api/v1/public/doctors`, `GET /api/v1/public/doctors/{id}`, `GET /api/v1/public/doctors/{id}/slots` |
| Rate list (public) | `GET /api/v1/public/rate-list` (the facilities that publish it), `GET /api/v1/public/rate-list/{facilityId}`, `GET …/{facilityId}/pdf` |
| Appointments | `GET /api/v1/portal/appointments?scope=upcoming\|past`, `GET …/{id}`, `POST /api/v1/portal/appointments`, `POST …/{id}/cancel`, `POST …/{id}/reschedule`, `POST …/{id}/payment`, `POST …/{id}/payment/confirm` |
| Waiting list | `GET /api/v1/portal/waitlist`, `POST /api/v1/portal/waitlist`, `POST /api/v1/portal/waitlist/{id}/cancel` |
| Video | `GET /api/v1/portal/telehealth/sessions`, `GET …/sessions/{id}/join`, and hub `/hubs/telehealth` |
| Reports | `GET /api/v1/portal/reports?patientId=`, `GET /api/v1/portal/reports/{lab\|radiology\|cardiology}/{id}`, `GET …/{id}/pdf` (the id is the lab report id, or the scan or heart test's study id). The reports of a duplicate record merged into the patient are listed and opened as the patient's, with the UHID and name they were issued under; one in a protected category only on the patient's own number while no other patient has it ([diagnostics.md](diagnostics.md), *Merged patient records*) |
| Prescriptions | `GET /api/v1/portal/prescriptions?patientId=`, `GET …/{id}`, `GET …/{id}/pdf`, `GET /api/v1/portal/refills`, `POST /api/v1/portal/refills` |
| Bills | `GET /api/v1/portal/bills?patientId=`, `GET …/{id}` (with the bill's own `refunds`), `GET …/{id}/pdf`, `POST …/{id}/pay`, `POST …/{id}/payments/{orderRowId}/verify` |
| Payments | `GET /api/v1/portal/payments/latest` → `PortalStartedPayment {kind: Bill\|Appointment, billId, orderRowId, appointmentId, startedAt}`: the online payment started last in the portal, within the hour, for a patient on the number; 204 when there is none (see *Return page* under [Payments](#payments)) |
| Receipts | `GET /api/v1/portal/receipts?patientId=` → `PortalReceipt[]`, newest first: the online payments (receipts of the payment gateway) of every patient the account sees, or of the one asked for; `?appointmentId=` instead gives the receipt of that appointment's prepayment, which follows a rescheduled booking; `GET …/{id}` (any receipt but an insurer's settlement); `GET …/{id}/pdf` (see [billing.md](billing.md)). 403 `portal.patient_denied` for a patient the number does not reach, by id too |
| Refunds | `GET /api/v1/portal/refunds?patientId=` → `PortalRefund[]`, newest first: `refundNumber`, `billNumber`, `purpose` (`Bill`, `Deposit`, `Advance`), `amount`, `stage`, `requestedAt`, `sentAt`, `mode`, `reference`, `creditedAt`; without `patientId`, every patient the account sees; 403 `portal.patient_denied` for anyone else |
| Records | `GET /api/v1/portal/health-records?patientId=`, `GET /api/v1/portal/discharge-summaries/{id}`, `GET …/{id}/pdf`, `POST /api/v1/portal/record-requests` |
| Feedback | `GET /api/v1/portal/feedback/forms`, `GET /api/v1/portal/feedback?patientId=`, `POST /api/v1/portal/feedback` |
| Preferences | `GET` and `PUT /api/v1/portal/communication-preferences` |
| Privacy | `GET /api/v1/portal/privacy/status?patientId=`, `GET …/summary?patientId=`, `GET …/requests?patientId=`, `GET …/requests/{id}`, `POST …/requests`, `POST …/requests/{id}/withdraw`, `GET`, `PUT` and `DELETE …/nominee`, `GET …/notices?patientId=`, `GET …/notices/{id}`; public `GET /api/v1/public/privacy` (see [privacy.md](privacy.md)) |
| Public links | `GET` and `POST /api/v1/public/feedback/invitations/{token}`, `GET` and `POST /api/v1/public/feedback/forms/{token}[?kiosk=true]`, `GET` and `POST /api/v1/public/unsubscribe/{token}` |
| Document checks | `GET /api/v1/public/prescriptions/verify/{token}` (and `…/signature.p7s`), `GET /api/v1/{lab\|radiology\|cardiology}/reports/verify/{code}` |
| Food ordered to the bed (public) | `GET /api/v1/public/room-orders/{token}` (the menu, `closed: "noPatient"` for a bed with nobody in it), `POST …/{token}/orders` (proof of work, action `roomorder`), `GET …/{token}/orders/{orderId}`, `POST …/{token}/orders/{orderId}/cancel`; 404 for a card not in use, 503 `feature.disabled` with `data.feature: "canteen"` while the canteen is off (see [supportservices.md](supportservices.md), *Food ordered from the beds*) |

## When the hospital turns the portal or video off

The hospital can turn the patient portal or video consultations off ([features.md](features.md)). The portal reads
`features` from `GET /api/v1/system/info` (asked again every five minutes) and records any answer refused with
`feature.disabled` (`onFeatureDisabled` of the API client), so a switch turned while a page is open is noticed too.
Only the portal's and video's own switches count: a refusal that names another feature (the canteen, behind a bed's food
ordering card) is explained by the page that asked, and leaves the portal on.

* **Portal off.** Sign-in, every signed-in page and the doctor directory show "The patient portal is not available
  right now. Please contact the hospital.", say that QR checks and SMS links still work, and offer "Try again", which
  asks the server once more. Document checks, the privacy notice, feedback and unsubscribe links, and video join links
  keep working.
* **Video off.** The menu, the home page and the sign-in page leave video consultations out, the directory offers no
  video, and the video pages and the SMS join link say "Video consultations are not available right now". A video
  appointment can then only be cancelled from the portal; the page asks the patient to contact the hospital about it.
* A video call already on screen is never cut off by either switch.

## Video consultations

The page uses `createHubClient('/hubs/telehealth', …)` from `@hc360/core` (the official SignalR client). A signed-in
patient calls `JoinAsPatient(sessionId)`, and a link holder calls `JoinAsGuest(sessionId, token, rejoinToken, name)`. Both
then use `Leave`, `SendAnswer`, `SendIceCandidate`, `SendChat`, `ChangeMediaMode` and `ReportQuality`. The page listens
for `admitted`, `declined`, `participantJoined`, `participantLeft`, `offer`, `answer`, `iceCandidate`, `chatMessage`,
`mediaModeChanged`, `sessionUpdated` and `sessionEnded`.

The link works for whoever it reaches, so the guest page first asks who is joining (`GuestNameStep`,
`modules/video/guestName.ts`): the joiner's own name, required, 2 to 60 characters, by the rule the hub applies
(VirtualCare `TelehealthGuestName`), never filled in with the patient's. The doctor sees each person waiting by that
name, and the guest is shown it instead of the patient's. It is asked once in a tab: kept in this tab's session storage,
it is sent with every join, the automatic reconnect included. A guest goes straight back into a running call after a
drop only with the re-join credential the hub gave its browser (`modules/video/rejoin.ts`): the answer to each guest
join carries it (`rejoinToken`), the page keeps it in this tab's session storage (never in the address), presents it on
its next join, the automatic reconnect included, and forgets it when the consultation ends or the doctor declines or
removes the device. Without it (a new tab, a forwarded link) the guest waits for the doctor again. A guest the doctor
declines (`declined`) sees that the doctor did not let this device in; one removed from the call (`declined` with
`removed`) sees that the doctor removed this device; both are asked to call the hospital if they are the patient, and
the screen keeps nothing of the call. Too many failed joins with a link refuse new joins for 15 minutes ("Too many
attempts", VirtualCare `GuestJoinLimiter`); a guest already admitted comes back with its credential all the same.

The signalling contract with the staff console (`modules/video/PatientCall.ts`):

* The doctor sends the offer when the patient is admitted, and again whenever either side reconnects. The doctor is
  the polite peer. The patient never offers; it answers every offer.
* Offers and answers carry raw SDP text. ICE candidates carry JSON of `RTCIceCandidateInit`.
* An offer from a new doctor connection, or after this side joined again, gets a fresh `RTCPeerConnection`.
* Only the doctor's signalling is taken. The hub sends each offer, answer and ICE candidate as `{ from, role, data }`,
  with the sender's role from its seat, and the page ignores anything whose `role` is not `Clinician`, so nobody else
  on the patient's side (a person admitted by mistake) can link to this browser and see or hear the patient. The hub
  sends another patient-side connection's signalling only to the doctor anyway.
* After a hub reconnect the page joins again, and the doctor then sends a fresh offer. Told to catch up without
  reconnecting (`resync`: with several servers, Redis was away), it calls `Refresh` instead: it goes into the call if
  the doctor admitted the patient meanwhile, ends it if the consultation ended, and shows the messages it missed.

Before joining, a device check covers camera and microphone permission, choice and preview. It explains every failure
in plain words: permission denied, in use, missing, an insecure page, or an in-app browser. The patient can join
audio-only, switch cameras, or drop to audio when the connection is poor. The screen stays awake during the call.

## Payments

* **Bills.** `POST …/pay` creates a gateway order, and the page opens that gateway's checkout.
  * **Razorpay:** Standard Checkout, loaded only when the patient taps Pay.
  * **Hosted payment link:** the page opens the link in this tab. Nothing about the payment is kept in the browser
    (see *Return page*).
  * **Training gateway (simulator):** the order is already captured.

  After any of these, `POST …/payments/{orderRowId}/verify` asks the server to confirm with the gateway server to
  server. The check is safe to repeat ("Check payment status"). The portal never handles card numbers or UPI PINs.
* **Appointments.** Paying online uses `…/payment`, then:
  * **Razorpay:** Checkout, then `…/payment/confirm` with Razorpay's order id, payment id and signature.
  * **Gateway's own page, when Checkout cannot load here** (its script is blocked by the network or the browser):
    the page asks for `…/payment?hosted=true`, a payment link, and opens it. The gateway sends the patient back to
    `/portal/payment-return`, which opens the appointment (see *Return page*), and its page confirms the payment with
    `…/payment/verify`, server to server. Until the outcome is known (not reported yet, gateway unreachable, or
    offline) the page says so and offers "Check payment status", and Pay stays hidden.
  * **Training gateway (simulator):** confirmed with `…/payment/verify`.

  Before the server replaces an appointment's order with a new one, it asks the gateway what became of the old one:
  a payment taken after all is recorded (the portal is told "already paid"), and while one is still being processed,
  or the gateway cannot say, no new order is made. The order replaced is remembered, so a patient who pays it after all
  (the first checkout left open on another tab) is credited: the booking's own payment when nothing else paid it,
  otherwise a second payment that the hospital refunds once a second person approves. A payment problem never loses the
  booked slot.
* **Return page.** `/portal/payment-return` is where the gateway sends patients back from its own page: set
  `integrations.payment.paymentLinkCallbackUrl` to `https://<portal address>/portal/payment-return`. Nothing about the
  payment is kept in the browser. The page asks the server which online payment was started last in the portal, within
  the hour, for a patient on the signed-in number (`GET /api/v1/portal/payments/latest`): a bill's gateway order made
  with Pay, or an appointment's payment started at booking or with Pay (`Appointment.PaymentStartedAt`).
  * It opens that bill with `?payment=<order row id>`, or the appointment with `?returned=true`, in place of the
    return page, and that page confirms the payment with the gateway. Once the outcome is known the address drops the
    parameter; while it is not (not reported yet, gateway unreachable, offline), a reload checks again.
  * This works in a new tab too, as when the phone closed the browser while the patient was in a UPI app.
  * Anyone else is thanked, as the gateway's webhook records their payment anyway: someone not signed in here, or
    with nothing started in the portal within the hour, such as a patient who paid a link the hospital sent by SMS
    (the counter's links are not the portal's). An hour, because a hosted payment link lasts at least that long
    (`paymentLinkExpiryHours`).
  * A bill or appointment opened any other way confirms nothing.
* **When the page is closed after paying.** The patient is still credited. The gateway's webhook, or the server's
  re-check every few minutes, records the bill's receipt or confirms the booking and receipts its advance; the bill
  or appointment shows it the next time the patient looks. Receipts are dated when the gateway took the money, not
  when HC360 heard of it.
* **Refunds.** The Bills page lists the patient's refunds, newest first, and a bill's page lists that bill's own. Each
  shows the amount, what it is for (a bill, an IP deposit or an unused advance), its number, where it stands in words,
  and the reference to trace it by. The stages are:

  | Stage | What the patient reads | Reference shown |
  |---|---|---|
  | Asked for | the date, and that a second person checks every refund before it is paid | none |
  | Approved | that the hospital will pay it soon | none |
  | Not approved | to ask at the billing counter (the reason is a staff note and is not sent) | none |
  | Paid | paid in cash at the counter, or by bank transfer, card reversal, UPI, cheque or wallet, with the date | the counter's (transfer, card-reversal, UPI or cheque reference); none for cash |
  | Kept as advance | kept as an advance on the account, with the date | none |
  | With your bank | sent back through the payment gateway to the card or account that paid, with the date; banks usually take 5 to 7 working days | the bank's (ARN, RRN or UTR) once the gateway gives it |
  | Credited | the date the bank credited it | the bank's, "your bank can trace the refund with it" |
  | Bank could not credit | that the hospital will send it again or pay it another way (also when sending it again stopped part way); a refund sent again shows as *With your bank* | none |
  | Paid again | that the payment did not reach the patient and a new refund pays it; the new refund is listed on its own | none |

  Staff names, the approver's remarks, the gateway's own refund id and its error text are never sent to the portal.

## Printing and downloads

* **Download PDF.** Reports, prescriptions, discharge summaries and bills come with the hospital's official PDF. It is
  the same document the hospital prints and sends, with the letterhead, signatures and QR check, and its labels in the
  patient's language (below); the prescription is in English with the patient's Tamil, or Hindi for everyone else. The page fetches it from the
  document's `…/pdf` endpoint and saves it under the file name the server gives (Content-Disposition). This works on
  Android Chrome and on iPhone Safari, which asks first. The button says "Preparing your PDF…" while the server makes
  the PDF, and takes one tap at a time. When the server cannot make PDFs
  right now (503, code `pdf.unavailable`), the page says so in the patient's language and offers Print instead. Other
  failures show the usual error message. An answer that is not a PDF is never saved.
* **Print.** Every document can also be printed from the page itself, in the language the patient is reading. Reports
  and prescriptions carry their verification QR code. Next to the buttons, one line explains the difference.
* **The receipt of an online payment** (PP-02, SRS revision 2.4): on the appointment's page (*Payment receipt*) and
  under Bills (*Online payments*), with the receipt number from the counter's series, what it paid for, the gateway's
  payment ID and the hospital's PDF of the receipt, in the language chosen in the portal. Just after the gateway
  confirms a payment the server writes the receipt next, so the appointment's page asks again every 3 seconds, for half
  a minute, until it is there.
* **Documents without a server PDF.** A bill's receipts on the bill's page and the privacy data summary are printed
  from the page, and "Save as PDF" in the print dialog gives a PDF. The data summary can also be downloaded as a self-contained HTML file, marked with
  the language it is in.

Every value in a page template is escaped. The QR code SVG is the only markup accepted, and it is checked first.

## The server's text in the patient's language (PP-06)

The portal sends the language the patient chose in it with every call, the OTP sign-in included, as
`X-HC360-Language: en|hi|ta` (`getLanguage` of `createApiClient`, the `language` argument of `auth.requestOtp` and
`auth.verifyOtp`). For portal, public and OTP requests, and any request with a patient's sign-in, the server writes
its own text in this order:

1. the language chosen in the portal (`X-HC360-Language`): what the patient sees on screen wins, so a patient whose
   record says Hindi but who reads the portal in English gets English refusals and PDFs;
2. without a choice in the request (a call with a patient's token from elsewhere), the preferred language on the
   signed-in patient's record when it is English, Hindi or Tamil ("Hindi", "hi", "हिन्दी", "Tamil", "தமிழ்"), read once
   per patient every five minutes;
3. Accept-Language;
4. English.

What the server sends on its own has no request: a document attached to a WhatsApp, SMS or e-mail message follows
the record's preferred language, else English.

* **Refusals.** The Problem Details `title`, `detail` and field messages of a refusal (400, 409, 422 and the others)
  are in that language, and the answer says so (`Content-Language: hi`). The `code` and the field names never change,
  so the portal's own handling of codes is unaffected. A message without a translation would be sent in English; a
  test keeps that from happening (below). The portal shows business-rule messages as sent, so a Hindi or Tamil reader
  sees the server's reason in their language; transport and status problems (no connection, 401, 403, 404, 429, 5xx)
  are still worded by the portal itself.
* **Field checks.** A field left empty, too long or holding a value not offered gets the validators' own message,
  worded in Hindi and Tamil without the field's name, because the portal shows it next to the field: "यह जानकारी
  ज़रूरी है।", where the library's own Hindi would name the field in English ('Patient Id'). These are the
  `validator.*` texts, which `PatientValidatorMessages` gives the FluentValidation library for those languages. Staff,
  and English readers, keep the library's own English.
* **PDFs.** `…/pdf` answers in the same language as the request, so in the portal's (see print-templates.md, *The
  patient's language*).
* **Texts.** One catalogue per language in `src/server/HyFib.HealthCare360.Platform/Localization/Resources`
  (`patient-texts-en.json`, `patient-texts-hi.json`, `patient-texts-ta.json`); a server message is matched on its
  English text. The Hindi and Tamil are listed for review by native speakers in
  [../requirements/hindi-review.md](../requirements/hindi-review.md) and
  [../requirements/tamil-review.md](../requirements/tamil-review.md).
* **Kept complete by a test.** `PortalMessageTests` (architecture tests) finds the portal's endpoints from the server
  itself (every route under `/api/v1/portal`, `/api/v1/public` and `/api/v1/auth/otp`, and every endpoint the patients'
  portal permission opens) and fails when anything they can answer with has no Hindi or Tamil entry:
  * every rule of the requests they check, in each patient language;
  * every message their code can return: it follows the compiled code from each endpoint through every call that can
    carry a refusal back (an `Error`, a `Result` or an HTTP result), and reads each message at its source line, every
    branch of it included;
  * the title of each kind of refusal, "not found", "changed by someone else", and the answers of a switched-off
    feature.

  A message the code reaches but that is never sent to a patient (the portal pays a bill by its id, so the
  IP-advance branches of the same method never run for it) is on a short reviewed list in the test, with its reason.
  The test's output lists the few messages built at run time that it cannot read.

## Security and privacy

* **Tokens.** The access token lives in memory. The refresh cookie is HttpOnly. Personal link tokens are taken out of
  the address bar at once.
* **Ids in addresses.** Addresses carry only opaque ids. Ids from the address are checked as GUIDs before any request.
* **Logs.** Nothing about patients or tokens goes to the console or to analytics (the portal has no analytics).
* **Redirects.** `?redirect=` accepts same-app paths only.
* **Payment pages.** Only `https` payment pages are opened.
* **After sign-out.** The query cache is cleared on sign-out and on a family switch. After 20 minutes without activity
  the patient is signed out.
* **Links to the portal.** A link is not a credential: it only lets whoever opens it send a sign-in code to the
  number registered for the patient, which signs them in only if they hold that phone. The server keeps only the
  SHA-256 of the token (128 random bits), and its answers carry the hospital and the masked number only. Unknown,
  expired, replaced and changed-record links all get the same 404. Asking for a code through a link spends a proof of
  work and counts against the sign-in's limits per address and per number, and a failed request (an unknown token)
  raises the work asked of the address. The token is taken out of the address bar at once and forgotten after sign-in.
* **Changing the registered number.** A new number becomes the patient's only with a code sent to it and entered at the
  desk. Codes are stored hashed (salted with the change), work for 10 minutes and 5 tries, are judged one at a time
  under the change's row lock and used once; a number gets 3 in 15 minutes, counted under a lock on it (422
  `patient.phone_code_throttled` with `retryAfterSeconds`); a newer code supersedes a waiting one; and the change is
  made only while the record still has the number it had when the code was sent (409 `patient.phone_changed_meanwhile`
  otherwise). Both steps are on the record's history (`patient.phone_code_sent`, `patient.phone_changed`), the numbers
  masked and never the code.
* **Records on a number nobody has verified.** Shown only once the number is verified on them, at the desk, by a number
  change, or with the patient's date of birth or UHID here; until then the portal tells the account how many wait and
  nothing else. Five wrong answers a day per number, counted under a lock on the number; each try audited, nothing typed
  kept (*A number nobody has verified*, above).
* **Family codes.** The code goes only to the relative's own registered number, and only once that number is verified
  as theirs (FO-7): an unverified number may be one typed wrong at the desk, whose holder would get the code and, with a
  UHID guessed, see the patient through a link while the number's own sign-in still waits for confirmation. The first
  answer is the same whether or not the UHID and the number match, so the page cannot be used to find out whose number
  is whose. The code field has no one-time-code autofill, because the code arrives on the relative's phone. The server
  stores codes hashed, allows 5 tries per code and 10 minutes, and limits codes per account (5 an hour) and per number
  (3 in 15 minutes). Tries of one code, and code requests for one account or number, take turns (a PostgreSQL advisory lock
  held until each is saved), so requests sent together cannot get past these limits.
* **Privacy notice.** `/privacy` covers the Digital Personal Data Protection Act 2023: what is used and why, who sees
  it, how long it is kept, and the rights to access, correct, withdraw consent and complain.

## Tests

`vitest` covers:

* **The dictionary:** both languages complete, no empty text, the same placeholders, no key in two sets.
* **Formatting:** IST dates and Indian digit grouping.
* **OTP helpers**, **safe redirects**, **family resolution**, **link tokens** and **payment helpers**.
* **Slots and date strip**, **lab ranges and flags**, **camera errors and join problems**.
* **Document-check input parsing** and **feedback rules**.
* **Print escaping:** bill, receipt, discharge summary and the privacy data summary.
* **Downloads:** the PDF helper (the server's file name from Content-Disposition, safe names, "cannot make PDFs right
  now" without retries, other failures, never saving a web page as a PDF); Download PDF end to end in jsdom on the lab,
  scan and heart test reports, the prescription, the discharge summary and the bill (the busy button, the 503 message,
  the usual error message, Hindi, printing the page's copy, the PDF asked for in Hindi with `X-HC360-Language`); and the downloaded HTML copy (its font rule and language).
* **Family on other numbers:** the add form's checks and the request it sends, how long the code works on a phone with
  a wrong clock, the server's refusals in the patient's language, the add sheet in jsdom (the details step, the code
  step, a wrong code, a used-up code back to the details, throttling), and the page end to end in jsdom (the link from
  the profile, both lists, removing a relative).
* **The privacy centre:** request-form checks and the body it sends, server errors mapped to fields, retention in the
  patient's language from the server's periods, and the pages end to end in jsdom (hub, data summary, a new request,
  a request's detail and withdrawal, the nominee, a breach notice).
* **Refunds:** each stage in words with its date, the bank's reference for a gateway refund and the counter's for a
  transfer (none for cash), the list with its bill on the Bills page and without it on the bill's own page, and Hindi.
* **WebRTC codecs and quality.**
* **The feedback form in jsdom:** stars, the 0–10 score, the comment, and the call-back number check.
* **Confirming records on the number** (`modules/confirm/confirm.test.tsx`): an account that sees nobody gets the
  confirm step and nothing of the record, a date not on the calendar is refused before a try is spent, a wrong date says
  how many tries are left, the right one shows the record; the home page's notice and the UHID in its sheet; the wait
  once the day's tries are used; the old "no records" page when nothing waits; the form's rules and the refusals' words.
* **Unsaved changes:** the add-family sheet asks before *Not now* or Esc throw typed details away, and the leave
  question stays or leaves.
* **A link to the portal end to end in jsdom** (`modules/signIn/linkPage.test.tsx`): the page shows the hospital and the
  masked number and asks for nothing more on opening, the token leaves the address bar, "Send code" sends a proof with
  the request, the code step signs the patient in and the token is forgotten, Hindi, and a link that no longer works
  (unknown, malformed, or stopped after the page opened) offers the normal sign-in.
* **Food ordered to the bed end to end in jsdom** (`modules/roomOrder/roomOrder.test.tsx`): a line's amount and the
  total as the canteen bill works them out (GST added to the paisa, half a paisa up), sold-out items left out, quantities
  kept between none and 20, the menu's sections in the order of the day, and the orders a phone remembers (a day, ten at
  most, ids only); the page shows the bed and its menu with the code kept in the address, asks for items and for whom
  the food is, keeps focus on the item's button, sends the order with a `roomorder` proof and follows it below; an order
  cancelled before the kitchen took it on, a delivered one with what it added to the bill, one the server no longer
  answers for forgotten; a bed with nobody in it (no proof asked for, "Try again" once someone is admitted), a card no
  longer in use, an address that is not a card (the server not asked), a canteen turned off (the portal left on), and a
  refusal in Hindi with the menu asked for again.
* **Public pages end to end in jsdom** (router, layouts and queries against a fake server). Feedback and unsubscribe
  links open without sign-in and their tokens leave the address bar. The prescription and report checks, the privacy
  notice, and the redirect of signed-out visitors to sign-in are covered too.

## Known gaps (server follow-ups)

* **No server PDF on a bill's page for its receipts, or for the privacy data summary.** They are printed from the page
  (*Documents without a server PDF*, above); the receipt of an online payment has one.
* **Hindi and Tamil review.** The server's Hindi and Tamil were written by the development team and await native
  speakers' review ([../requirements/hindi-review.md](../requirements/hindi-review.md),
  [../requirements/tamil-review.md](../requirements/tamil-review.md)).
