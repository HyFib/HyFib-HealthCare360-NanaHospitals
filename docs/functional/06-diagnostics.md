# Diagnostics — laboratory, radiology and cardiology

This part covers the three departments under the **Diagnostics** menu section: **Laboratory**, **Radiology** and **Cardiology**. It follows a test from the order to the released report: sample collection, results and verification in the lab; scanning, images, PCPNDT Form F and reporting in radiology; recording, device output and reporting in cardiology. Lab technicians, pathologists, radiographers, radiologists, cardiology technicians and cardiologists do the work. Doctors and nurses use the same screens to collect samples, follow orders and read results.

## How the work flows

### Laboratory

1. **Orders.** A doctor's lab order from a consultation, ward or the emergency department reaches the lab by itself (→ see 02-op-doctors-desk.md, Consultation; 03-inpatient.md; 05-emergency-and-specialty-care.md). For walk-in and outside-referral patients, staff create the order at **New lab order**. Every order appears on **Lab orders**, and its charge is posted to the bill when the test is ordered.
2. **Payment.** Out-patients and walk-ins pay at the billing counter before the sample is drawn (→ see 02-op-doctors-desk.md, OP billing). The following are never held for payment:
   - in-patient, emergency and day-care tests;
   - free-of-cost MLC tests;
   - tests in a health check-up package.
3. **Collection.** The phlebotomist finds the patient on **Sample collection**, draws the tubes listed and prints the tube labels. Ward nurses use the same screen, filtered to **IP**.
4. **Receipt.** The lab scans each tube on **Receive samples**. An unfit sample is rejected there, and a new tube goes back on the collection list.
5. **Results.** Results arrive from the analysers or are typed on **Result entry**. Analyser results that match no sample or test wait on **Unmatched analyser results** until someone assigns or discards them.
6. **Verification.** The pathologist verifies each sample's results on **Result entry**; normal results can be verified in bulk. Before verifying a critical value, the pathologist phones it to the doctor and logs the call. Verified tests are released at once, so a report can go out partly complete.
7. **Report.** The report is printed, downloaded or shared from **Lab reports**. A released result can only be corrected by amending the report.
8. **Quality and monitoring.** Running alongside:
   - daily control runs on **Quality control**;
   - proficiency rounds on **External quality assessment**;
   - send-outs on **Outsourced tests**;
   - **Lab turnaround** and the **Critical call register**.

   **Lab setup** holds the test, analyser and reference-laboratory masters.

Status lifecycles (screen wording in bold):

- **Lab order:** **Ordered** → **In progress** → **Completed**. Side exit: **Cancelled**.
- **Sample (tube):** **To collect** → **Collected** → **In lab** (received) → **In process** → **Completed**. Side exits:
  - **Rejected**, from Collected, In lab or In process. A reason is required. A new tube can be requested; it appears on the collection list as **Repeat sample**.
  - **Cancelled**, when every test on the tube is cancelled.
- **Test:** **To collect** → **Collected** → **In lab** → **Awaiting verification** (results entered) → **Verified** → **Released**. Side exit: **Cancelled** (only before it is verified). A verified result that is not yet released can be reopened for correction.
- **Lab report:** **In progress** → **Ready to release** → **Released** (marked partial while other tests are pending) → **Amended**. Each amendment is a numbered revision.
- **Unmatched analyser result:** **Waiting** → **Assigned** or **Discarded**.
- **QC run:** **Accepted**, **Warning** (1-2s) or **Rejected** → reviewed. A rejected run needs a corrective action. It also makes verification of the assay **Locked** until QC passes or the lock is **Overridden**.
- **EQAS round:** scheduled → result recorded → evaluation recorded (z-score) → CAPA linked if unacceptable → accepted.
- **Outsourced test:** **To send** → sent (courier docket) → report received. It is overdue once the reference laboratory's agreed turnaround has passed.

### Radiology

1. **Order.** A doctor orders an imaging study (→ see 02-op-doctors-desk.md, Consultation; 03-inpatient.md). It appears on the **Imaging worklist** at once, and the charge is posted to the bill.
2. **Scan.** The radiographer:
   - schedules the study if needed (appointment, room, modality station);
   - marks **Patient arrived**;
   - clicks **Start scan**;
   - clicks **Complete scan**, recording contrast and dose.

   Repeated images are recorded with a reason.
3. **Form F.** For an ultrasound in pregnancy, the woman's PCPNDT Form F details and declaration are recorded before the scan can start.
4. **Images.** The images go from the machine to PACS. HC360 links the study with its images, either automatically every few minutes (where that is switched on) or at once with **Check PACS for images** or **Link images from PACS**.
5. **Report.** The radiologist picks the study from the **Reporting worklist**, writes the report from a template, reviews any AI findings and signs it. Two checks come before signing:
   - a critical finding needs a documented call to the doctor;
   - for a pregnancy ultrasound, the doctor who scanned must complete Form F.
6. **Release.** The released report reaches the doctor and the patient. Later additions are signed addenda; the original text is never edited.
7. **Monthly returns.** The **PCPNDT Form F register** is downloaded for the Appropriate Authority, due by the 5th of the next month. **Imaging turnaround** tracks turnaround and repeat rates.

Status lifecycles:

- **Imaging study:** **Ordered** → **Scheduled** → **Patient arrived** → **Scanning** → **Awaiting report** → **Awaiting sign-off** → **Signed, not released** → **Released**.
  - Scheduling and arrival can be skipped.
  - Side exit **Cancelled**: allowed until the study has been reported, and never for an ultrasound in pregnancy once the scan has begun.
- **Radiology report:** **Draft** → **Awaiting sign-off** → **Signed, not released** → **Released** → addenda. A radiologist with sign-off rights can sign a draft directly.
- **Form F:** not recorded → **Declared** (the scan may go ahead) → **Completed** (cannot be changed). If the study is cancelled before the scan, the form is closed as cancelled.
- **AI finding:** **Awaiting review** → **Accepted** or **Rejected**.

### Cardiology

1. **Order.** A doctor orders an ECG, echo, treadmill test (TMT), Holter or ambulatory BP monitoring (ABPM) study (→ see 02-op-doctors-desk.md, Consultation; 03-inpatient.md). It appears on **Cardiology studies**, and the charge is posted to the bill.
2. **Recording.** The cardiology technician:
   - schedules the study if needed;
   - clicks **Start recording** on a named machine;
   - attaches the machine's output with **Attach tracing**;
   - clicks **Complete study**.

   DICOM files can be sent to PACS.
3. **Report.** The technician may enter the measurements and submit the report for sign-off. The cardiologist then picks the study from **Cardiology reporting**, completes the measurements and conclusion, and signs. A critical finding needs a documented call first.
4. **Release.** The released report reaches the doctor and the patient.

Status lifecycles:

- **Cardiology study:** **Ordered** → **Scheduled** → **Recording** → **Awaiting report** → **Awaiting sign-off** → **Signed, not released** → **Released**.
  - Scheduling and recording can be skipped: once a tracing is attached, a study can be completed straight from Ordered.
  - Side exit: **Cancelled**, not once reported.
- **Cardiology report:** **Draft** → **Awaiting sign-off** → **Signed, not released** → **Released**. Once a cardiology report is signed, the screens offer no addendum or amendment.
- **Device file and PACS:** not sent → **In the PACS**, or not stored (refused, failed, or not a DICOM file) → **Send again to PACS**.

## Screens

Screens are grouped by department, with one numbering for the whole part. A person who lacks the permission for a menu link, button or tile does not see it at all; it is hidden, not greyed out. No diagnostics menu link depends on a feature switch.

## Laboratory

### 1. Lab overview
**Where:** Diagnostics › Laboratory › Lab overview · **Route:** `/lab` · **Used by:** Doctor, Nurse, Lab technician, Pathologist (any of `lab.orders.read`, `lab.samples.collect`, `lab.samples.receive`, `lab.results.enter`, `lab.results.verify`, `lab.qc.manage`)

**Purpose.** Shows the lab's day at a glance: work waiting at each stage, turnaround, critical results still to call, and quality control.

**What it shows.**
- Title **Laboratory**, with the line "Today at a glance. Updates as samples move through the lab." The page updates live.
- Count tiles. Each person sees only the tiles for work they can do:
  - **To collect**: tubes waiting for phlebotomy (collect or read permission).
  - **In the lab** (with the number of STAT tubes), **Awaiting verification**, **Unmatched analyser results** (red when any are waiting) and **Critical to call** (enter or verify permission).
  - **Median turnaround today**: the median, with "n% on time", or "Nothing released yet" (read permission).
  - **QC today**: how many assays are locked or not run, or "All passed", with the counts of accepted, warning and rejected runs (qc, verify or enter permission).
  - **EQAS rounds**: "n overdue · m need CAPA" or "Up to date", with the rounds due this week (qc or verify permission).
- **Turnaround today**: a chart of eight tests.
- The **Critical results to call** tile (see Dashboard tiles and shortcuts).
- **Quality control**: control lots that need attention, each with a **Locked** badge and the run's outcome. When none do, it says "Every control lot passed today."
- A person with none of the permissions above sees a no-access message.

