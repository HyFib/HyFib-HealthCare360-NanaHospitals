# Number formats (UHIDs, bills, accession numbers and the other numbers HC360 issues)

Platform feature: `src/server/HyFib.HealthCare360.Platform/Numbering` · table `platform.number_series` · screen
**Hospital setup → Number formats** (`/setup/numbering` in the staff app) · permission `admin.numbering.manage`
(HospitalAdmin by default).

Every kind of number HC360 issues is a **number series**: UHIDs, visit numbers, OP and IP bills, receipts, lab accession
numbers, purchase orders and so on, 56 in all. Each module declares its series, so all of them are on the screen from
the first start, before a single number is issued. Administrators can set the format, when numbers start again from 1,
and the next number of each series, before go-live or later. A change applies to numbers issued from then on: numbers
already issued never change.

## How a number is made

A format is fixed text and parts in braces. Each number fills in the parts at the moment it is issued.

| Part | Becomes | Example |
|---|---|---|
| `{FAC}` | the facility code (2 to 6 capital letters, set in the facility master) | `NH` |
| `{YYYY}` | the year, 4 digits | `2026` |
| `{YY}` | the year, 2 digits | `26` |
| `{MM}` | the month, 2 digits | `10` |
| `{DD}` | the day of the month, 2 digits | `02` |
| `{SEQ}` | the running number | `124` |
| `{SEQ:n}` | the running number padded with zeros to n digits (n from 1 to 12) | `{SEQ:7}` → `0000124` |
| `{CHK}` | a check digit, worked out from every digit before it; it goes last | `{SEQ:9}{CHK}` → `0000001242` |

So `{FAC}OB{YY}{SEQ:7}` makes `NHOB260000124`, and `{FAC}/OP/{YYYY}/{SEQ:6}` makes `NH/OP/2026/000124`. The running
number is never cut short: once it outgrows its padding it simply has more digits.

**The check digit.** `{CHK}` is the Damm check digit (H. Michael Damm, 2004) of every digit written before it: the
date parts, the running number and any digits in the fixed text; letters, `-` and `/` are passed over. A number copied by
hand with one digit wrong, or with two neighbouring digits swapped, no longer ends in its check digit, so it is never
taken for another number the series issued. `{SEQ:9}{CHK}` makes `1000012342` for running number 100001234, and
`{FAC}{YY}{SEQ:6}{CHK}` makes `NH260001240` for 124. A number with a check digit is one character longer. The rules
(`Platform/Numbering/DammCheckDigit.cs`) and the staff app (`lib/damm.ts`) work it out alike.

Dates are India Standard Time. A series shared by all facilities fills in `{FAC}` with the code of the first facility set
up (the hospital's main one).

Under the GST rules (CGST rules 46, 49 and 53), the serial number of an invoice, a bill of supply, a credit note or a
debit note has at most 16 characters (letters, digits, `-` and `/`) and is unique in a financial year; the e-invoice
portal also refuses one that starts with 0. These series are **GST documents** (`NumberSeriesDefinition.GstDocument`):
OP and IP bills, credit notes, debit notes, pharmacy invoices, pharmacy sale returns and canteen bills. Saving a format
for one is refused when its numbers can pass 16 characters, measured with the longest facility code in use, the date
parts, the fixed text and the running number at its padding and at least 6 digits (a facility's documents of a year;
8 digits when the numbers never start again, since they grow), or when the format starts with the running number,
`{MM}`, `{DD}` or a 0. The defaults of these series fit at a 6-letter facility code; before, `{FAC}OB{YY}{SEQ:7}` and its
like could reach 17. A series already in use keeps the format it was created with until it is changed.

## Starting again from 1

| Choice | Numbers start again |
|---|---|
| Never | never: one running count |
| Every year | on 1 January |
| Every month | on the 1st of each month |
| Every day | at midnight |

Numbers that start again must contain the date of their period, or the same numbers would be issued again: the year
for every year, the year and month for every month, the year, month and day for every day.

Changing when a series starts again never issues a number twice. Counting carries on in the current period and starts
again from 1 only at the next boundary. For example, an OP bill series at bill 500 of 2026, changed in October to
`{FAC}OB{YY}{MM}-{SEQ:4}` starting again every month, issues `NHOB2610-0501` next, and `NHOB2611-0001` on 1 November.
(Without the `-` it would be refused: `{FAC}OB{YY}{MM}{SEQ:4}` can make numbers the yearly format made, see below.)

The period a number counts in is decided as the series' row is locked for it, from the reset the row has then (an
administrator may change it at the same moment), and it never goes back. Just after midnight, a number whose server read
the clock before midnight but got the row after a number of the new period counts on in the new period and is dated at
its start, rather than start the old period again from 1, which would issue that period's first numbers a second time
and then, at the next number, the new period's.

