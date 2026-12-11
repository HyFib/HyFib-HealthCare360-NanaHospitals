-- Open pre-authorisations and claims with codes the insurance desk can no longer type
-- ===================================================================================
--
-- The insurance desk now saves only the codes Medical records' coding takes (gap G15 of
-- docs/design/insurance-claim-documents.md):
--   - diagnoses: in the hospital's ICD catalogue, in use and specific, the first one not an asterisk code;
--   - a claim's procedures: in the procedure catalogue (any system Medical records keeps) or the PM-JAY HBP master, in use.
-- A record saved before then keeps the codes it has, and saves again with them. This lists the open ones carrying a code
-- the desk could not type today. Medical records cannot code it, so the claim's primary diagnosis cannot be the discharge
-- summary's (check C7). The TPA desk corrects each with Medical records before the documents go to the payer. On a claim
-- that means "Use these codes" once the coding is verified; on a pre-authorisation, the code in the suggestion column.
--
-- Nothing is changed. The file runs in one read-only transaction that is rolled back. It creates no table, view or
-- function and uses no psql command, so any SQL client can run it, under a role that may only read:
--
--   psql "host=<host> dbname=<database> user=<read-only role>" -X -f docs/design/insurance-claim-documents/codes-outside-the-catalogues.sql
--
-- Codes are read from the text as the server reads them (InsuranceCodeText). An entry ends at a semicolon or a line
-- break, or at a comma followed by another code, and starts with its code after any bullet or list number. They are
-- judged as the server judges a code typed anew (InsuranceCodeCheck). A claim keeps the codes of its episode's verified
-- coding, as the server does, so a code withdrawn after it was verified is not listed.
--
-- Open means a pre-authorisation that is not rejected and has no settled or rejected claim, and a claim that is not
-- settled or rejected. Times are shown in India time, the server's default (HospitalTimeZone).

begin transaction isolation level repeatable read, read only;
set local timezone = 'Asia/Kolkata';
set local statement_timeout = '15min';


-- Codes outside the catalogues, by record and entry ----------------------------------------------------------- exact
--
-- problem says why the server refuses the code, in its own words. suggestion is the nearest WHO ICD-10 code the
-- catalogue has in use, for a code it lacks (L03.1 for the US ICD-10-CM L03.115, K35.8 for K358). An entry that starts
-- with no code ("Hypertension") is listed with the code empty.

