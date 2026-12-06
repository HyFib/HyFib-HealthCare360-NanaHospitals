# Scheduling module

Doctor OPD schedules, appointments, front-desk check-in and Online Doctor Appointment booking.

| | |
|---|---|
| Project | `src/server/Modules/HyFib.HealthCare360.Modules.Scheduling` (layer 3, references Patients) |
| Schema | `scheduling` — `doctor_schedules`, `schedule_exceptions`, `appointments`, `appointment_reminders` (reminders, the `DoctorUnavailable` notice and the `SessionStranded` mark), `waitlist_entries` |
| Requirements | PMS-01, PMS-02, PMS-03, OA-01..05, TEL-01 (booking side), ROS-07 (slots follow HR's roster and leave) |
| Tests | `tests/Modules/HyFib.HealthCare360.Modules.Scheduling.Tests` (slot engine, booking rules, appointment state machine, reminders, schedules, stranded bookings, waitlist, permissions, doctors' duty); integration `DoctorLeaveNoticeTests`, `RosterDoctorDutyTests` |

## Concepts

* **DoctorSchedule** – a recurring weekly OPD session: practitioner, facility, department, weekday, start/end (IST
  wall clock), slot minutes (5–120), patients per slot (1–20), mode `InPerson | Telehealth | Both`, room, effective
  from/to, active. A doctor's sessions may never overlap in time at any branch (409 `schedule.overlap`): it is checked
  under the doctor's lock as the session is saved, so two sessions added or changed at the same moment take turns and
  the second sees the first (FO-9).
* **ScheduleException** – dated `Leave | Block | ExtraSession`. No times = whole days. Leave usually applies at every
  branch (`FacilityId = null`); an extra session belongs to the current facility and carries its own slot settings.
* **Stranded booking** (`Domain/StrandedBookings.cs`, pure) – an open (`Booked`/`Confirmed`) booking whose doctor the
  schedule no longer has for it: inside a leave or block (its dates and hours, at a branch it applies to), or without a
  session: no weekly session of the doctor's at its branch, nor an extra session, covers its day and hours any more,
  whichever it was taken from (a weekly session deleted, shortened, moved to another day, ended or turned off; an extra
  session withdrawn, cut or moved; or another session that covered it for a while), or outside the doctor's duty as HR
  has it (`StrandedBookings.OffDuty`: approved leave, or a day a published roster has them in it without OPD duty then).
  Read from the schedule as it is now,
  so a booking is stranded no longer once the leave is withdrawn or shortened, a session covers it again, or the booking
  is moved or cancelled. Nothing is moved to another doctor: the patients are told and the front office lists them,
  their time passed or not (below).
* **Doctor's duty** (ROS-07, `IDoctorDutySource`, a Platform contract HR implements) – what HR knows of a doctor (the
  practitioner an employee record links): their approved leave, and the days a published (or locked) roster period of a
  facility has them in it, with their duty on those days on shifts that allow OPD. `DoctorDuty.Allows` decides a slot:
  never during approved leave; on a day the facility's published roster has the doctor in it, only inside OPD duty; on
  any other day as the sessions say. A doctor HR does not roster, and without HR loaded (`NullDoctorDutySource`), keeps
  their sessions unchanged.
* **Slot engine** (`Domain/SlotEngine.cs`, pure) – sessions + extra sessions − leave/blocks − time outside the doctor's
  duty (above) − seats taken by active appointments, on the IST calendar, never before `NotBefore` (now for staff; now +
  online cut-off for the public and portal). Range capped at 62 days.
* **Appointment** – number `{FAC}AP{YY}{SEQ:7}` (series `appointment`, per facility, yearly reset). Status
  `Booked → Confirmed → CheckedIn → InConsultation → Completed`, or `Cancelled | NoShow | Rescheduled`. Channel
  `WalkIn | Phone | Online | Portal | Kiosk | WhatsApp`; visit type `New | FollowUp`; `IsTelehealth`; fee quoted at
  booking (doctor's new/follow-up fee); payment `Unpaid | PaidOnline | PayAtHospital` with gateway order/payment ids;
  cancellation code + text + who; reschedule history (`RescheduledFromId`/`RescheduledToId`); reminder flags; `VisitId`.
* **ReplacedPaymentOrder** – a gateway order the booking had before its current one (table
  `scheduling.appointment_replaced_orders`, audited with the appointment): the provider, the order id (unique), when it
  was replaced, and a second payment taken on it once found (payment id, amount, when the gateway took it).
* **WaitlistEntry** – a patient waiting for a doctor within a date window and part of day
  (`Any | Morning | Afternoon | Evening`). Freed slots are offered (SMS/WhatsApp), never booked automatically.

## Booking rules and concurrency

* Booking runs in one transaction: `pg_advisory_xact_lock` on the slot (practitioner + start) and on the patient
  (acquired in a fixed order), then the doctor's schedule lock taken shared (`AdvisoryLocks.DoctorKey`; a reschedule to
  another doctor takes both doctors', in order), then the slot is recomputed, capacity checked, the patient's
  overlapping bookings checked (any doctor, any branch), a seat (1..capacity) allocated and a number drawn. The slot is
  recomputed with the doctor's duty (`AvailabilityService`), so a time outside it is refused (422
  `appointment.slot_unavailable`) whatever the client sends. A leave, a
  block or a change to the doctor's sessions takes the doctor's lock alone, so it and a booking take turns: a booking
  made after the leave sees no slot (422 `appointment.slot_unavailable`), and one made before it is there when the leave
  reads who it strands, and its patient is told. A cancellation's offer of the freed slot to the waitlist reads the
  doctor's schedule under the same lock, shared, in the cancellation's transaction.
* Partial unique index `ux_appointments_practitioner_slot_seat (practitioner_id, starts_at, seat_number) WHERE status
  NOT IN ('Cancelled','Rescheduled') AND is_deleted = false` makes over-booking impossible even across API nodes.
* Staff may overbook a full slot only with `scheduling.appointments.manage` (`overbook: true`).
* Online (portal) bookings: only `AvailableForOnlineBooking` doctors, not inside the cut-off, not beyond the booking
  window, one open booking per doctor per day; portal cancel/reschedule closes at the cut-off.
* While video consultations are switched off ([features.md](features.md)), nothing is booked, rescheduled or added
  to the waitlist as a video consultation, from any channel: 422 `feature.disabled`. The switch is read for the
  facility of the slot booked (a waitlist request: the facility it waits at), so an online booking at a branch with
  video switched off is refused too. Video appointments already booked stay; rescheduling one with
  `isTelehealth: false` moves it to an in-person visit, and cancelling works as always.
* Rescheduling books the new slot and marks the old row `Rescheduled` in the same transaction; online prepayment moves
  to the new booking; the freed slot is offered to the waitlist. A booking moved before it is paid hands its gateway
  orders to the new booking (FO-6): the one it was being paid with, which it no longer names, and each earlier one no
  payment was found on become the new booking's `ReplacedOrders`. The gateway can still take money on them (a checkout
  left open, a UPI request approved late), and Billing's webhook, re-check and settlement match then find it under the
  new booking: its own payment when nothing else paid it, a second payment refunded otherwise. The new booking starts a
  payment of its own, at its own fee. Billing refunds a payment recorded on the old booking all the same, when the new
  booking does not carry it (`AdvanceService.SyncAppointmentAsync`). The portal's payment confirm and verify, asked about
  the old booking, follow the move (`AppointmentPaymentService.CarrierAsync`) and answer for the new booking: a payment on
  a carried order is recorded there (`TakeReplacedOrderPayment`), never refused as `payment.order_mismatch` or
  `payment.not_started`, which would have the patient pay again.
