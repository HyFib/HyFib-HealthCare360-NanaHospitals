import { formatNumber } from '@hc360/core';
import { z } from 'zod';
import {
  DOSE_FREQUENCIES,
  dosesPerDay,
  hasDoseLimits,
  isAsDirected,
  isWhenRequired,
  mentionsWhenRequired,
  mostDosesIn24Hours,
  quantityToDispense,
  type DoseFrequency,
} from './dosing';
import type { PrescribableDrug } from './prescriptionsApi';

/**
 * The prescription editor's form model (pure, unit-tested): one row per medicine, validation that mirrors the
 * server (so signing does not fail late) and mapping to and from the API, favourites, templates and the drug master.
 */

export interface RxLineValues {
  /** Client-side row key (not sent). */
  key: string;
  drugItemId: string | null;
  drugName: string;
  genericName: string;
  strength: string;
  dosageForm: string;
  route: string;
  dose: string;
  frequency: DoseFrequency;
  customFrequency: string;
  durationDays: number | null;
  /** Explicit quantity to dispense; null = calculated from dose × frequency × days. */
  quantity: number | null;
  instructions: string;
  isControlledDrug: boolean;
  controlledSchedule: string;
  /** Given only when required (SOS): the least hours between doses (needed in-patient), and the most doses in 24 hours. */
  minIntervalHours: number | null;
  maxPer24Hours: number | null;
}

export interface RxFormValues {
  lines: RxLineValues[];
  advice: string;
  notes: string;
  refillsAllowed: number;
}

let counter = 0;

export function newLineKey(): string {
  counter += 1;
  return `rx-${Date.now().toString(36)}-${counter}`;
}

export function emptyLine(): RxLineValues {
  return {
    key: newLineKey(),
    drugItemId: null,
    drugName: '',
    genericName: '',
    strength: '',
    dosageForm: '',
    route: '',
    dose: '',
    frequency: 'BD',
    customFrequency: '',
    durationDays: 5,
    quantity: null,
    instructions: '',
    isControlledDrug: false,
    controlledSchedule: '',
    minIntervalHours: null,
    maxPer24Hours: null,
  };
}

export const emptyRxForm = (): RxFormValues => ({ lines: [emptyLine()], advice: '', notes: '', refillsAllowed: 0 });

export function isBlankLine(line: Pick<RxLineValues, 'drugName' | 'dose'>): boolean {
  return !line.drugName.trim() && !line.dose.trim();
}

/**
 * For a medicine given only when required, the most doses in 24 hours as the server counts them: its own most, or what
 * its least time between doses allows, whichever is fewer. Null for any other medicine, or one with neither.
 */
export function whenRequiredPerDay(
  line: Pick<RxLineValues, 'frequency' | 'customFrequency' | 'minIntervalHours' | 'maxPer24Hours'>,
): number | null {
  return hasDoseLimits(line.frequency, line.customFrequency)
    ? dosesPerDay(line.frequency, line.customFrequency, line.maxPer24Hours, line.minIntervalHours)
    : null;
}

/** Quantity the server will calculate (null when it cannot: liquids, SOS with no limits…). */
export function autoQuantity(line: RxLineValues): number | null {
  const days = line.frequency === 'STAT' ? 1 : (line.durationDays ?? 0);
  return quantityToDispense(
    line.dose,
    line.strength,
    line.frequency,
    line.customFrequency,
    whenRequiredPerDay(line),
    days,
  );
}

export function effectiveQuantity(line: RxLineValues): number | null {
  return line.quantity !== null && line.quantity > 0 ? line.quantity : autoQuantity(line);
}

