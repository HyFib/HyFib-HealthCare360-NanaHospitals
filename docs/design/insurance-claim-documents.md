# Insurance claim documents for in-patients: the discharge summary and the provisional bill

Status: **G10 (the discharge summary's stay blocks), G11 (the provisional bill) and G15 (the desk's codes checked
against the hospital's catalogues) are built; section 11 says what was built, what was left out and how each was
checked. Section 12 lists what the TPA desk and MRD check by hand on the first real stays.** The other gaps are not
built. The formats are still for review by the TPA desk, MRD and billing. Specimens with dummy data and the baseline
queries are in `docs/design/insurance-claim-documents/`.

Problem: for a cashless in-patient claim, the insurer or TPA decides on two documents the hospital sends. The first is
the **discharge summary**. The second is the **bill**: the provisional bill while the patient is still admitted (for an
enhancement or the final authorisation), then the final bill with the claim. HC360 already records almost everything the
TPA judges the claim on: admission and discharge type, bed history with ICU periods, OT notes and implants, coded
diagnoses, the payer's approvals and its non-payable list. Neither print carries it. The discharge summary print has no
IP number, ICU days, payer, procedure codes or implants. During the stay a TPA can only be sent the running bill, which
shows categories and days but no lines, or a draft "Estimate". Today these gaps are filled by hand. Each missing item
comes back as a TPA query, which delays discharge, or as a deduction, which the hospital or the family pays.

This document fixes both formats: what each must contain, where each field comes from in HC360, which rule asks for it,
and what HC360 does not record yet. The design has one discharge summary (no "insurance version") and one provisional
bill format. Both are computed from the same records as the final bill and the claim, so the documents a TPA receives
agree with each other by construction.

Some IRDAI items could not be read at source, because this environment's network refused irdai.gov.in even after it was
allowed. They are marked **corroborated** in section 2 and must be checked against the circulars before go-live.

---

## 1. What the code does today (the facts the formats rest on)

| Fact | Where | Consequence for the formats |
|---|---|---|
| The discharge summary keeps its content as free text: diagnoses (with a codes text), presenting complaints, course, procedures, investigations, condition at discharge, medicines, advice and follow-up. Signing needs diagnoses, course and condition. An amendment keeps the earlier content and a reason. | `Modules.Clinical/Domain/DischargeSummary.cs:46-55, 83-100` | The clinical text exists and is signed. What a TPA needs beyond it is mostly in other records (the rows below), so most of section 3 is a print change, not new data entry. |
| Prefill brings in diagnoses with ICD codes, the first encounter's chief complaint, ordered investigations and procedures **by name**, medicines from signed prescriptions, and the last follow-up. | `Clinical/Services/DischargeSummaryService.cs:160-202` | Investigations arrive without values. The "significant results" block (3 H) should use the results flagged Low, High, Critical or Abnormal (`ResultFlag`, `Diagnostics/Domain/Laboratory/LabEnums.cs:72`), not the order list. |
| The print shows the letterhead, a patient strip (name, UHID, age/sex, stay dates), the text sections, follow-up, a generic emergency line and the signature. It has no IP number, admission or discharge type, ward or ICU periods, payer, procedure codes, OT details or implants. | `Clinical/Documents/DischargeSummaryDocument.cs:88-109` | Gap G10. It needs only a print change, because the data is in HC360 already. |
| The admission records its type (Elective, Emergency, DayCare, Maternity, TransferIn), its source, the provisional diagnosis, and an MLC flag and number. The stay ends with a discharge type: Normal, Referred, LAMA, DAMA, Absconded or Expired. | `Inpatient/Domain/Admission.cs:3, 37, 72, 84` | Claim form Part B's admission type, MLC and discharge status come from here. The summary's title follows the discharge type (section 3). |
| Each bed period records ward, bed, bed service, **critical care** yes/no, reason and transfer reason. Bed days are counted at the midnight census unless the facility chose calendar days. | `Inpatient/Domain/BedAssignment.cs:21`, `Inpatient/Services/InpatientChargeService.cs:26` | The summary and the bill take ICU days and the ICU reason from one source, and both must count days by the same policy (check C2). |
| Diagnoses carry a WHO ICD-10 code, a type (provisional, final, differential), a primary flag, an onset date and a status (active, resolved, chronic). MRD codes the stay and a second person verifies the coding. Claims use the verified coding, else the pre-auth codes. | `Clinical/Domain/Diagnosis.cs`, `Clinical/Domain/ClinicalCoding.cs:3`, `docs/modules/billing.md` | Primary, additional and co-morbid diagnoses, and "since when", can print from records. The doctor's diagnosis and the MRD's codes can differ, and check C7 compares them before anything is sent. |
| The OT records procedure, laterality, surgeon, assistants, anaesthetist, anaesthesia type and times, plus a signed operation note (findings, blood loss, drains, specimens, complications). Each material has brand, manufacturer, specification, lot, serial, expiry, MRP and NPPA ceiling. | `SpecialtyCare/Domain/OperationTheatre/OperationNote.cs`, `SurgeryMaterial.cs:17-50` | Section 3 J and the bill's implant lines come from the same rows. The supplier's invoice, which insurers ask for, is on the purchase receipt (`VendorInvoiceNumber`), not on the material: gap G8. |
| A surgery posts four charges: the procedure's own item (e.g. `PROC-TKR`, "excluding implant"), theatre time (`OT-MAJOR-HR` × billable hours, one hour minimum and then half hours), the surgeon fee and the anaesthetist fee. | `SpecialtyCare/Services/SurgeryService.cs:561-591`, `OtTariff.cs:6-34` | The bill's OT head and professional-fees head can be separated by service code (section 5). |
| There is no Pharmacy or Implant category. IP pharmacy lines are `PHARM-MED`, `PHARM-CONS` and `PHARM-IMPL` (at batch MRP, with the batch in the description). OT materials are `OT-IMPLANT` and `OT-CONSUMABLE`. All of them are in category Consumable. | `Platform/Organization/OrganizationEntities.cs:137`, `Pharmacy/Services/InpatientPharmacyService.cs:54-56, 110-114`, `OtTariff.cs:12-15` | Grouping by category would put medicines, consumables and implants on one line, and insurers treat these three differently. The claim heads must therefore be mapped by **service code** (section 5). |
| A tariff plan can price Procedure, Surgery, Nursing and DoctorVisit lines by the bed's class, using one multiplier per bed service. | `Billing/Domain/PriceResolver.cs:25-48` | These lines and the room charge are what changes with the room category. They are the "associated medical expenses" that a proportionate deduction can reduce. If a plan has **no** multiplier, the hospital does not bill differently by room, and (per IRDAI, corroborated) the deduction cannot apply to them. The provisional bill states which case applies. |
| Room rent above ₹5,000 a day (other than ICU, CCU, ICCU or NICU) carries 5% GST on the whole charge. | `Billing/Domain/RoomRentGst.cs:3-19` | Room GST prints per day, and the estimate counts it as part of the room (section 4). |
| Interim bills are refused for insured, credit and package stays, so the running bill is the statement during the stay. Its contract already has every line (date, code, description, quantity, price, net, doctor, device), the payer estimate and the package status. Its print shows categories and days only. | `Billing/Services/IpBillingService.cs:686, 699`; `Billing/Features/Inpatient/IpContracts.cs:101, 133, 136`; `web/apps/staff/src/modules/billing/print.ts:434-472` | The provisional bill is **not** a bill: it has no GST invoice number, does not go in the issued-document register, and never blocks the final bill. It prints the final bill as it would be at that time, staged and thrown away (G11). |
| A draft bill prints as "Estimate" with a DRAFT watermark, titled by GST supply. | `Billing/Documents/BillDocument.cs:92, 202-204` | A draft "Estimate" sent to a TPA shows neither the approvals nor the claim heads, so it cannot serve as the provisional bill. |
| Non-payable rules apply to one payer or to all payers, by service or by category, and need approval. The bill uses the same matcher to mark each line payer-payable or not. A rule cannot name a store item. Every IP issue that is not a drug or an implant posts under the one consumables service, and OT materials under `OT-CONSUMABLE` or `OT-IMPLANT`. The charge keeps its source line but not the item. | `Billing/Domain/Payers.cs:54-64`, `Billing/Services/PayerCoverageService.cs:33-42`, `NonPayableApprovals.cs`; `Pharmacy/Services/InpatientPharmacyService.cs:110-115, 619, 1059`; `SpecialtyCare/Services/OtClinicalService.cs:826-837`; `Billing/Domain/Charges.cs:17-51` | The provisional bill's non-payables are the same as the final bill's, line for line. A rule's notes can name the IRDAI list (I to IV) or the payer's clause, and the bill prints that as the reason. List I consumables cannot be excluded one by one (G13). |
| The pre-auth holds **one** requested amount, a diagnosis codes text, procedures (HBP or ICD-10-PCS), a clinical summary, the expected stay and documents. It also holds the approvals, the enhancements (amount, reason, requested and responded times) and the final approval (amount, time). It does not record when the final approval was **requested**. | `Billing/Domain/PreAuthorizations.cs:37-74` | There is no estimate by head to compare actuals with (G2), and the 3-hour final-authorisation clock cannot be measured (G12). |
| The policy holds payer, TPA, number (encrypted, masked), member ID, validity, sum insured and co-pay. It does **not** hold the room or ICU eligibility. | `Billing/Domain/Payers.cs:70-89` | The proportionate-deduction estimate needs the eligibility (G3). Until G3 is built, the desk enters it for each estimate from the policy or the approval letter. |
| The facility holds GSTIN, PAN, registration number, NABH number and HFR ID, but **not** the ROHINI ID. | `Platform/Organization/OrganizationEntities.cs:6-22` | Gap G1. |
| The MLC record holds number, who brought the patient, cause, incident time and place, injuries, smell of alcohol, doctor, police station and intimation, but **not** the FIR number. | `Clinical/Domain/Emergency/MlcRecord.cs:99-118` | Part B asks for the MLC and the FIR: gap G9. |
| A claim keeps only its latest query text. The audit trail, kept at least 8 years, records every change to claims and pre-auths with old and new values. | `Billing/Domain/Claims.cs:73-82`, `Platform/Persistence/UnitOfWorkInterceptor.cs:350-390`, `Platform/Auditing/AuditRetention.cs:25` | The baseline (section 8) can count every query ever raised from `audit.audit_events`, not only the latest. |
| The NHCX ClaimBundle builder exists (not live) and is validated against the NRCeS profiles with Firely. | `Interop/Nhcx/NhcxClaimBundle.cs`, `docs/modules/integrations.md` | The formats use the NRCeS section names, so the same fields travel as FHIR later without renaming. |

## 2. The rules the formats must meet

| Source | What it asks of these documents | How it was checked |
|---|---|---|
| NABH Accreditation Standards for Hospitals, 6th edition (January 2025): AAC.12 b–d, AAC.13 a–e, IMS.4 a, d–g, glossary | A discharge summary for every patient who leaves, including LAMA (AAC.12.d). A discharge process that covers medico-legal and absconded cases (AAC.12.b). Standardised content (AAC.13.b). Follow-up advice, medication and instructions "in an understandable manner" (AAC.13.c), and when and how to get urgent care (AAC.13.d). The cause of death in a death summary (AAC.13.e). A signed copy in the record (IMS.4.f), and operative procedures, transfers and the MCCD copy in the record (IMS.4.d, e, g). The glossary lists the content: reasons for admission, significant findings, procedures, treatment, condition at discharge and instructions. | Read in the standard itself (PDF from portal.nabh.co). |
| NABH sample "Hospital Discharge Summary Format" (FORMAT/04, issued 01/2025) | Patient details; admission (reason, emergency or planned); clinical summary; treatment; condition at discharge; medicines at discharge; follow-up and lifestyle advice; physician's signature; **patient's acknowledgement**. It is marked as a sample, not mandatory. | NABH's published PDF, read through a summarising fetch rather than line by line. Used as a minimum. |
| IRDAI standard claim form, Part B (hospital) | ROHINI ID; IP number; admission and discharge date and time; type of admission; status at discharge (home, another hospital, deceased). WHO ICD-10 codes for the primary diagnosis, additional diagnoses and co-morbidities, and ICD-10-PCS codes for up to three procedures. Whether a pre-auth was obtained (its number, or the reason if not). Injury details (cause, RTA, substance or alcohol, whether a test was done). MLC and FIR; maternity details. A documents checklist: discharge summary, OT notes, main and break-up bills, investigation reports, pharmacy bills, MLC/FIR, death summary. | The same layout appears in three insurers' published copies. **Corroborated**, not read from IRDAI. |
| IRDAI cashless request form | The estimate by heads: room, nursing and patient's diet per day; investigations; ICU per day; OT; professional fees (surgeon, anaesthetist, consultation); medicines, consumables and implants; other hospital expenses; all-inclusive package. The past history of chronic illness **with since when**: diabetes, heart disease, hypertension, hyperlipidaemia, osteoarthritis, asthma/COPD, cancer, alcohol or drug abuse, HIV/STD, other. | Insurers' published copies. **Corroborated.** |
| IRDAI Master Circular on Health Insurance Business, 29 May 2024 (IRDAI/HLT/CIR/PRO/84/5/2024) | A decision on cashless authorisation within one hour of the request, and on final authorisation within three hours of the hospital's discharge request. | Could not be read here. Consistent across several press and consultancy reports. **Corroborated.** |
| IRDAI standardisation guidelines (2020) on proportionate deductions | No proportionate deduction on pharmacy, consumables, implants, medical devices or diagnostics, or where the hospital does not bill differently by room category. | Secondary reports. **Corroborated.** |
| IRDAI list of non-payable items (Lists I–IV) | Items not covered (list I), or included in room charges (II), procedure charges (III) or treatment charges (IV). | Published copies. **Corroborated.** The hospital's own rules in HC360 are the list that applies. |
| GST: 12/2017-CT(R) entry 74, as amended by 4/2022-CT(R) | A room (other than ICU and similar) charged above ₹5,000 a day carries 5% GST without input tax credit. | Already implemented, with these references, in `RoomRentGst.cs`. |
| NPPA ceiling prices (coronary stents, orthopaedic knee implants) | Each component priced within its ceiling, with its particulars on the bill. | Already printed by `BillDocument` (device particulars). |
| NRCeS FHIR IG 6.5.0 (ABDM, NHCX) | The DischargeSummaryRecord sections; the Claim's `supportingInfo`, `diagnosis.type`, `item.programCode` and `insurance.preAuthRef`. | Vendored in `tests/Modules/HyFib.HealthCare360.Modules.Interop.Tests/TestData/ndhm.in-6.5.0/`. |

## 3. The discharge summary of an insured stay

**One summary per stay.** The TPA receives the same signed summary as the patient. A separate "insurance version" would
conflict with NABH IMS.4.f (a signed copy in the record), and comparing versions is the first thing a TPA investigator
does. For an insured or medico-legal stay, the only change is that block C prints. Nothing in the clinical text is
written for the insurer.

**The title follows the outcome:** *Discharge summary*; *Discharge summary — left against medical advice* (LAMA,
DAMA); *Death summary* (Expired); *Discharge summary — transferred* (Referred); *Summary of stay — absconded*. The IP
account's discharge type decides which.

**No amounts appear on the summary.** It is a clinical record, and money belongs on the bill. A summary that mentions
package or approval amounts invites a query about whether the clinical record was written for the claim.

| | Section (NRCeS section) | What it contains | From | Asked by | Today |
|---|---|---|---|---|---|
| A | Header | Letterhead; NABH number, HFR ID, **ROHINI ID**, registration number | Facility | Part B | ROHINI: G1 |
| B | Patient and stay | Name, UHID, **IP number**, age/sex. Admitted at (date and time), with **admission type** and source; discharged at, with **discharge type**. Length of stay (by the facility's bed-day policy) and **ICU days**; ward and bed for each period, with times. Treating consultant with qualification and registration number; referring doctor | Admission, IP account, bed history, practitioner | Part B, NABH glossary, IMS.4.e | G10 (print) |
| C | Insurance and medico-legal (prints only for a payer or an MLC) | Payer, TPA, policy number (masked), member ID, pre-auth number. MLC yes/no, MLC number, police station, **FIR number**. Injury: cause, date, RTA. Alcohol or substance: smell on arrival, whether tested, result | IP account, policy, pre-auth, MLC record, lab | Part B, AAC.12.b | FIR: G9; the rest: G10 |
| D | Diagnosis | Provisional diagnosis at admission. Final diagnosis: **primary**, additional and co-morbidities, each with its WHO ICD-10 code. Coding status (MRD verified or pending) | Admission, diagnoses, MRD coding | Part B, IMS.4.a | G10 |
| E | Presenting complaints (ChiefComplaints) | Each complaint with its **duration** | Encounter | Part B, NABH glossary | Durations are free text: G6 |
| F | History (MedicalHistory, Allergies, FamilyHistory) | The chronic-illness checklist: each condition marked yes with **since when**, or an explicit **no**. Previous surgery; allergies; personal history (alcohol, tobacco, substance); obstetric history for maternity | Problem list (status Chronic, onset date), allergies | Cashless request form, Part B | Doctor-confirmed checklist with since-when: G5; personal history: G4 |
| G | Examination at admission (PhysicalExamination) | Vitals, height, weight, general and systemic findings | Vitals, encounter | NABH glossary | G10 |
| H | Significant investigations (Investigations) | Results flagged Low, High, Critical or Abnormal, with date and value; imaging impressions; histopathology. Full reports are listed in Q | Lab results with `ResultFlag`, radiology reports | NABH glossary ("significant findings") | Prefill gives names only: G10 |
| I | Course in hospital and treatment | The signed course text. **Why ICU**, when there were ICU days (from the transfer reason). Transfusions and significant events | Summary text, bed history, blood bank | AAC.13.b, NABH glossary | ICU reason: G10 |
| J | Procedures and implants (Procedures) | For each surgery: date, start and end time, the procedure with its **ICD-10-PCS** code (or the PM-JAY HBP code for a scheme), laterality, surgeon, assistants, anaesthetist, anaesthesia type, findings, blood loss, drains and specimens sent to histopathology. For each implant: name, brand, manufacturer, size or specification, **lot and serial** | Surgery booking, operation note, materials, coding | Part B, IMS.4.d | G10 |
| K | Condition at discharge | Signed text, plus vitals at discharge | Summary, vitals | AAC.13.b, NABH glossary | Vitals: G10 |
| L | Medicines at discharge (Medications) | Name, strength, dose, route, frequency and duration, with "continue" for long-term medicines | Signed prescriptions | AAC.13.c | Prints today |
| M | Advice, urgent care, follow-up (CarePlan) | Diet, activity and wound care in plain words, in the patient's language where possible. **When and how to get urgent care**: warning signs and a 24-hour number. Follow-up date, with whom, and what is due then | Summary, follow-up | AAC.13.c–d | Generic emergency line only: G10 |
| N | Outcome-specific | **Death:** date and time; cause of death (immediate, antecedent, underlying, with intervals); whether the MCCD was issued. **LAMA/DAMA:** time, reason given, risks explained, who signed, witness, form on file. **Referred:** to whom, why, condition at transfer. **Absconded:** when noticed, who was told, police intimation | Vital registration, against-advice record, IP account | AAC.12.b–d, AAC.13.e, IMS.4.e, g | G10 |
| O | Maternity (maternity admissions) | Gravida and para, LMP, gestation; date and time of delivery and mode; baby's sex, weight and APGAR | Obstetrics, birth register | Part B | G10 |
| P | Signatures | Treating consultant (name, qualification, registration number) and time of signing; who prepared it; the **patient's or attendant's acknowledgement** that it was received and explained | Summary signing | IMS.4.f, NABH FORMAT/04 | Acknowledgement: G10 |
| Q | Reports attached (DocumentReference) | The reports and notes that go with it: investigations, OT note, histopathology, MCCD copy | Documents | Part B checklist | G10 |

Before an insured stay's summary can be signed (enforced by the system):

- Admission and discharge dates, discharge type, length of stay and ICU days equal those on the IP account and in the
  bed history (C1–C3, section 6).
- Every surgery done during the stay appears in J with a procedure code, and every implant on the bill appears in J with
  its lot or serial (C4, C5).
- The primary diagnosis has a WHO ICD-10 code. For a death, the cause of death is filled in.
- If the summary is amended after the claim was sent, the TPA receives the amended document with its reason. It is never
  a silently replaced PDF; the summary already keeps its earlier content.

## 4. The provisional bill

**What it is:** a statement of the stay's charges at a stated time, with the payer's approvals so far. It is computed
exactly as the final bill will be: same tariff plan, bed-class multipliers, package, non-payable rules, GST and rounding.
It is sent to the insurer or TPA:

1. for an **enhancement**, when the charges approach the approved amount (the hospital chooses the trigger, section 9);
2. for the **final authorisation**, with the signed discharge summary, before the patient leaves;
3. in reply to a query about the charges.

**What it is not:** a tax invoice or a bill. It has no GST invoice number and is not entered in the issued-document
register. It never blocks or pre-empts the final bill, and it does not change the running bill. Each version sent is kept
as a file in the pre-auth's documents, so it can later be shown what the insurer saw at each step.

**Numbering:** `{IP number}/PB/{n}`, printed with its "as at" time and its purpose (Enhancement, Final authorisation,
Query reply). Example: `HSPIP26000123/PB/2`.

| | Block | Contents |
|---|---|---|
| 1 | Header | Hospital name, address, GSTIN, PAN, **ROHINI ID** (G1), HFR ID, NABH number. Title: **"Provisional bill for insurance approval — not a tax invoice"**. Number, version, as-at time, purpose. |
| 2 | Patient and stay | Name, UHID, IP number, age/sex. Admitted at; discharge advised or expected. Admission type; room category for each period; ICU days; treating consultant. Primary diagnosis with its ICD-10 code; procedure with its ICD-10-PCS or HBP code. |
| 3 | Payer and approvals | Insurer, TPA, policy number (masked), member ID, sum insured, co-pay. **Room and ICU eligibility per day** (G3). Pre-auth number and approval reference. Initial approval (amount, time); each enhancement (requested, approved, times); approved so far. Earlier provisional bills sent (number, time, purpose). |
| 4 | Summary by head | One row per head of the cashless request form (section 5), with columns: pre-auth estimate (G2), charges, discount, net, non-payable, presented to insurer, and whether the head is priced by room category. |
| 5 | Room and ICU by day | Each bed day: date, ward and room category, tariff, eligibility, excess over eligibility, GST. Days are counted by the facility's bed-day policy, which the bill states. |
| 6 | Break-up | Every line, by head and date: code, description, doctor, quantity, rate, amount, discount, GST, net. Medicines with batch, expiry and MRP (expiry and MRP: G14). Implants with brand, manufacturer, lot or serial, MRP and NPPA ceiling. Returns as negative lines. For package stays: package lines at the package rate, the package's inclusions, items outside it, and the package compared with actual charges. |
| 7 | Non-payable items | Each line the payer's non-payable rules exclude, with its reason (from the rule's note: IRDAI list I to IV, or the payer's clause). |
| 8 | Totals | **A** net charges; **B** non-payable; **C = A − B**, presented to the insurer; **D**, approved so far; **E = C − D**, further approval requested. For an enhancement only: the further charges expected until the expected discharge, listed separately and never added into A. |
| 9 | Patient-share estimate | Non-payable (B); co-pay (its percentage of C); and the room-rent proportionate-deduction estimate, `(1 − eligible room rent ÷ actual room rent) × room-priced charges while in that room`. Room GST counts as part of the room; ICU days are compared with the ICU limit instead. The deposit held and the balance are left out: the hospital wants them on the advance receipt only (22 Dec 2026). It is labelled as an estimate, because the insurer decides, and it is shown to the family. If the tariff plan has no bed-class multiplier, the bill says so and the estimate covers only the room-rent excess. |
| 10 | Declarations and signatures | "Charges are at the tariff agreed with {payer} (plan {code}). The final bill will be a tax invoice and may differ for services after the time above." Prepared by (billing) and checked by (TPA desk), with times. |
| 11 | Enclosures | Signed discharge summary (for the final authorisation), investigation reports, OT note, implant stickers and supplier invoices, earlier approvals. |

Computation rules:

- The lines and totals are the final bill's. At the as-at time the final bill is staged with the final bill's own code
  (`IpBillingService.StageFinalBillAsync`: the payer's terms and non-payable rules, the package, the returns, GST and
  rounding), read, and thrown away before anything is saved; a draft final bill stays as it was saved. So A is the final
  bill's net less its round-off, and B its non-payable amount. A provisional bill that does not reconcile with the final
  bill is a defect, not a difference of opinion (check C6); the integration test `ProvisionalBillTests` compares them line
  by line.
- Money is rounded per line, the same way the final bill rounds it; a round-off appears only on the total.
- Expected charges (enhancement only) are the room days until the expected discharge at the current room's tariff, plus
  planned procedures at tariff. They are shown under their own heading. **Not built yet:** the print shows no expected
  charges.
- Discounts are those of the draft final bill as it stands: the discounts on the lines, and a bill-level discount set on
  the draft, whether or not it has been approved yet (approval only gates finalizing the final bill). This keeps the
  provisional bill equal to the draft final bill; whether a discount waiting for approval should be left out is open
  question 8.

## 5. Claim heads by service code

The cashless request form's heads are the rows of block 4 and of the pre-auth estimate (G2). Each line is mapped by
**service code first, then by category**; the first matching row wins:

| Head | HC360 lines | Priced by room category (tariff plan multiplier) |
|---|---|---|
| Room, nursing and diet | `BED-*` other than ICU and NICU; `NURS-DAY` on a day not in critical care; `DIET-*`; room GST | Room and nursing: yes. Diet: no |
| ICU | `BED-ICU`, `BED-NICU`; `NURS-DAY` on a critical-care day | Compared with the ICU limit |
| OT and procedure | `OT-MAJOR-HR`, `OT-MINOR-HR`; the procedure's own Surgery-category item (`PROC-TKR`, `PROC-LSCS` and so on) | Yes |
| Professional fees | `OT-SURGEON-FEE`, `OT-ANAES-FEE`, `VISIT-DR`, `VISIT-DR-ICU`, and `CONS-*` during the stay | Visits and OT fees: yes |
| Investigations | Categories Laboratory, Radiology, Cardiology | No |
| Medicines | `PHARM-MED` | No |
| Consumables | `PHARM-CONS`, `OT-CONSUMABLE` | No |
| Implants | `PHARM-IMPL`, `OT-IMPLANT` | No |
| Other hospital expenses | Procedure-category bedside items (`PROC-DRESS`, `PROC-INJ` and so on), BloodBank, Physiotherapy, Dialysis, Ambulance, Registration, Miscellaneous | Bedside procedures: yes |
| Package | Category Package | Per package |

Notes:

- The mapping is a master the hospital can edit (G7). Until that master exists, the table above is fixed in code.
- HC360's multiplier set (Procedure, Surgery, Nursing, DoctorVisit), together with the room, is exactly the set of
  expenses that varies by room category. It contains none of the heads IRDAI excludes from proportionate deduction
  (medicines, consumables, implants, diagnostics). So the estimate in block 9 uses each line's own pricing, not a guess.
- The patient's diet is in the room head, where the cashless form puts it. IRDAI list IV counts separately billed diet
  charges as part of the treatment cost, so some payers disallow a separate diet line. The deductions baseline
  (section 8) shows whether our payers do.

## 6. Checks before anything is sent to the TPA

Each check passes or fails. A failure stops the send unless a named person overrides it and records a reason.

| | Check |
|---|---|
| C1 | Admission date and time, discharge date (or the date discharge was advised) and discharge type are identical on the summary, on the provisional bill and on the IP account. |
| C2 | Room days on the bill = bed days in the bed history under the facility's bed-day policy = length of stay on the summary. |
| C3 | ICU days on the bill = critical-care days in the bed history = ICU days on the summary. When there were ICU days, the summary says why. |
| C4 | Every Surgery-category line has its surgery in summary section J with a procedure code, and every surgery in J has a signed operation note. |
| C5 | Every implant line has its OT material (lot or serial) in section J, and each implant's price is within its NPPA ceiling where one applies. |
| C6 | Arithmetic: Σ lines = each head; Σ heads = A; A − B = C; C − D = E; GST = rate × taxable amount for every taxed day; the final bill's lines up to the as-at time give the same A. |
| C7 | The summary's primary diagnosis code equals the claim's primary code (as verified by MRD), or a reason for the difference is recorded. |
| C8 | Every line the non-payable matcher excludes is in B, and nothing else is. |
| C9 | The summary sent is the signed one (or the amended one, with its reason), and the provisional bill has a new number and version. |

## 7. Gaps: what HC360 does not yet record or print (smallest first)

| | Gap | Why it matters | Smallest change |
|---|---|---|---|
| G1 | The facility's ROHINI ID | Part B, and every insurer's portal | A field on Facility, printed in both headers |
| G15 | A check of the pre-auth's diagnosis codes, and of the claim's codes, against the hospital's catalogues | The pre-auth's procedure codes are checked against the ICD-10-PCS catalogue, and the MRD codes from the WHO ICD-10 catalogue. The pre-auth's diagnosis codes and the claim's codes are free text: a pre-auth can carry a code the MRD cannot code (the ICD-10-CM `L03.115` for the WHO `L03.1`), and C7 then fails. The claim screen offers the verified codes ("Use these codes") but does not require them | **Built** (section 11): each code is checked as the MRD's coding checks it. A record saved before keeps its codes; `insurance-claim-documents/codes-outside-the-catalogues.sql` lists the open ones |
| G10 | The summary print lacks data HC360 already has: IP number, admission and discharge types, ICU, the payer block, codes, OT, implants, outcome blocks, acknowledgement | Most "please send" queries from TPAs ask for these | **Built** (section 11), except blocks G, H, K, O and Q |
| G9 | The FIR number (and a copy) on the MLC record | Part B (MLC/FIR) | A field and a file on `MlcRecord` |
| G12 | When the final authorisation was requested | Without it, the 3-hour clock cannot be measured | **Resolved by G11**: the provisional bill recorded as sent for the final authorisation keeps the time it was recorded (`billing.provisional_bills.as_at`), so the clock runs from the first such record to the pre-auth's `FinalApprovedAt`. No field on the pre-auth is needed |
| G3 | Room and ICU eligibility on the policy | Needed for the patient-share estimate and for counselling the family at admission | Two amounts (or percentages of the sum insured) on `PatientPolicy`, copied from the approval letter |
| G8 | Each implant's supplier invoice | Insurers ask for the invoice and the sticker | Link `SurgeryMaterial` to its purchase receipt line, and store the sticker image on the material |
| G6 | The duration of each presenting complaint | Part B; pre-existing disease checks | A duration value and unit on each complaint |
| G4 | Personal history: alcohol, tobacco, substance | Part B (injury and substance questions); underwriting queries | Structured fields in the admission assessment |
| G5 | The chronic-illness checklist with since-when, confirmed by the doctor for this stay | The cashless form's mandatory history; non-disclosure queries | A checklist in the admission assessment, prefilled from the problem list, with each item either yes (with since-when) or an explicit no |
| G13 | A non-payable rule that names a store item | Consumables post under one service from the pharmacy and another from the OT, so list I items (gloves, ECG electrodes, walking aids, knee immobilisers, crepe bandages) cannot be excluded one by one. They are presented to the insurer and come back as deductions, which the hospital or the family pays | An optional SupplyChain item on `NonPayableItem` and on `Charge`, set when the IP pharmacy issues or takes back a line and when the OT posts a material. The matcher checks the item before the service |
| G14 | A medicine's expiry and MRP on its bill line | Block 6 of the provisional bill, and insurers checking medicines against MRP. An IP issue's charge names its batch in its description, but not the batch's expiry or MRP; a device's charge carries its MRP and NPPA ceiling, a medicine's does not | Copy the issued batch's expiry and MRP onto the `Charge` when the IP pharmacy issues or takes back a line, as `DeviceDetails` does for devices, and print them on the bill line |
| G2 | The pre-auth estimate by head | To compare actuals with what was requested, and to justify enhancements | Head amounts on the pre-auth, adding up to the requested amount |
| G7 | A master that maps service codes to claim heads | Lets section 5 change without code changes | A small master table, seeded from section 5 |
| G11 | The provisional bill itself | This document | **Built** (section 11): the staged final bill, printed, and saved to the pre-auth's documents when recorded as sent. Not a document type in the issued register |

## 8. How we will know the formats are right

Our own reading of the formats is not evidence. These four checks are:

1. **The hospital's own TPA queries and deductions.** `insurance-claim-documents/tpa-queries-and-deductions.sql` is
   read-only. For a chosen 12 months, by insurer and TPA, it reports how many claims were queried and how often, and
   every query's text (from the audit trail, not just the latest one). It also gives deductions by reason as a Pareto,
   the deduction ratio, the pre-auth first-response time against one hour, and the enhancement turnaround. Last, it
   gives the time from discharge initiated, to final approval, to discharge (a proxy for G12; for stays after go-live,
   measure from the first provisional bill recorded for the final authorisation instead). Run it before anything
   is built: the queries that ask for a document or field these formats print are the formats' target. Run it again
   three and six months after go-live. Those queries and deductions should fall, while the others serve as a control and
   should not move. Deductions whose reason names non-payables or consumables (query 4) are items the hospital's own
   rules did not exclude. Set beside the non-payables the bills did mark (query 8), they show what G13 costs.
2. **Re-issue test.** Re-issue the summary and provisional bill of the last 20 queried claims in the new formats, from the
   same records. Then the TPA desk lead marks, query by query, whether the new documents would have answered it without
   a reply.
3. **NABH record audit.** Before and after, the quality team audits a sample of insured discharges against the AAC.12,
   AAC.13 and IMS.4 elements.
4. **Machine checks.** C1–C9 run on every document sent. When NHCX goes live, the ClaimBundle carrying the summary must
   validate against NRCeS 6.5.0 (the Firely validation the Interop tests already run).

## 9. Open questions (for the TPA desk, billing and MRD)

1. Which of our top payers and TPAs require their own formats or portal fields? Collect each one's template and its last
   20 queries, and compare them with sections 3 and 4.
2. Government schemes (CMCHIS, PM-JAY) use their own transaction systems and forms; they are out of scope here.
3. What does each payer count as "room rent" for eligibility: the bed tariff alone (assumed here), or bed, nursing and
   diet together? And do they count room GST as part of the room (assumed here)?
4. Which bed service does each room category in each payer's agreement correspond to (for example, "single private AC"
   = `BED-PVT`)?
5. The enhancement trigger: send when the net reaches a set share of the approved amount, or at a fixed margin before it?
6. Who signs the provisional bill, and does the family sign to acknowledge the patient-share estimate?
7. Some policies carry a consumables rider that pays for list I items, but HC360's rules work by payer, not by policy.
   Which of our payers sell such a rider, and where does the desk see it: on the e-card or on the approval letter?
8. A bill-level discount set on the draft final bill but still waiting for approval is in the provisional bill, as it is
   on the draft. Should the provisional bill leave it out until it is approved, at the cost of no longer equalling the
   draft final bill?

## 10. Specimens

`insurance-claim-documents/discharge-summary-specimen.html` and `insurance-claim-documents/provisional-bill-specimen.html`
show both formats for one dummy stay: an elective right total knee replacement, in a deluxe room above the policy's room
eligibility, with one ICU day, an enhancement and a final-authorisation request. Fields HC360 cannot fill yet are marked
with their gap number. The figures use HC360's seeded tariff, with an illustrative 1.25 multiplier for the deluxe room,
and reconcile under checks C1–C9. The hospital, insurer, TPA and every identifier are placeholders.

The bill shows the target state for G13. The five list I consumables marked G13 are excluded by rules that name an
item, which HC360 cannot hold yet. Today they would be presented to the insurer, with B at ₹1,350.00 instead of
₹5,250.00, and the ₹3,900.00 would come back as a deduction.

## 11. What is built

**G10, the discharge summary.** The summary print (`DischargeSummaryDocument`, with `DischargeSummaryStayBlocks`) prints
these blocks of section 3 from the stay's records, in English, Hindi and Tamil:

- B: the IP number, admission type and source, discharge type, length of stay and critical-care days by the bed-day
  policy, and each ward and bed with its times;
- C: the payer, TPA, masked policy number, member ID, pre-auth number and approval reference, and the MLC record;
- D: the provisional diagnosis, and the MRD's verified coding (diagnoses and procedures with their codes) or that it is
  pending;
- I: why the patient was in critical care, from the transfer reason;
- J: each operation as the theatre recorded it (times, procedure and the hospital's code for it, printed as "hospital
  code", side, surgeon, assistants,
  anaesthetist and anaesthesia, findings, blood loss, drains, specimens, complications) and each implant (brand,
  manufacturer, specification, lot and serial number);
- N: the outcome blocks for a death, a discharge against advice, a transfer out and an absconding;
- M: the hospital's phone as the number for urgent care;
- P: the patient's or attendant's acknowledgement.

A value its record lacks prints as "not recorded", never as a guess. Not built: G (examination at admission), H (flagged
results), K (vitals at discharge), O (maternity), Q (reports attached), the alcohol test result in C, a dedicated 24-hour
number in M, and the FIR (G9).

**G11, the provisional bill.** `ProvisionalBillService` computes it as section 4 says; `ProvisionalBillDocument` prints
blocks 1 to 11, marking G1, G2, G3, G8, G13 and G14 where they fall; `ClaimHeads` maps each line to a head of section 5.
On the IP account, the **Payer and insurance** tab of an insured, corporate or scheme stay shows A to E and the heads.
It prints or downloads the preview, stamped "PREVIEW — NOT RECORDED", for the purpose chosen. It records the bill as
sent, and lists the ones sent with their PDFs. The billing desk (`billing.ip.manage`) and the insurance desk
(`insurance.preauth.manage`) may record one; whoever may read the stay's charges may look at it. The API:

| | Route | What it does |
|---|---|---|
| GET | `/api/v1/billing/ip-accounts/{id}/provisional-bill[/document\|/pdf]?purpose=` | The provisional bill as it would be now, as data, as a page to print, or as a PDF. Nothing is saved |
| POST | `/api/v1/billing/ip-accounts/{id}/provisional-bills` | Records it as sent: numbered `{IP number}/PB/{n}`, its PDF kept and added to the pre-auth's documents, in one transaction with the audit entry. When the PDF cannot be made, nothing is recorded (503); two desks recording at once get 409, never one number twice |
| GET | `/api/v1/billing/ip-accounts/{id}/provisional-bills` | The ones sent, in order |
| GET | `/api/v1/billing/ip-accounts/{id}/provisional-bills/{billId}/pdf` | One as it was sent |

It is refused (422) for a stay with no payer, a stay whose final bill is finalized, a closed or cancelled account, and a
stay with nothing to bill. Not built: the expected further charges of an enhancement (section 4), and the room-rent
proportionate deduction, which needs the policy's room eligibility (G3).

Its days are the stay's record's, counted as the final bill charges them: to the discharge, to now once the discharge
has begun, else the midnight census points passed. So they agree with the summary's (C2, C3) and with the bed days on
its own lines. A sum insured of 0, which the policy form saves when none is entered, prints as "not recorded". The checks
of section 6 are not built; until they are, the desks make them by hand (section 12).

**Checked end to end.** One insured stay was made through the API on PostgreSQL: a verified policy with a 10% co-pay, a
pre-auth approved in part, a bedside procedure and two admission kits on the insurer's non-payable list, an operation
under GA with its anaesthesia record and operation note signed, a transfer to the ICU, MRD coding verified by a second
officer, and a summary signed by the consultant. Both prints were rendered, the bill for both purposes, and compared with
the specimens (section 10). The blocks and their order match the specimens. The bill's lines and A to E equal the draft
final bill's to the rupee. Three differences were fixed:

- the bill counted a stay still going on as if it ended at the preview: 1 day and 1 ICU day over a room block with no
  bed day, where the summary said 0 and 0;
- a sum insured of 0 printed as "₹0.00";
- the operation's tariff code printed bare, where the specimen prints an ICD-10-PCS code.

Still different from the specimens, by design: the bed class prints the name of the bed's charge ("Bed charges — ICU
(per day)"); the band at the top of the summary prints the admission and discharge times the doctor signed, which should
equal the Stay block's, the ward's (C1); and a bedside procedure falls under "Other hospital expenses" (section 5).

**G15, the codes against the catalogues.** The insurance desk is refused a code the MRD's coding would refuse
(`InsuranceCodeCheck`), as a field error naming it, and nothing is saved. This applies to saving a pre-auth
(`diagnosisCodes`) and to raising a claim or changing its coding (`diagnosisCodes`, `procedureCodes`):

- a diagnosis must be in the hospital's ICD catalogue, in use and specific, and the first one not an asterisk code. A
  code the catalogue lacks is refused with the nearest WHO ICD-10 code it has: "L03.115 is not in the hospital's ICD
  catalogue. Did you mean L03.1 Cellulitis of other parts of limb?";
- a claim's procedure must be in use in the procedure catalogue, in any system the MRD keeps (ICD-10-PCS, or ICD-9-CM
  where added), or in the PM-JAY HBP master, from which a scheme's pre-auth is coded;
