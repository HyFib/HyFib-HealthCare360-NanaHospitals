# Analytics module (MIS reports, executive KPIs, dashboards, scheduled e-mails, BI extracts)

Project: `src/server/Modules/HyFib.HealthCare360.Modules.Analytics` · schema `analytics` · reads every module's tables
through the shared `HospitalDbContext` (read-only, `AsNoTracking`), owns only its own five tables.
Covers SRS **MIS-01..05** (report catalogue, operational, financial, clinical and stock reports, Excel/CSV/PDF
export) and **BI-01..05** (executive dashboard, saved dashboards, drill-down, scheduled delivery, read replica, and
scheduled data extracts for external BI tools such as Power BI, with data-refresh monitoring).

Staff app: `src/web/apps/staff/src/modules/analytics` (manifest section *Insights*) and
`src/web/apps/staff/src/routes/_app/analytics`. The executive dashboard outside the hospital is an app of its own,
`src/web/apps/executive` (see *The executive dashboard outside the hospital*).

The module also holds the **patient journeys** (the pipeline of where each patient is: their out-patient visit, casualty
stay, stay, operations and lab orders, and the board of patients in the hospital), a live read model over every module's records
that only this layer may read (see *Patient journeys*). Its screens are the front office's.

## Permissions

| Permission | Default roles | Purpose |
|---|---|---|
| `analytics.mis.read` | MisAnalyst, HospitalAdmin, Accountant | Operational reports (OP, IP, diagnostics, quality, people), stock reports, KPIs |
| `analytics.finance.read` | Accountant, HospitalAdmin | Revenue, collections, dues, discounts, refunds, doctor fees, pharmacy margin, stock value; revenue and collections KPIs |
| `analytics.pharmacy.read` | Pharmacist, FrontOffice, HospitalAdmin | The pharmacy and front office's purchase, sales, margin and tax reports, and the MIS, indent and stock reports ([pharmacy-reports.md](pharmacy-reports.md)) |
| `analytics.pharmacy.patients.read` | Pharmacist, FrontOffice, HospitalAdmin | The two pharmacy reports that list patients: the Schedule H register and patient-wise sales |
| `analytics.clinical.read` | HospitalAdmin, QualityManager, MrdOfficer | Operational/clinical reports **and the only way to open reports that list patients** |
| `analytics.consumables.read` | HospitalAdmin | The consumables by department report alone: give it to a role that needs this report and none of the others, such as a housekeeping in-charge. A reader of MIS or finance reports opens it without this |
| `analytics.dashboards.manage` | HospitalAdmin, MisAnalyst | Create, change, copy and delete dashboards |
| `analytics.schedules.manage` | HospitalAdmin, MisAnalyst | Scheduled report e-mails and their delivery files, and BI extracts |
| `analytics.kpi_targets.manage` | HospitalAdmin | Each KPI's target, amber and red thresholds and owner role for the signed-in facility |
| `analytics.executive.remote` | none: given by name | Sign in to the executive dashboard outside the hospital, which shows nothing without one of the next two. A platform permission (`PlatformPermissions.ExecutiveDashboard`), as sign-in goes by it |
| `analytics.executive.reports` | none: given by name | On that dashboard: the headline figures, and the reports, on top of the permissions above that open them at the hospital |
| `analytics.executive.monthly` | none: given by name | On that dashboard: the monthly report of out-patients, in-patients and discharges. Alone, nothing else there |

Every read endpoint needs *any* of the read permissions; each report then checks its own audience:

| Audience | Reports | Needs any of |
|---|---|---|
| Operations | OP, IP, diagnostics TAT, OT, dialysis, blood bank, quality, feedback | `mis.read`, `clinical.read` |
| Finance | revenue, collections, dues, discounts, refunds, doctor fees, pharmacy sales & margin; GST, TDS, payroll cost, insurance claims | `finance.read` |
| Stock | near-expiry, dead stock, purchase vs consumption | `mis.read`, `finance.read` |
| Consumables | consumables by department | `consumables.read`, `mis.read`, `finance.read` |
| Pharmacy MIS and stock (categories Mis and Stock) | the 13 stock reports, and the MIS reports other than the audit report: sales and purchase by product, top N, sold vs stock, HSN, manufacturer, free quantity | `pharmacy.read`, `mis.read`, `finance.read` |
| Pharmacy operations (categories Indent and Mis) | indent, transfer summary, requisition and dispatch status, and the pharmacy audit report (who did what, no patient) | `pharmacy.read`, `mis.read` |
| Pharmacy | purchase, sales, margin and tax reports; pharmacy sales & margin | `pharmacy.read`, `finance.read` |
| Pharmacy (patient-level) | Schedule H register, sales and returns by patient | `pharmacy.patients.read` |
| MIS | HR head count, attendance | `mis.read` |
| Clinical (patient-level) | adverse discharges register, critical values register, OT register | `clinical.read` |

Patient-level reports additionally always need `analytics.clinical.read` (the two pharmacy ones, `analytics.pharmacy.patients.read`), can never be scheduled or put on a dashboard,
and every page view and export is audited per patient (see *Audit*).

## How reports run

* **Catalogue** (`Reports/ReportCatalog.cs`): 97 report definitions, each a `ReportDescriptor` (id, title, category,
  description, **definition/formula text**, audience, parameters, columns, default chart, default sort, patient-level
  flag, max days) plus a query. The catalogue is pure data; the unit tests check ids, columns, charts and permissions.
* **Inputs** (`ReportParameterBinder`, unit-tested): only declared parameters are read; values are trimmed and capped at
  64 characters; ids must be GUIDs; choices must be in the list; numbers within min–max. Periods are named presets
  (`today, yesterday, last7Days, last30Days, thisWeek, lastWeek, thisMonth, lastMonth, thisQuarter, lastQuarter,
  thisFinancialYear, lastFinancialYear`) or `custom` with `from`/`to` (`yyyy-MM-dd`, from 2000-01-01, `to` ≤ today,
  `from` ≤ `to`, at most `maxDays` — 366 by default, 93 for the critical values register). Errors come back as a 400
  keyed by parameter (`period`, `from`, `to`, `departmentId`…).
* **IST**: all day boundaries are IST calendar days (UTC+05:30, fixed). SQL buckets instants with
  `(ts + interval '330 minutes')::date`; ranges are half-open UTC instants `[start of from, start of to + 1)`.
* **Facility scoping**: reports run in a `HospitalDbContext` whose current facility is the report's facility, so the
  named facility and soft-delete query filters apply to every table. `facilityId=all` (consolidated) is allowed only
  for users without a facility restriction (`canConsolidate` in the catalogue). Users restricted to some facilities
  can choose among those.
* **Query rules**: SQL projection only (no entity loading); aggregates use `count(*) FILTER`/`sum` in SQL; enum columns
  are stored as text and are **never ordered in SQL** (ordering happens in memory); every list is capped
  (5,000 rows for aggregate reports, 10,000 for patient lists, 250,000 raw measurements for TAT percentiles); a hit cap
  sets `truncated` and a note. Sorting and paging of the finished rows happen in memory (`ReportShaping`), so no client
  input ever reaches SQL.
* **Caching**: a run is cached for 60 s per report, facility and canonical inputs (patient-level reports are never
  cached); KPIs for 2 minutes per facility, period and audience.
* **Read replica** (BI-05, SCAL-03): when `ConnectionStrings:Analytics` (or the legacy `ConnectionStrings:Reporting`)
  is set, reports, KPIs and the report look-ups (departments, practitioners, payers, wards, stores, theatres) read from
  it with a 120 s command timeout, all through `ReportingDbContextFactory.RunAsync`. When the replica cannot be reached
  (refused, down, or no answer to the connection in time) or goes away during the read (a restart), the same read runs
  once on the primary. A query the replica answers with an error, or one that runs past the 120 s there, is not run
  again on the primary: the heavy reports the replica is for must not move to the wards' database, so the user sees
  the error and can try again.
  Results carry `dataSource` ("Reporting replica" / "Live database", or "Live database (reporting replica unavailable)"
  after a fallback, which is not cached, so the next run tries the replica again); `/status` reports replica lag.

## Endpoints

All under `/api/v1/analytics`, tag *Analytics*, except the patient journeys' two (tag *Patient journeys*, see
*Patient journeys*).

### Reports, KPIs and look-ups (any analytics read permission)

