# Tamil text for review (SRS PP-06)

**Status: needs review by a native Tamil speaker before go-live.** The Tamil below was written by the development team.
It has not yet been checked by a native speaker or by the hospital's clinical staff. Please check each line for meaning,
tone and the words your patients in Tamil Nadu use, mark the last column, and send corrections to the HC360 team.

This list covers the text the **server** writes for patients:

* the labels of the documents patients receive: bills, lab, radiology and heart test reports, discharge summaries, and
  the prescription. The prescription is always printed in English plus the patient's language (ERX-04): English and
  Tamil for a patient who reads Tamil, English and Hindi otherwise;
* the messages the patient portal shows when the server refuses something (a slot that was just taken, a wrong code,
  a payment that did not go through).

The portal's own screens are translated separately (with the same words for *report* and *appointment*), in `src/web/apps/portal/src/i18n/messages`.

What is never translated: medicine names, doses, test names and values, units, codes (UHID, SAC, ICD-10, GSTIN, NABH,
OTP, QR, PDF, UPI), numbers, dates and amounts, and anything a doctor or staff member typed. Words in `{braces}` are
filled in by HC360 (a doctor's name, a date, a number) and must stay as they are. A few legal titles keep their English
in brackets ("வரி விலைப்பட்டியல் (Tax invoice)") so the document can still be recognised for GST.

Where the text lives: `src/server/HyFib.HealthCare360.Platform/Localization/Resources/patient-texts-en.json` (English)
and `patient-texts-ta.json` (Tamil). A server message is matched on its English text, so a correction to the Tamil is
made in the Tamil file only. The tests check that every English text has a Tamil one with the same `{placeholders}`
(a server message may leave one out, as `message.problem.not_found_detail` does with an English record name, as in
Hindi), and that every Tamil text contains Tamil script (except `doc.bill.mode.upi`, which is "UPI" in every language).

The validators' own messages for an empty, too long or out-of-range field are in this list too (see *The validators' own
messages* below), worded without the field's English name.

Points we would most like checked:

* "நோயாளி" for *patient* throughout, and "மருத்துவர்" for *doctor* (rather than "டாக்டர்").
* "அறிக்கை" for *report* throughout, on the documents and in the portal (lab, radiology, heart test reports); patients often say "ரிப்போர்ட்".
  Please tell us which one your hospital prints.
* "சந்திப்பு" for an *appointment* and "முன்பதிவு" for *booking* one, in the server messages and the portal (some patients may know it better as "அப்பாயின்ட்மென்ட்").
* "குறியீடு" for the one-time *code* sent by SMS (some patients may say "OTP" or "கோடு").
* Bill terms: "வரி விலைப்பட்டியல்", "வழங்கல் பில்", "கட்டண அட்டவணை" (tariff), "இணைக் கட்டணம்" (co-pay),
  "முழுமையாக்கல்" (round off), "கணக்கிலிருந்து நீக்கியது (write-off)", "முன்பணத்திலிருந்து சரிசெய்யப்பட்டது"
  (advance adjusted), "தொண்டு" (charity), "நோயாளி / உடனிருப்பவர்" (patient / attendant).
* Report terms: "இயல்பு வரம்பு" (reference interval; "குறிப்பு வரம்பு" is the literal word), "முடிவுரை (இம்ப்ரெஷன்)",
  "கண்டறிதல்கள்" (findings), "தீவிரமான / தீவிரமாக" for *critical*, "குறிப்பு" for the *flag* column,
  "உணர்திறன் உள்ளது / இடைநிலை / எதிர்ப்புத் திறன் உள்ளது" (S / I / R).
* "பிரித்தறியப்பட்ட நுண்ணுயிரி" for *organism isolated* on culture reports: a neutral word (microorganism) chosen on
  purpose, because a culture can grow a fungus or a yeast as well as a bacterium; "பாக்டீரியா" would be wrong for
  those. Please confirm the word your microbiologists and patients use.
* "டிஸ்சார்ஜ்" for discharge, "டிஸ்சார்ஜ் சுருக்கம்" for *discharge summary*, "கன்சல்டன்ட் மருத்துவர்" for
  *consultant*, "செய்யப்பட்ட சிகிச்சை முறைகள்" for *procedures*, and "மீண்டும் வருகை (ஃபாலோ-அப்)" for *follow-up*.
* "சுயமாக" for *Self* (in "Referred by: Self") and "பரிசோதனைக்கு எழுதப்பட்டது" for *Ordered* on reports.
* "ரேடியாலஜி அறிக்கை" and "இதய பரிசோதனை அறிக்கை" as report titles, and "அக்செஷன் எண்" for *accession no.*
* The replies to a save sent twice (rows 156 to 166) use "சேமிக்கப்பட்டது" for *saved* and "கோரிக்கை" for *request*, as
  the other messages do. Patients see rows 159 to 166 after a weak connection; rows 156 to 158 name the Idempotency-Key
  and reach a patient only if the app itself goes wrong.
* Food ordered from the QR code at a bed (rows 206 to 218), read by the patient's family on their own phone: "ஆர்டர்"
  for an *order* (patients say it this way more often than "உணவுக் கோரிக்கை"), "சிற்றுண்டிச்சாலை" for the *canteen*
  (as in row 192; some may say "கேன்டீன்"), "சமையலறை" for the *kitchen* and "செவிலியர் நிலையம்" for the *nurses'
  station*. The item names in `{item}` stay as the canteen typed them.

## Document labels (bills, prescriptions, reports, discharge summaries)

