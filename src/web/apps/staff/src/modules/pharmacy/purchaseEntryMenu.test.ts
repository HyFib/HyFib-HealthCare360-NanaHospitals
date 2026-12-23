import { describe, expect, it } from 'vitest';
import { hasPermission, type AuthUser } from '@hc360/core';
import purchase from '@/modules/purchase/manifest';
import serverAccess from '@/test/serverAccess.json';
import manifest from './manifest';

// The hospital wants the Pharmacy menu's purchase entry for the pharmacist and one administrator it names, nobody else.
describe('the Purchase entry link in the Pharmacy menu', () => {
  const link = manifest.links.find((l) => l.label === 'Purchase entry')!;
  const sees = (permissions: readonly string[]) =>
    hasPermission({ permissions } as unknown as AuthUser, link.permission);

  it('is shown to the pharmacist and the super administrator of the built-in roles', () => {
    const roles = Object.entries(serverAccess.roles).filter(([, permissions]) => sees(permissions));
    expect(roles.map(([name]) => name).sort()).toEqual(['Pharmacist', 'SuperAdmin']);
  });

  it('is shown to an administrator given the permission', () => {
    expect(sees([...serverAccess.roles.HospitalAdmin, 'purchase.entry'])).toBe(true);
  });

  it('does not bring the Purchase menu with it', () => {
    const pharmacist = { permissions: serverAccess.roles.Pharmacist } as unknown as AuthUser;
    expect(purchase.links.filter((l) => hasPermission(pharmacist, l.permission))).toEqual([]);
  });
});
