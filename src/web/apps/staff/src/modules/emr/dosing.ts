/**
 * Prescription dosing helpers (pure, unit-tested). They mirror the server's DoseCalculator so the doctor sees the
 * quantity to dispense and plain-language directions while typing; the server recomputes everything on save.
 */

/** Dosing frequency as written on Indian prescriptions (server enum `DoseFrequency`). */
export type DoseFrequency = 'OD' | 'BD' | 'TDS' | 'QID' | 'HS' | 'SOS' | 'STAT' | 'Custom' | 'Weekly';

export const DOSE_FREQUENCIES: readonly DoseFrequency[] = [
  'OD',
  'BD',
  'TDS',
  'QID',
  'HS',
  'SOS',
  'STAT',
  'Weekly',
  'Custom',
];

/** Plain-language meaning of each frequency (what the patient reads). */
export const frequencyMeaning: Record<DoseFrequency, string> = {
  OD: 'Once a day',
  BD: 'Twice a day',
  TDS: 'Three times a day',
  QID: 'Four times a day',
  HS: 'At bedtime',
  SOS: 'Only when required',
  STAT: 'Immediately, once',
  Weekly: 'Once a week',
  Custom: 'Custom',
};

/** "BD – twice a day": the abbreviation doctors type, with its meaning so nobody has to guess. */
export function frequencyOptionLabel(frequency: DoseFrequency): string {
  return frequency === 'Custom'
    ? 'Custom (e.g. 1-0-1, 8 hourly)'
    : `${frequency} – ${frequencyMeaning[frequency].toLowerCase()}`;
}

export const ROUTES = [
  'Oral',
  'IV',
  'IM',
  'SC',
  'Topical',
  'Inhalation',
  'Sublingual',
  'Rectal',
  'Nasal',
  'Eye',
  'Ear',
  'Vaginal',
  'Other',
] as const;

export const DOSAGE_FORMS = [
  'Tablet',
  'Capsule',
  'Syrup',
  'Suspension',
  'Drops',
  'Injection',
  'Infusion',
  'Ointment',
  'Cream',
  'Gel',
  'Inhaler',
  'Nebulisation',
  'Sachet',
  'Suppository',
  'Other',
] as const;

export const INSTRUCTION_PRESETS = [
  'After food',
  'Before food',
  'With food',
  'Empty stomach',
  'At bedtime',
  'Apply locally',
  'Dissolve in water',
] as const;

export const DURATION_PRESETS = [1, 3, 5, 7, 10, 14, 30] as const;

export type AmountUnit = 'mg' | 'count' | 'ml' | 'other';

export interface DoseAmount {
  value: number;
  unit: AmountUnit;
}

const EPSILON = 1e-9;

function replaceVulgarFractions(text: string): string {
  return text.replace(/1½/g, '1.5').replace(/½/g, '0.5').replace(/¼/g, '0.25').replace(/¾/g, '0.75');
}

const COUNT_UNITS = new Set([
  '',
  'tab',
  'tabs',
  'tablet',
  'tablets',
  'cap',
  'caps',
  'capsule',
  'capsules',
  'sachet',
  'sachets',
  'supp',
  'suppository',
  'suppositories',
  'lozenge',
  'lozenges',
  'no',
  'nos',
]);

/**
 * A dose's number: plain, grouped in thousands with commas (1,500,000) or with spaces (1 500; also the no-break and
 * narrow no-break spaces word processors put in), or in lakhs with commas (15,00,000), with decimals after a point; the
 * digits 0 to 9 only. As the server's DoseCalculator reads it.
 */
const NUMBER = String.raw`(?:[0-9]{1,3}(?:,[0-9]{3})+|[0-9]{1,2}(?:,[0-9]{2})+,[0-9]{3}|[0-9]{1,3}(?:[ \u00a0\u202f][0-9]{3})+|[0-9]+)(?:\.[0-9]+)?`;

/** A dose: its number, a denominator ("1/2"), its unit (every letter after the number, in any script) and the rest. */
const DOSE = new RegExp(String.raw`^(${NUMBER})(?:\s*\/\s*([0-9]+))?\s*([\p{L}\p{M}]+)?(.*)$`, 'su');

