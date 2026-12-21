# Print templates (how every document prints)

Platform feature: `src/server/HyFib.HealthCare360.Platform/Documents/`: `PrintTemplates.cs` (the options, their rules
and the catalogue of kinds and types), `DocumentTemplates.cs` (variants, versions and which one a document prints with),
`DocumentPrinter.cs`, `DocumentCopies.cs` and `IssuedDocuments.cs` (the choice made at print time, the copies and the
issued-document register), `DocumentTemplateEndpoints.cs` and `TemplatePreview.cs` (the API and the preview) · tables
`platform.document_templates`, `platform.document_template_versions` and `platform.issued_documents` (migration
`TplDocumentTemplates`) · screen **Hospital setup → Print templates** (`/setup/print-templates` in the staff app) ·
permission `admin.print.manage` (HospitalAdmin by default). SRS **HMS-04** (print templates in the configuration
centre), **UX-09** (print-ready documents with the facility letterhead) and **TPL-01 to TPL-08** (revision 2.3: the
hospital asked that "template configuration should be available on the each document generation - bills, receipts,
invoices, discharge summary, test results and etc.").

Every document HC360 prints or turns into a PDF prints with a template: how the hospital wants that type of document
on paper. A template is a set of bounded, typed options (the letterhead, the paper, margins, text size, header and
footer lines, which optional sections print, signatories, copies). It never holds markup or styles: the layout of each
document stays in the code, the one the hospital checked (ADR-012).

## Kinds, types and variants

Documents are grouped in eight **kinds** (`PrintTemplateCatalog.All`), and each document the server makes, or the staff
app prints as a financial document, is of a finer **type** (`PrintTemplateCatalog.Types`) with a template slot of its
own. A type with no template of its own prints with its kind's.

Each kind and type has named **variants** ("Standard", "Pre-printed stationery", "Office copy"), each for every
facility or for one. Every save of a variant adds a **version**: the versions before it stay exactly as they were (the
database refuses to change or delete one), with who saved each and when, and what changed when they said. A variant is
**taken out of use**, never deleted, and can be put back in use. Of a type's variants in use, one may be the
**default** of each facility and one the default of every facility; documents print with the default unless staff
choose another variant when they print. A variant's name is unique among its type's variants for the same facility (or
for every facility).

| Kind | Name | Types (key: documents) | Paper | Register |
|---|---|---|---|---|
| `bill` | Bills | `bill.op` OP bills · `bill.ip` IP final bills · `bill.interim` IP interim and running bills · `credit-note` credit notes and sales returns | A4 or Letter | every type |
| `receipt` | Receipts and refund vouchers | `receipt.payment` payment, advance and settlement receipts, and the A4 receipt of an online payment a patient downloads from the portal (made by the server) · `receipt.refund` refund vouchers | per counter (80 mm, A4, A5); vouchers A4 or Letter | every type |
| `sales-invoice` | Pharmacy and canteen bills | `invoice.pharmacy` pharmacy sales invoices | 80 mm | `invoice.pharmacy` |
| `report` | Reports | `report.lab` · `report.radiology` · `report.cardiology` · `report.checkup` (health check-up reports) | A4 or Letter | no |
| `prescription` | Prescriptions | (none: prescriptions print as the kind) | A5, A4 or Letter | no |
| `clinical-note` | Clinical notes | `clinical.discharge-summary` · `certificate.medical` · `certificate.fitness` · `certificate.mlc` (MLC record and intimation) · `certificate.wound` · `certificate.court` (reports to the police and court) | A4 or Letter | no |
| `purchase` | Purchase orders and goods receipts | `purchase.order` · `purchase.grn` | A4 or Letter | no |
| `other` | Other documents | `certificate.birth` · `certificate.death` · `certificate.record-copy` · `form.mtp` · `form.f` (PCPNDT) · `report.mis` (the PDF of every MIS, pharmacy and front-office report) · `report.adr` · `report.mvpi` · `slip.body-release` · `rate-list` | A4 or Letter | no |

The kinds also set what the staff app prints itself with no type of its own: the 80 mm counter bill and the IP running
bill (`bill`), canteen bills (`sales-invoice`), consultation summaries and operation notes (`clinical-note`), and the
day-end and other reports, ward, store and CSSD slips, admission and appointment slips, visitor passes, lists and
statements (`other`). No HC360 document prints as a medical or fitness certificate yet: their slots are ready for when
one does. The staff app prints the purchase order and the goods receipt itself, each with its type's template
(`purchase.order`, `purchase.grn`), else the `purchase` kind's.

Not covered by a template: labels (medicine, sample, pack and asset labels), wristbands, the UHID card and the token
slip, which are too small for a letterhead; the landscape quality scorecard; payslips and the DPDP data summary, which
name the facility the record belongs to; Form 16 and 16A, whose layout the Income Tax Rules fix.

## Which template a document prints with

When staff choose no variant, a document of a type prints with the first of these that exists (`TemplateResolution`):

1. the type's default variant for the document's facility;
2. the type's default for every facility;
3. its kind's default for the facility;
4. its kind's default for every facility;
5. the built-in defaults: the letterhead printed with the logo, the usual paper, margins and text size, every section,
   one copy, no closing note.

A variant staff choose must be in use, of the document's type or its kind, and for the document's facility or every
facility: an unknown variant is 404, one the document may not print with is 422 `document.template_not_applicable`.
Whichever it is, the template is read within the rules of the document's own type (a kind's template that hides a
section the type's law asks for still prints it).

A variant taken out of use is no longer offered or printed with: documents fall back down the list. Reprints of
financial documents issued with one of its versions still print with that version.

## The options (`PrintTemplate`) and their rules (`PrintTemplateRules`)

| Option (JSON) | What it does | Rule; error field |
|---|---|---|
| `letterhead` | `Printed`: HC360 prints the letterhead. `Preprinted`: the hospital's stationery, so the letterhead is left off and blank space kept. `None`: plain paper, no letterhead and no space kept (an office copy). On both of the last two, what the law asks a document to carry (GSTIN and PAN on a tax invoice, a doctor's block) still prints | One of the three; `Preprinted` only where the type allows it (never on 80 mm rolls); `letterhead` |
| `topSpaceMm`, `bottomSpaceMm` | Blank space at the top and foot of every page for the stationery's letterhead and footer | 0 to 80 mm; kept only on pre-printed paper; `topSpaceMm`, `bottomSpaceMm` |
| `showLogo` | The logo beside the hospital's name, or left off | — |
| `marginTopMm`, `marginSideMm`, `marginBottomMm` | The page margins; blank for the document's usual ones (A4 and Letter 12, 12, 16 mm; A5 10, 10, 14 mm) | 5 to 40 mm, or blank; each its own field |
| `paper` | A4, A5, Letter or the 80 mm roll, where the type offers them; null for its usual paper | One of the type's papers; `paper` |
| `landscape` | Landscape, portrait, or (null) the document's own orientation | An 80 mm roll prints upright; `landscape` |
| `baseFontSizePt` | The text size; the whole page scales with it. Null for the house style's 10 pt | 8 to 14 pt, or blank; `baseFontSizePt` |
| `headerLines` | Plain-text lines centred under the letterhead ("24-hour emergency: 020 2345 6789"), also on plain and pre-printed paper | At most 3, each at most 120 characters on one line; `headerLines` |
| `footerText` | A plain-text line at the foot of every page, above the running footer | At most 200 characters on one line; `footerText` |
| `closingNote` | Plain text at the end of the document (terms, a thank-you line); line breaks kept | At most 500 characters, text and line breaks only; `closingNote` |
| `hiddenSections` | The optional sections of the type left out | Only the type's optional sections (below); a statutory one is refused; `hiddenSections` |
| `signatories` | Signature blocks at the end of the document: a label ("Authorised signatory", "Pathologist") with an optional name and designation | At most 4; label required, at most 60 characters; name and designation at most 100; `signatories` |
| `copies` | How many copies one print makes, each starting on a new page | 1 to 3; at most 2 for a tax invoice for services; `copies` |
| `copyLabels` | The label printed at the top of each copy ("Patient copy", "Office copy") | At most 3, each at most 60 characters; refused where the law names the copies; `copyLabels` |
| `reprintWatermark` | The word printed across a reprint; null for `DUPLICATE` | At most 30 characters on one line, and never the word ORIGINAL; `reprintWatermark` |

