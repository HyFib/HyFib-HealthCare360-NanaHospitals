import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { moduleManifests } from '@/lib/moduleRegistry';
import { isPharmacyLogin, isPharmacyMaster, visibleModules } from '@/lib/modules';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, STAFF_USER, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS as PATIENT_ANSWERS } from './roleAccess/patients';
import { ANSWERS as PHARMACY_ANSWERS } from './roleAccess/pharmacy';
import { RECORD_ID } from './roleAccessIds';
import access from './serverAccess.json';

// The pharmacy's login at Nana Hospitals (Dec 2026): its home in alphabetical order and without the ward occupancy, only
// the queue under Front office, no transfer requests, and the census and the admissions only for the pharmacy's masters,
// a role of the hospital's own that reads admissions too. No other role's menu or home changes.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const roles: Record<string, string[] | undefined> = access.roles;
const held = (role: string) => roles[role] ?? [];
const userWith = (permissions: string[]) => ({ ...STAFF_USER, roles: [], permissions });

/** The labels of a module's links, or none when the module is not in the menu at all. */
const menu = (permissions: string[], module: string) =>
  visibleModules(userWith(permissions), moduleManifests)
    .find((m) => m.id === module)
    ?.links.map((l) => l.label) ?? [];

const home = (permissions: string[]) => {
  const modules = visibleModules(userWith(permissions), moduleManifests);
  return {
    actions: modules.flatMap((m) => m.quickActions ?? []).map((a) => a.label),
    widgets: modules.flatMap((m) => m.widgets ?? []).map((w) => w.id),
  };
};

const PHARMACIST = held('Pharmacist');
const COUNTER = PHARMACIST.filter((p) => p !== 'pharmacy.registers');
const MASTER = [...PHARMACIST, 'inpatient.admissions.read'];

describe('who has a pharmacy login', () => {
  it('is the pharmacist and the pharmacy roles of the hospital, and no other built-in role', () => {
    expect(isPharmacyLogin(userWith(COUNTER))).toBe(true);
    expect(isPharmacyLogin(userWith(MASTER))).toBe(true);
    expect(isPharmacyLogin(userWith(['*']))).toBe(false);
    expect(isPharmacyLogin(null)).toBe(false);
    expect(Object.keys(roles).filter((role) => isPharmacyLogin(userWith(held(role))))).toEqual(['Pharmacist']);
  });
});

describe('the menu of a pharmacy login', () => {
  it('has only the queue under Front office, and nothing under In-patients', () => {
    expect(menu(PHARMACIST, 'front-office')).toEqual(['Queue']);
    expect(menu(PHARMACIST, 'inpatient')).toEqual([]);
  });

  it("gives the pharmacy's masters the census and the admissions, never the bed board or the transfer requests", () => {
    expect(menu(MASTER, 'inpatient')).toEqual(['Census', 'Admissions']);
  });

  it('keeps the drug registers and the recall trace from whoever does not hold the registers', () => {
    expect(menu(PHARMACIST, 'pharmacy')).toEqual(expect.arrayContaining(['Drug registers', 'Recall trace']));
    expect(menu(COUNTER, 'pharmacy')).not.toContain('Drug registers');
    expect(menu(COUNTER, 'pharmacy')).not.toContain('Recall trace');
    expect(menu(COUNTER, 'pharmacy')).toEqual(
      expect.arrayContaining(['Dispensing record', 'Narcotic accounts (NDPS)']),
    );
  });
});

describe('the stores and the internal audits at a pharmacy login', () => {
  const STORES = [
    'Store overview',
    'Stock and batches',
    'Cold chain',
    'Stock ledger',
    'Indents',
    'Transfers',
    'Stock counts',
    'Adjustments',
    'Inventory reports',
    'Item master',
    'Item categories',
    'Stores',
  ];

  it("are the masters', and leave the counter's menu", () => {
    expect(isPharmacyMaster(userWith(MASTER))).toBe(true);
    expect(isPharmacyMaster(userWith(COUNTER))).toBe(false);
    expect(menu(MASTER, 'inventory')).toEqual(STORES);
    expect(menu(COUNTER, 'inventory')).toEqual([]);
    expect(menu(MASTER, 'quality')).toEqual(['Report an incident', 'My reports and actions', 'Internal audits']);
    expect(menu(COUNTER, 'quality')).toEqual(['Report an incident', 'My reports and actions']);
  });

  it('stay with a pharmacist who also keeps a store or the item master', () => {
    expect(menu([...COUNTER, 'inventory.indents.issue'], 'inventory')).toEqual(STORES);
    expect(menu([...COUNTER, 'inventory.items.manage'], 'inventory')).toEqual(STORES);
  });

  it('leave the counter its indents and its transfers on the home', () => {
    expect(home(COUNTER).actions).toEqual(expect.arrayContaining(['Raise store indent', 'Stock transfers']));
    expect(home(COUNTER).widgets).toContain('inventory-near-expiry');
  });
});