**What you can do.**
- **Collect samples** (collect) opens Sample collection.
- **Enter results** (enter or verify) opens Result entry.
- **New lab order** (create) opens New lab order.
- **Details** opens Lab turnaround, and **Open QC** opens Quality control.
- Clicking a tube in the critical results tile opens that sample on Result entry.

**Rules and checks.**
- Nothing is changed here; the work is done on the screens it links to.

### 2. Lab orders
**Where:** Diagnostics › Laboratory › Lab orders · **Route:** `/lab/orders` · **Used by:** Doctor, Nurse, Lab technician, Pathologist (`lab.orders.read`)

**Purpose.** Find any lab order, whether a doctor's order or a walk-in registration, and follow its tests.

**What it shows.**
- Subtitle: "{Today or the chosen dates}: doctors' orders and walk-in registrations".
- Filters:
  - **Search**: UHID, name, mobile or accession number.
  - **From** and **To** dates.
  - **Status**: Ordered, In progress, Completed or Cancelled.
  - **Priority** and **Patient type**.
- Columns:
  - **Ordered**: date and time.
  - **Accession**: the number, with the order's source: **Doctor's order**, **Walk-in** or **Outside referral**.
  - **Patient**: with a privacy badge for restricted or confidential records.
  - **Tests**: "x of y released".
  - **Priority**: **STAT** or **Urgent**; routine orders carry no badge.
  - **Type**: OP, IP, Emergency, Day care or Walk-in.
  - **Status**: the report status, marked partial while only some tests are released.
- 25 orders per page.

**What you can do.**
- **New lab order** (create) opens New lab order.
- Clicking a row opens the Lab order.

**Rules and checks.**
- This list is read-only.

### 3. New lab order
**Where:** opened with **New lab order** from Lab orders or Lab overview, or with **New walk-in order** from Sample collection · **Route:** `/lab/orders/new` · **Used by:** Front office, Lab technician (`lab.orders.create`)

**Purpose.** Register lab tests for a walk-in patient, or for a patient with an outside doctor's prescription. Doctors' orders do not use this screen; they reach the lab by themselves.

**What it shows.**
- The patient search, or the patient already chosen when the screen is opened for one.
- The **Add tests** picker, with quick chips for common tests. For each test it shows the price, bench, tube, parameters, patient preparation and "Report in n h".
- A summary:
  - an estimate at list prices;
  - "Diagnostic services are exempt from GST. The bill is made at the billing counter.";
  - "Tell the patient: …" followed by the tests' preparation.

**What you can do.**
- Fill in the order:
  - **Patient** (required). The hint reads "Find the patient by UHID, mobile or name. Register new patients first." (→ see 01-op-front-desk.md, patient registration). Under the patient chosen: the last 4 digits of their Aadhaar number, or **Add Aadhaar** when none is on record. It is optional.
  - **Tests** (required): type and press Enter, or click a chip. One to 50 tests.
  - **Patient came**: walk-in, or with an outside prescription.
  - **Priority**: Routine, Urgent or STAT.
  - **Referring doctor**: required for an outside referral.
  - **Doctor of this hospital (if any)**: "Receives the report and critical-value calls".
  - **Clinical notes for the lab**.
- **Place order** (Ctrl+S) creates the order with an accession number, plans the tubes and posts the charges.
- The page then changes to **Lab order placed**. It shows:
  - the accession number;
  - **Tubes to collect**, with tube, bench, tube number and tests;
  - "Out-patients and walk-ins pay at the billing counter before the sample is drawn."

  Buttons: **Collect samples now** (collect), **Open the order** and **New order**.

**Rules and checks.**
- An order being typed is kept on this computer until it is placed.
- Tubes are planned automatically:
  - tests share a tube when their container, specimen, bench and destination match;
  - timed specimens such as PPBS, GCT and ABG always get their own tube.
- If the charges could not be posted, a warning says so. The order still stands, and the charges can be retried from the Lab order (**Retry charges**).
- Without `lab.orders.create` the screen shows "You don't have access to lab order registration" instead of the form.

### 4. Lab order
**Where:** opened from Lab orders, New lab order (**Open the order**), Result entry (**Open the order**), Outsourced tests and the Lab report (**Order**) · **Route:** `/lab/orders/$orderId` · **Used by:** Doctor, Nurse, Lab technician, Pathologist (`lab.orders.read`; actions need the permissions shown)

**Purpose.** One order with all its tests and tubes, where each one stands, and the actions on them.

**What it shows.**
- A patient banner with the patient's flags (allergies and alerts).
- Title "Lab order {accession}".
- A warning when charges were not posted, with **Retry charges** (create).
- Facts: **Status**, **Priority**, **Patient type**, **Ordered by**, **Referred by**, **Clinical order**, **Completed** and **Clinical notes**.
- **Tests** table: **Test**, **Status**, **Sample**, **Billing** (**In health package**, **Not posted** or **On the bill**) and **Outsourced**.
- **Samples** table:
  - **Tube**.
  - **Status**, marked **Repeat sample** for a recollection.
  - **Collected**: time, by whom and where.
  - **Received**: time, or "Rejected: {reason}".

**What you can do.**
- In the banner:
  - **Collect n tubes** (collect) opens the collect dialog (see Sample collection).
  - **Report** opens the order's Lab report.
  - **History** shows the record's change history.
  - **Reprint labels** (collect or receive).
- On a test:
  - **Results** (enter or verify): available once the tube is in the lab or completed. Opens Result entry with that sample.
  - **Send to a reference lab** (receive): available when the tube is collected or in the lab and not yet sent. Asks for:
    - **Reference laboratory** (required); its agreed turnaround is shown;
    - **Courier docket / manifest number**.

    **Mark as sent** then puts the test on Outsourced tests.
  - **Receive external report** (enter). Asks for:
    - **Report file (PDF or image, up to 25 MB)**, stored encrypted against the patient;
    - **Reference laboratory's report number**.

    **Record receipt** then shows "Enter the results from the report in result entry, then verify them." People without upload rights are told to keep the paper report.
  - **Cancel test** (create): available until the test is verified. A reason is required; suggestions are Patient declined, Ordered twice, Doctor cancelled the test, and Sample could not be collected. The charge is reversed. If a doctor ordered the test, its line on the doctor's order is cancelled too, with the reason. The cancellation cannot be undone.
- On a tube:
  - **Reprint label**.
  - **Reject sample** (receive): for a tube that is collected, in the lab or in process. Uses the same reasons as Receive samples.
  - **Request a new sample**: for a rejected tube. Confirms "New tube X is on the collection list."

**Rules and checks.**
- A billing failure never blocks clinical work.
- Cancelling every test on a tube cancels the tube.
- Rejecting a sample does not cancel the test: its line on the doctor's order stays open.
- Closing a visit or stay withdraws work not yet begun, and discharge withdraws tests not yet drawn.
- Tests that were drawn but have no released result hold a planned discharge until a doctor overrides it (→ see 03-inpatient.md, Discharge).

### 5. Sample collection
**Where:** Diagnostics › Laboratory › Sample collection (also the **Collect samples** quick action) · **Route:** `/lab/collection` · **Used by:** Lab technician, Nurse (`lab.samples.collect`)

**Purpose.** The phlebotomy and ward collection list: every patient with tubes to draw. Its collect dialog records the draw and prints the labels.

**What it shows.**
- The line "Scan the UHID wristband, order slip or tube barcode and press Enter. F2 returns to the scan box."
- Filters:
  - **Find patient or order**: when exactly one order matches, its collect dialog opens straight away.
  - **Bench**, **Priority** and **Patient type**.
  - **Show everyone** clears the search.
- One card per order, showing:
  - name, age/sex, privacy badge, priority and patient type;
  - **Repeat sample** for a recollection;
  - UHID · accession · time ordered;
  - the preparation;
  - the tubes, each with its type and cap colour (for example EDTA lavender, Plain red, Fluoride grey).
- STAT orders come first, then the oldest. 100 orders per page, with "n tubes waiting · m orders on this page".

**What you can do.**
- **Collect n tubes** on a card, or a scan, opens the **Collect samples** dialog:
  - **Header**: patient, UHID, age/sex, accession, priority and the patient's flags.
  - **Payment pending** (when tests are unpaid): the unpaid tests and their billing state (no charge found, not billed yet, billed not paid, charge cancelled), with "Send the patient to the billing counter, then collect."
  - **Consent for an HIV test** (when the order has one). Choose one:
    - **The patient consented**;
    - **A representative consented**: name and relation required;
    - **A court ordered the test**: court order number required.

    Then fill in **Consent form number**, and tick **Pre-test counselling was given and the consent form is signed** (required unless there is a court order).
  - **Check patient preparation**: the tests' preparation notes.
  - **Tubes**: all ticked to begin with. Untick any tube not drawn; partial collection is allowed.
  - **Collected at (hospital time)**: required, and not in the future. **Now** fills it in.
  - **Collection site**: remembered on this computer.
  - **Print barcode labels now**: on by default.
  - To finish, click **Collect and print labels** or **Mark as collected**. When some tubes are unticked, the button reads "Collect n of m tubes".
  - The dialog ends on **Samples collected**, with **Print labels again** and **Done**.