/**
 * What may not follow a dose's number, because it changes the amount the number says: another number (in any digits), a
 * rate or a dose by weight ("mg/kg", "mg per kg", "mg/day"), a sum or a product, or a fraction or multiple in words.
 */
const CHANGES_THE_AMOUNT = /[\p{Nd}/+×*]|\b(?:per|kg|half|quarter|thousand|lakhs?|lacs?|million|crores?)\b/u;

/** A digit other than 0 to 9 ("५००"): such a number is not read, nor are the digits around it alone ("1 ५०० mg"). */
const OTHER_DIGIT = /(?![0-9])\p{Nd}/u;

/** A number's digits and decimal point, without the commas and spaces that group its thousands. */
function withoutGroupSeparators(number: string): string {
  return number.replace(/[, \u00a0\u202f]/g, '');
}

/**
 * "1 tab" → 1 count, "500 mg" → 500 mg, "1,500 mg" → 1500 mg, "1 g" → 1000 mg, "½" → 0.5 count, "5 ml" → 5 ml, as the
 * server reads it: exactly or not at all (review medication-safety-1). Null when unreadable, or when the text goes on to
 * change the amount ("1 1/2 tab", "15 mg/kg"); a unit it does not know ("500 मिलीग्राम") is "other", not a count.
 */
export function parseDose(dose: string | null | undefined): DoseAmount | null {
  if (!dose || !dose.trim()) {
    return null;
  }
  const text = replaceVulgarFractions(dose.trim().toLowerCase());
  const match = DOSE.exec(text);
  if (!match || CHANGES_THE_AMOUNT.test((match[3] ?? '') + (match[4] ?? ''))) {
    return null;
  }
  let value = Number(withoutGroupSeparators(match[1]!));
  if (match[2] !== undefined) {
    const denominator = Number(match[2]);
    if (denominator === 0) {
      return null;
    }
    value /= denominator;
  }
  const unit = match[3] ?? '';
  switch (unit) {
    case 'mg':
      return { value, unit: 'mg' };
    case 'g':
    case 'gm':
    case 'gram':
    case 'grams':
      return { value: value * 1000, unit: 'mg' };
    case 'mcg':
    case 'µg':
    case 'μg':
    case 'microgram':
    case 'micrograms':
      return { value: value / 1000, unit: 'mg' };
    case 'ml':
      return { value, unit: 'ml' };
    default:
      return COUNT_UNITS.has(unit) ? { value, unit: 'count' } : { value, unit: 'other' };
  }
}

/** "1-0-1" → 2 doses a day, "2-0-2" → 4, "8 hourly" → 3, "alternate day" → 0.5. Null when unreadable. */
export function parseCustomFrequency(text: string | null | undefined): number | null {
  if (!text || !text.trim()) {
    return null;
  }
  const value = replaceVulgarFractions(text.trim().toLowerCase());
  if (OTHER_DIGIT.test(value)) {
    return null;
  }
  if (/^\s*(\d+(?:\.\d+)?)(\s*-\s*\d+(?:\.\d+)?){1,3}\s*$/.test(value)) {
    const total = value.split('-').reduce((sum, part) => sum + Number(part.trim()), 0);
    return total > 0 ? total : null;
  }
  const hourly = /(?:q\s*|every\s*)?(\d{1,2})\s*(?:st|nd|rd|th)?\s*(?:h|hr|hrs|hour|hours|hourly)\b/.exec(value);
  if (hourly) {
    const hours = Number(hourly[1]);
    if (hours >= 1 && hours <= 24) {
      return 24 / hours;
    }
  }
  if (value.includes('alternate') || value.includes('every other day')) {
    return 0.5;
  }
  if (value.includes('thrice weekly') || value.includes('three times a week')) {
    return 3 / 7;
  }
  if (value.includes('twice weekly') || value.includes('twice a week')) {
    return 2 / 7;
  }
  if (value.includes('week')) {
    return 1 / 7;
  }
  switch (value) {
    case 'once daily':
    case 'once a day':
    case 'daily':
      return 1;
    case 'twice daily':
    case 'twice a day':
      return 2;
    case 'thrice daily':
    case 'three times a day':
    case 'three times daily':
      return 3;
    case 'four times a day':
    case 'four times daily':
      return 4;
    default:
      return null;
  }
}

