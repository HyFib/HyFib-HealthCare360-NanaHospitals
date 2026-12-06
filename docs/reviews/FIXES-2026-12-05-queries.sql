-- Records the defects fixed on 5 December 2026 have already affected
-- ====================================================================
--
-- One query for each defect of docs/reviews/FIXES-2026-12-05.md that can have left something in the data, listing it
-- for the department that puts it right. The defects are described in FUNCTIONAL-E2E-2026-12-04.md (N1 to N7) and
-- CODE-REVIEW-2026-12-04.md (the others).
--
-- Nothing is changed. The file runs in one read-only transaction that is rolled back. It creates no table, view or
-- function and uses no psql command, so any SQL client can run it, under a role that may only read:
--
--   psql "host=<host> dbname=<database> user=<read-only role>" -X -f docs/reviews/FIXES-2026-12-05-queries.sql
--
-- Each query says how far its rows can be trusted:
--   exact       the fixed server refuses what the row records, or the row is the state the defect leaves;
--   candidates  the data cannot tell the defect from ordinary work: a person decides, row by row.
-- No query is limited to a period: each reads the whole history, and its rows carry their dates. (The repository's
-- history begins on 6 November 2026; the defects were found on 4 December and are fixed when this is deployed.)
--
-- Times are read and shown in India time, the server's default (HospitalTimeZone). A facility set to another time
-- zone has its days read in India time here.
--
-- Two defects left nothing in the data, so they have no query:
--   N2  the first "Check safety" on a new prescription showed no result. The server ran the check and saved the
--       draft, and signing still needed a check on screen.
--   N4  billing, at the lab overview's address, saw an empty page. The server refused the page's live updates,
--       logged the refusal and sent no data.

begin transaction isolation level repeatable read, read only;
set local timezone = 'Asia/Kolkata';
set local statement_timeout = '15min';


-- N7 (high): medico-legal intimations never printed from the app ------------------------------------------- exact
--
-- Both print buttons asked for an address that answered 404, so no intimation could be printed. The server audits
-- each print it serves, as "Printed MLC intimation <number>" (EmergencyEndpoints.Document), so an entry with no such
-- audit line was never printed from the app. Casualty confirms that each intimation went to the police station by
-- hand, and records it where it did not. intimation_recorded = 'no' means the entry itself records no intimation:
-- the statutory duty may still be open. Those rows come first.

select m.number                                                          as mlc_number,
       m.created_at                                                      as registered_at,
       p.uhid,
       p.full_name,
       m.police_station,
       case when m.intimated_at is null then 'no' else 'yes' end         as intimation_recorded,
       m.intimated_at,
       m.intimation_mode,
       m.police_entry_number
from clinical.mlc_records m
join patients.patients p on p.id = m.patient_id
where not m.is_deleted
  and not exists (select 1
                  from audit.audit_events e
                  where e.action = 'patient.accessed'
                    and e.occurred_at >= m.created_at
                    and e.summary = 'Printed MLC intimation ' || m.number)
order by m.intimated_at is null desc, m.created_at;


-- N5 (medium): a portal booking made twice ------------------------------------------------------------ candidates
--
-- After booking, and paying online, the portal's booking sheet showed nothing, so a patient could book and pay
-- again. Lists pairs of portal bookings of one patient with one doctor made within two hours of each other, where the
-- later one is not a reschedule of the earlier. paid_twice = true is a refund to consider. A patient may mean to book
-- twice, so a person decides.

select p.uhid,
       p.full_name,
       d.display_name                                                    as doctor,
       a.number                                                          as first_booking,
       a.booked_at                                                       as first_booked_at,
       a.starts_at                                                       as first_starts_at,
       a.status                                                          as first_status,
       a.payment_status                                                  as first_payment,
       a.amount_paid                                                     as first_paid,
       b.number                                                          as second_booking,
       b.booked_at                                                       as second_booked_at,
       b.starts_at                                                       as second_starts_at,
       b.status                                                          as second_status,
       b.payment_status                                                  as second_payment,
       b.amount_paid                                                     as second_paid,
       round(extract(epoch from b.booked_at - a.booked_at) / 60)         as minutes_between,
       a.payment_status = 'PaidOnline' and b.payment_status = 'PaidOnline' as paid_twice
from scheduling.appointments a
join scheduling.appointments b
  on b.patient_id = a.patient_id
 and b.practitioner_id = a.practitioner_id
 and b.channel = 'Portal'
 and not b.is_deleted
 and b.booked_at > a.booked_at
 and b.booked_at <= a.booked_at + interval '2 hours'
 and b.rescheduled_from_id is distinct from a.id
join patients.patients p on p.id = a.patient_id
left join org.practitioners d on d.id = a.practitioner_id
where a.channel = 'Portal'
  and not a.is_deleted
order by paid_twice desc, a.booked_at;


-- N1 (low): a same-day desk booking never checked in ---------------------------------------------------- candidates
--
-- "Check in now", offered after a desk booking for the same day, did not check the patient in: the appointment stayed
-- Booked. Lists the desk's same-day bookings that were never checked in and whose time has passed, with the patient's
-- visits that day that are not linked to the booking. A visit there means the patient was seen another way and the
-- booking was left open (or marked a no-show): front office closes it against that visit. With no visit, the patient
-- may have left unseen. Rows with a visit come first.

select a.number                                                          as appointment,
       a.booked_at,
       a.starts_at,
       a.status,
       a.channel,
       p.uhid,
       p.full_name,
       d.display_name                                                    as doctor,
       v.visits                                                          as visits_that_day
from scheduling.appointments a
join patients.patients p on p.id = a.patient_id
left join org.practitioners d on d.id = a.practitioner_id
left join lateral (
    select string_agg(v.visit_number || ' at ' || to_char(v.visited_at, 'HH24:MI'), ', ' order by v.visited_at) as visits
    from patients.visits v
    where v.patient_id = a.patient_id
      and v.visit_date = (a.starts_at at time zone 'Asia/Kolkata')::date
      and v.appointment_id is distinct from a.id
      and not v.is_deleted) v on true
where a.channel in ('WalkIn', 'Phone')
  and a.booked_by_user_id is not null
  and (a.booked_at at time zone 'Asia/Kolkata')::date = (a.starts_at at time zone 'Asia/Kolkata')::date
  and a.checked_in_at is null
  and a.status in ('Booked', 'Confirmed', 'NoShow')
  and a.starts_at < now()
  and not a.is_deleted
order by v.visits is null, a.starts_at;


-- medication-safety-1: doses the old dose reader misread ------------------------------------------------ candidates
--
-- The maximum-dose check read a dose from its first number and stopped at a comma, a slash or anything after the unit:
-- "1,500 mg" was 1 tablet and "100 mg/kg" was 100 mg. Lists the lines of signed prescriptions, of a medicine with a
-- maximum daily dose in the hospital's table, whose dose the old reader read and the fixed one reads differently or
-- not at all, with why. Where the true daily amount can be worked out (a number grouped with commas or spaces, or a
-- dose per kilogram with the weight last recorded before the prescription), it is shown beside the maximum, and the
-- lines above it come first: they passed the check at a dose above the maximum. A pharmacist reviews the rest, which
-- includes doses the old reader got right ("2 tab (500 mg)").

with line as (
    select i.id,
           pr.prescription_number,
           pr.signed_at,
           pr.status                                                     as prescription_status,
           pr.patient_id,
           i.drug_name,
           i.generic_name,
           i.dose,
           i.frequency,
           i.custom_frequency,
           i.doses_per_day,
           i.route,
           replace(replace(replace(replace(lower(btrim(i.dose)), '1½', '1.5'), '½', '0.5'), '¼', '0.25'), '¾', '0.75') as t,
           btrim(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(' ' || btrim(regexp_replace(regexp_replace(regexp_replace(lower(coalesce(coalesce(nullif(btrim(i.generic_name), ''), i.drug_name), '')), '[+/,&;]', ' + ', 'g'), '[^a-z0-9+]+', ' ', 'g'), ' +', ' ', 'g')) || ' ', ' potassium clavulanate ', ' clavulanate '), ' clavulanic acid ', ' clavulanate '), ' acetylsalicylic acid ', ' aspirin '), ' glyceryl trinitrate ', ' nitroglycerin '), ' ethinyl oestradiol ', ' ethinylestradiol '), ' ethinyl estradiol ', ' ethinylestradiol '), ' divalproex sodium ', ' valproate '), ' sodium valproate ', ' valproate '), ' valproic acid ', ' valproate '), ' co trimoxazole ', ' sulfamethoxazole + trimethoprim '), ' cotrimoxazole ', ' sulfamethoxazole + trimethoprim '), ' ethinyloestradiol ', ' ethinylestradiol '), ' acetaminophen ', ' paracetamol '), ' amoxycillin ', ' amoxicillin '), ' frusemide ', ' furosemide '), ' adrenaline ', ' epinephrine '), ' noradrenaline ', ' norepinephrine '), ' lignocaine ', ' lidocaine '), ' albuterol ', ' salbutamol '), ' thyroxine ', ' levothyroxine '), ' divalproex ', ' valproate '), ' cephalexin ', ' cefalexin '), ' cephazolin ', ' cefazolin '), ' sulphamethoxazole ', ' sulfamethoxazole '), ' sulphasalazine ', ' sulfasalazine '), ' sulphadiazine ', ' sulfadiazine '), ' oestradiol ', ' estradiol '), ' acyclovir ', ' aciclovir '), ' rifampin ', ' rifampicin '), ' gtn ', ' nitroglycerin ')) as name
    from clinical.prescription_items i
    join clinical.prescriptions pr on pr.id = i.prescription_id
    where not i.is_deleted
      and not pr.is_deleted
      and pr.signed_at is not null
      and coalesce(i.dose, '') <> ''),