| # | Key | English | Tamil | OK? |
|---|---|---|---|---|
| 1 | `doc.patient` | Patient | நோயாளி | |
| 2 | `doc.age_sex` | Age / sex | வயது / பாலினம் | |
| 3 | `doc.date` | Date | தேதி | |
| 4 | `doc.page_of` | Page {page} of {pages} | பக்கம் {page} / {pages} | |
| 5 | `doc.phone` | Phone {phone} | தொலைபேசி {phone} | |
| 6 | `doc.nabh_accreditation` | NABH accreditation {number} | NABH அங்கீகாரம் {number} | |
| 7 | `doc.registration_number` | Reg. no. {number} | பதிவு எண் {number} | |
| 8 | `doc.self` | Self | சுயமாக | |
| 9 | `doc.referred_by` | Referred by | பரிந்துரைத்தவர் | |
| 10 | `doc.ordered` | Ordered | பரிசோதனைக்கு எழுதப்பட்டது | |
| 11 | `doc.reported` | Reported | அறிக்கை வழங்கப்பட்டது | |
| 12 | `doc.not_signed` | Not signed | கையொப்பமிடப்படவில்லை | |
| 13 | `doc.report_number` | Report no. | அறிக்கை எண் | |
| 14 | `doc.report_revision` | {number} (revision {revision}) | {number} (திருத்தம் {revision}) | |
| 15 | `doc.accession_number` | Accession no. | அக்செஷன் எண் | |
| 16 | `doc.verify.report` | Scan to verify this report | இந்த அறிக்கையைச் சரிபார்க்க ஸ்கேன் செய்யுங்கள் | |
| 17 | `doc.verify.code` | Verification code {code} | சரிபார்ப்புக் குறியீடு {code} | |
| 18 | `doc.verify.code_label` | Verification code | சரிபார்ப்புக் குறியீடு | |
| 19 | `doc.verify.qr_alt` | QR code to verify this document | இந்த ஆவணத்தைச் சரிபார்க்க QR குறியீடு | |
| 20 | `doc.report.end` | — End of report — | — அறிக்கை முடிவு — | |
| 21 | `doc.report.signed_not_released` | Signed, not yet released | கையொப்பமிடப்பட்டது, இன்னும் வெளியிடப்படவில்லை | |
| 22 | `doc.report.critical_note` | Critical finding: communicated to the treating doctor. | தீவிரமான கண்டறிதல்: சிகிச்சை அளிக்கும் மருத்துவருக்குத் தெரிவிக்கப்பட்டது. | |
| 23 | `doc.bill.tax_invoice` | Tax invoice | வரி விலைப்பட்டியல் (Tax invoice) | |
| 24 | `doc.bill.bill_of_supply` | Bill of supply | வழங்கல் பில் (Bill of supply) | |
| 25 | `doc.bill.estimate` | Estimate (draft bill) | மதிப்பீடு (வரைவு பில்) | |
| 26 | `doc.bill.ip_bill` | IP bill | உள்நோயாளி (IP) பில் | |
| 27 | `doc.bill.ip_final_bill` | IP final bill | உள்நோயாளி (IP) இறுதி பில் | |
| 28 | `doc.bill.stamp_cancelled` | CANCELLED | ரத்து செய்யப்பட்டது | |
| 29 | `doc.bill.stamp_draft` | DRAFT | வரைவு | |
| 30 | `doc.bill.computer_generated` | This is a computer-generated {title}. | இது கணினியால் உருவாக்கப்பட்ட {title} ஆகும். | |
| 31 | `doc.bill.footer_number` | Bill {number} | பில் {number} | |
| 32 | `doc.bill.number` | Bill no. | பில் எண் | |
| 33 | `doc.bill.draft` | Draft | வரைவு | |
| 34 | `doc.bill.registration` | Registration {number} | பதிவு {number} | |
| 35 | `doc.bill.status` | Status | நிலை | |
| 36 | `doc.bill.status.draft` | Draft | வரைவு | |
| 37 | `doc.bill.status.unpaid` | Unpaid | செலுத்தப்படவில்லை | |
| 38 | `doc.bill.status.partly_paid` | Partly paid | பகுதியளவு செலுத்தப்பட்டது | |
| 39 | `doc.bill.status.paid` | Paid | செலுத்தப்பட்டது | |
| 40 | `doc.bill.status.cancelled` | Cancelled | ரத்து செய்யப்பட்டது | |
| 41 | `doc.bill.status.refunded` | Cancelled, refunded | ரத்து செய்யப்பட்டது, பணம் திருப்பித் தரப்பட்டது | |
| 42 | `doc.bill.payer` | Payer | செலுத்துபவர் | |
| 43 | `doc.bill.payer.self` | Self pay | சுயமாகச் செலுத்துதல் | |
| 44 | `doc.bill.payer.insurance` | Insurance | காப்பீடு | |
| 45 | `doc.bill.payer.corporate` | Corporate | கார்ப்பரேட் | |
| 46 | `doc.bill.payer.government_scheme` | Government scheme | அரசுத் திட்டம் | |
| 47 | `doc.bill.payer.staff` | Staff | ஊழியர் | |
| 48 | `doc.bill.payer.charity` | Charity | தொண்டு | |
| 49 | `doc.bill.tariff` | Tariff | கட்டண அட்டவணை | |
| 50 | `doc.bill.package` | Package | பேக்கேஜ் | |
| 51 | `doc.bill.co_pay` | Co-pay | இணைக் கட்டணம் (Co-pay) | |
| 52 | `doc.bill.cancelled` | Cancelled | ரத்து செய்யப்பட்டது | |
| 53 | `doc.bill.cancelled_on` | on {at} | {at} அன்று | |
| 54 | `doc.bill.service` | Service | சேவை | |
| 55 | `doc.bill.qty` | Qty | அளவு | |
| 56 | `doc.bill.rate` | Rate | விலை | |
| 57 | `doc.bill.amount` | Amount | தொகை | |
| 58 | `doc.bill.discount` | Discount | தள்ளுபடி | |
| 59 | `doc.bill.taxable` | Taxable | வரிக்குட்பட்டது | |
| 60 | `doc.bill.net` | Net | நிகரம் | |
| 61 | `doc.bill.return` | Return | திருப்பியளிப்பு | |
| 62 | `doc.bill.exempt` | Exempt | வரிவிலக்கு | |
| 63 | `doc.bill.gross_amount` | Gross amount | மொத்தத் தொகை | |
| 64 | `doc.bill.less_package` | Less: covered by package | கழிவு: பேக்கேஜில் அடங்கியது | |
| 65 | `doc.bill.less_tariff` | Less: tariff concession | கழிவு: கட்டணச் சலுகை | |
| 66 | `doc.bill.less_discount` | Less: discount | கழிவு: தள்ளுபடி | |
| 67 | `doc.bill.less_discount_reason` | Less: discount ({reason}) | கழிவு: தள்ளுபடி ({reason}) | |
| 68 | `doc.bill.taxable_value` | Taxable value | வரிக்குட்பட்ட மதிப்பு | |
| 69 | `doc.bill.round_off` | Round off | முழுமையாக்கல் (Round off) | |
| 70 | `doc.bill.net_amount` | Net amount | நிகரத் தொகை | |
| 71 | `doc.bill.payable_by` | Payable by {payer} | {payer} செலுத்த வேண்டியது | |
| 72 | `doc.bill.insurer` | insurer | காப்பீட்டு நிறுவனம் | |
| 73 | `doc.bill.payable_by_patient` | Payable by patient | நோயாளி செலுத்த வேண்டியது | |
| 74 | `doc.bill.payable_by_patient_words` | Payable by patient: {words} | நோயாளி செலுத்த வேண்டியது (எழுத்தில்): {words} | |
| 75 | `doc.bill.credit_notes` | Credit notes / write-off | கிரெடிட் நோட் / கணக்கிலிருந்து நீக்கியது (write-off) | |
| 76 | `doc.bill.paid` | Paid | செலுத்தப்பட்டது | |
| 77 | `doc.bill.refunded` | Refunded | திருப்பித் தரப்பட்டது | |
| 78 | `doc.bill.refundable` | Refundable to patient | நோயாளிக்குத் திருப்பித் தர வேண்டியது | |
| 79 | `doc.bill.balance_due` | Balance due | செலுத்த வேண்டிய மீதித் தொகை | |
| 80 | `doc.bill.gst_summary` | GST summary | GST சுருக்கம் | |
| 81 | `doc.bill.cgst_rate` | CGST rate | CGST விகிதம் | |
| 82 | `doc.bill.sgst_rate` | SGST rate | SGST விகிதம் | |
| 83 | `doc.bill.payments_received` | Payments received | பெறப்பட்ட தொகைகள் | |
| 84 | `doc.bill.receipt` | Receipt | ரசீது | |
| 85 | `doc.bill.mode` | Mode | செலுத்தும் முறை | |
| 86 | `doc.bill.mode.cash` | Cash | ரொக்கம் | |
| 87 | `doc.bill.mode.card` | Card | கார்டு | |
| 88 | `doc.bill.mode.upi` | UPI | UPI | |
| 89 | `doc.bill.mode.bank_transfer` | Bank transfer | வங்கிப் பரிமாற்றம் | |
| 90 | `doc.bill.mode.cheque` | Cheque | காசோலை | |
| 91 | `doc.bill.mode.online` | Online payment | ஆன்லைன் கட்டணம் | |
| 92 | `doc.bill.mode.insurance` | Insurance settlement | காப்பீட்டுத் தொகை (செட்டில்மென்ட்) | |
| 93 | `doc.bill.mode.wallet` | Wallet | வாலெட் | |
| 94 | `doc.bill.mode.advance` | Advance adjusted | முன்பணத்திலிருந்து சரிசெய்யப்பட்டது | |
| 96 | `doc.bill.sign_authorised` | Authorised signatory | அங்கீகரிக்கப்பட்ட கையொப்பதாரர் | |
| 97 | `doc.clinical.facility_registration` | Reg. {number} | பதிவு {number} | |
| 98 | `doc.clinical.doctor_registration` | Reg. No. {number} | பதிவு எண் {number} | |
| 99 | `doc.clinical.doctor_registration_council` | Reg. No. {number} ({council}) | பதிவு எண் {number} ({council}) | |
| 100 | `doc.clinical.known_allergies` | Known allergies | அறியப்பட்ட ஒவ்வாமைகள் | |
| 101 | `doc.clinical.none_recorded` | none recorded | எதுவும் பதிவு செய்யப்படவில்லை | |
| 102 | `doc.clinical.diagnosis` | Diagnosis | நோயறிதல் | |
| 103 | `doc.clinical.advice` | Advice | அறிவுரை | |
| 104 | `doc.clinical.follow_up` | Follow-up | மீண்டும் வருகை (ஃபாலோ-அப்) | |
| 105 | `doc.clinical.review_on` | Review on {date}. | {date} அன்று மீண்டும் பரிசோதனைக்கு வாருங்கள். | |
| 106 | `doc.clinical.signature_of` | Signature of {name} | {name} அவர்களின் கையொப்பம் | |
| 107 | `doc.rx.medicine` | Medicine | மருந்து | |
| 108 | `doc.rx.dose_directions` | Dose and directions | அளவும் உட்கொள்ளும் முறையும் | |
| 109 | `doc.rx.duration` | Duration | கால அளவு | |
| 110 | `doc.rx.quantity` | Qty | எண்ணிக்கை | |
| 111 | `doc.rx.once` | Once | ஒரு முறை | |
| 112 | `doc.rx.one_day` | 1 day | 1 நாள் | |
| 113 | `doc.rx.days` | {count} days | {count} நாட்கள் | |
| 114 | `doc.rx.weeks` | {count} weeks | {count} வாரங்கள் | |
| 115 | `doc.rx.refills_allowed` | Refills allowed: {count} | மீண்டும் மருந்து பெற அனுமதி: {count} | |
| 116 | `doc.rx.signed_on` | Signed electronically on {at} | {at} அன்று மின்னணு முறையில் கையொப்பமிடப்பட்டது | |
| 117 | `doc.rx.dsc_signed_by` | Digitally signed by {signer} — certificate {serial}, {at} | {signer} அவர்களால் டிஜிட்டல் கையொப்பமிடப்பட்டது — சான்றிதழ் {serial}, {at} | |
| 118 | `doc.rx.scan_to_verify` | Scan to verify this prescription | இந்த மருந்துச் சீட்டைச் சரிபார்க்க ஸ்கேன் செய்யுங்கள் | |
| 119 | `doc.rx.qr_alt` | QR code to verify this prescription | இந்த மருந்துச் சீட்டைச் சரிபார்க்க QR குறியீடு | |
| 120 | `doc.rx.cancelled` | CANCELLED — do not dispense | ரத்து செய்யப்பட்டது — மருந்து வழங்க வேண்டாம் | |
| 121 | `doc.rx.draft` | DRAFT — not valid for dispensing | வரைவு — மருந்து வழங்கச் செல்லாது | |
| 122 | `doc.discharge.title` | Discharge summary | டிஸ்சார்ஜ் சுருக்கம் | |
| 123 | `doc.discharge.document_title` | Discharge summary {uhid} | டிஸ்சார்ஜ் சுருக்கம் {uhid} | |
| 124 | `doc.discharge.discharged_on` | Discharged {date} | {date} அன்று டிஸ்சார்ஜ் செய்யப்பட்டது | |
| 125 | `doc.discharge.draft` | DRAFT — not signed | வரைவு — கையொப்பமிடப்படவில்லை | |
| 126 | `doc.discharge.signed` | Signed {at} | கையொப்பமிடப்பட்டது {at} | |
| 127 | `doc.discharge.amended` |  · amended {at} ({reason}) |  · திருத்தப்பட்டது {at} ({reason}) | |
| 128 | `doc.discharge.stay` | Admitted / discharged | அனுமதி / டிஸ்சார்ஜ் | |
| 129 | `doc.discharge.presenting_complaints` | Presenting complaints | வந்தபோது இருந்த அறிகுறிகள் | |
| 130 | `doc.discharge.course` | Course in hospital | மருத்துவமனையில் சிகிச்சை விவரம் | |
| 131 | `doc.discharge.procedures` | Procedures | செய்யப்பட்ட சிகிச்சை முறைகள் | |
| 132 | `doc.discharge.investigations` | Investigations | பரிசோதனைகள் | |
| 133 | `doc.discharge.condition` | Condition at discharge | டிஸ்சார்ஜின்போது உடல்நிலை | |
| 134 | `doc.discharge.medicines` | Medicines on discharge | டிஸ்சார்ஜின்போது பரிந்துரைக்கப்பட்ட மருந்துகள் | |
| 135 | `doc.discharge.emergency` | In an emergency, come to the hospital casualty or call the hospital. | அவசர நிலையில், மருத்துவமனையின் அவசர சிகிச்சைப் பிரிவுக்கு வாருங்கள் அல்லது மருத்துவமனையை அழையுங்கள். | |
| 136 | `doc.discharge.consultant` | Consultant | கன்சல்டன்ட் மருத்துவர் | |
| 137 | `doc.lab.title` | Laboratory report | ஆய்வக அறிக்கை | |
| 138 | `doc.lab.document_title` | Lab report {number} | ஆய்வக அறிக்கை {number} | |
| 139 | `doc.lab.preliminary` | Preliminary copy for the laboratory: not released | ஆய்வகத்திற்கான முதற்கட்ட நகல்: வெளியிடப்படவில்லை | |
| 140 | `doc.lab.collected` | Collected | மாதிரி சேகரிக்கப்பட்டது | |
| 141 | `doc.lab.received` | Received | பெறப்பட்டது | |
| 142 | `doc.lab.released` | Released | வெளியிடப்பட்டது | |
| 143 | `doc.lab.not_released` | Not released | வெளியிடப்படவில்லை | |
| 144 | `doc.lab.amendments` | Amendments | திருத்தங்கள் | |
| 145 | `doc.lab.revision` | Revision | திருத்தம் | |
| 146 | `doc.lab.when` | When | எப்போது | |
| 147 | `doc.lab.by` | By | யாரால் | |
| 148 | `doc.lab.reason_changes` | Reason and changes | காரணமும் மாற்றங்களும் | |
| 149 | `doc.lab.note.partial` | Partial report: some tests are still in progress and will follow in an updated report. | பகுதி அறிக்கை: சில பரிசோதனைகள் இன்னும் நடைபெற்று வருகின்றன; அவற்றின் முடிவுகள் புதுப்பிக்கப்பட்ட அறிக்கையில் வழங்கப்படும். | |
| 150 | `doc.lab.note.auto_validated` | * Verified automatically under the laboratory auto-validation rules (in range, QC accepted, delta check passed). | * ஆய்வகத்தின் தானியங்கு சரிபார்ப்பு விதிகளின்படி தானாகச் சரிபார்க்கப்பட்டது (வரம்பிற்குள் உள்ளது, QC ஏற்கப்பட்டது, டெல்டா சோதனை வெற்றி). | |
| 151 | `doc.lab.note.amended` | This report was amended after release. The amendments and their reasons are listed above. | இந்த அறிக்கை வெளியிடப்பட்ட பிறகு திருத்தப்பட்டது. திருத்தங்களும் அவற்றின் காரணங்களும் மேலே கொடுக்கப்பட்டுள்ளன. | |
| 152 | `doc.lab.method` | Method: {method} | முறை: {method} | |
| 153 | `doc.lab.tested_at` | Tested at {lab} | பரிசோதிக்கப்பட்ட இடம்: {lab} | |
| 154 | `doc.lab.verified_not_released` | (verified, not yet released) | (சரிபார்க்கப்பட்டது, இன்னும் வெளியிடப்படவில்லை) | |
| 155 | `doc.lab.in_progress` | (in progress) | (நடைபெறுகிறது) | |
| 156 | `doc.lab.investigation` | Investigation | பரிசோதனை | |
| 157 | `doc.lab.result` | Result | முடிவு | |
| 158 | `doc.lab.flag` | Flag | குறிப்பு | |
| 159 | `doc.lab.unit` | Unit | அலகு | |
| 160 | `doc.lab.reference_interval` | Reference interval | இயல்பு வரம்பு | |
| 161 | `doc.lab.interpretation` | Interpretation | விளக்கம் | |
| 162 | `doc.lab.awaited` | Awaited | எதிர்பார்க்கப்படுகிறது | |
| 163 | `doc.lab.not_verified` | (not verified) | (சரிபார்க்கப்படவில்லை) | |
| 164 | `doc.lab.organism` | Organism isolated | பிரித்தறியப்பட்ட நுண்ணுயிரி | |
| 165 | `doc.lab.colony_count` | Colony count {count} | காலனி எண்ணிக்கை {count} | |
| 166 | `doc.lab.antibiotic` | Antibiotic | ஆன்டிபயாடிக் | |
| 167 | `doc.lab.sensitive` | Sensitive (S) | உணர்திறன் உள்ளது (S) | |
| 168 | `doc.lab.intermediate` | Intermediate (I) | இடைநிலை (I) | |
| 169 | `doc.lab.resistant` | Resistant (R) | எதிர்ப்புத் திறன் உள்ளது (R) | |
| 170 | `doc.lab.flag.low` | Low | குறைவு | |
| 171 | `doc.lab.flag.high` | High | அதிகம் | |
| 172 | `doc.lab.flag.critically_low` | Critically low | தீவிரமாகக் குறைவு | |
| 173 | `doc.lab.flag.critically_high` | Critically high | தீவிரமாக அதிகம் | |
| 174 | `doc.lab.flag.abnormal` | Abnormal | இயல்புக்கு மாறானது | |
| 175 | `doc.lab.flag.critical` | Critical | தீவிரம் | |
| 176 | `doc.radiology.title` | Radiology report | ரேடியாலஜி அறிக்கை | |
| 177 | `doc.radiology.document_title` | Radiology report {number} | ரேடியாலஜி அறிக்கை {number} | |
| 178 | `doc.radiology.note` | This report is a professional opinion and should be correlated clinically. | இந்த அறிக்கை ஒரு நிபுணரின் கருத்து மட்டுமே; இதை நோயாளியின் மருத்துவ நிலையுடன் ஒப்பிட்டுப் பார்க்க வேண்டும். | |
| 179 | `doc.radiology.draft` | Draft: not signed by the radiologist | வரைவு: ரேடியாலஜிஸ்ட் இன்னும் கையொப்பமிடவில்லை | |
| 180 | `doc.radiology.scanned` | Scanned | ஸ்கேன் செய்யப்பட்டது | |
| 181 | `doc.radiology.clinical_history` | Clinical history | மருத்துவ வரலாறு | |
| 182 | `doc.radiology.technique` | Technique | ஸ்கேன் முறை | |
| 183 | `doc.radiology.comparison` | Comparison | ஒப்பீடு | |
| 184 | `doc.radiology.findings` | Findings | கண்டறிதல்கள் | |
| 185 | `doc.radiology.impression` | Impression | முடிவுரை (இம்ப்ரெஷன்) | |
| 186 | `doc.radiology.addenda` | Addenda | கூடுதல் குறிப்புகள் | |
| 187 | `doc.radiology.critical_finding` | critical finding | தீவிரமான கண்டறிதல் | |
| 188 | `doc.cardiology.document_title` | Cardiology report {number} | இதய பரிசோதனை அறிக்கை {number} | |
| 189 | `doc.cardiology.title.ecg` | ECG report | ECG அறிக்கை | |
| 190 | `doc.cardiology.title.echo` | Echo report | எக்கோ அறிக்கை | |
| 191 | `doc.cardiology.title.tmt` | TMT report | TMT அறிக்கை | |
| 192 | `doc.cardiology.title.holter` | Holter report | ஹோல்டர் அறிக்கை | |
| 193 | `doc.cardiology.title.abpm` | ABPM report | ABPM அறிக்கை | |
| 194 | `doc.cardiology.title.other` | Cardiology report | இதய பரிசோதனை அறிக்கை | |
| 195 | `doc.cardiology.recorded` | Recorded | பதிவு செய்யப்பட்டது | |
| 196 | `doc.cardiology.draft` | Draft: not signed by the cardiologist | வரைவு: இதய நிபுணர் இன்னும் கையொப்பமிடவில்லை | |
| 197 | `doc.cardiology.conclusion` | Conclusion | முடிவு | |
| 198 | `doc.cardiology.recommendations` | Recommendations | பரிந்துரைகள் | |
| 199 | `doc.cardiology.one_recording` | 1 device recording is stored with this report. | இந்த அறிக்கையுடன் கருவியின் 1 பதிவு சேமிக்கப்பட்டுள்ளது. | |
| 200 | `doc.cardiology.recordings` | {count} device recordings are stored with this report. | இந்த அறிக்கையுடன் கருவியின் {count} பதிவுகள் சேமிக்கப்பட்டுள்ளன. | |
| 201 | `doc.bill.einvoice_pending` | E-invoice pending: this is not yet a valid tax invoice for the buyer (GST rule 48(5)). | மின்-விலைப்பட்டியல் நிலுவையில் உள்ளது: இது இன்னும் வாங்குபவருக்குச் செல்லுபடியாகும் வரி விலைப்பட்டியல் அல்ல (GST விதி 48(5)). | |
| 202 | `doc.bill.einvoice_irn_cancelled` | IRN cancelled: this is not a valid tax invoice for the buyer (GST rule 48(5)). | IRN ரத்து செய்யப்பட்டது: இது வாங்குபவருக்குச் செல்லுபடியாகும் வரி விலைப்பட்டியல் அல்ல (GST விதி 48(5)). | |