| Method | Path | Body / query → Response |
|---|---|---|
| GET | `/reports` | → `ReportCatalogueDto {categories[{id,label,count}], reports: ReportCatalogueItem[], periods[{value,label}], canManageDashboards, canManageSchedules, canSeePatientLevel, canConsolidate, dataSource}`; only reports the caller may open |
| GET | `/reports/{id}` | → `ReportCatalogueItem {id, title, category, categoryLabel, description, definition, parameters[{key,label,kind,required,defaultValue,choices,min,max,hint}], columns[{key,label,type,isPatientIdentifier}], chart{type,categoryKey,seriesKeys,timeSeries,topN}, containsPatientIdentifiers, canSchedule, maxDays}`; 403 when not allowed |
| POST | `/reports/{id}/run` | `RunReportRequest {parameters{key:value}, page, pageSize (≤ 500), sort, desc, chart}` → `ReportResultDto` |
| GET | `/reports/{id}/run` | the same with inputs as query parameters (`?period=lastMonth&departmentId=…&page=2&pageSize=50&sort=revenue&desc=true&chart=Pie`). The staff app uses this form: it is a read, so it is not stored by the idempotency layer |
| POST | `/reports/{id}/export?format=xlsx\|csv\|pdf` | `ExportReportRequest {parameters, sort, desc}` → file (`Cache-Control: no-store`); another format → 400 "Choose Excel (xlsx), CSV or PDF."; `pdf` → `application/pdf`, or 503 `pdf.unavailable` when the server cannot make PDFs; a PDF that leaves rows out carries the header `X-Report-Notice` (see *Exports*) |
| GET | `/reports/{id}/export?format=xlsx\|csv\|pdf&…inputs` | the same as a GET (browser downloads) |
| GET | `/kpis?from&to&facilityId` | → `KpiSet {from, to, previousFrom, previousTo, facilityName, kpis[], generatedAt, dataSource}`; default period = this month to date; max 366 days. Each KPI with a facility target carries `target {target, amber, red, prorated, status (Green, Amber, Red or null), ownerRole, dailyTarget}` (see *KPI targets*) |
| GET | `/kpi-definitions` | → `KpiDefinitionsDto {kpis[{key, label, unit, higherIsBetter, formula, source, target, audience, reportId, reportTitle}], reports[{id, title, category, categoryLabel, description, definition, containsPatientIdentifiers, canSchedule, kpiKeys[]}]}`: the KPIs the caller's dashboard shows and the reports they may open (BI-01..05). `reportTitle` is null when the caller may not open the KPI's report |
| GET | `/lookups/{kind}?search&facilityId` | `kind` = `facilities` (the caller's allowed facilities), `departments`, `practitioners`, `payers`, `wards`, `stores`, `theatres` → `LookupItem[] {id, code, name}` (≤ 200, active only) |
| GET | `/status` | → `AnalyticsStatusDto {dataSource, usesReplica, replicaLagSeconds, activeSchedules, lastDeliveryAt, failedDeliveriesLast7Days, checkedAt, activeExtracts, lateExtracts, failingExtracts, lastExtractRefreshAt}`; the three e-mail figures leave out extracts, which the last four cover (late and failing as in *BI extracts*) |

`ReportResultDto`: `reportId, title, category, from, to` (null for snapshot reports), `facilityName`,
`filters[{label,value}]` (inputs in words), `parameters` (canonical inputs as run — reuse them for export, drill-down
and schedules), `columns`, `rows` (one page, values aligned with `columns`: numbers, strings, `yyyy-MM-dd` for Date and
Month, ISO instants for DateTime), `rowKeys` (ids for drill-down), `totals` (whole report), `summary[{key,label,value,
type}]`, `chart {type, categoryKey, categoryLabel, categoryType, categories[], series[{key,label,type,values[]}],
timeSeries, keys[]}`, `drillDown {reportId, parameterKey, label, parameters}`, `notes[]`, `page, pageSize, totalRows,
truncated, sort, desc, generatedAt, dataSource, containsPatientIdentifiers, pdfNotice` (null unless the report has more
rows than a PDF lists: then what a PDF export will hold, for the export menu to show).

Charts: rankings show the top N categories (15 by default) and fold the rest into *Others* (only for additive series:
counts and money, never percentages); time series keep every point in order; a pie uses the first series.

Drill-down (BI-03): open `drillDown.reportId` with the row's key in `drillDown.parameterKey`, the same `period`/`from`/
`to`/`facilityId`, and the drill's fixed `parameters`. Built in: OP census → by doctor; bed occupancy → ward census;
ALOS → by consultant; discharge outcomes → adverse-discharge register (clinical users); revenue by department → revenue
by doctor; lab and radiology volume → by test/study; pharmacy sales by store → by medicine; HR head count → attendance.

### KPI targets (`/api/v1/analytics/kpi-targets`, all need `analytics.kpi_targets.manage`)

| Method | Path | Body → Response |
|---|---|---|
| GET | `/` | → `KpiTargetsDto {facilityName, roles[], kpis[{key, label, unit, higherIsBetter, monthly, formula, target: {target, amberThreshold, redThreshold, ownerRole, setByName, setAt, lastStatus, lastValue, lastCheckedAt, version} \| null}]}` for the signed-in facility |
| PUT | `/{key}` | `SaveKpiTargetRequest {target, amberThreshold, redThreshold, ownerRole, version}` → `KpiTargetItem`; no version on the first save (`FirstSaveCreates`), the loaded one after (409 when stale); 400 on `amberThreshold`/`redThreshold` when a threshold is on the good side of the target or red is not beyond amber, on `ownerRole` when no such role exists; 404 for an unknown KPI |
| DELETE | `/{key}?version=` | soft delete → 204 |

### Dashboards (`/api/v1/analytics/dashboards`)

| Method | Path | Permission | Body → Response |
|---|---|---|---|
| GET | `/` | any read | → `DashboardListItem[] {id, name, description, isShared, isTemplate, isMine, canEdit, ownerName, widgetCount, updatedAt, version}`: templates, the caller's own and shared ones |
| GET | `/{id}` | any read | → `DashboardDetail {…, widgets[{id, reportId, title, view, width, parameters, canView, reportTitle}]}`; `canView` is false for tiles whose report the viewer may not open |
| POST | `/` | dashboards.manage | `SaveDashboardRequest {name, description, isShared, widgets[{id, reportId, title, view, width, parameters}], version}` → 201 `DashboardDetail` |
| PUT | `/{id}` | dashboards.manage (owner; templates by any manager) | same body with `version` (409 on a stale version) |
| POST | `/{id}/copy` | dashboards.manage | personal, unshared copy of any visible dashboard → 201 |
| DELETE | `/{id}?version=` | dashboards.manage (owner; templates by any manager) | 204 |

Widget rules (validated on save): the report exists and the saver may open it; no patient-level reports; `view` ∈
`Bar, StackedBar, Line, Area, Pie, Table, Summary` (reports without a chart only `Table`/`Summary`); `width` ∈ 1 (a
quarter), 2 (half), 4 (full row); inputs must bind (they are stored in canonical form); at most 24 widgets. The layout
is stored as JSON (`dashboards.layout_json`, jsonb): `[{"id","reportId","title","view","width","parameters"}]`.

### Scheduled e-mails and BI extracts (`/api/v1/analytics`, all need `analytics.schedules.manage`)

| Method | Path | Body → Response |
|---|---|---|
| GET | `/schedules?destination=` | → `ScheduleDto[]`: the facility's schedules by name, at most 500; `destination` `Email` or `ExtractFolder` lists one kind (each screen asks for its own) |
| GET | `/schedules/{id}` | → `ScheduleDto {id, name, reportId, reportTitle, parameters, format, frequency, time, dayOfWeek, dayOfMonth, when, recipients, isActive, ownerName, isMine, nextRunAt, lastRunAt, lastStatus, lastError, version, destination, extractName, extractFile, lastSucceededAt, extractState}`; the last four are for extracts (`extractState`: `Waiting`, `Fresh`, `Late`, `Failing`, `Paused`; null for e-mails) |
| POST | `/schedules` | `SaveScheduleRequest {name, reportId, parameters, format: Xlsx\|Csv\|Pdf, frequency: Hourly\|Daily\|Weekly\|Monthly, time "HH:mm" (IST; only the minutes for hourly), dayOfWeek (weekly), dayOfMonth 1–28 or 31 = last day (monthly), recipients (1–20), isActive, destination: Email\|ExtractFolder (default Email), extractName}` → 201 |
| PUT | `/schedules/{id}` | same with `version`; **the person who saves becomes the owner** (the report runs with the owner's permissions and facility access) |
| DELETE | `/schedules/{id}?version=` | soft delete → 204; an extract's file is removed from the folder |
| POST | `/schedules/{id}/send-now` | generates the file now and queues the e-mails, or rewrites the extract's file (schedule unchanged) → `DeliveryDto`, or 422 `analytics.delivery_failed` (also when a PDF cannot be made, or an extract's file cannot be written) |
| GET | `/extracts/folder` | → `ExtractFolderDto {root, facilityFolder, refreshLog, problem}`: where extracts are written, the signed-in user's facility's sub-folder, the refresh log, and why HC360 cannot write the folder (null when it can; checked by writing a file) |
| GET | `/schedules/{id}/deliveries?page&pageSize` | → `PagedResult<DeliveryDto {id, scheduleId, reportTitle, trigger, createdAt, status, periodFrom, periodTo, format, fileName, sizeBytes, rowCount, fileAvailable, error, sent, pending, recipients[{email, status, attempts, lastError, sentAt}]}>` |
| GET | `/deliveries/{id}/file` | the delivered file again while it is kept (audited); 422 `analytics.file_purged` after retention |

Schedule rules: the report must be one the saver may open and must not list patients; to anyone who may not open a
schedule's report, the schedule, its deliveries and their files are not there (left out of the list, 404 on every
other call, *Send now* and delete included); the facility is always the
schedule's own (`facilityId` inputs are dropped); periods must be relative (`custom` is rejected: "Choose a relative
period…"); without a period the e-mail covers the complete period that just ended (daily → yesterday, weekly → last
week, monthly → last month); recipients are lower-cased, de-duplicated and, when the setting
`analytics.schedules.allowedEmailDomains` is set, must belong to one of those domains. E-mails go daily, weekly or
monthly ("E-mails go daily, weekly or monthly."). An extract (`destination` `ExtractFolder`) also runs hourly, is
always CSV ("BI extracts are CSV files."), has no recipients (any sent are dropped), covers this financial year when no
period is chosen, and needs an `extractName`: lower-cased and trimmed, then lower-case letters, digits and dashes,
starting with a letter or digit, at most 64 (field `extractName`), not a Windows device name such as `con`, `nul` or
`com1` ("Windows keeps this name for a device…"), and unique among the facility's extracts ("Another BI extract of
this facility already writes …", also a unique index).