read as (
    select line.*,
           regexp_match(t, '^([0-9]+(?:\.[0-9]+)?)(?:\s*/\s*([0-9]+))?\s*([a-zµ]+)?') as old,
           regexp_match(t, '^((?:[0-9]{1,3}(?:,[0-9]{3})+|[0-9]{1,2}(?:,[0-9]{2})+,[0-9]{3}|[0-9]{1,3}(?:[ \u00a0\u202f][0-9]{3})+|[0-9]+)(?:\.[0-9]+)?)(?:\s*/\s*([0-9]+))?\s*([[:alpha:]]+)?(.*)$') as new,
           regexp_match(t, '^((?:[0-9]{1,3}(?:,[0-9]{3})+|[0-9]{1,2}(?:,[0-9]{2})+,[0-9]{3}|[0-9]{1,3}(?:[ \u00a0\u202f][0-9]{3})+|[0-9]+)(?:\.[0-9]+)?)\s*(mg|mcg|µg|μg|gm|g)\s*(?:/|per\M)\s*kg\M(?:\s*(?:/|per\M)\s*dose\M)?(.*)$') as per_kg
    from line),
judged as (
    select read.*,
           regexp_replace(new[1], '[, \u00a0\u202f]', '', 'g')                    as new_number,
           (coalesce(new[3], '') || coalesce(new[4], '')) ~ '[0-9/+×*]|\m(per|kg|half|quarter|thousand|lakhs?|lacs?|million|crores?)\M' as new_refuses,
           per_kg is not null and per_kg[3] !~ '[0-9/+×*]|\m(per|kg|half|quarter|thousand|lakhs?|lacs?|million|crores?)\M' as is_per_kg
    from read
    where old is not null),
misread as (
    select judged.*,
           case
               when is_per_kg then 'a dose per kilogram, read as ' || old[1] || ' ' || coalesce(old[3], '')
               when new_refuses then 'more follows the number that changes the amount: "' || btrim(coalesce(new[3], '') || coalesce(new[4], '')) || '"'
               when new_number <> old[1] then 'a number grouped with commas or spaces (' || new[1] || '), read as ' || old[1]
               else 'read differently: was ' || old[1] || coalesce('/' || old[2], '') || ' ' || coalesce(old[3], '')
           end                                                           as why,
           coalesce(nullif(doses_per_day, 0),
                    case frequency
                        when 'OD' then 1 when 'HS' then 1 when 'STAT' then 1 when 'BD' then 2 when 'TDS' then 3 when 'QID' then 4
                        when 'Weekly' then 1.0 / 7
                    end,
                    case when frequency = 'Custom' and lower(btrim(custom_frequency)) ~ '^\s*[0-9]+(\.[0-9]+)?(\s*-\s*[0-9]+(\.[0-9]+)?){1,3}\s*$'
                         then (select sum(x::numeric) from unnest(regexp_split_to_array(lower(btrim(custom_frequency)), '\s*-\s*')) x)
                    end)                                                 as per_day
    from judged
    where is_per_kg
       or new_refuses
       or new_number <> old[1]
       or coalesce(new[2], '') <> coalesce(old[2], '')
       or coalesce(new[3], '') <> coalesce(old[3], '')),
limited as (
    select misread.*,
           lim.generic_name                                              as limit_for,
           lim.max_daily_dose_mg
    from misread
    join lateral (
        select l.generic_name, l.max_daily_dose_mg
        from clinical.drug_dose_limits l
        where l.is_active and not l.is_deleted and l.max_daily_dose_mg > 0
          and position(' ' || btrim(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(' ' || btrim(regexp_replace(regexp_replace(regexp_replace(lower(coalesce(l.generic_name, '')), '[+/,&;]', ' + ', 'g'), '[^a-z0-9+]+', ' ', 'g'), ' +', ' ', 'g')) || ' ', ' potassium clavulanate ', ' clavulanate '), ' clavulanic acid ', ' clavulanate '), ' acetylsalicylic acid ', ' aspirin '), ' glyceryl trinitrate ', ' nitroglycerin '), ' ethinyl oestradiol ', ' ethinylestradiol '), ' ethinyl estradiol ', ' ethinylestradiol '), ' divalproex sodium ', ' valproate '), ' sodium valproate ', ' valproate '), ' valproic acid ', ' valproate '), ' co trimoxazole ', ' sulfamethoxazole + trimethoprim '), ' cotrimoxazole ', ' sulfamethoxazole + trimethoprim '), ' ethinyloestradiol ', ' ethinylestradiol '), ' acetaminophen ', ' paracetamol '), ' amoxycillin ', ' amoxicillin '), ' frusemide ', ' furosemide '), ' adrenaline ', ' epinephrine '), ' noradrenaline ', ' norepinephrine '), ' lignocaine ', ' lidocaine '), ' albuterol ', ' salbutamol '), ' thyroxine ', ' levothyroxine '), ' divalproex ', ' valproate '), ' cephalexin ', ' cefalexin '), ' cephazolin ', ' cefazolin '), ' sulphamethoxazole ', ' sulfamethoxazole '), ' sulphasalazine ', ' sulfasalazine '), ' sulphadiazine ', ' sulfadiazine '), ' oestradiol ', ' estradiol '), ' acyclovir ', ' aciclovir '), ' rifampin ', ' rifampicin '), ' gtn ', ' nitroglycerin ')) || ' ' in ' ' || misread.name || ' ') > 0
          and (coalesce(btrim(l.route), '') = '' or coalesce(btrim(misread.route), '') = ''
               or position(' ' || btrim(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(' ' || btrim(regexp_replace(regexp_replace(regexp_replace(lower(coalesce(l.route, '')), '[+/,&;]', ' + ', 'g'), '[^a-z0-9+]+', ' ', 'g'), ' +', ' ', 'g')) || ' ', ' potassium clavulanate ', ' clavulanate '), ' clavulanic acid ', ' clavulanate '), ' acetylsalicylic acid ', ' aspirin '), ' glyceryl trinitrate ', ' nitroglycerin '), ' ethinyl oestradiol ', ' ethinylestradiol '), ' ethinyl estradiol ', ' ethinylestradiol '), ' divalproex sodium ', ' valproate '), ' sodium valproate ', ' valproate '), ' valproic acid ', ' valproate '), ' co trimoxazole ', ' sulfamethoxazole + trimethoprim '), ' cotrimoxazole ', ' sulfamethoxazole + trimethoprim '), ' ethinyloestradiol ', ' ethinylestradiol '), ' acetaminophen ', ' paracetamol '), ' amoxycillin ', ' amoxicillin '), ' frusemide ', ' furosemide '), ' adrenaline ', ' epinephrine '), ' noradrenaline ', ' norepinephrine '), ' lignocaine ', ' lidocaine '), ' albuterol ', ' salbutamol '), ' thyroxine ', ' levothyroxine '), ' divalproex ', ' valproate '), ' cephalexin ', ' cefalexin '), ' cephazolin ', ' cefazolin '), ' sulphamethoxazole ', ' sulfamethoxazole '), ' sulphasalazine ', ' sulfasalazine '), ' sulphadiazine ', ' sulfadiazine '), ' oestradiol ', ' estradiol '), ' acyclovir ', ' aciclovir '), ' rifampin ', ' rifampicin '), ' gtn ', ' nitroglycerin ')) || ' ' in ' ' || btrim(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(' ' || btrim(regexp_replace(regexp_replace(regexp_replace(lower(coalesce(misread.route, '')), '[+/,&;]', ' + ', 'g'), '[^a-z0-9+]+', ' ', 'g'), ' +', ' ', 'g')) || ' ', ' potassium clavulanate ', ' clavulanate '), ' clavulanic acid ', ' clavulanate '), ' acetylsalicylic acid ', ' aspirin '), ' glyceryl trinitrate ', ' nitroglycerin '), ' ethinyl oestradiol ', ' ethinylestradiol '), ' ethinyl estradiol ', ' ethinylestradiol '), ' divalproex sodium ', ' valproate '), ' sodium valproate ', ' valproate '), ' valproic acid ', ' valproate '), ' co trimoxazole ', ' sulfamethoxazole + trimethoprim '), ' cotrimoxazole ', ' sulfamethoxazole + trimethoprim '), ' ethinyloestradiol ', ' ethinylestradiol '), ' acetaminophen ', ' paracetamol '), ' amoxycillin ', ' amoxicillin '), ' frusemide ', ' furosemide '), ' adrenaline ', ' epinephrine '), ' noradrenaline ', ' norepinephrine '), ' lignocaine ', ' lidocaine '), ' albuterol ', ' salbutamol '), ' thyroxine ', ' levothyroxine '), ' divalproex ', ' valproate '), ' cephalexin ', ' cefalexin '), ' cephazolin ', ' cefazolin '), ' sulphamethoxazole ', ' sulfamethoxazole '), ' sulphasalazine ', ' sulfasalazine '), ' sulphadiazine ', ' sulfadiazine '), ' oestradiol ', ' estradiol '), ' acyclovir ', ' aciclovir '), ' rifampin ', ' rifampicin '), ' gtn ', ' nitroglycerin ')) || ' ') > 0)
        order by l.max_daily_dose_mg
        limit 1) lim on true),