## Server messages shown on the patient portal

| # | Key | English | Tamil | OK? |
|---|---|---|---|---|
| 1 | `message.problem.validation` | Please correct the highlighted fields. | தயவுசெய்து குறிக்கப்பட்ட விவரங்களைச் சரிசெய்யுங்கள். | |
| 2 | `message.problem.not_found` | Not found | கிடைக்கவில்லை | |
| 3 | `message.problem.conflict` | Conflict | இந்தக் கோரிக்கையை முடிக்க முடியவில்லை | |
| 4 | `message.problem.not_allowed` | Not allowed | அனுமதி இல்லை | |
| 5 | `message.problem.sign_in_required` | Sign-in required | உள்நுழைவு தேவை | |
| 6 | `message.problem.cannot_complete` | Cannot complete this action | இந்தச் செயலை முடிக்க முடியவில்லை | |
| 7 | `message.problem.unexpected` | Unexpected error | எதிர்பாராத பிழை | |
| 8 | `message.problem.something_went_wrong` | Something went wrong | ஏதோ தவறு நடந்துவிட்டது | |
| 9 | `message.problem.server_error` | The server could not complete the request. Quote the reference ID if you contact support. | சர்வரால் இந்தக் கோரிக்கையை முடிக்க முடியவில்லை. உதவிக்குத் தொடர்பு கொள்ளும்போது குறிப்பு எண்ணை (reference ID) தெரிவியுங்கள். | |
| 10 | `message.problem.bad_request` | Bad request | தவறான கோரிக்கை | |
| 11 | `message.problem.body_required` | A request body is required. | கோரிக்கையில் விவரங்கள் இருக்க வேண்டும். | |
| 12 | `message.problem.concurrency` | This record was changed by someone else. Reload it and try again. | இந்தப் பதிவை வேறொருவர் மாற்றியுள்ளார். பக்கத்தை மீண்டும் திறந்து, மறுபடி முயற்சி செய்யுங்கள். | |
| 13 | `message.problem.duplicate` | A record with the same unique value already exists. | இதே தனித்துவமான மதிப்புடன் ஒரு பதிவு ஏற்கனவே உள்ளது. | |
| 14 | `message.problem.reference` | This record is linked to other records and cannot be changed this way. | இந்தப் பதிவு மற்ற பதிவுகளுடன் இணைக்கப்பட்டுள்ளதால், இதை இவ்வாறு மாற்ற முடியாது. | |
| 15 | `message.problem.not_found_detail` | {entity} was not found. | நீங்கள் கேட்ட தகவல் கிடைக்கவில்லை. | |
| 16 | `message.request.check_failed` | We could not complete this request. Please try again. | இந்தக் கோரிக்கையை எங்களால் முடிக்க முடியவில்லை. தயவுசெய்து மீண்டும் முயற்சி செய்யுங்கள். | |
| 17 | `message.pdf.title` | The PDF could not be made | PDF-ஐ உருவாக்க முடியவில்லை | |
| 18 | `message.pdf.failed` | The PDF could not be made. | PDF-ஐ உருவாக்க முடியவில்லை. | |
| 19 | `message.pdf.not_set_up` | PDF generation is not set up on this server. | இந்த சர்வரில் PDF உருவாக்கும் வசதி அமைக்கப்படவில்லை. | |
| 20 | `message.pdf.too_long` | Making the PDF took too long. | PDF-ஐ உருவாக்க அதிக நேரம் ஆனது. | |
| 21 | `message.auth.otp_throttled` | Too many codes requested for this number. Please wait a few minutes. | இந்த எண்ணுக்கு அதிகமான குறியீடுகள் கோரப்பட்டுள்ளன. தயவுசெய்து சில நிமிடங்கள் காத்திருங்கள். | |
| 22 | `message.auth.inactive` | This portal account is disabled. Please contact the hospital. | இந்தப் போர்ட்டல் கணக்கு முடக்கப்பட்டுள்ளது. தயவுசெய்து மருத்துவமனையைத் தொடர்பு கொள்ளுங்கள். | |
| 23 | `message.auth.code_incorrect_or_expired` | The code is incorrect or has expired. | குறியீடு தவறானது அல்லது காலாவதியாகிவிட்டது. | |
| 24 | `message.auth.code_incorrect` | The code is incorrect. | குறியீடு தவறானது. | |
| 25 | `message.auth.code_incorrect_check_time` | The code is incorrect. Check the time on your phone and try again. | குறியீடு தவறானது. உங்கள் போனில் உள்ள நேரத்தைச் சரிபார்த்து மீண்டும் முயற்சி செய்யுங்கள். | |
| 26 | `message.appointment.already_paid` | This appointment is already paid. | இந்தச் சந்திப்புக்கு ஏற்கனவே பணம் செலுத்தப்பட்டுவிட்டது. | |
| 27 | `message.appointment.duplicate_day` | {patient} already has an appointment with {doctor} on this day. | {patient} அவர்களுக்கு இந்த நாளில் {doctor} அவர்களிடம் ஏற்கனவே ஒரு சந்திப்பு உள்ளது. | |
| 28 | `message.appointment.not_open_payment` | Only upcoming appointments can be paid online. | வரவிருக்கும் சந்திப்புகளுக்கு மட்டுமே ஆன்லைனில் பணம் செலுத்த முடியும். | |
| 29 | `message.appointment.not_open_reschedule` | Only booked or confirmed appointments can be rescheduled. | முன்பதிவு செய்யப்பட்ட அல்லது உறுதிசெய்யப்பட்ட சந்திப்புகளின் நேரத்தை மட்டுமே மாற்ற முடியும். | |
| 30 | `message.appointment.online_unavailable` | {doctor} is not available for online booking. Please call the hospital. | {doctor} அவர்களிடம் ஆன்லைனில் முன்பதிவு செய்ய முடியாது. தயவுசெய்து மருத்துவமனையை அழையுங்கள். | |
| 31 | `message.appointment.past` | This time has already passed. Choose a later slot. | இந்த நேரம் ஏற்கனவே கடந்துவிட்டது. பிந்தைய நேரத்தைத் தேர்ந்தெடுங்கள். | |
| 32 | `message.appointment.same_slot` | Choose a different time to reschedule. | நேரத்தை மாற்ற, வேறொரு நேரத்தைத் தேர்ந்தெடுங்கள். | |
| 33 | `message.appointment.slot_full` | This slot has just been booked. Choose another slot. | இந்த நேரம் இப்போதுதான் முன்பதிவு செய்யப்பட்டுவிட்டது. வேறொரு நேரத்தைத் தேர்ந்தெடுங்கள். | |
| 34 | `message.appointment.slot_unavailable` | This time is not available for booking. | இந்த நேரம் முன்பதிவுக்குக் கிடைக்கவில்லை. | |
| 35 | `message.appointment.telehealth_unavailable` | This doctor does not offer video consultations. | இந்த மருத்துவர் வீடியோ ஆலோசனை வழங்குவதில்லை. | |
| 36 | `message.appointment.telehealth_unavailable_named` | {doctor} does not offer video consultations. | {doctor} வீடியோ ஆலோசனை வழங்குவதில்லை. | |
| 37 | `message.appointment.choose_patient` | Choose who the appointment is for. | சந்திப்பு யாருக்கு என்பதைத் தேர்ந்தெடுங்கள். | |
| 38 | `message.appointment.choose_doctor` | Choose a doctor. | ஒரு மருத்துவரைத் தேர்ந்தெடுங்கள். | |
| 39 | `message.appointment.choose_slot` | Choose a time slot. | ஒரு நேரத்தைத் தேர்ந்தெடுங்கள். | |
| 40 | `message.appointment.choose_new_slot` | Choose the new time slot. | புதிய நேரத்தைத் தேர்ந்தெடுங்கள். | |
| 41 | `message.patient.inactive_booking` | Appointments cannot be booked for inactive or deceased patients. | செயலில் இல்லாத அல்லது காலமான நோயாளிகளுக்கு முன்பதிவு செய்ய முடியாது. | |
| 42 | `message.patient.inactive` | This patient record is not active. | இந்த நோயாளிப் பதிவு செயலில் இல்லை. | |
| 43 | `message.patient.merged_booking` | This record was merged into another UHID. Book with the surviving record. | இந்தப் பதிவு வேறொரு UHID உடன் இணைக்கப்பட்டுவிட்டது. தற்போது பயன்பாட்டில் உள்ள பதிவைக் கொண்டு முன்பதிவு செய்யுங்கள். | |
| 44 | `message.waitlist.duplicate` | This patient is already on the waitlist for this doctor. | இந்த நோயாளி ஏற்கனவே இந்த மருத்துவருக்கான காத்திருப்புப் பட்டியலில் உள்ளார். | |
| 45 | `message.waitlist.no_schedule` | {doctor} has no OPD sessions to wait for. | {doctor} அவர்களுக்குக் காத்திருக்கக்கூடிய OPD நேரங்கள் எதுவும் இல்லை. | |
| 46 | `message.waitlist.dates` | The last date must be on or after the first date. | கடைசித் தேதி முதல் தேதியாகவோ அதற்குப் பிறகோ இருக்க வேண்டும். | |
| 47 | `message.payment.gateway_not_configured` | No payment gateway is configured. | பணம் செலுத்தும் கேட்வே எதுவும் அமைக்கப்படவில்லை. | |
| 48 | `message.payment.gateway_unavailable` | The payment gateway could not be reached. Try again shortly. | பணம் செலுத்தும் கேட்வேயை அணுக முடியவில்லை. சிறிது நேரத்தில் மீண்டும் முயற்சி செய்யுங்கள். | |
| 49 | `message.payment.in_progress` | A payment for this appointment is still being processed. Check its status again in a few minutes. | இந்தச் சந்திப்புக்கான பணம் செலுத்துதல் இன்னும் செயலாக்கத்தில் உள்ளது. சில நிமிடங்களில் அதன் நிலையை மீண்டும் சரிபாருங்கள். | |
| 50 | `message.payment.invalid_signature` | The payment could not be verified. If money was deducted, it will be refunded automatically. | பணம் செலுத்தியதைச் சரிபார்க்க முடியவில்லை. உங்கள் கணக்கிலிருந்து பணம் கழிக்கப்பட்டிருந்தால், அது தானாகவே திருப்பித் தரப்படும். | |
| 51 | `message.payment.not_captured` | The payment has not been completed. Please try again or pay at the hospital. | பணம் செலுத்துதல் முழுமையடையவில்லை. தயவுசெய்து மீண்டும் முயற்சி செய்யுங்கள் அல்லது மருத்துவமனையில் பணம் செலுத்துங்கள். | |
| 52 | `message.payment.not_started` | No online payment was started for this appointment. | இந்தச் சந்திப்புக்கு ஆன்லைன் பணம் செலுத்துதல் எதுவும் தொடங்கப்படவில்லை. | |
| 53 | `message.payment.order_mismatch` | This payment does not belong to this appointment. | இந்தப் பணம் செலுத்துதல் இந்தச் சந்திப்புக்கு உரியது அல்ல. | |
| 54 | `message.payment.unavailable` | Online payment is not available right now. Please pay at the hospital. | ஆன்லைனில் பணம் செலுத்தும் வசதி இப்போது கிடைக்கவில்லை. தயவுசெய்து மருத்துவமனையில் பணம் செலுத்துங்கள். | |
| 55 | `message.payment.amount` | Enter an amount greater than zero. | பூஜ்ஜியத்தை விட அதிகமான தொகையை உள்ளிடுங்கள். | |
| 56 | `message.portal.account_required` | Sign in to the patient portal first. | முதலில் நோயாளி போர்ட்டலில் உள்நுழையுங்கள். | |
| 57 | `message.portal.patient_denied` | This record is not linked to your mobile number. | இந்தப் பதிவு உங்கள் மொபைல் எண்ணுடன் இணைக்கப்படவில்லை. | |
| 58 | `message.portal.whatsapp_not_holder` | WhatsApp messages can be switched on or off only by signing in with the patient's own mobile number. | நோயாளியின் சொந்த மொபைல் எண் மூலம் உள்நுழைந்தால் மட்டுமே WhatsApp செய்திகளை இயக்கவோ நிறுத்தவோ முடியும். | |
| 59 | `message.portal.family_already_linked` | This family member is already in your family. | இந்தக் குடும்ப உறுப்பினர் ஏற்கனவே உங்கள் குடும்பத்தில் உள்ளார். | |
| 60 | `message.portal.family_already_sees` | This mobile number can already see the record. | இந்த மொபைல் எண் மூலம் ஏற்கனவே இந்தப் பதிவைப் பார்க்க முடியும். | |
| 61 | `message.portal.family_code_expired` | This code can no longer be used. Ask for a new one. | இந்தக் குறியீட்டை இனி பயன்படுத்த முடியாது. புதிய குறியீட்டைக் கேளுங்கள். | |
| 62 | `message.portal.family_code_throttled_account` | You have asked for several codes in the last hour. Please try again later. | கடந்த ஒரு மணி நேரத்தில் நீங்கள் பல குறியீடுகளைக் கேட்டுள்ளீர்கள். தயவுசெய்து பிறகு மீண்டும் முயற்சி செய்யுங்கள். | |
| 63 | `message.portal.family_code_throttled_number` | Several codes have just been sent to this number. Please wait a few minutes. | இந்த எண்ணுக்கு இப்போதுதான் பல குறியீடுகள் அனுப்பப்பட்டுள்ளன. தயவுசெய்து சில நிமிடங்கள் காத்திருங்கள். | |
| 64 | `message.portal.family_own_number` | Everyone registered with your own number is already in your family. | உங்கள் சொந்த எண்ணில் பதிவு செய்யப்பட்ட அனைவரும் ஏற்கனவே உங்கள் குடும்பத்தில் உள்ளனர். | |
| 65 | `message.portal.family_patient_inactive` | This record is no longer in use, so it cannot be shared. | இந்தப் பதிவு இப்போது பயன்பாட்டில் இல்லை, எனவே இதைப் பகிர முடியாது. | |
| 66 | `message.portal.family_same_number` | The patient is registered with this mobile number, so its portal account sees the record already. | நோயாளி இந்த மொபைல் எண்ணில் பதிவு செய்யப்பட்டுள்ளார், எனவே இந்த எண்ணின் போர்ட்டல் கணக்கில் ஏற்கனவே இந்தப் பதிவைப் பார்க்க முடியும். | |
| 67 | `message.portal.family_uhid` | Enter the UHID printed on the hospital card or a bill. | மருத்துவமனை அட்டையில் அல்லது பில்லில் அச்சிடப்பட்டுள்ள UHID-ஐ உள்ளிடுங்கள். | |
| 68 | `message.prescription.not_printable` | Only signed prescriptions can be printed or shared. | கையொப்பமிடப்பட்ட மருந்துச் சீட்டுகளை மட்டுமே அச்சிடவோ பகிரவோ முடியும். | |
| 69 | `message.prescription.dsc_not_signed` | Your doctor has not digitally signed this prescription yet. | உங்கள் மருத்துவர் இந்த மருந்துச் சீட்டில் இன்னும் டிஜிட்டல் கையொப்பமிடவில்லை. | |
| 70 | `message.prescription.cannot_issue` | This prescription cannot be issued right now. Please contact the hospital. | இந்த மருந்துச் சீட்டை இப்போது வழங்க முடியாது. தயவுசெய்து மருத்துவமனையைத் தொடர்பு கொள்ளுங்கள். | |
| 71 | `message.refill.already_requested` | A refill for this prescription is already waiting for the pharmacy. | இந்த மருந்துச் சீட்டுக்கு மீண்டும் மருந்து பெறும் கோரிக்கை ஏற்கனவே மருந்தகத்தில் காத்திருக்கிறது. | |
| 72 | `message.refill.pickup_date` | Choose a pickup date within the next 30 days. | அடுத்த 30 நாட்களுக்குள் மருந்தைப் பெற்றுக்கொள்ளும் தேதியைத் தேர்ந்தெடுங்கள். | |
| 73 | `message.feedback.link_expired` | This feedback link has expired. | இந்தக் கருத்து இணைப்பு காலாவதியாகிவிட்டது. | |
| 74 | `message.feedback.link_used` | Thank you — feedback has already been received for this link. | நன்றி — இந்த இணைப்புக்கான கருத்து ஏற்கனவே பெறப்பட்டுவிட்டது. | |
| 75 | `message.feedback.form` | Choose an available feedback form. | கிடைக்கக்கூடிய ஒரு கருத்துப் படிவத்தைத் தேர்ந்தெடுங்கள். | |
| 76 | `message.feedback.no_comments` | This form does not take comments. | இந்தப் படிவத்தில் கருத்துகளை எழுத முடியாது. | |
| 77 | `message.feedback.contact_phone` | Leave a phone number so that we can call you back. | நாங்கள் உங்களைத் திரும்ப அழைக்க, ஒரு தொலைபேசி எண்ணைக் கொடுங்கள். | |
| 78 | `message.feedback.nps_range` | The recommendation score is from 0 to 10. | பரிந்துரை மதிப்பெண் 0 முதல் 10 வரை. | |
| 79 | `message.feedback.no_nps` | This form does not ask for a recommendation score. | இந்தப் படிவம் பரிந்துரை மதிப்பெண்ணைக் கேட்பதில்லை. | |
| 80 | `message.feedback.ratings_on_form` | Rate only the aspects on this form. | இந்தப் படிவத்தில் உள்ள அம்சங்களை மட்டும் மதிப்பிடுங்கள். | |
| 81 | `message.feedback.ratings_range` | Ratings are from 1 to 5. | மதிப்பீடுகள் 1 முதல் 5 வரை. | |
| 82 | `message.feedback.ratings_required` | Answer at least one question. | குறைந்தது ஒரு கேள்விக்குப் பதிலளியுங்கள். | |
| 83 | `message.feedback.visit` | Choose one of your visits at this hospital. | இந்த மருத்துவமனையில் நீங்கள் வந்த வருகைகளில் ஒன்றைத் தேர்ந்தெடுங்கள். | |
| 84 | `message.privacy.too_many_open` | There are already {count} open requests for this patient. Please wait for our replies. | இந்த நோயாளிக்கு ஏற்கனவே {count} கோரிக்கைகள் நிலுவையில் உள்ளன. தயவுசெய்து எங்கள் பதில்களுக்காகக் காத்திருங்கள். | |
| 85 | `message.privacy.request_closed` | This request is already closed. | இந்தக் கோரிக்கை ஏற்கனவே முடிக்கப்பட்டுவிட்டது. | |
| 86 | `message.privacy.request_type` | Choose a correction, an erasure or a concern. | திருத்தம், நீக்கம் அல்லது புகார் — இவற்றில் ஒன்றைத் தேர்ந்தெடுங்கள். | |
| 87 | `message.privacy.for_whom` | Say whether the request is for you or for a family member. | இந்தக் கோரிக்கை உங்களுக்கா அல்லது குடும்ப உறுப்பினருக்கா என்பதைக் குறிப்பிடுங்கள். | |
| 88 | `message.privacy.name` | Enter your name. | உங்கள் பெயரை உள்ளிடுங்கள். | |
| 89 | `message.privacy.details` | Tell us what you would like us to do. | நாங்கள் என்ன செய்ய வேண்டும் என்பதைத் தெரிவியுங்கள். | |
| 90 | `message.privacy.changes_only_correction` | Only a correction lists changes. | திருத்தக் கோரிக்கையில் மட்டுமே மாற்றங்களைக் குறிப்பிட முடியும். | |
| 91 | `message.field.mobile` | Enter a valid 10-digit mobile number. | சரியான 10 இலக்க மொபைல் எண்ணை உள்ளிடுங்கள். | |
| 92 | `message.field.phone` | Enter a valid phone number. | சரியான தொலைபேசி எண்ணை உள்ளிடுங்கள். | |
| 93 | `message.field.pin_code` | PIN code must be 6 digits. | PIN குறியீடு 6 இலக்கங்களாக இருக்க வேண்டும். | |
| 94 | `message.field.characters` | Contains characters that are not allowed. | அனுமதிக்கப்படாத எழுத்துகள் உள்ளன. | |
| 95 | `message.field.patient` | Choose a registered patient. | பதிவு செய்யப்பட்ட ஒரு நோயாளியைத் தேர்ந்தெடுங்கள். | |
| 96 | `message.field.patient_merged` | This record was merged into another one. Choose the patient's current record. | இந்தப் பதிவு வேறொரு பதிவுடன் இணைக்கப்பட்டுவிட்டது. நோயாளியின் தற்போதைய பதிவைத் தேர்ந்தெடுங்கள். | |
| 97 | `message.field.practitioner` | Choose an active doctor. | செயலில் உள்ள ஒரு மருத்துவரைத் தேர்ந்தெடுங்கள். | |
| 98 | `doc.bill.place_of_supply` | Place of supply: {state} | வழங்கல் இடம்: {state} | |
| 99 | `doc.bill.irn` | IRN | விலைப்பட்டியல் குறிப்பு எண் (IRN) | |
| 100 | `doc.bill.ack_no` | Ack no. | ஒப்புகை எண் | |
| 101 | `doc.bill.ack_date` | Ack date | ஒப்புகை தேதி | |
| 102 | `doc.bill.einvoice_qr` | Signed QR code of the e-invoice | மின்-விலைப்பட்டியலின் கையொப்பமிட்ட QR குறியீடு | |
| 103 | `message.appointment.slot_unavailable_choose` | This time is not available for booking. Choose another slot. | இந்த நேரம் முன்பதிவுக்குக் கிடைக்கவில்லை. வேறொரு நேரத்தைத் தேர்ந்தெடுங்கள். | |
| 104 | `message.appointment.overlap` | The patient already has appointment {number} at this time. | இந்த நேரத்தில் நோயாளிக்கு ஏற்கனவே {number} என்ற சந்திப்பு உள்ளது. | |
| 105 | `message.appointment.online_window` | Online booking opens {days} days ahead. Choose an earlier date. | ஆன்லைன் முன்பதிவு {days} நாட்களுக்கு முன்பிருந்து மட்டுமே திறக்கும். முந்தைய தேதியைத் தேர்ந்தெடுங்கள். | |
| 106 | `message.appointment.online_cutoff` | Online booking and changes close {minutes} minutes before the appointment. Please call the hospital. | சந்திப்புக்கு {minutes} நிமிடங்களுக்கு முன் ஆன்லைன் முன்பதிவும் மாற்றங்களும் நிறுத்தப்படும். தயவுசெய்து மருத்துவமனையை அழையுங்கள். | |
| 107 | `message.appointment.cancel_reason` | Describe why the appointment is cancelled. | சந்திப்பு ஏன் ரத்துசெய்யப்படுகிறது என்பதைக் குறிப்பிடுங்கள். | |
| 108 | `message.appointment.already_cancelled` | This appointment is already cancelled. | இந்தச் சந்திப்பு ஏற்கனவே ரத்துசெய்யப்பட்டுவிட்டது. | |
| 109 | `message.appointment.checked_in` | The patient has already checked in. Cancel the visit instead. | நோயாளி ஏற்கனவே மருத்துவமனையில் வருகையைப் பதிவு செய்துவிட்டார். தயவுசெய்து மருத்துவமனைக் கவுண்டரில் தெரிவியுங்கள். | |
| 110 | `message.appointment.closed` | This appointment cannot be {action}. | இந்தச் சந்திப்பில் இந்த மாற்றத்தைச் செய்ய முடியாது. | |
| 111 | `message.appointment.closed_cancelled` | A cancelled appointment cannot be {action}. | ரத்துசெய்யப்பட்ட சந்திப்பில் இந்த மாற்றத்தைச் செய்ய முடியாது. | |
| 112 | `message.appointment.closed_completed` | A completed appointment cannot be {action}. | முடிந்துவிட்ட சந்திப்பில் இந்த மாற்றத்தைச் செய்ய முடியாது. | |
| 113 | `message.appointment.closed_no_show` | A no-show appointment cannot be {action}. | நோயாளி வராத சந்திப்பில் இந்த மாற்றத்தைச் செய்ய முடியாது. | |
| 114 | `message.appointment.closed_arrived` | The patient has already arrived; the appointment cannot be {action}. | நோயாளி ஏற்கனவே மருத்துவமனைக்கு வந்துவிட்டார், எனவே இந்தச் சந்திப்பில் இந்த மாற்றத்தைச் செய்ய முடியாது. | |
| 115 | `message.appointment.closed_rescheduled` | This appointment was rescheduled; the new appointment must be {action} instead. | இந்தச் சந்திப்பின் நேரம் மாற்றப்பட்டுவிட்டது; இந்த மாற்றத்தைப் புதிய சந்திப்பில் செய்யுங்கள். | |
| 116 | `message.telehealth.too_early` | You can join from {minutes} minutes before the appointment time. | சந்திப்பு நேரத்துக்கு {minutes} நிமிடங்களுக்கு முன்பிருந்து நீங்கள் இணையலாம். | |
| 117 | `message.telehealth.ended` | This consultation has ended. | இந்த ஆலோசனை முடிந்துவிட்டது. | |
| 118 | `message.telehealth.cancelled` | This consultation was cancelled. | இந்த ஆலோசனை ரத்துசெய்யப்பட்டது. | |
| 119 | `message.telehealth.missed` | This consultation was missed. Please book a new appointment. | இந்த ஆலோசனை தவறவிடப்பட்டது. தயவுசெய்து புதிய சந்திப்பை முன்பதிவு செய்யுங்கள். | |
| 120 | `message.waitlist.from_today` | Choose today or a later date. | இன்றைய தேதியையோ அதற்குப் பிந்தைய தேதியையோ தேர்ந்தெடுங்கள். | |
| 121 | `message.waitlist.max_days` | A waitlist request can cover at most {days} days. | காத்திருப்புப் பட்டியல் கோரிக்கை அதிகபட்சம் {days} நாட்களுக்கு மட்டுமே இருக்க முடியும். | |
| 122 | `message.waitlist.already_closed` | This waitlist request is already closed. | இந்தக் காத்திருப்புப் பட்டியல் கோரிக்கை ஏற்கனவே முடிக்கப்பட்டுவிட்டது. | |
| 123 | `message.payment.gateway_not_configured_counter` | No payment gateway is configured. Collect the payment at the counter. | ஆன்லைனில் பணம் செலுத்தும் வசதி இப்போது இல்லை. தயவுசெய்து மருத்துவமனைக் கவுண்டரில் பணம் செலுத்துங்கள். | |
| 124 | `message.payment.gateway_unavailable_counter` | The payment gateway could not be reached. Try again or collect the payment at the counter. | பணம் செலுத்தும் கேட்வேயை அணுக முடியவில்லை. மீண்டும் முயற்சி செய்யுங்கள் அல்லது மருத்துவமனைக் கவுண்டரில் பணம் செலுத்துங்கள். | |
| 125 | `message.payment.no_balance` | This bill has no balance to pay. | இந்த பில்லில் செலுத்த வேண்டிய தொகை எதுவும் இல்லை. | |
| 126 | `message.portal.family_ended` | This family member can no longer see the records. | இந்தக் குடும்ப உறுப்பினர் இனி இந்தப் பதிவுகளைப் பார்க்க முடியாது. | |
| 127 | `message.refill.not_refillable` | This prescription cannot be refilled. | இந்த மருந்துச் சீட்டுக்கு மீண்டும் மருந்து பெற முடியாது. | |
| 128 | `message.refill.not_dispensed` | The prescription must be dispensed before it can be refilled. | மீண்டும் மருந்து பெறுவதற்கு முன், இந்த மருந்துச் சீட்டுக்கான மருந்து ஒருமுறை மருந்தகத்தில் வழங்கப்பட்டிருக்க வேண்டும். | |
| 129 | `message.refill.none_left` | No refills are left on this prescription. Ask the doctor for a new prescription. | இந்த மருந்துச் சீட்டில் மீண்டும் மருந்து பெறும் வாய்ப்புகள் எதுவும் மீதம் இல்லை. மருத்துவரிடம் புதிய மருந்துச் சீட்டைப் பெறுங்கள். | |
| 130 | `message.refill.expired` | The refill authorisation has expired. Ask the doctor for a new prescription. | மீண்டும் மருந்து பெறுவதற்கான அனுமதியின் காலம் முடிந்துவிட்டது. மருத்துவரிடம் புதிய மருந்துச் சீட்டைப் பெறுங்கள். | |
| 131 | `message.records.facility` | Select a facility first. | முதலில் மருத்துவமனைக் கிளையைத் தேர்ந்தெடுங்கள். | |
| 132 | `message.privacy.changes_limit` | List at most {count} changes. | அதிகபட்சம் {count} மாற்றங்களை மட்டும் குறிப்பிடுங்கள். | |
| 133 | `message.privacy.changes_once` | List each detail once. | ஒவ்வொரு விவரத்தையும் ஒருமுறை மட்டும் குறிப்பிடுங்கள். | |
| 134 | `message.privacy.nominee_name` | Enter the nominee's name. | நியமனதாரரின் பெயரை உள்ளிடுங்கள். | |
| 135 | `message.privacy.nominee_relationship` | Say how the nominee is related to the patient. | நியமனதாரருக்கும் நோயாளிக்கும் உள்ள உறவைக் குறிப்பிடுங்கள். | |
| 136 | `message.privacy.nominee_contact` | Enter the nominee's mobile number or e-mail address, so the hospital can reach them. | மருத்துவமனை தொடர்புகொள்ள, நியமனதாரரின் மொபைல் எண் அல்லது மின்னஞ்சல் முகவரியை உள்ளிடுங்கள். | |
| 137 | `message.auth.otp_code` | Enter the 6-digit code sent to your mobile. | உங்கள் மொபைலுக்கு அனுப்பப்பட்ட 6 இலக்கக் குறியீட்டை உள்ளிடுங்கள். | |
| 138 | `message.public.unknown_request` | Unknown request. | இந்தக் கோரிக்கையை அடையாளம் காண முடியவில்லை. | |
| 139 | `message.feature.portal_off_title` | The patient portal is turned off | நோயாளி போர்ட்டல் நிறுத்தப்பட்டுள்ளது | |
| 140 | `message.feature.portal_off` | The patient portal is not available right now. Please contact the hospital. | நோயாளி போர்ட்டல் இப்போது கிடைக்கவில்லை. தயவுசெய்து மருத்துவமனையைத் தொடர்புகொள்ளுங்கள். | |
| 141 | `message.feature.telehealth_off_title` | Video consultations are turned off | வீடியோ ஆலோசனைகள் நிறுத்தப்பட்டுள்ளன | |
| 142 | `message.feature.telehealth_off` | Video consultations are not available right now. Please contact the hospital to see the doctor in person. | வீடியோ ஆலோசனைகள் இப்போது கிடைக்கவில்லை. மருத்துவரை நேரில் சந்திக்க, தயவுசெய்து மருத்துவமனையைத் தொடர்புகொள்ளுங்கள். | |
| 143 | `message.feature.abdm_off_title` | ABDM health records are turned off | ABDM சுகாதாரப் பதிவுகள் வசதி நிறுத்தப்பட்டுள்ளது | |
| 144 | `message.feature.off` | This is not available right now. Please contact the hospital. | இந்த வசதி இப்போது கிடைக்கவில்லை. தயவுசெய்து மருத்துவமனையைத் தொடர்புகொள்ளுங்கள். | |
| 145 | `message.appointment.payment_cancel_staff_only` | Only hospital staff can cancel an appointment because the payment was not received. | கட்டணம் பெறப்படவில்லை என்பதற்காகச் சந்திப்பை மருத்துவமனை ஊழியர்கள் மட்டுமே ரத்துசெய்ய முடியும். | |
| 146 | `message.portal.link_not_usable` | This link no longer works. | இந்த இணைப்பு இனி வேலை செய்யாது. | |
| 148 | `message.privacy.child_guardian_unverified` | The patient is under 18: a parent's or lawful guardian's consent must be verified first, by a code sent to their mobile number or by their identity document. | நோயாளிக்கு 18 வயதுக்குக் குறைவு: முதலில் பெற்றோர் அல்லது சட்டப்படியான பாதுகாவலரின் ஒப்புதல், அவர்களின் கைபேசி எண்ணுக்கு அனுப்பப்படும் குறியீடு அல்லது அவர்களின் அடையாள ஆவணம் மூலம், சரிபார்க்கப்பட வேண்டும். | |
| 149 | `message.privacy.child_marketing` | The patient is under 18: the DPDP Act (s.9(3)) does not allow marketing or targeted messages to children, even with a parent's consent. | நோயாளிக்கு 18 வயதுக்குக் குறைவு: பெற்றோரின் ஒப்புதல் இருந்தாலும், குழந்தைகளுக்கு விளம்பர அல்லது இலக்கு வைத்த செய்திகளை அனுப்ப DPDP சட்டம் (பிரிவு 9(3)) அனுமதிப்பதில்லை. | |
| 150 | `message.privacy.consent_ended` | This consent has already ended. | இந்த ஒப்புதல் ஏற்கெனவே முடிந்துவிட்டது. | |
| 151 | `message.portal.confirm_no_match` | These details do not match a record registered with this mobile number. Check them and try again. | இந்த விவரங்கள் இந்த மொபைல் எண்ணில் பதிவு செய்யப்பட்ட எந்தப் பதிவுடனும் பொருந்தவில்லை. சரிபார்த்து மீண்டும் முயற்சி செய்யுங்கள். | |
| 152 | `message.portal.confirm_throttled` | Too many wrong tries for this mobile number. Try again later, or ask at the hospital's front desk to confirm your mobile number. | இந்த மொபைல் எண்ணிலிருந்து பலமுறை தவறான விவரங்கள் கொடுக்கப்பட்டுள்ளன. பிறகு மீண்டும் முயற்சி செய்யுங்கள், அல்லது உங்கள் மொபைல் எண்ணை உறுதிசெய்ய மருத்துவமனையின் முன் மேசையில் கேளுங்கள். | |
| 153 | `message.portal.confirm_nothing` | There are no records waiting to be confirmed on this mobile number. | இந்த மொபைல் எண்ணில் உறுதிசெய்ய வேண்டிய பதிவுகள் எதுவும் இல்லை. | |
| 154 | `message.portal.confirm_details_required` | Enter the patient's date of birth, or the UHID printed on the hospital card. | நோயாளியின் பிறந்த தேதியை, அல்லது மருத்துவமனை அட்டையில் அச்சிடப்பட்டுள்ள UHID-ஐ உள்ளிடுங்கள். | |
| 155 | `message.portal.confirm_date_of_birth` | Enter a date of birth that has passed. | கடந்துவிட்ட ஒரு பிறந்த தேதியை உள்ளிடுங்கள். | |
| 156 | `message.idempotency.invalid_key_title` | Invalid Idempotency-Key header | கோரிக்கையின் அடையாளம் (Idempotency-Key header) சரியாக இல்லை | |
| 157 | `message.idempotency.key_reused_title` | Idempotency key reused with a different request | இதே கோரிக்கை அடையாளம் (Idempotency-Key) வேறொரு கோரிக்கையுடன் அனுப்பப்பட்டுள்ளது | |
| 158 | `message.idempotency.key_reused_detail` | Generate a new Idempotency-Key for a new operation. | புதிய செயலுக்குப் புதிய கோரிக்கை அடையாளத்தை (Idempotency-Key) உருவாக்குங்கள். | |
| 159 | `message.idempotency.answer_not_kept_title` | This request was already answered | இந்தக் கோரிக்கைக்கு ஏற்கனவே பதில் அளிக்கப்பட்டுவிட்டது | |
| 160 | `message.idempotency.answer_not_kept_detail` | Its answer is not kept, so it can't be sent again. Please ask again. | இதன் பதில் சேமிக்கப்படுவதில்லை, எனவே அதை மீண்டும் அனுப்ப முடியாது. தயவுசெய்து மீண்டும் கோரிக்கை அனுப்புங்கள். | |
| 161 | `message.idempotency.in_progress_title` | This request is still being processed | இந்தக் கோரிக்கை இன்னும் செயல்பாட்டில் உள்ளது | |
| 162 | `message.idempotency.in_progress_detail` | An earlier attempt of this request has not finished yet. Wait a moment, then try again with the same details: it will not be saved twice. | இந்தக் கோரிக்கையின் முந்தைய முயற்சி இன்னும் முடியவில்லை. சிறிது நேரம் காத்திருந்து, அதே விவரங்களுடன் மீண்டும் முயற்சி செய்யுங்கள்: இது இரண்டு முறை சேமிக்கப்படாது. | |
| 163 | `message.idempotency.outcome_unknown_title` | This may already have been saved | இது ஏற்கனவே சேமிக்கப்பட்டிருக்கலாம் | |
| 164 | `message.idempotency.outcome_unknown_detail` | An earlier attempt of this request did not finish, so it may or may not have been saved: check before trying again. | இந்தக் கோரிக்கையின் முந்தைய முயற்சி முடியவில்லை, எனவே இது சேமிக்கப்பட்டிருக்கலாம் அல்லது சேமிக்கப்படாமலும் இருக்கலாம்: மீண்டும் முயற்சி செய்வதற்கு முன் சரிபார்த்துக்கொள்ளுங்கள். | |
| 165 | `message.idempotency.unreadable_answer_title` | This request was already processed | இந்தக் கோரிக்கை ஏற்கனவே முடிக்கப்பட்டுவிட்டது | |
| 166 | `message.idempotency.unreadable_answer_detail` | Reload the screen to see the result. | பக்கத்தை மீண்டும் திறந்து முடிவைப் பாருங்கள். | |
| 167 | `message.appointment.portal_limit` | You already have {count} upcoming appointments booked online, the most one account may hold. Attend or cancel one first, or call the hospital. | ஆன்லைனில் முன்பதிவு செய்த {count} வரவிருக்கும் சந்திப்புகள் ஏற்கனவே உங்களிடம் உள்ளன; ஒரு கணக்கில் இதுவே அதிகபட்சம். முதலில் ஒன்றில் கலந்துகொள்ளுங்கள் அல்லது அதை ரத்து செய்யுங்கள், அல்லது மருத்துவமனையை அழையுங்கள். | |
| 168 | `message.feature.front_office_off_title` | Front office is turned off | முன் அலுவலக வசதி நிறுத்தப்பட்டுள்ளது | |
| 169 | `message.feature.appointments_off_title` | Appointments are turned off | முன்பதிவு வசதி நிறுத்தப்பட்டுள்ளது | |
| 170 | `message.feature.health_checkups_off_title` | Health check-ups are turned off | உடல்நலப் பரிசோதனை வசதி நிறுத்தப்பட்டுள்ளது | |
| 171 | `message.feature.stores_off_title` | Stores and purchase are turned off | ஸ்டோர் மற்றும் கொள்முதல் வசதி நிறுத்தப்பட்டுள்ளது | |
| 172 | `message.feature.pharmacy_off_title` | The pharmacy is turned off | மருந்தக வசதி நிறுத்தப்பட்டுள்ளது | |
| 173 | `message.feature.assets_off_title` | Equipment and assets are turned off | உபகரணங்கள் மற்றும் சொத்துகள் வசதி நிறுத்தப்பட்டுள்ளது | |
| 174 | `message.feature.billing_off_title` | Billing is turned off | பில்லிங் வசதி நிறுத்தப்பட்டுள்ளது | |
| 175 | `message.feature.insurance_off_title` | Insurance and TPA are turned off | காப்பீடு மற்றும் TPA வசதி நிறுத்தப்பட்டுள்ளது | |
| 176 | `message.feature.doctor_fees_off_title` | Doctor fees are turned off | மருத்துவர் கட்டண வசதி நிறுத்தப்பட்டுள்ளது | |
| 177 | `message.feature.emr_off_title` | EMR and e-prescribing are turned off | EMR மற்றும் மின்-மருந்துச்சீட்டு வசதி நிறுத்தப்பட்டுள்ளது | |
| 178 | `message.feature.emergency_off_title` | Emergency is turned off | அவசர சிகிச்சைப் பிரிவு வசதி நிறுத்தப்பட்டுள்ளது | |
| 179 | `message.feature.mrd_off_title` | Medical records are turned off | மருத்துவப் பதிவேடுகள் வசதி நிறுத்தப்பட்டுள்ளது | |
| 180 | `message.feature.ams_off_title` | Antimicrobial stewardship is turned off | நுண்ணுயிர் எதிர்ப்பு மருந்து கண்காணிப்பு வசதி நிறுத்தப்பட்டுள்ளது | |
| 181 | `message.feature.laboratory_off_title` | The laboratory is turned off | ஆய்வக வசதி நிறுத்தப்பட்டுள்ளது | |
| 182 | `message.feature.radiology_off_title` | Radiology is turned off | கதிரியக்கவியல் வசதி நிறுத்தப்பட்டுள்ளது | |
| 183 | `message.feature.cardiology_off_title` | Cardiology is turned off | இதயவியல் வசதி நிறுத்தப்பட்டுள்ளது | |
| 184 | `message.feature.blood_bank_off_title` | The blood bank is turned off | இரத்த வங்கி வசதி நிறுத்தப்பட்டுள்ளது | |
| 185 | `message.feature.wards_off_title` | Wards, beds and nursing are turned off | வார்டுகள், படுக்கைகள் மற்றும் செவிலியர் வசதி நிறுத்தப்பட்டுள்ளது | |
| 186 | `message.feature.operation_theatre_off_title` | The operation theatre is turned off | அறுவை சிகிச்சை அரங்கு வசதி நிறுத்தப்பட்டுள்ளது | |
| 187 | `message.feature.dialysis_off_title` | Dialysis is turned off | டயாலிசிஸ் வசதி நிறுத்தப்பட்டுள்ளது | |
| 188 | `message.feature.physiotherapy_off_title` | Physiotherapy is turned off | இயன்முறை சிகிச்சை வசதி நிறுத்தப்பட்டுள்ளது | |
| 189 | `message.feature.mtp_off_title` | The MTP register is turned off | MTP பதிவேடு நிறுத்தப்பட்டுள்ளது | |
| 190 | `message.feature.cssd_off_title` | CSSD is turned off | CSSD வசதி நிறுத்தப்பட்டுள்ளது | |
| 191 | `message.feature.dietary_off_title` | Dietary is turned off | உணவுமுறைப் பிரிவு வசதி நிறுத்தப்பட்டுள்ளது | |
| 192 | `message.feature.canteen_off_title` | The canteen is turned off | சிற்றுண்டிச்சாலை வசதி நிறுத்தப்பட்டுள்ளது | |
| 193 | `message.feature.linen_off_title` | Linen is turned off | லினன் வசதி நிறுத்தப்பட்டுள்ளது | |
| 194 | `message.feature.housekeeping_off_title` | Housekeeping is turned off | தூய்மைப் பராமரிப்பு வசதி நிறுத்தப்பட்டுள்ளது | |
| 195 | `message.feature.biomedical_waste_off_title` | Bio-medical waste is turned off | உயிரி-மருத்துவக் கழிவு மேலாண்மை வசதி நிறுத்தப்பட்டுள்ளது | |
| 196 | `message.feature.mortuary_off_title` | The mortuary is turned off | பிணவறை வசதி நிறுத்தப்பட்டுள்ளது | |
| 197 | `message.feature.ambulance_off_title` | Ambulance is turned off | ஆம்புலன்ஸ் வசதி நிறுத்தப்பட்டுள்ளது | |
| 198 | `message.feature.crm_off_title` | CRM is turned off | CRM வசதி நிறுத்தப்பட்டுள்ளது | |
| 199 | `message.feature.feedback_off_title` | Feedback is turned off | கருத்துப் பதிவு வசதி நிறுத்தப்பட்டுள்ளது | |
| 200 | `message.feature.quality_off_title` | Quality (IRMS) is turned off | தரம் (IRMS) வசதி நிறுத்தப்பட்டுள்ளது | |
| 201 | `message.feature.hr_off_title` | HR, attendance and payroll are turned off | HR, வருகைப் பதிவு மற்றும் ஊதிய வசதி நிறுத்தப்பட்டுள்ளது | |
| 202 | `message.feature.mis_off_title` | MIS and BI are turned off | MIS மற்றும் BI வசதி நிறுத்தப்பட்டுள்ளது | |
| 203 | `message.feature.ai_assistant_off_title` | The AI assistant is turned off | AI உதவியாளர் வசதி நிறுத்தப்பட்டுள்ளது | |
| 204 | `message.feature.remote_monitoring_off_title` | Remote monitoring is turned off | தொலைநிலைக் கண்காணிப்பு வசதி நிறுத்தப்பட்டுள்ளது | |
| 205 | `message.feature.fhir_api_off_title` | The FHIR API is turned off | FHIR API வசதி நிறுத்தப்பட்டுள்ளது | |
| 206 | `message.roomorder.no_patient` | Food can't be ordered from this bed now: nobody is admitted in it. Please ask at the nurses' station. | இந்தப் படுக்கையிலிருந்து இப்போது உணவு ஆர்டர் செய்ய முடியாது: இதில் நோயாளி யாரும் அனுமதிக்கப்படவில்லை. செவிலியர் நிலையத்தில் கேளுங்கள். | |
| 207 | `message.roomorder.patient_diet` | Food can't be ordered for the patient right now. Please ask the nurse. You can still order for yourself. | இப்போது நோயாளிக்கு உணவு ஆர்டர் செய்ய முடியாது. செவிலியரிடம் கேளுங்கள். உங்களுக்காக நீங்கள் இப்போதும் ஆர்டர் செய்யலாம். | |
| 208 | `message.roomorder.item_gone` | One of the items you chose is no longer on the menu. Please refresh the menu and order again. | நீங்கள் தேர்ந்தெடுத்த பொருட்களில் ஒன்று இப்போது மெனுவில் இல்லை. மெனுவைப் புதுப்பித்து மீண்டும் ஆர்டர் செய்யுங்கள். | |
| 209 | `message.roomorder.item_unavailable` | {item} is no longer on the menu. Please refresh the menu and order again. | {item} இப்போது மெனுவில் இல்லை. மெனுவைப் புதுப்பித்து மீண்டும் ஆர்டர் செய்யுங்கள். | |
| 210 | `message.roomorder.sold_out` | {item} has run out. Please choose something else. | {item} தீர்ந்துவிட்டது. வேறு ஏதாவது தேர்ந்தெடுங்கள். | |
| 211 | `message.roomorder.few_left` | Only {count} {item} left. Please order fewer. | {item}: {count} மட்டுமே மீதம் உள்ளது. குறைவாக ஆர்டர் செய்யுங்கள். | |
| 212 | `message.roomorder.too_many_open` | This bed already has {count} orders on the way. Please wait for one to arrive before ordering more. | இந்தப் படுக்கைக்கு ஏற்கெனவே {count} ஆர்டர்கள் வந்துகொண்டிருக்கின்றன. மேலும் ஆர்டர் செய்யும் முன், அவற்றில் ஒன்று வந்து சேரும் வரை காத்திருங்கள். | |
| 213 | `message.roomorder.daily_limit` | This order would take today's room orders past ₹{amount}, the most the hospital allows in a day. Please ask at the nurses' station, or order at the canteen counter. | இந்த ஆர்டரால் இன்றைய அறை ஆர்டர்கள் ₹{amount} ஐத் தாண்டும்; ஒரு நாளில் மருத்துவமனை அனுமதிக்கும் அதிகபட்சம் இதுவே. செவிலியர் நிலையத்தில் கேளுங்கள், அல்லது சிற்றுண்டிச்சாலைக் கவுண்டரில் ஆர்டர் செய்யுங்கள். | |
| 214 | `message.roomorder.taken_on` | The kitchen has already taken this order on, so it can't be cancelled here. Please tell the canteen staff. | சமையலறை இந்த ஆர்டரை ஏற்கெனவே எடுத்துக்கொண்டது, எனவே இதை இங்கே ரத்து செய்ய முடியாது. சிற்றுண்டிச்சாலை ஊழியர்களிடம் சொல்லுங்கள். | |
| 215 | `message.roomorder.add_item` | Add at least one item. | குறைந்தது ஒரு பொருளைத் தேர்ந்தெடுங்கள். | |
| 216 | `message.roomorder.max_lines` | An order can have at most {count} items. | ஒரு ஆர்டரில் அதிகபட்சம் {count} பொருட்கள் இருக்கலாம். | |
| 217 | `message.roomorder.each_once` | Each item once, with how many you want. | ஒவ்வொரு பொருளையும் ஒருமுறை மட்டும் தேர்ந்தெடுத்து, எத்தனை வேண்டும் என்று குறிப்பிடுங்கள். | |
| 218 | `message.roomorder.quantity` | Order 1 to {count} of each item. | ஒவ்வொரு பொருளையும் 1 முதல் {count} வரை ஆர்டர் செய்யுங்கள். | |

