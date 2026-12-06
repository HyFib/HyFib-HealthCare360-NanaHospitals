# Tasks module (task assignment and tracking across the journey)

Project: `src/server/Modules/HyFib.HealthCare360.Modules.Tasks` · schema `tasks` · layer 8 (it reads Patients, Clinical,
Inpatient and Billing, and no module reads it). It covers **TSK-01..09**: one list of work for the hospital, so that
each step of a patient's visit has an owner, a due time and a record of how long it took.

## What a task is

A `WorkItem` has a kind (`TypeCode`), title, priority, status (Open, InProgress, Blocked, Done, Cancelled), an assignee
user and/or a role queue, a department, an optional patient, the record that caused it (`SourceModule` and
`SourceReference`), a due time, start and completion times and an escalation level. Each change adds a
`WorkItemHistory` line (who, when, what), and `WorkItemComment` holds comments. The state changes are methods of the
entity that return a `Result`, so the rules (a blocked task cannot be completed, a closed task cannot be blocked, a
reason is required to block, cancel or reopen) are tested without a database.

A task made from an event is identified by its kind and source record: a unique index on `(type_code, source_reference)`
(where the reference is set and the row is not deleted) and an existence check before each insert, so an event
delivered twice opens nothing twice.

## Journey tasks (automatic)

The handlers are in `Services/Handlers`; they run in the unit of work of the event, so the task and the record that
caused it commit together. The out-patient tasks follow the journey's own events (Platform
`OutpatientJourneyContracts.cs`, raised by the module that owns each step, keyed by the visit), so a task closes when
the visit's step is done, as the visit's journey (`GET /api/v1/visits/{id}/journey`) shows it.

| Event | Does |
|---|---|
| `VisitCreated` (outpatient) | Opens **Record vitals**, nurse queue |
| `VisitVitalsResolved` (a set taken for the visit, or why none was) | Closes it; opens **Consultation** for the visit's doctor |
| `VisitConsultationConcluded` | Closes the consultation; a signed prescription opens **Dispense** (pharmacist queue), "no medicines prescribed" sends the patient to the bill |
| `EncounterSigned` | Where the facility does not enforce the out-patient steps only: closes the consultation and, with no dispensing opened, sends the patient to the bill |
| `VisitPharmacyResolved` (every prescription dispensed, or the rest declined, bought outside or not in stock) | Closes **Dispense**; sends the patient to the bill |
| `VisitBillSettled` (the consultation bill) | Closes **Settle bill** |
| `VisitJourneyHoldOverridden` | Cancels the step's task with the override's reason, and moves the patient on as the step's doing would |
| `VisitCompleted` | Where the steps are enforced, cancels whatever is still open (nothing is left to do) |
| `VisitCancelled` | Cancels every open task of the visit |
| `DischargeInitiated` / `PatientDischarged` / `DischargeRevoked` / `AdmissionCancelled` | Opens, closes and cancels the **Discharge** task of the admission |

"Sends the patient to the bill" opens **Settle bill** (cashier queue) only while the visit's consultation bill is still
due, as its journey shows it: not for a free follow-up, a consultation charged at nothing or waived, or one already paid
at the desk. The pharmacy's invoices are settled at its own counter, at the dispensing, and have no task.

Not tracked yet: a lab sample collection has no source event.

## Lifecycle

Create, assign or reassign (supervisors), claim (take from a queue), start (also resumes a blocked task), block with a
reason, complete, cancel with a reason, reopen, and comment. Who may do what: the assignee, a member of the queue an
unassigned task waits in, and holders of `tasks.manage`. A task the system opened is cancelled or reopened by a holder of
`tasks.manage` only (403 `task.system_owned` for anyone else): it closes by itself when the work is recorded, and
cancelling it takes the step out of the visit's end-to-end record. A task the user may not see is answered as not found;
one the user may see but not work answers 403 `task.not_yours`; one of a restricted patient whose record the user may not
open answers 403 `patient.restricted` (see Patient data). A task's detail says which actions the user may take
(`canWork`, `canCancel`, `canReopen`, `canManage`), and the drawer offers only those.