Texts are trimmed and blank means none; no text may hold control characters (a closing note may hold line breaks), and
everything printed is HTML-encoded. A variant's name is at most 100 characters and a version's note at most 200; a
second variant of the same name for the same type and facility is 409 `document_template.name_taken`. A stored value
that breaks a rule (set before a rule existed, or by hand) prints as near to it as the rules allow (`Normalize`): spaces
and margins clamped, texts and lists cut to their limits, an unknown paper or section dropped, a statutory section
printed. A document is never refused because of its template.

### Sections

| Types | Always printed (statutory) | A template may leave out |
|---|---|---|
| `bill` and its bill types | GSTIN and PAN of the hospital; recipient, state and place of supply; HSN/SAC codes; GST breakup (CGST, SGST, IGST); stent and implant details (NPPA) | payments received; amount in words; tariff, package and co-pay; notes on the bill; signature lines |
| `credit-note` | GSTIN and PAN; recipient and place of supply; GST breakup; authorised signatory (CGST rule 53) | — |
| `receipt.payment` | GSTIN and PAN | amount in words; notes on the receipt; signature lines (A4) |
| `receipt.refund` | GSTIN and PAN; signatures of the patient and the cashier | amount in words |
| `invoice.pharmacy` | GSTIN and PAN; buyer and place of supply; HSN codes; GST breakup; prescriber and prescription of Schedule H, H1 and X medicines | payments received |
| `prescription` | Schedule H1 and X tags; prescriber's signature | — (the advice, follow-up and QR code always print) |
| `report`, `report.lab`, `report.radiology`, `report.cardiology` | signatories of the report; its notices (partial, amended or auto-verified, as NABL asks) | the end-of-report line (the QR code that proves a report genuine always prints) |