const lineSchema = z
  .object({
    key: z.string(),
    drugItemId: z.string().nullable(),
    drugName: z.string().trim().min(1, 'Choose or type the medicine.').max(200, 'Keep the name under 200 characters.'),
    genericName: z.string().max(300),
    strength: z.string().max(64, 'Keep the strength under 64 characters.'),
    dosageForm: z.string().max(64),
    route: z.string().max(32),
    dose: z.string().trim().min(1, 'Enter the dose (e.g. 1 tab, 500 mg, 5 ml).').max(64),
    frequency: z.enum(DOSE_FREQUENCIES as unknown as [DoseFrequency, ...DoseFrequency[]]),
    customFrequency: z.string().max(64),
    durationDays: z.number().int('Use whole days.').min(1, 'At least 1 day.').max(365, 'At most 365 days.').nullable(),
    quantity: z.number().min(0).max(10000, 'Check the quantity.').nullable(),
    instructions: z.string().max(500),
    isControlledDrug: z.boolean(),
    controlledSchedule: z.string().max(8),
    minIntervalHours: z.number().min(0.5, 'At least 30 minutes.').max(72, 'At most 72 hours.').nullable(),
    maxPer24Hours: z.number().int('Use a whole number.').min(1, 'At least 1.').max(24, 'At most 24.').nullable(),
  })
  .superRefine((line, ctx) => {
    if (line.frequency === 'Custom' && !line.customFrequency.trim()) {
      ctx.addIssue({
        code: 'custom',
        path: ['customFrequency'],
        message: 'Write the frequency (e.g. 1-0-1 or 8 hourly).',
      });
    }
    // "SOS 6 hourly" or "PRN for pain" is neither a schedule nor an order with limits the ward can keep to (review MAR-1).
    if (line.frequency === 'Custom' && mentionsWhenRequired(line.customFrequency)) {
      ctx.addIssue({
        code: 'custom',
        path: ['customFrequency'],
        message: 'For a medicine given only when required, choose SOS and give the least time between doses.',
      });
    }
    if (line.frequency !== 'STAT' && line.durationDays === null) {
      ctx.addIssue({ code: 'custom', path: ['durationDays'], message: 'Enter the number of days.' });
    }
    if (effectiveQuantity(line) === null) {
      ctx.addIssue({
        code: 'custom',
        path: ['quantity'],
        message: 'Enter the quantity to dispense (it cannot be calculated for this dose).',
      });
    }
    const route = routeProblem(line);
    if (route) {
      ctx.addIssue({ code: 'custom', path: ['route'], message: route });
    }
    // The prescription names every medicine by its generic name (IMC Regulations 2002, reg. 1.5); the server will not
    // sign one without it.
    if (line.drugName.trim() && !line.genericName.trim()) {
      ctx.addIssue({
        code: 'custom',
        path: ['genericName'],
        message: 'Enter the generic name: the prescription names every medicine by it.',
      });
    }
  });

export const rxFormSchema = z.object({
  lines: z.array(lineSchema).min(1, 'Add at least one medicine.').max(30, 'At most 30 medicines per prescription.'),
  advice: z.string().max(2000, 'Keep the advice under 2,000 characters.'),
  notes: z.string().max(1000, 'Keep the note under 1,000 characters.'),
  refillsAllowed: z.number().int().min(0).max(12, 'At most 12 refills.'),
});

/**
 * An in-patient prescription: a medicine given only when required also says the least time between doses, as the server
 * asks before signing, for the ward gives the next dose no sooner (review MAR-1).
 */
export const inpatientRxFormSchema = rxFormSchema.superRefine((values, ctx) => {
  values.lines.forEach((line, index) => {
    if (isWhenRequired(line.frequency, line.customFrequency) && line.minIntervalHours === null) {
      ctx.addIssue({
        code: 'custom',
        path: ['lines', index, 'minIntervalHours'],
        message: 'Enter the least hours between doses: the ward gives the next dose no sooner.',
      });
    }
    // "As directed" names one limit at least: the ward keeps to the limits it is given (SRS revision 2.7).
    if (
      isAsDirected(line.frequency, line.customFrequency) &&
      line.minIntervalHours === null &&
      line.maxPer24Hours === null
    ) {
      ctx.addIssue({
        code: 'custom',
        path: ['lines', index, 'minIntervalHours'],
        message: 'Enter the least hours between doses or the most doses in 24 hours: the ward keeps to the limits.',
      });
    }
  });
});

export interface ItemRequest {
  drugItemId: string | null;
  drugName: string;
  genericName: string | null;
  strength: string | null;
  dosageForm: string | null;
  route: string | null;
  dose: string;
  frequency: DoseFrequency;
  customFrequency: string | null;
  dosesPerDay: number | null;
  durationDays: number;
  quantity: number | null;
  instructions: string | null;
  isControlledDrug: boolean;
  controlledSchedule: string | null;
  minIntervalHours: number | null;
}

const text = (value: string) => value.trim() || null;