- **New walk-in order** (`lab.orders.create`: Front office, Lab technician) opens New lab order. Nurses collect samples but don't register orders, so they don't see it.

**Rules and checks.**
- **Payment gate.** OP and walk-in patients must have paid for each test before its tube is drawn. This is the hospital setting `lab.requirePaymentBeforeCollection`, on by default. The following are never held:
  - in-patient, emergency and day-care work;
  - free-of-cost MLC work, marked from the MLC register (→ see 05-emergency-and-specialty-care.md);
  - health check-up package tests, which are settled with the package (→ see 01-op-front-desk.md).
- **HIV consent.** An HIV test cannot be collected without recorded consent (HIV and AIDS Act 2017, s.5).
- **Labels.** Each label is 50 × 25 mm and carries:
  - name, age/sex and UHID;
  - STAT, or the accession number;
  - a barcode with the tube number in digits;
  - the tube and bench code (HAEM, BIO, MICRO, SERO, CP, HISTO, IMMUNO);
  - the tests and the collection time.

  A ZPL or TSPL label printer prints without a print dialog (→ see 09-people-insights-admin.md, printers).
- **Tube numbers.** Tube numbers have 10 digits, and the last digit is a check digit. A mistyped number warns "The last digit does not match the others: check the tube number." Tubes numbered before check digits were introduced are accepted for a grace period (3 days by default). They are never auto-verified and never verified in bulk.

### 6. Receive samples
**Where:** Diagnostics › Laboratory › Receive samples · **Route:** `/lab/receive` · **Used by:** Lab technician, Pathologist (`lab.samples.receive`)

**Purpose.** Book tubes into the lab as they arrive, one scan at a time or a whole rack without pausing, and reject unfit samples.

**What it shows.**
- A scan box: **Scan to receive**, or **Scan to check (not received)** in check mode. Enter or Tab sends a number; a pasted list is split and each number is handled in turn.
- **On scan**: **Receive** or **Check only**.
- A **Sound** switch.
- A large banner with the outcome of the last scan.
- **This session**: a list of up to 300 scans, with the counters "n received · m with problems". **Clear list** empties it.

**What you can do.**
- Scan a tube to receive it (its status becomes **In lab**), or in check mode to look it up only.
- On a row:
  - **Retry**;
  - **Receive now**, for a tube that was only checked;
  - **Reject**;
  - **Request new sample**;
  - **Results**, which opens Result entry.
- The **Reject** dialog asks:
  - **Why is the sample rejected?** (required): Haemolysed, Clotted, Not enough sample, Wrong tube, Label does not match, No label, Lipaemic, Delayed transport, Leaked, Contaminated or Other reason.
  - **Remarks**: required for Other reason.
  - **Request a new sample (the tests move to a new tube on the collection list)**: on by default.

  The button reads **Reject and request a new sample** or **Reject sample**. The done screen shows the new tube number.

**Rules and checks.**
- A tube cannot be received before it is collected. Scanning it a second time says it is already received.
- Without the receive permission, scans only check.
- Bidirectional analysers are sent the orders of each sample received (see Lab setup).

### 7. Result entry
**Where:** Diagnostics › Laboratory › Result entry (also the **Enter results** quick action) · **Route:** `/lab/worklist` · **Used by:** Lab technician, Pathologist (`lab.results.enter` to enter; `lab.results.verify` to verify — Pathologist)

**Purpose.** The bench worklist. Technicians enter results and review analyser results here; pathologists verify and release them.

**What it shows.**
- The line "Scan a sample or pick it from the list. F2 returns to the scan box; in the sheet, Tab or Enter moves down and Ctrl+S saves."
- Banners:
  - **QC failed today**, with **Open quality control**;
  - unmatched analyser results waiting, with **Match results**.
- Filters:
  - **Scan sample**: tube barcode or accession, then Enter.
  - **Bench**: remembered on this computer.
  - **Samples**: In the lab, Received not started, In process or Completed.
  - **Priority**.
  - **Clear search**.
- The sample list is sorted "STAT first, then critical values, then by receipt time". Each row shows:
  - patient, priority and "n critical";
  - tube number, bench and tests;
  - "n to enter · m to verify" and "In at hh:mm".

  Verifiers also get tick boxes.
- Messages when a scan finds no workable sample:
  - the number is not a sample barcode or accession;
  - the sample is not received yet, with a **Receive samples** button;
  - the sample is not collected yet;
  - the sample is rejected or cancelled: "Enter results on the new sample.";
  - "No sample has barcode X".

  A completed tube opens read-only.
- The **result sheet** for the chosen sample opens beside the list:
  - A banner menu with **Open the order** and **Reject this sample**.
  - The sample, accession, status, tests and **Clinical notes**, with a warning if the tube is not in the lab.
  - **Unsaved results found**, with **Restore** and **Discard**.
  - A red bar "Critical value: inform the doctor", with **Log the call**.
  - A bar when "A result changed after you selected it".
  - One line per result, with these columns:
    - **Test**: method, review hints or **Ready to verify**, calculation notes, and "Not auto-verified: {reason}".
    - **Result**: a number, a choice from the allowed answers, or **Enter culture result**. Also "Analyser sent "X"", the analyser's comment and remarks.
    - **Flag**: ↑ H high, ↓ L low, ↑ HH critically high, ↓ LL critically low, A abnormal, C critical. An outline flag is a preview that may change on saving.
    - **Reference range**.
    - **Previous**: the earlier result's date and its change ▲/▼ in %, with "— check" when the change is large.
    - **Status**: **Verified**, **Auto-verified**, **Entered**, **From {analyser}**, **Calculated** or **Pending**, plus **Call logged** where a call was made.

**What you can do.**
- Type results. Unsaved results are counted and "kept on this computer until saved". **Save results** (Ctrl+S) saves them, which needs the enter permission.
- **Line menu** on a result:
  - **Add remarks**.
  - **Log critical call** (or **Log another call**).
  - **Reopen for correction**: for verified results not yet released. Needs a reason of at least 5 characters. A released result shows "Released results cannot be reopened: amend the report instead."
  - **Verify this result**.
- **Verify** (Pathologist):
  - Tick results, or use **Select normal results (n)** or **Select all entered**.
  - Keep **Release after verifying** on (the default) to release at once.
  - Click **Verify and release (n)**, or **Verify (n)** when not releasing.
- **Verify normal results (n samples)** in the page header (verify) opens the bulk dialog **Verify normal results**:
  - it counts the results it will verify and those left for review;
  - **Release tests that become complete**;
  - **Verify n results**.
- **Critical call dialog**, opened by **Log the call** or **Log critical call**, and also automatically after a save that produced a critical value (**Later** closes it):
  - **Person informed** (required).
  - **Role**: chips for Treating doctor, Duty doctor, Staff nurse and Ward in-charge.
  - **Doctor in the system** (optional).
  - **How**: Phone, In person, Video call or Secure message.
  - **When (hospital time)**: required, and not in the future.
  - **The person read the result back to me correctly**: required.
  - **Notes**.

  The call is entered in the Critical call register.
- **Culture dialog** (**Enter culture result**):
  - **Growth** (required), **Organism isolated** and **Colony count**;
  - antibiotics with S/I/R and MIC, added with **Add antibiotic** or common-antibiotic chips;
  - **Use these results**.
- **Reject this sample**: the same dialog as on Receive samples.

**Rules and checks.**
- **Interpretation.**
  - The reference range is chosen by the patient's sex and age.
  - Decimal commas are refused (type 4.5, not 4,5).
  - Strip answers such as -, +- and ++ are read.
- **Delta check.** A result that differs from the patient's result of the last 30 days by more than 50% (or the test's own threshold) is flagged for review.
- **Auto-verification** applies to analyser results only. All of these must hold:
  - the result is numeric and within range;
  - both the test and the analyser allow it;
  - QC was accepted today on that analyser;
  - the delta check passed;
  - there is no analyser flag;
  - the unit is the same;
  - the result is final.

  Auto-verified results are marked * on the report.
- **Calculated results** are recalculated whenever an input changes and are never auto-verified. They are indirect bilirubin, globulin, A/G ratio, VLDL, LDL (Friedewald, only when TG is below 400), ABG P/F ratio and A-a gradient. For ABG, FiO2 starts at 21% (room air).
- **QC lock.** A rejected QC run locks verification of that assay on that analyser. Verifying anyway opens **Quality control failed today**, which asks **Why is it safe to release these results?** (at least 10 characters; audited). That override covers only the results verified with it. Where a second pathologist must approve (`lab.separateVerifier`), the day's override is approved in the approvals inbox (→ see 09-people-insights-admin.md, Approvals).
- **Critical values.**
  - A critical result cannot be verified until a call with read-back is documented: "Document the critical call before verifying".
  - A call counts only for the value that was phoned. A changed value needs a new call that corrects the first ("The doctor was told X: document the call that corrects it").
  - HC360 also sends the ordering doctor an SMS and alerts, in the app, doctors and nurses who hold `diagnostics.critical.alerts`.
