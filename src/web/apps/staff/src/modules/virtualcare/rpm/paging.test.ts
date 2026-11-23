import { describe, expect, it } from 'vitest';
import type { CareTeamMember } from './api';
import { anyonePageable, careTeamGaps, escalationText } from './paging';

const member = (name: string, patch: Partial<CareTeamMember> = {}): CareTeamMember => ({
  practitionerId: name,
  name,
  isPrimary: false,
  isActive: true,
  hasMobile: true,
  ...patch,
});

describe('careTeamGaps', () => {
  it('says when there is no care team to page', () => {
    expect(careTeamGaps([])).toEqual(['No care team: alerts page nobody by SMS.']);
    expect(anyonePageable([])).toBe(false);
  });

  it('says when nobody in the care team is still active', () => {
    expect(careTeamGaps([member('Sr. Kala M', { isActive: false })])).toEqual([
      'No active member in the care team: alerts page nobody by SMS.',
    ]);
  });

  it('names the members with no mobile number, who are told in HC360 only', () => {
    const team = [member('Sr. Meena Raj', { isPrimary: true }), member('Dr. Arun Kumar', { hasMobile: false })];

    expect(careTeamGaps(team)).toEqual(['No mobile number for Dr. Arun Kumar: told in HC360 only.']);
    expect(anyonePageable(team)).toBe(true);
  });

  it('says when nobody active has a mobile number', () => {
    const team = [member('Dr. Arun Kumar', { hasMobile: false }), member('Sr. Selvi P', { hasMobile: false })];

    expect(careTeamGaps(team)).toEqual([
      'No mobile number for Dr. Arun Kumar, Sr. Selvi P: alerts page nobody by SMS.',
    ]);
    expect(anyonePageable(team)).toBe(false);
  });

  it('names the members who have left', () => {
    expect(careTeamGaps([member('Sr. Meena Raj'), member('Sr. Kala M', { isActive: false })])).toEqual([
      'Sr. Kala M is no longer active: not paged.',
    ]);
  });

  it('has nothing to say of a care team every member of which can be paged', () => {
    expect(careTeamGaps([member('Sr. Meena Raj'), member('Dr. Arun Kumar')])).toEqual([]);
  });
});

describe('escalationText', () => {
  it('says where an alert nobody acknowledged went', () => {
    expect(escalationText({ escalationLevel: 0 })).toBeNull();
    expect(escalationText({ escalationLevel: 1 })).toBe(
      "Not acknowledged: sent to the head of the primary clinician's department",
    );
    expect(escalationText({ escalationLevel: 2 })).toBe("Not acknowledged: sent to the facility's escalation contacts");
  });
});