* The patient is read again under the patient's lock before anything is booked: a merge (`PatientsMerged`) and a
  recorded death (`PatientDeceased`) take the same lock in their own transaction, so a booking that waited for one finds
  the record merged (422 `patient.merged`) or the patient deceased (422 `patient.inactive`).
* **The restricted-record rule (EHR-07, FO-3).** The appointment list, the calendar and the waitlist show a patient
  whose chart the user may not open as the OPD queue does (`AppointmentPrivacy`, `PatientAccessGuard.WithheldChartsAsync`):
  a restricted (VIP) record by its initials ("R. K. S. (restricted)"), the UHID kept; a record in a sensitive category
  the user does not hold by its name. Either way the booking's own words (its reason and notes, a waitlist request's
  notes) are left out, and nothing says why. Opening a booking's details is refused (403 `patient.restricted`) when the
  patient is restricted and the user may not open the record. The front desk still books and manages a restricted
  patient's bookings (book, reschedule, cancel, confirm, no-show; the waitlist's add, book and cancel; check-in), and
  what those answer with is masked as the lists are: initials, and no reason or notes. The patients a doctor's leave,
  block or schedule change strands are listed the same way, in the save's answer and the stranded lists.
* **Merged records (FO-2).** When a duplicate record is merged into another, `PatientsMergedHandler` moves the
  duplicate's appointments and waitlist requests to the record kept, in the merge's transaction, under both records'
  booking locks. A patient never holds two bookings at one time: a duplicate's open booking that overlaps one the record
  kept holds (booked, confirmed, checked in or with the doctor) is cancelled (`Duplicate`, by the system, no message),
  and of the two the one paid online is kept when only one is, unless the record kept's is already checked in or with
  the doctor. A patient waits once for a doctor: of two open requests for one doctor, one a slot was offered on stays over
  one still waiting; otherwise the duplicate's is cancelled. Onto a record whose patient has died, the duplicate's open
  bookings and requests are cancelled, as at the death. Everything else moves as it is, history included. Audited as `scheduling.bookings_moved`.