export function toItemRequest(line: RxLineValues): ItemRequest {
  const whenRequired = hasDoseLimits(line.frequency, line.customFrequency);
  return {
    drugItemId: line.drugItemId,
    drugName: line.drugName.trim(),
    genericName: text(line.genericName),
    strength: text(line.strength),
    dosageForm: text(line.dosageForm),
    route: text(line.route),
    dose: line.dose.trim(),
    frequency: line.frequency,
    customFrequency: line.frequency === 'Custom' ? text(line.customFrequency) : null,
    // Given only when required, the most doses in 24 hours; the server counts every other medicine from its frequency.
    dosesPerDay: whenRequired ? line.maxPer24Hours : null,
    durationDays: line.frequency === 'STAT' ? 1 : (line.durationDays ?? 1),
    quantity: line.quantity !== null && line.quantity > 0 ? line.quantity : null,
    instructions: text(line.instructions),
    isControlledDrug: line.isControlledDrug,
    controlledSchedule: line.isControlledDrug ? (text(line.controlledSchedule)?.toUpperCase() ?? null) : null,
    minIntervalHours: whenRequired ? line.minIntervalHours : null,
  };
}

/** True when the form holds anything worth keeping (a medicine, advice or a note). */
export function hasRxContent(values: RxFormValues): boolean {
  return (
    values.lines.some((line) => !isBlankLine(line)) || Boolean(values.advice.trim()) || Boolean(values.notes.trim())
  );
}

/** Same prescription content (row keys, blank rows and surrounding spaces ignored). */
export function sameRxContent(a: RxFormValues, b: RxFormValues): boolean {
  return JSON.stringify(toRequestBody(a)) === JSON.stringify(toRequestBody(b));
}

/** Request body parts shared by create and update (blank rows are dropped). */
export function toRequestBody(values: RxFormValues) {
  return {
    notes: text(values.notes),
    advice: text(values.advice),
    refillsAllowed: values.refillsAllowed,
    items: values.lines.filter((line) => !isBlankLine(line)).map(toItemRequest),
  };
}

export interface SavedItem {
  drugItemId: string | null;
  drugName: string;
  genericName: string | null;
  strength: string | null;
  dosageForm: string | null;
  route: string | null;
  dose: string;
  frequency: DoseFrequency;
  customFrequency: string | null;
  durationDays: number;
  quantity: number;
  instructions: string | null;
  isControlledDrug: boolean;
  controlledSchedule: string | null;
  /** Given only when required: the most doses in 24 hours as the server keeps it, and the least hours between doses. */
  dosesPerDay?: number | null;
  minIntervalHours?: number | null;
}

/**
 * Form row from a saved line; a quantity equal to the calculated one stays "automatic" so edits recalculate it, and so
 * does a most doses in 24 hours that is only what the least time between doses allows.
 */
export function fromSavedItem(item: SavedItem): RxLineValues {
  const whenRequired = hasDoseLimits(item.frequency, item.customFrequency);
  const minIntervalHours = whenRequired ? (item.minIntervalHours ?? null) : null;
  const most = whenRequired ? (item.dosesPerDay ?? null) : null;
  const allowed = minIntervalHours !== null ? mostDosesIn24Hours(minIntervalHours) : null;
  const line: RxLineValues = {
    key: newLineKey(),
    drugItemId: item.drugItemId,
    drugName: item.drugName,
    genericName: item.genericName ?? '',
    strength: item.strength ?? '',
    dosageForm: item.dosageForm ?? '',
    route: item.route ?? '',
    dose: item.dose,
    frequency: item.frequency,
    customFrequency: item.customFrequency ?? '',
    durationDays: item.durationDays,
    quantity: null,
    instructions: item.instructions ?? '',
    isControlledDrug: item.isControlledDrug,
    controlledSchedule: item.controlledSchedule ?? '',
    minIntervalHours,
    maxPer24Hours: most !== null && most !== allowed ? most : null,
  };
  return autoQuantity(line) === item.quantity ? line : { ...line, quantity: item.quantity > 0 ? item.quantity : null };
}

/** Editor values from a saved draft (an empty draft still gets one blank row to type into). */
export function toRxFormValues(saved: {
  items: readonly SavedItem[];
  advice: string | null;
  notes: string | null;
  refillsAllowed: number;
}): RxFormValues {
  return {
    lines: saved.items.length > 0 ? saved.items.map(fromSavedItem) : [emptyLine()],
    advice: saved.advice ?? '',
    notes: saved.notes ?? '',
    refillsAllowed: saved.refillsAllowed,
  };
}

export interface MedicineDefaults {
  drugItemId?: string | null;
  drugName: string;
  genericName?: string | null;
  strength?: string | null;
  dosageForm?: string | null;
  route?: string | null;
  dose?: string | null;
  frequency?: DoseFrequency | null;
  customFrequency?: string | null;
  durationDays?: number | null;
  instructions?: string | null;
  isControlledDrug?: boolean;
  controlledSchedule?: string | null;
}