- **Verification signs off exactly what was seen.** A result changed since it was opened is refused and unticked.
- **One sample per verification**, except **Verify normal results**. That takes only normal results without review hints, and leaves out results changed since the samples were read and results with tube-number notices.
- **Review hints** keep a result out of bulk verification. They are:
  - the tube number may be mistyped;
  - the result was put on the test by hand from unmatched results, or calculated from such a result;
  - critical; flagged; no reference range;
  - a call still to correct;
  - a large change; a culture; remarks;
  - an analyser flag, a non-final status, a different unit or an analyser comment.
- **Release.** With **Release after verifying** on, each test is released as soon as it is verified, and the report goes out partial until the rest follow.

### 8. Unmatched analyser results
**Where:** Diagnostics › Laboratory › Unmatched analyser results, or **Match results** on Result entry · **Route:** `/lab/unmatched` · **Used by:** Lab technician, Pathologist (`lab.results.enter` or `lab.results.verify`; assigning and discarding need `lab.results.enter`)

**Purpose.** Analyser results that HC360 could not put on a test are kept here for a person to decide.

**What it shows.**
- Filters: **Results** (Waiting, Assigned or Discarded) and a search by barcode, analyser or channel.
- Columns:
  - **Analyser result**: the reading; analyser · channel · time; comment.
  - **Sample**: the tube number, or "Not sent"; the patient.
  - **Why it was kept aside**: the reason and its detail. The reasons are No sample id, Unknown sample, Sample not in the lab, No test ordered for it, Differs from the verified result, Value not valid for the test, Sent twice differently, Withdrawn by the analyser, Not this sample's patient, and Tube number typed wrong.
  - For assigned or discarded results: who resolved them and when.

**What you can do.**
- **Assign to a test** (enter). Not available for a result the analyser withdrew.
  1. Enter the **Sample barcode**, or use **Or find the tube by its patient or order**.
  2. Choose the test.
  3. Click **Assign to {test}**.
- **Discard** (enter): needs a reason of at least 5 characters. Suggestions are Control or calibrator run, Duplicate…, Sample rerun on its own tube, and Test not ordered for this patient. The reason is kept in the audit trail.
- **Open the sample** opens Result entry with that sample.

**Rules and checks.**
- Only a test without a verified result can take an assigned result.
- An assigned result is never auto-verified, and it carries a review hint on Result entry.

### 9. Lab reports
**Where:** Diagnostics › Laboratory › Lab reports · **Route:** `/lab/reports` · **Used by:** Doctor, Nurse, Lab technician, Pathologist (`lab.orders.read`)

**Purpose.** Find any lab report to release, print, download or amend.

**What it shows.**
- Filters: **Search** (report number, UHID, name or mobile), dates, and **Status** (In progress, Ready to release, Released or Amended).
- Columns:
  - **Report**: the number, with "Revision n" once amended.
  - **Patient**.
  - **Status**: marked partial where only some tests are released.
  - **Ordered** and **Released**.

**What you can do.**
- Clicking a row opens the Lab report.

**Rules and checks.**
- People without result-entry or verification rights see released results only.

### 10. Lab report
**Where:** opened from Lab reports, or with **Report** on the Lab order · **Route:** `/lab/reports/$reportId` · **Used by:** Doctor, Nurse, Lab technician, Pathologist (`lab.orders.read`); releasing and amending need `lab.results.verify` (Pathologist)

**Purpose.** The report as it prints, with release, printing, PDF, ABDM sharing and amendments.

**What it shows.**
- Title "Lab report {number}", with its status.
- Banners:
  - "Not released yet…" until the report is released;
  - a banner while a correction waits for a second pathologist's approval;
  - a panel of the report's pending approvals.
- The report preview:
  - **Patient block**: **Referred by** (or Self), **Ordered**, **Collected**, **Received** and **Released**.
  - **One section per bench**: **Investigation**, **Result**, **Flag**, **Unit** and **Reference interval**.
    - Outsourced tests show where they were tested.
    - Cultures show the organism and antibiotic sensitivity.
    - Interpretation text is printed where the test has it.
    - * marks auto-verified results.
  - **Closing details**: the list of amendments, notes, and the signatories with their registration numbers.
  - A QR code, "Scan to verify this report", with a verification code.

**What you can do.**
- **Order** opens the Lab order.
- **Release n tests** (verify). It asks "Release to the doctor and the patient?" Once released, the tests become visible in the patient's record and portal, and the patient is told by SMS or WhatsApp.
- **Print** or **Download PDF**, choosing the template and the number of copies.
- **History**.
- **Download ABDM record** and **Link to patient's ABHA**, on released reports. These show while ABDM health records are switched on, for holders of `abdm.export` (MRD officer, Hospital admin). The first gives the report as an ABDM health record. The second adds it to the patient's ABHA, so the patient sees it in their PHR app.
- **Amend** (verify): for released tests, when no correction is already pending.
  - Type a corrected value only for the results that change.
  - **Reason for the amendment** is required: at least 10 characters, and it is printed on the report.
  - A critical corrected value asks for a call.
  - The outcome is "Report amended (revision N)", or "Asked for approval" when a second pathologist must approve.

**Rules and checks.**
- The QR code is assigned at the first release. Scanning it confirms the report is genuine without showing any results.
- **Amendments.**
  - Each amendment is numbered "{number} (revision N)".
  - The patient is sent the corrected report and the doctor is alerted. If no doctor in HC360 can be alerted, the pathologists are alerted to phone the doctor.
  - With `lab.separateVerifier` on, the correction waits for another pathologist in the approvals inbox (→ see 09-people-insights-admin.md, Approvals).

### 11. Quality control
**Where:** Diagnostics › Laboratory › Quality control · **Route:** `/lab/qc` (the alert link `/lab/qc/lots/$lotId` opens this page on that lot) · **Used by:** Lab technician, Pathologist (`lab.qc.manage` or `lab.results.verify`)

**Purpose.** Daily internal QC: record control runs, see the Westgard outcomes and Levey-Jennings charts, and manage the locks these put on verification.

**What it shows.**
- A **Verification locked** banner while any assay is locked.
- Tiles: lots in use, accepted, warnings, rejected and not run ("Run QC before reporting patients").
- **Today's QC** table:
  - test, level, lot and analyser;
  - the latest run and its time;
  - **Verification**: **Locked**, **Overridden** or open.
- The **Control lots** list, with **Show old lots**. Each lot shows its expiry, and **Expired** or **Not in use** where they apply.
- The lot detail:
  - its facts and a **Period** of 7–365 days;
  - the Levey-Jennings chart;
  - the **Runs** table: run time and date, value and z-score, and **Westgard, review**: the outcome, the rules broken, and under them the review or **Corrective action due**.

**What you can do.**
- **Register control lot** (qc) or **Edit lot**. The fields are:
  - **Analyte**, **Control material**, **Level**, **Lot number** and **Expiry date**;
  - **Analyser**, with the hint "QC is judged per analyser";
  - **Target mean**, **Target SD** (above 0) and **Unit**;
  - **Lot is in use**.
- **Record QC run** or **Record run** (qc): **Control value** and **Run time**. The z-score shows as you type. The outcome screen offers **Record another run** and **Record corrective action**.
- **Review** or **Edit review** (qc): **Corrective action** and **Review note**.
- **Override lock** (verify): give a reason. Where a second pathologist must approve, it shows "Override asked for" until approved in the approvals inbox.
- **Show chart**.

**Rules and checks.**
- Westgard rules: 1-2s gives a warning; 1-3s, 2-2s, R-4s, 4-1s and 10x reject the run.
- A rejected run locks verification of that assay on that analyser until QC passes or a pathologist overrides the lock.
- A rejected run needs a corrective action at review.
- Runs can be recorded only on a lot that is in use and not expired.
- A lot's targets are frozen once it has runs.
- A rejected run raises an alert that opens the lot here.

### 12. External quality assessment
**Where:** Diagnostics › Laboratory › External quality assessment · **Route:** `/lab/eqas` · **Used by:** Lab technician, Pathologist (`lab.qc.manage` or `lab.results.verify`)

**Purpose.** Track external quality assessment (EQAS) rounds from the sample's arrival to an accepted evaluation.

**What it shows.**
- Tiles: **Overdue** and **Unacceptable without CAPA** (each filters the list when clicked), and **Last 12 months**. A **Performance** filter.
- Columns:
  - **Analyte and round**;
  - **Due**, marked when overdue;
  - **Reported / assigned**;
  - the z-score badge;
  - **CAPA**: its number and status, or **Needed**;
  - **Next**: the next step.

**What you can do.**
- **Schedule round** (qc). The fields are **Scheme** (or a new one, with **Scheme name** and **Provider**), **Analyte**, **Round and sample**, **Result due** and **Sample received**.
- **Record result** (qc).
- **Record evaluation** (qc): **Assigned value (target or peer mean)**, **Standard deviation for assessment** and **Peer group**.
- **Link CAPA** (qc): **CAPA number** and **What was found**. The CAPA itself is raised in Quality › CAPA (→ see 08-support-and-quality.md).
- **Accept** (verify).