- each entry must start with its code. An entry ends at ";" or a line break, or at a comma followed by another code, as
  "Use these codes" writes them; a bullet or list number before it is not part of it.

Billing reads the catalogues through `IDiagnosisCatalogue` and `IProcedureCatalogue`, Platform contracts the Clinical
module implements. A code the record already carries is kept, so a pre-auth or claim saved before the check saves again
as it is; only a code it did not have is checked. On a claim, a code of its episode's verified coding is kept too, even
when the catalogue has withdrawn it since. So is an entry with no code that either text has, such as the rest of a
catalogue title cut at a ";" or line break of its own. So "Use these codes" always saves. By design the desk differs
from the MRD's coding in three ways: a kept code is not checked again (coding still refuses a kept category), a code
twice in a text is not refused, and the HBP master's procedures are taken.

Unit tests prove the reading and the rule, and integration tests refuse and accept each request. One of them saves "Use
these codes" where a catalogue title has a ";" of its own. One test codes each probe through the MRD's coding and saves
it at the desk, and both must take it or both refuse it naming the code. The diagnoses are a code in lower case, an
ICD-11 code, an asterisk code second and first, a code switched off, a category, the US `L03.115` and `K358` without its
dot. The procedures are one of ICD-10-PCS, one of ICD-9-CM, one switched off and one the catalogue lacks.
`insurance-claim-documents/codes-outside-the-catalogues.sql` is read-only. It lists the open pre-auths and claims still
carrying a code the desk could not type today, with the reason and the nearest WHO code, and a test runs it against the
database. Check C7 itself is not built: G15 makes the claim's codes ones the MRD can code, not the verified coding's
(section 12).

