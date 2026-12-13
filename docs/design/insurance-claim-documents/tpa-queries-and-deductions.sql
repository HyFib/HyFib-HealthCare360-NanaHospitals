-- Baseline of TPA queries, deductions and approval times, from HC360's own records.
-- Why: docs/design/insurance-claim-documents.md, section 8. Run it before the new formats are built, and again three
-- and six months after they go live. The queries and deductions the formats target should fall; the rest are a control.
--
-- Read-only: one READ ONLY transaction of SELECTs, rolled back at the end.
-- Run it on the hospital's database server, as a user allowed to read billing and audit data. Keep the output inside
-- the hospital: query 2 lists the TPAs' own words, and they sometimes name the patient.
--
--   psql:    psql -d <database> -f tpa-queries-and-deductions.sql
--   pgAdmin: run BEGIN and the two SET lines, then one query at a time (select it, F5), then ROLLBACK.
--
-- Period: the two dates below, in India Standard Time (the first day counted, the first day not counted).
-- Government schemes (CMCHIS, PM-JAY…) are left out, as the formats are; delete the marked line to include them.
--
-- Times measure until the TPA desk recorded the response in HC360, so they include the desk's delay in recording.
-- A claim or pre-auth keeps only its latest query text. Every query ever raised comes from the audit trail
-- (audit.audit_events: one row per change, with each changed field's old and new value under its camelCase name).

BEGIN READ ONLY;
SET LOCAL hc360.from_date = '2025-12-01';
SET LOCAL hc360.to_date = '2026-12-01';

-- 1. Claims by insurer and TPA: how many were queried, how often, rejected, and how much was deducted.
WITH period AS (
    SELECT current_setting('hc360.from_date')::date AS from_date, current_setting('hc360.to_date')::date AS to_date
),
claims AS (
    SELECT c.*, ins.name AS insurer, coalesce(tpa.name, '(no TPA)') AS tpa
    FROM billing.insurance_claims c
    CROSS JOIN period p
    JOIN billing.payers ins ON ins.id = c.payer_id
    LEFT JOIN billing.payers tpa ON tpa.id = c.tpa_id
    WHERE NOT c.is_deleted
      AND ins.category <> 'GovernmentScheme' -- delete this line to include government schemes
      AND (coalesce(c.submitted_at, c.created_at) AT TIME ZONE 'Asia/Kolkata')::date >= p.from_date
      AND (coalesce(c.submitted_at, c.created_at) AT TIME ZONE 'Asia/Kolkata')::date < p.to_date
),
raised AS (
    SELECT e.entity_id, count(*) AS queries
    FROM audit.audit_events e
    CROSS JOIN period p
    WHERE e.category = 'data' AND e.occurred_at >= p.from_date::timestamp AT TIME ZONE 'Asia/Kolkata'
      AND e.entity_type = 'InsuranceClaim' AND e.action = 'InsuranceClaim.update'
      AND e.details -> 'queryRaisedAt' ->> 'to' IS NOT NULL
    GROUP BY e.entity_id
)
SELECT c.insurer, c.tpa,
       count(*) AS claims,
       count(*) FILTER (WHERE r.queries > 0 OR c.query_raised_at IS NOT NULL) AS queried,
       round(100.0 * count(*) FILTER (WHERE r.queries > 0 OR c.query_raised_at IS NOT NULL) / count(*), 1) AS queried_pct,
       sum(greatest(coalesce(r.queries, 0), CASE WHEN c.query_raised_at IS NOT NULL THEN 1 ELSE 0 END)) AS queries_raised,
       count(*) FILTER (WHERE c.status = 'Rejected') AS rejected,
       sum(c.claimed_amount) AS claimed,
       sum(c.approved_amount) AS approved,
       sum(c.settled_amount) AS settled,
       sum(c.deduction_amount) AS deducted,
       round(100.0 * sum(c.deduction_amount) / nullif(sum(c.claimed_amount), 0), 1) AS deducted_pct_of_claimed
FROM claims c
LEFT JOIN raised r ON r.entity_id = c.id::text
GROUP BY c.insurer, c.tpa
ORDER BY claimed DESC NULLS LAST;

-- 2. Every query raised in the period, on pre-auths (during the stay, including at final authorisation) and on
--    claims (after discharge), with a first-pass reason from keywords. The TPA desk corrects the reasons by hand;
--    "answered by" names the part of the new formats that should have made the query unnecessary.
WITH period AS (
    SELECT current_setting('hc360.from_date')::date AS from_date, current_setting('hc360.to_date')::date AS to_date
),
raised AS (
    SELECT 'pre-auth' AS stage, pa.number AS record_number, pa.payer_id, pa.tpa_id, e.occurred_at,
           coalesce(e.details -> 'queryText' ->> 'to', pa.query_text) AS query_text
    FROM audit.audit_events e
    JOIN billing.pre_authorizations pa ON pa.id::text = e.entity_id AND NOT pa.is_deleted
    CROSS JOIN period p
    WHERE e.category = 'data'
      AND e.occurred_at >= p.from_date::timestamp AT TIME ZONE 'Asia/Kolkata'
      AND e.occurred_at < p.to_date::timestamp AT TIME ZONE 'Asia/Kolkata'
      AND e.entity_type = 'PreAuthorization' AND e.action = 'PreAuthorization.update'
      AND e.details -> 'queryRaisedAt' ->> 'to' IS NOT NULL
    UNION ALL
    SELECT 'claim', c.claim_number, c.payer_id, c.tpa_id, e.occurred_at,
           coalesce(e.details -> 'queryText' ->> 'to', c.query_text)
    FROM audit.audit_events e
    JOIN billing.insurance_claims c ON c.id::text = e.entity_id AND NOT c.is_deleted
    CROSS JOIN period p
    WHERE e.category = 'data'
      AND e.occurred_at >= p.from_date::timestamp AT TIME ZONE 'Asia/Kolkata'
      AND e.occurred_at < p.to_date::timestamp AT TIME ZONE 'Asia/Kolkata'
      AND e.entity_type = 'InsuranceClaim' AND e.action = 'InsuranceClaim.update'
      AND e.details -> 'queryRaisedAt' ->> 'to' IS NOT NULL
),
reasons (reason, pattern, answered_by) AS (VALUES
    ('Bill break-up', 'break ?-?up|itemi[sz]ed|detailed bill|interim bill|provisional bill|final bill', 'Provisional bill, blocks 4-6'),
    ('Implant invoice or sticker', 'implant|sticker|invoice', 'Provisional bill block 6; summary J; G8'),
    ('ICU stay', '\micu\M|intensive care|\mhdu\M|critical care', 'Summary B, I'),
    ('Past history or duration', 'since|duration|history|pre-?existing|\mped\M|first consultation|old records|previous records', 'Summary E, F; G5, G6'),
    ('Alcohol, substance or injury', 'alcohol|substance|smok|tobacco|injur|accident|\mrta\M', 'Summary C; G4'),
    ('MLC or FIR', '\mmlc\M|\mfir\M|police|medico-?legal', 'Summary C; G9'),
    ('Investigation reports', 'report|x-?ray|scan|histopath|\mhpe\M|investigation', 'Summary H, Q'),
    ('OT or anaesthesia notes', '\mot\M note|operation note|operative note|surgery note|anaesthe|anesthe', 'Summary J'),
    ('Discharge summary', 'discharge summary|\md/?s\M', 'Summary'),
    ('Tariff, room or package', 'tariff|room|package|\mrate|\mmou\M', 'Provisional bill blocks 3, 5'),
    ('Non-payable or consumables', 'non-?payable|deduct|disallow|consumable', 'Provisional bill blocks 7, 9'),
    ('Case papers (not in these formats)', 'case (paper|sheet)|\micp\M|indoor|progress note|nursing note|treatment chart|drug chart', 'Not in these formats'),
    ('Identity, KYC, policy (not in these formats)', '\mkyc\M|aadh?aar|\mpan\M|id proof|photo|cheque|policy copy|e-?card', 'Not in these formats')
)
SELECT ins.name AS insurer, coalesce(tpa.name, '(no TPA)') AS tpa, r.stage, r.record_number,
       to_char(r.occurred_at AT TIME ZONE 'Asia/Kolkata', 'YYYY-MM-DD HH24:MI') AS raised_at_ist,
       coalesce(string_agg(rs.reason, '; ' ORDER BY rs.reason), 'Unclassified') AS suggested_reasons,
       coalesce(string_agg(DISTINCT rs.answered_by, '; '), '') AS answered_by,
       left(r.query_text, 500) AS query_text
FROM raised r
CROSS JOIN period p
JOIN billing.payers ins ON ins.id = r.payer_id
LEFT JOIN billing.payers tpa ON tpa.id = r.tpa_id
LEFT JOIN reasons rs ON r.query_text ~* rs.pattern
WHERE ins.category <> 'GovernmentScheme' -- delete this line to include government schemes
  AND (r.occurred_at AT TIME ZONE 'Asia/Kolkata')::date >= p.from_date
  AND (r.occurred_at AT TIME ZONE 'Asia/Kolkata')::date < p.to_date
GROUP BY ins.name, tpa.name, r.stage, r.record_number, r.occurred_at, r.query_text
ORDER BY insurer, tpa, r.occurred_at;

-- 3. The same queries counted by reason: the Pareto the formats are judged by. A query asking for two things counts
--    under both, so the percentages add up to more than 100.
WITH period AS (
    SELECT current_setting('hc360.from_date')::date AS from_date, current_setting('hc360.to_date')::date AS to_date
),
raised AS (
    SELECT pa.payer_id, e.occurred_at, coalesce(e.details -> 'queryText' ->> 'to', pa.query_text) AS query_text
    FROM audit.audit_events e
    JOIN billing.pre_authorizations pa ON pa.id::text = e.entity_id AND NOT pa.is_deleted
    CROSS JOIN period p
    WHERE e.category = 'data'
      AND e.occurred_at >= p.from_date::timestamp AT TIME ZONE 'Asia/Kolkata'
      AND e.occurred_at < p.to_date::timestamp AT TIME ZONE 'Asia/Kolkata'
      AND e.entity_type = 'PreAuthorization' AND e.action = 'PreAuthorization.update'
      AND e.details -> 'queryRaisedAt' ->> 'to' IS NOT NULL
    UNION ALL
    SELECT c.payer_id, e.occurred_at, coalesce(e.details -> 'queryText' ->> 'to', c.query_text)
    FROM audit.audit_events e
    JOIN billing.insurance_claims c ON c.id::text = e.entity_id AND NOT c.is_deleted
    CROSS JOIN period p
    WHERE e.category = 'data'
      AND e.occurred_at >= p.from_date::timestamp AT TIME ZONE 'Asia/Kolkata'
      AND e.occurred_at < p.to_date::timestamp AT TIME ZONE 'Asia/Kolkata'
      AND e.entity_type = 'InsuranceClaim' AND e.action = 'InsuranceClaim.update'
      AND e.details -> 'queryRaisedAt' ->> 'to' IS NOT NULL
),
in_period AS (
    SELECT row_number() OVER () AS query_id, r.query_text
    FROM raised r
    CROSS JOIN period p
    JOIN billing.payers ins ON ins.id = r.payer_id
    WHERE ins.category <> 'GovernmentScheme' -- delete this line to include government schemes
      AND (r.occurred_at AT TIME ZONE 'Asia/Kolkata')::date >= p.from_date
      AND (r.occurred_at AT TIME ZONE 'Asia/Kolkata')::date < p.to_date
),
reasons (reason, pattern) AS (VALUES
    ('Bill break-up', 'break ?-?up|itemi[sz]ed|detailed bill|interim bill|provisional bill|final bill'),
    ('Implant invoice or sticker', 'implant|sticker|invoice'),
    ('ICU stay', '\micu\M|intensive care|\mhdu\M|critical care'),
    ('Past history or duration', 'since|duration|history|pre-?existing|\mped\M|first consultation|old records|previous records'),
    ('Alcohol, substance or injury', 'alcohol|substance|smok|tobacco|injur|accident|\mrta\M'),
    ('MLC or FIR', '\mmlc\M|\mfir\M|police|medico-?legal'),
    ('Investigation reports', 'report|x-?ray|scan|histopath|\mhpe\M|investigation'),
    ('OT or anaesthesia notes', '\mot\M note|operation note|operative note|surgery note|anaesthe|anesthe'),
    ('Discharge summary', 'discharge summary|\md/?s\M'),
    ('Tariff, room or package', 'tariff|room|package|\mrate|\mmou\M'),
    ('Non-payable or consumables', 'non-?payable|deduct|disallow|consumable'),
    ('Case papers (not in these formats)', 'case (paper|sheet)|\micp\M|indoor|progress note|nursing note|treatment chart|drug chart'),
    ('Identity, KYC, policy (not in these formats)', '\mkyc\M|aadh?aar|\mpan\M|id proof|photo|cheque|policy copy|e-?card')
),
tagged AS (
    SELECT q.query_id, coalesce(rs.reason, 'Unclassified') AS reason
    FROM in_period q
    LEFT JOIN reasons rs ON q.query_text ~* rs.pattern
)
SELECT reason, count(DISTINCT query_id) AS queries,
       round(100.0 * count(DISTINCT query_id) / (SELECT count(*) FROM in_period), 1) AS pct_of_queries
FROM tagged
GROUP BY reason
ORDER BY queries DESC, reason;

-- 4. Deductions by reason, largest first, with the running share of all money deducted (a Pareto). Reasons are free
--    text, so near-duplicates appear separately; merge them by hand before reading the cumulative column.
WITH period AS (
    SELECT current_setting('hc360.from_date')::date AS from_date, current_setting('hc360.to_date')::date AS to_date
),
deductions AS (
    SELECT lower(regexp_replace(btrim(d.reason), '\s+', ' ', 'g')) AS reason, d.amount, ins.name AS insurer
    FROM billing.claim_deductions d
    JOIN billing.insurance_claims c ON c.id = d.claim_id AND NOT c.is_deleted
    JOIN billing.payers ins ON ins.id = c.payer_id
    CROSS JOIN period p
    WHERE ins.category <> 'GovernmentScheme' -- delete this line to include government schemes
      AND (coalesce(c.settled_at, c.submitted_at, c.created_at) AT TIME ZONE 'Asia/Kolkata')::date >= p.from_date
      AND (coalesce(c.settled_at, c.submitted_at, c.created_at) AT TIME ZONE 'Asia/Kolkata')::date < p.to_date
)
SELECT reason,
       count(*) AS times,
       sum(amount) AS amount,
       round(100.0 * sum(amount) / nullif(sum(sum(amount)) OVER (), 0), 1) AS pct_of_deducted,
       round(100.0 * sum(sum(amount)) OVER (ORDER BY sum(amount) DESC, reason ROWS UNBOUNDED PRECEDING)
             / nullif(sum(sum(amount)) OVER (), 0), 1) AS cumulative_pct,
       string_agg(DISTINCT insurer, ', ') AS insurers
FROM deductions
GROUP BY reason
ORDER BY amount DESC, reason;

-- 5. Pre-auth first response (approval, partial approval, query or rejection) against the one-hour standard.
--    Answering a query sets submitted_at again (PreAuthorization.AnswerQuery), so the original submission is the
--    earliest submittedAt the audit trail holds for the pre-auth: a create's value, or an update's from or to. The
--    cohort and the clock both use it. "unclear" counts pre-auths whose first response is recorded before that time,
--    as for data from before the audit trail; they are left out of the times.
WITH period AS (
    SELECT current_setting('hc360.from_date')::date AS from_date, current_setting('hc360.to_date')::date AS to_date
),
events AS (
    SELECT e.entity_id, e.occurred_at, e.details
    FROM audit.audit_events e
    CROSS JOIN period p
    WHERE e.category = 'data' AND e.occurred_at >= p.from_date::timestamp AT TIME ZONE 'Asia/Kolkata'
      AND e.entity_type = 'PreAuthorization' AND e.action IN ('PreAuthorization.create', 'PreAuthorization.update')
),
first_submitted AS (
    SELECT ev.entity_id, min(s.at::timestamptz) AS at
    FROM events ev
    CROSS JOIN LATERAL (VALUES
        (CASE jsonb_typeof(ev.details -> 'submittedAt') WHEN 'string' THEN ev.details ->> 'submittedAt' END),
        (ev.details -> 'submittedAt' ->> 'from'),
        (ev.details -> 'submittedAt' ->> 'to')) AS s(at)
    WHERE s.at IS NOT NULL
    GROUP BY ev.entity_id
),
first_response AS (
    SELECT entity_id, min(occurred_at) AS at
    FROM events
    WHERE details -> 'queryRaisedAt' ->> 'to' IS NOT NULL
       OR details -> 'approvedAt' ->> 'to' IS NOT NULL
       OR details -> 'rejectedAt' ->> 'to' IS NOT NULL
    GROUP BY entity_id
),
responses AS (
    SELECT ins.name AS insurer, coalesce(tpa.name, '(no TPA)') AS tpa,
           CASE WHEN r.minutes >= 0 THEN r.minutes END AS minutes,
           coalesce(r.minutes < 0, false) AS unclear
    FROM billing.pre_authorizations pa
    CROSS JOIN period p
    JOIN billing.payers ins ON ins.id = pa.payer_id
    LEFT JOIN billing.payers tpa ON tpa.id = pa.tpa_id
    LEFT JOIN first_submitted fs ON fs.entity_id = pa.id::text
    LEFT JOIN first_response fr ON fr.entity_id = pa.id::text
    CROSS JOIN LATERAL (SELECT least(fs.at, pa.submitted_at) AS submitted_at) s
    CROSS JOIN LATERAL (SELECT extract(epoch FROM least(fr.at, pa.approved_at, pa.rejected_at) - s.submitted_at) / 60 AS minutes) r
    WHERE NOT pa.is_deleted AND s.submitted_at IS NOT NULL
      AND ins.category <> 'GovernmentScheme' -- delete this line to include government schemes
      AND (s.submitted_at AT TIME ZONE 'Asia/Kolkata')::date >= p.from_date
      AND (s.submitted_at AT TIME ZONE 'Asia/Kolkata')::date < p.to_date
)
SELECT insurer, tpa,
       count(*) AS preauths,
       count(minutes) AS answered,
       count(*) FILTER (WHERE unclear) AS unclear,
       round(percentile_cont(0.5) WITHIN GROUP (ORDER BY minutes)::numeric, 0) AS median_minutes,
       round(percentile_cont(0.9) WITHIN GROUP (ORDER BY minutes)::numeric, 0) AS p90_minutes,
       round(100.0 * count(*) FILTER (WHERE minutes <= 60) / nullif(count(minutes), 0), 1) AS within_1h_pct
FROM responses
GROUP BY insurer, tpa
ORDER BY preauths DESC;

-- 6. Enhancements: turnaround and how much of what was asked was approved.
WITH period AS (
    SELECT current_setting('hc360.from_date')::date AS from_date, current_setting('hc360.to_date')::date AS to_date
)
SELECT ins.name AS insurer, coalesce(tpa.name, '(no TPA)') AS tpa,
       count(*) AS enhancements,
       count(*) FILTER (WHERE en.status = 'Rejected') AS rejected,
       round(percentile_cont(0.5) WITHIN GROUP (ORDER BY extract(epoch FROM en.responded_at - en.requested_at) / 60)::numeric, 0) AS median_minutes,
       round(percentile_cont(0.9) WITHIN GROUP (ORDER BY extract(epoch FROM en.responded_at - en.requested_at) / 60)::numeric, 0) AS p90_minutes,
       sum(en.requested_amount) AS requested,
       sum(en.approved_amount) AS approved,
       round(100.0 * sum(en.approved_amount) / nullif(sum(en.requested_amount) FILTER (WHERE en.responded_at IS NOT NULL), 0), 1) AS approved_pct_of_requested
FROM billing.pre_auth_enhancements en
JOIN billing.pre_authorizations pa ON pa.id = en.pre_authorization_id AND NOT pa.is_deleted
JOIN billing.payers ins ON ins.id = pa.payer_id
LEFT JOIN billing.payers tpa ON tpa.id = pa.tpa_id
CROSS JOIN period p
WHERE ins.category <> 'GovernmentScheme' -- delete this line to include government schemes
  AND (en.requested_at AT TIME ZONE 'Asia/Kolkata')::date >= p.from_date
  AND (en.requested_at AT TIME ZONE 'Asia/Kolkata')::date < p.to_date
GROUP BY ins.name, tpa.name
ORDER BY enhancements DESC;

-- 7. Discharge of insured stays: discharge initiated -> final approval recorded -> patient discharged, in hours.
--    HC360 does not record when the final authorisation was requested (gap G12), so the first leg is the hospital's
--    own preparation plus the insurer's three hours, and cannot be split until G12 is built.
WITH period AS (
    SELECT current_setting('hc360.from_date')::date AS from_date, current_setting('hc360.to_date')::date AS to_date
),
finals AS (
    SELECT DISTINCT ON (pa.admission_id) pa.admission_id, pa.payer_id, pa.tpa_id, pa.final_approved_at
    FROM billing.pre_authorizations pa
    WHERE NOT pa.is_deleted AND pa.final_approved_at IS NOT NULL AND pa.admission_id IS NOT NULL
    ORDER BY pa.admission_id, pa.final_approved_at DESC
),
stays AS (
    SELECT ins.name AS insurer, coalesce(tpa.name, '(no TPA)') AS tpa,
           extract(epoch FROM f.final_approved_at - ia.discharge_initiated_at) / 3600 AS initiated_to_final_h,
           extract(epoch FROM ia.discharged_at - f.final_approved_at) / 3600 AS final_to_discharge_h,
           extract(epoch FROM ia.discharged_at - ia.discharge_initiated_at) / 3600 AS initiated_to_discharge_h
    FROM finals f
    JOIN billing.ip_accounts ia ON ia.admission_id = f.admission_id AND NOT ia.is_deleted
    JOIN billing.payers ins ON ins.id = f.payer_id
    LEFT JOIN billing.payers tpa ON tpa.id = f.tpa_id
    CROSS JOIN period p
    WHERE ia.discharged_at IS NOT NULL AND ia.discharge_initiated_at IS NOT NULL
      AND ins.category <> 'GovernmentScheme' -- delete this line to include government schemes
      AND (ia.discharged_at AT TIME ZONE 'Asia/Kolkata')::date >= p.from_date
      AND (ia.discharged_at AT TIME ZONE 'Asia/Kolkata')::date < p.to_date
)
SELECT insurer, tpa,
       count(*) AS stays,
       round(percentile_cont(0.5) WITHIN GROUP (ORDER BY initiated_to_final_h)::numeric, 1) AS median_initiated_to_final_h,
       round(percentile_cont(0.9) WITHIN GROUP (ORDER BY initiated_to_final_h)::numeric, 1) AS p90_initiated_to_final_h,
       round(percentile_cont(0.5) WITHIN GROUP (ORDER BY final_to_discharge_h)::numeric, 1) AS median_final_to_discharge_h,
       round(percentile_cont(0.5) WITHIN GROUP (ORDER BY initiated_to_discharge_h)::numeric, 1) AS median_initiated_to_discharge_h,
       round(100.0 * count(*) FILTER (WHERE initiated_to_final_h <= 3) / count(*), 1) AS final_within_3h_of_initiated_pct
FROM stays
GROUP BY insurer, tpa
ORDER BY stays DESC;

-- 8. Final IP bills of insured stays: what the payer took, and what the family paid because of non-payables and
--    co-pay. The patient-share estimate on the provisional bill (block 9) is meant to make these figures known
--    before discharge.
WITH period AS (
    SELECT current_setting('hc360.from_date')::date AS from_date, current_setting('hc360.to_date')::date AS to_date
)
SELECT ins.name AS insurer,
       count(*) AS final_bills,
       sum(b.net_amount) AS net,
       sum(b.payer_amount) AS payer_share,
       sum(b.non_payable_amount) AS non_payable,
       round(100.0 * sum(b.non_payable_amount) / nullif(sum(b.net_amount), 0), 1) AS non_payable_pct_of_net,
       sum(b.co_pay_amount) AS co_pay,
       sum(b.payer_disallowed_amount) AS disallowed_after_settlement,
       sum(b.patient_amount) AS patient_share
FROM billing.bills b
JOIN billing.payers ins ON ins.id = b.payer_id
CROSS JOIN period p
WHERE NOT b.is_deleted AND b.is_final_bill AND b.ip_account_id IS NOT NULL
  AND b.finalized_at IS NOT NULL AND b.cancelled_at IS NULL
  AND ins.category <> 'GovernmentScheme' -- delete this line to include government schemes
  AND (b.finalized_at AT TIME ZONE 'Asia/Kolkata')::date >= p.from_date
  AND (b.finalized_at AT TIME ZONE 'Asia/Kolkata')::date < p.to_date
GROUP BY ins.name
ORDER BY net DESC;

ROLLBACK;