* **A patient who has died (FO-4).** Marking a patient deceased (`Patient.SetDeceased`: a death certificate, an expired
  discharge, or the record's own mark approved) raises `PatientDeceased`, and `PatientDeceasedHandler` cancels every open
  booking from the time of death on (`Other`, "Cancelled when the patient's death was recorded.", by the system, no
  message) and closes the open waitlist requests; a prepayment is refunded as for any cancellation. Audited as
  `scheduling.bookings_ended_at_death`. The freed slots are not offered to the waitlist there; they are free to book. Taking
  the mark back restores nothing. Whatever way a patient came to be marked deceased, no confirmation, reminder,
  cancellation, doctor-unavailable notice or waitlist offer goes for them (`AppointmentNotifier`), the reminder job leaves
  their bookings out of its batch, and a freed slot is not offered to them; the same holds for a record merged into
  another or no longer in use.
* **An unpaid booking is never cancelled for non-payment by HC360** (gap #35, decided by the hospital on
  2026-11-06). A portal booking whose online payment was started and never made stays booked and keeps its slot:
  a payment that failed, expired or was abandoned changes nothing, reminders go out as for any booking, and the
  patient can pay again online until the slot (`canPay`, while a gateway is set up) or pay at the hospital. Only a
  member of staff who is signed in can cancel with `PaymentNotReceived`; the domain refuses that reason from the
  patient or from anything that runs on its own (422 `appointment.payment_cancel_staff_only`), so no job, event
  handler or gateway answer can give it.
* Check-in is allowed on the appointment day only. It calls `VisitService.CreateAsync` (visit + queue token; no token
  for telehealth), which looks for the patient's open visit and saves the new one under the patient's lock, so two
  desks checking the same patient in at once make one visit and one token ([patients.md](patients.md#check-in)). If
  the patient already has an open OP visit today in that department (409 `visit.already_open`), the appointment is
  linked to it (`linkedExistingVisit: true`).

## Endpoints

All staff endpoints are facility-scoped by the platform query filter. Validation errors are 400, rule violations 422,
conflicts (slot full, overlap, duplicates, concurrency) 409.

### Schedules and exceptions — `/api/v1/scheduling`

| Method | Path | Permission | Request → Response |
|---|---|---|---|
| GET | `/schedules?practitionerId&departmentId&activeOnly` | `schedules.manage` or `appointments.read` | → `ScheduleDto[]` (names, `slotsPerSession`, `version`) |
| GET | `/schedules/{id}` | same | → `ScheduleDto` |
| POST | `/schedules` | `scheduling.schedules.manage` | `CreateSchedulesRequest` (practitionerId, departmentId, **weekdays[]**, startTime, endTime, slotMinutes, capacityPerSlot, mode, room, effectiveFrom/To, notes) → 201 `SchedulesCreated { ids }` |
| PUT | `/schedules/{id}` | `scheduling.schedules.manage` | `UpdateScheduleRequest` (+ isActive, **version**) → `ScheduleSaved { id, affectedAppointments[], patientsToTell, tellAt }`: every booking taken from the session that no session covers any more, and every other booking of the doctor's this change was the first to leave without a session (one another session covered for a while, or an extra session's), no cap; how many of their patients are to be told, and when: ten minutes after the save (below) |
| DELETE | `/schedules/{id}` | `scheduling.schedules.manage` | → `ScheduleSaved` (the bookings the deletion strands, told as above) |
| GET | `/schedules/stranded` | `scheduling.appointments.manage` or `scheduling.schedules.manage` | → `StrandedSession[] { scheduleId, practitionerId, practitionerName, weekday, startTime, endTime, deleted, isActive, totalCount, waitingToBeTold }`: this branch's weekly sessions, changed or deleted, with bookings taken from them that a change left without a session and that no session covers now, so each list can be opened, a deleted session's too; and, one row per doctor with `scheduleId`, `weekday`, `startTime` and `endTime` null, the bookings at this branch that the doctor's extra sessions gave, withdrawn or cut since. A row leaves once each of its bookings is rebooked or cancelled, or a session covers it again |
| GET | `/schedules/{id}/stranded?page&pageSize` | `scheduling.appointments.manage` or `scheduling.schedules.manage` | → a page of `StrandedPatients` (as for a leave, with `scheduleId`) of the bookings taken from the session that a change to the doctor's schedule left without a session while their time was still to come (each marked, below), whichever change it was, and that no session covers now, their time passed since or not, until each is rebooked or cancelled; a deleted session's list stays until each booking is handled. Another branch's session, deleted or not, is not found (404), as for changing or deleting it |
| POST | `/schedules/{id}/notify-patients?page&pageSize` | `scheduling.appointments.manage` | → `StrandedPatients`: as for a leave; 404 for another branch's session, and nobody is told |
| GET | `/exceptions?practitionerId&from&to` | `schedules.manage` or `appointments.read` | → `ScheduleExceptionDto[]` (default: today + 90 days) |
| POST | `/exceptions` | `scheduling.schedules.manage` | `SaveScheduleExceptionRequest` (practitionerId, type, fromDate, toDate, startTime?, endTime?, reason, allFacilities, extra-session fields) → 201 `ScheduleSaved` (every booking a new leave/block strands, with `patientsToTell` and `tellAt`); a leave's or block's patients are told at once (below) |
| PUT | `/exceptions/{id}` | `scheduling.schedules.manage` | `SaveScheduleExceptionRequest` (+ version) → `ScheduleSaved`; patients newly stranded are told, nobody twice; a booking it no longer covers is forgotten, so a later leave over it tells the patient again. An extra session cut or moved off its bookings strands those no other session covers, as a session change does (told ten minutes later) |
| DELETE | `/exceptions/{id}` | `scheduling.schedules.manage` | → `ScheduleSaved`: a leave's or block's bookings are stranded no longer (unless another leave covers them), their notices are forgotten and their reminders go as due; an extra session's bookings that no other session covers are stranded, listed and told as for a session change. Another branch's entry: 403 |
| GET | `/exceptions/{id}/stranded?page&pageSize` | `scheduling.appointments.manage` or `scheduling.schedules.manage` | → a page (default 25, at most 200) of `StrandedPatients { exceptionId, scheduleId, practitionerId, smsReady, smsNote, patients[] { appointmentId, number, patientName, phoneMasked, startsAt, status, toldAt, tellAt, notices[] { channel, status, error }, notToldReason, timePassed }, page, pageSize, totalCount, waitingToBeTold }`, in the order of their times (those whose time has passed first, the oldest first), every booking the leave strands (no cap), its time passed or not, until each is rebooked or cancelled. Another branch's leave or block is not found (404), as changing it is refused; a leave of every branch lists the doctor's bookings at every branch |
| POST | `/exceptions/{id}/notify-patients?page&pageSize` | `scheduling.appointments.manage` | → `StrandedPatients`: every patient the leave or block strands, still to come and neither told nor to be told yet about their booking (one a message could not reach when it was saved), is told at once by SMS and WhatsApp (`appointment.doctor_unavailable`) with a link to choose another time; nothing is rebooked. 404 for another branch's leave or block, and nobody is told |
| GET | `/practitioners/{practitionerId}/extra-sessions/stranded?page&pageSize` | `scheduling.appointments.manage` or `scheduling.schedules.manage` | → a page of `StrandedPatients` (as for a leave, with `practitionerId`) of the bookings at this branch that the doctor's extra sessions gave (no weekly session) and that a change left without a session (the extra session withdrawn, cut or moved), each marked, their time passed since or not, until each is rebooked or cancelled |
| POST | `/practitioners/{practitionerId}/extra-sessions/notify-patients?page&pageSize` | `scheduling.appointments.manage` | → `StrandedPatients`: as for a leave, for that list |

### Slots — `/api/v1/scheduling/slots`

| Method | Path | Permission | Request → Response |
|---|---|---|---|
| GET | `/slots?practitionerId|departmentId&from&to&mode&includeFull` | `appointments.read` or `appointments.book` | ≤ 31 days → `PractitionerAvailability[] { practitionerId, practitionerName, departmentName, offersTelehealth, freeSlots, slots[] }`; `SlotDto { startsAt, endsAt, date, localStart, localEnd, capacity, booked, available, mode, facilityId, departmentId, room }` |

### Appointments — `/api/v1/scheduling/appointments`

| Method | Path | Permission | Request → Response |
|---|---|---|---|
| GET | `/` | `scheduling.appointments.read` | paging + `from,to,practitionerId,departmentId,patientId,status,channel,telehealth,search` (UHID/mobile/name/appointment no.); sort `startsAt,number,patient,status,bookedAt` → `PagedResult<AppointmentListItem>` |
| GET | `/calendar` | `scheduling.appointments.read` | `from,to` (≤ 31 days), `practitionerId,departmentId,status,includeCancelled` → `CalendarAppointment[]` (max 3 000) |
| GET | `/summary?date&departmentId` | `scheduling.appointments.read` | → `AppointmentDaySummary` (status counts, telehealth/online counts, per-doctor capacity, booked, checked-in, no-show, free slots) |
| GET | `/{id}` | `scheduling.appointments.read` | → `AppointmentDetail` (with reschedule `history[]`); restricted-record guard + PHI access audit |
| POST | `/` | `scheduling.appointments.book` | `BookAppointmentRequest` (patientId, practitionerId, startsAt, channel ≠ Portal, visitType, isTelehealth, reason, notes, overbook, notifyPatient, waitlistEntryId) → 201 `AppointmentDetail` |
| POST | `/{id}/reschedule` | `scheduling.appointments.manage` | `RescheduleAppointmentRequest` (startsAt, practitionerId?, isTelehealth?, reason, overbook, notifyPatient) → `AppointmentDetail` of the **new** booking |
| POST | `/{id}/cancel` | `scheduling.appointments.manage` | `CancelAppointmentRequest` (reasonCode `PatientRequest|DoctorUnavailable|HospitalRequest|Duplicate|PaymentNotReceived|Other`, reason — required for Other, notifyPatient) → `AppointmentDetail` |
| POST | `/{id}/confirm` | `scheduling.appointments.manage` | → `AppointmentDetail` |
| POST | `/{id}/no-show` | `scheduling.appointments.manage` | only after the start time → `AppointmentDetail` |
| POST | `/{id}/check-in` | `scheduling.appointments.manage` | `CheckInAppointmentRequest` (payerType, payerId, priority, chiefComplaint, issueToken; send `{}` for defaults) → `CheckInResult { appointmentId, visitId, visitNumber, tokenLabel, linkedExistingVisit }` |

### Waitlist — `/api/v1/scheduling/waitlist`

| Method | Path | Permission | Request → Response |
|---|---|---|---|
| GET | `/?practitionerId&departmentId&status` | `scheduling.appointments.read` | open entries by default → `PagedResult<WaitlistEntryDto>` |
| POST | `/` | `scheduling.appointments.book` | `AddToWaitlistRequest` (patientId, practitionerId, preferredFrom/To ≤ 60 days, preferredSession, isTelehealth, channel, notes) → 201 `WaitlistEntryDto` |
| POST | `/{id}/cancel` | `scheduling.appointments.manage` | → 204 |
| POST | `/{id}/book` | `scheduling.appointments.book` | `BookFromWaitlistRequest` (startsAt, visitType, reason, overbook) → 201 `AppointmentDetail` |

### Online Doctor Appointment (public) — `/api/v1/public/doctors`

Anonymous, `RequireRateLimiting("public")`. Only active doctors with `AvailableForOnlineBooking` and at least one
active session are listed; requests carry no facility, so every branch is shown unless `facilityId` is passed.
Booking online needs the portal, so every endpoint answers 503 `feature.disabled` while the patient portal is switched
off. While video consultations are off (for `facilityId`, else hospital-wide), no doctor offers them
(`offersTelehealth: false`, no `nextTelehealthAt`), `telehealth=true` lists nobody and its slots answer 422
`feature.disabled`, and sessions and slots for both modes are shown as in person ([features.md](features.md)).

| Method | Path | Request → Response |
|---|---|---|
| GET | `/?search&specialtyId&departmentId&facilityId&language&telehealth&page&pageSize` | pageSize ≤ 50 (default 12) → `PagedResult<PublicDoctor>` (name, gender, qualification, specialty, department, languages, feeNew, feeFollowUp, currency INR, offersTelehealth, facilities, **nextAvailableAt**, **nextTelehealthAt**) |
| GET | `/filters?facilityId` | → `DirectoryFilters` (specialties, departments with doctor counts, languages, facilities, cutoffMinutes, windowDays) |
| GET | `/{id}?facilityId` | → `PublicDoctorProfile` (card, bio, followUpValidityDays, weeklySessions) |
| GET | `/{id}/slots?from&to&telehealth&facilityId` | ≤ 14 days, never inside the cut-off or beyond the window → `PublicSlotDay[] { date, slots[{ startsAt, endsAt, localTime, mode, facilityId, seatsLeft }] }` |

### Patient portal — `/api/v1/portal/appointments`, `/api/v1/portal/waitlist`

Permission `portal.access`; every query is limited by `PortalPatientScope` (own and family records); a record outside
the scope answers 404.

| Method | Path | Request → Response |
|---|---|---|
| GET | `/api/v1/portal/appointments?scope=upcoming|past|all` | → `PortalAppointment[]` (doctor, specialty, department, branch, status, payment, fee, `canCancel`, `canReschedule`, `canPay`) |
| GET | `/api/v1/portal/appointments/{id}` | → `PortalAppointment` |
| POST | `/api/v1/portal/appointments` | `PortalBookAppointmentRequest` (patientId, practitionerId, startsAt, visitType, isTelehealth, reason, payOnline, telehealthConsent: required true for a video consultation, recorded as the patient's `Telehealth` consent unless one is in force, and only when the sign-in identifies the patient, their verified number with no other patient on it (FO-5): booked through a family link or on a number the family shares, the consultation is booked and the doctor takes the patient's own consent by voice at the start of the call) → 201 `PortalBookingResult { appointment, payment?: PaymentCheckout, message? }` |
| POST | `/api/v1/portal/appointments/{id}/cancel` | `PortalCancelAppointmentRequest` (reason) → 204 |
| POST | `/api/v1/portal/appointments/{id}/reschedule` | `PortalRescheduleAppointmentRequest` (startsAt, reason) → `PortalAppointment` (new booking) |
| POST | `/api/v1/portal/appointments/{id}/payment` | → `PaymentCheckout { provider, orderId, amount, currency, checkoutKey, paymentLinkUrl }` (422 when the gateway is unavailable) |
| POST | `/api/v1/portal/appointments/{id}/payment/confirm` | `ConfirmPaymentRequest` (orderId, paymentId, signature) → `PortalAppointment` |
| POST | `/api/v1/portal/appointments/{id}/payment/verify` | Server-to-server status check with the gateway, for checkouts without a signature (the training gateway) → `PortalAppointment`; 422 `payment.not_captured`, `payment.not_started`, `payment.gateway_unavailable`. Safe to repeat |
| GET | `/api/v1/portal/waitlist` | → `PortalWaitlistEntry[]` |
| POST | `/api/v1/portal/waitlist` | `PortalJoinWaitlistRequest` → 201 `PortalWaitlistEntry` |
| POST | `/api/v1/portal/waitlist/{id}/cancel` | → 204 |

**Online payment.** `IPaymentGateway` is optional: if no gateway is registered, order creation fails, or the fee is
zero, the booking stays and becomes `PayAtHospital`. Confirmation verifies `VerifySignature("{orderId}|{paymentId}",
signature)` (Razorpay convention) and, when the gateway can report it, rejects orders that are not captured (failed,
expired, cancelled or refunded). The payment's `PaidAt` is when the gateway took the money (never later than now), so
the advance Billing receipts is dated that day. Nothing is posted to billing; `AppointmentPaymentCaptured` is raised
instead. Each time the portal attaches an order (at booking, or with Pay), the booking keeps when (`PaymentStartedAt`),
so the page the gateway sends the patient back to can ask which payment was started last
(`GET /api/v1/portal/payments/latest`, [billing.md](billing.md)). When the patient closes the page after paying,
Billing's gateway webhook or its re-check job calls `VerifyWithGatewayAsync` for the booking (found by its gateway
order, indexed), so the booking is still confirmed; see [billing.md](billing.md#gateway-reconciliation-int-pg).

**A payment started again.** Before a new order replaces the booking's order, the gateway is asked what became of it:
one paid after all is recorded (the portal says "already paid"), and while one is still being paid, or the gateway
cannot say, no new order is made. The order replaced is remembered (`ReplacedPaymentOrder`), because the gateway can still
take money on it: the first checkout left open on another tab or phone, or a UPI request approved late. A payment on it
is found by the gateway's webhook, Billing's re-check and the settlement match, which ask the gateway
(`CheckReplacedOrderAsync`, server to server) and record it with `Appointment.TakeReplacedOrderPayment`:

* **The booking was not paid online yet:** it is the booking's own payment. The order it was made on becomes the
  booking's order again, the one that had replaced it is remembered in its place (money taken on that later is a second
  payment), and `AppointmentPaymentCaptured` is raised as for any payment.
* **Another payment had paid the booking:** it is a second payment. It is recorded on the replaced order and
  `AppointmentPaidTwice` is raised; Billing keeps it as the patient's advance, linked to the booking, and asks for its
  refund, which a second person approves. The booking keeps the payment that paid it.

Recording the same payment again changes nothing; another payment on an order that already has one is refused
(`payment.order_paid`).

## Events

| Direction | Event | Notes |
|---|---|---|
| Raised | `AppointmentBooked` (Platform.Contracts) | every booking, including the new row of a reschedule; `Channel` is the enum name |
| Raised | `AppointmentCancelled` (Platform.Contracts) | cancellation (reason text or code description) and the old row of a reschedule (`"Rescheduled to {number}"`) |
| Raised | `AppointmentPaymentCaptured` (`Modules.Scheduling.Domain`) | verified online prepayment — for Billing to issue an advance receipt / refund after cancellation |
| Raised | `AppointmentPaidTwice` (`Modules.Scheduling.Domain`) | a second payment, on an order the booking had before its current one, after another payment had paid it — for Billing to keep as an advance and ask for its refund |
| Handled | `VisitCreated` (Patients) | visit with `AppointmentId` → appointment `CheckedIn` + `VisitId` (same transaction) |
| Handled | `VisitStarted` (Patients) | the linked appointment moves to `InConsultation` (queue token started or encounter opened) |
| Handled | `VisitCompleted` (Patients) | appointment `Completed` |
| Handled | `VisitCancelled` (Patients) | check-in reverted (`Booked`/`Confirmed`) |
| Handled | `PatientsMerged` (Patients) | the duplicate's appointments and waitlist requests move to the record kept; one booking at a time, one request per doctor (above) |
| Handled | `PatientDeceased` (Patients) | open bookings from the time of death on cancelled, open waitlist requests closed, no message (above) |

Real time: `appointments.changed` on `Topics.Facility(facilityId)` with `{ id, practitionerId, departmentId, status,
startsAt }` after every change. Check-ins through the Patients visit screen also publish `visits.changed`.

## Notifications

| Template | Channels | When | Values |
|---|---|---|---|
| `appointment.confirmed` | SMS, WhatsApp | booked or rescheduled | name, doctor, date, time, reference, mode, hospital |
| `appointment.reminder` | SMS, WhatsApp | 24 h and 2 h before (job) | same |
| `appointment.cancelled` | SMS, WhatsApp (WhatsApp template seeded here) | cancelled | same |
| `appointment.waitlist` | SMS, WhatsApp (seeded here) | a matching slot was freed | name, doctor, date, time, link, hospital |
| `appointment.doctor_unavailable` | SMS, WhatsApp (seeded here) | a leave or block that strands the booking is saved (at once), or a change to the doctor's sessions leaves it without a session (ten minutes later, unless a session covers it again by then), and `notify-patients` for any not reached then; once each time the booking becomes stranded, queued by the outbox | name, doctor, date, time, reference, mode, hospital, link (`{portal}/portal/doctors/{doctorId}?reschedule={appointmentId}`) |

Messages expire at the appointment time (outbox TTL). They name the doctor, whose speciality can reveal the care, so a patient in a protected category (`SensitiveCategory`) whose mobile number another active patient shares gets none of them (`SharedNumbers.HiddenFromNumberAsync`); the desk tells that patient in person.

**Telling the patients a doctor's leave strands.** Saving a leave or block (`POST`/`PUT /exceptions`), or any change to
the doctor's sessions (a weekly session added, changed or deleted, `POST`/`PUT`/`DELETE /schedules`; an extra session
saved or withdrawn, `POST`/`PUT`/`DELETE /exceptions`), tells the patients of every booking it strands, still to come, by
SMS and WhatsApp, that the doctor is not available and to choose another time from the link; nothing is rebooked or
cancelled and no other doctor is booked for them. Every change to a doctor's schedule is saved under the doctor's
advisory lock (`AdvisoryLocks.DoctorKey`), with the doctor's notices brought in line in the same transaction
(`StrandedPatientNotifier.RefreshAsync`):