## Portal text for confirming records on a number

The portal's own screen for a record on the patient's mobile number that nobody has verified yet: it is shown once
the patient's date of birth or UHID is given (`src/web/apps/portal/src/i18n/messages/confirm.ts`). The Tamil was written by
the development team. A correction goes in that file.

| # | Key | English | Tamil | OK? |
|---|---|---|---|---|
| 1 | `confirm.title` | Confirm your details | உங்கள் விவரங்களை உறுதிசெய்யுங்கள் | |
| 2 | `confirm.banner.title` | Some records on this number are not confirmed yet | இந்த எண்ணில் உள்ள சில பதிவுகள் இன்னும் உறுதிசெய்யப்படவில்லை | |
| 3 | `confirm.banner.body` | To see them here, enter the patient’s date of birth or UHID. | அவற்றை இங்கே பார்க்க, நோயாளியின் பிறந்த தேதி அல்லது UHID-ஐ உள்ளிடுங்கள். | |
| 4 | `confirm.banner.action` | Confirm details | விவரங்களை உறுதிசெய்யுங்கள் | |
| 5 | `confirm.lead.one` | One record registered with your mobile number is not confirmed yet. To keep patients’ records private, it is shown here only once you enter the patient’s date of birth, or the UHID printed on their hospital card. | உங்கள் மொபைல் எண்ணில் பதிவு செய்யப்பட்ட ஒரு பதிவு இன்னும் உறுதிசெய்யப்படவில்லை. நோயாளிகளின் பதிவுகளை ரகசியமாக வைக்க, நோயாளியின் பிறந்த தேதியை, அல்லது அவரது மருத்துவமனை அட்டையில் அச்சிடப்பட்டுள்ள UHID-ஐ நீங்கள் உள்ளிட்ட பிறகே அது இங்கே காட்டப்படும். | |
| 6 | `confirm.lead.many` | {count} records registered with your mobile number are not confirmed yet. To keep patients’ records private, each is shown here only once you enter that patient’s date of birth, or the UHID printed on their hospital card, one at a time. | உங்கள் மொபைல் எண்ணில் பதிவு செய்யப்பட்ட {count} பதிவுகள் இன்னும் உறுதிசெய்யப்படவில்லை. நோயாளிகளின் பதிவுகளை ரகசியமாக வைக்க, ஒவ்வொரு நோயாளியின் பிறந்த தேதியை, அல்லது அவரது மருத்துவமனை அட்டையில் அச்சிடப்பட்டுள்ள UHID-ஐ ஒவ்வொன்றாக நீங்கள் உள்ளிட்ட பிறகே அந்தப் பதிவு இங்கே காட்டப்படும். | |
| 7 | `confirm.method` | Confirm with | எதைக் கொண்டு உறுதிசெய்வது | |
| 8 | `confirm.method.dateOfBirth` | Date of birth | பிறந்த தேதி | |
| 9 | `confirm.method.uhid` | UHID | UHID | |
| 10 | `confirm.dob.label` | The patient’s date of birth | நோயாளியின் பிறந்த தேதி | |
| 11 | `confirm.dob.day` | Day | நாள் | |
| 12 | `confirm.dob.month` | Month | மாதம் | |
| 13 | `confirm.dob.year` | Year | ஆண்டு | |
| 14 | `confirm.dob.hint` | As given at the hospital, for example 23 06 1979. | மருத்துவமனையில் கொடுத்தது போலவே, எடுத்துக்காட்டாக 23 06 1979. | |
| 15 | `confirm.dob.invalid` | Enter a real date: the day, the month and the year in four digits. | சரியான தேதியை உள்ளிடுங்கள்: நாள், மாதம், நான்கு இலக்க ஆண்டு. | |
| 16 | `confirm.dob.past` | Enter a date of birth that has passed. | கடந்துவிட்ட ஒரு பிறந்த தேதியை உள்ளிடுங்கள். | |
| 17 | `confirm.uhid.label` | The patient’s UHID | நோயாளியின் UHID | |
| 18 | `confirm.uhid.hint` | Printed on the hospital card, bills and receipts. | மருத்துவமனை அட்டை, பில்கள் மற்றும் ரசீதுகளில் அச்சிடப்பட்டிருக்கும். | |
| 19 | `confirm.uhid.invalid` | Enter the UHID printed on the hospital card or a bill. | மருத்துவமனை அட்டையில் அல்லது பில்லில் அச்சிடப்பட்டுள்ள UHID-ஐ உள்ளிடுங்கள். | |
| 20 | `confirm.submit` | Confirm | உறுதிசெய்யுங்கள் | |
| 21 | `confirm.submitting` | Checking… | சரிபார்க்கிறது… | |
| 22 | `confirm.attemptsLeft` | Tries left today: {count}. | இன்று மீதமுள்ள முயற்சிகள்: {count}. | |
| 23 | `confirm.done.one` | The record is confirmed. You can see it now. | பதிவு உறுதிசெய்யப்பட்டது. இப்போது நீங்கள் அதைப் பார்க்கலாம். | |
| 24 | `confirm.done.many` | {count} records are confirmed. You can see them now. | {count} பதிவுகள் உறுதிசெய்யப்பட்டன. இப்போது நீங்கள் அவற்றைப் பார்க்கலாம். | |
| 25 | `confirm.error.noMatch` | These details do not match a record registered with this number. Check them and try again. | இந்த விவரங்கள் இந்த எண்ணில் பதிவு செய்யப்பட்ட எந்தப் பதிவுடனும் பொருந்தவில்லை. சரிபார்த்து மீண்டும் முயற்சி செய்யுங்கள். | |
| 26 | `confirm.error.throttled` | Too many wrong tries for this number. Please try again later, or ask at the hospital’s front desk to confirm your mobile number. | இந்த எண்ணிலிருந்து பலமுறை தவறான விவரங்கள் கொடுக்கப்பட்டுள்ளன. தயவுசெய்து பிறகு மீண்டும் முயற்சி செய்யுங்கள், அல்லது உங்கள் மொபைல் எண்ணை உறுதிசெய்ய மருத்துவமனையின் முன் மேசையில் கேளுங்கள். | |
| 27 | `confirm.error.nothing` | There is nothing left to confirm on this number. | இந்த எண்ணில் உறுதிசெய்ய இனி எதுவும் இல்லை. | |
| 28 | `confirm.wait.hours` | You can try again in about {count} hours. | சுமார் {count} மணி நேரத்தில் மீண்டும் முயற்சி செய்யலாம். | |
| 29 | `confirm.wait.minutes` | You can try again in about {count} minutes. | சுமார் {count} நிமிடங்களில் மீண்டும் முயற்சி செய்யலாம். | |
| 30 | `confirm.wait.minute` | You can try again in about a minute. | சுமார் ஒரு நிமிடத்தில் மீண்டும் முயற்சி செய்யலாம். | |
| 31 | `confirm.frontDesk` | You can also ask at the hospital’s front desk to confirm your mobile number on the patient’s record, with a code sent to it. | நோயாளியின் பதிவில் உங்கள் மொபைல் எண்ணை, அதற்கு அனுப்பப்படும் குறியீட்டைக் கொண்டு உறுதிசெய்யுமாறு மருத்துவமனையின் முன் மேசையிலும் கேட்கலாம். | |