A type not listed has no sections to choose.

### Copies (CGST rule 48) and their labels

A tax invoice is made in the copies rule 48 of the CGST Rules names, and their labels replace the template's: the
bills (services) in duplicate, `ORIGINAL FOR RECIPIENT` and `DUPLICATE FOR SUPPLIER`; the pharmacy invoice (goods) in
triplicate, with `DUPLICATE FOR TRANSPORTER` between them and `TRIPLICATE FOR SUPPLIER` last. A print makes the
template's number of copies unless staff choose one copy or all of them. Other documents print the template's copies
with its labels.

| Copy key (`?copy=`) | Prints |
|---|---|
| (none) | The template's number of copies |
| `recipient`, `transporter`, `supplier` | That copy of a tax invoice |
| `1`, `2`, `3` | That copy of any other document |
| `all` | Every copy |

A copy the document does not have is 422 `document.copy_unknown`. On the original of a financial document the first
copy says `ORIGINAL` (beside its label: `ORIGINAL · Patient copy`); on a reprint every copy carries the reprint word
instead (`DUPLICATE FOR RECIPIENT`, `DUPLICATE · Office copy`), and none says it is the original. A print that issues
nothing (an estimate from a draft bill) carries the template's labels alone, and no tax invoice copy labels.

## The issued-document register (`platform.issued_documents`)

A financial document (a type marked *Register* above) is entered in the register the first time it prints: its type,
the record it was printed from, its number, the facility, the template version it printed with (null for the
built-in defaults), when and by whom, and the SHA-256 of the HTML it printed. That first print is the **original**.

Every later print is a **reprint**: it prints with the version the original printed with, whatever the template has
become since (a variant chosen for a reprint is not used), with the reprint word across every page and, at the top of
each copy, *"DUPLICATE · REPRINT 2 of a document first issued on 2 Dec 2026, 10:14 am · printed on 5 Dec 2026, 4:30 pm
by R. Kumar. This is not the original."* The register counts the reprints and keeps when and by whom the last was made.

- **One original.** The unique key on (type, record) decides: two first prints at the same moment insert one line, and
  the other print becomes the first reprint (`INSERT … ON CONFLICT DO NOTHING`). A reprint is counted in one `UPDATE`,
  so two at once are both counted.
- **Kept as issued.** The database refuses to delete a line or change anything but the reprint count (which only goes
  up) and the last reprint's time and user.