/** A saved favourite medicine (FavouriteDto subset). */
export interface FavouriteMedicine {
  label: string;
  drugItemId: string | null;
  genericName: string | null;
  strength: string | null;
  dosageForm: string | null;
  route: string | null;
  dose: string | null;
  frequency: DoseFrequency | null;
  customFrequency: string | null;
  durationDays: number | null;
  instructions: string | null;
  isControlledDrug: boolean;
}

export function favouriteDefaults(f: FavouriteMedicine): MedicineDefaults {
  return {
    drugItemId: f.drugItemId,
    drugName: f.label,
    genericName: f.genericName,
    strength: f.strength,
    dosageForm: f.dosageForm,
    route: f.route,
    dose: f.dose,
    frequency: f.frequency,
    customFrequency: f.customFrequency,
    durationDays: f.durationDays,
    instructions: f.instructions,
    isControlledDrug: f.isControlledDrug,
  };
}

/** Favourite built from a prescription row ("save as favourite"). */
export function favouriteFromLine(line: RxLineValues): FavouriteMedicine {
  return {
    label: line.drugName.trim(),
    drugItemId: line.drugItemId,
    genericName: line.genericName.trim() || null,
    strength: line.strength.trim() || null,
    dosageForm: line.dosageForm.trim() || null,
    route: line.route.trim() || null,
    dose: line.dose.trim() || null,
    frequency: line.frequency,
    customFrequency: line.frequency === 'Custom' ? line.customFrequency.trim() || null : null,
    durationDays: line.durationDays,
    instructions: line.instructions.trim() || null,
    isControlledDrug: line.isControlledDrug,
  };
}

/** Fills a row from a favourite, template medicine or drug-master pick, keeping what the defaults do not define. */
export function applyDefaults(line: RxLineValues, defaults: MedicineDefaults): RxLineValues {
  return {
    ...line,
    drugItemId: defaults.drugItemId ?? null,
    drugName: defaults.drugName,
    genericName: defaults.genericName ?? '',
    strength: defaults.strength ?? '',
    dosageForm: defaults.dosageForm ?? line.dosageForm,
    // A favourite, a template or the drug master may not say: then the medicine's form does, or the doctor chooses.
    route: defaults.route || defaultRoute(defaults.dosageForm ?? line.dosageForm, defaults.drugName),
    dose: defaults.dose ?? line.dose,
    frequency: defaults.frequency ?? line.frequency,
    customFrequency: defaults.customFrequency ?? '',
    durationDays: defaults.durationDays ?? line.durationDays,
    quantity: null,
    instructions: defaults.instructions ?? line.instructions,
    isControlledDrug: defaults.isControlledDrug ?? false,
    controlledSchedule: defaults.isControlledDrug ? (defaults.controlledSchedule ?? 'H1') : '',
  };
}

/** Row from a medicine the patient is currently taking ("continue"); unknown frequency text is kept as custom. */
export function fromCurrentMedication(m: {
  drugName: string;
  genericName: string | null;
  strength: string | null;
  dose: string;
  frequency: string;
  durationDays: number;
}): RxLineValues {
  const known = (DOSE_FREQUENCIES as readonly string[]).includes(m.frequency) && m.frequency !== 'Custom';
  return applyDefaults(emptyLine(), {
    drugName: m.drugName,
    genericName: m.genericName,
    strength: m.strength,
    dose: m.dose,
    frequency: known ? (m.frequency as DoseFrequency) : 'Custom',
    customFrequency: known ? null : m.frequency,
    durationDays: m.durationDays,
  });
}

/** Row defaults from a drug-master pick: the server decides what is controlled (Schedule H1/X or NDPS) and its schedule. */
export function drugMasterDefaults(
  drug: Pick<
    PrescribableDrug,
    'id' | 'name' | 'genericName' | 'strength' | 'dosageForm' | 'isControlled' | 'controlledSchedule'
  >,
): MedicineDefaults {
  return {
    drugItemId: drug.id,
    drugName: drug.name,
    genericName: drug.genericName,
    strength: drug.strength,
    dosageForm: drug.dosageForm,
    route: defaultRoute(drug.dosageForm, drug.name),
    isControlledDrug: drug.isControlled,
    controlledSchedule: drug.controlledSchedule,
  };
}