## The validators' own messages (shown next to a field)

When a field is left empty, is too long or holds a value not offered, the server's own check words the message. In Tamil
it is worded without the field's name, because the portal shows it next to the field (`validator.*`, keyed by the
check's name in the FluentValidation library). Words in `{braces}` are numbers HC360 fills in. Staff and English readers
keep the library's own English.

| # | Key | English | Tamil | OK? |
|---|---|---|---|---|
| 1 | `validator.NotEmptyValidator` | This is required. | இந்தத் தகவல் தேவை. | |
| 2 | `validator.MaximumLengthValidator` | Keep it to {MaxLength} characters or fewer. You entered {TotalLength}. | {MaxLength} எழுத்துகளுக்கு மிகாமல் எழுதுங்கள். நீங்கள் {TotalLength} எழுத்துகள் எழுதியுள்ளீர்கள். | |
| 3 | `validator.EnumValidator` | Choose one of the options given. | கொடுக்கப்பட்ட விருப்பங்களில் ஒன்றைத் தேர்ந்தெடுங்கள். | |
| 4 | `validator.InclusiveBetweenValidator` | Choose a number from {From} to {To}. | {From} முதல் {To} வரையிலான ஒரு எண்ணைத் தேர்ந்தெடுங்கள். | |
| 5 | `validator.EmailValidator` | Enter a valid e-mail address. | சரியான மின்னஞ்சல் முகவரியை உள்ளிடுங்கள். | |

