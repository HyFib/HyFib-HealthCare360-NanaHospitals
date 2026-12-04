/**
 * Result interpretation on the workstation, mirroring the server rules (ResultInterpreter, ReferenceRangeSelector,
 * DeltaCheck) so a technician sees H/L/critical flags and delta warnings while typing. The server recomputes
 * everything on save and its answer is what gets stored and printed; these functions only preview it.
 */
import type { Gender } from '@hc360/core';
import type { CriticalCallRequiredResult, LabResultType, ReferenceRangeDto, ResultFlag, ResultSheetLine } from './api';

export type FlagTone = 'normal' | 'low' | 'high' | 'abnormal' | 'critical';

export interface FlagDisplay {
  /** Printed code next to the value: H, L, HH, LL, A, C. Empty for normal results. */
  code: string;
  /**
   * The arrow shown before the code, as the printed report has it: ↑ for a high result (H, HH), ↓ for a low one (L, LL),
   * empty for the rest. The code and words always stay, so the meaning never rests on the arrow.
   */
  arrow: '↑' | '↓' | '';
  /** Words for screen readers and tooltips. */
  label: string;
  tone: FlagTone;
  critical: boolean;
}

/**
 * How a flag is shown: arrow + code + words + tone. Colour is never the only signal, nor is the arrow (the code and words
 * are always there).
 */
export function flagDisplay(flag: ResultFlag | null | undefined): FlagDisplay | null {
  switch (flag) {
    case 'Normal':
      return { code: '', arrow: '', label: 'Within the reference range', tone: 'normal', critical: false };
    case 'Low':
      return { code: 'L', arrow: '↓', label: 'Low', tone: 'low', critical: false };
    case 'High':
      return { code: 'H', arrow: '↑', label: 'High', tone: 'high', critical: false };
    case 'CriticalLow':
      return { code: 'LL', arrow: '↓', label: 'Critically low', tone: 'critical', critical: true };
    case 'CriticalHigh':
      return { code: 'HH', arrow: '↑', label: 'Critically high', tone: 'critical', critical: true };
    case 'Abnormal':
      return { code: 'A', arrow: '', label: 'Abnormal', tone: 'abnormal', critical: false };
    case 'Critical':
      return { code: 'C', arrow: '', label: 'Critical', tone: 'critical', critical: true };
    default:
      return null;
  }
}

/** The flag as it reads beside a value: "↑ H", "↓ LL", "A"; empty for a normal result. */
export function flagText(display: FlagDisplay | null): string {
  if (!display?.code) {
    return '';
  }
  return display.arrow ? `${display.arrow} ${display.code}` : display.code;
}

export function isCriticalFlag(flag: ResultFlag | null | undefined): boolean {
  return flag === 'CriticalLow' || flag === 'CriticalHigh' || flag === 'Critical';
}

export interface ParsedNumber {
  comparator: '<' | '<=' | '>' | '>=' | null;
  value: number;
}

/**
 * Parses a numeric result like the server (ResultInterpreter.TryParseNumeric): "12.5", "-2.5", "<0.01", "≥ 600", and
 * digits grouped by commas the Indian way ("1,20,000", "1,23,456.7") or the Western way ("120,000", "123,456.7"). A
 * comma anywhere else is not grouping: a decimal comma ("0,3", "3,5") or a slip ("12,34") is not a number, and neither is
 * a space between digits, so neither is ever read as 3 or 35. Both are tested against numericResults.json. Returns null
 * when the text is not a number.
 */
export function parseNumericResult(raw: string | null | undefined): ParsedNumber | null {
  if (!raw) {
    return null;
  }
  let text = raw.trim().replace(/≤/g, '<=').replace(/≥/g, '>=');
  let comparator: ParsedNumber['comparator'] = null;
  for (const candidate of ['<=', '>=', '<', '>'] as const) {
    if (text.startsWith(candidate)) {
      comparator = candidate;
      text = text.slice(candidate.length).trimStart();
      break;
    }
  }
  let sign = '';
  if (text.startsWith('-') || text.startsWith('+')) {
    sign = text.charAt(0);
    text = text.slice(1).trimStart();
  }
  const point = text.indexOf('.');
  const whole = point < 0 ? text : text.slice(0, point);
  const fraction = point < 0 ? '' : text.slice(point + 1);
  // Checked part by part, each in linear time, so a long string that is not a number fails fast.
  if ((whole === '' && fraction === '') || !/^\d*$/.test(fraction) || !isWholeNumber(whole)) {
    return null;
  }
  const value = Number(`${sign}${whole.replaceAll(',', '') || '0'}${fraction ? `.${fraction}` : ''}`);
  return Number.isFinite(value) ? { comparator, value } : null;
}