**Rules and checks.**
- z-score bands: |z| ≤ 2 is acceptable, up to 3 is a warning, and above 3 is unacceptable.
- An unacceptable round counts under **Unacceptable without CAPA** until a CAPA is linked.

### 13. Outsourced tests
**Where:** Diagnostics › Laboratory › Outsourced tests · **Route:** `/lab/outsourcing` · **Used by:** Doctor, Nurse, Lab technician, Pathologist (`lab.orders.read` or `lab.samples.receive`)

**Purpose.** Follow samples sent to reference laboratories until their reports come back.

**What it shows.**
- Subtitle: the number overdue, or "To send another test out, open its lab order."
- Filters: **Reference laboratory**, and **Include received reports**.
- Columns:
  - **Patient and test** and **Sample**;
  - **Laboratory**;
  - **Sent**: the docket number, or **To send**;
  - **Report due**: "Overdue since …" when late;
  - **Status**.

**What you can do.**
- **Mark as sent** (receive): reference laboratory and docket number, as on the Lab order.
- **Receive report** (enter): the report file and the reference laboratory's report number, as on the Lab order.
- **Open the order** opens the Lab order.

**Rules and checks.**
- The due date comes from the reference laboratory's agreed turnaround (set in Lab setup).
- A test set up as **Done by a reference laboratory** goes out every time. Any other test can be sent from its order.
- The results in a received report are entered on Result entry and verified like in-house results.

### 14. Lab turnaround
**Where:** Diagnostics › Laboratory › Lab turnaround, or **Details** on Lab overview · **Route:** `/lab/tat` · **Used by:** Doctor, Nurse, Lab technician, Pathologist (`lab.orders.read`)

**Purpose.** Turnaround and sample rejection figures for a chosen period.

**What it shows.**
- Filters: dates and **Bench**.
- Tiles:
  - **Median, order to release**;
  - **90% released within**;
  - **Released on time**;
  - tests released and samples collected;
  - samples rejected, with %.
- Charts: **Busiest tests**, and **Rejected samples** by reason.
- **By test** table: **Target**, **Released**, **On time**, **Order to release** and **Receipt to verification**.

**What you can do.**
- Change the period and the bench. Nothing is changed here.

**Rules and checks.**
- "On time" compares each test with its target turnaround, set in Lab setup.

### 15. Critical call register
**Where:** Diagnostics › Laboratory › Critical call register · **Route:** `/lab/critical-calls` · **Used by:** Doctor, Nurse, Lab technician, Pathologist, Radiographer, Radiologist, Cardiology technician, Cardiologist (`lab.orders.read`, `radiology.studies.read` or `cardiology.studies.read`)

**Purpose.** The record of every critical result phoned to a clinician by the lab, radiology or cardiology.

**What it shows.**
- Filters: dates, and **Department** (Laboratory, Radiology or Cardiology).
- Columns:
  - **When** and **Patient**;
  - **Critical result**;
  - **Informed**: the person, their role and the method;
  - **Read back**: Yes or No;
  - **Called by**, with notes.

**What you can do.**
- Filter and read. Calls are recorded elsewhere: from Result entry, lab report amendments, and the radiology and cardiology reports.

**Rules and checks.**
- The register is read-only.
- The menu link is shown only to holders of `lab.orders.read`. Radiologists and cardiologists do not hold it by default, so they do not see this register in the menu, although their calls are listed here.

### 16. Lab setup
**Where:** Diagnostics › Laboratory › Lab setup (the alert link `/lab/masters/tests/$testId` opens the Tests tab on that test) · **Route:** `/lab/setup` · **Used by:**
- Pathologist and Hospital admin, for the masters (`lab.masters.manage`).
- Hospital admin, to change analyser connections (`integrations.lab.connections`).
- Lab technician, Pathologist and Hospital admin, to see connection status (`integrations.lab.status`).

**Purpose.** The lab's masters: tests and panels with their reference ranges, analysers and how they connect, and reference laboratories.

**What it shows.** Three tabs. The header button changes with the tab: **New test**, **Add analyser** or **Add reference laboratory**.

#### Tab: Tests
- **Shows.**
  - Search, **Bench**, and **Show tests not in use**.
  - Columns:
    - **Test**: marked **Provisional** or **Not in use** where they apply; the code; "panel of n", or the result type and unit.
    - **Bench**, **Tube** and **Target**.
    - **Price**: "Not linked" when no billable service is set.
- **Can do.** **New test**, or clicking a row, opens the test drawer. Its tabs are **Details**, plus **Reference ranges (n)** for a single test or **Panel analytes (n)** for a panel.
  - **Details**:
    - **Identity**: billable service (Laboratory; required when the test can be ordered), **Code** ("On labels, bills and analyser messages"), **Name** (required), **Short name** ("Used on tube labels"), **Bench**, **Method**, **LOINC code** and **LOINC name**.
    - **Switches**: **Panel of several analytes**, **Can be ordered** and **In use**.
    - **Sample and turnaround**: **Specimen**, **Container**, **Target turnaround (hours)**, **Patient preparation**, **Always its own tube (timed samples, e.g. post-meal sugar)** and **Done by a reference laboratory**.
    - **Results**: **Result type**, **Unit**, **Decimals printed** and **Allowed answers**.
    - **Analyser and checks**: **Analyser channels** ("HGB, or XN550:HGB for one analyser"), **QC group**, **Delta check (%)** (empty means the hospital default), **Normal analyser results may be verified automatically** and **Interpretation printed on the report**.
  - **Reference ranges**: one card per range, with:
    - **Sex**, **From age**, and **Below age** (empty means no upper limit);
    - for numeric tests: **Low**, **High**, **Critical below** and **Critical above**;
    - for answer tests: **Normal answers** and **Critical answers**;
    - **Printed text**, which replaces the computed range on the report.

    A range can be copied or removed. **Save ranges** saves them.
  - **Panel analytes**: **Add an analyte**, then set the print order with optional group headings (for example "Differential count"). Analytes can be moved up or down, or removed. "New orders of this panel get these analytes."
- **Rules.**
  - A **Provisional** test was created automatically from a doctor's order for a service that has no lab test. Lab-master holders are alerted, and the test must be completed "so results can be flagged and reported".
  - For each patient, HC360 picks the most specific range; for example, a sex-specific adult range comes before an all-ages range.
  - A panel cannot contain itself.
  - Where a second pathologist must approve, two changes wait for that approval: loosening critical limits and switching on automatic verification. A reason is asked, and the change is "sent for approval". Until then the setting in force stays.

#### Tab: Analysers
- **Shows.**
  - How each analyser connects: over the network, by serial cable to a lab PC with the HC360 lab agent, or as the training analyser.
  - A warning when "The laboratory gateway is off" (→ see 09-people-insights-admin.md, Administration › Integrations › Laboratory equipment).
  - Columns:
    - **Analyser** and **Bench**;
    - **Interface**: HL7 or ASTM, and whether bidirectional;
    - **Connection**: shown to people with connection rights;
    - **Channels to map**: "n to map" or "n ignored";
    - **Auto-verify** and **Status**.
- **Can do.**
  - **Add analyser**, or clicking a row, opens a drawer with:
    - **Code** ("The code the analyser sends with its results"), **Name** (required), **Manufacturer**, **Model**, **Bench**, **Location** and **Interface**;
    - **Bidirectional**: the analyser may ask which tests to run, and HC360 sends it the orders of each sample received;
    - **Normal results may be verified automatically**: only for tests that also allow it, with QC accepted and the delta check passed;
    - **In use**.
  - **Connection** (`integrations.lab.connections` to change it; `integrations.lab.status` to see its live state):
    - **How the analyser is connected**.
    - Over the network: **Port**, **Analyser's IP address** (only the listed addresses can send results) and **Device authentication**.
    - By serial cable: **Lab agent** (a warning shows when "No lab agent is enrolled"), **Device authentication**, **COM port**, **Baud rate**, **Data bits**, **Parity**, **Stop bits**, **Flow control**, **Raise DTR** and **Raise RTS**.
    - For every analyser: **Text encoding**, **Analyser model**, **Orders are sent as**, **Where the analyser puts the sample barcode** and **Receive results from this analyser**.
    - A device list with three groups:
      - devices refused at the door, which can be added under **Name for the device you add**;
      - devices waiting for approval, which someone other than the person who added them approves in Approvals;
      - approved devices, which can be revoked.
  - **Channels to map** opens "Channels {code} sends that no test maps". It shows each channel's last reading and how often it is sent. A channel is mapped by adding it to a test's **Analyser channels**. Lab-master holders can also mark a channel as going on no report, with a reason, and undo that.
  - **Send results**, for the training analyser only, opens "Send results from {code} (training)": enter a **Sample barcode**, then a result and unit per channel. HC360 sends them as the analyser would, and they are checked and released like real analyser results.