## Report catalogue

Money is in rupees, including GST unless stated. "Period" = named or custom period; "Facility" = the facility input.

### Out-patient
| Id | Title | Inputs | Definition |
|---|---|---|---|
| `op-census` | OP census by department and doctor | Period, Facility, Show by (department/doctor), Visit type, Department, Doctor | Visits = check-ins in the period, excluding cancelled visits (shown separately). Follow-up = a repeat consultation with the same doctor within the doctor's follow-up validity. Visits per day = visits ÷ days in the period. Drill: department → doctors |
| `op-visit-trend` | New vs follow-up visits (trend) | Period (last 30 days), Facility, Interval (day/week/month), Visit type, Department, Doctor | Visits = check-ins on each IST day, excluding cancelled visits; follow-up as above, all other visits are new |
| `op-hourly-footfall` | Hourly footfall | Period (last 30 days), Facility, Visit type, Department | Check-ins by IST hour and weekday. Average per day = check-ins in the hour ÷ days; share = the hour's check-ins ÷ all check-ins |
| `appointment-no-show` | Appointment no-show rate | Period, Facility, Department, Doctor | Appointments due in the period (by slot time), excluding rescheduled bookings. Attended = checked in, in consultation or completed. No-show rate = no-shows ÷ (attended + no-shows). Not marked = still booked after the slot |

### In-patient and beds
| Id | Title | Inputs | Definition |
|---|---|---|---|
| `ip-admissions-discharges` | Admissions and discharges | Period (last 30 days), Facility, Interval, Department | Admissions by IST admission date, discharges (all outcomes) by IST discharge date, cancelled admissions excluded. Midnight census = patients in a bed at the midnight ending each day; weekly/monthly rows show the average daily census |
| `bed-occupancy` | Bed occupancy by ward | Period, Facility, Ward | Inpatient days = patients in a bed of the ward at each IST midnight (transfers counted in the ward the patient was in). Available bed-days = beds in service × days. **Occupancy % = inpatient days ÷ available bed-days × 100**. Drill: ward → ward census |
| `bed-turnover` | Bed turnover by ward class | Period, Facility | Discharges counted in the patient's last ward. **Bed turnover rate = discharges ÷ beds in service. Turnover interval = (available bed-days − inpatient days) ÷ discharges.** ALOS as below |
| `alos` | Average length of stay (ALOS) | Period, Facility, Show by (department/consultant), Department, Consultant | Length of stay = IST calendar days from admission to discharge, at least one. **ALOS = total length of stay ÷ discharges** (all outcomes). Drill: department → consultants |
| `ward-census` | Census by ward (now) | Facility, Ward | Active beds by current status. Occupancy now = occupied ÷ beds in service (blocked and maintenance beds are out of service) |
| `discharge-outcomes` | Discharge outcomes, LAMA/DAMA and mortality | Period, Facility, Department | LAMA % and DAMA % = those discharges ÷ discharges. **Gross death rate = deaths ÷ discharges × 100. Net death rate = (deaths − deaths within 48 h of admission) ÷ (discharges − deaths within 48 h) × 100.** Drill (clinical users): → register |
| `adverse-discharges` | Deaths, LAMA and DAMA register *(patient list)* | Period, Facility, Department, Outcome | Stays ended in the period with the chosen outcomes; LOS in IST days; within 48 h flag. A restricted (VIP) patient is named by initials, and the department, consultant, outcome and MLC columns of a VIP or sensitive-category patient (HIV, mental health, MTP, sexual violence) are withheld from a viewer who may not open the record (`PatientView`, as the OT register). Audited per patient |

### Revenue and collections (finance)
Revenue rule: *net amount (after discounts, including GST) of bill lines on bills finalized in the period; cancelled
bills are excluded and returns reduce revenue.*

| Id | Title | Inputs | Definition |
|---|---|---|---|
| `revenue-by-department` | Revenue by department | Period, Facility, Bill type (OP/IP), Payer type, Department | Revenue rule by service department, with discounts (tariff concessions + staff discounts) and share of total. Drill: department → doctors |
| `revenue-by-doctor` | Revenue by doctor | Period, Facility, Bill type, Payer type, Service department, Doctor | Revenue rule by ordering/performing practitioner on the charge; services without a doctor grouped together |
| `revenue-by-service` | Revenue by service category | Period, Facility, Bill type, Payer type, Department | Revenue rule by service type (consultation, lab, radiology, procedure, bed…); units = quantity billed less returns |
| `revenue-by-payer` | Revenue by payer | Period, Facility, Bill type, Payer type, Payer | Bills finalized in the period by payer with patient and payer shares. Collected = patient payments − refunds; settled = insurer/TPA settlements; outstanding = patient due + payer share not settled or disallowed |
| `daily-revenue` | Revenue and collections (trend) | Period, Facility, Interval | OP and IP billing by IST finalization date; pharmacy = counter and prescription sales less returns; collections = money received (all modes except advance adjustments and pharmacy credit) less refunds paid |
| `collections-by-mode` | Collections by payment mode | Period, Facility | Billing receipts (payments, deposits, advances, settlements) and pharmacy payments by mode; net = received − refunds in the same mode |
| `outstanding-ageing` | Outstanding dues and ageing | Facility, Bill type, Payer type | As of today: patient dues (after credit notes) and payer dues by age of the bill (days since finalized, IST) in 0–30, 31–60, 61–90, 91–180 and over 180 days |
| `discounts` | Discounts given | Period, Facility, Bill type, Department | Tariff concession (payer plan) and staff discount (line discounts + share of bill discount) by department; discount % = total ÷ gross; credit notes and write-offs by date issued |
| `refunds` | Refunds | Period, Facility | Refund requests by date raised and purpose: paid, pending (requested/approved), rejected; days to pay = average request-to-payment days |
| `doctor-fee-summary` | Doctor fee summary | Period (last month), Facility, Doctor | Doctor-fee accruals by the IST date earned; share after reversals; split into paid, in payout and pending |

### Laboratory and radiology
| Id | Title | Inputs | Definition |
|---|---|---|---|
| `lab-volume-tat` | Laboratory volume and turnaround | Period (last 30 days), Facility, Show by (section/test), Lab section, TAT target (minutes) | Tests ordered in the period. Total TAT = order → release; in-lab TAT = sample received → release. **Median and 90th percentile by the nearest-rank method.** Within target % = released tests with TAT ≤ target. Drill: section → tests |
| `radiology-volume-tat` | Radiology volume and turnaround | Period (last 30 days), Facility, Show by (modality/study), Modality, TAT target | Studies ordered in the period; reported = reported, verified or released; TAT = order → first report; reporting time = images acquired → report. Drill: modality → studies |
| `critical-values` | Critical values register *(patient list)* | Period (last 7 days, max 93 days), Facility | Critical lab results (by result entry time) with their critical-call record, plus documented critical imaging and cardiology calls; minutes to inform = result → documented call. A restricted (VIP) patient is named by initials, and the test and result of a VIP or sensitive-category patient are withheld from a viewer who may not open the record (`PatientView`, as the OT register); a scheduled run, which has no viewer, withholds both. Audited per patient |

### Pharmacy and stores
| Id | Title | Inputs | Definition |
|---|---|---|---|
| `pharmacy-sales-margin` | Pharmacy sales and margin (the hospital's "Sales Margin Day wise"; category Margin) | Period, Facility, Show by (day/medicine/store), Store | Invoices less returns (cancelled excluded). Sales excl. GST = taxable value kept; cost = quantity kept × the unit cost fixed on the invoice line when it was sold (the batch's purchase rate for lines sold before it was kept); **gross margin = sales excl. GST − cost; margin % = margin ÷ sales excl. GST**. Drill: store → medicines |
| `near-expiry-stock` | Near-expiry and expired stock | Facility, Store, Kind of store (pharmacy stores; used when no store is chosen), Expiring within (days, default 90, up to 730), Show (expired and expiring, or not yet expired) | Batches with stock whose expiry is within N days of today (expired included unless Show leaves them out); value at cost and at MRP. **Export** on the Pharmacy overview's Expiring soonest and on Inventory reports › Near expiry downloads this report with the list's store and days, not yet expired |
| `dead-stock` | Dead and non-moving stock | Facility, Store, No movement for (days, default 90) | Items with stock and no issue, sale, dispense or consumption from that store in N days; value at cost; last issued |
| `purchase-vs-consumption` | Purchase vs consumption | Period, Facility, Show by (category/item), Store | Purchased = GRNs; consumed = issues, sales, dispenses, consumption less returns (transfers excluded), at ledger cost; consumed ÷ purchased |
| `department-consumables` | Consumables by department | Period, Facility, Show by (department and item/department), Department, Goods (consumables/medicines/everything), Store | Indent issue slips of the period, by the department the indent names, else the department of the sub-store that received the goods; neither = "No department set". Issues to a pharmacy or a central store are left out (stock moving, not used), as are stock transfers without an indent and what is sold, dispensed or used on a patient. Consumables = every item but medicines. Value at cost = the slip's own values, without GST. What a department sends back is not taken off |