export interface DrugFlag {
  kind: 'controlled' | 'coldChain';
  label: string;
}

/** How a drug-master medicine is shown in the picker. */
export interface DrugOptionView {
  /** Generic name, strength and form. */
  detail: string;
  /** "In stock: 120 TAB" or "Out of stock"; null when the facility has no pharmacy store (stock unknown). */
  stock: string | null;
  outOfStock: boolean;
  /** Written flags (never colour alone): the controlled-drug schedule and cold-chain storage. */
  flags: DrugFlag[];
}

export function drugOptionView(
  drug: Pick<
    PrescribableDrug,
    | 'genericName'
    | 'strength'
    | 'dosageForm'
    | 'isControlled'
    | 'controlledSchedule'
    | 'isColdChain'
    | 'baseUnit'
    | 'available'
  >,
): DrugOptionView {
  const flags: DrugFlag[] = [];
  if (drug.isControlled) {
    flags.push({ kind: 'controlled', label: `Schedule ${drug.controlledSchedule ?? 'H1'}` });
  }
  if (drug.isColdChain) {
    flags.push({ kind: 'coldChain', label: 'Cold chain' });
  }
  const available = drug.available ?? null;
  const outOfStock = available !== null && available <= 0;
  const stock =
    available === null ? null : outOfStock ? 'Out of stock' : `In stock: ${formatNumber(available)} ${drug.baseUnit}`;
  return {
    detail: [drug.genericName, drug.strength, drug.dosageForm].filter(Boolean).join(' · '),
    stock,
    outOfStock,
    flags,
  };
}

/** Row defaults from a speciality template's medicine. */
export function templateMedicineDefaults(m: {
  drugItemId: string | null;
  drugName: string;
  genericName: string | null;
  strength: string | null;
  dosageForm: string | null;
  route: string | null;
  dose: string;
  frequency: DoseFrequency;
  customFrequency: string | null;
  durationDays: number;
  instructions: string | null;
}): MedicineDefaults {
  return { ...m };
}

/** What a dosage form (or, without one, the medicine's name) says about how it is given; as the server's DosageForms. */
export type DosageFormKind = 'injection' | 'oral' | 'local' | 'unknown';

// "Injectable" too: a depot injection is often an "injectable suspension", which is not taken by mouth.
const INJECTION_FORM = /\b(inj(ection|ectable)?s?\b|inj\.|infusion|vials?\b|amp(o)?ules?\b)/i;
// Before oral: a nebuliser suspension is inhaled, an oral gel is put on the gums.
const LOCAL_FORM =
  /(inhal|nebuli[sz]|respule|rotacap|metered[- ]dose|\beye\b|ophthalm|\bear\b|\botic\b|nasal|suppositor|rectal|enema|pessar|vaginal|sublingual|cream|ointment|\bgel\b|lotion|jelly|dusting|\bpaint\b|patch|topical)/i;
const ORAL_FORM =
  /(tablet|\btabs?\b|capsule|\bcaps?\b|syrup|suspension|\boral\b|sachet|granule|elixir|lozenge|chewable)/i;
const INJECTION_ROUTES = new Set(['IV', 'IM', 'SC']);
// Routes an injection is not ordered by. Not inhaled, nebulised or nasal: adrenaline, acetylcysteine and colistin are
// nebulised from the injection, and midazolam put into the nose for a seizure.
const NON_INJECTION_ROUTES = new Set([
  'Oral',
  'Sublingual',
  'Nasogastric',
  'Rectal',
  'Topical',
  'Eye',
  'Ear',
  'Vaginal',
]);

export function dosageFormKind(dosageForm: string | null | undefined, drugName?: string | null): DosageFormKind {
  const text = dosageForm?.trim() || drugName?.trim() || '';
  if (!text) {
    return 'unknown';
  }
  if (INJECTION_FORM.test(text)) {
    return 'injection';
  }
  if (LOCAL_FORM.test(text)) {
    return 'local';
  }
  return ORAL_FORM.test(text) ? 'oral' : 'unknown';
}

/**
 * The route a medicine is given by when its form leaves no doubt: a tablet by mouth, a cream on the skin, an inhaler
 * inhaled, an IV infusion IV. None for an injection (IV, IM or SC is the doctor's choice) or a form that does not say
 * (a solution, drops).
 */