with
texts as (
    select 'pre-authorisation' as record, a.id, a.number, a.status, a.created_at, a.patient_id,
           'Diagnosis' as kind, a.diagnosis_codes as text, null::uuid as admission_id, null::uuid as visit_id
    from billing.pre_authorizations a
    where not a.is_deleted
      and a.status <> 'Rejected'
      and not exists (select 1
                      from billing.insurance_claims c
                      where c.pre_authorization_id = a.id and not c.is_deleted and c.status in ('Settled', 'Rejected'))
    union all
    select 'claim', c.id, c.claim_number, c.status, c.created_at, c.patient_id, k.kind, k.text, b.admission_id, b.visit_id
    from billing.insurance_claims c
    left join billing.bills b on b.id = c.bill_id
    cross join lateral (values ('Diagnosis', c.diagnosis_codes), ('Procedure', c.procedure_codes)) k(kind, text)
    where not c.is_deleted
      and c.status not in ('Settled', 'Rejected')
),
-- An entry ends at a semicolon or a line break...
lines as (
    select t.*, l.line_no, l.line
    from texts t
    cross join lateral regexp_split_to_table(t.text, '[;\r\n]') with ordinality l(line, line_no)
    where l.line ~ '\S'
),
-- ...or at a comma followed by a code whose form leaves no doubt: an ICD-10 or ICD-11 code; an ICD-10-PCS code with a
-- digit, an HBP code, an ICD-9-CM code (51.23) or a CPT code (47562). A comma followed by anything else is part of the
-- description ("J18.9 Pneumonia, unspecified").
parts as (
    select l.*, p.part_no, x.lead,
           p.part_no = 1
           or (l.kind = 'Diagnosis' and (x.lead ~ '^[A-Z][0-9]{2}(\.?[0-9A-Z]{1,4})?$'
                                         or x.lead ~ '^[0-9A-HJ-NP-Z][A-HJ-NP-Z][0-9][0-9A-HJ-NP-Z](\.[0-9A-HJ-NP-Z]{1,4})?$'))
           or (l.kind = 'Procedure' and ((x.lead ~ '^[0-9A-HJ-NP-Z]{7}$' and x.lead ~ '[0-9]')
                                         or x.lead ~ '^[A-Z]{2}[0-9]{3}[A-Z]?$'
                                         or x.lead ~ '^[0-9]{2}\.[0-9]{1,2}$'
                                         or x.lead ~ '^[0-9]{4}[0-9FTU]$')) as starts_entry,
           p.part
    from lines l
    cross join lateral regexp_split_to_table(l.line, ',') with ordinality p(part, part_no)
    cross join lateral (
        select upper(substring(regexp_replace(regexp_replace(p.part, '^\s+|\s+$', '', 'g'), '^(?:[-–—•·*]+\s*|\(?[0-9]{1,2}[.)]\s+)', '')
                               from case when l.kind = 'Diagnosis' then '^([A-Za-z0-9]+(?:[.&/][A-Za-z0-9]+)*)'
                                         else '^([A-Za-z0-9]+(?:\.[A-Za-z0-9]+)*)' end)) as lead) x
),
entries as (
    select record, id, number, status, created_at, patient_id, kind, admission_id, visit_id, line_no, entry_no,
           string_agg(part, ',' order by part_no) as entry
    from (select parts.*, sum(case when starts_entry then 1 else 0 end) over (partition by id, kind, line_no order by part_no) as entry_no
          from parts) numbered
    group by record, id, number, status, created_at, patient_id, kind, admission_id, visit_id, line_no, entry_no
),
-- Each entry without its bullet or list number, and the code it starts with: upper case, of the characters the
-- catalogues allow, at most 16 long; a diagnosis code of at least 3 with a digit, a procedure code of at least 4 with a
-- digit or a dot, or of seven letters as some ICD-10-PCS codes are.
coded as (
    select e.record, e.id, e.number, e.status, e.created_at, e.patient_id, e.kind, e.admission_id, e.visit_id, x.entry,
           case when e.kind = 'Diagnosis' and length(y.lead) between 3 and 16 and y.lead ~ '[0-9]' then y.lead
                when e.kind = 'Procedure' and length(y.lead) between 4 and 16 and (y.lead ~ '[0-9.]' or y.lead ~ '^[0-9A-HJ-NP-Z]{7}$') then y.lead
           end as code,
           row_number() over (partition by e.id, e.kind order by e.line_no, e.entry_no) as position
    from entries e
    cross join lateral (select regexp_replace(regexp_replace(e.entry, '^\s+|\s+$', '', 'g'), '^(?:[-–—•·*]+\s*|\(?[0-9]{1,2}[.)]\s+)', '') as entry) x
    cross join lateral (select upper(substring(x.entry from case when e.kind = 'Diagnosis' then '^([A-Za-z0-9]+(?:[.&/][A-Za-z0-9]+)*)'
                                                                 else '^([A-Za-z0-9]+(?:\.[A-Za-z0-9]+)*)' end)) as lead) y
    where x.entry <> ''
),
-- A claim's episode's verified coding, as the server finds it (VerifiedCodingSource): the latest verified coding of an
-- in-patient bill's admission, else of its visit or of an encounter in its visit, in any facility.
verified as (
    select distinct on (t.id) t.id as claim_id, v.id as coding_id
    from (select distinct id, patient_id, admission_id, visit_id from texts where record = 'claim') t
    join clinical.encounter_codings v
      on v.patient_id = t.patient_id and v.status = 'Verified' and v.verified_at is not null and not v.is_deleted
     and case when t.admission_id is not null then v.admission_id = t.admission_id
              else v.admission_id is null
                   and (v.visit_id = t.visit_id
                        or v.encounter_id in (select n.id from clinical.encounters n where n.visit_id = t.visit_id and not n.is_deleted))
         end
    order by t.id, v.verified_at desc
),
kept as (
    select v.claim_id, ce.kind, ce.code
    from verified v
    join clinical.coding_entries ce on ce.coding_id = v.coding_id
)
select c.record,
       c.number,
       c.status,
       c.created_at,
       p.uhid,
       p.full_name                                                       as patient,
       case c.kind when 'Diagnosis' then 'diagnoses' else 'procedures' end as codes,
       c.entry,
       c.code,
       f.problem,
       s.suggestion