## Service levels and escalation

The due time is `OpenedAt` plus the service level of the kind. Settings, per facility or global:

| Key | Meaning | Default |
|---|---|---|
| `tasks.sla.{type}` | Minutes a task of the kind may take (0: no due time) | vitals 15, consultation 30, dispense 15, settle bill 10, discharge 120 |
| `tasks.queue.{type}` | Role whose queue receives the kind | Nurse, (the doctor), Pharmacist, Cashier, Nurse |
| `tasks.escalation.level2Minutes` | Minutes overdue before the administrator is told | 30 |

`TaskEscalationJob` (a hosted `BackgroundService` on a 5-minute timer, like every other job in the repository; it takes an
advisory lock and heartbeats, and runs only where `RunsJobs` is set) raises an overdue task one level at a time:
level 1 tells the assignee, or the members of the role queue, and the holders of `tasks.manage`; level 2 tells the
holders of `tasks.escalations`. The level is stored, never lowered, and only raised once, so a second run, or two
servers, send nothing twice. Notifications are in-app (category `tasks`, link `/tasks?task={id}`).

## API (`/api/v1/tasks`)

| Route | Permission |
|---|---|
| `GET mine`, `queues`, `summary`, `types`, `{id}` | `tasks.read` |
| `GET /` (all), `tat`, `source/{module}/{reference}` | `tasks.manage` |
| `POST /` | `tasks.create` |
| `POST {id}/assign` | `tasks.manage` |
| `POST {id}/claim\|start\|block\|complete\|cancel\|reopen\|comments` | `tasks.work` (the service decides who may act on which task) |

`source/{module}/{reference}` is the end-to-end view of one visit: its tasks in order, with wait and turnaround of each
step. `tat` gives, per kind and over a date range (at most 366 days), the count, average, median, 90th percentile,
average wait and number late of the completed tasks.

## Permissions

| Permission | Default roles | Purpose |
|---|---|---|
| `tasks.read` | all staff roles | My tasks and queues; open a task I may see |
| `tasks.work` | all staff roles | Take, start, block, complete, cancel, reopen and comment on the tasks I may work |
| `tasks.create` | all staff roles | Raise a task by hand |
| `tasks.manage` | HospitalAdmin | All tasks, assign anyone's, turnaround, end-to-end view; receives level 1 escalations |
| `tasks.escalations` | HospitalAdmin | Receives level 2 escalations (an alert, not access) |

## Patient data

`PatientId` is on the task and in the privacy catalogue (`tasks.work_items`). Lists name a patient by UHID and name; a
restricted (VIP) patient by initials. Opening a task about a patient, and each action on it (assign, claim, start, block,
complete, cancel, reopen, comment), needs the patient's record open to the user (`PatientAccessGuard.EnsureCanOpenAsync`):
a restricted (VIP) patient's task needs `patients.restricted.read` or a break-the-glass grant, and is refused otherwise
(403 `patient.restricted`), the task left as it was. A sensitive category (HIV, mental health…) closes the chart, not the
task. Opening is audited as a record access. The steps the system opens and closes from the modules' events
(`TaskAutomation`) are no user's action and are not checked. The realtime message carries ids and the status only.

## Realtime

Topic `tasks:{facilityId}` (needs `tasks.read`), event `tasks.changed` with `{ facilityId, taskId, status,
assigneeUserId, assigneeRole }`, published through the outbox after the change commits. The assignee also gets it on
their `user:` topic. Clients refetch; roles are filtered on the client.

## Staff app

`src/web/apps/staff/src/modules/tasks` and `routes/_app/tasks`: **Tasks** (tabs My tasks, Queues, All tasks), a detail
drawer with history, comments and the actions the server allows, a form to raise a task, **Task turnaround**, and a
count of open tasks (red when one is overdue) beside the menu entry, from `ModuleManifest.badge`.

## Migration

`TskWorkItems`: `tasks.work_items`, `tasks.work_item_history`, `tasks.work_item_comments`. Expand-only.