worked as (
    select limited.*,
           w.weight_kg,
           w.recorded_at                                                 as weight_recorded_at,
           case
               when is_per_kg and w.weight_kg is not null
                   then regexp_replace(per_kg[1], '[, \u00a0\u202f]', '', 'g')::numeric
                        * case per_kg[2] when 'g' then 1000 when 'gm' then 1000 when 'mcg' then 0.001 when 'µg' then 0.001 when 'μg' then 0.001 else 1 end
                        * w.weight_kg * per_day
               when not is_per_kg and not new_refuses and new_number <> old[1] and new[3] in ('mg', 'g', 'gm', 'mcg', 'µg', 'μg')
                   then new_number::numeric
                        * case new[3] when 'g' then 1000 when 'gm' then 1000 when 'mcg' then 0.001 when 'µg' then 0.001 when 'μg' then 0.001 else 1 end
                        * per_day
           end                                                           as true_daily_mg
    from limited
    left join lateral (
        select v.weight_kg, v.recorded_at
        from clinical.vital_signs v
        where v.patient_id = limited.patient_id and v.weight_kg > 0 and not v.is_entered_in_error and not v.is_deleted
          and v.recorded_at <= limited.signed_at
        order by v.recorded_at desc, v.created_at desc
        limit 1) w on limited.is_per_kg)
select worked.prescription_number,
       worked.signed_at,
       worked.prescription_status,
       p.uhid,
       p.full_name,
       worked.drug_name,
       worked.dose,
       coalesce(nullif(worked.custom_frequency, ''), worked.frequency)   as frequency,
       worked.why,
       round(worked.per_day, 2)                                          as doses_a_day,
       worked.weight_kg,
       worked.weight_recorded_at,
       round(worked.true_daily_mg)                                       as true_daily_mg,
       worked.max_daily_dose_mg,
       worked.limit_for,
       worked.true_daily_mg > worked.max_daily_dose_mg                   as above_maximum
from worked
join patients.patients p on p.id = worked.patient_id
order by worked.true_daily_mg > worked.max_daily_dose_mg desc nulls last, worked.signed_at;


-- medication-safety-4: medicines that reached an in-patient with no doctor's order, and no allergy check ---- exact
--
-- A dose the ward charted as given with no order, and an issue (on a ward indent, or direct) of a medicine no doctor
-- had ordered for the stay, had no allergy or interaction check. The fixed server checks both when they are recorded
-- (MarService, InpatientPharmacyService). An issue is listed when its line carries no prescription line and no doctor's
-- order of the stay (a ward order, or a prescription's line on the chart) names its medicine by item or by generic
-- name; a repeat of a medicine issued before is listed too: the fixed server checks the first, and none was checked
-- then. Lists each of them for a patient with a drug allergy on record (active, of type Drug or Other), with what the
-- fixed check finds, matched as the server matches: the allergen itself, its class (a penicillin allergy and
-- amoxicillin), or a known cross-sensitivity (penicillins and cephalosporins). 'allergen' and 'class' are what the
-- fixed server now refuses, and come first: those patients were given a medicine they are recorded as allergic to, and
-- the ward looks for a reaction (and reports one as an adverse drug reaction). allergy_recorded tells whether the
-- allergy was on record at the time, or recorded later (a reaction may be why). Interactions are not matched here:
-- every row of the list went without that check as well.

with given as (
    -- a dose charted as given with no order (MarService: the extra-dose dialog's free text)
    select 'dose charted with no order'::text                            as path,
           m.patient_id,
           coalesce(m.administered_at, m.recorded_at, m.created_at)      as at,
           m.drug_name,
           null::text                                                    as generic_name,
           coalesce(nullif(m.dose, ''), '?')                             as detail,
           m.recorded_by_name                                            as by_whom
    from inpatient.medication_administrations m
    where m.medication_order_id is null and m.status = 'Given' and not m.is_deleted
    union all
    -- an issue line supplying no prescription line, of a medicine no doctor's order covered when it was issued
    select 'issue ' || ii.number,
           ii.patient_id,
           ii.issued_at,
           it.name,
           it.generic_name,
           il.quantity::text || ' issued, ' || il.amount::text || ' charged',
           u.display_name
    from pharmacy.ip_issue_lines il
    join pharmacy.ip_issues ii on ii.id = il.ip_issue_id and not ii.is_deleted
    join supplychain.items it on it.id = il.item_id and it.type = 'Drug'
    left join identity.users u on u.id = ii.issued_by_user_id
    where il.queue_line_id is null and il.prescription_line_id is null
      and not exists (select 1 from inpatient.medication_orders o
                      where o.admission_id = ii.admission_id and o.source <> 'Pharmacy'
                        and (o.drug_item_id = il.item_id
                             or (nullif(btrim(o.generic_name), '') is not null and upper(btrim(o.generic_name)) = upper(btrim(it.generic_name))))
                        and not o.is_deleted and o.created_at <= ii.issued_at
                        and (o.stopped_at is null or o.stopped_at > ii.issued_at) and (o.end_at is null or o.end_at > ii.issued_at))),
classes(key, name, aliases, members) as (values
    ('penicillins', 'Penicillins', array['penicillin', 'penicillins', 'pcn'], array['penicillin', 'benzylpenicillin', 'phenoxymethylpenicillin', 'amoxicillin', 'ampicillin', 'cloxacillin', 'dicloxacillin', 'flucloxacillin', 'piperacillin', 'ticarcillin']),
    ('cephalosporins', 'Cephalosporins', array['cephalosporin', 'cephalosporins'], array['cefalexin', 'cefadroxil', 'cefazolin', 'cefuroxime', 'cefaclor', 'cefprozil', 'cefixime', 'cefpodoxime', 'cefdinir', 'ceftriaxone', 'cefotaxime', 'ceftazidime', 'cefoperazone', 'cefepime', 'ceftaroline', 'cefoxitin', 'ceftizoxime']),
    ('carbapenems', 'Carbapenems', array['carbapenem', 'carbapenems'], array['meropenem', 'imipenem', 'ertapenem', 'doripenem', 'faropenem']),
    ('sulfonamides', 'Sulfonamide antibiotics', array['sulfa', 'sulpha', 'sulfa drugs', 'sulpha drugs', 'sulfonamide', 'sulfonamides', 'sulphonamide', 'sulphonamides'], array['sulfamethoxazole', 'sulfadiazine', 'sulfasalazine', 'sulfacetamide']),
    ('nsaids', 'NSAIDs', array['nsaid', 'nsaids', 'non steroidal anti inflammatory', 'non steroidal anti inflammatory drugs'], array['aspirin', 'ibuprofen', 'diclofenac', 'naproxen', 'aceclofenac', 'mefenamic acid', 'ketorolac', 'indomethacin', 'piroxicam', 'meloxicam', 'etoricoxib', 'celecoxib', 'nimesulide', 'etodolac', 'flurbiprofen', 'ketoprofen', 'dexketoprofen', 'lornoxicam']),
    ('fluoroquinolones', 'Fluoroquinolones', array['quinolone', 'quinolones', 'fluoroquinolone', 'fluoroquinolones'], array['ciprofloxacin', 'levofloxacin', 'ofloxacin', 'norfloxacin', 'moxifloxacin', 'gatifloxacin', 'prulifloxacin']),
    ('macrolides', 'Macrolides', array['macrolide', 'macrolides'], array['azithromycin', 'clarithromycin', 'erythromycin', 'roxithromycin']),
    ('tetracyclines', 'Tetracyclines', array['tetracyclines'], array['doxycycline', 'minocycline', 'tetracycline']),
    ('aminoglycosides', 'Aminoglycosides', array['aminoglycoside', 'aminoglycosides'], array['gentamicin', 'amikacin', 'tobramycin', 'streptomycin', 'netilmicin']),
    ('opioids', 'Opioids', array['opioid', 'opioids', 'opiate', 'opiates'], array['morphine', 'codeine', 'tramadol', 'tapentadol', 'fentanyl', 'pethidine', 'oxycodone', 'hydromorphone', 'buprenorphine', 'methadone']),
    ('ace-inhibitors', 'ACE inhibitors', array['ace inhibitor', 'ace inhibitors', 'acei'], array['enalapril', 'ramipril', 'lisinopril', 'perindopril', 'captopril', 'fosinopril', 'trandolapril'])),
cross_sensitive(from_class, to_class, severity) as (values ('penicillins', 'cephalosporins', 'Moderate'), ('penicillins', 'carbapenems', 'Minor'), ('cephalosporins', 'penicillins', 'Moderate')),
allergy as (
    select a.patient_id, a.allergen, a.severity, a.reaction, a.recorded_at,
           btrim(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(' ' || btrim(regexp_replace(regexp_replace(regexp_replace(lower(coalesce(a.allergen, '')), '[+/,&;]', ' + ', 'g'), '[^a-z0-9+]+', ' ', 'g'), ' +', ' ', 'g')) || ' ', ' potassium clavulanate ', ' clavulanate '), ' clavulanic acid ', ' clavulanate '), ' acetylsalicylic acid ', ' aspirin '), ' glyceryl trinitrate ', ' nitroglycerin '), ' ethinyl oestradiol ', ' ethinylestradiol '), ' ethinyl estradiol ', ' ethinylestradiol '), ' divalproex sodium ', ' valproate '), ' sodium valproate ', ' valproate '), ' valproic acid ', ' valproate '), ' co trimoxazole ', ' sulfamethoxazole + trimethoprim '), ' cotrimoxazole ', ' sulfamethoxazole + trimethoprim '), ' ethinyloestradiol ', ' ethinylestradiol '), ' acetaminophen ', ' paracetamol '), ' amoxycillin ', ' amoxicillin '), ' frusemide ', ' furosemide '), ' adrenaline ', ' epinephrine '), ' noradrenaline ', ' norepinephrine '), ' lignocaine ', ' lidocaine '), ' albuterol ', ' salbutamol '), ' thyroxine ', ' levothyroxine '), ' divalproex ', ' valproate '), ' cephalexin ', ' cefalexin '), ' cephazolin ', ' cefazolin '), ' sulphamethoxazole ', ' sulfamethoxazole '), ' sulphasalazine ', ' sulfasalazine '), ' sulphadiazine ', ' sulfadiazine '), ' oestradiol ', ' estradiol '), ' acyclovir ', ' aciclovir '), ' rifampin ', ' rifampicin '), ' gtn ', ' nitroglycerin '))                                           as allergen_name
    from clinical.allergies a
    where a.status = 'Active' and a.type in ('Drug', 'Other') and not a.is_deleted),