* **Every booking left without a session is found, by whichever change it was.** Each change, whichever session it was
  to, reads every open booking of the doctor's still to come, at every branch, that no weekly or extra session covers
  now, whatever session it was taken from: one taken from a session ended, cut or deleted; one a later session covered
  for a while and then lost (a change of hours is saved as the old session ended and a new one added, as sessions cannot
  overlap, and the new one may be cut or deleted later); one an extra session gave, withdrawn or cut since; or one an
  extra session added for stranded patients covered until it was withdrawn. Each is marked (`SessionStranded`, below),
  listed, gets no reminder, and its patient, if not told yet, is told; the save lists the session's own and those it was
  the first to find (`affectedAppointments`).
* **A session change's patients are told after ten minutes.** Its notices are claimed with the save, but their outbox
  message is due ten minutes later (`StrandedPatientNotifier.SessionChangeWait`): a replacement session saved in that
  time (the new hours of an end-and-replace) covers the bookings again, their notices go, and the outbox step passes over
  them, so nobody is told to choose another time for nothing. The save says how many patients will be told and when
  (`patientsToTell`, `tellAt`), and the schedules screen's dialog after the save repeats it ("2 patients will be told at
  10:52 … If the session's hours only moved, add the new session now"). A leave's or block's patients are told at once,
  and so are those the staff's *Tell* action reaches.