const WHEN_REQUIRED = new Set(['SOS', 'PRN', 'ASNEEDED', 'ASREQUIRED']);

/**
 * A medicine given only when required: SOS, or a custom frequency written for it ("PRN", "as needed", "as required"), as
 * the server reads it. Not "as directed": the doctor directs each dose.
 */
export function isWhenRequired(frequency: DoseFrequency, customFrequency?: string | null): boolean {
  if (frequency === 'SOS') {
    return true;
  }
  return frequency === 'Custom' && WHEN_REQUIRED.has((customFrequency ?? '').replace(/[\s._-]/g, '').toUpperCase());
}

/**
 * A medicine "as directed": a custom frequency of those words, as the server reads it. It names no interval, so an in-patient
 * line gives the least hours between doses or the most doses in 24 hours, as one given when required does, and the ward
 * keeps to them (SRS revision 2.7).
 */
export function isAsDirected(frequency: DoseFrequency, customFrequency?: string | null): boolean {
  return frequency === 'Custom' && (customFrequency ?? '').replace(/[\s._-]/g, '').toUpperCase() === 'ASDIRECTED';
}

/** A medicine given when required or as directed is kept to its limits: the least hours between doses, the most in 24 hours. */
export function hasDoseLimits(frequency: DoseFrequency, customFrequency?: string | null): boolean {
  return isWhenRequired(frequency, customFrequency) || isAsDirected(frequency, customFrequency);
}

/**
 * The text's letters and digits, upper-case, with no spaces, punctuation, accents or (in Hindi and Tamil) vowel signs, as
 * the server compacts it. Decomposed first, so a Hindi letter with a dot below compacts alike however it was typed.
 */
function compact(text: string): string {
  return text
    .normalize('NFD')
    .replace(/[^\p{L}\p{Nd}]/gu, '')
    .toUpperCase();
}

/**
 * The words of a medicine given only when required, compacted, as the server has them: in English ("as reqd"; "as
 * req" alone is AS_REQ, as ASREQ would also find "as requested"), and in Hindi and Tamil as the printed directions say SOS and as doctors write it ("need", "if
 * needed").
 */
/** "as req" or "as req." as words of their own: not "as requested". */
const AS_REQ = /\bas\W*req\b/i;

const WHEN_REQUIRED_WORDS = [
  'SOS',
  'PRN',
  'ASNEEDED',
  'ASREQUIRED',
  'ASREQD',
  'WHENNEEDED',
  'WHENREQUIRED',
  'WHENEVER',
  'IFNEEDED',
  'IFREQUIRED',
  'IFNECESSARY',
  'ASNECESSARY',
  'NEEDBASED',
  'ONDEMAND',
  ...['आवश्यकता', 'ज़रूरत', 'தேவைப்படும்போது', 'தேவைப்பட்டால்', 'தேவையானால்', 'தேவைக்கேற்ப'].map(compact),
];

/**
 * Whether free text names a medicine given only when required ("SOS 6 hourly", "Q6H PRN", "PRN for pain", "when
 * required", "आवश्यकता होने पर"), as the server reads it. Such text is refused as a frequency: the prescriber chooses SOS
 * and gives its limits.
 */
export function mentionsWhenRequired(text: string | null | undefined): boolean {
  const letters = compact(text ?? '');
  return (letters.length > 0 && WHEN_REQUIRED_WORDS.some((word) => letters.includes(word))) || AS_REQ.test(text ?? '');
}

/** The most doses a least time between doses allows in any 24 hours: 6 four-hourly, 5 five-hourly, 4 seven-hourly. */
export function mostDosesIn24Hours(minIntervalHours: number): number {
  return ceilSafe(24 / minIntervalHours);
}

/**
 * Administrations per day; null for unreadable custom text. A medicine given only when required counts at the most it may
 * be given in 24 hours: its own most, or what its least time between doses allows, whichever is fewer (null with neither).
 */