/**
 * The digits before the decimal point: none (".5"), plain digits, or digits grouped by commas the Indian way (one or two
 * digits, then groups of two, then a last group of three: 1,23,456) or the Western way (one to three digits, then groups
 * of three: 123,456). A grouped number does not start with 0: "0,300" is a decimal comma, not three hundred.
 */
function isWholeNumber(whole: string): boolean {
  if (!whole.includes(',')) {
    return /^\d*$/.test(whole);
  }
  const groups = whole.split(',');
  if (
    groups.some((group) => !/^\d+$/.test(group)) ||
    groups[0]!.startsWith('0') ||
    groups[groups.length - 1]!.length !== 3
  ) {
    return false;
  }
  const first = groups[0]!.length;
  const between = groups.slice(1, -1);
  const western = first <= 3 && between.every((group) => group.length === 3);
  const indian = first <= 2 && between.every((group) => group.length === 2);
  return western || indian;
}

function isSexSpecific(range: ReferenceRangeDto): boolean {
  return range.gender === 'Male' || range.gender === 'Female';
}

function applies(range: ReferenceRangeDto, gender: Gender, ageDays: number | null): boolean {
  if (isSexSpecific(range) && range.gender !== gender) {
    return false;
  }
  if (ageDays === null) {
    return range.ageFromDays === 0 && range.ageToDays === null;
  }
  return ageDays >= range.ageFromDays && (range.ageToDays === null || ageDays < range.ageToDays);
}

/**
 * The reference interval for a patient: a sex-specific interval beats a sex-neutral one, then the narrowest age band
 * wins. With an unknown age only all-age intervals apply.
 */
export function selectRange(
  ranges: readonly ReferenceRangeDto[],
  gender: Gender,
  ageDays: number | null,
): ReferenceRangeDto | null {
  const width = (r: ReferenceRangeDto) => (r.ageToDays ?? Number.MAX_SAFE_INTEGER) - r.ageFromDays;
  const candidates = ranges.filter((r) => applies(r, gender, ageDays));
  candidates.sort(
    (a, b) =>
      Number(isSexSpecific(b)) - Number(isSexSpecific(a)) || width(a) - width(b) || b.ageFromDays - a.ageFromDays,
  );
  return candidates[0] ?? null;
}

interface NumericLimits {
  low: number | null;
  high: number | null;
  criticalLow: number | null;
  criticalHigh: number | null;
}

function hasLimits(range: NumericLimits): boolean {
  return range.low !== null || range.high !== null || range.criticalLow !== null || range.criticalHigh !== null;
}

/** Numeric flag; limits are exclusive (a value equal to a limit is inside the interval). */
export function classifyNumeric(range: NumericLimits, parsed: ParsedNumber): ResultFlag | null {
  const { value, comparator } = parsed;
  if (comparator === '<' || comparator === '<=') {
    if (range.criticalLow !== null) {
      return 'CriticalLow';
    }
    if (range.low !== null) {
      return 'Low';
    }
    const ceiling = range.high ?? range.criticalHigh;
    return ceiling !== null && value <= ceiling ? 'Normal' : null;
  }
  if (comparator === '>' || comparator === '>=') {
    if (range.criticalHigh !== null) {
      return 'CriticalHigh';
    }
    if (range.high !== null) {
      return 'High';
    }
    const floor = range.low ?? range.criticalLow;
    return floor !== null && value >= floor ? 'Normal' : null;
  }
  if (range.criticalLow !== null && value < range.criticalLow) {
    return 'CriticalLow';
  }
  if (range.criticalHigh !== null && value > range.criticalHigh) {
    return 'CriticalHigh';
  }
  if (range.low !== null && value < range.low) {
    return 'Low';
  }
  if (range.high !== null && value > range.high) {
    return 'High';
  }
  return hasLimits(range) ? 'Normal' : null;
}