medicine as (
    select g.*,
           btrim(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(' ' || btrim(regexp_replace(regexp_replace(regexp_replace(lower(coalesce(g.drug_name, '')), '[+/,&;]', ' + ', 'g'), '[^a-z0-9+]+', ' ', 'g'), ' +', ' ', 'g')) || ' ', ' potassium clavulanate ', ' clavulanate '), ' clavulanic acid ', ' clavulanate '), ' acetylsalicylic acid ', ' aspirin '), ' glyceryl trinitrate ', ' nitroglycerin '), ' ethinyl oestradiol ', ' ethinylestradiol '), ' ethinyl estradiol ', ' ethinylestradiol '), ' divalproex sodium ', ' valproate '), ' sodium valproate ', ' valproate '), ' valproic acid ', ' valproate '), ' co trimoxazole ', ' sulfamethoxazole + trimethoprim '), ' cotrimoxazole ', ' sulfamethoxazole + trimethoprim '), ' ethinyloestradiol ', ' ethinylestradiol '), ' acetaminophen ', ' paracetamol '), ' amoxycillin ', ' amoxicillin '), ' frusemide ', ' furosemide '), ' adrenaline ', ' epinephrine '), ' noradrenaline ', ' norepinephrine '), ' lignocaine ', ' lidocaine '), ' albuterol ', ' salbutamol '), ' thyroxine ', ' levothyroxine '), ' divalproex ', ' valproate '), ' cephalexin ', ' cefalexin '), ' cephazolin ', ' cefazolin '), ' sulphamethoxazole ', ' sulfamethoxazole '), ' sulphasalazine ', ' sulfasalazine '), ' sulphadiazine ', ' sulfadiazine '), ' oestradiol ', ' estradiol '), ' acyclovir ', ' aciclovir '), ' rifampin ', ' rifampicin '), ' gtn ', ' nitroglycerin '))                                          as item_name,
           array(select (select case when max(i) filter (where not (w = any(array['hydrochloride', 'hcl', 'dihydrochloride', 'hydrobromide', 'sodium', 'disodium', 'potassium', 'calcium', 'magnesium', 'besylate', 'besilate', 'maleate', 'mesylate', 'mesilate', 'succinate', 'tartrate', 'citrate', 'sulfate', 'sulphate', 'phosphate', 'fumarate', 'hyclate', 'monohydrate', 'dihydrate', 'trihydrate', 'anhydrous', 'acetate', 'bromide', 'dipropionate', 'propionate', 'furoate', 'valerate', 'xinafoate', 'tromethamine', 'trometamol']))) is null then c else array_to_string((string_to_array(c, ' '))[1:max(i) filter (where not (w = any(array['hydrochloride', 'hcl', 'dihydrochloride', 'hydrobromide', 'sodium', 'disodium', 'potassium', 'calcium', 'magnesium', 'besylate', 'besilate', 'maleate', 'mesylate', 'mesilate', 'succinate', 'tartrate', 'citrate', 'sulfate', 'sulphate', 'phosphate', 'fumarate', 'hyclate', 'monohydrate', 'dihydrate', 'trihydrate', 'anhydrous', 'acetate', 'bromide', 'dipropionate', 'propionate', 'furoate', 'valerate', 'xinafoate', 'tromethamine', 'trometamol'])))], ' ') end from unnest(string_to_array(c, ' ')) with ordinality as u(w, i))
                 from regexp_split_to_table(btrim(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(replace(' ' || btrim(regexp_replace(regexp_replace(regexp_replace(lower(coalesce(coalesce(nullif(btrim(g.generic_name), ''), g.drug_name), '')), '[+/,&;]', ' + ', 'g'), '[^a-z0-9+]+', ' ', 'g'), ' +', ' ', 'g')) || ' ', ' potassium clavulanate ', ' clavulanate '), ' clavulanic acid ', ' clavulanate '), ' acetylsalicylic acid ', ' aspirin '), ' glyceryl trinitrate ', ' nitroglycerin '), ' ethinyl oestradiol ', ' ethinylestradiol '), ' ethinyl estradiol ', ' ethinylestradiol '), ' divalproex sodium ', ' valproate '), ' sodium valproate ', ' valproate '), ' valproic acid ', ' valproate '), ' co trimoxazole ', ' sulfamethoxazole + trimethoprim '), ' cotrimoxazole ', ' sulfamethoxazole + trimethoprim '), ' ethinyloestradiol ', ' ethinylestradiol '), ' acetaminophen ', ' paracetamol '), ' amoxycillin ', ' amoxicillin '), ' frusemide ', ' furosemide '), ' adrenaline ', ' epinephrine '), ' noradrenaline ', ' norepinephrine '), ' lignocaine ', ' lidocaine '), ' albuterol ', ' salbutamol '), ' thyroxine ', ' levothyroxine '), ' divalproex ', ' valproate '), ' cephalexin ', ' cefalexin '), ' cephazolin ', ' cefazolin '), ' sulphamethoxazole ', ' sulfamethoxazole '), ' sulphasalazine ', ' sulfasalazine '), ' sulphadiazine ', ' sulfadiazine '), ' oestradiol ', ' estradiol '), ' acyclovir ', ' aciclovir '), ' rifampin ', ' rifampicin '), ' gtn ', ' nitroglycerin ')), '\s*(\+|\mand\M|\mwith\M)\s*') c
                 where length(c) > 1 and c not in ('and', 'with'))      as components
    from given g
    where exists (select 1 from allergy a where a.patient_id = g.patient_id)),
