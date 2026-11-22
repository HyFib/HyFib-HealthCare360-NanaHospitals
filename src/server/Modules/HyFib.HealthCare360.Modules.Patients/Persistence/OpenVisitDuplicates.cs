namespace HyFib.HealthCare360.Modules.Patients.Persistence;

/// <summary>
/// The upgrade's check before it builds the one-open-visit index (<see cref="VisitConfiguration.OneOpenVisitPerDay"/>): the
/// open out-patient visits, on or after the day the index holds from (<see cref="VisitConfiguration.OneOpenVisitPerDayFromDate"/>),
/// that it would refuse, two or more of one patient on one hospital day (India) in one facility and department (a visit
/// without a department matching another without one). A pilot or training database that kept running the release before
/// it, which took no lock at check-in, can hold such pairs; building the index over them would fail, and the server's start
/// with it, as migrations run at start-up. Nothing is changed for them: the upgrade stops with the visits named
/// (<see cref="StopUpgradeSql"/>), for the desk to close one of each pair before upgrading again (docs/deployment/DEPLOYMENT.md).
/// </summary>
public static class OpenVisitDuplicates
{
    /// <summary>
    /// One row per patient, day, facility and department with two or more open out-patient visits that the index would
    /// refuse (<see cref="OpenVisitDuplicate"/>): the UHID, the day, the facility's code, the department's name and the
    /// visits' numbers, oldest first. The day is worked out from <c>visited_at</c>, as the index's stored column is, so the
    /// check runs whether or not that column has been added yet. The patient, the facility and the department are joined
    /// only to name them: a pair whose facility row is missing (a visit's facility has no foreign key) is still found, named
    /// by the facility's id, and so would be one whose patient row is missing, by the patient's id, so that nothing the index
    /// would refuse drops out of the check. No rows: the index can be built.
    /// </summary>
    public const string FindSql = $"""
        SELECT coalesce(p.uhid, d.patient_id::text) AS "Uhid", d.visit_day AS "Day", coalesce(f.code, d.facility_id::text) AS "Facility",
               coalesce(dep.name, 'No department') AS "Department", d.visit_numbers AS "Visits"
          FROM (SELECT v.patient_id, v.facility_id, v.department_id, (v.visited_at AT TIME ZONE '{HospitalTimeZone.Id}')::date AS visit_day,
                       string_agg(v.visit_number, ', ' ORDER BY v.visited_at, v.visit_number) AS visit_numbers
                  FROM patients.visits v
                 WHERE v.type = 'OutPatient' AND v.status IN ('Open', 'InProgress') AND v.is_deleted = false
                   AND (v.visited_at AT TIME ZONE '{HospitalTimeZone.Id}')::date >= DATE '{VisitConfiguration.OneOpenVisitPerDayFromDate}'
                 GROUP BY v.patient_id, v.facility_id, v.department_id, (v.visited_at AT TIME ZONE '{HospitalTimeZone.Id}')::date
                HAVING count(*) > 1) d
          LEFT JOIN patients.patients p ON p.id = d.patient_id
          LEFT JOIN org.facilities f ON f.id = d.facility_id
          LEFT JOIN org.departments dep ON dep.id = d.department_id
         ORDER BY d.visit_day, "Uhid", "Department"
        """;

    /// <summary>
    /// What the migration that builds the index runs first: nothing when <see cref="FindSql"/> finds no visits; otherwise it
    /// stops the upgrade with an error naming each patient's visits by UHID, day, department and visit number, and pointing
    /// to DEPLOYMENT.md, where the desk and the administrator find how to close them. The migration and everything after it
    /// are rolled back, and the new release does not start (migrations run at start-up): the previous version is put back,
    /// the desk closes the visits with it, and the upgrade is run again.
    /// </summary>
    public const string StopUpgradeSql = $"""
        DO $check$
        DECLARE
            found text;
        BEGIN
            SELECT string_agg(format('%s on %s in %s at %s (visits %s)', d."Uhid", to_char(d."Day", 'DD Mon YYYY'), d."Department", d."Facility", d."Visits"), '; ')
              INTO found
              FROM ({FindSql}) d;
            IF found IS NOT NULL THEN
                RAISE EXCEPTION 'The upgrade stopped before building the rule of one open out-patient visit per patient, department and day: these patients have two or more open visits on one day in one department, which the rule refuses: %. Close all but one visit of each (complete or cancel it) with the version still running, then upgrade again. See docs/deployment/DEPLOYMENT.md, Before upgrading: two open visits of one patient on one day.', found;
            END IF;
        END
        $check$;
        """;
}

/// <summary>A row of <see cref="OpenVisitDuplicates.FindSql"/>: a patient's open out-patient visits, two or more, on one day in one facility and department.</summary>
/// <param name="Visits">The visits' numbers, oldest first, separated by commas.</param>
public sealed record OpenVisitDuplicate(string Uhid, DateOnly Day, string Facility, string Department, string Visits);
