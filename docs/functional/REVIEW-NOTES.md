# Review notes: mismatches found while writing the functional guide

These came up while reading the code for the [functional guide](README.md), and each one was checked against the code. Items 1 to 13 were found at commit `86afd9951`. Items 1 to 9 have since been fixed, and the guide describes the fixed behaviour. Items 10 to 13 are still open, and so is item 14, found when the guide was brought up to commit `f7ac1ab26`. Paths are relative to `src/web/apps/staff/src` (web) or `src/server` (server).

## Fixed

[#464]: https://github.com/HyFib/HyFib-HealthCare360-NanaHospitals/pull/464
[#465]: https://github.com/HyFib/HyFib-HealthCare360-NanaHospitals/pull/465

| # | What was wrong | Fixed in | What the screen does now |
|---|---|---|---|
| 1 | OT: completing a surgery always said the OT charges were posted, even when posting failed. | [#464] | The message says whether the charges were posted, none were due, or posting failed, and who can retry billing (→ [04, Patient out of theatre](04-operation-theatre.md#step-patient-out-of-theatre)). |
| 2 | OT: moving a booked surgery didn't warn that the WHO checklist starts again. | [#464] | The move dialog names the WHO checks already recorded and warns that they will be done again; the pre-operative checklist is kept. |
| 3 | OT: the operation note promised that the ward sees the post-op orders. | [#464] | The note now says the post-op orders are not sent to the nursing station; recovery and the ward read them on the record or the printed note. Showing them at the nursing station has not been built. |
| 4 | MTP: the screens and a server message asked for a second opinion "From 20 weeks"; the rule needs it only over 20 weeks. | [#464] | They say "over 20 weeks", and the rule 3B message says "From 21 to 24 weeks". |
| 5 | Imaging worklist: **View images** showed to staff who can't open the viewer. | [#464] | It shows only with `radiology.images.view`. |
| 6 | Sample collection: **New walk-in order** showed to nurses, whose orders the server then refused. | [#464] | The button needs `lab.orders.create`, and the New lab order screen refuses anyone without it before the form. |
| 7 | Critical call register: radiologists and cardiologists couldn't open the register of their own critical calls. | [#464] | Radiology and cardiology readers see it too (Radiographer, Radiologist, Cardiology technician, Cardiologist). |
| 8 | Patient profile: the **Portal access** tab showed with the patient portal switched off. | [#464] | It shows only while the portal is on. |
| 9 | A dialysis line ordered in the EMR reached no one and could only be cancelled. | [#465] | The order waits on the Dialysis board under **Ordered, not booked**. Sessions booked for it move the EMR line to In progress and then Completed, and a new dialyzer can no longer be ordered from the EMR (→ [02, Orders](02-op-doctors-desk.md#section-orders-alt5); [05, Dialysis board](05-emergency-and-specialty-care.md#13-dialysis-board)). |

## Role defaults to review

10. **`mtp.certify`** is held by no role except Super admin. Out of the box, no doctor can open or act on an MTP case until an administrator grants it.
11. **`nursing.in_charge`** is held only by Hospital admin, so the nurse-in-charge tasks fall to the hospital administrator until a nurse is given the permission. These tasks are:
    - approving an abscondence;
    - accepting a transfer (doctors with the transfer permission can also do this);
    - being told when a verbal or telephone order is overdue for the doctor's countersignature.
12. Hospital admin is the only default holder of 35 permissions. Most are administration and setup, but these are day-to-day approvals that may be meant for another role:
    - `bloodbank.reactions.approve`: lowering a transfusion reaction's severity, which the guide describes as the blood bank medical officer's decision;
    - `inventory.adjustments.approve` and `purchase.approve`;
    - `crm.campaigns.approve`;
    - `rpm.alerts.escalation`;
    - `tasks.escalations`.
13. **`admin.system.manage`, `admin.integrations.manage` and `admin.backups.manage`** are held only by Super admin. That is probably intended; it is listed so the choice is explicit. (`admin.roles.manage` was here too; hospital administrators hold it by default since 24 December 2026.)

## A screen that names the wrong people

14. **Dialysis: who may go ahead on an overdue re-screening.** When a sero-negative patient's re-screening is overdue, the booking dialog and the session page say "only the nephrologist or the dialysis medical officer" may go ahead, with a clinical reason (web `modules/dialysis/DialysisDialogs.tsx:319` and `modules/dialysis/SessionPanels.tsx:441`).
    - The server accepts the reason only from the patient's own nephrologist or a practitioner registered as a consultant, signed in as themselves (`SeroSegregation.MayOverride`, `Modules/HyFib.HealthCare360.Modules.SpecialtyCare/Domain/Dialysis/SeroSegregation.cs:39`).
    - So a dialysis medical officer registered as a resident, or as anything but a consultant, is refused, while a consultant of any specialty is accepted. The screens and the rule should name the same people.