#### Tab: Reference laboratories
- **Shows.** Columns: **Laboratory** (code and NABL accreditation number), **Contact**, turnaround in days, and **Status**.
- **Can do.** **Add reference laboratory**, or clicking a row, opens a drawer with:
  - **Code** (required; fixed once saved) and **Name** (required);
  - **NABL accreditation number**;
  - **Agreed turnaround (days)**;
  - **Contact person**, **Phone**, **Email** and **Address**;
  - **In use**.
- **Rules.** The agreed turnaround sets the report due date of every sample sent to that laboratory.

## Radiology

### 17. Imaging worklist
**Where:** Diagnostics › Radiology › Imaging worklist · **Route:** `/radiology` · **Used by:** Doctor, Nurse, Radiographer, Radiologist (`radiology.studies.read`, `radiology.worklist` or `radiology.reports.write`). The study steps need `radiology.worklist` (Radiographer, Radiologist).

**Purpose.** The radiographer's list of imaging studies by modality and status, with the next step on each row.

**What it shows.**
- Subtitle: "Today's studies, live", or the chosen dates.
- Modality tabs: **All**, **X-ray**, **CT scan**, **MRI**, **Ultrasound**, **Mammography**, **Fluoroscopy** and **Digital X-ray**.
- Filters: **Search** (accession, UHID, name or mobile), dates (future dates allowed, for appointments) and **Status**.
- Columns:
  - **When**: the appointment time, or the order time.
  - **Patient**: privacy badge, priority, and the flags **AI: urgent** and **Critical**; age/sex · UHID.
  - **Study**: modality code and name; accession · room.
  - **Status** and **Report**.
- STAT studies first, then by appointment time. 25 studies per page.
- When the list is empty: "Imaging orders from doctors appear here as soon as they are placed.", with **Show today's studies**.

**What you can do.**
- **Reporting worklist** (write or verify) opens the Reporting worklist.
- **Check PACS for images** (worklist) links recent studies that have no images yet, and reports "x of y studies linked to their images".
- **Row button** (worklist): the next step, which is **Patient arrived**, **Start scan** or **Complete scan**.
- **Row menu**: **Open study and report**, **View images** (`radiology.images.view`), and the other steps the status allows: **Schedule**, **Record a repeat**, **Cancel study** and **Link images from PACS**.
- **Schedule study** dialog:
  - **Appointment (hospital time)** (required);
  - **Room**;
  - **Modality station (AE title)**: "Sends the study to that machine's worklist". Up to 16 letters, digits, - or _.

  Then **Schedule**.
- **Complete scan** dialog:
  - **Contrast was given**; if on, **Contrast agent** (required) and **Volume (mL)** (0–1000);
  - **Radiation dose** (for example CTDIvol 12 mGy, DLP 450 mGy·cm);
  - **Technologist notes**.

  It confirms "Scan completed. The study is on the reporting worklist."
- **Record a repeated image** dialog:
  - **Why was the image repeated?** (required): Positioning, Exposure, Patient moved, Artefact, Equipment fault, Wrong protocol, Patient related or Other reason;
  - **Note**: required for Other reason.
- **Cancel {study}?** dialog: a reason, with suggestions Patient declined, Doctor cancelled the order, Patient not fit for the scan, and Duplicate order. Then **Cancel study**. The charge is reversed on the bill, and the study's line on the doctor's order is cancelled, with the reason.
- Clicking a row opens the Imaging study.

**Rules and checks.**
- Only the steps the study's status allows are offered. A study can be started without being scheduled or marked as arrived.
- **Complete scan** moves the study to **Awaiting report** and onto the Reporting worklist.
- **Cancelling.** A study that has been reported cannot be cancelled, and neither can an ultrasound in pregnancy once scanned; its Form F is completed instead.
- An ultrasound in pregnancy cannot start until its Form F is recorded (see Imaging study).
- **PACS linking is fail-closed.** HC360 links only when exactly one PACS study matches and that study's patient ID equals the UHID.
  - Otherwise it says why: "Images not linked: PACS does not confirm this patient", or the study was not found, several matched, or PACS is unreachable or not set up.
  - Linking moves the study to **Awaiting report**.
  - Where automatic linking is on (`radiology.pacs.autoLink`), HC360 checks PACS every 5 minutes.
- **View images** opens the PACS viewer. It shows only to staff with `radiology.images.view`: by default doctors, radiographers and radiologists, not nurses.

### 18. Reporting worklist
**Where:** Diagnostics › Radiology › Reporting worklist, or **Reporting worklist** on the Imaging worklist · **Route:** `/radiology/reporting` · **Used by:** Radiologist (`radiology.reports.write` or `radiology.reports.verify`)

**Purpose.** The radiologist's queue of scanned studies waiting for a report or sign-off.

**What it shows.**
- Subtitle: "n studies waiting. Urgent AI findings and STAT studies first."
- Modality tabs, as on the Imaging worklist.
- Columns:
  - **Patient**: privacy badge, priority, **AI: urgent** and **Critical**; age/sex · UHID.
  - **Study**.
  - **Ordered**.
  - **Report**: its status, or "Not started".
- Order: urgent AI findings first, then STAT, then the longest waiting. 25 studies per page.
- When empty: "Nothing to report" — "Scanned studies appear here as soon as the technologist completes them."

**What you can do.**
- Clicking a row opens the Imaging study, where the report is written.

**Rules and checks.**
- The list holds scanned studies whose report is not started, is a draft, or is awaiting sign-off.

### 19. Imaging study
**Where:** opened from the Imaging worklist, the Reporting worklist, the PCPNDT Form F register, or a radiology result in the doctor's worklist or the patient's chart · **Route:** `/radiology/studies/$studyId` · **Used by:** Doctor, Nurse, Radiographer, Radiologist, as for the Imaging worklist. Images need `radiology.images.view`; Form F needs `radiology.form_f.record`, `.sign` or `.register`; the report needs `radiology.reports.write` or `.verify`.

**Purpose.** One study from order to signed report: scan milestones, images, Form F, the report and AI findings.

**What it shows.**
- A patient banner with flags, and these buttons:
  - the next step;
  - **Open in PACS viewer** (image rights);
  - a menu of the other allowed steps.
- Title: the study name, with accession · modality · body part.
- Banners:
  - **Cancelled**, with the reason;
  - **Scanned: complete the Form F**;
  - **Charge not posted to the bill**;
  - **The accession number is too long for DICOM**, for accession numbers over 16 characters. The machine's worklist then receives a substitute procedure id, and in PACS the study is found by UHID or name.

#### Section: Study
- **Shows.**
  - A line of milestones: appointment, arrived, started, scanned.
  - Facts: **Status**, **Priority**, **Patient type**, **Modality**, **Ordered** (time and doctor), **Clinical notes**, **Preparation**, **Room and station**, **Technologist**, **Contrast**, **Radiation dose**, **Technologist notes**, **Repeats** and **Study instance UID**.
  - **Images in PACS**: "n series, m images (linked …)", or "Not linked yet".
- **Can do.** The same steps and dialogs as on the Imaging worklist.

#### Section: Images
- **Shows** (image rights only).
  - Series cards with thumbnails. Choosing one opens the image viewer, which shows one series at a time:
    - arrow keys or Page Up/Down move through the images (each frame of a cine loop counts as one);
    - Home and End jump to the first and last image;
    - + and − zoom, and 0 fits the image to the screen;
    - Esc closes the viewer.

    The viewer also has a series picker and zoom buttons.
  - Before linking: "The images are not linked yet" — "HC360 links a study with its images a few minutes after they reach PACS."
  - Other states: **PACS is not set up**, or **No pictures in PACS**.
- **Can do.**
  - **Link images from PACS** (worklist), when the images are not yet linked.
  - **Open in PACS viewer** opens the hospital's PACS viewer, after the same patient check as linking.

#### Section: PCPNDT Form F
- **Shows.** This section appears only for an ultrasound in pregnancy, and only to holders of `radiology.form_f.record` (Radiographer, Radiologist), `radiology.form_f.sign` (Radiologist) or `radiology.form_f.register`.
  - Banners:
    - **Form F not recorded**: "The scan cannot start until the woman's details and her declaration are recorded."
    - **Declared, not completed**.
    - **Scan cancelled**.
  - Facts: **Form** (number · registration), **Age**, **Husband or father**, **Living children**, **Period of pregnancy**, **Referred by**, **Indications**, **Woman's declaration**, **Result**, **Result given to**, **Indication for MTP** and **Doctor's declaration**.
