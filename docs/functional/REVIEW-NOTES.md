# Review notes: mismatches found while writing the functional guide

These came up while reading the code for the [functional guide](README.md), at commit `86afd9951`. Each one was checked against the code, but none has been fixed. Paths are relative to `src/web/apps/staff/src` (web) or `src/server` (server).

## Screens that say something the system does not do

1. **OT: the completion message claims the charges were posted.** Completing a surgery always shows "Surgery completed — OT charges were posted to the bill.", even when posting the charges failed.
   - The server completes the surgery whatever billing returns, and keeps the failure for **Retry billing**: `Modules/HyFib.HealthCare360.Modules.SpecialtyCare/Services/SurgeryService.cs` (`CompleteAsync`).
   - The message is in web `modules/ot/SurgeryStepper.tsx:372`.
   - The record's banner does show the failure, so only the message misleads.
2. **OT: moving a booked surgery doesn't warn that the WHO checklist starts again.** The move dialog warns only when an emergency consent waiver exists, saying that the waiver ends (web `modules/ot/BookingDialogs.tsx`).
   - Moving a scheduled case to another theatre or start time also resets the WHO checklist. Sign-in, Time-out, Sign-out, the time the patient entered the theatre and any waived counts are cleared: `SurgeryBooking.Schedule` calls `ResetChecklist()` (`Modules/HyFib.HealthCare360.Modules.SpecialtyCare/Domain/OperationTheatre/SurgeryBooking.cs:243`). The pre-operative checklist is kept.
   - The postpone dialog does say "the WHO checklist is reset"; the move dialog should say so too.
3. **OT: the operation note promises the ward will see the post-op orders.** The note says "The ward sees the post-op orders as soon as it is saved." (web `modules/ot/OperationNotePanel.tsx:381`), but no module outside the OT reads the post-op orders. The nursing station doesn't show them.
4. **MTP: "From 20 weeks" should be "over 20 weeks".** The rule asks for a second doctor's opinion only above 20 weeks (`OpinionsNeeded(weeks) => weeks <= 20 ? 1 : 2`, `MtpCase.cs:333`), so at exactly 20 weeks one opinion is enough.
   - The screens say a second opinion is needed "From 20 weeks": web `modules/mtp/MtpDialogs.tsx:336` and `:654`, and `routes/_app/mtp/$caseId.tsx:147`.
   - So does a server message: `Modules/HyFib.HealthCare360.Modules.SpecialtyCare/Domain/Mtp/MtpCase.cs:280`.

## Buttons and links shown to the wrong people

5. **Imaging worklist: View images** shows in every row menu (web `routes/_app/radiology/index.tsx:314`), but the viewer needs `radiology.images.view`. Doctors, radiographers and radiologists hold that permission by default; nurses see the item but can't use it.
6. **Sample collection: New walk-in order** isn't gated (web `routes/_app/lab/collection.tsx:184`), and neither is the New lab order screen. Nurses can collect samples, so they see the button and can fill in a whole order. Only front office and lab technicians hold `lab.orders.create`, so the server refuses the order on saving (`LabOrderEndpoints.cs:34`). Lab overview and Lab orders hide the button correctly.
7. **Critical call register** needs `lab.orders.read` (web `modules/lab/manifest.ts:86`). Radiologists and cardiologists don't hold it by default, so they can't open the register that lists their own critical calls.
8. **Patient profile: Portal access** tab shows even when the patient portal is switched off (web `routes/_app/patients/$patientId/index.tsx:264`). The ABDM tab beside it does follow its switch.

## An order that goes nowhere

9. **A dialysis line ordered in the EMR reaches no one and can't be closed.** The order composer offers dialysis, with up to 30 sessions.
   - Each order line raises `ServiceOrderPlaced`. Its handlers cover billing, diagnostics, blood, physiotherapy, surgery and diet, and none of them handles dialysis.
   - Billing leaves dialysis charges to the dialysis unit (`OrderPricing.BilledOnOrder` is procedures only).
   - **Mark as done** is offered only for procedure, surgery, diet and consultation lines (web `modules/emr/OrdersPanel.tsx:653`).
   - So the line stays **Pending** until someone cancels it, and the dialysis unit books its sessions by hand.
   - Consultation lines are not picked up either, but they can be marked done.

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
13. **`admin.roles.manage`, `admin.system.manage`, `admin.integrations.manage` and `admin.backups.manage`** are held only by Super admin. That is probably intended; it is listed so the choice is explicit.
