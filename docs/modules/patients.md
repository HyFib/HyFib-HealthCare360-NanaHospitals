# Patients module: privacy rules for documents and visitor passes

- `GET /api/v1/patients/{id}/documents`, `POST /api/v1/patients/{id}/documents` (attaching) and
  `DELETE /api/v1/patients/documents/{id}` follow the chart rule (`PatientAccessGuard.EnsureCanOpenDocumentsAsync`, which
  applies `EnsureCanOpenChartAsync`): a record in a sensitive category (HIV, mental health, MTP, sexual violence) the user
  does not hold, or a restricted (VIP) record, is refused with 403 `patient.restricted`, so nothing of the documents
  shows. Files by id (`/api/v1/files/{id}`, `/meta`) follow the same rule, judged by the record kept when the file's patient
  was merged (`EnsureCanOpenDocumentsOfRecordKeptAsync`). `POST /api/v1/files` with category `patient-document` (what the
  Documents tab sends) and a `patientId` the user may not open is refused before anything is stored. Uploads of other
  categories (the lab's outside reports, cardiology studies, insurance pre-authorisation and claim attachments, signed
  LAMA/DAMA and consent forms) are not checked there: those screens are served by their own modules under their own rules
  (the VIP-only serve rule), so a lab technician or the insurance desk can still upload for a patient in a sensitive category. The staff app hides the attach form when the documents answer `patient.restricted`.
- The refusal of the documents is one neutral text, "This record is restricted: only staff allowed to open it can see this.",
  naming no category, document or role (the chart's own message, which names the category, is unchanged). The
  break-the-glass sentence is added, and `breakGlassAvailable` is true, only for a user who holds `patients.break_glass`.
- Who can break the glass: doctors and nurses by default (`patients.break_glass`, audited as critical). The front office and
  the insurance desk cannot, so for them documents of a restricted or sensitive record stay hidden.
- `GET /api/v1/front-office/visitor-passes` shows a restricted (VIP) patient's name as initials ("R. K. S. (restricted)")
  to a user who may not open restricted records (no `patients.restricted.read`, no break-the-glass for that patient). A
  pass of a patient merged into a restricted record is judged by the record kept, following the merge links to the end of the
  chain, at most 10 hops (`PatientAccessGuard.RecordKeptAsync`, `HiddenNamesAsync`). The staff app prints the pass from this response.
- The UHID stays in the visitor passes and in the privacy-request register, as patient search and the visit list show it:
  the masking of a restricted patient hides the name, not the UHID (the breach list keeps the masked phone and the has-email flag, as patient search does).

See also [privacy.md](privacy.md) and the restricted records in [SECURITY.md](../security/SECURITY.md).