- **Can do.**
  - **Record Form F**, or **Correct the woman's details** once recorded (record or sign; until the form is completed). The dialog is "Form F: the woman's details":
    - **Age (years)** (required, 10–60), **Husband or father** (required), **Phone** and **Address** (required).
    - **Living sons** and **Living daughters**.
    - **Last menstrual period** or **Weeks of pregnancy**: one is required; weeks must be 1–45.
    - **Referred by**: **Another doctor**, which then needs **Referring doctor** and **Referring doctor's address**; or **Self-referral by the doctor who scans**.
    - **Indications**: at least one, from the Form F Section B list. **Other indication** is optional.
    - The required declaration "She has declared, and signed the paper form, that she does not want to know the sex of her foetus."

    **Save** confirms "Form F recorded — {number}: the scan may go ahead."
  - **Complete Form F** (sign; once the scan is done):
    - **Result of the ultrasound** (required).
    - **Result given to** and **On** (both required).
    - The checkbox "The abnormality found indicates a termination of pregnancy". If ticked, **Abnormality indicating MTP** is required.
    - The performing doctor's required declaration that they neither detected nor disclosed the sex of the foetus.

    **Complete and sign** shows "Once completed, Form F cannot be changed."
  - **Print Form F** and **Download PDF**.
- **Rules.**
  - The scan cannot start without the woman's declaration.
  - The report cannot be signed until the form is completed.
  - The doctor who completes the form is recorded as the performing doctor.
  - A completed form is never corrected in HC360.
  - A form can be recorded only for an ultrasound of a woman, and only once the hospital's PCPNDT registration number is set.
  - Form numbers run without gaps.
  - Cancelling the study before the scan closes the form as cancelled. Once the scan has begun, the study cannot be cancelled.

#### Section: Report
- **Shows.**
  - Before the scan is completed: "No report yet — The report is written after the scan is completed."
  - People without reporting rights see the report only once it is released ("The report appears here once it is released.").
  - The signed report:
    - the line "Reported by …, signed by … on …, released …";
    - a **Critical finding** banner where there is one;
    - **Clinical history**, **Technique**, **Comparison**, **Findings**, **Impression** and **Addenda**.
  - **AI findings**, beside the report for reporters: "Preliminary suggestions from the AI engine. Review each before relying on it." Each finding shows:
    - the engine, **Urgent** and the confidence;
    - its status: **Awaiting review**, **Accepted** or **Rejected**;
    - its text.
- **Can do.**
  - **Edit the report** (write), while it is **Draft** or **Awaiting sign-off**:
    - Unsaved text found on this computer can be brought back with **Restore it**, or dropped with **Discard**.
    - **Template** ("Choose a template"; templates for the body part come first), then **Apply template**. It fills empty fields and adds below any text already typed.
    - **Clinical history**, **Technique**, **Comparison**, **Findings** and **Impression**.
    - **Critical finding (the treating doctor must be called before sign-off)**. If on, **Critical finding in one line** is required.
  - **Save draft** (Ctrl+S).
  - **Submit for sign-off**: needs the findings and the impression.
  - **Sign and release**, or **Sign** with **Release now** switched off (verify; **Release now** is on by default).
  - **Release** (verify), for a report that is signed but not released.
  - **Print** and **Download PDF**.
  - **Download ABDM record** and **Link to patient's ABHA**, on released reports, while ABDM health records are on and for holders of `abdm.export`.
  - **Addendum** (verify), on a signed or released report:
    - **Addendum** (required);
    - **Reason** (for example, comparison with previous films);
    - "This addendum reports a critical finding (the doctor must be called)".

    The button reads **Sign and add**, or **Continue to the call** for a critical finding. It confirms "The doctor is informed of the addition."
  - **AI findings**: an optional **Note**, then **Accept** or **Reject**. An accepted finding offers **Add to findings**, which copies it into Findings once.
- **Rules.**
  - **Critical findings.** Signing a critical finding needs the call documented first, in "Inform the doctor about the critical finding". This is the same call form as the lab's, and it ends with **Save call, sign and release** or **Save call and sign**. The call goes into the Critical call register under Radiology.
  - **Release.** Releasing informs the doctor and the patient. With **Release now** off, the report waits as **Signed, not released** until **Release**.
  - **Edit conflicts.** If someone else changed the report in the meantime, the save or sign is refused and the report reloads ("The report was changed by someone else"). The typed text is kept on this computer to restore.
  - **Addenda.** The original signed text is never edited. Addenda are signed additions, and the doctor is told of each one.
  - **Cancelled studies.** A cancelled study's report cannot be submitted, signed, released or added to.
  - **AI findings** are suggestions only. Urgent ones move the study up the Reporting worklist.

### 20. Imaging turnaround
**Where:** Diagnostics › Radiology › Imaging turnaround · **Route:** `/radiology/tat` · **Used by:** Doctor, Nurse, Radiographer, Radiologist (`radiology.studies.read` or `radiology.reports.verify`)

**Purpose.** Order-to-report turnaround per modality, and the analysis of repeated images.

**What it shows.**
- Filters: dates and **Modality**.
- **Median turnaround**: order to scan, then scan to report, in hours.
- **Repeated images**: the count per reason, "for radiographer training and equipment checks".
- **By modality** table:
  - **Modality**, **Studies** and **Reported**;
  - **Order to scan**, **Scan to report** and **Order to report**, each as a median with the 90% time;
  - **Repeat rate**, as % and count.
- "No studies in this period" when there is no data.

**What you can do.**
- Change the dates and the modality. Nothing is changed here.

**Rules and checks.**
- None beyond the filters.

### 21. PCPNDT Form F register
**Where:** Diagnostics › Radiology › PCPNDT Form F register · **Route:** `/radiology/form-f` · **Used by:** Radiologist, Hospital admin (`radiology.form_f.register`)

**Purpose.** The month's statutory register of every ultrasound in pregnancy, for the Appropriate Authority (PCPNDT Rules, rule 9(8)).

**What it shows.**
- Subtitle: "Every ultrasound in pregnancy in the month. Send the month's forms to the Appropriate Authority by the 5th of the next month.", followed by the hospital's registration number.
- **Month**: the current month or an earlier one.
- A warning when forms are not completed; the doctors who scanned complete them before the month's forms are sent.
- Columns:
  - **Form**: the number, which opens the study, and the scan date, "Not completed" or "Scan cancelled".
  - **Woman**: name, with UHID · age · living sons and daughters.
  - **Pregnancy**: weeks, or LMP.
  - **Referred by** and **Indications**.
  - **Result**, with "MTP indicated: Yes" or "No" once the form is completed.
  - **Doctor**.

**What you can do.**
- **Download CSV**, after confirming "Download the register?". The confirmation reads: "The file contains the women's names, UHIDs and the results of their scans. The download is recorded in the audit log with your name. Keep it on a secure computer and delete it once it has been sent."
- Clicking a form number opens the Imaging study.

**Rules and checks.**
- Because the register is statutory, every woman is named in full whatever her record's privacy setting. Every view and download is audited.
- People without `radiology.form_f.register` cannot open the page.

### 22. Procedures and templates
**Where:** Diagnostics › Radiology › Procedures and templates · **Route:** `/radiology/setup` · **Used by:** Radiologist (`radiology.reports.verify`), Hospital admin (`masters.manage`)

**Purpose.** "What can be ordered in imaging, and the normal-study wording radiologists start from".

**What it shows.** Two tabs, **Procedures** and **Report templates**, with a **Modality** filter and **Show those not in use**.

#### Tab: Procedures
- **Shows.**
  - Columns: **Procedure** (modality, name; code · body part), **Slot** (minutes), **Contrast** (Usually or No), **Preparation**, and **Status** (**In use** or **Not in use**).
  - When empty: "Add each imaging procedure the hospital offers, linked to its billable service."
- **Can do.** **Add procedure**, or clicking a row (verify or `masters.manage`), opens a drawer with:
  - **Code** (required; fixed once saved) and **Name** (required);
  - **Modality** and **Body part**;
  - **Slot length (minutes)** and **Usually needs contrast**;
  - **Ultrasound in pregnancy (needs PCPNDT Form F)**, for ultrasound only;
  - the billable service (Radiology);
  - **Patient preparation**;
  - **In use**.
- **Rules.** A procedure marked as an ultrasound in pregnancy makes every study ordered from it need Form F: "The scan starts only after the woman's Form F declaration, and its report is signed only with the form completed."

#### Tab: Report templates
- **Shows.** The tab is shown only to people with reporting rights. Columns: **Template**, **Impression** and **Status**.
- **Can do.** **Add template**, or clicking a row (verify), opens a drawer with:
  - **Code** (fixed once saved) and **Name**;
  - **Modality**, and **Body part** ("Leave empty for a general template");
  - **Technique**, **Findings** and **Impression**;
  - **In use**.
- **Rules.**
  - In the report editor, templates for the study's body part are offered first.
  - Someone without reporting rights who reaches the tab sees "Templates are for radiologists".

## Cardiology

### 23. Cardiology studies
**Where:** Diagnostics › Cardiology › Cardiology studies · **Route:** `/cardiology` · **Used by:** Doctor, Nurse, Cardiology technician, Cardiologist (`cardiology.studies.read`, `cardiology.studies.manage` or `cardiology.reports.verify`). The study steps need `cardiology.studies.manage` (Cardiology technician).

**Purpose.** The technician's list of ECG, echo, TMT, Holter and ABPM orders, with the next step on each row.