matched as (
    select m.*, a.allergen, a.severity, a.reaction, a.recorded_at as allergy_recorded_at,
           array(select (select case when max(i) filter (where not (w = any(array['hydrochloride', 'hcl', 'dihydrochloride', 'hydrobromide', 'sodium', 'disodium', 'potassium', 'calcium', 'magnesium', 'besylate', 'besilate', 'maleate', 'mesylate', 'mesilate', 'succinate', 'tartrate', 'citrate', 'sulfate', 'sulphate', 'phosphate', 'fumarate', 'hyclate', 'monohydrate', 'dihydrate', 'trihydrate', 'anhydrous', 'acetate', 'bromide', 'dipropionate', 'propionate', 'furoate', 'valerate', 'xinafoate', 'tromethamine', 'trometamol']))) is null then c else array_to_string((string_to_array(c, ' '))[1:max(i) filter (where not (w = any(array['hydrochloride', 'hcl', 'dihydrochloride', 'hydrobromide', 'sodium', 'disodium', 'potassium', 'calcium', 'magnesium', 'besylate', 'besilate', 'maleate', 'mesylate', 'mesilate', 'succinate', 'tartrate', 'citrate', 'sulfate', 'sulphate', 'phosphate', 'fumarate', 'hyclate', 'monohydrate', 'dihydrate', 'trihydrate', 'anhydrous', 'acetate', 'bromide', 'dipropionate', 'propionate', 'furoate', 'valerate', 'xinafoate', 'tromethamine', 'trometamol'])))], ' ') end from unnest(string_to_array(c, ' ')) with ordinality as u(w, i))
                 from regexp_split_to_table(a.allergen_name, '\s*(\+|\mand\M|\mwith\M)\s*') c
                 where length(c) > 1 and c not in ('and', 'with'))      as allergen_components,
           array(select k.key from classes k
                 where exists (select 1 from unnest(k.members) x, unnest(m.components) c where position(' ' || x || ' ' in ' ' || c || ' ') > 0)) as item_classes,
           array(select k.key from classes k
                 where exists (select 1 from unnest(k.aliases || k.members) x where position(' ' || x || ' ' in ' ' || a.allergen_name || ' ') > 0)) as allergen_classes
    from medicine m
    join allergy a on a.patient_id = m.patient_id and a.allergen_name <> ''),
found as (
    select matched.*,
           case
               when exists (select 1 from unnest(allergen_components) ac
                            where position(' ' || ac || ' ' in ' ' || item_name || ' ') > 0
                               or exists (select 1 from unnest(components) c
                                          where position(' ' || ac || ' ' in ' ' || c || ' ') > 0
                                             or position(' ' || c || ' ' in ' ' || ac || ' ') > 0))
                   then 'allergen'
               when item_classes && allergen_classes then 'class'
               when exists (select 1 from cross_sensitive x where x.from_class = any(allergen_classes) and x.to_class = any(item_classes))
                   then 'cross-sensitivity'
               else 'none'
           end                                                           as finding
    from matched)
select f.at,
       f.path,
       p.uhid,
       p.full_name,
       f.drug_name,
       f.detail,
       f.by_whom,
       f.allergen,
       f.severity                                                        as allergy_severity,
       f.reaction,
       f.finding,
       case when f.allergy_recorded_at <= f.at then 'on record' else 'recorded later' end as allergy_recorded
from found f
join patients.patients p on p.id = f.patient_id
order by case f.finding when 'allergen' then 0 when 'class' then 1 when 'cross-sensitivity' then 2 else 3 end, f.at;


-- medication-safety-3: doses that broke a weekly, alternate-day or other interval order --------------------- exact
--
-- An order whose frequency names an interval the ward round does not schedule (weekly, alternate days, twice weekly,
-- every 72 hours) left each dose to the extra-dose dialog, and nothing judged it, so weekly methotrexate could be
-- charted every day. The interval is read from the frequency as the server reads it (DoseInterval.Of): in hours, no
-- two doses closer than that, to the minute; in days, at most so many doses on any run of so many days, counted in
-- India's days. Lists each order with a run of doses that breaks it, and the doses in the first such run.

with interval_of as (
    select o.id                                                          as order_id,
           o.patient_id,
           o.drug_name,
           o.frequency,
           w,
           case
               when w in ('ALTERNATEDAY', 'ALTERNATEDAYS', 'ALTERNATIVEDAY', 'ALTERNATIVEDAYS', 'ONALTERNATEDAYS', 'ONALTERNATIVEDAYS',
                          'EVERYALTERNATEDAY', 'ALTDAY', 'ALTDAYS', 'EVERYOTHERDAY', 'EOD', 'QOD') then array[0, 1, 2]
               when w in ('WEEKLY', 'EVERYWEEK', 'ONCEEVERYWEEK', 'QW', 'QWK', 'QWEEK') then array[0, 1, 7]
               when w in ('FORTNIGHTLY', 'ONCEAFORTNIGHT', 'ONCEINAFORTNIGHT', 'EVERYFORTNIGHT', 'EVERYOTHERWEEK', 'EVERYALTERNATEWEEK',
                          'ALTERNATEWEEKS', 'ONALTERNATEWEEKS') then array[0, 1, 14]
               when w in ('MONTHLY', 'ONCEMONTHLY', 'ONCEAMONTH', 'ONCEPERMONTH', 'ONCEINAMONTH', 'ONCEEVERYMONTH', 'EVERYMONTH', 'QMONTH')
                   then array[0, 1, 28]
               when w ~ '^(Q|EVERY|ONCEEVERY|ONCEIN)?[0-9]{1,3}(H|HR|HRS|HOUR|HOURS|HOURLY|HRLY)$'
                   then case when substring(w from '([0-9]{1,3})(H|HR|HRS|HOUR|HOURS|HOURLY|HRLY)$')::int > 24
                             then array[substring(w from '([0-9]{1,3})(H|HR|HRS|HOUR|HOURS|HOURLY|HRLY)$')::int, 1, 0] end
               when every is not null and every_n > 0
                   then case when every_n * case when every[2] in ('D', 'DAY', 'DAYS') then 1
                                                 when every[2] in ('W', 'WK', 'WKS', 'WEEK', 'WEEKS') then 7 else 28 end >= 2
                             then array[0, 1, every_n * case when every[2] in ('D', 'DAY', 'DAYS') then 1
                                                             when every[2] in ('W', 'WK', 'WKS', 'WEEK', 'WEEKS') then 7 else 28 end] end
               when times_a_week between 1 and 6 then array[0, times_a_week, 7]
               when w ~ ('^(EVERY|EACH|ON|WEEKLYON|WEEKLY|(ONCE|TWICE|THRICE)(AWEEK|WEEKLY)(ON)?)?'
                         || '((MONDAY|MON|TUESDAY|TUES|TUE|WEDNESDAY|WEDS|WED|THURSDAY|THURS|THUR|THU|FRIDAY|FRI|SATURDAY|SAT|SUNDAY|SUN)S?(AND)?)+'
                         || '(ONLY|WEEKLY|EVERYWEEK|EACHWEEK)?$')
                   then case when greatest(weekdays, stated) between 1 and 6 then array[0, greatest(weekdays, stated), 7] end
           end::int[]                                                    as rule
    from inpatient.medication_orders o
    cross join lateral (select upper(regexp_replace(o.frequency, '[^A-Za-z0-9]', '', 'g')) as w) words
    cross join lateral (
        select regexp_match(w, '^(?:Q|EVERY|ONCEEVERY|ONCEIN)([0-9]{1,2}|ONE|TWO|THREE|FOUR|FIVE|SIX|SEVEN|EIGHT|NINE|TEN|SECOND|THIRD|FOURTH|FIFTH|SIXTH|SEVENTH|2ND|3RD|4TH|5TH|6TH|7TH)(D|DAY|DAYS|W|WK|WKS|WEEK|WEEKS|MONTH|MONTHS|MTH|MTHS)$') as every) e
    cross join lateral (
        select case
                   when every is null then null
                   when every[1] ~ '^[0-9]+$' then every[1]::int
                   else (array[1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 2, 3, 4, 5, 6, 7, 2, 3, 4, 5, 6, 7])[array_position(
                            array['ONE', 'TWO', 'THREE', 'FOUR', 'FIVE', 'SIX', 'SEVEN', 'EIGHT', 'NINE', 'TEN', 'SECOND', 'THIRD', 'FOURTH',
                                  'FIFTH', 'SIXTH', 'SEVENTH', '2ND', '3RD', '4TH', '5TH', '6TH', '7TH'], every[1])]
               end                                                       as every_n,
               (select case k when 'ONCE' then 1 when 'ONE' then 1 when 'TWICE' then 2 when 'TWO' then 2 when 'THRICE' then 3
                              when 'THREE' then 3 when 'FOUR' then 4 when 'FIVE' then 5 when 'SIX' then 6 else k::int end
                from (select (regexp_match(w, '^(ONCE|TWICE|THRICE|ONE|TWO|THREE|FOUR|FIVE|SIX|[1-6])(?:TIMES|TIME|X)?(?:WEEKLY|AWEEK|PERWEEK|INAWEEK|EVERYWEEK|AWK|PERWK)$'))[1] as k) t
                where k is not null)                                     as times_a_week,
               (select count(distinct left(d[1], 3))
                from regexp_matches(w, '(MONDAY|MON|TUESDAY|TUES|TUE|WEDNESDAY|WEDS|WED|THURSDAY|THURS|THUR|THU|FRIDAY|FRI|SATURDAY|SAT|SUNDAY|SUN)S?(?:AND)?', 'g') d) as weekdays,
               coalesce((select case k when 'ONCE' then 1 when 'TWICE' then 2 else 3 end
                         from (select (regexp_match(w, '^(ONCE|TWICE|THRICE)(?:AWEEK|WEEKLY)'))[1] as k) t where k is not null), 0) as stated) n
    where not o.is_deleted
      and length(o.frequency) between 1 and 64
      and w <> ''),