* **Once each time a booking becomes stranded.** The notice is claimed in `scheduling.appointment_reminders` (kind
  `DoctorUnavailable`, unique per booking), for every booking in one statement (`INSERT … SELECT … FROM unnest(…) ON
  CONFLICT DO NOTHING RETURNING …`), so saving the leave again, or another leave over the same booking, tells nobody
  twice, and two saves at the same moment tell the patient once.
* **Forgotten once it is stranded no longer.** A booking the leave no longer covers (shortened, edited, moved to another
  doctor or withdrawn), or one a session covers again, loses its notice in the same save: its reminders resume (below),
  and a later leave over it tells the patient again, as their last message ("your appointment is on Thursday") said to
  come. A booking still covered by another leave keeps it.
* **The messages from the outbox.** The save only claims the notices and queues one outbox message per 50 bookings
  (`scheduling.stranded-notice`, on the local lane, `StrandedNoticeHandler`), so saving a long leave of a busy doctor
  stays quick. The outbox step, under the doctor's lock too, reads each notice whose messages are not queued yet, reads
  the booking and the patient as they are then, queues the SMS and WhatsApp (each a message of its own on the internet
  lane), and only then keeps their notification log ids on the notice, in one statement that only a notice still waiting
  for them takes (`notification_log_ids IS NULL`). Messages of a notice another delivery stored first, or of one gone
  meanwhile, are let go unsent; so are those of a try that fails on the way, whatever fails: the outbox saves a failed
  delivery's changes with its outcome, and the notice is left waiting for the outbox's next try, which tells the patient
  once. A booking stranded no longer by then is passed over; a patient with no contact any more, or a booking cancelled,
  moved or whose time came meanwhile, loses the notice, for the desk to call. Each booking is told on its own, in a
  savepoint of the outbox's transaction: one that fails (a patient's record that cannot be read, say) is logged and left
  waiting, not told (the list shows it as not told yet, its messages on their way), the others in its batch are told,
  and the step then fails, so the outbox saves the others' messages and tries the batch again later for the ones left;
  the next try passes over those told.