**What it shows.**
- Subtitle: "Today's ECG, echo and stress tests", or the chosen dates.
- Type tabs: **All**, **ECG**, **Echo**, **TMT**, **Holter**, **ABPM** and **Other**.
- Filters: **Search** (accession, UHID, name or mobile), dates and **Status**.
- Columns:
  - **When**;
  - **Patient**: privacy badge and priority; age/sex · UHID;
  - **Study**: type and name;
  - **Status** and **Report**.
- 25 studies per page. When empty: "ECG, echo and stress test orders from doctors appear here as soon as they are placed."

**What you can do.**
- **Cardiology reporting** (verify) opens Cardiology reporting.
- **Row button** (manage): **Start recording** or **Attach tracing**.
- **Row menu**: **Open study and report**, plus **Schedule**, **Attach tracing** and **Cancel study** where the status allows. **Complete study** is offered only on the study page, which checks that a tracing is attached.
- **Schedule study** dialog: **Appointment (hospital time)** (required) and **Room**, then **Schedule**.
- **Start {test}** dialog: **Machine** ("Printed on the report for traceability"), then **Start recording**.
- **Attach the tracing** dialog:
  - **Files from the machine (PDF, images, DICOM or SCP-ECG, up to 25 MB each)**, at most 20 files at a time.
  - The button reads **Attach**, or **Attach n files**.
  - Without upload rights: "You cannot upload files. Ask an administrator for document upload access."
- **Cancel {study}?** dialog: a reason, with suggestions Patient declined, Doctor cancelled the order, Patient not fit for the test, and Duplicate order. Then **Cancel study**. The charge is reversed on the bill, and the study's line on the doctor's order is cancelled, with the reason.
- Clicking a row opens the Cardiology study.

**Rules and checks.**
- A reported study cannot be cancelled.
- Device files are stored encrypted against the patient.

### 24. Cardiology reporting
**Where:** Diagnostics › Cardiology › Cardiology reporting, or **Cardiology reporting** on Cardiology studies · **Route:** `/cardiology/reporting` · **Used by:** Cardiologist (`cardiology.reports.verify`)

**Purpose.** The cardiologist's queue of completed studies waiting for a report or sign-off.

**What it shows.**
- Subtitle: "n studies waiting. STAT first, then the longest waiting."
- Type tabs, as on Cardiology studies.
- Columns: **Patient**, **Study**, **Ordered**, and **Report** (its status, or "Not started").
- 25 studies per page. When empty: "Nothing to report" — "Studies appear here once the technician attaches the tracing and completes them."

**What you can do.**
- Clicking a row opens the Cardiology study.

**Rules and checks.**
- Only completed studies, with a tracing attached, appear here.

### 25. Cardiology study
**Where:** opened from Cardiology studies, Cardiology reporting, or a cardiology result in the doctor's worklist or the patient's chart · **Route:** `/cardiology/studies/$studyId` · **Used by:** Doctor, Nurse, Cardiology technician, Cardiologist. The report form needs `cardiology.studies.manage` or `cardiology.reports.verify`; signing needs `cardiology.reports.verify`.

**Purpose.** One cardiology study: the recording, the machine's output, PACS, and the structured report.

**What it shows.**
- A patient banner with flags, the next-step button (**Start recording**, **Attach tracing** or **Complete study**), and a menu of the other steps.
- Title: the study name, with accession · test (for example 12-lead ECG, 2D echocardiography, Treadmill test (TMT), Holter monitoring or Ambulatory BP monitoring).
- Banners: **Cancelled**, and **Charge not posted to the bill**.

#### Section: Study
- **Shows.** **Status**, **Test**, **Priority**, **Patient type**, **Ordered**, **Clinical notes**, **Appointment**, **Recorded** (started · completed), **Technician**, **Machine** and **Technician notes**.

#### Section: Device output
- **Shows.**
  - The attached files. Opening a file needs `files.read`. PDFs and images are shown on screen; other files are offered for saving, to open in an ECG or DICOM viewer.
  - Under each DICOM file: "In the PACS", or why it was not stored.
- **Can do.**
  - **Attach files** (manage), until the report is signed.
  - **Send to PACS**, or **Send again to PACS** (manage), for DICOM files not yet stored. The files are filed under the patient's UHID and the study.
  - **Open in PACS viewer**, once a file is in PACS.
  - **Complete study** (manage): **Technician notes**. The dialog says "n files are attached. The study moves to the cardiologist's reporting worklist." and the screen confirms "Study completed".
- **Rules.**
  - A study cannot be completed without device output: "Attach the device output (tracing, loops or report) first. The cardiologist reports from it."
  - Only DICOM files go to PACS. PDFs, pictures and SCP-ECG files stay in HC360.

#### Section: Report
- **Shows.**
  - Before completion: "No report yet — The report is written after the tracing is attached and the study is completed."
  - Other readers see the report only once it is released.
  - The signed report: a **Critical finding** banner where there is one, the measurements, **Conclusion** and **Recommendations**.
- **Can do.**
  - **Fill in the report form** (manage or verify), while the study is awaiting report or sign-off. It has the measurement section for the test:
    - **ECG measurements**: **Heart rate (/min)**, **PR interval (ms)**, **QRS duration (ms)**, **QT interval (ms)**, **QTc (ms)** (the **Bazett** button calculates it from QT and heart rate), **Rhythm**, **Axis**, **ST-T changes** and **Interpretation**.
    - **Echo findings**: **LV ejection fraction (%)**, **Diastolic function**, **Pericardium**, **Left ventricle**, **Right ventricle**, **Left atrium**, **Right atrium**, **Valves**, **Regional wall motion** and **Echo conclusion**.
    - **Treadmill test**:
      - **Protocol**, **Exercise duration (min:sec)**, **Workload (METs)** and **Maximum heart rate (/min)**;
      - **Target heart rate reached (%)**, with a calculate button (maximum heart rate ÷ (220 − age));
      - **Result**: Negative for inducible ischaemia, Positive for inducible ischaemia, or Inconclusive;
      - **BP response**, **Symptoms**, **Reason for stopping** and **ST changes**.
    - **Holter monitoring**:
      - **Recording (hours)**;
      - **Minimum heart rate**, **Mean heart rate** and **Maximum heart rate**;
      - **Ventricular ectopics**, **Supraventricular ectopics**, **Pauses** and **Longest pause**;
      - **Arrhythmias** and **ST changes**.
    - **Ambulatory BP monitoring (mmHg)**: **Daytime systolic**, **Daytime diastolic**, **Night-time systolic**, **Night-time diastolic**, and **Dipping pattern** with a calculate button.
    - For every test: **Conclusion**, **Recommendations**, and **Critical finding (the treating doctor must be called before sign-off)**. If on, **Critical finding in one line** is needed.
  - **Save** (Ctrl+S).
  - **Submit for sign-off**.
  - **Sign and release**, or **Sign** with **Release now** switched off (verify).
  - **Release** (verify), for a report that is signed but not released.
  - **Print** and **Download PDF**.
  - **Download ABDM record** and **Link to patient's ABHA**, on released reports, while ABDM health records are on and for holders of `abdm.export`.
- **Rules.**
  - The calculated values are suggestions that can be overwritten. The cardiologist's interpretation is what the report says.
  - **Critical findings.** Signing a critical finding needs a documented call first, using the same call form as the lab. The call goes into the Critical call register under Cardiology.
  - **Release.** Releasing informs the doctor and the patient.
  - **Edit conflicts.** If someone else changed the report in the meantime, signing is refused and the report reloads.
  - **Printed report.** It carries only the measurements of the study's test, and a QR verification code.
  - **Corrections.** No addendum or correction is offered once a cardiology report is signed. How a signed cardiology report is corrected is not clear from the screens.

## Dashboard tiles and shortcuts

- **Quick actions** on the home dashboard (→ see 00-getting-around.md):
  - **Collect samples**: "Draw blood and print tube labels". Opens Sample collection (`lab.samples.collect`).
  - **Enter results**: "Bench worklist and verification". Opens Result entry (`lab.results.enter` or `lab.results.verify`).
- **Home dashboard widgets:**
  - **Critical results to call** (`lab-critical-results`; `lab.results.enter` or `lab.results.verify`; double-width tile). It lists up to six tubes with critical results not yet called. Each shows the patient, age/sex, UHID, "n critical", tests, bench, priority and time. Clicking a tube opens it on Result entry. It adds "and n more on the worklist" when there are more, and says "No critical results are waiting." when clear. The Lab overview shows the same tile.
  - **Lab turnaround today** (`lab-tat-today`; `lab.orders.read`; double-width tile). It shows:
    - the median, **90% within** and **On time**;
    - **Released tests**, and **Rejected samples** with %;
    - per-bench bars "x of y on time".
- **Radiology and Cardiology** add no quick actions or widgets.
- **Alerts that open diagnostics screens:**
  - a rejected QC run opens the lot on Quality control (`/lab/qc/lots/$lotId`);
  - a provisional test created from a doctor's order opens it in Lab setup (`/lab/masters/tests/$testId`);
  - critical results alert doctors and nurses who hold `diagnostics.critical.alerts`.