dose as (
    select i.order_id, i.patient_id, i.drug_name, i.frequency, i.rule,
           m.administered_at                                             as at,
           (m.administered_at at time zone 'Asia/Kolkata')::date         as day,
           m.recorded_by_name
    from interval_of i
    join inpatient.medication_administrations m
      on m.medication_order_id = i.order_id and m.status = 'Given' and m.administered_at is not null and not m.is_deleted
    where i.rule is not null),
broken as (
    -- in hours: a dose less than the interval after the one before it
    select d.order_id, d.rule, d.previous as run_from, d.at as run_to
    from (select dose.*, lag(at) over (partition by order_id order by at) as previous from dose where rule[1] > 0) d
    where d.previous is not null and d.at - d.previous < make_interval(hours => d.rule[1])
    union all
    -- in days: more doses than allowed on the run of days that starts on a dose's day
    select d.order_id, d.rule, d.day::timestamptz, (d.day + d.rule[3] - 1)::timestamptz
    from dose d
    where d.rule[1] = 0
      and (select count(*) from dose e where e.order_id = d.order_id and e.day between d.day and d.day + d.rule[3] - 1) > d.rule[2]),
first_broken as (
    select distinct on (order_id) order_id, rule, run_from, run_to from broken order by order_id, run_from)
select p.uhid,
       p.full_name,
       o.drug_name,
       o.dose,
       o.frequency,
       case when fb.rule[1] > 0 then 'at least ' || fb.rule[1] || ' hours between doses'
            else 'at most ' || fb.rule[2] || ' on any ' || fb.rule[3] || ' days running' end as rule,
       (select string_agg(to_char(d.at, 'DD-MM-YYYY HH24:MI') || coalesce(' by ' || nullif(d.recorded_by_name, ''), ''), '; ' order by d.at)
        from dose d
        where d.order_id = o.id
          and case when fb.rule[1] > 0 then d.at between fb.run_from and fb.run_to
                   else d.day between fb.run_from::date and fb.run_to::date end) as first_doses_breaking_it,
       (select count(*) from dose d where d.order_id = o.id)               as doses_given
from first_broken fb
join inpatient.medication_orders o on o.id = fb.order_id
join patients.patients p on p.id = o.patient_id
order by fb.run_from;


-- medication-safety-6: round doses charted as given long before they were due ------------------------------ exact
--
-- With the clock at 07:50, a nurse could press Given on the 8 pm dose and chart it as given at 07:50, which leaves the
-- evening dose looking given, or doubles the morning one. Lists the doses of the round charted as given more than the
-- ward's grace period before their slot (inpatient.marGraceMinutes, 30 minutes unless the facility set 5 to 240), or
-- before their order was written: the fixed server refuses both (MedicationAdministration.Record, MarRules.TooEarly).
-- The ward checks what the patient was really given that day.