describe('the home of a pharmacy login', () => {
  it('leaves out the ward occupancy and keeps the pending discharges, once', () => {
    for (const permissions of [PHARMACIST, MASTER]) {
      const { widgets } = home(permissions);
      expect(widgets).not.toContain('inpatient-occupancy');
      expect(widgets.filter((id) => id.endsWith('pending-discharges'))).toEqual(['pharmacy-pending-discharges']);
      expect(widgets).toEqual(expect.arrayContaining(['pharmacy-queue', 'inventory-near-expiry']));
    }
  });

  it('opens the indent report only for whoever keeps the registers', () => {
    expect(home(MASTER).actions).toContain('Indent report');
    expect(home(COUNTER).actions).not.toContain('Indent report');
  });
});

describe('every other role', () => {
  it('keeps its menu and its home', () => {
    const admin = held('HospitalAdmin');
    expect(menu(admin, 'front-office')).toEqual(expect.arrayContaining(["Today's visits", 'Patients in hospital']));
    expect(menu(admin, 'inpatient')).toEqual(expect.arrayContaining(['Census', 'Bed board', 'Transfer requests']));
    for (const role of ['HospitalAdmin', 'StoreKeeper', 'PurchaseOfficer']) {
      expect(menu(held(role), 'inventory')).toEqual(
        expect.arrayContaining(['Store overview', 'Stock ledger', 'Stores']),
      );
    }
    expect(menu(held('Nurse'), 'inventory')).toEqual(expect.arrayContaining(['Cold chain', 'Indents']));
    expect(menu(held('Nurse'), 'quality')).toContain('Internal audits');
    expect(home(held('StoreKeeper')).actions).not.toContain('Stock transfers');
    expect(menu(held('Billing'), 'inpatient')).toEqual(['Census', 'Bed board', 'Admissions', 'Transfer requests']);
    for (const permissions of [admin, held('Nurse'), held('Billing'), ['*']]) {
      const { widgets, actions } = home(permissions);
      expect(widgets).toContain('inpatient-occupancy');
      expect(widgets.filter((id) => id.endsWith('pending-discharges'))).toEqual(['inpatient-pending-discharges']);
      expect(actions).not.toContain('Indent report');
    }
  });
});

describe('the pharmacy home on the screen', SCREEN_TESTS, () => {
  beforeEach(() => stubBrowserApis());
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  it('lists its shortcuts by name, and names the near-expiry stock Inventory reports', async () => {
    fakeServer({
      'GET /api/v1/inventory/reports/near-expiry': {
        asOf: '2026-12-29',
        withinDays: 90,
        batchCount: 0,
        valueAtCost: 0,
        valueAtMrp: 0,
        batches: [],
      },
      'GET /api/v1/inpatient/discharges/pending': [
        {
          admissionId: '0192a000-0000-7000-8000-00000000d001',
          patientName: 'Asha Devi',
          wardName: 'General ward',
          bedLabel: 'GW-4',
          consultantName: null,
          waitingMinutes: 45,
        },
      ],
    });
    openScreen('/', userWith(PHARMACIST));

    const shortcuts = await screen.findByRole('navigation', { name: 'Quick actions' }, SLOW);
    const labels = within(shortcuts)
      .getAllByRole('link')
      .map((link) => link.querySelector('span:last-child > :first-child')?.textContent ?? '');
    expect(labels.length).toBeGreaterThan(3);
    expect(labels).toEqual([...labels].sort((a, b) => a.localeCompare(b, 'en')));
    expect(await screen.findByText('Near-expiry stock: all stores, next 90 days', {}, SLOW)).toBeInTheDocument();
    // The pharmacy sees who is leaving; the admission's own screens are not theirs, so the name is no link.
    const leaving = await screen.findByText('Asha Devi', {}, SLOW);
    expect(leaving.closest('a')).toBeNull();
  });

  it('gives the counter its store shortcuts, with no empty Stores in the menu', async () => {
    fakeServer({});
    openScreen('/', userWith(COUNTER));

    const shortcuts = await screen.findByRole('navigation', { name: 'Quick actions' }, SLOW);
    expect(within(shortcuts).getByText('Raise store indent')).toBeInTheDocument();
    expect(within(shortcuts).getByText('Stock transfers')).toBeInTheDocument();
    const navigation = screen.getByRole('navigation', { name: 'Main navigation' });
    expect(within(navigation).getByText('Pharmacy')).toBeInTheDocument();
    expect(within(navigation).queryByText('Stores and inventory')).toBeNull();
  });

  it("shows the pharmacy's bills on a patient's record, not the reception's journey", async () => {
    const server = fakeServer({ ...PHARMACY_ANSWERS, ...PATIENT_ANSWERS });
    openScreen(`/patients/${RECORD_ID}`, userWith(PHARMACIST));

    expect(await screen.findByRole('table', { name: 'Pharmacy invoices of the patient' }, SLOW)).toBeInTheDocument();
    const list = server.requests.find((r) => r.path === '/api/v1/pharmacy/sales');
    expect(list?.url.searchParams.get('patientId')).toBe(RECORD_ID);
    expect(list?.url.searchParams.get('from')).toBeNull();
    expect(server.requests.some((r) => r.path.endsWith('/journey'))).toBe(false);
  });
});
