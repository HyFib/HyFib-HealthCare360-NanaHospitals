/**
 * Who may look up an admitted patient and see the discharges in progress: the readers of admissions, and the pharmacy
 * counter, which issues to the wards without the census and the admissions screens. The server checks it again.
 */
export const ADMITTED_READERS = ['inpatient.admissions.read', 'inpatient.admitted.lookup'] as const;
