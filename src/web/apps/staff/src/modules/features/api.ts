import { queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';

/**
 * Feature switches (Hospital setup > Features): parts of HealthCare360 an administrator turns on or off for the whole
 * hospital. Mirrors `FeatureEndpoints` (`/api/v1/admin/features`, permission `admin.settings.manage`); the catalogue
 * and its words come from the server (Platform/Features), so a new switch appears here without a change to this app.
 */

/** Mirrors the server's `FeatureDto`; `enabled` is the hospital-wide value. */
export interface FeatureDto {
  /** The setting key, `features.<code>`. */
  key: string;
  /** The key without its prefix, as the apps name it (`telehealth`, `patientPortal`). */
  code: string;
  name: string;
  description: string;
  /** What stops, and what keeps working, while the feature is off. */
  whenOff: string;
  defaultEnabled: boolean;
  enabled: boolean;
  /** The code of the section of the screen it is listed under (`clinical`), and that section's heading. */
  section: string;
  sectionName: string;
  /** The codes of the switches it needs: it cannot be on while one of them is off. */
  needs: string[];
  /** The codes of the switches that need it: it cannot be turned off while one of them is on. */
  neededBy: string[];
  /** How many of the server's endpoints stop while it is off: none while the server does not enforce it yet. */
  endpoints: number;
  /** The saved value's version, sent back with a change (REL-04); null while the feature is at its default. */
  version: number | null;
}

/** A section of the Features screen: its switches, in the server's order. */
export interface FeatureSection {
  code: string;
  name: string;
  features: FeatureDto[];
}

const BASE = '/api/v1/admin/features';

export const featureKeys = { all: ['admin', 'features'] as const };

export const featureQueries = {
  list: () =>
    queryOptions({
      queryKey: featureKeys.all,
      queryFn: ({ signal }) => api.get<FeatureDto[]>(BASE, { signal }),
    }),
};

export const featuresApi = {
  /**
   * Turns the feature on or off for the whole hospital; the server records who did it. `version` is the one the switch
   * was shown at: the server refuses the change (409) when another administrator changed it since.
   */
  set: (key: string, enabled: boolean, version: number | null) =>
    api.put<FeatureDto>(`${BASE}/${encodeURIComponent(key)}`, { enabled, version: version ?? undefined }),
};

/** The question asked before a feature is turned off: what it is and what stops. */
export function turnOffQuestion(feature: Pick<FeatureDto, 'name' | 'whenOff'>): {
  title: string;
  body: string;
  confirmLabel: string;
} {
  return {
    title: `Turn off ${lowerFirst(feature.name)}?`,
    body: `${feature.whenOff} You can turn it back on here at any time.`,
    confirmLabel: 'Turn off',
  };
}

/** The toast after a change: "Video consultations turned off". */
export function changedMessage(feature: Pick<FeatureDto, 'name'>, enabled: boolean): string {
  return `${feature.name} turned ${enabled ? 'on' : 'off'}`;
}

/** The words next to a switch. */
export function stateLabel(enabled: boolean): string {
  return enabled ? 'On' : 'Off';
}

/** The switches in their sections, the sections and the switches in the server's order. */
export function featureSections(features: FeatureDto[]): FeatureSection[] {
  const sections: FeatureSection[] = [];
  for (const feature of features) {
    let section = sections.find((s) => s.code === feature.section);
    if (!section) {
      section = { code: feature.section, name: feature.sectionName, features: [] };
      sections.push(section);
    }
    section.features.push(feature);
  }
  return sections;
}

/**
 * The names of the switches with these codes, as the server writes them: "Billing", "Front office and Billing",
 * "A, B and C"; names that hold a comma or an "and" of their own are kept apart with semicolons.
 */
export function featureNames(codes: string[], features: Pick<FeatureDto, 'code' | 'name'>[]): string {
  const names = codes.map((code) => features.find((f) => f.code === code)?.name ?? code);
  if (names.length < 2) {
    return names[0] ?? '';
  }
  const apart = names.some((name) => name.includes(',') || name.includes(' and '));
  const head = names.slice(0, -1).join(apart ? '; ' : ', ');
  return `${head}${apart ? '; and ' : ' and '}${names[names.length - 1]}`;
}

/**
 * Why a switch cannot be changed as the switches stand: what must be turned on before it is turned on, or turned off
 * before it is turned off. Null when it can. The server refuses the same change, and a branch's own switch may still
 * make it refuse one this allows.
 */
export function blockedReason(feature: FeatureDto, features: FeatureDto[]): string | null {
  const on = (code: string) => features.find((f) => f.code === code)?.enabled ?? false;
  if (!feature.enabled) {
    const missing = feature.needs.filter((code) => !on(code));
    return missing.length === 0 ? null : `Turn on ${featureNames(missing, features)} first.`;
  }
  const needing = feature.neededBy.filter(on);
  return needing.length === 0 ? null : `Turn off ${featureNames(needing, features)} first.`;
}

/** "Video consultations" in the middle of a sentence: "video consultations". */
function lowerFirst(text: string): string {
  return text.charAt(0).toLowerCase() + text.slice(1);
}