- **Audited.** The original writes `document.issued` (number, template, version, SHA-256, copies), each reprint
  `document.reprinted` (its number, the original's time, the template version), both in the patient's access log.
- **Which prints issue.** A finalized bill's A4 print or PDF (`bill.op`, `bill.ip`, `bill.interim`) and a credit note's.
  A draft bill prints an estimate, never issued. A bill cancelled or refunded before it was ever printed prints
  unmarked, as no original of anything; once issued, it prints as a reprint.
- **A cancelled print is not counted.** The server enters a print when it makes the page, and no line is ever taken back.
  So in HC360 Desktop the staff app has the printer chosen first, and closing the print dialog asks the server for
  nothing. A browser does not say whether its print dialog was cancelled, so there, and on an HC360 Desktop from before
  this, a cancelled print still counts, as does a page the printer then fails to print.

## Choosing at print time

Every document and PDF endpoint of the server takes two optional query parameters (`DocumentChoice`): `?template=` a
variant's id and `?copy=` a copy key. Without them the document prints with its default and the template's copies. The
staff app asks what there is to choose from with `GET /api/v1/print/templates/{type}`, which every member of staff may
read: the variants the document may print with at their facility, the default first, and its copies.

Wherever the staff app prints a server document (`DocumentButtons` with a `documentType`), it offers a **Template**
list when two or more variants apply, and a **Copies** list when the document makes two or more copies (each copy, or
all). The bill's workspace offers the same lists beside Print and PDF. Until the choices load, or if they cannot be
read, the document prints with its defaults. Screens that print a server document with no list yet (the MvPI and ADR
reports, the birth and death reports, the wound certificate, the record copy certificate, the MLC record, the body
release slip, the prescriptions list, the encounter's documents) print with the defaults.

The MIS report PDFs (`report.mis`) print with their template, but take no choice: the report export's own query
parameters are the report's filters.

## The A4 bill and the CGST rules (TPL-05)

- **Title by the supply** (rules 46, 46A and 49): *Tax invoice* when any line carries GST; *Bill of supply* when none
  does (most healthcare services are exempt); *Invoice-cum-bill of supply* when GST is charged on some lines and others
  are exempt, to a recipient not registered for GST. IP bills add *IP bill* or *IP final bill*; a draft is an
  *Estimate*.
- **Recipient** (rule 46(d), (e), (m), (o)): a bill whose payer is registered for GST names the payer, its GSTIN and
  address and the state of its GSTIN; otherwise the patient named on the bill, with the state of the place of supply. A
  tax invoice prints the place of supply as *State (code)* and *Tax payable on reverse charge: No* (a hospital's
  supplies never are).
- **HSN/SAC and the GST breakup** print on every tax invoice, and **the copies** are the rule 48 ones above.

## Upgrade from the settings

Before revision 2.3 each kind's template was a setting, `print.<key>`, hospital-wide or for one facility. On upgrade,
`DocumentTemplateSeeder` makes each of them, as stored, version 1 of a variant named *Standard*, the default of its kind
for every facility or for that facility, so every document prints as it did. A kind that has had a variant is left
alone, even when all of them have since been taken out of use. Saving a `print.<key>` setting in Administration ›
Settings is refused from then on (*Print templates are set in Hospital setup › Print templates, where each change is
kept as a version*); the old values stay where they were and are not read again.

The old endpoints, `/api/v1/admin/print-templates`, still answer for any client that uses them: a save is a new version
of the kind's default variant (made the *Standard* variant again when it had none), and removing a facility's own takes
that default out of use. They write `print.template.changed`. The staff app no longer calls them.

## Endpoints

| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/api/v1/admin/document-templates` | admin.print.manage | → `DocumentTemplateCatalogDto {facilityId, facilityName, facilityCount, types}`: every kind and type with its rules (`papers`, `allowsPreprinted`, `sections`, `statutoryCopies`, `registered`, `printedByStaffApp`), its variants for every facility and the user's facility, and `printsWith`, the variant it prints with there (null for the built-in defaults) |
| GET | `…/variants/{id}` | admin.print.manage | → `DocumentTemplateDetail {variant, template, versions}`, the versions newest first with who saved each, when and why |
| GET | `…/variants/{id}/versions/{number}` | admin.print.manage | → `DocumentTemplateVersionDetail {version, template}` |
| POST | `…/{type}/variants` | admin.print.manage | `{name, forThisFacility, template, makeDefault, note}` → 201 with the detail; 400 with the field errors above; 404 for an unknown type; 409 `document_template.name_taken`; 422 `facility.required` |
| PUT | `…/variants/{id}` | admin.print.manage | `{name (null keeps it), template, note, version}` → the detail, with the new version; 409 when someone saved it since (REL-04) |
| POST | `…/variants/{id}/default` | admin.print.manage | `{version}` → the detail; the variant becomes the default for its facility (or every facility); 422 `document_template.inactive` for one out of use |
| POST | `…/variants/{id}/deactivate`, `…/activate` | admin.print.manage | `{version}` → the detail |
| POST | `…/preview` | admin.print.manage | `{documentType, template, reprint, copy}` → `PrintableDocumentDto`: sample data under the facility's letterhead as the template prints it, with its sections, copies and (for a financial document) the original's or a reprint's marks |
| GET | `/api/v1/print/templates/{type}` | any staff member | → `DocumentTemplateChoices {documentType, name, variants, copies, registered}`; 403 `print.staff_only` for patients; 404 for an unknown type |
| GET | `/api/v1/print/letterhead` | any staff member | → `PrintLetterheadDto`: the facility's letterhead, the logo as a data: URI, the default template of each kind (`templates`) and of each type the staff app prints itself (`types`: `receipt.payment`, `receipt.refund`, `invoice.pharmacy`, `purchase.order`, `purchase.grn`) |

A template is stored as JSON in words (`{"letterhead":"Preprinted","topSpaceMm":38,…,"hiddenSections":["payments"],
"copies":2}`). Admin audit events: `print.template.created`, `print.template.saved` (with the template and the note),
`print.template.default_set`, `print.template.deactivated` and `print.template.activated`; data events
`document.issued` and `document.reprinted`.

## How documents use it

- **Server.** A document endpoint prints through `DocumentPrinter`: `PrintAsync` (or `PrintOrProblemAsync`) for a
  document no register keeps, `IssueAsync` for a financial one. It resolves the template, has `DocumentAssets` give it
  to the document while it is built (`DocumentAssets.Use`; a document asks with `LetterheadAsync(facilityId, type, ct)`
  or `TemplateAsync`), and sets the copies' labels and the reprint marks. `PrintableDocument` applies the paper,
  orientation, margins (plus the stationery's spaces), text size, footer line, signatories and closing note, and prints
  each copy on its own pages; `DocumentParts.Letterhead` prints the letterhead or leaves it off, and the header lines.
  Each document leaves out the optional sections its template hides.
- **Staff app.** `useLetterhead()` reads `/api/v1/print/letterhead`; a print starts with
  `letterheadHtml(letterhead, templateFor(letterhead, kind, type))` and passes `template` to `printDocument`, which
  applies the margins, text size, closing note and footer line. `templateFor` takes the type's template when the app
  prints one (`receipt.payment`, `receipt.refund`, `invoice.pharmacy`, `purchase.order`, `purchase.grn`), else the
  kind's, and `showsSection` leaves out what the template hides: a receipt's amount in words, notes and (A4) signature
  lines, a refund voucher's amount in words, a pharmacy invoice's payments. Until the letterhead arrives,
  prints show the facility's name with the defaults. A server document is printed or downloaded through
  `printServerDocument` / `downloadServerPdf` (`src/lib/documents.ts`), which add the variant and copy chosen.

## When a change applies

The server's documents follow a change from the next document made (templates are read when the document is). A
reprint of a financial document never follows it: it keeps to its original's version. The staff app's own prints read
the templates with the letterhead, kept for 10 minutes, and the lists of variants, kept for 5: the administrator's own
screens follow at once, other workstations within those times or on signing in again.

## The patient's language (PP-06)

The server's documents are made in one of the languages HC360 writes for patients (`PatientLanguages`: English and
Hindi). Only the document's own words change (titles, labels, headings, notes, "Page 1 of 2"); names, medicines,
doses, test names and values, units, codes (UHID, SAC, ICD-10, GSTIN), dates, amounts and whatever staff typed print
as they are. The amount in words on a bill stays in English.

| Copy | Language |
|---|---|
| Printed or downloaded by staff (`GET …/document`, `GET …/pdf`) | English |
| Downloaded from the portal (`GET /api/v1/portal/…/pdf`) | The request's: the language chosen in the portal (`X-HC360-Language`); without one, the preferred language on the signed-in patient's record when it is English or Hindi, then Accept-Language, then English |
| Sent with a message (`INotificationDocumentSource`) | The preferred language on the document's patient's record, else English |
| The prescription, wherever it goes | English with the patient's language after every label (ERX-04): Tamil when their record says Tamil, Hindi for everyone else; and the directions in that language under each medicine |

Each document takes a `DocumentText` (`Platform/Documents/DocumentText.cs`) and reads its words from the patient text
catalogue (`Platform/Localization/Resources/patient-texts-{en,hi,ta}.json`, keys `doc.*`). The page's `lang` is the
document's language (the bilingual prescription is `en`, its Hindi or Tamil marked `lang="hi"` or `lang="ta"`). A bill's legal title keeps its
English in brackets ("कर बीजक (Tax invoice)").

**Hindi and Tamil fonts.** A document with any Devanagari in it (a Hindi document, the prescription, a name typed in
Devanagari) carries Noto Sans Devanagari, regular and bold, as `@font-face` rules with `data:` URIs (about 135 KB; the page's
content security policy already allows `font-src data:`), limited by `unicode-range` to the Devanagari blocks, so Latin
text keeps Segoe UI. The family is `HC360 Devanagari`, listed after Segoe UI and before Nirmala UI in the house style.
A document with Tamil in it carries Noto Sans Tamil the same way (family `HC360 Tamil`, about 36 KB), and one with
both scripts carries both. An English document carries no font. The browser (Edge for the PDF, the workstation's for a print) lays the text out
with HarfBuzz, which forms conjuncts and places the vowel signs; the PDF embeds the font's subset.

The font files are in `src/server/HyFib.HealthCare360.Platform/Documents/Fonts`: Noto Sans Devanagari 2.007 by the Noto
Project Authors under the SIL Open Font License 1.1 (`OFL.txt` beside them; no Reserved Font Name). They were made
from the variable font in `google/fonts` (`ofl/notosansdevanagari/NotoSansDevanagari[wdth,wght].ttf`) with fontTools:
instanced at weight 400 and 700 and width 100 (names updated), cut down to U+0900–097F, U+1CD0–1CFF, U+200C–200D, U+20B9, U+25CC,
U+A830–A839 and U+A8E0–A8FF with every OpenType layout feature kept, and saved as WOFF2. The OFL allows this; the
font may be redistributed with HC360 and the licence must go with it. Noto Sans Tamil was made the same way from
`ofl/notosanstamil/NotoSansTamil[wdth,wght].ttf` (SHA-256 `aa3a9b32…cf88`), cut down to U+0964–0965, U+0B80–0BFF,
U+11FC0–11FFF, U+200C–200D and U+25CC; its copyright line is in the same `OFL.txt`.

The Hindi text is listed for the hospital's review in [../requirements/hindi-review.md](../requirements/hindi-review.md),
the Tamil text in [../requirements/tamil-review.md](../requirements/tamil-review.md).

## Not yet built

- The staff app's own financial prints (payment receipts, refund vouchers, pharmacy invoices) are not entered in the
  register, so their reprints are not marked; the server's `DocumentPrinter.IssueForStaffAppAsync` is ready for the
  endpoints they will need. The pharmacy invoice names a registered buyer with its GSTIN and address, the place of
  supply as *State (code)* and *Tax payable on reverse charge: No*, but the staff app makes none of its rule 48 copies;
  the payment receipts print no recipient, place of supply or reverse-charge line.
- Copies sent to patients (portal downloads, messages) print with the defaults and are not entered in the register.
- The other screens listed under *Choosing at print time* offer no lists yet.

## Tests

Unit: `DocumentTemplateTests` (Platform.Tests: the options and their rules, statutory sections, the types and their
fallback, the copies and their labels, how a document prints them), `PrintTemplateTests` (Platform.Tests), the template
tests in `BillDocumentTests` (sections, the recipient, the title by the supply), `PrescriptionDocumentTests` and
`LabReportDocumentTests`. Integration: `DocumentTemplateTests` (who may keep templates, versions, the default and its
fallback, the preview, documents printed with the variant and copy chosen), `IssuedDocumentTests` (a bill printed with
the variant chosen, its reprints with its original's version after the template changed, two first prints at once
leaving one original) and `PrintTemplateTests` (the old endpoints). Web: `packages/core/src/print/letterhead.test.ts`,
`modules/print-templates/*.test.*`, `lib/DocumentButtons.test.tsx`, `lib/documents.test.ts` and the print tests of
billing, pharmacy, purchase, canteen and EMR. The patient's language: `PatientLocalizationTests` (Platform.Tests: every text in
every language, the font, the page numbers), the Hindi tests in `BillDocumentTests`, `PrescriptionDocumentTests`
(bilingual labels), `DischargeSummaryDocumentTests`, `LabReportDocumentTests` and `RadiologyReportDocumentTests`.