## The rate list (displayed at the counter and in the wards)

The hospital displays its rates in English and the local language (Clinical Establishments Rules 2012, r.9(i)). HC360
prints the list's own words in English with Tamil after each, for a hospital in Tamil Nadu and Puducherry. The services' names in
Tamil are typed by the hospital in its service master and are not in this list. Please check especially "நீங்கள் செலுத்துவது"
(*you pay*), "பயன்பாட்டின்படி" (*by what is used*, for medicines charged at their MRP) and the notes at the end.

| # | Key | English | Tamil | OK? |
|---|---|---|---|---|
| 1 | `doc.rates.title` | Rate list | சேவைக் கட்டணப் பட்டியல் | |
| 2 | `doc.rates.as_on` | Rates as on {date} | {date} அன்று உள்ள கட்டணங்கள் | |
| 3 | `doc.rates.registration` | Registration of a new patient | புதிய நோயாளி பதிவு | |
| 4 | `doc.rates.consultations` | Consultation fees | ஆலோசனைக் கட்டணங்கள் | |
| 5 | `doc.rates.doctor` | Doctor | மருத்துவர் | |
| 6 | `doc.rates.department` | Department | துறை | |
| 7 | `doc.rates.in_person` | In person | நேரில் | |
| 8 | `doc.rates.by_video` | By video | வீடியோ மூலம் | |
| 9 | `doc.rates.follow_up` | Follow-up | மீண்டும் வருகை (ஃபாலோ-அப்) | |
| 10 | `doc.rates.follow_up_free` | Free within {days} days | {days} நாட்களுக்குள் இலவசம் | |
| 11 | `doc.rates.follow_up_charged` | Charged as a consultation | ஆலோசனைக் கட்டணம் உண்டு | |
| 12 | `doc.rates.rooms` | Rooms (per day) | அறைகள் (ஒரு நாளுக்கு) | |
| 13 | `doc.rates.room` | Room | அறை | |
| 14 | `doc.rates.wards` | Wards | வார்டுகள் | |
| 15 | `doc.rates.bed` | Bed | படுக்கை | |
| 16 | `doc.rates.nursing` | Nursing | செவிலியர் சேவை | |
| 17 | `doc.rates.visit` | Doctor's visit | மருத்துவர் வருகை | |
| 18 | `doc.rates.multiplier` | Multiplier | பெருக்கி | |
| 19 | `doc.rates.intensive_care` | Intensive care | தீவிர சிகிச்சை | |
| 20 | `doc.rates.with_gst` | with {percent} GST | {percent} GST உட்பட | |
| 21 | `doc.rates.code` | Code | குறியீடு | |
| 22 | `doc.rates.service` | Service | சேவை | |
| 23 | `doc.rates.rate` | Rate | விலை | |
| 24 | `doc.rates.exempt` | Exempt | வரிவிலக்கு | |
| 25 | `doc.rates.payable` | You pay | நீங்கள் செலுத்துவது | |
| 26 | `doc.rates.as_used` | By what is used | பயன்பாட்டின்படி | |
| 27 | `doc.rates.packages` | Packages | பேக்கேஜ்கள் | |
| 28 | `doc.rates.package` | Package | பேக்கேஜ் | |
| 29 | `doc.rates.stay` | Stay | தங்கும் காலம் | |
| 30 | `doc.rates.package_stay` | {days} days | {days} நாட்கள் | |
| 31 | `doc.rates.package_for` | For | யாருக்கு | |
| 32 | `doc.rates.package_use.in_patient` | In-patients | உள்நோயாளிகள் | |
| 33 | `doc.rates.package_use.out_patient` | Out-patients | வெளிநோயாளிகள் | |
| 34 | `doc.rates.package_use.both` | In-patients and out-patients | உள் மற்றும் வெளிநோயாளிகள் | |
| 35 | `doc.rates.category.registration` | Registration | பதிவு | |
| 36 | `doc.rates.category.consultation` | Other consultations | பிற ஆலோசனைகள் | |
| 37 | `doc.rates.category.laboratory` | Laboratory tests | ஆய்வகப் பரிசோதனைகள் | |
| 38 | `doc.rates.category.radiology` | Radiology and imaging | ரேடியாலஜி மற்றும் ஸ்கேன் | |
| 39 | `doc.rates.category.cardiology` | Heart tests | இதயப் பரிசோதனைகள் | |
| 40 | `doc.rates.category.procedure` | Procedures | சிகிச்சை முறைகள் | |
| 41 | `doc.rates.category.surgery` | Surgery | அறுவை சிகிச்சை | |
| 42 | `doc.rates.category.nursing` | Nursing | செவிலியர் சேவை | |
| 43 | `doc.rates.category.doctor_visit` | Doctors' visits | மருத்துவர் வருகைகள் | |
| 44 | `doc.rates.category.health_checkup` | Health check-ups | உடல்நலப் பரிசோதனைகள் | |
| 45 | `doc.rates.category.physiotherapy` | Physiotherapy | இயன்முறை மருத்துவம் (பிசியோதெரபி) | |
| 46 | `doc.rates.category.dialysis` | Dialysis | டயாலிசிஸ் | |
| 47 | `doc.rates.category.dietary` | Diet and nutrition | உணவு மற்றும் ஊட்டச்சத்து | |
| 48 | `doc.rates.category.blood_bank` | Blood bank | இரத்த வங்கி | |
| 49 | `doc.rates.category.ambulance` | Ambulance | ஆம்புலன்ஸ் | |
| 50 | `doc.rates.category.consumable` | Medicines and consumables | மருந்துகள் மற்றும் நுகர்பொருட்கள் | |
| 51 | `doc.rates.category.miscellaneous` | Other services | பிற சேவைகள் | |
| 52 | `doc.rates.note.self_pay` | These are the rates for a patient who pays the hospital. A patient covered by insurance, an employer or a government scheme is charged the rates agreed with them. | இவை தாமே கட்டணம் செலுத்தும் நோயாளிக்கான கட்டணங்கள். காப்பீடு, பணியமர்த்துபவர் அல்லது அரசுத் திட்டத்தின் கீழ் உள்ள நோயாளிக்கு, அவர்களுடன் ஒப்புக்கொண்ட கட்டணங்கள் வசூலிக்கப்படும். | |
| 53 | `doc.rates.note.concession` | The rates include a concession of {percent}. | இந்தக் கட்டணங்களில் {percent} சலுகை சேர்க்கப்பட்டுள்ளது. | |
| 54 | `doc.rates.note.gst` | GST is charged only where it is shown; other services are exempt. | GST காட்டப்பட்டுள்ள இடங்களில் மட்டுமே வசூலிக்கப்படும்; பிற சேவைகளுக்கு வரிவிலக்கு உண்டு. | |
| 55 | `doc.rates.note.may_vary` | * The billing counter may set a different price by what is used, such as an implant or a consumable. | * பயன்படுத்தப்படும் பொருட்களுக்கு (உள்வைப்பு அல்லது நுகர்பொருள் போன்றவை) ஏற்ப பில்லிங் கவுண்டர் வேறு விலையை நிர்ணயிக்கலாம். | |
| 56 | `doc.rates.note.medicines` | Medicines, consumables and implants are charged at no more than their MRP. | மருந்துகள், நுகர்பொருட்கள் மற்றும் உள்வைப்புகளுக்கு அவற்றின் MRP-க்கு மேல் வசூலிக்கப்படாது. | |
| 57 | `doc.rates.note.multiplier` | For a patient in a room, the procedures, surgery, nursing and doctors' visits listed below cost their rate times the room's multiplier. The nursing and visit charges in this table already include it. | ஒரு அறையில் உள்ள நோயாளிக்கு, கீழே உள்ள சிகிச்சை முறைகள், அறுவை சிகிச்சை, செவிலியர் சேவை மற்றும் மருத்துவர் வருகைகளின் கட்டணம், அவற்றின் விலையை அந்த அறையின் பெருக்கியால் பெருக்கிய தொகையாகும். இந்த அட்டவணையில் உள்ள செவிலியர் மற்றும் வருகைக் கட்டணங்களில் இது ஏற்கெனவே சேர்க்கப்பட்டுள்ளது. | |
| 58 | `doc.rates.note.emergency_fee` | A doctor's own consultation fee, where they have one, is charged in place of the emergency consultation. | மருத்துவருக்குத் தனி ஆலோசனைக் கட்டணம் இருந்தால், அவசர ஆலோசனைக்குப் பதிலாக அதுவே வசூலிக்கப்படும். | |
| 59 | `doc.rates.note.packages` | A package covers the services its terms include, up to their limits; other services are charged at the rates in this list. | பேக்கேஜில் அதன் விதிகளில் உள்ள சேவைகள் அவற்றின் வரம்பு வரை அடங்கும்; பிற சேவைகளுக்கு இந்தப் பட்டியலில் உள்ள கட்டணங்கள் பொருந்தும். | |