function includesIgnoreCase(list: readonly string[] | null | undefined, value: string): boolean {
  const wanted = value.trim().toLowerCase();
  return (list ?? []).some((item) => item.trim().toLowerCase() === wanted);
}

/** Answer-type results: critical answers first, then normal answers; anything else is abnormal. */
export function classifyText(range: ReferenceRangeDto | null, value: string): ResultFlag | null {
  if (!range) {
    return null;
  }
  if (includesIgnoreCase(range.criticalValues, value)) {
    return 'Critical';
  }
  if (!range.normalValues || range.normalValues.length === 0) {
    return null;
  }
  return includesIgnoreCase(range.normalValues, value) ? 'Normal' : 'Abnormal';
}

/** Cultures: an isolated organism is always abnormal; listed organisms (e.g. in a blood culture) are critical. */
export function classifyCulture(
  range: ReferenceRangeDto | null,
  value: string,
  organism: string | null | undefined,
): ResultFlag | null {
  const hasOrganism = Boolean(organism?.trim());
  if (range && hasOrganism && includesIgnoreCase(range.criticalValues, organism!)) {
    return 'Critical';
  }
  const flag = classifyText(range, value);
  return hasOrganism && (flag === null || flag === 'Normal') ? 'Abnormal' : flag;
}

/**
 * Fallback when the test's intervals cannot be loaded: reads "13.0 - 17.0", "Up to 40" or "3.5 and above" from the
 * printed reference text. Critical limits are not in the text, so only H/L can be previewed this way.
 */
export function limitsFromReferenceText(text: string | null | undefined): NumericLimits | null {
  const value = text?.trim();
  if (!value) {
    return null;
  }
  const number = String.raw`[-+]?\d[\d,]*(?:\.\d+)?|[-+]?\.\d+`;
  const between = new RegExp(`^(${number})\\s*(?:-|–|to)\\s*(${number})$`, 'i').exec(value);
  if (between?.[1] && between[2]) {
    return { low: toNumber(between[1]), high: toNumber(between[2]), criticalLow: null, criticalHigh: null };
  }
  const upTo = new RegExp(`^(?:up to|upto|<=?|≤|less than)\\s*(${number})$`, 'i').exec(value);
  if (upTo?.[1]) {
    return { low: null, high: toNumber(upTo[1]), criticalLow: null, criticalHigh: null };
  }
  const above = new RegExp(
    `^(?:(${number})\\s*(?:and above|or more|\\+)|(?:>=?|≥|more than)\\s*(${number}))$`,
    'i',
  ).exec(value);
  const bound = above?.[1] ?? above?.[2];
  if (bound) {
    return { low: toNumber(bound), high: null, criticalLow: null, criticalHigh: null };
  }
  return null;
}

function toNumber(text: string): number {
  return Number(text.replace(/,/g, ''));
}

export interface DeltaOutcome {
  percent: number | null;
  exceeded: boolean;
}

/**
 * Delta check against the patient's previous verified result: |current − previous| ÷ |previous| × 100, one decimal.
 * A change away from zero has no percentage but counts as exceeded; a threshold of zero disables the check.
 */
export function deltaCheck(
  current: number | null,
  previous: number | null | undefined,
  thresholdPercent: number,
): DeltaOutcome {
  if (current === null || previous === null || previous === undefined) {
    return { percent: null, exceeded: false };
  }
  const enabled = thresholdPercent > 0;
  const difference = Math.abs(current - previous);
  if (previous === 0) {
    return { percent: difference === 0 ? 0 : null, exceeded: enabled && difference !== 0 };
  }
  const percent = Math.round((difference / Math.abs(previous)) * 1000) / 10;
  return { percent, exceeded: enabled && percent > thresholdPercent };
}

/** Facility default when a test has no delta threshold of its own (setting lab.deltaCheckPercent). */
export const DEFAULT_DELTA_PERCENT = 50;

export interface LineEdit {
  value: string;
  remarks?: string;
  organism?: string;
  colonyCount?: string;
}

export interface LineInterpretation {
  flag: ResultFlag | null;
  /** 'server' once saved and unchanged; 'preview' while typing. */
  source: 'server' | 'preview';
  invalid: string | null;
  deltaPercent: number | null;
  deltaExceeded: boolean;
  /** The typed value differs from the saved one. */
  dirty: boolean;
}

