# Menu map — every screen in the menu and who sees it

Generated from `training/curriculum/role-menus.json`, which is built from the modules' menu manifests and the role catalogue (`docs/security/roles.json`). It lists all 264 menu links in 45 modules, in menu order, with the roles that see each link by default.

How the menu decides what a user sees:

- A link appears only if the user holds its permission; otherwise it is **hidden, not greyed out**. A module with no visible links disappears from the menu.
- **Super admin** sees every link. **Hospital admin** sees 228 of the 264; both are left out of the role column below to keep it readable.
- Roles are defaults. An administrator can grant extra permissions to a user or change a role under **Administration › Roles and permissions**, so a user may see more or less than shown here.
- Two links also depend on a feature switch under **Hospital setup › Features**: **ABHA scan and share** (ABDM health records — off until the hospital turns it on) and **Video consultations** (on by default; its home-screen shortcut and tile follow the same switch).
- Screens without a menu link (a record's own page, such as an admission or a surgery) open from their list screen; they are covered in the part shown in the **Guide** column.

## Patient services

### Tasks

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Tasks | `/tasks` | All staff roles | [00](00-getting-around.md) |
| Task turnaround | `/tasks/turnaround` | — (admins only) | [00](00-getting-around.md) |

### Patients

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Find patient | `/patients` | All staff roles except Store keeper, Purchase officer, Canteen manager, CSSD technician, Biomedical engineer, HR manager, MIS analyst | [01](01-op-front-desk.md) |
| Register patient | `/patients/register` | Nurse, Front office, Billing, Insurance desk | [01](01-op-front-desk.md) |
| Downtime UHIDs | `/patients/downtime` | MRD officer | [01](01-op-front-desk.md) |
| Downtime continuity | `/patients/continuity` | Doctor, Nurse, Front office, Billing, Cashier, MRD officer | [01](01-op-front-desk.md) |

### Appointments

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Today's appointments | `/scheduling` | Doctor, Nurse, Front office, CRM executive | [01](01-op-front-desk.md) |
| Book appointment | `/scheduling/book` | Doctor, Nurse, Front office, CRM executive | [01](01-op-front-desk.md) |
| Calendar | `/scheduling/calendar` | Doctor, Nurse, Front office, CRM executive | [01](01-op-front-desk.md) |
| Waitlist | `/scheduling/waitlist` | Doctor, Nurse, Front office, CRM executive | [01](01-op-front-desk.md) |
| Doctor schedules | `/scheduling/schedules` | Doctor, Nurse, Front office, CRM executive | [01](01-op-front-desk.md) |

### Front office

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Overview | `/front-office` | Front office | [01](01-op-front-desk.md) |
| Today's visits | `/front-office/visits` | All staff roles except Store keeper, Purchase officer, Canteen manager, CSSD technician, Biomedical engineer, HR manager, MIS analyst | [01](01-op-front-desk.md) |
| Patients in hospital | `/front-office/in-hospital` | All staff roles except Store keeper, Purchase officer, Canteen manager, CSSD technician, Biomedical engineer, HR manager, MIS analyst | [01](01-op-front-desk.md) |
| Queue | `/front-office/queue` | All staff roles except Store keeper, Purchase officer, Canteen manager, CSSD technician, Biomedical engineer, HR manager, MIS analyst | [01](01-op-front-desk.md) |
| ABHA scan and share | `/front-office/abha-shares` | Nurse, Front office, Billing, Insurance desk · only when **ABDM health records** is on | [01](01-op-front-desk.md) |
| Enquiries | `/front-office/enquiries` | Front office, CRM executive | [01](01-op-front-desk.md) |
| Visitor passes | `/front-office/visitors` | Nurse, Front office | [01](01-op-front-desk.md) |
| Queue display board | `/display/queue` | Front office | [01](01-op-front-desk.md) |

### Health check-ups

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Today's check-ups | `/health-checkups` | Doctor, Nurse, Front office, MRD officer | [01](01-op-front-desk.md) |
| Book check-up | `/health-checkups/book` | Front office | [01](01-op-front-desk.md) |
| Packages | `/health-checkups/packages` | Front office | [01](01-op-front-desk.md) |
| Corporate batches | `/health-checkups/corporate` | Front office | [01](01-op-front-desk.md) |

### Camp records

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Record camp visitors | `/camp-records/enter` | All staff roles | [07](07-pharmacy-stores-and-finance.md) |
| Find camp visitors | `/camp-records` | — (admins only) | [07](07-pharmacy-stores-and-finance.md) |

## Clinical

### Emergency

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| ER board | `/emergency` | Doctor, Nurse, Front office | [05](05-emergency-and-specialty-care.md) |
| MLC register | `/emergency/mlc` | Doctor, MRD officer | [05](05-emergency-and-specialty-care.md) |

### Doctor's desk

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| My worklist | `/emr` | Doctor, Nurse, MRD officer | [02](02-op-doctors-desk.md) |
| Controlled drug register | `/emr/controlled-drugs` | Doctor, MRD officer | [02](02-op-doctors-desk.md) |
| Drug safety tables | `/emr/drug-safety` | Doctor, Pharmacist | [02](02-op-doctors-desk.md) |
| Clinical note templates | `/emr/templates` | Doctor | [02](02-op-doctors-desk.md) |
| Order sets | `/emr/order-sets` | Doctor | [02](02-op-doctors-desk.md) |

### Medical records

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Overview | `/mrd` | MRD officer | [05](05-emergency-and-specialty-care.md) |
| Coding queue | `/mrd/coding` | MRD officer | [05](05-emergency-and-specialty-care.md) |
| Patient charts | `/mrd/records` | MRD officer | [05](05-emergency-and-specialty-care.md) |
| Record requests | `/mrd/requests` | MRD officer | [05](05-emergency-and-specialty-care.md) |
| ICD catalogue | `/mrd/icd` | Doctor, Nurse, MRD officer | [05](05-emergency-and-specialty-care.md) |
| Procedure catalogue | `/mrd/procedure-codes` | Doctor, Nurse, MRD officer | [05](05-emergency-and-specialty-care.md) |
| Morbidity report | `/mrd/morbidity` | MRD officer | [05](05-emergency-and-specialty-care.md) |
| Births | `/mrd/births` | Doctor, Nurse, MRD officer | [05](05-emergency-and-specialty-care.md) |
| Deaths | `/mrd/deaths` | Doctor, MRD officer | [05](05-emergency-and-specialty-care.md) |
| Notifiable diseases | `/mrd/idsp` | MRD officer, Quality manager | [05](05-emergency-and-specialty-care.md) |

### Operation theatre

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| OT calendar | `/ot` | Doctor, Nurse, OT coordinator | [04](04-operation-theatre.md) |
| Book surgery | `/ot/book` | Doctor, OT coordinator | [04](04-operation-theatre.md) |
| Surgeries | `/ot/bookings` | Doctor, Nurse, OT coordinator | [04](04-operation-theatre.md) |
| Theatres | `/ot/theatres` | Doctor, Nurse, OT coordinator | [04](04-operation-theatre.md) |
| Implant trace | `/ot/implants` | OT coordinator | [04](04-operation-theatre.md) |

### Antimicrobial stewardship

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Antibiotic approvals | `/ams` | Doctor, Nurse, Pharmacist, Pathologist, Quality manager | [03](03-inpatient.md) |

### Dialysis

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Dialysis board | `/dialysis` | Doctor, Nurse, Dialysis technician | [05](05-emergency-and-specialty-care.md) |
| Sessions | `/dialysis/sessions` | Doctor, Nurse, Dialysis technician | [05](05-emergency-and-specialty-care.md) |
| Dialysis patients | `/dialysis/patients` | Doctor, Nurse, Dialysis technician | [05](05-emergency-and-specialty-care.md) |
| Machines | `/dialysis/machines` | Doctor, Nurse, Dialysis technician | [05](05-emergency-and-specialty-care.md) |

### Physiotherapy

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Physiotherapy worklist | `/physio` | Doctor, Nurse, Physiotherapist | [05](05-emergency-and-specialty-care.md) |
| Physiotherapy referrals | `/physio/referrals` | Doctor, Nurse, Physiotherapist | [05](05-emergency-and-specialty-care.md) |

### Termination of pregnancy

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| MTP cases | `/mtp` | MRD officer | [05](05-emergency-and-specialty-care.md) |
| MTP register | `/mtp/register` | MRD officer | [05](05-emergency-and-specialty-care.md) |

## Diagnostics

### Laboratory

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Lab overview | `/lab` | Doctor, Nurse, Lab technician, Pathologist | [06](06-diagnostics.md) |
| Lab orders | `/lab/orders` | Doctor, Nurse, Lab technician, Pathologist | [06](06-diagnostics.md) |
| Sample collection | `/lab/collection` | Nurse, Lab technician | [06](06-diagnostics.md) |
| Receive samples | `/lab/receive` | Lab technician, Pathologist | [06](06-diagnostics.md) |
| Result entry | `/lab/worklist` | Lab technician, Pathologist | [06](06-diagnostics.md) |
| Unmatched analyser results | `/lab/unmatched` | Lab technician, Pathologist | [06](06-diagnostics.md) |
| Lab reports | `/lab/reports` | Doctor, Nurse, Lab technician, Pathologist | [06](06-diagnostics.md) |
| Quality control | `/lab/qc` | Lab technician, Pathologist | [06](06-diagnostics.md) |
| External quality assessment | `/lab/eqas` | Lab technician, Pathologist | [06](06-diagnostics.md) |
| Outsourced tests | `/lab/outsourcing` | Doctor, Nurse, Lab technician, Pathologist | [06](06-diagnostics.md) |
| Lab turnaround | `/lab/tat` | Doctor, Nurse, Lab technician, Pathologist | [06](06-diagnostics.md) |
| Critical call register | `/lab/critical-calls` | Doctor, Nurse, Lab technician, Pathologist, Radiographer, Radiologist, Cardiology technician, Cardiologist | [06](06-diagnostics.md) |
| Lab setup | `/lab/setup` | Pathologist | [06](06-diagnostics.md) |

### Radiology

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Imaging worklist | `/radiology` | Doctor, Nurse, Radiographer, Radiologist | [06](06-diagnostics.md) |
| Reporting worklist | `/radiology/reporting` | Radiologist | [06](06-diagnostics.md) |
| Imaging turnaround | `/radiology/tat` | Doctor, Nurse, Radiographer, Radiologist | [06](06-diagnostics.md) |
| PCPNDT Form F register | `/radiology/form-f` | Radiologist | [06](06-diagnostics.md) |
| Procedures and templates | `/radiology/setup` | Radiologist | [06](06-diagnostics.md) |

### Cardiology

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Cardiology studies | `/cardiology` | Doctor, Nurse, Cardiology technician, Cardiologist | [06](06-diagnostics.md) |
| Cardiology reporting | `/cardiology/reporting` | Cardiologist | [06](06-diagnostics.md) |

### Blood bank

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Blood stock | `/blood-bank` | Doctor, Nurse, Blood bank officer | [05](05-emergency-and-specialty-care.md) |
| Blood requests | `/blood-bank/requests` | Doctor, Nurse, Blood bank officer | [05](05-emergency-and-specialty-care.md) |
| Request blood | `/blood-bank/requests/new` | Doctor, Nurse, Blood bank officer | [05](05-emergency-and-specialty-care.md) |
| Blood units | `/blood-bank/units` | Doctor, Nurse, Blood bank officer | [05](05-emergency-and-specialty-care.md) |
| Donors | `/blood-bank/donors` | Blood bank officer | [05](05-emergency-and-specialty-care.md) |
| Donations | `/blood-bank/donations` | Blood bank officer | [05](05-emergency-and-specialty-care.md) |
| Transfusion reactions | `/blood-bank/reactions` | Doctor, Nurse, Blood bank officer | [05](05-emergency-and-specialty-care.md) |

## In-patient

### In-patients

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Census | `/inpatient` | Doctor, Nurse, Front office, Billing, Cashier, Insurance desk, Pharmacist, MRD officer, Dietitian | [03](03-inpatient.md) |
| Bed board | `/inpatient/beds` | Doctor, Nurse, Billing, Cashier, Insurance desk, Pharmacist, MRD officer, Dietitian | [03](03-inpatient.md) |
| Admit patient | `/inpatient/admit` | Doctor, Nurse, Front office | [03](03-inpatient.md) |
| Admissions | `/inpatient/admissions` | Doctor, Nurse, Front office, Billing, Cashier, Insurance desk, Pharmacist, MRD officer, Dietitian | [03](03-inpatient.md) |
| Transfer requests | `/inpatient/transfers` | Doctor, Nurse, Front office, Billing, Cashier, Insurance desk, Pharmacist, MRD officer, Dietitian | [03](03-inpatient.md) |
| Nursing station | `/nursing` | Doctor, Nurse | [03](03-inpatient.md) |
| Orders to countersign | `/nursing/countersignatures` | Doctor, Nurse | [03](03-inpatient.md) |
| Housekeeping | `/inpatient/housekeeping` | Nurse, Front office | [03](03-inpatient.md) |
| Wards and beds | `/inpatient/setup` | — (admins only) | [03](03-inpatient.md) |

## Pharmacy & stores

### Pharmacy

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Overview | `/pharmacy` | Pharmacist | [07](07-pharmacy-stores-and-finance.md) |
| Dispensing queue | `/pharmacy/queue` | Pharmacist | [02](02-op-doctors-desk.md) |
| Counter sale | `/pharmacy/sale` | Pharmacist | [07](07-pharmacy-stores-and-finance.md) |
| Invoices and returns | `/pharmacy/sales` | Pharmacist | [07](07-pharmacy-stores-and-finance.md) |
| Ward indents | `/pharmacy/ward-indents` | Nurse, Pharmacist | [03](03-inpatient.md) |
| IP issues and returns | `/pharmacy/ip-issues` | Nurse, Pharmacist | [03](03-inpatient.md) |
| Purchase entry | `/purchase/grns` | Pharmacist · an administrator only when given `purchase.entry` | [07](07-pharmacy-stores-and-finance.md) |
| Drug registers | `/pharmacy/registers` | Pharmacist | [07](07-pharmacy-stores-and-finance.md) |
| Recall trace | `/pharmacy/recall-trace` | Pharmacist | [07](07-pharmacy-stores-and-finance.md) |
| Adverse drug reactions | `/pharmacy/adr` | Doctor, Nurse, Pharmacist, Quality manager | [07](07-pharmacy-stores-and-finance.md) |
| Narcotic accounts (NDPS) | `/pharmacy/ndps` | Nurse, Pharmacist | [07](07-pharmacy-stores-and-finance.md) |
| Medical camps | `/pharmacy/camps` | Pharmacist | [07](07-pharmacy-stores-and-finance.md) |
| Refill requests | `/pharmacy/refills` | Pharmacist | [07](07-pharmacy-stores-and-finance.md) |
| GST registration | `/pharmacy/gst-registration` | Hospital admin only | [07](07-pharmacy-stores-and-finance.md) |

### Stores and inventory

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Store overview | `/inventory` | Pharmacist, Store keeper, Purchase officer | [07](07-pharmacy-stores-and-finance.md) |
| Stock and batches | `/inventory/stock` | Pharmacist, Store keeper, Purchase officer | [07](07-pharmacy-stores-and-finance.md) |
| Cold chain | `/inventory/cold-chain` | Nurse, Pharmacist, Store keeper, Purchase officer | [07](07-pharmacy-stores-and-finance.md) |
| Stock ledger | `/inventory/ledger` | Pharmacist, Store keeper, Purchase officer | [07](07-pharmacy-stores-and-finance.md) |
| Indents | `/inventory/indents` | Nurse, Pharmacist, Store keeper, Purchase officer | [07](07-pharmacy-stores-and-finance.md) |
| Transfers | `/inventory/transfers` | Pharmacist, Store keeper, Purchase officer | [07](07-pharmacy-stores-and-finance.md) |
| Stock counts | `/inventory/counts` | Pharmacist, Store keeper, Purchase officer | [07](07-pharmacy-stores-and-finance.md) |
| Adjustments | `/inventory/adjustments` | Pharmacist, Store keeper, Purchase officer | [07](07-pharmacy-stores-and-finance.md) |
| Inventory reports | `/inventory/reports` | Pharmacist, Store keeper, Purchase officer | [07](07-pharmacy-stores-and-finance.md) |
| Item master | `/inventory/items` | Nurse, Pharmacist, Store keeper, Purchase officer | [07](07-pharmacy-stores-and-finance.md) |
| Item categories | `/inventory/categories` | Nurse, Pharmacist, Store keeper, Purchase officer | [07](07-pharmacy-stores-and-finance.md) |
| Stores | `/inventory/stores` | Nurse, Pharmacist, Store keeper, Purchase officer | [07](07-pharmacy-stores-and-finance.md) |

### Purchase

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Purchase overview | `/purchase` | Store keeper, Purchase officer | [07](07-pharmacy-stores-and-finance.md) |
| Requisitions | `/purchase/requisitions` | Store keeper, Purchase officer | [07](07-pharmacy-stores-and-finance.md) |
| Purchase orders | `/purchase/orders` | Store keeper, Purchase officer | [07](07-pharmacy-stores-and-finance.md) |
| Goods receipts | `/purchase/grns` | Store keeper, Purchase officer | [07](07-pharmacy-stores-and-finance.md) |
| Supplier payments | `/purchase/payments` | Store keeper, Purchase officer, Accountant | [07](07-pharmacy-stores-and-finance.md) |
| Vendors | `/purchase/vendors` | Store keeper, Purchase officer, Biomedical engineer, Accountant | [07](07-pharmacy-stores-and-finance.md) |

## Billing & finance

### Billing

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Cashier desk | `/billing` | Front office, Billing, Cashier, Insurance desk, Accountant | [07](07-pharmacy-stores-and-finance.md) |
| OP billing | `/billing/op` | Front office, Billing, Cashier | [02](02-op-doctors-desk.md) |
| Bills | `/billing/bills` | Front office, Billing, Cashier, Insurance desk, Accountant | [07](07-pharmacy-stores-and-finance.md) |
| Receipts | `/billing/receipts` | Front office, Billing, Cashier, Insurance desk, Accountant | [07](07-pharmacy-stores-and-finance.md) |
| In-patient accounts | `/billing/ip` | Billing, Cashier, Insurance desk, Accountant | [03](03-inpatient.md) |
| Collect IP advance | `/billing/deposits` | Billing, Cashier | [03](03-inpatient.md) |
| IP advance list | `/billing/advances` | Front office, Billing, Cashier, Insurance desk, Accountant | [03](03-inpatient.md) |
| GST e-invoices | `/billing/einvoices` | Billing, Pharmacist, Accountant | [07](07-pharmacy-stores-and-finance.md) |
| GST returns | `/billing/gst-returns` | Accountant | [07](07-pharmacy-stores-and-finance.md) |
| Refunds | `/billing/refunds` | Billing, Cashier, Insurance desk, Accountant | [07](07-pharmacy-stores-and-finance.md) |
| Discount approvals | `/billing/discount-approvals` | Accountant | [07](07-pharmacy-stores-and-finance.md) |
| Payment links | `/billing/payment-links` | Front office, Billing, Cashier, Insurance desk, Accountant | [07](07-pharmacy-stores-and-finance.md) |
| Cash shifts | `/billing/shifts` | Front office, Billing, Cashier, Accountant | [07](07-pharmacy-stores-and-finance.md) |
| Day-end report | `/billing/day-end` | Front office, Billing, Cashier, Accountant | [07](07-pharmacy-stores-and-finance.md) |
| Tariffs | `/billing/tariffs` | Billing, Cashier, Insurance desk, Accountant | [07](07-pharmacy-stores-and-finance.md) |
| Rate list | `/billing/rate-list` | Front office, Billing, Cashier, Insurance desk, Accountant | [07](07-pharmacy-stores-and-finance.md) |
| Packages | `/billing/packages` | Billing, Cashier, Insurance desk, Accountant | [07](07-pharmacy-stores-and-finance.md) |
| PM-JAY procedures | `/billing/hbp` | Billing, Insurance desk, Accountant | [07](07-pharmacy-stores-and-finance.md) |
| Tally export | `/billing/tally` | Accountant | [07](07-pharmacy-stores-and-finance.md) |
| Gateway reconciliation | `/billing/reconciliation` | Accountant | [07](07-pharmacy-stores-and-finance.md) |
| Card and UPI settlements | `/billing/card-settlements` | Accountant | [07](07-pharmacy-stores-and-finance.md) |

### Insurance

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Insurance desk | Insurance verification, pre-authorisation and claims | Tasks (1), Patients (2), Front office (4), Camp records (1), In-patients (4), Billing (11), Insurance (6), Quality and safety (3), Human resources (3), Approvals (1) |
| Pre-authorisations | `/insurance/preauths` | Billing, Insurance desk, Accountant | [07](07-pharmacy-stores-and-finance.md) |
| Claims | `/insurance/claims` | Insurance desk, Accountant | [07](07-pharmacy-stores-and-finance.md) |
| Patient policies | `/insurance/policies` | Front office, Billing, Cashier, Insurance desk, Accountant | [07](07-pharmacy-stores-and-finance.md) |
| Payers | `/insurance/payers` | Front office, Billing, Cashier, Insurance desk, Accountant | [07](07-pharmacy-stores-and-finance.md) |
| Receivables ageing | `/insurance/ageing` | Insurance desk, Accountant | [07](07-pharmacy-stores-and-finance.md) |

### Doctor fees

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Doctor fees | `/doctor-fees` | Accountant | [07](07-pharmacy-stores-and-finance.md) |
| Sharing rules | `/doctor-fees/rules` | Accountant | [07](07-pharmacy-stores-and-finance.md) |
| Fee accruals | `/doctor-fees/accruals` | Accountant | [07](07-pharmacy-stores-and-finance.md) |
| Doctor payouts | `/doctor-fees/payouts` | Accountant | [07](07-pharmacy-stores-and-finance.md) |
| Fee statements | `/doctor-fees/statements` | Accountant | [07](07-pharmacy-stores-and-finance.md) |

## Virtual care

### Virtual care

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Video consultations | `/telehealth` | Doctor, Nurse, Front office · only when **Video consultations** is on | [02](02-op-doctors-desk.md) |
| Remote monitoring | `/rpm` | Doctor, Nurse | [08](08-support-and-quality.md) |
| Monitoring alerts | `/rpm/alerts` | Doctor, Nurse | [08](08-support-and-quality.md) |
| Monitoring devices | `/rpm/devices` | Doctor, Nurse | [08](08-support-and-quality.md) |
| Monitoring programmes | `/rpm/programs` | Doctor, Nurse | [08](08-support-and-quality.md) |

## Support services

### CSSD

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Overview | `/cssd` | Nurse, OT coordinator, CSSD technician, Quality manager | [04](04-operation-theatre.md) |
| Requests | `/cssd/requests` | Nurse, OT coordinator, CSSD technician, Quality manager | [04](04-operation-theatre.md) |
| Soiled receipt | `/cssd/receipts` | Nurse, OT coordinator, CSSD technician, Quality manager | [04](04-operation-theatre.md) |
| Wash cycles | `/cssd/washes` | Nurse, OT coordinator, CSSD technician, Quality manager | [04](04-operation-theatre.md) |
| Sterilizer loads | `/cssd/loads` | Nurse, OT coordinator, CSSD technician, Quality manager | [04](04-operation-theatre.md) |
| Sterile stock | `/cssd/packs` | Nurse, OT coordinator, CSSD technician, Quality manager | [04](04-operation-theatre.md) |
| Issue packs | `/cssd/issue` | CSSD technician | [04](04-operation-theatre.md) |
| Issued packs | `/cssd/issues` | Nurse, OT coordinator, CSSD technician, Quality manager | [04](04-operation-theatre.md) |
| Recalls | `/cssd/recalls` | Nurse, OT coordinator, CSSD technician, Quality manager | [04](04-operation-theatre.md) |
| Instrument sets | `/cssd/sets` | Nurse, OT coordinator, CSSD technician, Quality manager | [04](04-operation-theatre.md) |

### Dietary

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Diet orders | `/dietary` | Doctor, Nurse, Billing, Dietitian, Canteen manager | [03](03-inpatient.md) |
| Meal plans | `/dietary/meal-plans` | Doctor, Nurse, Billing, Dietitian, Canteen manager | [03](03-inpatient.md) |
| Kitchen production | `/dietary/kitchen` | Nurse, Dietitian, Canteen manager | [03](03-inpatient.md) |
| Diet types | `/dietary/diet-types` | Doctor, Nurse, Billing, Dietitian, Canteen manager | [03](03-inpatient.md) |

### Canteen

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Billing | OP/IP billing and charge management | Tasks (1), Patients (3), Front office (4), Camp records (1), In-patients (4), Billing (16), Insurance (4), Dietary (3), Quality and safety (3), Human resources (3), Approvals (1) |
| Bills | `/canteen/sales` | Canteen manager, Accountant | [08](08-support-and-quality.md) |
| Menu | `/canteen/menu` | Canteen manager | [08](08-support-and-quality.md) |
| Room orders | `/canteen/room-orders` | Canteen manager | [08](08-support-and-quality.md) |
| Room QR codes | `/canteen/room-qr` | — (admins only) | [08](08-support-and-quality.md) |
| Day report | `/canteen/report` | Canteen manager, Accountant | [08](08-support-and-quality.md) |
| Staff credit | `/canteen/credit` | Canteen manager, HR manager | [08](08-support-and-quality.md) |

### Bio-medical waste

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Bio-medical waste | `/bmw` | Nurse, Lab technician, OT coordinator, CSSD technician, Quality manager | [08](08-support-and-quality.md) |

### Equipment and assets

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Equipment overview | `/assets` | Nurse, Store keeper, Purchase officer, Biomedical engineer | [08](08-support-and-quality.md) |
| Asset register | `/assets/register` | Nurse, Store keeper, Purchase officer, Biomedical engineer | [08](08-support-and-quality.md) |
| Breakdown tickets | `/assets/tickets` | Nurse, Store keeper, Purchase officer, Biomedical engineer | [08](08-support-and-quality.md) |
| Maintenance and calibration | `/assets/maintenance` | Nurse, Store keeper, Purchase officer, Biomedical engineer | [08](08-support-and-quality.md) |
| Condemnation | `/assets/condemnations` | Nurse, Store keeper, Purchase officer, Biomedical engineer | [08](08-support-and-quality.md) |

### Mortuary

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Mortuary | `/mortuary` | Nurse | [08](08-support-and-quality.md) |

### Ambulance

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Ambulance | `/ambulance` | Nurse, Front office | [08](08-support-and-quality.md) |

### Housekeeping

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Housekeeping | `/housekeeping` | Doctor, Nurse, Quality manager | [08](08-support-and-quality.md) |

### Linen and laundry

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Linen and laundry | `/linen` | Nurse, Store keeper | [08](08-support-and-quality.md) |

## Engagement & quality

### Patient relations

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| CRM overview | `/crm` | Front office, CRM executive | [08](08-support-and-quality.md) |
| Leads | `/crm/leads` | Front office, CRM executive | [08](08-support-and-quality.md) |
| Follow-up calls | `/crm/follow-ups` | CRM executive | [08](08-support-and-quality.md) |
| Referring doctors | `/crm/referrals` | CRM executive | [08](08-support-and-quality.md) |
| Campaigns | `/crm/campaigns` | CRM executive | [08](08-support-and-quality.md) |
| Patient 360 | `/crm/patients` | CRM executive | [08](08-support-and-quality.md) |

### Patient feedback

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Feedback analytics | `/feedback` | CRM executive, Quality manager | [08](08-support-and-quality.md) |
| Feedback responses | `/feedback/responses` | CRM executive, Quality manager | [08](08-support-and-quality.md) |
| Complaints | `/feedback/complaints` | CRM executive, Quality manager | [08](08-support-and-quality.md) |
| Feedback forms and QR codes | `/feedback/forms` | CRM executive, Quality manager | [08](08-support-and-quality.md) |

### Quality and safety

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Report an incident | `/quality/report` | All staff roles | [08](08-support-and-quality.md) |
| My reports and actions | `/quality/my-reports` | All staff roles | [08](08-support-and-quality.md) |
| Quality dashboard | `/quality` | Quality manager | [08](08-support-and-quality.md) |
| Incidents | `/quality/incidents` | Quality manager | [08](08-support-and-quality.md) |
| Device adverse events (MvPI) | `/quality/mvpi` | Quality manager | [08](08-support-and-quality.md) |
| Corrective actions (CAPA) | `/quality/capas` | Quality manager | [08](08-support-and-quality.md) |
| Risk register | `/quality/risks` | Quality manager | [08](08-support-and-quality.md) |
| Quality indicators | `/quality/indicators` | Quality manager | [08](08-support-and-quality.md) |
| Infection surveillance (HAI) | `/quality/hai` | Doctor, Nurse, Quality manager | [08](08-support-and-quality.md) |
| Internal audits | `/quality/audits` | All staff roles | [08](08-support-and-quality.md) |
| Downtime | `/quality/downtime` | Quality manager | [08](08-support-and-quality.md) |

## People

### Human resources

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| My HR | `/hr/me` | All staff roles | [09](09-people-insights-admin.md) |
| HR overview | `/hr` | HR manager | [09](09-people-insights-admin.md) |
| Employees | `/hr/employees` | HR manager | [09](09-people-insights-admin.md) |
| Duty roster | `/hr/roster` | HR manager | [09](09-people-insights-admin.md) |
| Shifts | `/hr/shifts` | HR manager | [09](09-people-insights-admin.md) |
| Roster swap requests | `/hr/roster-swaps` | HR manager | [09](09-people-insights-admin.md) |
| Roster rules and coverage | `/hr/roster-setup` | HR manager | [09](09-people-insights-admin.md) |
| My roster | `/hr/me/roster` | All staff roles | [09](09-people-insights-admin.md) |
| Attendance | `/hr/attendance` | HR manager | [09](09-people-insights-admin.md) |
| Overtime | `/hr/overtime` | HR manager | [09](09-people-insights-admin.md) |
| My overtime | `/hr/me/overtime` | All staff roles | [09](09-people-insights-admin.md) |
| Leave | `/hr/leave` | HR manager | [09](09-people-insights-admin.md) |
| Payroll | `/hr/payroll` | HR manager | [09](09-people-insights-admin.md) |
| Credentials and licences | `/hr/credentials` | HR manager | [09](09-people-insights-admin.md) |
| Designations | `/hr/designations` | HR manager | [09](09-people-insights-admin.md) |
| Attendance terminals | `/hr/devices` | HR manager | [09](09-people-insights-admin.md) |

## Insights

### Analytics

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Executive dashboard | `/analytics` | Front office, Pharmacist, MRD officer, Quality manager, Accountant, MIS analyst | [09](09-people-insights-admin.md) |
| MIS reports | `/analytics/reports` | Front office, Pharmacist, MRD officer, Quality manager, Accountant, MIS analyst | [09](09-people-insights-admin.md) |
| KPI definitions | `/analytics/kpis` | Front office, Pharmacist, MRD officer, Quality manager, Accountant, MIS analyst | [09](09-people-insights-admin.md) |
| KPI targets | `/analytics/kpi-targets` | — (admins only) | [09](09-people-insights-admin.md) |
| Dashboards | `/analytics/dashboards` | Front office, Pharmacist, MRD officer, Quality manager, Accountant, MIS analyst | [09](09-people-insights-admin.md) |
| Scheduled e-mails | `/analytics/schedules` | MIS analyst | [09](09-people-insights-admin.md) |
| BI extracts | `/analytics/extracts` | MIS analyst | [09](09-people-insights-admin.md) |

## Administration

### Approvals

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Approvals | `/approvals` | Doctor, Nurse, Front office, Billing, Cashier, Insurance desk, Pharmacist, Pathologist, Store keeper, Purchase officer, MRD officer, OT coordinator, Canteen manager, HR manager, CRM executive, Quality manager, Accountant | [09](09-people-insights-admin.md) |

### Hospital setup

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Facilities and letterhead | `/setup/facilities` | — (admins only) | [09](09-people-insights-admin.md) |
| Departments | `/setup/departments` | — (admins only) | [09](09-people-insights-admin.md) |
| Specialities | `/setup/specialties` | — (admins only) | [09](09-people-insights-admin.md) |
| Doctors and clinical staff | `/setup/practitioners` | — (admins only) | [09](09-people-insights-admin.md) |
| Services and prices | `/setup/services` | — (admins only) | [09](09-people-insights-admin.md) |
| Number formats | `/setup/numbering` | — (admins only) | [09](09-people-insights-admin.md) |
| Print templates | `/setup/print-templates` | — (admins only) | [09](09-people-insights-admin.md) |
| Features | `/setup/features` | — (admins only) | [09](09-people-insights-admin.md) |

### Privacy

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Privacy requests | `/privacy/requests` | MRD officer, Quality manager | [09](09-people-insights-admin.md) |
| Log a privacy request | `/privacy/requests/new` | Front office, MRD officer, Quality manager | [09](09-people-insights-admin.md) |
| Data breaches | `/privacy/breaches` | Quality manager | [09](09-people-insights-admin.md) |
| Retention | `/privacy/retention` | — (admins only) | [09](09-people-insights-admin.md) |
| Consent managers | `/privacy/consent-managers` | — (admins only) | [09](09-people-insights-admin.md) |
| Significant data fiduciary | `/privacy/sdf` | Quality manager | [09](09-people-insights-admin.md) |
| Privacy settings | `/privacy/settings` | — (admins only) | [09](09-people-insights-admin.md) |

### Printers

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|

### Administration

| Menu link | Route | Roles that see it by default | Guide |
|---|---|---|---|
| Users | `/admin/users` | — (admins only) | [09](09-people-insights-admin.md) |
| Roles and permissions | `/admin/roles` | — (admins only) | [09](09-people-insights-admin.md) |
| Devices | `/admin/devices` | — (admins only) | [09](09-people-insights-admin.md) |
| System health | `/admin/system` | — (admins only) | [09](09-people-insights-admin.md) |
| Simulator records | `/admin/simulator-records` | — (admins only) | [09](09-people-insights-admin.md) |
| Audit log | `/admin/audit` | Quality manager | [09](09-people-insights-admin.md) |
| Settings | `/admin/settings` | — (admins only) | [09](09-people-insights-admin.md) |
| Integrations | `/admin/integrations` | — (admins only) | [09](09-people-insights-admin.md) |
| Notification templates | `/admin/notification-templates` | CRM executive | [09](09-people-insights-admin.md) |
| Notification delivery log | `/admin/notification-logs` | CRM executive | [09](09-people-insights-admin.md) |
| AI assistant | `/admin/ai` | — (admins only) | [09](09-people-insights-admin.md) |
| Backups | `/admin/backups` | — (admins only) | [09](09-people-insights-admin.md) |

## What each role sees

The menu modules each default role opens, with the number of links it sees in each. The patient portal role is not in the staff menu (see [08](08-support-and-quality.md), Patient portal).

| Role | Responsibility | Modules in the menu (links) |
|---|---|---|
| Super admin | Full access to everything, including security settings | Everything |
| Hospital admin | Hospital administration, masters, users and reports | Tasks (2), Patients (4), Appointments (5), Front office (8), Health check-ups (4), Camp records (2), Emergency (2), Doctor's desk (4), Medical records (8), Operation theatre (4), Dialysis (4), Physiotherapy (2), Laboratory (1), Radiology (2), Blood bank (4), In-patients (8), Pharmacy (13), Stores and inventory (12), Purchase (6), Billing (21), Insurance (6), Doctor fees (5), Virtual care (1), CSSD (10), Dietary (4), Canteen (6), Bio-medical waste (1), Equipment and assets (5), Mortuary (1), Ambulance (1), Housekeeping (1), Linen and laundry (1), Patient relations (6), Patient feedback (4), Quality and safety (11), Human resources (16), Analytics (7), Approvals (1), Hospital setup (8), Privacy (7), Administration (10) |
| Doctor | Consultants and residents: EMR, orders, e-prescriptions | Tasks (1), Patients (2), Appointments (5), Front office (3), Health check-ups (1), Camp records (1), Emergency (2), Doctor's desk (5), Medical records (4), Operation theatre (4), Antimicrobial stewardship (1), Dialysis (4), Physiotherapy (2), Laboratory (6), Radiology (2), Cardiology (1), Blood bank (5), In-patients (7), Pharmacy (1), Virtual care (5), Dietary (3), Housekeeping (1), Quality and safety (4), Human resources (3), Approvals (1) |
| Nurse | Nursing care, vitals, ward operations | Tasks (1), Patients (3), Appointments (5), Front office (5), Health check-ups (1), Camp records (1), Emergency (1), Doctor's desk (1), Medical records (3), Operation theatre (3), Antimicrobial stewardship (1), Dialysis (4), Physiotherapy (2), Laboratory (7), Radiology (2), Cardiology (1), Blood bank (5), In-patients (8), Pharmacy (4), Stores and inventory (5), Virtual care (5), CSSD (9), Dietary (4), Bio-medical waste (1), Equipment and assets (5), Mortuary (1), Ambulance (1), Housekeeping (1), Linen and laundry (1), Quality and safety (4), Human resources (3), Approvals (1) |
| Front office | Registration, visits, queue and enquiries | Tasks (1), Patients (3), Appointments (5), Front office (8), Health check-ups (4), Camp records (1), Emergency (1), In-patients (5), Billing (9), Insurance (2), Virtual care (1), Ambulance (1), Patient relations (2), Quality and safety (3), Human resources (3), Analytics (4), Approvals (1), Privacy (1) |
| Billing | OP/IP billing and charge management | Tasks (1), Patients (3), Front office (4), Camp records (1), In-patients (4), Billing (16), Insurance (4), Dietary (3), Quality and safety (3), Human resources (3), Approvals (1) |
| Cashier | Payments, receipts and day-end closing | Tasks (1), Patients (2), Front office (3), Camp records (1), In-patients (4), Billing (14), Insurance (2), Quality and safety (3), Human resources (3), Approvals (1) |
| Insurance desk | Insurance verification, pre-authorisation and claims | Tasks (1), Patients (2), Front office (4), Camp records (1), In-patients (4), Billing (11), Insurance (6), Quality and safety (3), Human resources (3), Approvals (1) |
| Pharmacist | OP/IP pharmacy dispensing and pharmacy stock | Tasks (1), Patients (1), Front office (3), Camp records (1), Doctor's desk (1), Antimicrobial stewardship (1), In-patients (4), Pharmacy (13), Stores and inventory (12), Billing (1), Quality and safety (3), Human resources (3), Analytics (4), Approvals (1) |
| Lab technician | Sample collection, processing and result entry | Tasks (1), Patients (1), Front office (3), Camp records (1), Laboratory (12), Bio-medical waste (1), Quality and safety (3), Human resources (3) |
| Pathologist | Laboratory result verification and sign-off | Tasks (1), Patients (1), Front office (3), Camp records (1), Antimicrobial stewardship (1), Laboratory (12), Quality and safety (3), Human resources (3), Approvals (1) |
| Radiographer | Imaging acquisition and modality worklist | Tasks (1), Patients (1), Front office (3), Camp records (1), Laboratory (1), Radiology (2), Quality and safety (3), Human resources (3) |
| Radiologist | Imaging reporting and sign-off | Tasks (1), Patients (1), Front office (3), Camp records (1), Laboratory (1), Radiology (5), Quality and safety (3), Human resources (3) |
| Cardiology technician | ECG/Echo/TMT acquisition | Tasks (1), Patients (1), Front office (3), Camp records (1), Laboratory (1), Cardiology (1), Quality and safety (3), Human resources (3) |
| Cardiologist | Cardiology reporting and sign-off (give cardiologists the Doctor role as well) | Tasks (1), Patients (1), Front office (3), Camp records (1), Laboratory (1), Cardiology (2), Quality and safety (3), Human resources (3) |
| Store keeper | Stores, stock issues and receipts | Tasks (1), Camp records (1), Stores and inventory (12), Purchase (6), Equipment and assets (5), Linen and laundry (1), Quality and safety (3), Human resources (3), Approvals (1) |
| Purchase officer | Purchase requisitions, orders and vendors | Tasks (1), Camp records (1), Stores and inventory (12), Purchase (6), Equipment and assets (5), Quality and safety (3), Human resources (3), Approvals (1) |
| MRD officer | Medical records, coding and record requests | Tasks (1), Patients (3), Front office (3), Health check-ups (1), Camp records (1), Emergency (1), Doctor's desk (2), Medical records (10), Termination of pregnancy (2), In-patients (4), Quality and safety (3), Human resources (3), Analytics (4), Approvals (1), Privacy (2) |
| OT coordinator | Operation theatre scheduling and records | Tasks (1), Patients (1), Front office (3), Camp records (1), Operation theatre (5), CSSD (9), Bio-medical waste (1), Quality and safety (3), Human resources (3), Approvals (1) |
| Dialysis technician | Dialysis sessions and machines | Tasks (1), Patients (1), Front office (3), Camp records (1), Dialysis (4), Quality and safety (3), Human resources (3) |
| Physiotherapist | Physiotherapy assessment and sessions | Tasks (1), Patients (1), Front office (3), Camp records (1), Physiotherapy (2), Quality and safety (3), Human resources (3) |
| Blood bank officer | Blood donors, inventory and issue | Tasks (1), Patients (1), Front office (3), Camp records (1), Blood bank (7), Quality and safety (3), Human resources (3) |
| Dietitian | Diet orders and meal planning | Tasks (1), Patients (1), Front office (3), Camp records (1), In-patients (4), Dietary (4), Quality and safety (3), Human resources (3) |
| Canteen manager | Canteen menu and sales | Tasks (1), Camp records (1), Dietary (4), Canteen (6), Quality and safety (3), Human resources (3), Approvals (1) |
| CSSD technician | Sterilisation cycles and instrument sets | Tasks (1), Camp records (1), CSSD (10), Bio-medical waste (1), Quality and safety (3), Human resources (3) |
| Biomedical engineer | Assets, maintenance and calibration | Tasks (1), Camp records (1), Purchase (1), Equipment and assets (5), Quality and safety (3), Human resources (3) |
| HR manager | Employees, attendance, leave and payroll | Tasks (1), Camp records (1), Canteen (1), Quality and safety (3), Human resources (16), Approvals (1) |
| CRM executive | Leads, follow-ups, campaigns and feedback | Tasks (1), Patients (1), Appointments (5), Front office (4), Camp records (1), Patient relations (6), Patient feedback (4), Quality and safety (3), Human resources (3), Approvals (1), Administration (2) |
| Quality manager | Incidents, risk register and quality indicators | Tasks (1), Patients (1), Front office (3), Camp records (1), Medical records (1), Antimicrobial stewardship (1), Pharmacy (1), CSSD (9), Bio-medical waste (1), Housekeeping (1), Patient feedback (4), Quality and safety (11), Human resources (3), Analytics (4), Approvals (1), Privacy (4), Administration (1) |
| Accountant | Accounts hand-off, doctor fees and Tally | Tasks (1), Patients (1), Front office (3), Camp records (1), Purchase (2), Billing (19), Insurance (6), Doctor fees (5), Canteen (2), Quality and safety (3), Human resources (3), Analytics (4), Approvals (1) |
| MIS analyst | MIS reports and BI dashboards | Tasks (1), Camp records (1), Quality and safety (3), Human resources (3), Analytics (6) |