from coded c
left join patients.patients p on p.id = c.patient_id
-- The catalogue's entry for the code as coding takes it: the one in use, then ICD-10's.
left join lateral (select i.is_active, i.is_billable, i.usage
                   from clinical.icd_codes i
                   where i.code = c.code and not i.is_deleted
                   order by i.is_active desc, i.release = 'ICD-10 2019' desc
                   limit 1) icd on c.kind = 'Diagnosis'
left join lateral (select pc.is_active
                   from clinical.procedure_codes pc
                   where pc.code = c.code and not pc.is_deleted
                   order by pc.is_active desc
                   limit 1) pcs on c.kind = 'Procedure'
left join billing.hbp_procedures hbp on c.kind = 'Procedure' and hbp.code = c.code and not hbp.is_deleted
cross join lateral (select exists (select 1 from kept k where k.claim_id = c.id and k.kind = c.kind and k.code = c.code) as kept) k
cross join lateral (
    select case
               when c.code is null then 'does not start with a code'
               when c.kind = 'Diagnosis' then
                   case
                       when not k.kept and icd.is_active is null then 'not in the hospital''s ICD catalogue'
                       when not k.kept and not icd.is_active then 'no longer in use in the ICD catalogue'
                       when not k.kept and not icd.is_billable then 'a category with subdivisions'
                       when c.position = 1 and icd.usage = 'Asterisk' then 'an asterisk code as the primary diagnosis'
                   end
               when not k.kept and pcs.is_active is null and hbp.is_active is null
                   then 'not in the hospital''s procedure catalogue or the PM-JAY HBP master'
               when not k.kept and not coalesce(pcs.is_active, false) and not coalesce(hbp.is_active, false)
                   then 'no longer in use in the procedure catalogue or the HBP master'
           end as problem) f
-- The nearest WHO ICD-10 code in use, for an ICD-10-shaped code the catalogue lacks: L03.115, then L03.11, L03.1, L03;
-- K358, then K35.8, K35.
left join lateral (
    select g.candidate || ' ' || w.title as suggestion
    from (select substr(c.code, 4, 1) = '.' as dotted,
                 case when substr(c.code, 4, 1) = '.' then substr(c.code, 5) else substr(c.code, 4) end as rest) r
    cross join lateral generate_series(case when r.dotted then length(r.rest) - 1 else length(r.rest) end, 0, -1) n(length)
    cross join lateral (select case when n.length = 0 then left(c.code, 3) else left(c.code, 3) || '.' || left(r.rest, n.length) end as candidate) g
    cross join lateral (select i.title, i.is_active, i.is_billable
                        from clinical.icd_codes i
                        where i.code = g.candidate and not i.is_deleted
                        order by i.is_active desc, i.release = 'ICD-10 2019' desc
                        limit 1) w
    where w.is_active and w.is_billable
    order by n.length desc
    limit 1
) s on f.problem = 'not in the hospital''s ICD catalogue' and length(c.code) > 3 and c.code ~ '^[A-Z][0-9]{2}(\.?[0-9A-Z]{1,4})?$'
where f.problem is not null
order by c.record = 'claim', c.created_at, c.number, c.kind, c.position;


rollback;