A patient who cannot be told by message (no mobile number; or a record hidden from a shared number, with a reason that
does not name the category) is not messaged and is listed for the desk to call; the staff's *Tell n patients by
SMS/WhatsApp* action (`notify-patients`) reaches anyone still to come and not told since (a number added, say). SMS in
India goes only on a template registered on the DLT portal (TRAI TCCCPR 2018): where the SMS provider needs the DLT
template id (anything but the simulator and Twilio) and the template has none, the SMS is not queued, the patients are
told on WhatsApp alone and the list says why (`smsReady`, `smsNote`). Telling is audited
(`scheduling.leave.patients_notified`, on the leave, block, session or doctor, naming the bookings and when they are
told).

**Bookings HR's leave or roster leaves outside duty (ROS-07).** Approving a leave in HR, cancelling an approved one,
publishing a roster period and changing a published one tell Scheduling inside HR's transaction
(`IDoctorDutyListener`, implemented by `DoctorDutyListener`), with the doctors and days changed. For each doctor, under
the doctor's advisory lock (taken alone, as a leave saved here takes it), it reads the open bookings still to come on
those days that the doctor's duty no longer allows (`StrandedLookup.OffDutyAsync`), and brings the notices in line as a
leave saved here does (`StrandedPatientNotifier.RefreshAsync`): their patients are told at once, once, their reminders
stop, and a booking allowed again (the leave cancelled, the roster changed back) loses its notice. They are not in the
front office's stranded lists below, which are kept per leave, weekly session and extra session of Scheduling's.