### OT, dialysis and blood bank
| Id | Title | Inputs | Definition |
|---|---|---|---|
| `ot-utilisation` | OT utilisation | Period, Facility, Theatre, Planned OT minutes per day (default 480) | Actual minutes = in room → out of room for completed cases; **utilisation % = actual minutes ÷ (days × planned minutes)**; first case on time = in room within 15 min of the scheduled start; turnover = gap between consecutive cases (gaps over 2 h are idle time) |
| `ot-register` | OT register *(patient list)* | Period, Facility, Theatre | The paper OT register's columns, in its order, one row per patient taken into a theatre in the period (WHO Sign-in, else the start of surgery), in the order they went in; a case cancelled after Sign-in stays with its reason. **Nothing is typed for it**: times and the OT case number from the booking; surgery, diagnoses, findings and the surgeon's signature from the operation note (the booking's plan while there is none); technique in the register's words (General, Spinal, Epidural, Nerve block, IV / monitored sedation, Local, Topical), drugs with their doses and the anaesthetist's signature from the anaesthesia record (local and topical anaesthesia read "… by the surgeon" unless the booking names an anaesthetist standing by, whoever saved the record); qualification and council registration from the practitioner master, for the surgeon, anaesthetist, assisting doctors and the assisting nurse / OT in-charge named on the booking; **transferred to** = the ward of the first bed the patient moved to within 6 h of leaving the theatre, else the bed held then. Contact details show in full only with `patients.contact.read`; a restricted (VIP) patient shows as initials without contact details, and the clinical columns of a record in a confidential category (HIV, mental health, MTP, sexual violence) read "Withheld: confidential record" for staff not holding that category (no word of which), and a case cancelled after Sign-in shows without its reason. Headline figures include completed cases without a signed note or anaesthesia record. Audited per patient |
| `dialysis-sessions` | Dialysis sessions | Period, Facility, Show by (date/shift/machine) | Sessions scheduled in the period; completion % = completed ÷ (sessions − cancelled); average duration and ultrafiltration over completed sessions |
| `blood-bank-stock` | Blood bank stock (now) | Facility | Units by blood group and component: available, reserved (cross-matched), quarantine (screening incomplete), expiring within 72 h. A unit on hold after a transfusion reaction to another unit of its donation is counted neither as available nor as expiring |
| `blood-usage` | Blood usage and wastage | Period, Facility | Prepared, cross-matched, issued, returned, discarded, expired by component; **C/T ratio = cross-matched ÷ issued**; wastage % = (discarded + expired) ÷ prepared |

### Quality and safety
| Id | Title | Inputs | Definition |
|---|---|---|---|
| `incident-rates` | Incident rates | Period, Facility, Department | Incidents by date occurred and type, harm (mild/moderate/severe/death), sentinel events, closure; **rate = incidents ÷ inpatient days × 1,000** |
| `capa-closure` | CAPA closure | Period (this quarter), Facility | CAPAs raised by source: closed (verified effective only), awaiting check (completed, effectiveness not yet checked), on time, overdue; closure % = closed ÷ (raised − cancelled); average days to close runs from raising to the effectiveness check |
| `nabh-indicators` | NABH quality indicators | Period (this financial year), Facility | Every active indicator: latest value, period average, target, met/not met and trend (latest vs mean of up to three earlier values, in the indicator's direction) |
| `top-diagnoses` | Top diagnoses (morbidity index) | Period, Facility, Department, Number of diagnoses (default 50) | ICD-coded provisional and final diagnoses (differentials excluded); patients = distinct patients; OP/IP split |

### Patient experience and people
| Id | Title | Inputs | Definition |
|---|---|---|---|
| `feedback-nps` | Patient feedback and NPS | Period, Facility, Show by (department/channel/form), Department | **NPS = % promoters (9–10) − % detractors (0–6)** among responses to the recommend question; average rating (1–5); low scores flagged for follow-up |
| `hr-headcount` | Head count and attrition | Period (this financial year), Facility, Department | Head count = employees not separated who have joined; cadre from the designation; **attrition % = leavers ÷ head count × 100**. Drill: department → attendance |
| `hr-attendance` | Attendance and overtime | Period (last month), Facility, Department | From the nightly attendance computation: attendance % = present ÷ (present + absent + leave); overtime hours = overtime minutes ÷ 60 |

### Tax, payroll and claims (finance)
Read-only, per facility and period, and exported to Excel, CSV or PDF like every report. Built on what main records;
the GST returns, statutory returns and claims maker-checker being added elsewhere will feed the same tables.

| Id | Title | Inputs | Definition |
|---|---|---|---|
| `gst-summary` | GST summary by rate and HSN/SAC | Period (last month), Facility, Show by (rate and HSN/SAC, or rate), Supplies (hospital bills, pharmacy invoices) | **Invoices** = lines of hospital bills finalized in the period (cancelled excluded) and of pharmacy invoices dated in the period (cancelled excluded), by GST rate and SAC/HSN code (blank codes are "Not recorded"). **Credit notes** = GST credit notes issued in the period, by the lines they correct, as negative amounts (write-offs and notes issued after the bill's GST could be reduced carry no GST; notes that name no lines are counted in a note). **Returns** = pharmacy sales returns in the period at the returned line's rate, taxable value and GST in proportion to the refund (refund × part ÷ line net). **Net** = invoices − credit notes − returns. **Reconciliation**: the lines are added up again from the bill, credit note and invoice totals; the headline *Reconciles to bills* is Yes when each differs by at most ₹0.01 in taxable value and in GST, else the notes give the difference. A bill's round-off is in no line |
| `tds-summary` | TDS deducted by section | Period (last month), Facility, Show by (section, deductee) | **194J** = doctor payouts approved in the period (draft payouts excluded): amount = gross share − recoveries, TDS as deducted on the payout. **192** = payslips of the payroll months in the period whose payroll is approved, paid or locked: amount = gross earnings, TDS as deducted. Effective rate = TDS ÷ amount × 100 (two decimals). TDS on vendor payments (194C, 194I, 194Q…) is not here: HC360 records no vendor payments |
| `payroll-cost` | Payroll cost by department, cost centre and component | Period (last month), Facility, Show by (department, cost centre, salary component) | Payslips of the payroll months in the period whose payroll is approved, paid or locked. **Cost = gross earnings + employer PF + employer ESI.** Department = the payslip's department. Cost centre = the kind of the employee's department (clinical, diagnostic, support, administrative), as HC360 has no cost-centre master. By component each earning is a row and the employer's PF and ESI rows of their own; employees = payslips with the component |
| `claims-ageing` | Insurance claims ageing | Facility, Insurer | Open claims (submitted, query, approved, partly settled) by insurer as of today: outstanding = claimed − settled − deducted (never below nothing) by days since submission (IST) in 0–30, 31–60, 61–90, 91–180 and over 180 days. Drill: insurer → settlement ratio |
| `claims-settlement` | Insurance claim settlement ratio by insurer | Period (this financial year), Facility, Insurer | Claims submitted in the period by insurer: settled, rejected, open; claimed, settled amount, deductions. **Settlement ratio (claims) = settled ÷ (settled + rejected) × 100. Settlement ratio (amount) = amount settled on settled claims ÷ amount claimed on settled and rejected claims × 100**; open claims are left out until decided. Days to settle = average IST days from submission to settlement. Drill: insurer → deductions |
| `claims-deductions` | Insurance claim deductions and rejections by reason | Period (this financial year), Facility, Insurer, Show by (reason, insurer and reason) | Claims submitted in the period: itemised settlement deductions by the insurer's reason, and rejected claims by rejection reason at the amount claimed. Reasons group regardless of capitals and spaces and show in the spelling used on most claims. Share = amount ÷ all deductions and rejections |

## Executive KPIs (`GET /kpis`, BI-01)

The figures are given to a reader of MIS, clinical or finance reports (`analytics.mis.read`, `analytics.clinical.read` or
`analytics.finance.read`: `AnalyticsPermissions.KpiRead`, the route's rule); revenue and collections to a finance reader
only. A reader of the pharmacy's reports alone (the front office and the pharmacist) is refused (403), and the staff app
shows them neither the home page's snapshot nor the executive dashboard's figures (`KPI_READERS`).

Each KPI returns this period, the previous period of the same length (ending the day before `from`), the change %,
`higherIsBetter`, the report it drills into and its definition; counts and money also return a daily trend.

| Key | Label | Unit | Definition | Report |
|---|---|---|---|---|
| `opVisits` | OP visits | count | OP, emergency, day-care, telehealth and health-check check-ins, excluding cancelled | `op-visit-trend` |
| `admissions` | Admissions | count | In-patient admissions (cancelled excluded) | `ip-admissions-discharges` |
| `occupancy` | Bed occupancy | percent | Inpatient days (midnight census) ÷ (beds in service × days) × 100 | `bed-occupancy` |
| `alos` | Average length of stay | days (lower is better) | Total LOS of discharges ÷ discharges | `alos` |
| `labTat` | Lab turnaround (median) | minutes (lower is better) | Median order → release minutes for tests ordered in the period | `lab-volume-tat` |
| `nps` | Net Promoter Score | score | % promoters − % detractors | `feedback-nps` |
| `revenue` | Revenue | inr (finance only) | Net billed on finalized bills + pharmacy sales less returns | `daily-revenue` |
| `collections` | Collections | inr (finance only) | Money received at billing and pharmacy counters less refunds paid | `collections-by-mode` |

The definitions (label, unit, direction, formula, data source, drill-down report, audience and target) live once in
`Services/KpiDefinitions.cs`; `KpiService` builds the tiles from them and `GET /kpi-definitions` lists them, so the
dashboard's tooltips and the catalogue cannot differ. Targets are set per facility (*KPI targets*).

## The executive dashboard outside the hospital

The same KPIs and reports, to read only, for the hospital's leaders on their own phones and computers: a small web app
(`src/web/apps/executive`, `@hc360/executive`) the server serves at `/executive/` on an address of its own, port 7363 on
the server machine alone, for Cloudflare Tunnel or Tailscale to publish. Off by default. Setting it up is in
DEPLOYMENT.md section 6, what guards it in SECURITY.md ("Separate addresses", "Sign-in pathways"), and why it is built so
in ADR-017 and ADR-018.

Every endpoint needs `analytics.executive.remote`, and:

| Method | Path | Needs | Answers |
|---|---|---|---|
| GET | `/api/v1/executive/access` | | `ExecutiveAccess {reports, monthly}`: what the account was given there |
| GET | `/api/v1/executive/kpis?from&to&facilityId` | `executive.reports`, and a reader of the figures (`AnalyticsPermissions.KpiRead`) | The `KpiSet` of `GET /kpis` above, by the same rules: revenue and collections to a finance reader only, `facilityId=all` only to someone who may see every facility |
| GET | `/api/v1/executive/reports` | `executive.reports`, and any read permission | `ExecutiveCatalogueDto {reports, periods, canConsolidate}`: the reports the person may open at the hospital and that are shown outside it, with their filters |
| GET | `/api/v1/executive/reports/{id}/run?page&pageSize&sort&desc&…` | the same, and the report's own audience | A page of the report, its filters in the query string as in `GET /reports/{id}/run`. 404 for one that stays at the hospital |
| GET | `/api/v1/executive/monthly?month&facilityId&departmentId` | `executive.monthly`, or `executive.reports` with `mis.read` or `clinical.read` | `MonthlyReportDto`, below; `month` is any day of it, this month when left out |
| GET | `/api/v1/executive/facilities` | either of the two | `ExecutiveFacilitiesDto {facilities, allFacilities, currentFacilityId}`: the facilities the person may choose, whether all together is one of them, and the one they signed in to |
| GET | `/api/v1/executive/lookups/{kind}?search&facilityId` | either; for `executive.monthly` alone, `departments` only | The choices of a filter, as `GET /lookups/{kind}` |

They answer on that address alone; the rest of this module's API does not answer there, exports and schedules included.
They are off with the *MIS and analytics* switch, as the module is (`Features/Executive/ExecutiveEndpoints.cs`).

**What an account sees is read by name** (`ExecutiveAccess`): someone given `executive.monthly` and not
`executive.reports` sees the monthly report and nothing else there, whatever their other roles open at the hospital, a
Super Admin's included. `executive.reports` never opens a report the person could not open at the hospital.

**No patient leaves the hospital there** (`ExecutiveReports`):
- the five reports that list patients (adverse discharges, critical values, the OT register, the Schedule H register and
  patient-wise sales) are not in its catalogue and answer 404;
- neither is *Claims: deductions*, whose rows are the insurers' reasons as staff typed them;
- a column of typed words (`ReportColumn.IsNote`: a reason, a remark) is taken out of the report, its rows and its
  totals. **A new report column that holds what someone typed is made with `C.Note`**; a unit test looks for reasons and
  remarks that are not;
- a row leads only to a report that opens there: discharge outcomes no longer lead to the list of patients.

**The monthly report** (`MonthlyReportService`) puts a calendar month together from the catalogue's own reports, so its
figures are the ones they show at the hospital for the same dates: OP visits, admissions, discharges and average length of
stay against the month before, with their days; then *Out-patients* (`op-census`, by department, every kind of visit),
*In-patients* (`ip-admissions-discharges`, by day), *Discharges* (`discharge-outcomes`) and *Length of stay* (`alos`). A
month still running ends today and is compared with the same days of the month before. No money and no patient is in it.
The reports run through `ReportRunner.RunPartAsync`, which leaves the reports' own permissions to the caller, keeps to the
person's facilities, and refuses a report that lists patients.

The app shows the parts the account was given: *Key figures*, *Reports* and *Monthly report*, or the monthly report by
itself. The key figures take a period (today to this financial year) and a facility: a card per KPI with its change and
target in words, and the chosen KPI's daily trend, as a chart and as a table, read again every five minutes. Reports are
searched and chosen by kind, and each has the filters it has at the hospital (`ReportParameterForm`, `ReportTable` and
`SummaryFigures` in `@hc360/ui`, which the staff app uses too), with a chart of one measure at a time. What is open is kept
in the address after the `#`, so a phone's Back button closes a report. Nothing is kept on the device. The words and
numbers come from `@hc360/core` (`format/kpi.ts`, `format/report.ts`), and the periods mean the same dates as in the staff
app, so both show the same. Left unused for the session's idle limit, which the server gives with the session, the page
signs out and drops the figures, on waking if the device slept meanwhile; reading them again by itself is no use of it.
Once Cloudflare Access's sign-in has run out, it says so and offers *Open again*.

## KPI targets (BI-01)

An administrator (`analytics.kpi_targets.manage`, Analytics › KPI targets) sets, for the signed-in facility, each KPI's
**target**, **amber** and **red** thresholds and the **owner role** told when it is missed (`analytics.kpi_targets`, one
per KPI and facility). Every change is in the data audit trail with the values before and after; changing the figures
clears the last status, so the next check starts afresh.

* **Order** (`KpiTargetMath.CheckOrder`, checked by the screen and the server): higher is better → red ≤ amber ≤ target;
  lower is better (ALOS, lab turnaround) → red ≥ amber ≥ target.
* **Proration**: counts and money (OP visits, admissions, revenue, collections) are set **per month** and compared over
  the period shown as monthly × days × 12 ÷ 365 (₹30,00,000 a month over 10 days is ₹9,86,301.37); the daily target
  (monthly × 12 ÷ 365) is drawn as a dotted line under the daily trend and the tile's sparkline. Rates, days, minutes
  and scores are compared as they are.
* **Status** (`KpiTargetMath.Status`): green at or better than amber, amber when worse than amber but not as bad as red,
  red at red or worse; no figure, no status. Higher is better, amber 90, red 80: 92 green, 85 amber, 80 red.
* **Dashboard**: each tile with a target says *On target*, *Needs attention* or *Target missed* (icon and words, never
  colour alone) with the target for the period; the tooltip and the link's name give the whole comparison.
  Targets are read on the primary database at every request, so a new target shows at once even when the figures come
  from the two-minute cache. A consolidated view of every facility has no targets.
* **Breach notifications** (`KpiTargetMonitor`, hourly from the scheduled-report job where jobs run): every facility's
  KPIs for **this month to date** are computed as the dashboard computes them; when a KPI gets worse (green → amber, or
  anything → red; `KpiTargetMath.IsNewBreach`) every active staff user holding the owner role at the facility gets the
  in-app notification "Bed occupancy is red" with the figure against the target (link `/analytics`; severity error for
  red, warning for amber). The status is kept on the target, so a KPI that stays red is reported once; a new month
  starts afresh. A role nobody holds is logged.

KPI maths lives in `Domain/KpiMath.cs`, `Domain/CensusMath.cs` and `Domain/Percentiles.cs` (unit-tested): occupancy,
ALOS (minimum one day), bed turnover rate and interval (never negative), gross/net death rate, NPS, change %, no-show
rate, per-thousand rates, margin %, nearest-rank percentiles and within-target %.

## Exports (MIS-05)

`Reports/Export/ReportExporter.cs` (ClosedXML for Excel), `Reports/Export/ReportPdf.cs` (PDF layout) and
`Reports/Export/ReportFileWriter.cs`, which the export endpoint and scheduled e-mails both write through:

* **Excel**: header block with the hospital (facility letterhead name, or the organisation for consolidated
  reports), report title, every input in words (period, facility, filters), *Generated by* (name and user name) and
  time (IST), data source; headline figures; the table with typed number formats (₹ with Indian grouping, %, dates),
  auto-filter, frozen header, totals row, notes and the definition; a red *Confidential* notice at the end; printed
  page header "hospital — title", page footer "Confidential", landscape, fit to width, header row repeated on every page.
* **CSV**: UTF-8 with BOM, CRLF, the same header lines, rows, totals, notes, definition and notice. Every text field is
  RFC 4180 quoted when needed and **formula injection is neutralised** (a leading `= + - @`, tab or CR gets a `'`
  unless the value is a number).
* **PDF**: an A4 document in the house document style (the platform document layer), made by the server's PDF
  renderer (headless Edge). The facility letterhead with its logo, named as in the Excel header (for a consolidated
  report the organisation, with the logo only); the title; every input in words, *Generated by*, *Generated on* (IST)
  and the data source; headline figures; the table; notes; the definition; the confidentiality notice; "— End of
  report —". Column headings repeat on every page. Number columns are right-aligned in the Excel formats with Indian
  digit grouping: `1,23,456` (integers), `₹1,23,456.00` (money; negative amounts also in red), `30.1%`, `1,234.5`
  (decimals, days, minutes). Dates print as `15 Sep 2026`, months as `Sep 2026`, times as `15 Sep 2026, 3:45 pm`
  (IST). The totals row closes the table once (it is not repeated as page totals). Every page has the running footer
  "report title · organisation · generated date, time · Confidential" and "Page X of Y".
* **PDF orientation**: landscape when the table has more than 9 columns, or when its columns are wider together than a
  portrait line holds (120 characters of the table's 8.5 pt type). Each column counts its widest value or the longest
  word of its heading, text at most 40 characters (it wraps), plus 2 for padding. Otherwise portrait.
* **PDF row limit**: a PDF lists at most **2,000 rows** (about 40 to 60 pages, kept small enough for the renderer's
  30-second limit; aggregate reports stop at 5,000 rows anyway). A longer report is cut, not refused, so a scheduled
  PDF e-mail still goes out on the day its report runs long: the PDF lists the first 2,000 rows in the order on screen
  and says at the top and in its notes "The PDF lists the first 2,000 of N rows; the Excel export has every row." (and
  "The totals are for all rows."). The download carries the same text in the header `X-Report-Notice`, and the report
  result's `pdfNotice` gives it to the screen before the export.
* **When PDFs can't be made** (no Edge on the server, or it failed or took too long): the export answers 503 with the
  code `pdf.unavailable` and the reason ("… Export to Excel or CSV instead."), as every document PDF does. Nothing is
  audited, since nothing was exported.
* Sorted as on screen; the whole report (not just the page). File name `{reportId}_{yyyyMMdd}[-{yyyyMMdd}].xlsx|csv|pdf`.
* Patient identifiers appear only in patient-level reports, which need `analytics.clinical.read`; aggregate reports never
  contain patient columns. A PDF of a patient list keeps the Excel rules: the same permission, the patient-information
  notice, "Confidential" on every page, never e-mailed, and a PHI audit entry for every patient in the file (for a PDF
  cut at 2,000 rows, exactly the patients in those rows).

## Scheduled delivery (BI-04)

* **Job**: `ScheduledReportJob` (hosted `BackgroundService`, registered by the module) runs only where
  `PlatformOptions.RunsJobs` is true. Every minute it takes up to 10 due schedules (`is_active and next_run_at <= now`),
  claims each by moving `next_run_at` forward under optimistic concurrency (`xmin`), so two servers never send the same
  e-mail; a schedule missed while the server was down sends once on catch-up, not once per missed slot.
* **Run**: `ReportDeliveryService` re-checks the owner (active staff user with the report's permissions and access to
  the schedule's facility, else the run is *Skipped* with the reason), runs the report for the schedule's facility and
  relative period, writes the file in the schedule's format (Excel, CSV or PDF), stores it **encrypted**
  (`IFieldProtector`, purpose `analytics.delivery`) in `analytics.report_deliveries`, creates one recipient row per
  address and one outbox message (`analytics.report.email`) per recipient in the same transaction. The delivery's row
  count is the rows in the file (at most 2,000 for a PDF).
* **PDF failures**: when the PDF cannot be made, the delivery is *Failed* with the reason, as when the report cannot
  run: the schedule's last status and error show it, nothing is e-mailed, the schedule runs again at its next time, and
  *Send now* tries again at once (422 `analytics.delivery_failed` with the reason if it still fails).
* **E-mail**: `ScheduledReportEmailHandler` (outbox handler) renders the template `analytics.scheduled_report`
  (seeded; subject `{{report}} — {{period}} ({{hospital}})`) and sends it through the platform `IEmailSender` with
  the file **attached** when it is at most 10 MB (PDFs too); larger files are sent as a notice to download it from
  HC360 (*Delivery history* → download, audited). Failed sends throw so the outbox retries with back-off; each recipient's
  attempts and last error are kept. Idempotent per recipient.
* **Why not the notification service**: `INotificationService.Queue` has no attachment support and `IFileStore` accepts
  only clinical document types, so the module owns this small handler (see *Maintainers*).
* **Retries and System health**: a send the provider refuses keeps the recipient *Pending* with its attempts and last
  error, and the outbox retries it with back-off. While a report could not be generated, or an e-mail is still unsent
  after a try, in the last 24 hours, System health shows the warning `analytics.report_emails_failing` ("Scheduled report
  e-mails in the last 24 hours: … e-mail(s) are not sent yet after N attempt(s) (last error: …)") from
  `ReportEmailHealthWarnings`; it clears when the e-mails go.
* **Tested end to end** (`ScheduledReportEmailTests`): a due schedule is run by the job, the Excel file is rendered and
  kept, one outbox message per recipient is handed to the e-mail provider; the first send fails (e-mail switched off)
  and is retried with back-off, System health warns; with the e-mail simulator the retry sends the message with the
  file attached (the simulator records its name and size), and a repeat sends nothing more.
* **Retention**: file contents are purged after `analytics.deliveries.retentionDays` (default 30) by the same job every
  6 hours; the delivery rows (who, when, what) remain.

## BI extracts (BI-05)

A BI extract is a schedule whose file goes to a folder instead of e-mail: the report's rows as a CSV file that Power BI
(or Tableau, Qlik, Excel) reads, replaced at every run so the BI tool always reads the latest data. Screen: Analytics ›
BI extracts.

* **Folder** (`ExtractFolder`): `HealthCare360:Analytics:ExtractDirectory` in the server's configuration (on a server,
  `config\hc360.settings.json`, which upgrades keep; `%VARIABLES%` in it are expanded, and a relative path is taken
  from the data folder), by default `bi-extracts` in the data folder
  (`%ProgramData%\HyFib\HealthCare360\bi-extracts`).
  Each facility has a sub-folder named by its code, so `NH\daily-revenue.csv`; a code Windows keeps for a device
  (`CON`, `PRN`, `AUX`, `NUL`) gets an underscore, `CON_`, because Windows cannot make a folder by that name. The
  refresh log's *File* column and the export audit name the same folder. Only the server's settings choose the
  folder; the staff app chooses file names, which are checked, so nothing is written outside it. IT shares the folder,
  read-only, with the BI tool (`docs/deployment/DEPLOYMENT.md`, *BI tools*).
* **File** (`ReportExporter.ExtractCsv`): UTF-8 with a byte-order mark, CRLF lines, a header row (`Facility code`, then
  the report's column labels) and one row per report row with the facility's code first, so the files of several
  facilities combine. No title, inputs, totals or notes (a BI tool adds rows up itself). As in CSV exports, numbers
  are plain (`55000.50`), dates `yyyy-MM-dd` (months `yyyy-MM`, times `yyyy-MM-dd HH:mm` in IST), and a cell that is
  not a number and starts with `=`, `+`, `-`, `@`, a tab or a carriage return is prefixed with `'` (formula injection). The file is written to `.writing` in the folder and moved over the old one, so a
  reader never sees half a file; a file held open by a reader is retried for about a second.
* **Row limit**: an extract's report reads up to 100,000 rows (`ReportRunner.ExtractRowCap`; screens and e-mails stop
  at 5,000), and the names of what it groups by (items, doctors, wards) are read up to the same limit (at least 20,000).
  It is never served from or kept in the one-minute report cache. A report that still reaches a limit is
  not written: the refresh fails ("The report reached its row limit, so the file would leave out data. Narrow the
  extract's inputs…") and the last complete file stays, so a BI tool never reads part of the data unknowingly.
* **Run**: the same job, claim and owner check as e-mails (*Scheduled delivery*). A run writes the file, records a
  delivery (status `Ready`, rows, size and period; the content is not kept in HC360, so `fileAvailable` is false),
  sets the schedule's `lastSucceededAt`, and audits it as an export (`analytics.report.exported`, "BI extract
  NH\daily-revenue.csv"). A file that cannot be written fails the run with the reason ("The file could not be written to
  the extract folder (…). Ask IT to check the folder and its permissions."); the previous file stays.
* **Refresh log** (`ExtractMonitor`): `refresh-log.csv` at the top of the folder, rewritten after every run, save and
  delete: one line per extract of every facility with `Facility code, Extract, File, Report, Refresh, Last refreshed
  (IST), State, Problem`, for a "data as of" card in the BI report. A log that cannot be written is logged and does not
  fail the run.
* **State** (`ReportSchedule.State`): `Paused` (not active), `Failing` (the last run failed or was skipped), `Late` (no
  file for longer than one interval of the schedule plus 30 minutes, counted from the last file, or from when the
  extract was set up or last saved: the server was off or its jobs are not running), `Waiting` (no file yet), else
  `Fresh`. Changing an extract's file name, report or inputs clears `lastSucceededAt`, so it waits for the refresh that
  writes the new file; a new name removes the old file, so a BI report says it is missing rather than reading data
  that is no longer refreshed.
* **Alerts**: when an extract starts failing (not again at each failed run), everyone with `analytics.schedules.manage`
  at the facility gets the in-app notification "BI extract "…" was not refreshed" (warning, link `/analytics/extracts`)
  with the reason.
* **Several servers**: only nodes that run jobs refresh on schedule, but *Refresh now* writes from the node that
  answers it, so every node must have the same shared folder (a UNC path) in its settings.

## Patient journeys (the pipeline)

Where each patient is in the hospital, as a line of stages: their out-patient visit, their stay in casualty, their stay,
their operations and their lab orders. Every stage is read from the record that proves it; nothing is a status someone sets by hand, and no
module was given a field for it. `Services/JourneyQueries.cs` reads, `Domain/Journeys/*` decides (pure, unit-tested),
`Features/Journeys/*` answers. Like the Clinical timeline and the CRM 360° view it reads with small indexed queries, a
few per kind of record for a whole page of patients at once, and writes nothing. Unlike the reports it reads the live
database (not the reporting replica), since staff act on it, and stays in the user's facility as the visit and
admission lists do.

### Endpoints

| Method | Path | Permission | Response |
|---|---|---|---|
| GET | `/api/v1/patients/{patientId}/journey` | `visits.read` | `PatientJourneys {patientId, asOf, outpatient, emergency, inpatient, surgeries[], labOrders[], surgeriesWithheld}` |
| GET | `/api/v1/journeys/in-hospital?kind=&departmentId=&wardId=&page=&pageSize=` | `visits.read` | `PagedResult<InHospitalPatient {patientId, uhid, patientName, isRestricted, gender, age, kind, departmentId, departmentName, wardId, place, arrivedAt, journey}>`; `kind` `Outpatient`, `Emergency` (casualty) or `Inpatient` (another kind is a 400 on `kind`) |

`JourneyDto {kind (Outpatient, Inpatient, Surgery, Lab, Emergency), id, number, title, status (Active, Completed, Cancelled),
startedAt, stages[], current}`; each stage `{key, label, state, at, minutesInStage, detail}`, `state` one of `Done`,
`Current`, `Pending`, `Skipped`, `NotApplicable`, `Stopped`; `minutesInStage` only on the current stage, and only when
the time it was reached is stored; `detail` a short note from the records ("Token GM-012", "₹350.00 due", "1 of 3
released"). `current` is null once the journey is finished or cancelled.

* **Who.** `visits.read` (Patients), which the front office, nurses and doctors hold with the other roles that see
  patients: a journey is the patient's visits and stays, which that permission shows already.
* **One patient.** `PatientAccessGuard.EnsureCanOpenAsync` first (a restricted record needs its permission or
  break-the-glass: 403 `patient.restricted`), and each read is audited as `patient.accessed` ("Viewed where the patient is
  in their visit, stay, operations and lab orders"). Operations are part of the clinical record, which a sensitive
  category closes: unless `EnsureCanOpenChartAsync` passes they are left out and `surgeriesWithheld` says so. The
  visit, stay and lab orders stay open to the desk and the departments, as the categories leave bills and orders open.
* **Which journeys.** The current out-patient visit (one open today, as the board has it), or else the most recent
  whatever its state; the casualty stay still open (the emergency case not yet disposed of), or else the most recent;
  the latest stay while it lasts, that is admitted or with the discharge begun, and after discharge
  until the bed the patient left is clean; operations and lab orders of that visit, casualty visit or stay, or still open (at most 5
  operations and 10 lab orders, newest first). The lab orders include those kept under a duplicate record merged into the
  patient, which the user may open ([diagnostics.md](diagnostics.md), *Merged patient records*).
* **The board.** Today's (IST) out-patient visits still open, the patients in casualty (an emergency case not yet
  disposed of, whatever day it opened, whose visit is not cancelled) and the stays of patients in a bed, newest arrival
  first, 25 a page, by out-patients, casualty (`kind=Emergency`, the *ER* filter) or in-patients, department (the
  visit's, the emergency visit's or the stay's) and ward (the stay's; casualty has none). A casualty row's place is
  "Casualty · ESI 2" (or "Casualty · not triaged"). Each kind is
  read on its own index for its newest arrivals and the two merged, as the Clinical timeline pages its sources. A
  restricted (VIP) patient the user may not open is named by initials, "R. S. (restricted)", as patient search does
  (R-3), with `isRestricted`; the UHID stays. Like today's visits and the bed board, a look at the board is not audited
  (it refreshes every minute); opening a patient from it is.

### How a stage's state is decided (`JourneyStages.Resolve`)

Each kind of journey lists its stages in order, each with a role: **core** (the patient is not past it until it
happens: the consultation, the discharge, the incision), **optional** (holds the patient up like a core stage until a
later core or optional stage happens without it, then *skipped*: a doctor who opens the encounter without calling the
token), or **parallel** (tests, medicines and billing, which happen before, during or after the consultation and never
hold the position; *pending* until they happen). The patient is in the stage reached last among those before the first
stage that holds them up; a stage whose time is not stored counts as after the stages before it; two at the same moment
go to the later one. A finished journey has no current stage and shows what it went without as *skipped*; a cancelled
one shows *stopped* for every stage it had not reached. A stage that does not apply is *not applicable*.

| Journey | Stages (key: what proves it, role) |
|---|---|
| Casualty stay | `arrived` the case's arrival, arrival mode in detail · `triaged` the first triage, latest ESI level in detail ("ESI 2"); optional: a patient resuscitated before triage is with the doctor and triage is skipped · `seen-by-doctor` the first doctor, named in detail · `investigations-done` every lab, imaging and cardiology line of the emergency visit's orders completed by its report (parallel; not applicable once disposed of with none) · `disposition` the case's disposition, in words: Discharged, "Admitted · IP…" (the stay opened from the casualty visit; "Admitted, bed not yet given" until it is), "Referred to …", Left against medical advice, Absconded, Died. Finished at the disposition (a patient who absconded or died before triage went without it); cancelled with its visit |
| Out-patient visit | `checked-in` visit's check-in (token in detail) · `called` token called, room in detail (optional; not applicable without a token) · `in-consultation` the earlier of the token's service start and the first encounter · `consultation-signed` every encounter of the visit signed · `investigations-done` every lab, imaging and cardiology line of the visit's orders completed by its report (parallel) · `dispensed` every e-prescription of the visit dispensed at the pharmacy (parallel) · `billed` every charge of the visit on a finalized bill (parallel) · `paid` nothing left to bill and nothing due, when the last bill was settled: the payment, credit note or write-off that brought its due to nothing (parallel) · `closed` the visit completed. Before the consultation is signed, tests, medicines and billing with nothing behind them are pending (they may still come); after, not applicable |
| In-patient stay | `admitted` where from, in the admit screen's words, naming the OPD or casualty visit the admission links ("From OPD visit NHV260000076") · `bedded` the first bed's start (ward and bed in detail) · `rounds-and-nursing` the first consultant's round, nursing note or risk assessment (optional) · `investigations-complete` the stay's investigation lines completed (parallel; not applicable until one is ordered) · `discharge-initiated` · `summary-signed` the discharge summary signed (parallel) · `cleared` as Billing clears a discharge: every service on a finalized bill, interim or final, and nothing due, when the last bill was settled, or a discharge with dues approved (optional: a patient who leaves against advice, absconds or dies is not held by it; not applicable with nothing charged) · `discharged` (how, for anything but a normal discharge) · `bed-cleaned` the housekeeping task of the bed left at discharge (not applicable when the bed was not left for cleaning) |
| Operation | `requested` the booking · `scheduled` a slot held (when it was given is not stored: no time, the slot and theatre in detail; a postponed booking is waiting for a slot again) · `pre-op` the pre-operative checklist complete, consent among its items, at the last item recorded (its "consent signed" is ticked only over the patient's consents recorded at the front office, or a consent waived in an emergency; the operation is said to go ahead on a waiver, "Consent waived in an emergency", when the incision relied on no consent of a kind it needed (to the procedure, or to anaesthesia when that was needed, so a waiver of the consent to anaesthesia alone is still said after the incision), and before the incision only while the waiver stands (the booking an emergency, no refusal or withdrawal since) and a consent needed is not recorded; an open stage says "consent not recorded" until the item is ticked) · `received` in pre-op (optional) · `sign-in`, `time-out` WHO checklist phases · `incision` · `sign-out` · `out-and-billed` the patient out of theatre with the OT charges posted (failed charges keep it pending). There is no recovery (PACU) or back-to-ward record, so no stage for it |
| Lab accession | `ordered` · `payment-cleared` every test's charge on a paid bill, for an out-patient or walk-in not treated free by law (optional: skipped when the sample was drawn first, as a hospital that turns the payment gate off allows; not applicable for in-patients, emergency, day care and package tests) · `collected` · `received` (or sent out to a reference lab) · `resulted` · `verified` ("Auto-validated" when every result was) · `released` · `reviewed` by the ordering doctor (a clinical order's, or the hospital doctor a lab-counter order names as the referrer; not applicable to a walk-in or outside referral that names no hospital doctor). A stage is reached when every test that is not cancelled has reached it, at the time the last one did |

What the records cannot say is left out rather than made up: when a slot was given, when the patient reached recovery,
when a visit was handed over to the ward. A hand-off the records did not take (an out-patient visit left open after the
patient was admitted, an order placed on a closed visit, an operation not linked to its admission) shows as the records
have it.

## Settings and configuration

| Key | Default | Purpose |
|---|---|---|
| `ConnectionStrings:Analytics` (or `ConnectionStrings:Reporting`) | not set | Read replica for reports and KPIs (BI-05) |
| `HealthCare360:Analytics:ExtractDirectory` (server configuration: `hc360.settings.json`) | `bi-extracts` in the data folder | Folder BI extracts are written to (*BI extracts*) |
| `HealthCare360:ExecutiveDashboard:Enabled`, `Port` (server configuration; `Enable-HC360ExecutiveDashboard.ps1` writes this section) | `false`, 7363 | The executive dashboard outside the hospital, and its port on the server machine |
| `HealthCare360:ExecutiveDashboard:CloudflareAccessTeamDomain`, `CloudflareAccessAudience` | not set | The Access application whose token each request must carry |
| `HealthCare360:ExecutiveDashboard:ClientAddressHeader` | `CF-Connecting-IP` | The header the tunnel's agent names the visitor's address in; `X-Forwarded-For` for Tailscale |
| `HealthCare360:ExecutiveDashboard:SessionIdleMinutes` | 15 (at most 60) | Minutes without use before a session there ends |
| `analytics.schedules.allowedEmailDomains` (setting, string[]) | not set = any | Only these e-mail domains may receive scheduled reports, e.g. `["nanahospitals.in"]` |
| `analytics.deliveries.retentionDays` (setting, int) | 30 | Days a delivered file can be downloaded again |

## Data (schema `analytics`)

| Table | Purpose |
|---|---|
| `dashboards` | name, description, owner (null = hospital template), shared flag, `layout_json` (jsonb) · index (owner_user_id, name), is_shared |
| `report_schedules` | report, `parameters_json` (jsonb), format, frequency, time (IST), weekday / day of month, recipients, active, owner, next/last run, last status/error, `destination` (`Email` or `ExtractFolder`), `extract_name`, `last_succeeded_at` · facility scoped, soft delete, index (is_active, next_run_at), owner_user_id, unique (facility_id, extract_name) for extracts not deleted |
| `report_deliveries` | one generated file: trigger, period, status, encrypted content (purged after retention), size, rows, error · facility scoped · index (schedule_id, created_at), created_at |
| `report_delivery_recipients` | one row per recipient: status, attempts, last error, sent at · cascade from deliveries |
| `kpi_targets` | facility, `kpi_key`, target, amber and red thresholds, owner role, set by, last status, value and check time · facility scoped, soft delete, unique (facility_id, kpi_key) for targets not deleted |

Seed (`AnalyticsSeeder`, order 190): the e-mail template and two dashboard templates, *Hospital operations* (OP
visit trend, bed occupancy, admissions and discharges, lab volume and TAT, discharge outcomes, NPS) and *Finance
overview* (revenue and collections trend, revenue by department, collections by mode, revenue by payer, outstanding
ageing).

## Audit

| Event | Category | When |
|---|---|---|
| `analytics.report.viewed` + `patient.accessed` per patient | PhiAccess | each page of a patient-level report opened |
| `analytics.report.exported` (+ `patient.accessed` per patient for patient lists) | Data / PhiAccess | every export (report, format, inputs, rows in the file), and every BI extract written; a PDF that could not be made is not audited |
| `analytics.delivery.downloaded` | Data | a delivered file downloaded again |
| `patient.accessed` "Viewed where the patient is in their visit, stay, operations and lab orders" | PhiAccess | each read of a patient's journeys |
| data audit | Data | dashboards, schedules and KPI targets (create/change/delete) via the platform interceptor |
| `auth.executive_refused` | Auth | a sign-in to the executive dashboard outside the hospital refused, with why (the platform's) |
| `auth.executive_session_ended` | Auth | a session there ended because its account may no longer sign in there (the platform's) |

## Staff app

| Route | Screen |
|---|---|
| `/analytics` | Executive dashboard: period (presets or custom dates) and facility, KPI tiles with change vs previous period (arrow + words + colour) and, when a target is set, actual vs target (*On target*, *Needs attention*, *Target missed*), sparklines with the daily target, definitions, daily trend chart, dashboards and featured report shortcuts; each tile opens its report for the same period |
| `/analytics/kpi-targets` | KPI targets (`analytics.kpi_targets.manage`): every KPI with its target, amber and red thresholds, the role told and this month's status at the last check; set, change (dialog naming a threshold on the wrong side before saving) and remove |
| `/analytics/kpis` | KPI definitions: every dashboard KPI (formula, unit, which way is better, target, data source, the report with the detail) and every report's description and formula, with one search over both (kept in the URL); linked from the executive dashboard and the Analytics menu |
| `/analytics/reports` | Report catalogue by area with search (title, description, formula), counts per area, patient-list badges |
| `/analytics/reports/$reportId` | Report inputs (applied as you change them; kept in the URL so views can be bookmarked and shared), headline figures, chart with a view switch, sortable/paged table with totals, row drill-down, notes, “How it is calculated”, Excel/CSV export (patient lists confirm first), add to dashboard, e-mail regularly |
| `/analytics/dashboards` | Templates, mine and shared; new, copy, delete |
| `/analytics/dashboards/$dashboardId` | Tiles (chart, table or headline figures; small/medium/full width) with a period override for all tiles; edit mode to add, change, reorder, resize and remove tiles with a live preview; unsaved-change guard (SRS UX-08: Cancel, leaving and closing the window ask first) |
| `/analytics/schedules` | Scheduled e-mails: status, list, create/change drawer (relative periods, IST time, recipients), send now, pause/resume, delivery history with re-download |
| `/analytics/extracts` | BI extracts: active, late and failing extracts and the last refresh; the facility's folder and the refresh log (with copy buttons) and how to connect Power BI, or why HC360 cannot write the folder; list with file, schedule, data as of and state; the same drawer with a file name instead of recipients (CSV only, hourly allowed); refresh now, pause/resume, refresh history, delete |

Home widget *Hospital at a glance* (this month's first four KPIs) for any analytics reader.

`/executive/`, on its own address, is the executive dashboard outside the hospital: an app of its own, above.

The patient journeys are shown by the front office's module (`src/web/apps/staff/src/modules/front-office/journeys.ts`,
`JourneyCard.tsx`) with the shared `Pipeline` of `@hc360/ui`:

| Route | Screen |
|---|---|
| `/front-office/in-hospital` | *Patients in hospital* (Front office menu, `visits.read`): the board, filtered by out-patients, casualty (ER) or in-patients, department and ward (the ward filter for those who may read the wards), each row with the compact pipeline and the time in the current stage; opens the patient's page; refreshed every minute and on every visit or casualty change |
| `/patients/$patientId` | The *Journey* card (`visits.read`): the visit, the casualty stay and the stay as full pipelines, operations and lab orders beneath as compact lines |

## Tests

`tests/Modules/HyFib.HealthCare360.Modules.Analytics.Tests` (xUnit + Shouldly):
KPI maths, census days, IST bucketing and period presets, schedule calendar, nearest-rank percentiles and TAT summary,
parameter binding (every rule), row sorting/paging/charting, CSV/Excel export (header, footer, formula injection,
number formats), the PDF export (`ReportPdfTests`: headings, number formats and alignment, totals, the landscape rule,
the row limit and its notice, encoding of hostile text, consolidated letterhead, export format parsing, schedule
format validation, the 503 answer, and the patients audited for a cut PDF), catalogue consistency and visibility per
role, dashboard layout, model (tables, indexes, jsonb,
facility filters), and SQL translation of **every report** with defaults, filters and each choice (`ToQueryString`:
facility and soft-delete filters present, IST interval used, no enum ordering).
BI extracts: `ExtractFolderTests` (names, the folder setting, whole-file replacement, nothing outside the folder, an
unwritable folder reported), the extract CSV, hourly schedules and extract states, the unique file name index; and the
end-to-end `BiExtractTests` in `tests/HyFib.HealthCare360.IntegrationTests` (rules, file and refresh log written, rename
and delete, a failing refresh alerting once). `AnalyticsModuleTests` checks that the server's catalogue has every
report.
Tax, payroll and claims, and targets: `StatutoryMathTests` (ageing buckets, claim outstanding, settlement ratios,
TDS rate, employer cost, return shares, the GST summary's rows and reconciliation, TDS rows, payroll components, claim
reasons, the System health wording) and `KpiTargetMathTests` (proration, status, when owners are told, threshold order,
the target view and the notice's words), all with worked examples; `AnalyticsTargetsAndStatutoryReportTests` in the
integration tests seeds February 2019 (a bill and a credit note, four claims of one insurer, an approved payroll) and
checks each report's figures through the API, and sets a target, reads it on the KPIs and runs the breach check twice
(one notification); `ScheduledReportEmailTests` (*Scheduled delivery*).
Web: `format.test.ts`, `params.test.ts`, `charts.test.ts`, `schedule-form.test.ts`, `targets.test.ts` and the screen
test `kpiTargets.test.tsx` (with the accessibility check) in the module folder; `format/kpi.test.ts` in `@hc360/core`
for the KPIs' words and numbers, which both dashboards show.
The executive dashboard outside the hospital: `ExecutiveReportsTests` here (what each permission shows, and what stays at
the hospital); `ExecutiveDashboardTests` in the integration tests (who may sign in and what each may read, every report it
shows, the monthly report against the hospital's own, what the address serves, sessions and tokens kept to their own address, the end of a session that
nobody uses or whose account lost the dashboard, Cloudflare Access's token), `CloudflareAccessTests`,
`ListenerPathsTests` and `SignInPolicyTests` in the platform's, `ExecutiveAddressTests` in the architecture tests, the
app's own unit tests and its checks in a browser (`apps/executive/a11y`), and
`tests/deploy/Test-ExecutiveDashboardScript.ps1`.
Patient journeys: every stage rule in `Domain/Journeys` (`JourneyStagesTests`, `OutpatientJourneyTests`, `EmergencyJourneyTests`,
`InpatientJourneyTests`, `SurgeryJourneyTests`, `LabJourneyTests`: current, skipped, not applicable, cancelled and
finished journeys); `PatientPipelineTests` in the integration tests drives a patient through registration, the OPD, the
consultation, a lab order, payment, collection and admission, and a casualty patient through arrival, triage, the doctor,
a lab order and admission from casualty, reads both endpoints at each step, and checks the restricted-record rules (also
for casualty); the staff app's `Pipeline.test.tsx` (`@hc360/ui`), `JourneyCard.test.tsx`,
`inHospital.test.tsx` and the accessibility checks of the board and the patient's page (in the browser at 360 px too).

## Maintainers

* **Migration needed** for the `analytics` schema (five tables above; `kpi_targets` added with the targets); the module
  adds no columns to other schemas.
* New report categories go at the end of `ReportCategory` (`Statutory` is last) and into the staff app's
  `CATEGORY_ORDER`, labels and icons.
  Formats are stored as text (`format`, varchar 64), so `Pdf`, added after `Xlsx` and `Csv`, needed no migration; add
  any new format at the end of `ExportFormat` too.
* **Contract gaps**: e-mail attachments are not supported by `INotificationService` (the module's outbox handler uses
  `IEmailSender` directly); `IFileStore` rejects XLSX/CSV, so delivered files are kept encrypted in the module's table.
  Adding attachment support to notifications would let this handler go.
* `report_deliveries.content` is marked `IsProtectedBytes(ReportDeliveryService.FilePurpose)`: after a data key
  rotation the platform's key mover moves each kept file to the new key, so an earlier key can be retired without
  waiting out the retention period. Encrypt any other stored file for one purpose and mark its column the same way.
* The shared `EChart` wrapper exposes no events, so drill-down is from table rows (charts are visual only).