export function dosesPerDay(
  frequency: DoseFrequency,
  customFrequency?: string | null,
  explicitPerDay?: number | null,
  minIntervalHours?: number | null,
): number | null {
  if (hasDoseLimits(frequency, customFrequency)) {
    const most = explicitPerDay !== null && explicitPerDay !== undefined && explicitPerDay > 0 ? explicitPerDay : null;
    const byInterval =
      minIntervalHours !== null && minIntervalHours !== undefined && minIntervalHours > 0
        ? mostDosesIn24Hours(minIntervalHours)
        : null;
    return most !== null && byInterval !== null ? Math.min(most, byInterval) : (most ?? byInterval);
  }
  if (explicitPerDay !== null && explicitPerDay !== undefined && explicitPerDay > 0) {
    return explicitPerDay;
  }
  switch (frequency) {
    case 'OD':
    case 'HS':
    case 'STAT':
      return 1;
    case 'BD':
      return 2;
    case 'TDS':
      return 3;
    case 'QID':
      return 4;
    case 'Weekly':
      return 1 / 7;
    case 'Custom':
      return parseCustomFrequency(customFrequency);
    default:
      return null;
  }
}

function toMg(value: number, unit: string): number {
  if (unit === 'g' || unit === 'gm') {
    return value * 1000;
  }
  if (unit === 'mcg' || unit === 'µg' || unit === 'μg') {
    return value / 1000;
  }
  return value;
}

const MASS_UNITS = new Set(['mg', 'mcg', 'µg', 'μg', 'gm', 'g']);

/** A number of a strength and its unit: a mass, IU, a percentage, or any other word ("units"), which is not a mass. */
const STRENGTH_PART = /([0-9]+(?:\.[0-9]+)?)\s*((?:mg|mcg|µg|μg|gm|g|iu)(?![\p{L}\p{M}])|%|[\p{L}\p{M}]+)?/gu;

/**
 * Per-unit strengths in mg ("400 mg + 325 mg" → [400, 325]), as the server reads them. Empty for liquids, IU or
 * percentages, for a unit that is not a mass ("5000 units"), and for digits other than 0 to 9: none is read as mg.
 */
export function parseStrengthMg(strength: string | null | undefined): number[] {
  if (!strength || !strength.trim()) {
    return [];
  }
  const text = strength.toLowerCase();
  if (OTHER_DIGIT.test(text) || text.includes('ml')) {
    return [];
  }
  const parts = [...text.matchAll(STRENGTH_PART)].map((m) => ({
    value: Number(m[1]),
    unit: m[2] ?? null,
  }));
  if (parts.length === 0 || parts.some((p) => p.unit !== null && !MASS_UNITS.has(p.unit))) {
    return [];
  }
  return parts.map((part, index) => {
    const unit = part.unit ?? parts.slice(index + 1).find((p) => p.unit !== null)?.unit ?? 'mg';
    return toMg(part.value, unit);
  });
}

function ceilSafe(value: number): number {
  return Math.ceil(value - EPSILON);
}

function isMultipleOf(value: number, step: number): boolean {
  if (step <= 0) {
    return false;
  }
  const ratio = value / step;
  return Math.abs(ratio - Math.round(ratio)) < 1e-6;
}

/**
 * Units to dispense for solid forms (units per dose × doses a day × days, rounded up). Null when it cannot be
 * computed safely (liquids, SOS, unreadable dose) — the doctor then enters the quantity.
 */
export function quantityToDispense(
  dose: string,
  strength: string | null | undefined,
  frequency: DoseFrequency,
  customFrequency: string | null | undefined,
  explicitPerDay: number | null | undefined,
  durationDays: number,
): number | null {
  const amount = parseDose(dose);
  if (!amount || !(durationDays > 0)) {
    return null;
  }
  let unitsPerDose: number | null = null;
  if (amount.unit === 'count') {
    unitsPerDose = amount.value;
  } else if (amount.unit === 'mg') {
    const strengths = parseStrengthMg(strength);
    const unitMg = strengths.length === 1 ? strengths[0]! : 0;
    if (unitMg > 0 && isMultipleOf(amount.value, unitMg / 2)) {
      unitsPerDose = amount.value / unitMg;
    }
  }
  if (unitsPerDose === null || !(unitsPerDose > 0)) {
    return null;
  }
  if (frequency === 'STAT') {
    return ceilSafe(unitsPerDose);
  }
  if (frequency === 'Weekly' && (explicitPerDay === null || explicitPerDay === undefined || explicitPerDay <= 0)) {
    return ceilSafe(ceilSafe(durationDays / 7) * unitsPerDose);
  }
  const perDay = dosesPerDay(frequency, customFrequency, explicitPerDay);
  return perDay !== null && perDay > 0 ? ceilSafe(unitsPerDose * perDay * durationDays) : null;
}

