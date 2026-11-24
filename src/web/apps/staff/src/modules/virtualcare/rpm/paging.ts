import type { CareTeamMember, RpmAlertDto } from './api';

/**
 * What keeps alerts from paging an enrolment's care team by SMS and WhatsApp (RPM-03), for the enrolment screen: no care
 * team, or nobody in it still active; members with no mobile number (told in HC360 only); members who have left. Empty
 * when every member can be paged.
 */
export function careTeamGaps(careTeam: CareTeamMember[]): string[] {
  const active = careTeam.filter((m) => m.isActive);
  if (active.length === 0) {
    return [
      careTeam.length === 0
        ? 'No care team: alerts page nobody by SMS.'
        : 'No active member in the care team: alerts page nobody by SMS.',
    ];
  }

  const gaps: string[] = [];
  const noMobile = active.filter((m) => !m.hasMobile).map((m) => m.name);
  if (noMobile.length > 0) {
    gaps.push(
      active.length === noMobile.length
        ? `No mobile number for ${noMobile.join(', ')}: alerts page nobody by SMS.`
        : `No mobile number for ${noMobile.join(', ')}: told in HC360 only.`,
    );
  }
  const left = careTeam.filter((m) => !m.isActive).map((m) => m.name);
  if (left.length > 0) {
    gaps.push(`${left.join(', ')} ${left.length === 1 ? 'is' : 'are'} no longer active: not paged.`);
  }
  return gaps;
}

/** Whether alerts page anyone of the care team by SMS: an active member with a mobile number. */
export function anyonePageable(careTeam: CareTeamMember[]): boolean {
  return careTeam.some((m) => m.isActive && m.hasMobile);
}

/** Where a critical alert nobody acknowledged went, for the alert queue; null while it climbed nowhere. */
export function escalationText(alert: Pick<RpmAlertDto, 'escalationLevel'>): string | null {
  if (alert.escalationLevel <= 0) {
    return null;
  }
  return alert.escalationLevel === 1
    ? "Not acknowledged: sent to the head of the primary clinician's department"
    : "Not acknowledged: sent to the facility's escalation contacts";
}