## The rules a format must follow

The screen checks these as the administrator types, with the same words the server uses when it checks them again on
saving.

* Only the parts above, one running number (`{SEQ}` or `{SEQ:n}`), and at most one check digit (`{CHK}`), at the end,
  after the running number ("Put the check digit {CHK} at the end, after the running number: it checks every digit
  before it.").
* Fixed text uses capital letters A to Z, digits, `-` and `/`; no spaces.
* The date parts of the period, when numbers start again (see above).
* `{FAC}`, for numbers each facility counts on its own, once the hospital has more than one facility. Number columns
  are unique across all facilities, so without the facility code two facilities would issue the same numbers.
* The numbers must fit where they are stored. The longest number is measured with the longest facility code in use,
  a running number of at least 8 digits (it grows over the years) and its check digit. Most numbers have room for 24 characters; UHIDs, tube
  barcodes, donor numbers and employee codes for 20. The message says which part to shorten.
* A changed format must not be able to make the numbers of another series (OP and IP bills share one table, so that
  would issue a bill number twice), nor those this series makes at another facility (number columns are unique across
  facilities). Two formats can make the same number when their characters (letters, `-`, `/`, and the facility code
  that `{FAC}` stands for) are the same in the same places, and each run of digits (the date parts, the running number
  and digits in the fixed text) can come out the same: lengths that can meet, and the same fixed digits where both
  start or end with some.
  - **Clash:** `{FAC}OB{YY}{SEQ:7}`, `{FAC}OB{SEQ:9}` and `{FAC}OB26{SEQ}` (`{SEQ:6}` reaching 1000000 makes the
    numbers of `{SEQ:7}`), and `{SEQ}` with `{SEQ:1}`.
  - **Clash at facility AB:** `{FAC}AB{YY}{SEQ:7}` and `AB{FAC}{YY}{SEQ:7}`, and `{FAC}-{SEQ}` and `AB-{SEQ}`.
    `{FAC}` is the facility's own code for a per-facility series and the main facility's for a shared one.
  - **Clash across facilities:** AB's `{FAC}COB…` and ABC's `{FAC}OB…`.
  - **Never clash:** `B1{SEQ}` and `B2{SEQ}`, or one format at facilities NH1 and NH2.

  The editor checks the facility you are signed in to as you type; saving checks every facility. Restoring a default
  is allowed whatever other series' defaults look like:
  refunds and pharmacy refill requests share the default `{FAC}RF{YY}{SEQ:6}`, and credit notes and canteen bills both
  start `{FAC}CN{YY}`, but each pair is kept in different tables.
* A changed format must not be able to make the numbers this series has issued already, in the format it has now (with
  `{FAC}` in front of a stored format without it, for a series that must carry it). The count goes on after a change,
  but a format whose numbers read alike makes the old ones again: OP bills counted every year as
  `{FAC}OB{YY}{SEQ:6}`, changed to start again every month as `{FAC}OB{YY}{MM}{SEQ:4}`, would issue bill 110001 of the
  year (`NHOB26110001`) again as the first bill of November. The check is the one between two series above ("This
  series has issued numbers in …, which can make the same numbers"), and a default restored is checked too. A change of
  the running number's padding alone (`{SEQ:6}` to `{SEQ:7}`) is always allowed when the format in use contains the date
  of its period: its numbers equal earlier ones only with the same running number and date, and the count goes on past
  every number of the current period. It must not be able to make the numbers of any format the series used before
  either, as its changes were audited (`numbering.changed`) ("This series issued numbers in … before"). Going back to an
  earlier format, or one that differs from it only in the padding, is allowed when the series has had one reset policy
  all along (never, say) and that format contains the date of its period: the count only went up, so the numbers are
  new. Changed from a yearly A to a format that started counting again every month and later back to A, the series
  would make A's numbers of the year again, so that is refused. A format whose change the audit trail no longer keeps is
  not known. The staff app's editor checks the format in use as you type; saving checks the earlier ones too.
* For a GST document, at most 16 characters and not starting with 0 (see above). The message gives the length part by
  part.
* A stored running number padded to more than 12 digits (possible only from before these rules) is padded to 12 when
  numbers are made, rather than to the width written.

A format that already differs from these rules (for example a visitor pass format without `{FAC}` in a hospital that
has since opened a second facility) is checked in full when its format or reset is changed. Setting only its next
number still works.

## Locked series

Other systems read these numbers by their shape, so their formats are fixed. Their next number can still be raised,
for example to carry on from an older system, within the padding of the running number so that the shape stays.

| Series | Why |
|---|---|
| UHID (`uhid`) | The AI assistant recognises UHIDs by their shape (the facility code followed by 8 digits) to find patients and to keep their details private. |
| Sample tube number (`lab.sample`) | Tube numbers are written on the tubes, typed on the analysers and scanned as plain 10-digit numbers ending in a check digit, which the analysers send back with each result. The running number starts at 100000000, so every number has 10 digits and none starts with 0; a number typed with one digit wrong or two swapped finds no tube (diagnostics.md, *Tube numbers*). |
| Lab accession number (`lab.accession`) | Barcode scanners on the laboratory screens recognise accession numbers by their shape. |
| Radiology accession number (`radiology.accession`) | Barcode scanners on the diagnostics screens recognise them by their shape. |
| Cardiology accession number (`cardiology.accession`) | Barcode scanners on the diagnostics screens recognise them by their shape. |

A department's daily queue tokens (`token:{departmentId}`, `{SEQ}`, every day) are numbers too, but internal: they are
not listed and cannot be changed.

## The next number

Leave **Next number** empty to carry on counting. To continue from an older system, enter the next number it would have
issued. It must be above the last number issued in the current period (this year for yearly numbers, and so on) and
have at most 8 digits (or as many as `{SEQ:n}` pads to, if more). A later number leaves a gap in the series; the change
is recorded in the audit trail as a warning, because auditors of bills and receipts ask about gaps.

**A series' first number.** Most series count from 1. A series whose numbers must all have as many digits as their
padding, with no leading zero, starts at the smallest number of that many digits instead
(`NumberSeriesDefinition.FirstNumber`): tube numbers (`{SEQ:9}{CHK}`) count from 100000000, so the first is
1000000005. The allocation never issues a number below it, so a counter left lower (a database from before the series
started there) jumps to it at the next number, and the next number cannot be set below it ("The next number must be
100000000 or more, so that these numbers keep the shape other systems read."). The list shows the next number from
there.

**Tube numbers before November 2026.** They had 9 digits (`{SEQ:9}`, from 000000001), then 10 (`{SEQ:10}`, from
1000000000), with no check digit. On upgrade, the Diagnostics seeder brings the stored format of `lab.sample` to
`{SEQ:9}{CHK}` (a locked series keeps the format it was created with otherwise) and counts its counter in tens of the
old numbers (`NumberFormat.CounterIn`), so the next tube is above every number issued: 1000012346 is followed by
1000012350. Tubes numbered before keep their numbers, and the lab screens and analysers find them by their exact number for
`lab.tubeLegacyGraceDays` days (3 by default) after the switch; after that only by their patient or order (the lab worklist's search matches both)
(diagnostics.md, *Tube numbers*). Nothing was live then.

## After a restore: the high-water mark

The counters are rows of `platform.number_series`, so a restore puts every one back to where it was when the backup was
made. Without more, the UHIDs, visit numbers, bills, receipts and GST invoices issued after the backup, already on
cards, wristbands and invoices, would be issued again. So HC360 keeps a **high-water mark** of every series outside the
database, and moves each series past it as it starts.

* **The mark.** The server that runs the jobs reads every counter as it starts and every minute after, writes the mark
  when one changed, and writes it once more as it stops. For each series it holds the facility, key, period and last
  number, with the reset and format, and the file says when it was written and which database it was taken from (by the
  id of the hospital's first facility). It is `numbering/number-series-high-water-mark.json` in the data folder (the
  folder the servers share, with several), with a copy beside the backups' second copy
  (`HealthCare360:Backup:SecondaryDirectory`), which is what outlives the server's own disk. When the second copy is the
  hospital's OneDrive folder (DEPLOYMENT.md section 8, "Backups in the hospital's OneDrive folder"), the copy is in its
  `db\` folder beside the backups, and is replaced whole at most every 15 minutes
  (`HealthCare360:Backup:SyncedFolder:SidecarRefreshMinutes`) and as the server stops, not every minute: each write is a
  new version for OneDrive to upload and for the lab PC to download. A write that fails is logged and tried again a
  minute later; numbers are issued as before meanwhile. The mark never goes back with the database: a database restored
  while the server runs leaves the higher counters in the mark until the next start.
* **Its seal.** The file is sealed with the audit seal key, which every backup carries and a restore puts back. A file
  written by anyone without the key, or by another installation (a training server sharing the backup share), is not
  used, so nobody who can write the folder can make the numbers jump.
* **At every start**, before the server takes requests, the newest mark of the two copies is compared with the
  database. Each series behind it moves past the last number the mark records in the period the series counts in now
  (this year, this month, this day, or ever), **plus 100**: room for the numbers issued after the mark was last written,
  at most a minute's worth before a power cut. So the next number leaves a gap of about 100. When the newest is the copy
  in the OneDrive folder, which may be up to 16 minutes behind (15 between writes, and the minute before), the margin is
  100 for each of those minutes, 1600 (`NumberSeriesHighWater.MarginFor`): a wider gap, never a number issued twice.
  - A yearly series restored to last year whose mark has numbers of this year moves into this year.
  - Numbers the mark has only in an earlier period move nothing: the series starts again from 1 anyway.
  - A series the restored database lacks (its first number came after the backup) is made again, with the mark's format
    and reset.
  - A mark taken from another database (a hospital that went live on a new database with the data folder it trained
    with) is not used.
  - Each series moved is audited as `numbering.raised` (a warning), with its counter before and after and the mark's, so
    the gap can be explained to the auditors of bills and receipts.

  This also catches a restore made by hand, without Restore-HC360.ps1.
* **After Restore-HC360.ps1**, which leaves `restored.json` in the data folder, the same start also:
  - holds outgoing messages: it sets the hospital-wide setting `messaging.outbox.hold` to
    `{reason: "restore", since, backupTakenAt}`, which the outbox reads;
  - records the restore in `platform.restore.last`;
  - raises the critical System health warning `system.restored`, which names the backup, the series moved with their
    next numbers, and the held messages, until an administrator checks and releases them.

  The raises, the hold and the record are saved together, and then the marker is renamed `restored-<time>.json`, so all
  this happens once. If any of it fails after a restore, start-up stops and says why in the log, rather than issue
  numbers or send messages twice. If it fails on an ordinary start, HC360 starts, and System health says so
  (`numbering.startup_check_failed`).

Nothing else lowers a counter: the next number an administrator sets must be above the last one issued, and a change of
reset keeps counting from it. So a series behind the mark has been put back by a restore. The one exception is a
series brought to a check digit by an upgrade: each running number then stands for ten of its former numbers, so its
counter is counted in tens (1000012346 under `{SEQ:10}` is 100001234 under `{SEQ:9}{CHK}`, whose next number,
1000012350, is above it). The mark compares a counter and a mark of which only one has a check digit in the counter's
terms (`NumberFormat.CounterIn`), the margin counted in the mark's: the upgrade is followed, not raised, and a database
restored to before it is still raised past the numbers issued after it.

## Who sees what

The list shows the series of the facility the administrator is signed in to, and the series shared by all facilities
(UHID, tube barcodes, blood donors and data breaches). A facility's change applies to that facility only (switch
facility to set up another one); a shared series' change applies everywhere. Each row shows the format, the next
number as it would be issued now, when numbers start again, and how many have been issued in the current period.
Customised series and locked ones are marked.

## API

| Method | Path | Permission | Body → Response |
|---|---|---|---|
| GET | `/api/v1/admin/number-series` | admin.numbering.manage | → `NumberSeriesList {facilityCount, longestFacilityCode, series: NumberSeriesItem[]}`, by area then name |
| PUT | `/api/v1/admin/number-series/{key}` | admin.numbering.manage | `SaveNumberSeriesRequest {format, resetPolicy, startAt?, expectedFormat, expectedResetPolicy}` → 204 |

`NumberSeriesItem {key, name, area, scope: "facility"|"global", format, resetPolicy: Never|Yearly|Monthly|Daily,
lastNumber (the running number last issued in the current period, 0 if none), nextExample (the number the next
allocation would make now), facilityCode, isCustomised, isLocked, lockedReason, maxLength, defaultFormat,
defaultResetPolicy, gstDocument, facilityCodeReason, firstNumber (the lowest running number the series issues, 1 for
most)}`. Hidden series are left out; a series with no row yet shows its defaults.

The PUT creates the series' row if it has none yet, so formats can be set before the first number. `expectedFormat` and
`expectedResetPolicy` are the values the editor started from: if they differ from those in use, someone else changed
the series meanwhile. A save that meets a number being issued at the same moment is retried, not refused.

| Status | Code | When |
|---|---|---|
| 400 | `validation` | a rule above is broken; the messages are on `format`, `resetPolicy` or `startAt` |
| 404 | `numbering.not_found` | no such series (or an internal one) |
| 409 | `numbering.changed` | the format or reset is no longer the one the editor started from |
| 409 | `numbering.busy` | numbers kept being issued while saving, five times over; save again |
| 422 | `numbering.locked` | the format or reset of a locked series was changed |
| 422 | `facility.required` | no facility is selected (needed for per-facility series) |

Every save writes an admin audit entry `numbering.changed` with the format, the reset and the next number before and
after (a warning when the next number was set), besides the data audit of the row.

## Declaring a series (developers)

Each module lists its series in `<Module>NumberSeries` (for example `BillingNumberSeries`) and returns them from
`IModule.NumberSeries`. Every allocation passes the definition, never a key:

```csharp
public static NumberSeriesDefinition LabAccession { get; } =
    new("lab.accession", "Lab accession number", "Laboratory", "{FAC}LB{YY}{SEQ:7}", NumberResetPolicy.Yearly, MaxLength: 24)
    {
        LockedReason = "Barcode scanners on the laboratory screens recognise accession numbers by their shape, so the format cannot change.",
    };

order.AccessionNumber = await numbers.NextAsync(DiagnosticsNumberSeries.LabAccession, facilityId, ct);
```

* `Key` is the stable key of the counter; never rename it once numbers have been issued.
* `Name` and `Area` are what administrators read: plain words, the area as the staff app's menu names it.
* `MaxLength` is the length of the shortest column the number is stored or copied in.
* `PerFacility = false` for one counter shared by all facilities (`NextAsync` then ignores the facility).
* `LockedReason` for numbers other code or devices read by their shape; `Hidden` for internal counters, which may
  have a key per use (queue tokens).
* `FirstNumber` for numbers that must all have the same number of digits with no leading zero (tube numbers count
  from 100000000); the allocation never issues a number below it.

`NextAsync` refuses a definition no module declares, and the architecture tests check that every definition is declared
and that every default format follows the rules above. Allocate inside the transaction that saves the document, so
numbers stay gap-free.

`ReserveAsync(series, facilityId, count)` issues `count` numbers at once, in order, for use later: the downtime UHIDs
of a registration desk's kit (see `docs/modules/downtime.md`). They count as issued, so the series never issues them
again and the next number cannot be set below them.

The high-water mark (see above) is `NumberSeriesHighWaterMark` (the file, its copy and its seal), with the rules in
`NumberSeriesHighWater` (when a counter is behind, how far it moves, what the mark keeps). `NumberSeriesHighWaterJob`
writes it on the node that runs the jobs. `NumberSeriesStartupCheck`, a seeder that runs first at every start, moves
the series and acts on `RestoreMarker` (`restored.json`); `RestoreHealthWarnings` is System health's warning. A series
needs nothing of its own for any of this: every row of `platform.number_series` is covered, hidden ones included.

## All series

| Area | Number | Key | Default format | Starts again | Counted | Room |
|---|---|---|---|---|---|---|
| Appointments | Appointment | `appointment` | `{FAC}AP{YY}{SEQ:7}` | every year | per facility | 24 |
| Billing | Credit note (GST) | `billing.creditnote` | `{FAC}CN{YY}{SEQ:6}` | every year | per facility | 24 |
| Billing | Debit note (GST) | `billing.debitnote` | `{FAC}DB{YY}{SEQ:6}` | every year | per facility | 24 |
| Billing | IP bill (GST) | `billing.bill.ip` | `{FAC}IB{YY}{SEQ:6}` | every year | per facility | 24 |
| Billing | OP bill (GST) | `billing.bill.op` | `{FAC}OB{YY}{SEQ:6}` | every year | per facility | 24 |
| Billing | Receipt | `billing.receipt` | `{FAC}RC{YY}{SEQ:7}` | every year | per facility | 24 |
| Billing | Receipt reversal | `billing.receiptreversal` | `{FAC}RR{YY}{SEQ:6}` | every year | per facility | 24 |
| Billing | Refund | `billing.refund` | `{FAC}RF{YY}{SEQ:6}` | every year | per facility | 24 |
| Billing | Refund not paid out | `billing.refundreversal` | `{FAC}RX{YY}{SEQ:6}` | every year | per facility | 24 |
| Billing | Write-off | `billing.writeoff` | `{FAC}WO{YY}{SEQ:6}` | every year | per facility | 24 |
| Blood bank | Blood bag | `blood-bag` | `{FAC}BB{YY}{SEQ:6}` | every year | per facility | 24 |
| Blood bank | Blood donor | `blood-donor` | `{FAC}DN{SEQ:6}` | never | shared | 20 |
| Blood bank | Blood request | `blood-request` | `{FAC}BR{YY}{SEQ:6}` | every year | per facility | 24 |
| Canteen | Canteen bill (GST) | `canteen-bill` | `{FAC}CN{YY}{SEQ:6}` | every year | per facility | 24 |
| Canteen | Room food order (charged to the stay; the IP bill is the GST document) | `canteen-room-order` | `{FAC}RO{YY}{SEQ:6}` | every year | per facility | 24 |
| Cardiology | Cardiology accession number (locked) | `cardiology.accession` | `{FAC}CD{YY}{SEQ:7}` | every year | per facility | 24 |
| Clinical | Clinical order | `clinical-order` | `{FAC}OR{YY}{SEQ:7}` | every year | per facility | 24 |
| Clinical | Prescription | `prescription` | `{FAC}RX{YY}{SEQ:7}` | every year | per facility | 24 |
| CSSD | CSSD request | `cssd-request` | `{FAC}CQ{YY}{SEQ:6}` | every year | per facility | 24 |
| CSSD | Sterilisation cycle | `cssd-cycle` | `{FAC}CS{YY}{SEQ:6}` | every year | per facility | 24 |
| CSSD | Wash cycle | `cssd-wash` | `{FAC}CW{YY}{SEQ:6}` | every year | per facility | 24 |
| Dialysis | Dialysis session | `dialysis-session` | `{FAC}DL{YY}{SEQ:6}` | every year | per facility | 24 |
| Doctor fees | Doctor payout | `doctorfees.payout` | `{FAC}DP{YY}{SEQ:5}` | every year | per facility | 24 |
| Equipment and assets | Asset tag | `supplychain.asset` | `{FAC}AS{SEQ:6}` | never | per facility | 24 |
| Equipment and assets | Maintenance ticket | `supplychain.ticket` | `{FAC}MT{YY}{SEQ:6}` | every year | per facility | 24 |
| Front office | Visitor pass | `visitor-pass` | `{FAC}VP{YY}{MM}{DD}-{SEQ:4}` | every day | per facility | 24 |
| Health check-ups | Corporate check-up drive | `healthcheck-batch` | `{FAC}HCB{YY}{SEQ:4}` | every year | per facility | 24 |
| Health check-ups | Health check-up booking | `healthcheck-booking` | `{FAC}HC{YY}{SEQ:6}` | every year | per facility | 24 |
| Human resources | Employee code | `hr.employee` | `{FAC}EMP{SEQ:5}` | never | per facility | 20 |
| In-patients | Admission (IP number) | `admission` | `{FAC}IP{YY}{SEQ:6}` | every year | per facility | 24 |
| Insurance | Insurance claim | `insurance.claim` | `{FAC}CL{YY}{SEQ:6}` | every year | per facility | 24 |
| Insurance | Pre-authorisation | `insurance.preauth` | `{FAC}PA{YY}{SEQ:6}` | every year | per facility | 24 |
| Laboratory | Lab accession number (locked) | `lab.accession` | `{FAC}LB{YY}{SEQ:7}` | every year | per facility | 24 |
| Laboratory | Sample tube number (locked, from 1000000005) | `lab.sample` | `{SEQ:9}{CHK}` | never | shared | 20 |
| Medical records | Medical record request | `mrd-request` | `{FAC}RR{YY}{SEQ:6}` | every year | per facility | 24 |
| Operation theatre | Surgery booking | `ot-booking` | `{FAC}OT{YY}{SEQ:6}` | every year | per facility | 24 |
| Patient feedback | Complaint | `feedback.complaint` | `{FAC}CMP{YY}{SEQ:5}` | every year | per facility | 24 |
| Patient relations | Lead | `crm.lead` | `{FAC}LD{YY}{SEQ:5}` | every year | per facility | 24 |
| Patients | UHID (patient number) (locked) | `uhid` | `{FAC}{YY}{SEQ:6}` | never | shared | 20 |
| Patients | Visit number (out-patient visits and admissions) | `visit` | `{FAC}V{YY}{SEQ:7}` | every year | per facility | 24 |
| Pharmacy | Pharmacy invoice (GST) | `pharmacy.invoice` | `{FAC}PH{YY}{SEQ:6}` | every year | per facility | 24 |
| Pharmacy | Refill request | `pharmacy.refill` | `{FAC}RF{YY}{SEQ:6}` | every year | per facility | 24 |
| Pharmacy | Sale return (GST) | `pharmacy.return` | `{FAC}SR{YY}{SEQ:6}` | every year | per facility | 24 |
| Pharmacy | Pharmacy tax invoice, own GSTIN (GST) | `pharmacy.tax_invoice` | `{FAC}PT{YY}{SEQ:6}` | every year | per facility | 24 |
| Pharmacy | Ward indent | `pharmacy.ward_indent` | `{FAC}WI{YY}{SEQ:6}` | every year | per facility | 24 |
| Pharmacy | Ward issue | `pharmacy.ip_issue` | `{FAC}IPI{YY}{SEQ:6}` | every year | per facility | 24 |
| Pharmacy | Ward return | `pharmacy.ward_return` | `{FAC}WR{YY}{SEQ:6}` | every year | per facility | 24 |
| Privacy | Data breach | `privacy.breach` | `DPB{YY}{SEQ:4}` | every year | shared | 24 |
| Privacy | Data request | `privacy.request` | `{FAC}DPR{YY}{SEQ:5}` | every year | per facility | 24 |
| Purchase | Goods receipt (GRN) | `supplychain.grn` | `{FAC}GRN{YY}{SEQ:6}` | every year | per facility | 24 |
| Purchase | Purchase order | `supplychain.po` | `{FAC}PO{YY}{SEQ:6}` | every year | per facility | 24 |
| Purchase | Purchase requisition | `supplychain.pr` | `{FAC}PR{YY}{SEQ:6}` | every year | per facility | 24 |
| Quality and safety | Corrective action (CAPA) | `quality.capa` | `{FAC}CAPA{YY}{SEQ:4}` | every year | per facility | 24 |
| Quality and safety | Device adverse event report (MvPI) | `quality.mvpi` | `{FAC}MDAE{YY}{SEQ:5}` | every year | per facility | 24 |
| Quality and safety | Downtime | `quality.downtime` | `{FAC}DT{YY}{SEQ:4}` | every year | per facility | 24 |
| Quality and safety | Incident report | `quality.incident` | `{FAC}IR{YY}{SEQ:5}` | every year | per facility | 24 |
| Quality and safety | Risk | `quality.risk` | `{FAC}RSK{SEQ:4}` | never | per facility | 24 |
| Radiology | Radiology accession number (locked) | `radiology.accession` | `{FAC}RD{YY}{SEQ:7}` | every year | per facility | 24 |
| Stores and inventory | Stock adjustment | `supplychain.adjustment` | `{FAC}ADJ{YY}{SEQ:6}` | every year | per facility | 24 |
| Stores and inventory | Stock count | `supplychain.count` | `{FAC}PSC{YY}{SEQ:5}` | every year | per facility | 24 |
| Stores and inventory | Stock transfer | `supplychain.transfer` | `{FAC}STN{YY}{SEQ:6}` | every year | per facility | 24 |
| Stores and inventory | Store indent | `supplychain.indent` | `{FAC}IND{YY}{SEQ:6}` | every year | per facility | 24 |
| Stores and inventory | Store issue | `supplychain.issue` | `{FAC}ISS{YY}{SEQ:6}` | every year | per facility | 24 |

Employee codes have room for 20 characters because the canteen's staff credit keeps them that long. Visitor passes
must always carry `{FAC}`, whatever the number of facilities (a format without it is refused, even with one facility),
because pass numbers are unique across facilities and a facility opened later must not issue another's numbers; a
format saved before this rule gets the facility code put in front when passes are made.