## The receipt (downloaded from the patient portal)

The receipt a patient downloads from the portal for money paid online (PP-02, SRS revision 2.4): an appointment's
prepayment, or a bill paid online. Its labels are in the language the patient reads the portal in; the receipt number,
amounts, the UHID and the payment ID print as they are. It reuses the bill's words for the patient, the date, the mode of
payment and the amount (rows 1, 3 and the `doc.bill.*` rows above), and the amount in words stays in English, as on the
bill. Please check especially "முன்பணம்" (*advance*, as on the bill), "கட்டண அடையாள எண்" (*payment ID*, the gateway's reference the patient's bank also shows) and row 15 (the line a patient reads when part of a payment never reached the
hospital).

| # | Key | English | Tamil | OK? |
|---|---|---|---|---|
| 1 | `doc.receipt.title` | Receipt | ரசீது | |
| 2 | `doc.receipt.number` | Receipt no. | ரசீது எண் | |
| 3 | `doc.receipt.footer_number` | Receipt {number} | ரசீது {number} | |
| 4 | `doc.receipt.for` | For | எதற்காக | |
| 5 | `doc.receipt.for.advance_appointment` | Advance for appointment {number} | சந்திப்பு {number} க்கான முன்பணம் | |
| 6 | `doc.receipt.for.advance` | Advance | முன்பணம் | |
| 7 | `doc.receipt.for.deposit` | In-patient deposit | உள்நோயாளி வைப்புத்தொகை | |
| 8 | `doc.receipt.for.bill` | Payment of bill {number} | பில் {number} க்கான கட்டணம் | |
| 9 | `doc.receipt.for.payment` | Payment | கட்டணம் | |
| 10 | `doc.receipt.amount_received` | Amount received | பெறப்பட்ட தொகை | |
| 11 | `doc.receipt.amount_words` | Received (in words): {words} | பெறப்பட்டது (எழுத்தில்): {words} | |
| 12 | `doc.receipt.paid_by` | Paid by | செலுத்திய விவரம் | |
| 13 | `doc.receipt.reference` | Reference | குறிப்பு எண் | |
| 14 | `doc.receipt.payment_id` | Payment ID {id} | கட்டண அடையாள எண் {id} | |
| 15 | `doc.receipt.reversed` | {amount} of this payment was not received and was reversed. | இந்தக் கட்டணத்தில் {amount} பெறப்படவில்லை; அது திரும்பப் பெறப்பட்டது. | |
| 16 | `doc.receipt.computer_generated` | This is a computer-generated receipt. | இது கணினியால் உருவாக்கப்பட்ட ரசீது ஆகும். | |