**The front office's list.** `GET /exceptions/{id}/stranded` (a leave or block), `GET /schedules/{id}/stranded` (the
weekly session the bookings were taken from) and `GET /practitioners/{id}/extra-sessions/stranded` (the bookings a
doctor's extra sessions gave) list every booking stranded, page by page, with no cap: who was told and when (date and
time; the time the messages were queued), or when they are to be (`tellAt`: "To be told 22 Nov 2026, 10:52" during a
session change's wait, "Being told · messages on their way" once it is over, or while the outbox retries a booking that
failed), each booking's own messages by channel (the ids its notice keeps, so a patient with two bookings stranded sees
each one's alone) and how each fared (queued, sent, failed, skipped, suppressed by a WhatsApp STOP). A booking stays
until it is rebooked or cancelled, or the doctor is there for it again; one whose time has passed with nobody handling
it stays too, marked `timePassed` ("Time passed: book a new appointment"), the oldest first, and its patient is not
messaged any more. A booking left without a session is marked, by whichever change found it, as `SessionStranded` in
`scheduling.appointment_reminders` (not a message; it goes with the notice once the booking is stranded no longer),
told or not (no mobile number, say), and listed under the weekly session it was taken from, or, given by an extra
session, under the doctor's extra sessions at its branch; so a later change keeps an earlier change's bookings on the
list, their time passed or not, and a booking whose time had passed before it lost its session is never listed. The
schedules screen shows what a session change strands as the save returned it, with when the patients are told, and
opens a leave's list after its save and from its row (*Bookings the leave takes away*), and a session's from the
session itself (*Bookings the session takes away*); the sessions with bookings still to move are listed under the week
(*Sessions changed or deleted with bookings to move*, `GET /schedules/stranded`), a deleted session too, and a row per
doctor for their extra sessions (*Extra sessions*, "Withdrawn or cut"), so every list is reached. Staff who manage
bookings move, cancel and tell from a list; those who manage the schedules but not bookings read every list, a leave's
too, and ask the front office to move them. A list is this branch's: another branch's session, leave or block is not
found (404), as changing it is refused. A leave of every branch lists the doctor's bookings at every branch, on purpose:
the doctor is away from all of them, and each branch's desk sees whom to call.

