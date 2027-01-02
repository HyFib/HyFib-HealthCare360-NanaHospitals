import type { FluentIcon } from '@fluentui/react-icons';
import { hasPermission, type AuthUser } from '@hc360/core';
import type { ComponentType } from 'react';
import { isFeatureOn, type FeatureKey, type FeatureSwitches } from './featureSwitches';

/** Navigation sections, in the order staff meet them during a patient's journey. */
export const NAV_SECTIONS = [
  { id: 'patients', label: 'Patient services' },
  { id: 'clinical', label: 'Clinical' },
  { id: 'diagnostics', label: 'Diagnostics' },
  { id: 'inpatient', label: 'In-patient' },
  { id: 'pharmacy', label: 'Pharmacy & stores' },
  { id: 'finance', label: 'Billing & finance' },
  { id: 'virtual', label: 'Virtual care' },
  { id: 'support', label: 'Support services' },
  { id: 'engagement', label: 'Engagement & quality' },
  { id: 'people', label: 'People' },
  { id: 'insights', label: 'Insights' },
  { id: 'admin', label: 'Administration' },
] as const;

export type NavSection = (typeof NAV_SECTIONS)[number]['id'];

/**
 * For whom an item is, beyond its permission, where the hospital's pharmacy login differs from everyone else's (Nana
 * Hospitals, December 2026):
 * - `pharmacy`: only at a pharmacy login (see isPharmacyLogin).
 * - `pharmacy-masters`: only at a pharmacy login that also keeps the drug registers.
 * - `not-counter`: left out of a pharmacy login that is not one of its masters (see isPharmacyMaster); everyone else
 *   keeps it.
 * - `others`: left out of a pharmacy login, which may read it for its work but has no use for the screen.
 */
export type NavAudience = 'pharmacy' | 'pharmacy-masters' | 'not-counter' | 'others';

/** Who works a pharmacy counter or keeps its registers. */
const PHARMACY_WORK = ['pharmacy.dispense', 'pharmacy.sales', 'pharmacy.ip.issue', 'pharmacy.registers'] as const;

/** Who runs the desk, the wards or the hospital as well: never a pharmacy login, whatever else they hold. */
const BEYOND_THE_PHARMACY = [
  'inpatient.admissions.admit',
  'beds.manage',
  'visits.manage',
  'admin.users.manage',
  'admin.roles.manage',
] as const;

/**
 * True for a login whose work is the pharmacy: the built-in Pharmacist, and the hospital's own pharmacy roles. A hospital
 * administrator holds the pharmacy's permissions too, but runs the rest of the hospital, so theirs is not one.
 */
export function isPharmacyLogin(user: AuthUser | null): boolean {
  return hasPermission(user, PHARMACY_WORK) && !hasPermission(user, BEYOND_THE_PHARMACY);
}

/** What a pharmacy login holds when it runs the pharmacy or its stores, and not only the counter. */
const PHARMACY_MASTER = ['pharmacy.registers', 'inventory.items.manage', 'inventory.indents.issue'] as const;

/** True for a pharmacy login that keeps the registers, or looks after the item master or a store as well. */
export function isPharmacyMaster(user: AuthUser | null): boolean {
  return isPharmacyLogin(user) && hasPermission(user, PHARMACY_MASTER);
}

function isForUser(audience: NavAudience | undefined, user: AuthUser | null): boolean {
  switch (audience) {
    case undefined:
      return true;
    case 'pharmacy':
      return isPharmacyLogin(user);
    case 'pharmacy-masters':
      return isPharmacyLogin(user) && hasPermission(user, 'pharmacy.registers');
    case 'not-counter':
      return !isPharmacyLogin(user) || isPharmacyMaster(user);
    case 'others':
      return !isPharmacyLogin(user);
  }
}

export interface NavLink {
  label: string;
  /** Route path, e.g. "/front-office/registration". */
  to: string;
  permission?: string | readonly string[];
  /** Extra words for the command palette ("OP", "token", "UHID"). */
  keywords?: string[];
  /** Shown only while this feature is switched on (Hospital setup > Features). */
  feature?: FeatureKey;
  /** Shown only to these logins, of those who hold the permission. */
  audience?: NavAudience;
}

export interface QuickAction extends NavLink {
  icon: FluentIcon;
  description?: string;
}

export interface DashboardWidget {
  id: string;
  permission?: string | readonly string[];
  /** Shown only while this feature is switched on (Hospital setup > Features). */
  feature?: FeatureKey;
  /** Shown only to these logins, of those who hold the permission. */
  audience?: NavAudience;
  /** Grid columns on wide screens (the dashboard has 4). */
  span?: 1 | 2 | 4;
  order?: number;
  component: ComponentType;
}

/**
 * What a feature module contributes to the shell. Each module folder has a `manifest.ts(x)` exporting one of
 * these as default; the shell discovers them at build time, so modules never edit shared files.
 */
export interface ModuleManifest {
  id: string;
  title: string;
  section: NavSection;
  icon: FluentIcon;
  order?: number;
  links: NavLink[];
  /** Shown beside the module's menu entry (a count of what waits for the user). Must render nothing when there is none. */
  badge?: ComponentType;
  quickActions?: QuickAction[];
  widgets?: DashboardWidget[];
}

/** They hold its permission and its feature is on, whether or not it is shown at their login. */
function mayOpen(
  item: { permission?: string | readonly string[]; feature?: FeatureKey },
  user: AuthUser | null,
  features?: FeatureSwitches,
): boolean {
  return hasPermission(user, item.permission) && isFeatureOn(features, item.feature);
}

/** A link, quick action or widget the user sees: they hold its permission, its feature is on and it is for their login. */
export function isAvailable(
  item: { permission?: string | readonly string[]; feature?: FeatureKey; audience?: NavAudience },
  user: AuthUser | null,
  features?: FeatureSwitches,
): boolean {
  return mayOpen(item, user, features) && isForUser(item.audience, user);
}

/**
 * Modules, links, quick actions and widgets the user may open: anything without permission, or whose feature an
 * administrator switched off, is hidden, not disabled. A feature missing from `features` counts as on. A module whose
 * every link is only left out for this login (NavAudience) keeps its quick actions and widgets for the home and comes
 * with no links: the menu leaves it out (menuModules).
 */
export function visibleModules(
  user: AuthUser | null,
  manifests: ModuleManifest[],
  features?: FeatureSwitches,
): ModuleManifest[] {
  return manifests
    .filter((manifest) => manifest.links.some((link) => mayOpen(link, user, features)))
    .map((manifest) => ({
      ...manifest,
      links: manifest.links.filter((link) => isAvailable(link, user, features)),
      quickActions: manifest.quickActions?.filter((action) => isAvailable(action, user, features)),
      widgets: manifest.widgets?.filter((widget) => isAvailable(widget, user, features)),
    }));
}

/** The visible modules that have a place in the menu: those with a link to show. */
export function menuModules(modules: ModuleManifest[]): ModuleManifest[] {
  return modules.filter((module) => module.links.length > 0);
}

/** The link that best matches a path (longest prefix), used to highlight navigation. */
export function matchLink(
  pathname: string,
  manifests: ModuleManifest[],
): { module: ModuleManifest; link: NavLink } | null {
  let best: { module: ModuleManifest; link: NavLink } | null = null;
  for (const module of manifests) {
    for (const link of module.links) {
      const matches = pathname === link.to || pathname.startsWith(`${link.to}/`);
      if (matches && (!best || link.to.length > best.link.to.length)) {
        best = { module, link };
      }
    }
  }
  return best;
}