export interface InterpretationContext {
  gender: Gender;
  ageDays: number | null;
  /** Intervals of the analyte when the test master could be loaded. */
  ranges?: readonly ReferenceRangeDto[] | null;
  deltaThresholdPercent?: number | null;
  options?: readonly string[];
}

function sameValue(a: string | null | undefined, b: string | null | undefined): boolean {
  return (a ?? '').trim() === (b ?? '').trim();
}

/** Flag, validity and delta for one result line, from the saved line and what is being typed. */
export function interpretLine(
  line: Pick<
    ResultSheetLine,
    | 'resultType'
    | 'value'
    | 'flag'
    | 'referenceText'
    | 'previousValue'
    | 'deltaPercent'
    | 'deltaExceeded'
    | 'organism'
    | 'options'
  >,
  edit: LineEdit | undefined,
  context: InterpretationContext,
): LineInterpretation {
  const dirty =
    edit !== undefined &&
    (!sameValue(edit.value, line.value) || (edit.organism !== undefined && !sameValue(edit.organism, line.organism)));
  if (!dirty) {
    return {
      flag: line.flag,
      source: 'server',
      invalid: null,
      deltaPercent: line.deltaPercent,
      deltaExceeded: line.deltaExceeded,
      dirty: false,
    };
  }

  const value = edit.value.trim();
  const base: LineInterpretation = {
    flag: null,
    source: 'preview',
    invalid: null,
    deltaPercent: null,
    deltaExceeded: false,
    dirty: true,
  };
  if (!value) {
    return base;
  }

  const range = context.ranges ? selectRange(context.ranges, context.gender, context.ageDays) : null;
  const type: LabResultType = line.resultType;
  if (type === 'Numeric') {
    const parsed = parseNumericResult(value);
    if (!parsed) {
      return {
        ...base,
        invalid: value.includes(',')
          ? 'Write decimals with a point (3.5, not 3,5), and commas only between groups of digits (1,20,000 or 120,000).'
          : 'Enter a number, for example 12.5, <0.01 or >600.',
      };
    }
    const limits: NumericLimits | null = range
      ? { low: range.low, high: range.high, criticalLow: range.criticalLow, criticalHigh: range.criticalHigh }
      : context.ranges
        ? null
        : limitsFromReferenceText(line.referenceText);
    const flag = limits ? classifyNumeric(limits, parsed) : null;
    const delta = parsed.comparator
      ? { percent: null, exceeded: false }
      : deltaCheck(parsed.value, line.previousValue, context.deltaThresholdPercent ?? DEFAULT_DELTA_PERCENT);
    return { ...base, flag, deltaPercent: delta.percent, deltaExceeded: delta.exceeded };
  }
  if (type === 'Options') {
    const options = context.options ?? line.options;
    if (options.length > 0 && !options.some((option) => option.toLowerCase() === value.toLowerCase())) {
      return { ...base, invalid: `Choose one of: ${options.join(', ')}.` };
    }
    return { ...base, flag: classifyText(range, value) };
  }
  if (type === 'Culture') {
    return { ...base, flag: classifyCulture(range, value, edit.organism ?? line.organism) };
  }
  return { ...base, flag: classifyText(range, value) };
}

/** Analyser abnormal flags: none, or N (normal), is nothing to look at (the server's AutoValidationPolicy). */
export function isBenignAnalyserFlag(flags: string | null | undefined): boolean {
  const value = flags?.trim() ?? '';
  return value === '' || value.toUpperCase() === 'N';
}

/** The analyser reported the result as final (F), or sent no status, as many ASTM analysers do. */
export function isFinalOnAnalyser(status: string | null | undefined): boolean {
  const value = status?.trim() ?? '';
  return value === '' || value.toUpperCase() === 'F';
}

const SUPERSCRIPTS = '⁰¹²³⁴⁵⁶⁷⁸⁹';

