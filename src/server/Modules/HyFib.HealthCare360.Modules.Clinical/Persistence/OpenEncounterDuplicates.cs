namespace HyFib.HealthCare360.Modules.Clinical.Persistence;

/// <summary>
/// The upgrade's check before it builds the one-open-encounter index (<see cref="EncounterConfiguration.OneOpenPerVisitAndDoctor"/>):
/// the unsigned encounters of a visit, started on or after the day the index holds from
/// (<see cref="EncounterConfiguration.OneOpenPerVisitFromDate"/>), that it would refuse, two or more of one doctor on one visit.
/// A pilot or training database that kept running the release before it, whose starts looked for the doctor's open encounter
/// and then saved, can hold such pairs from two starts at the same moment; building the index over them would fail, and the
/// server's start with it, as migrations run at start-up. Nothing is changed for them, as they are the doctor's notes: the
/// upgrade stops with them named (<see cref="StopUpgradeSql"/>), for the doctor to sign all but one of each before upgrading
/// again (docs/deployment/DEPLOYMENT.md).
/// </summary>
public static class OpenEncounterDuplicates
{
    /// <summary>
    /// One row per visit and doctor with two or more unsigned encounters that the index would refuse
    /// (<see cref="OpenEncounterDuplicate"/>): the patient's UHID, the visit's number, the doctor's name and when each
    /// encounter was started (India), oldest first. The patient, the visit and the doctor are joined only to name them: a pair
    /// whose visit or doctor row is missing (an encounter's visit and doctor have no foreign key) is still found, named by the
    /// id, so that nothing the index would refuse drops out of the check. No rows: the index can be built.
    /// </summary>
    public const string FindSql = $"""
        SELECT coalesce(p.uhid, d.patient_id::text) AS "Uhid", coalesce(v.visit_number, d.visit_id::text) AS "Visit",
               coalesce(pr.display_name, d.practitioner_id::text) AS "Doctor", d.started AS "Started"
          FROM (SELECT e.visit_id, e.practitioner_id, (array_agg(e.patient_id ORDER BY e.started_at, e.id))[1] AS patient_id,
                       string_agg(to_char(e.started_at AT TIME ZONE '{HospitalTimeZone.Id}', 'DD Mon YYYY HH24:MI'), ', ' ORDER BY e.started_at, e.id) AS started
                  FROM clinical.encounters e
                 WHERE e.visit_id IS NOT NULL AND e.status = 'InProgress' AND e.is_deleted = false
                   AND e.started_at >= {EncounterConfiguration.OneOpenPerVisitFromInstant}
                 GROUP BY e.visit_id, e.practitioner_id
                HAVING count(*) > 1) d
          LEFT JOIN patients.patients p ON p.id = d.patient_id
          LEFT JOIN patients.visits v ON v.id = d.visit_id
          LEFT JOIN org.practitioners pr ON pr.id = d.practitioner_id
         ORDER BY "Uhid", "Visit", "Doctor"
        """;

    /// <summary>
    /// What the migration that builds the index runs first: nothing when <see cref="FindSql"/> finds no encounters; otherwise
    /// it stops the upgrade with an error naming each doctor's encounters by UHID, visit number, doctor and the times they
    /// were started, and pointing to DEPLOYMENT.md, where the administrator finds how to have them signed. The migration and
    /// everything after it are rolled back, and the new release does not start (migrations run at start-up): the previous
    /// version is put back, the doctor signs the encounters with it, and the upgrade is run again.
    /// </summary>
    public const string StopUpgradeSql = $"""
        DO $check$
        DECLARE
            found text;
        BEGIN
            SELECT string_agg(format('%s, visit %s, %s (encounters started %s)', d."Uhid", d."Visit", d."Doctor", d."Started"), '; ')
              INTO found
              FROM ({FindSql}) d;
            IF found IS NOT NULL THEN
                RAISE EXCEPTION 'The upgrade stopped before building the rule of one unsigned encounter per visit and doctor: these doctors have two or more unsigned encounters on one visit, which the rule refuses: %. Have the doctor sign all but one of each (saying in a note started twice that it was) with the version still running, then upgrade again. See docs/deployment/DEPLOYMENT.md, Before upgrading: two unsigned encounters of one doctor on one visit.', found;
            END IF;
        END
        $check$;
        """;
}

/// <summary>A row of <see cref="OpenEncounterDuplicates.FindSql"/>: a doctor's unsigned encounters, two or more, on one visit.</summary>
/// <param name="Started">When each encounter was started (India), oldest first, separated by commas.</param>
public sealed record OpenEncounterDuplicate(string Uhid, string Visit, string Doctor, string Started);