export function defaultRoute(dosageForm: string | null | undefined, drugName?: string | null): string {
  const text = dosageForm?.trim() || drugName?.trim() || '';
  switch (dosageFormKind(dosageForm, drugName)) {
    case 'injection':
      return /\b(iv|intravenous)\b|infusion/i.test(text) ? 'IV' : '';
    case 'oral':
      return 'Oral';
    case 'local':
      if (/inhal|nebuli[sz]|respule|rotacap|metered[- ]dose/i.test(text)) return 'Inhalation';
      if (/\beye\b|ophthalm/i.test(text)) return 'Eye';
      if (/\bear\b|\botic\b/i.test(text)) return 'Ear';
      if (/nasal/i.test(text)) return 'Nasal';
      if (/suppositor|rectal|enema/i.test(text)) return 'Rectal';
      if (/pessar|vaginal/i.test(text)) return 'Vaginal';
      if (/sublingual/i.test(text)) return 'Sublingual';
      return 'Topical';
    default:
      return '';
  }
}

/**
 * Why a medicine's route cannot be signed, or null: every medicine names its route, an injection is given by needle
 * (IV, IM, SC or Other; its solution may also be inhaled, nebulised or put into the nose), and a medicine taken by mouth
 * is not given IV, IM or SC. The server blocks the same.
 */
export function routeProblem(line: Pick<RxLineValues, 'drugName' | 'dosageForm' | 'route'>): string | null {
  if (!line.drugName.trim()) {
    return null;
  }
  const route = line.route.trim();
  const kind = dosageFormKind(line.dosageForm, line.drugName);
  if (!route) {
    return kind === 'injection'
      ? 'Choose how the injection is given: IV, IM or SC.'
      : 'Choose how the medicine is given.';
  }
  if (kind === 'injection' && NON_INJECTION_ROUTES.has(route)) {
    return `An injection is not given by the ${route.toLowerCase()} route.`;
  }
  if (kind === 'oral' && INJECTION_ROUTES.has(route)) {
    return `A medicine taken by mouth is not given ${route}.`;
  }
  return null;
}

/** Replaces the trailing blank row (if any) with new rows, so picking from favourites never leaves gaps. */
export function appendLines(lines: readonly RxLineValues[], added: readonly RxLineValues[]): RxLineValues[] {
  const kept = lines.filter((line, index) => !(index === lines.length - 1 && isBlankLine(line)));
  return [...kept, ...added];
}

/**
 * What a prescription calls a medicine, as the server prints it (IMC Regulations 2002, reg. 1.5): its generic name in
 * capitals with the strength ("PARACETAMOL 650 mg"), then the product the doctor chose with its form ("Dolo 650 ·
 * Tablet"), or the form alone when the product is named by its generic. A line with no generic name, signed before one
 * was asked for, keeps its product's name.
 */
export function medicineNames(line: {
  drugName: string;
  genericName: string | null;
  strength: string | null;
  dosageForm: string | null;
}): { name: string; detail: string | null } {
  const strength = line.strength?.trim() ? ` ${line.strength.trim()}` : '';
  const generic = line.genericName?.trim();
  if (!generic) {
    return { name: `${line.drugName}${strength}`, detail: null };
  }
  const product = namedByItsGeneric(line.drugName, generic) ? null : line.drugName.trim();
  const detail = [product, line.dosageForm?.trim()].filter(Boolean).join(' · ');
  return { name: `${generic.toUpperCase()}${strength}`, detail: detail || null };
}

/**
 * Whether a product is named by its generic: the shorter name's words begin the longer's, whatever their case
 * ("Paracetamol 650 mg Tablet" for paracetamol, "Metformin" for metformin hydrochloride), but a brand is not ("Pan" for
 * pantoprazole).
 */
export function namedByItsGeneric(product: string, generic: string): boolean {
  const words = (name: string) => name.trim().toLowerCase().split(/\s+/).filter(Boolean);
  const [a, b] = [words(product), words(generic)];
  const [shorter, longer] = a.length <= b.length ? [a, b] : [b, a];
  return shorter.length > 0 && shorter.every((word, i) => word === longer[i]);
}

/** Generic names that appear on more than one row (a quick duplicate-therapy hint before the server check). */
export function duplicateGenerics(lines: readonly RxLineValues[]): string[] {
  const seen = new Map<string, number>();
  for (const line of lines) {
    const generic = line.genericName.trim().toLowerCase();
    if (generic) {
      seen.set(generic, (seen.get(generic) ?? 0) + 1);
    }
  }
  return [...seen.entries()].filter(([, count]) => count > 1).map(([generic]) => generic);
}