/** Spellings of one unit, after `unitKey` has read the notation alike (the server's AnalyserUnits.Aliases). */
const UNIT_ALIASES: Record<string, string> = {
  'K/UL': '10^3/UL',
  'THOU/UL': '10^3/UL',
  'THOUSAND/UL': '10^3/UL',
  'THOUSANDS/UL': '10^3/UL',
  '10^9/L': '10^3/UL',
  'M/UL': '10^6/UL',
  'MILL/UL': '10^6/UL',
  'MILLION/UL': '10^6/UL',
  'MILLIONS/UL': '10^6/UL',
  '10^12/L': '10^6/UL',
  'LAKH/UL': '10^5/UL',
  'LAKHS/UL': '10^5/UL',
  SEC: 'S',
  SECS: 'S',
  SECOND: 'S',
  SECONDS: 'S',
  'MM/H': 'MM/HR',
  'MM/1STHR': 'MM/HR',
  'MG%': 'MG/DL',
  'GM%': 'G/DL',
  'G%': 'G/DL',
  'GM/DL': 'G/DL',
  'IU/L': 'U/L',
  UM3: 'FL',
  'UM^3': 'FL',
};

/**
 * One spelling for every way of writing a unit, as the server reads it (AnalyserUnits.Canonical): no spaces, upper
 * case, the micro sign as u, powers of ten as 10^n (10³, 10*3, 10E3, x10^3, and HORIBA's 1E03), a cubic millimetre as a
 * microlitre, a cubic micrometre as a femtolitre.
 */
export function unitKey(unit: string | null | undefined): string {
  let text = '';
  let inExponent = false;
  for (const c of unit ?? '') {
    if (/\s/.test(c)) continue;
    const superscript = SUPERSCRIPTS.indexOf(c);
    if (superscript >= 0) {
      text += (inExponent ? '' : '^') + String(superscript);
      inExponent = true;
      continue;
    }
    inExponent = false;
    text += c === '\u00b5' || c === '\u03bc' ? 'u' : c === '\u00d7' ? 'x' : c;
  }
  let key = text.toUpperCase();
  if (key.startsWith('X10')) key = key.slice(1);
  if (key.startsWith('10*') || (key.startsWith('10E') && /^[0-9]$/.test(key.charAt(3)))) key = `10^${key.slice(3)}`;
  // HORIBA's analysers write 10³ as 1E03 ("1E03/mm3" for the white cells, "1E06/mm3" for the red).
  const power = /^1E([0-9]{1,2})(?![0-9])/.exec(key);
  if (power) key = `10^${Number(power[1])}${key.slice(power[0].length)}`;
  key = key.replaceAll('/CUMM', '/UL').replaceAll('/MM^3', '/UL').replaceAll('/MM3', '/UL');
  if (key.startsWith('CELLS/')) key = key.slice('CELLS'.length);
  return UNIT_ALIASES[key] ?? key;
}

/**
 * The analyser's unit is the test's, however it is spelt: "mg/dl" is "mg/dL", "10^3/uL" and "K/uL" are 10³/µL, "s" is
 * "seconds" (the server's AnalyserUnits rule; both are tested against lab/unitSpellings.json). An analyser that sent
 * no unit has nothing to compare.
 */
export function isSameUnit(analyserUnit: string | null | undefined, testUnit: string | null | undefined): boolean {
  return !analyserUnit?.trim() || unitKey(analyserUnit) === unitKey(testUnit);
}

/**
 * How the call dialog names a result the server asks a call for: the value now, and, when the doctor was last told
 * another value, that this call corrects it (a value phoned and then changed is phoned again before it is verified).
 */
export function requiredCallLabel(result: CriticalCallRequiredResult): string {
  const now = `${result.testName}: ${result.value}${result.flag ? ` (${flagDisplay(result.flag)?.label.toLowerCase() ?? result.flag})` : ''}`;
  return result.told ? `${now}. The doctor was told ${result.told}: tell them the value as it is now.` : now;
}

type ReviewedLine = Pick<
  ResultSheetLine,
  | 'resultType'
  | 'status'
  | 'autoValidated'
  | 'hasCriticalCall'
  | 'remarks'
  | 'unit'
  | 'instrumentUnit'
  | 'instrumentFlags'
  | 'instrumentStatus'
  | 'instrumentComment'
  | 'tubeNumberNotice'
  | 'assignedFromUnmatched'
  | 'calculatedFromAssigned'
  | 'told'
>;

/** Why a result for a tube whose number may have been mistyped is never ready for bulk verification. */
export const TUBE_NUMBER_HINT =
  "Tube number may be mistyped: check the patient's name on the analyser against the tube's label";