## The stay, the pay mode and the signature lines on the bill

An IP bill now prints the stay's details, and the final bill an account of the whole stay with its advances and balance;
an OP bill prints *Full paid* or *Hold* in place of the payer. Please check especially "அனுமதிக் காலம்" for the *stay*, "இடைக்கால பில்" for an *interim bill* and the word for *Hold*, a bill with money still to be paid.

| # | Key | English | Tamil | OK? |
|---|---|---|---|---|
| 1 | `doc.bill.pay_mode` | Pay mode | செலுத்திய முறை | |
| 2 | `doc.bill.pay_mode.full_paid` | Full paid | முழுமையாகச் செலுத்தப்பட்டது | |
| 3 | `doc.bill.pay_mode.hold` | Hold | நிறுத்திவைப்பு (தொகை நிலுவை) | |
| 4 | `doc.bill.mobile` | Mobile | மொபைல் | |
| 5 | `doc.bill.opd_number` | OPD no. | வெளிநோயாளி (OPD) எண் | |
| 6 | `doc.bill.ipd_number` | IPD no. | உள்நோயாளி (IPD) எண் | |
| 7 | `doc.bill.doctor` | Doctor | மருத்துவர் | |
| 8 | `doc.bill.department` | Department | துறை | |
| 9 | `doc.bill.procedure` | Procedure done | செய்யப்பட்ட சிகிச்சை முறை | |
| 10 | `doc.bill.discharge_advised` | Discharge advised | டிஸ்சார்ஜ் அறிவுறுத்தப்பட்டது | |
| 11 | `doc.bill.bed_moved` | {bed} (earlier: {earlier}) | {bed} (முன்பு: {earlier}) | |
| 12 | `doc.bill.net_amount_this_bill` | Net amount (this bill) | நிகரத் தொகை (இந்த பில்) | |
| 13 | `doc.bill.stay.title` | Stay summary: the whole stay | அனுமதிக் காலச் சுருக்கம்: முழுக் காலமும் | |
| 14 | `doc.bill.stay.bill` | Bill | பில் | |
| 15 | `doc.bill.stay.services` | Services | சேவைகள் | |
| 16 | `doc.bill.stay.this_bill` | this bill | இந்த பில் | |
| 17 | `doc.bill.stay.interim_bill` | interim bill | இடைக்கால பில் | |
| 18 | `doc.bill.stay.charges` | Overall hospital charges for the stay | முழு அனுமதிக் காலத்திற்கான மொத்த மருத்துவமனைக் கட்டணம் | |
| 19 | `doc.bill.stay.advances` | Advances received | பெறப்பட்ட முன்பணம் | |
| 20 | `doc.bill.stay.less_payer` | Less: payable by {payer} | கழிவு: {payer} செலுத்த வேண்டியது | |
| 21 | `doc.bill.stay.debit_notes` | Add: debit notes | கூட்டல்: டெபிட் நோட் | |
| 22 | `doc.bill.stay.less_advances` | Less: advances received | கழிவு: பெறப்பட்ட முன்பணம் | |
| 23 | `doc.bill.stay.advance_refunded` | Add: advance refunded | கூட்டல்: திருப்பித் தரப்பட்ட முன்பணம் | |
| 24 | `doc.bill.stay.less_payments` | Less: other payments | கழிவு: பிற செலுத்தல்கள் | |
| 25 | `doc.bill.stay.balance` | Balance to pay for the stay | முழு அனுமதிக் காலத்திற்குச் செலுத்த வேண்டிய மீதி | |
| 26 | `doc.bill.stay.balance_words` | Balance to pay for the stay: {words} | முழு அனுமதிக் காலத்திற்குச் செலுத்த வேண்டிய மீதி (எழுத்தில்): {words} | |
| 27 | `doc.bill.sign_billed_by` | Billed by | பில் தயாரித்தவர் | |
| 28 | `doc.bill.sign_checked_by` | Checked by | சரிபார்த்தவர் | |
| 29 | `doc.bill.sign_cashier` | Cashier | காசாளர் | |
| 30 | `doc.bill.reception_copy` | Reception copy | வரவேற்பு நகல் | |
| 31 | `doc.bill.balance_due_words` | Balance due: {words} | செலுத்த வேண்டிய மீதித் தொகை (எழுத்தில்): {words} | |
| 32 | `doc.bill.paid_by_patient_words` | Paid by patient: {words} | நோயாளி செலுத்தியது (எழுத்தில்): {words} | |
| 33 | `doc.bill.stay.pharmacy` | Pharmacy for the whole stay | முழு அனுமதிக் கால மருந்தகம் | |
| 34 | `doc.bill.stay.ward_medicines` | Medicines issued to the ward (in the charges above) | வார்டுக்கு வழங்கப்பட்ட மருந்துகள் (மேலே உள்ள கட்டணத்தில் அடங்கும்) | |
| 35 | `doc.bill.stay.counter_bill` | Pharmacy counter credit bill {number} | மருந்தக கவுண்டர் கடன் பில் {number} | |
| 36 | `doc.bill.stay.counter_note` | The counter credit bills are the pharmacy's own invoices and show what is still due on them. | கவுண்டர் கடன் பில்கள் மருந்தகத்தின் சொந்த பில்கள்; அவற்றில் செலுத்த வேண்டிய மீதி இங்கே காட்டப்படுகிறது. | |
| 37 | `doc.bill.stay.add_pharmacy` | Add: pharmacy counter credit bills | கூட்டல்: மருந்தக கவுண்டர் கடன் பில்கள் | |
| 38 | `doc.bill.stay.total` | Overall total for the stay | முழு அனுமதிக் காலத்திற்கான மொத்தத் தொகை | |
| 39 | `doc.bill.stay.net_refund` | Net refund for the stay, both counters together | முழு அனுமதிக் காலத்திற்கான நிகரத் திருப்பித் தொகை, இரண்டு கவுண்டர்களும் சேர்த்து | |
| 40 | `doc.bill.stay.pay_at_billing` | Pay at the billing counter | பில்லிங் கவுண்டரில் செலுத்த வேண்டியது | |
| 41 | `doc.bill.stay.refund_at_billing` | Refund at the billing counter | பில்லிங் கவுண்டரில் திருப்பித் தரப்படும் தொகை | |
| 42 | `doc.bill.stay.pay_at_pharmacy` | Pay at the pharmacy counter | மருந்தகக் கவுண்டரில் செலுத்த வேண்டியது | |
| 43 | `doc.bill.abstract` | Abstract | சுருக்கம் | |
| 44 | `doc.bill.head.general` | General | பொது | |
| 45 | `doc.bill.head.lab` | Lab | ஆய்வகம் | |
| 46 | `doc.bill.head.pharmacy` | Pharmacy | மருந்தகம் | |
| 47 | `doc.bill.head.rooms` | Rooms | அறைகள் | |
| 48 | `doc.bill.head.imaging` | X-ray and scan | எக்ஸ்-ரே மற்றும் ஸ்கேன் | |
| 49 | `doc.bill.head.total` | {head} total | {head}: மொத்தம் | |
| 50 | `doc.bill.head.ward_total` | Issued to the ward | வார்டுக்கு வழங்கப்பட்டவை | |
| 51 | `doc.bill.head.ward` | Pharmacy: issued to the ward | மருந்தகம்: வார்டுக்கு வழங்கப்பட்டவை | |
| 52 | `doc.bill.consultation_bill` | Consultation bill | ஆலோசனை பில் | |
| 53 | `doc.bill.investigation_bill` | Investigation bill | பரிசோதனை பில் | |
| 54 | `doc.bill.op_bill` | OP bill | வெளிநோயாளி (OP) பில் | |