/** "5 days", "1 day", "4 weeks" (whole weeks read better on long courses). */
export function durationText(days: number | null | undefined): string {
  if (days === null || days === undefined || !(days > 0)) {
    return '';
  }
  if (days >= 14 && days % 7 === 0) {
    const weeks = days / 7;
    return `${weeks} weeks`;
  }
  return days === 1 ? '1 day' : `${days} days`;
}

export interface DirectionsInput {
  dose: string;
  frequency: DoseFrequency;
  customFrequency?: string | null;
  durationDays?: number | null;
  route?: string | null;
  instructions?: string | null;
  /** For a medicine given only when required: the least hours between doses and the most doses in 24 hours. */
  minIntervalHours?: number | null;
  maxPer24Hours?: number | null;
}

/** "6 hours", "1 hour", "30 minutes", "1 hour 30 minutes". */
export function hoursText(hours: number): string {
  const minutes = Math.round(hours * 60);
  const [h, m] = [Math.floor(minutes / 60), minutes % 60];
  const whole = h === 1 ? '1 hour' : `${h} hours`;
  if (h === 0) {
    return `${m} minutes`;
  }
  return m === 0 ? whole : `${whole} ${m} minutes`;
}

/** One-line directions: "1 tab · twice a day (BD) · 5 days · after food". */
export function directionsText(line: DirectionsInput): string {
  const frequency =
    line.frequency === 'Custom'
      ? line.customFrequency?.trim() || 'as directed'
      : `${frequencyMeaning[line.frequency].toLowerCase()} (${line.frequency})`;
  const parts = [line.dose.trim(), frequency];
  if (hasDoseLimits(line.frequency, line.customFrequency)) {
    if (line.minIntervalHours) {
      parts.push(`at least ${hoursText(line.minIntervalHours)} apart`);
    }
    if (line.maxPer24Hours) {
      parts.push(`at most ${line.maxPer24Hours} in 24 hours`);
    }
  }
  if (line.frequency !== 'STAT') {
    const duration = durationText(line.durationDays);
    if (duration) {
      parts.push(duration);
    }
  }
  if (line.route && line.route !== 'Oral') {
    parts.push(line.route);
  }
  if (line.instructions?.trim()) {
    parts.push(line.instructions.trim().replace(/^./, (c) => c.toLowerCase()));
  }
  return parts.filter(Boolean).join(' · ');
}

/** Unit word for the quantity field ("tabs", "caps", "units"). */
export function quantityUnit(dosageForm: string | null | undefined, dose: string | null | undefined): string {
  const form = (dosageForm ?? '').toLowerCase();
  if (form.startsWith('tab')) {
    return 'tabs';
  }
  if (form.startsWith('cap')) {
    return 'caps';
  }
  if (form.startsWith('sachet')) {
    return 'sachets';
  }
  if (form.startsWith('supp')) {
    return 'suppositories';
  }
  if (['syrup', 'suspension', 'drops'].some((f) => form.startsWith(f))) {
    return 'bottles';
  }
  if (['ointment', 'cream', 'gel'].some((f) => form.startsWith(f))) {
    return 'tubes';
  }
  if (form.startsWith('inhaler')) {
    return 'inhalers';
  }
  if (form.startsWith('inj') || form.startsWith('infusion')) {
    return 'vials/ampoules';
  }
  const amount = parseDose(dose);
  return amount?.unit === 'count' ? 'units' : 'packs';
}

/** Schedule H1 / X, written the way the Drugs & Cosmetics Rules name them. */
export const CONTROLLED_SCHEDULES = ['H1', 'X'] as const;
export type ControlledSchedule = (typeof CONTROLLED_SCHEDULES)[number];