with grace as (
    select f.id                                                          as facility_id,
           coalesce((select case when (s.value #>> '{}') ~ '^[0-9]{1,3}$' and (s.value #>> '{}')::int between 5 and 240
                                 then (s.value #>> '{}')::int end
                     from platform.system_settings s
                     where s.key = 'inpatient.marGraceMinutes' and not s.is_deleted and (s.facility_id = f.id or s.facility_id is null)
                     order by s.facility_id is null
                     limit 1), 30)                                       as minutes
    from org.facilities f)
select m.administered_at                                                 as charted_as_given_at,
       m.scheduled_at                                                    as dose_due_at,
       round(extract(epoch from m.scheduled_at - m.administered_at) / 3600, 1) as hours_early,
       g.minutes                                                         as grace_minutes,
       case when o.created_at is not null and m.administered_at < o.created_at then 'before the order was written'
            else 'before the grace period' end                           as why,
       p.uhid,
       p.full_name,
       m.drug_name,
       m.dose,
       m.recorded_by_name,
       m.recorded_at
from inpatient.medication_administrations m
join patients.patients p on p.id = m.patient_id
left join inpatient.medication_orders o on o.id = m.medication_order_id
left join grace g on g.facility_id = m.facility_id
where m.status = 'Given'
  and not m.is_ad_hoc
  and not m.is_deleted
  and m.administered_at is not null
  and (m.administered_at < m.scheduled_at - make_interval(mins => coalesce(g.minutes, 30))
       or (o.created_at is not null and m.administered_at < o.created_at))
order by m.scheduled_at;


-- platform-integrity-1: what past merges left on the record merged away ----------------------------------- exact
--
-- A merge moved only some of the duplicate's records to the record kept: the emergency case with its MLC entry and
-- wound certificates, IDSP notifiable cases and many more stayed on the duplicate, and the record kept does not show
-- them. The fixed merge moves them, but only for merges from now on. Four queries: the count left behind in every
-- table with a patient column; the medico-legal and notifiable records in detail; deaths recorded on a duplicate that
-- the record kept does not show; and restrictions (VIP, sensitive categories) on a duplicate that the record kept
-- lacks. A merge into a record later merged itself is followed to the record in use.

-- (a) For every column of the database that names a patient: the rows on records merged away. kept_by_design names the
-- reason a merge leaves the column where it is (the Keeps rules of each module's IPatientMergeMap, which
-- PatientMergeCoverageTests checks). Four tables a merge moves keep a duplicate's row where the record it was merged
-- into has its own, as a patient holds one: a dialysis profile in each unit, a nominee, a verified guardian consent and
-- a death certificate. Those rows are counted on a line of their own, with the rule. Every other count is left behind
-- by the defect. No screen moves rows for a merge already made: the module that owns each table moves its rows as its
-- fixed merge handler would, with medical records. The audit trail is not counted: it is append-only and names the
-- record as it was.

with kept(table_schema, table_name, column_name, reason) as (values
    ('ai', 'usage_records', 'patient_id', 'A log of what an AI call cost and for whom, kept as it was made.'),
    ('audit', 'audit_events', 'patient_id', 'The audit trail: append-only and hash-chained. The merge''s own entry names both records.'),
    ('diagnostics', 'cardiology_reports', 'patient_id', 'Kept as issued: a tube, an image or a report carries the UHID it was issued under, which the analyser''s identity check, the PACS link and the statutory registers rely on; the record kept shows it through MergedRecords.'),
    ('diagnostics', 'cardiology_studies', 'patient_id', 'Kept as issued: a tube, an image or a report carries the UHID it was issued under, which the analyser''s identity check, the PACS link and the statutory registers rely on; the record kept shows it through MergedRecords.'),
    ('diagnostics', 'critical_call_logs', 'patient_id', 'The record of a critical value telephoned, kept with the result it was for, which is kept as issued.'),
    ('diagnostics', 'form_f', 'patient_id', 'A PCPNDT Form F: a statutory register entry, kept as filed with the scan it was for.'),
    ('diagnostics', 'imaging_studies', 'patient_id', 'Kept as issued: a tube, an image or a report carries the UHID it was issued under, which the analyser''s identity check, the PACS link and the statutory registers rely on; the record kept shows it through MergedRecords.'),
    ('diagnostics', 'lab_orders', 'patient_id', 'Kept as issued: a tube, an image or a report carries the UHID it was issued under, which the analyser''s identity check, the PACS link and the statutory registers rely on; the record kept shows it through MergedRecords.'),
    ('diagnostics', 'lab_reports', 'patient_id', 'Kept as issued: a tube, an image or a report carries the UHID it was issued under, which the analyser''s identity check, the PACS link and the statutory registers rely on; the record kept shows it through MergedRecords.'),
    ('diagnostics', 'lab_results', 'patient_id', 'Kept as issued: a tube, an image or a report carries the UHID it was issued under, which the analyser''s identity check, the PACS link and the statutory registers rely on; the record kept shows it through MergedRecords.'),
    ('diagnostics', 'lab_samples', 'patient_id', 'Kept as issued: a tube, an image or a report carries the UHID it was issued under, which the analyser''s identity check, the PACS link and the statutory registers rely on; the record kept shows it through MergedRecords.'),
    ('diagnostics', 'lab_unmatched_results', 'patient_id', 'An analyser''s result that matched no tube: the patient it was thought to be is the lab''s clue, kept as recorded.'),
    ('diagnostics', 'radiology_reports', 'patient_id', 'Kept as issued: a tube, an image or a report carries the UHID it was issued under, which the analyser''s identity check, the PACS link and the statutory registers rely on; the record kept shows it through MergedRecords.'),
    ('identity', 'users', 'patient_id', 'A portal account''s patient is followed forward at sign-in (PortalAccountPatient.FollowAsync).'),
    ('identity', 'witness_confirmations', 'patient_id', 'Who witnessed what, for the record it was used for within minutes of being given.'),
    ('interop', 'abdm_abha_verifications', 'patient_id', 'An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService).'),
    ('interop', 'abdm_care_contexts', 'patient_id', 'A care context linked to the patient''s ABHA under its reference number, which their PHR app holds; the export follows the merge link forward.'),
    ('interop', 'abdm_consent_artefacts', 'patient_id', 'An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService).'),
    ('interop', 'abdm_consent_requests', 'patient_id', 'An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService).'),
    ('interop', 'abdm_consents', 'patient_id', 'An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService).'),
    ('interop', 'abdm_discoveries', 'patient_id', 'An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService).'),
    ('interop', 'abdm_health_information_requests', 'patient_id', 'An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService).'),
    ('interop', 'abdm_link_requests', 'patient_id', 'An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService).'),
    ('interop', 'abdm_profile_shares', 'patient_id', 'An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService).'),
    ('interop', 'abdm_received_records', 'patient_id', 'An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService). Open: the record kept does not list it (AbdmHealthInformationService.ListAsync reads by the record''s own id); see the fixes report.'),
    ('interop', 'abdm_transfers', 'patient_id', 'An exchange with the ABDM gateway, kept as it was made for that UHID; the export follows the merge link forward to the record kept (AbdmBundleService).'),
    ('interop', 'smart_access_tokens', 'patient_id', 'A minutes-long SMART token, refused once its patient is merged (SmartAuthorization).'),
    ('interop', 'smart_authorization_codes', 'patient_id', 'A single-use, ten-minute SMART code, refused once its patient is merged (SmartAuthorization).'),
    ('patients', 'break_glass_grants', 'patient_id', 'An audited emergency opening of that record by one user: a record of access to it, not of the patient''s care.'),
    ('patients', 'downtime_numbers', 'patient_id', 'A number of a paper downtime block: the register of what was issued, and for which record it was entered.'),
    ('patients', 'downtime_uhids', 'patient_id', 'The UHID issued on paper for that record: the duplicate''s own number.'),
    ('patients', 'portal_family_codes', 'patient_id', 'A minutes-long code for a family member, left to expire.'),
    ('patients', 'portal_links', 'patient_id', 'A seven-day link to the portal sent to the record''s number, no longer honoured once the record is merged.'),
    ('platform', 'approval_requests', 'patient_id', 'A decision asked for about that record (the merge itself among them), kept as it was asked.'),
    ('platform', 'notification_logs', 'patient_id', 'A log of messages as they were sent to that UHID''s contacts, with their delivery receipts.'),
    ('platform', 'whatsapp_opt_ins', 'patient_id', 'Consent to WhatsApp reminders goes by phone number; the patient is noted for context only.'),
    ('privacy', 'breach_affected_patients', 'patient_id', 'Who a breach affected, as notified at the time: a record of the breach, not of the patient''s care.'),
    ('privacy', 'erasure_replays', 'patient_id', 'An erasure to replay after a restore, for exactly the record it erased.')),
kept_when(table_schema, table_name, column_name, condition, reason) as (values
    ('specialtycare', 'dialysis_profiles', 'patient_id',
     'exists (select 1 from specialtycare.dialysis_profiles t where t.patient_id = p.merged_into_patient_id and t.facility_id = x.facility_id)',
     'Kept, deactivated, where the record kept has a profile in the same unit: one profile per patient in a unit (PatientMergeHandler, SpecialtyCare)'),
    ('privacy', 'nominees', 'patient_id',
     'not x.is_deleted and exists (select 1 from privacy.nominees t where t.patient_id = p.merged_into_patient_id and not t.is_deleted)',
     'Kept where the record kept has its own nominee: one per patient (PrivacyPatientsMergedHandler)'),
    ('privacy', 'guardian_consents', 'patient_id',
     'not x.is_deleted and x.status = ''Verified'' and exists (select 1 from privacy.guardian_consents t where t.patient_id = p.merged_into_patient_id and t.status = ''Verified'' and not t.is_deleted)',
     'Kept where the record kept has its own verified guardian consent: one per patient (PrivacyPatientsMergedHandler)'),
    ('clinical', 'death_records', 'patient_id',
     'x.status <> ''EnteredInError'' and exists (select 1 from clinical.death_records t where t.patient_id = p.merged_into_patient_id and t.status <> ''EnteredInError'')',
     'Kept where the record kept has its own death certificate: medical records enter one of them in error (PatientsMergedHandler, Clinical)')),
patient_column as (
    select c.table_schema, c.table_name, c.column_name,
           exists (select 1 from information_schema.columns d
                   where d.table_schema = c.table_schema and d.table_name = c.table_name and d.column_name = 'is_deleted') as soft_deletes
    from information_schema.columns c
    join information_schema.tables t
      on t.table_schema = c.table_schema and t.table_name = c.table_name and t.table_type = 'BASE TABLE'
    where c.column_name like '%patient\_id'
      and c.data_type = 'uuid'
      and c.table_schema not in ('pg_catalog', 'information_schema')
      and not (c.table_schema = 'patients' and c.table_name = 'patients')
      and not (c.table_schema = 'audit' and c.table_name = 'audit_events')
      -- A partition's rows are counted once, on its partitioned table.
      and not exists (select 1 from pg_catalog.pg_class r join pg_catalog.pg_namespace n on n.oid = r.relnamespace
                      where n.nspname = c.table_schema and r.relname = c.table_name and r.relispartition)),
counted as (
    select pc.*,
           kw.reason                                                     as rule,
           (xpath('/row/n/text()', query_to_xml(format(
               'select count(*) as n from %I.%I x join patients.patients p on p.id = x.%I where p.merged_into_patient_id is not null%s%s',
               pc.table_schema, pc.table_name, pc.column_name, case when pc.soft_deletes then ' and not x.is_deleted' else '' end,
               case when kw.condition is not null then ' and not (' || kw.condition || ')' else '' end),
               false, true, '')))[1]::text::bigint                       as live_rows,
           case when pc.soft_deletes then (xpath('/row/n/text()', query_to_xml(format(
               'select count(*) as n from %I.%I x join patients.patients p on p.id = x.%I where p.merged_into_patient_id is not null and x.is_deleted',
               pc.table_schema, pc.table_name, pc.column_name), false, true, '')))[1]::text::bigint end as deleted_rows,
           case when kw.condition is not null then (xpath('/row/n/text()', query_to_xml(format(
               'select count(*) as n from %I.%I x join patients.patients p on p.id = x.%I where p.merged_into_patient_id is not null%s and (%s)',
               pc.table_schema, pc.table_name, pc.column_name, case when pc.soft_deletes then ' and not x.is_deleted' else '' end, kw.condition),
               false, true, '')))[1]::text::bigint end                   as rule_rows
    from patient_column pc
    left join kept_when kw using (table_schema, table_name, column_name))
select "table", column_name, live_rows, deleted_rows, kept_by_design
from (select c.table_schema || '.' || c.table_name                       as "table",
             c.column_name,
             c.live_rows,
             c.deleted_rows,
             k.reason                                                    as kept_by_design
      from counted c
      left join kept k using (table_schema, table_name, column_name)
      where c.live_rows > 0 or c.deleted_rows > 0
      union all
      select c.table_schema || '.' || c.table_name, c.column_name, c.rule_rows, null, c.rule
      from counted c
      where c.rule_rows > 0) r
order by kept_by_design is not null, live_rows desc, "table";

-- (b) The medico-legal and notifiable records left on a duplicate, each with the record kept: emergency cases, MLC
-- register entries, wound certificates and IDSP notifiable cases.

with recursive chain as (
    select p.id as duplicate_id, p.merged_into_patient_id as kept_id, 1 as hops
    from patients.patients p
    where p.merged_into_patient_id is not null
    union all
    select c.duplicate_id, p.merged_into_patient_id, c.hops + 1
    from chain c
    join patients.patients p on p.id = c.kept_id
    where p.merged_into_patient_id is not null and c.hops < 50),
survivor as (
    select distinct on (duplicate_id) duplicate_id, kept_id from chain order by duplicate_id, hops desc),
left_behind as (
    select 'emergency case' as record, e.patient_id, e.arrived_at as at,
           'arrived ' || to_char(e.arrived_at, 'DD-MM-YYYY HH24:MI') || coalesce(', ' || nullif(e.disposition, ''), '')
               || case when e.died_at is not null then ', died ' || to_char(e.died_at, 'DD-MM-YYYY HH24:MI') else '' end as detail
    from clinical.emergency_cases e where not e.is_deleted
    union all
    select 'MLC entry ' || m.number, m.patient_id, m.created_at, coalesce(nullif(m.cause, ''), '') || coalesce(', ' || nullif(m.police_station, ''), '')
    from clinical.mlc_records m where not m.is_deleted
    union all
    select 'wound certificate', w.patient_id, w.examined_at, case when w.signed_at is null then 'unsigned' else 'signed' end
    from clinical.wound_certificates w where not w.is_deleted
    union all
    select 'IDSP notifiable case', n.patient_id, n.created_at, ''
    from clinical.notifiable_cases n where not n.is_deleted)
select l.record,
       l.at,
       l.detail,
       d.uhid                                                            as duplicate_uhid,
       k.uhid                                                            as kept_uhid,
       k.full_name                                                       as kept_name
from left_behind l
join survivor s on s.duplicate_id = l.patient_id
join patients.patients d on d.id = s.duplicate_id
join patients.patients k on k.id = s.kept_id
order by k.uhid, l.at;

-- (c) Deaths recorded on a duplicate (in casualty, on a certificate, at a discharge as expired) that the record kept
-- does not show: the record kept is alive in the app, so its bookings, reminders and bills go on. Medical records
-- confirm each death and record it on the record kept.

with recursive chain as (
    select p.id as duplicate_id, p.merged_into_patient_id as kept_id, 1 as hops
    from patients.patients p
    where p.merged_into_patient_id is not null
    union all
    select c.duplicate_id, p.merged_into_patient_id, c.hops + 1
    from chain c
    join patients.patients p on p.id = c.kept_id
    where p.merged_into_patient_id is not null and c.hops < 50),
survivor as (
    select distinct on (duplicate_id) duplicate_id, kept_id from chain order by duplicate_id, hops desc)
select d.uhid                                                            as duplicate_uhid,
       coalesce(d.deceased_at, e.died_at)                                as died_at,
       case when d.is_deceased then 'the duplicate is marked deceased' else 'an emergency case on the duplicate records a death' end as recorded_as,
       k.uhid                                                            as kept_uhid,
       k.full_name                                                       as kept_name,
       (select count(*) from scheduling.appointments a
        where a.patient_id = k.id and a.starts_at > coalesce(d.deceased_at, e.died_at) and a.status in ('Booked', 'Confirmed')
          and not a.is_deleted)                                          as kept_bookings_after_death
from survivor s
join patients.patients d on d.id = s.duplicate_id
join patients.patients k on k.id = s.kept_id
left join lateral (select min(x.died_at) as died_at from clinical.emergency_cases x
                   where x.patient_id = d.id and x.died_at is not null and not x.is_deleted) e on true
where not k.is_deceased
  and (d.is_deceased or e.died_at is not null)
order by died_at;

-- (d) Restrictions on a duplicate that the record kept lacks: a VIP restriction, or a sensitive category (HIV, mental
-- health, MTP, sexual violence). A merge puts the duplicate's restrictions on the record kept, but one set on the
-- duplicate after the merge stays there: a sexual-assault MLC recorded on a casualty case left on the duplicate, say.
-- Where it is, it keeps the duplicate's records closed (the record kept shows them only to staff who may open the
-- duplicate), so nothing is open today; a record of (b) moved to the record kept without it would be. Set the
-- restriction on the record kept before moving the duplicate's records. how_it_was_set is the audit trail's account.

with recursive chain as (
    select p.id as duplicate_id, p.merged_into_patient_id as kept_id, 1 as hops
    from patients.patients p
    where p.merged_into_patient_id is not null
    union all
    select c.duplicate_id, p.merged_into_patient_id, c.hops + 1
    from chain c
    join patients.patients p on p.id = c.kept_id
    where p.merged_into_patient_id is not null and c.hops < 50),
survivor as (
    select distinct on (duplicate_id) duplicate_id, kept_id from chain order by duplicate_id, hops desc)
select d.uhid                                                            as duplicate_uhid,
       k.uhid                                                            as kept_uhid,
       k.full_name                                                       as kept_name,
       concat_ws(', ',
                 case when d.is_vip and not k.is_vip then 'VIP' end,
                 case when d.sensitive_categories & 1 <> 0 and k.sensitive_categories & 1 = 0 then 'HIV' end,
                 case when d.sensitive_categories & 2 <> 0 and k.sensitive_categories & 2 = 0 then 'mental health' end,
                 case when d.sensitive_categories & 4 <> 0 and k.sensitive_categories & 4 = 0 then 'MTP' end,
                 case when d.sensitive_categories & 8 <> 0 and k.sensitive_categories & 8 = 0 then 'sexual violence' end) as missing_on_the_record_kept,
       (select string_agg(to_char(e.occurred_at, 'DD-MM-YYYY HH24:MI') || ' ' || e.summary, '; ' order by e.occurred_at)
        from audit.audit_events e
        where e.patient_id = d.id
          and e.action in ('patient.restricted', 'patient.sensitive_flagged', 'patient.sensitive_changed')) as how_it_was_set
from survivor s
join patients.patients d on d.id = s.duplicate_id
join patients.patients k on k.id = s.kept_id
where (d.is_vip and not k.is_vip)
   or d.sensitive_categories & ~k.sensitive_categories <> 0
order by k.uhid;


-- platform-integrity-2: merges that cannot be approved for a dialysis shift both records hold -------------- exact
--
-- Approving a merge answered 500 when the duplicate's dialysis session had taken place and the record kept was booked
-- in the same shift, and the request stayed waiting with nobody told why. Lists the merge requests still waiting (or
-- failed) whose two records hold the same shift. 'settled on approval' is now settled by the merge: the booked session
-- is cancelled with the reason recorded. 'both took place' is refused with 409 and waits: one session was recorded
-- under the wrong record, and the dialysis unit puts it right before the merge is approved again.

with request as (
    select r.id, r.requested_at, r.status, r.requested_by_name, r.reason,
           (r.payload::jsonb ->> 'duplicateId')::uuid                    as duplicate_id,
           (r.payload::jsonb ->> 'intoPatientId')::uuid                  as kept_id
    from platform.approval_requests r
    where r.kind = 'patients.merge' and r.status in ('Pending', 'Failed') and not r.is_deleted),
held as (
    select s.id, s.patient_id, s.session_number, s.scheduled_date, s.shift, s.status,
           s.status in ('InProgress', 'Completed')                       as took_place
    from specialtycare.dialysis_sessions s
    where s.status in ('Scheduled', 'InProgress', 'Completed') and not s.is_deleted)
select r.requested_at,
       r.status                                                          as request_status,
       r.requested_by_name,
       d.uhid                                                            as duplicate_uhid,
       k.uhid                                                            as kept_uhid,
       k.full_name                                                       as kept_name,
       hd.scheduled_date,
       hd.shift,
       hd.session_number || ' (' || hd.status || ')'                     as duplicate_session,
       hk.session_number || ' (' || hk.status || ')'                     as kept_session,
       case when hd.took_place and hk.took_place then 'both took place: correct the record, then approve'
            else 'settled on approval' end                               as outcome_now
from request r
join held hd on hd.patient_id = r.duplicate_id
join held hk on hk.patient_id = r.kept_id and hk.scheduled_date = hd.scheduled_date and hk.shift = hd.shift
join patients.patients d on d.id = r.duplicate_id
join patients.patients k on k.id = r.kept_id
order by hd.took_place and hk.took_place desc, r.requested_at, hd.scheduled_date;


-- diagnostics-03: lab results of a restricted record changed by someone who may not open it ---------------- exact
--
-- The result sheet refused a restricted (VIP) record to a user who may not open it, but entering its results,
-- verifying, reopening and documenting a critical call did not, and entering answered with the patient's previous
-- result for the test. Lists each such act on a VIP patient's result by a user who holds neither
-- patients.restricted.read (or every permission) nor a break-the-glass grant for the patient at that moment. Each
-- entry disclosed the previous result to that user: the privacy officer reviews each as a possible breach (DPDP).
-- Who holds the permission is read as it is today; a VIP restriction set after the act shows as well, and the patient's
-- audit trail tells which came first.

with may_open as (
    select u.id
    from identity.users u
    where u.is_active and not u.is_deleted
      and exists (select 1
                  from identity.user_roles ur
                  join identity.roles r on r.id = ur.role_id and r.is_active and not r.is_deleted
                  join identity.role_permissions rp on rp.role_id = r.id
                  where ur.user_id = u.id and rp.permission in ('patients.restricted.read', '*'))),
act as (
    select 'entered' as what, r.id as result_id, r.patient_id, r.entered_by as user_id, r.entered_at as at
    from diagnostics.lab_results r where r.entered_by is not null and r.entered_at is not null and not r.is_deleted
    union all
    select 'verified', r.id, r.patient_id, r.verified_by, r.verified_at
    from diagnostics.lab_results r where r.verified_by is not null and r.verified_at is not null and not r.is_deleted
    union all
    select 'reopened', e.entity_id::uuid, e.patient_id, e.user_id, e.occurred_at
    from audit.audit_events e where e.action = 'lab.result.reopened' and e.user_id is not null
    union all
    select 'critical call documented', c.lab_result_id, c.patient_id, coalesce(c.called_by_user_id, c.created_by), c.created_at
    from diagnostics.critical_call_logs c where c.lab_result_id is not null and not c.is_deleted)
select a.at,
       a.what,
       u.display_name                                                    as by_whom,
       u.user_name,
       p.uhid,
       r.test_name,
       r.status                                                          as result_status_now
from act a
join patients.patients p on p.id = a.patient_id and p.is_vip
join diagnostics.lab_results r on r.id = a.result_id
left join identity.users u on u.id = a.user_id
where a.user_id not in (select id from may_open)
  and not exists (select 1 from patients.break_glass_grants g
                  where g.patient_id = a.patient_id and g.user_id = a.user_id and g.granted_at <= a.at and g.expires_at > a.at)
order by a.at;


rollback;