**Reminders.** A stranded booking gets no 24-hour or 2-hour reminder while it is stranded (`ReminderPolicy`,
`doctorAway`), and none is marked sent or skipped: once the leave is withdrawn or shortened off the booking, or a session
covers it again, the reminder still due goes as usual. The job leaves stranded bookings out of its batch rather than
skipping them in it, so a long leave cannot fill every batch and hold up other patients' reminders, and checks again in
its own transaction, under the batch's doctors' locks taken shared: a leave saved while the pass runs is either seen
before a reminder goes, or waits for the pass and then tells the patient.

**The waitlist.** A slot freed inside a doctor's leave or block, or one no session covers any more, is offered to
nobody on the waitlist: cancelling or moving such a booking is the front office's work on the list, and the freed time
has no doctor (`WaitlistService.OfferFreedSlotAsync`).

## Background job

`AppointmentReminderService` (every 5 minutes, only when `PlatformOptions.RunsJobs`): sends due 24 h / 2 h reminders
exactly once (each claimed in `scheduling.appointment_reminders` with the outbox message; a concurrent worker's insert
does nothing), skips reminders that were due before the booking was made, sends none for a stranded booking (left out of
the batch and checked again under the doctors' locks, nothing claimed, so it goes if the leave is withdrawn), and expires
stale waitlist requests. The notices to stranded patients go through the outbox (`scheduling.stranded-notice`, above).

## Settings

| Key | Default | Meaning |
|---|---|---|
| `scheduling.onlineBookingCutoffMinutes` | 30 | online booking/changes close this long before the slot |
| `scheduling.onlineBookingWindowDays` | 30 | how far ahead patients can book online |
| `scheduling.portalUpcomingBookingLimit` | 5 | how many upcoming appointments one portal account may hold, for the patient and their family together (1–50) |
| `portal.baseUrl` | — | the hospital's public https address, used in waitlist links (`{base}/portal/doctors/{practitionerId}`) |

`portal.baseUrl` is the hospital's public https address (for example `https://care.nanahospitals.in`); patient links are `{base}/portal/...`.
It is read through the Platform helper `PortalAddress` (shared with Engagement, Telehealth and printed QR codes); a
plain http value reads as "not configured", because patient links can carry personal tokens.

## Permissions

| Permission | Default roles |
|---|---|
| `scheduling.schedules.manage` | HospitalAdmin, FrontOffice |
| `scheduling.appointments.read` | FrontOffice, Doctor, Nurse, HospitalAdmin, CrmExecutive |
| `scheduling.appointments.book` | FrontOffice, HospitalAdmin, CrmExecutive, Doctor, Nurse |
| `scheduling.appointments.manage` | FrontOffice, HospitalAdmin, CrmExecutive, Nurse |

## Seed data

* Always: `appointment.cancelled` (WhatsApp) and `appointment.waitlist` (SMS, WhatsApp) templates.
* `SeedDemoData` only: Monday–Saturday 09:00–13:00 and 17:00–19:00, 15-minute slots, one patient per slot for every
  active consultant (mode Both for telehealth doctors), and eight demo appointments today/tomorrow (phone, portal,
  online, walk-in, one video consultation, one cancellation). Demo rows raise no events (no SMS).

No billable service codes are seeded (consultation charges come from Billing's catalogue: `CONS-NEW`, `CONS-FU`, `CONS-TELE`).

## Not covered yet

* **Orders replaced before the replaced orders were kept** (migration `AppointmentReplacedOrders`) are not known: a
  payment on one shows only in the settlement, as a payment without a receipt, as before.