/**
 * Why a result whose test a lab user gave an analyser's result from the unmatched results is never ready for bulk
 * verification: a person chose the tube, perhaps over the analyser's word that it was another patient's (the reasons say
 * which). That doubt stays when a value is entered again.
 */
export const ASSIGNED_BY_HAND_HINT =
  'An analyser result was put on this test by hand from the unmatched results: read why before verifying';

/** Why a value HC360 calculated from a result put on its test by hand is never ready for bulk verification either. */
export const CALCULATED_FROM_ASSIGNED_HINT =
  'Calculated from a result put on its test by hand from the unmatched results: read why on that result before verifying';

/**
 * Why a pathologist should look at a result before verifying it (the same facts that stop auto-validation, the
 * analyser's own flags, status, unit and comment included). An empty list means the result is in range with nothing
 * unusual, so it can be verified in bulk.
 */
export function reviewHints(
  line: ReviewedLine,
  interpretation: Pick<LineInterpretation, 'flag' | 'deltaExceeded' | 'invalid'>,
): string[] {
  const hints: string[] = [];
  if (line.tubeNumberNotice) {
    hints.push(TUBE_NUMBER_HINT);
  }
  if (line.assignedFromUnmatched) {
    hints.push(ASSIGNED_BY_HAND_HINT);
  }
  if (line.calculatedFromAssigned) {
    hints.push(CALCULATED_FROM_ASSIGNED_HINT);
  }
  if (interpretation.invalid) {
    hints.push(interpretation.invalid);
  }
  if (isCriticalFlag(interpretation.flag)) {
    hints.push(
      line.hasCriticalCall ? 'Critical value (call documented)' : 'Critical value: document the call to the doctor',
    );
  } else if (interpretation.flag && interpretation.flag !== 'Normal') {
    hints.push(`Flagged ${flagDisplay(interpretation.flag)?.label.toLowerCase() ?? interpretation.flag}`);
  } else if (interpretation.flag === null && line.resultType === 'Numeric') {
    hints.push('No reference range applies to this patient');
  }
  if (line.told) {
    // Phoned at another value and entered again since: the doctor may have acted on it (the server asks for the call).
    hints.push(`The doctor was told ${line.told}: document the call that corrects it`);
  }
  if (interpretation.deltaExceeded) {
    hints.push('Large change from the previous result');
  }
  if (line.resultType === 'Culture') {
    hints.push('Culture: review organism and sensitivity');
  }
  if (line.remarks) {
    hints.push('Has remarks');
  }
  if (!isBenignAnalyserFlag(line.instrumentFlags)) {
    hints.push(`Analyser flag ${line.instrumentFlags!.trim()}`);
  }
  if (!isFinalOnAnalyser(line.instrumentStatus)) {
    hints.push(`Not final on the analyser (status ${line.instrumentStatus!.trim()})`);
  }
  if (!isSameUnit(line.instrumentUnit, line.unit)) {
    hints.push(`Analyser sent ${line.instrumentUnit!.trim()}, the test is in ${line.unit?.trim() || 'no unit'}`);
  }
  if (line.instrumentComment) {
    hints.push('Analyser comment');
  }
  return hints;
}

/** True when an entered result may be verified together with others without an individual look. */
export function isReadyForBulkVerify(
  line: ReviewedLine,
  interpretation: Pick<LineInterpretation, 'flag' | 'deltaExceeded' | 'invalid' | 'dirty'>,
): boolean {
  return (
    line.status === 'Entered' &&
    !interpretation.dirty &&
    reviewHints(line, interpretation).length === 0 &&
    interpretation.flag === 'Normal'
  );
}

/** "+12.5 %" / "−40 %" with the direction of the change, for the previous-result column. */
export function formatDelta(
  current: number | null,
  previous: number | null | undefined,
  percent: number | null,
): string | null {
  if (current === null || previous === null || previous === undefined) {
    return null;
  }
  const direction = current > previous ? '▲' : current < previous ? '▼' : '';
  if (percent === null) {
    return current === previous ? 'no change' : `${direction} from 0`;
  }
  return `${direction} ${percent.toLocaleString('en-IN', { maximumFractionDigits: 1 })}%`.trim();
}
