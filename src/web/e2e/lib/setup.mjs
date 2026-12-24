// Arranging what a journey needs before its steps, through the API (README.md, "Arranging and judging"): never the step
// under test, which goes through the screens.

import { randomUUID } from 'node:crypto';

/** The members of staff the demonstration seed has no accounts for, made as a hospital would (demo/story.mjs). */
export const SPECIALISTS = {
  pathologist: { displayName: 'Dr. Shalini Rao', role: 'Pathologist' },
  radiologist: { displayName: 'Dr. Vikram Shetty', role: 'Radiologist' },
  radiographer: { displayName: 'Arun Prasad', role: 'Radiographer' },
};

/**
 * Makes the accounts in `userNames` (keys of SPECIALISTS) that do not exist yet: the system administrator gives
 * their role (the hospital administrator approves whatever still waits), and the new member of staff signs in with the
 * temporary password and sets the instance's password. `api` is the fixture.
 */
export async function ensureStaff(api, userNames, password) {
  const admin = await api('admin');
  const roles = await admin.get('/api/v1/admin/roles');
  const facilityId = admin.user.facilityId ?? admin.user.defaultFacilityId;
  const users = await admin.get('/api/v1/admin/users?pageSize=200');
  const existing = new Set((users.items ?? users).map((u) => u.userName));
  for (const userName of userNames) {
    if (existing.has(userName)) continue;
    const { displayName, role: roleName } = SPECIALISTS[userName];
    const role = roles.find((r) => r.name === roleName);
    if (!role) throw new Error(`No role ${roleName} on this server.`);
    const temporary = `E2e-first-${randomUUID().slice(0, 12)}`;
    const created = await admin.post('/api/v1/admin/users', {
      userName,
      displayName,
      email: null,
      phone: null,
      roleIds: [role.id],
      facilityIds: [facilityId],
      defaultFacilityId: facilityId,
      practitionerId: null,
      temporaryPassword: temporary,
    });
    const checker = await api('hospitaladmin');
    for (const approvalId of [created.approvalId, created.practitionerLinkApprovalId].filter(Boolean)) {
      const request = await checker.get(`/api/v1/approvals/${approvalId}`);
      await checker.post(`/api/v1/approvals/${approvalId}/approve`, { note: null, version: request.version });
    }
    const first = await api(userName, temporary);
    await first.post('/api/v1/auth/change-password', { currentPassword: temporary, newPassword: password });
  }
}