## 12. On the first real stays: what the TPA desk and MRD check by hand

**The TPA desk, before recording a provisional bill as sent:**

1. Room and ICU days (C2, C3). A bed day is on the bill only once the midnight census has posted it. Compare block 5
   with the ward's bed history and the summary's length of stay. A same-day move to the ICU shows no ICU day until the
   census point passes.
2. The procedure (C4). With an OT line on the bill, block 2's "Procedure" shows the coded procedure. "not recorded" means
   the MRD has not coded it: have it coded and verified first.
3. The diagnosis (C7). Block 2 prints the MRD's verified coding, else the pre-auth's diagnosis as typed. The desk can
   type only codes the MRD can code (G15), but nothing makes the claim's codes the verified coding's: use "Use these
   codes" once the MRD has verified it. A pre-auth or claim saved before G15 keeps its codes: before go-live, have
   `insurance-claim-documents/codes-outside-the-catalogues.sql` run (read-only) and correct what it lists.
4. Non-payables (C8). Block 7 lists what the insurer's rules exclude. A pharmacy or OT consumable on list I cannot be
   excluded on its own (G13): check those lines in block 6 by hand.
5. Discounts. A bill-level discount still awaiting approval is already in A (open question 8). Send after it is approved
   or refused, or say so in the covering note.
6. Heads. Bedside procedures print under "Other hospital expenses". If an insurer wants them elsewhere, section 5 is the
   one place to change.
7. The sum insured and the room eligibility. Enter the sum insured on the policy, else it prints "not recorded". The
   room-rent deduction is not estimated (G3): counsel the family from the approval letter.
8. Record only what was sent. Each record takes the next number and adds its PDF to the pre-auth's documents.

**The MRD, before the summary goes with a request for final authorisation:**

1. Code the stay and have a second officer verify it. The diagnosis and procedure codes on both prints are the verified
   coding; until then the summary says "pending with medical records" and the bill falls back to the pre-auth's.
2. The summary's admission and discharge times, as the doctor signed them in the band at the top, equal the Stay
   block's and the IP account's (C1).
3. Every operation in block J has its operation note signed, else its findings read "operation note not signed yet",
   and every implant its lot and serial number (C4, C5).
4. Blocks G, H, K, O and Q are not printed: send the examination at admission, the flagged results, the vitals at
   discharge, the maternity records and the reports from the file.
