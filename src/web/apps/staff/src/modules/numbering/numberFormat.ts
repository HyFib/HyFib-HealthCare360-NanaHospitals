import { HOSPITAL_TIME_ZONE } from '@hc360/core';
import { dammCheckDigit } from '@/lib/damm';
import type { NumberResetPolicy, NumberSeriesItem } from './api';

/**
 * Number formats as pure functions, mirroring the server (`Platform/Numbering/NumberFormat.cs` and
 * `NumberFormatRules.cs`) so the editor can show the next number and the problems while the administrator types. The
 * messages are the server's, word for word; the server checks again when the format is saved.
 */

export type FormatPartKind =
  'text' | 'facilityCode' | 'year' | 'shortYear' | 'month' | 'day' | 'sequence' | 'checkDigit' | 'unknown' | 'unclosed';

/** A piece of a format: fixed text, a part in braces, or something in braces a number cannot have. */
export interface FormatPart {
  kind: FormatPartKind;
  /** The characters as written; for a part in braces, with its braces. */
  text: string;
  /** For the running number, the digits it is padded to ({SEQ:6} → 6). */
  width?: number;
}

/** The longest format the database keeps. */
export const FORMAT_COLUMN_LENGTH = 64;
export const MAX_SEQUENCE_WIDTH = 12;
/** A running number is measured as at least this many digits: it grows past its padding over the years. */
export const ASSUMED_SEQUENCE_DIGITS = 8;

/** GST rules 46, 49 and 53: an invoice's, bill of supply's or note's serial number has at most 16 characters. */
export const GST_MAX_LENGTH = 16;

/** A GST document's running number, restarting at least yearly, is measured at its padding and at least this many digits. */
export const GST_ASSUMED_SEQUENCE_DIGITS = 6;
export const MAX_FACILITY_CODE_LENGTH = 6;

/** The parts the format buttons insert, with what they stand for. */
export const FORMAT_TOKENS: readonly { token: string; label: string; meaning: string }[] = [
  { token: '{FAC}', label: '{FAC}', meaning: 'Facility code' },
  { token: '{YYYY}', label: '{YYYY}', meaning: 'Year, 4 digits' },
  { token: '{YY}', label: '{YY}', meaning: 'Year, 2 digits' },
  { token: '{MM}', label: '{MM}', meaning: 'Month, 2 digits' },
  { token: '{DD}', label: '{DD}', meaning: 'Day of the month, 2 digits' },
  { token: '{SEQ:6}', label: '{SEQ:n}', meaning: 'Running number, padded with zeros to n digits' },
  { token: '{CHK}', label: '{CHK}', meaning: 'Check digit, worked out from the digits before it; it goes last' },
];

export const RESTART_LABELS: Record<NumberResetPolicy, string> = {
  Never: 'Never',
  Yearly: 'Every year',
  Monthly: 'Every month',
  Daily: 'Every day',
};

/** The choices of when numbers start again from 1. */
export const RESTART_OPTIONS: readonly { value: NumberResetPolicy; label: string }[] = [
  { value: 'Never', label: 'Never' },
  { value: 'Yearly', label: 'Every year, on 1 January' },
  { value: 'Monthly', label: 'Every month, on the 1st' },
  { value: 'Daily', label: 'Every day, at midnight' },
];

/** "starts again every year", "never starts again". */
export function restartSentence(policy: NumberResetPolicy): string {
  return policy === 'Never' ? 'never starts again' : `starts again ${RESTART_LABELS[policy].toLowerCase()}`;
}

const NAMED_PARTS: Record<string, FormatPartKind> = {
  FAC: 'facilityCode',
  YYYY: 'year',
  YY: 'shortYear',
  MM: 'month',
  DD: 'day',
  SEQ: 'sequence',
  CHK: 'checkDigit',
};

function classify(raw: string): FormatPart {
  const name = raw.slice(1, -1);
  const kind = NAMED_PARTS[name];
  if (kind) {
    return { kind, text: raw };
  }
  // {SEQ:n}: n is checked by the rules (1 to 12); anything but digits after the colon is not a part.
  const digits = name.startsWith('SEQ:') ? name.slice(4) : '';
  return digits.length > 0 && digits.length <= 9 && /^[0-9]+$/.test(digits)
    ? { kind: 'sequence', text: raw, width: Number(digits) }
    : { kind: 'unknown', text: raw };
}

/** Splits a format into fixed text and parts in braces. Never fails: what is wrong comes back as a part. */
export function parseFormat(format: string): FormatPart[] {
  const parts: FormatPart[] = [];
  let text = '';
  let index = 0;
  while (index < format.length) {
    if (format[index] !== '{') {
      text += format[index];
      index++;
      continue;
    }
    if (text) {
      parts.push({ kind: 'text', text });
      text = '';
    }
    const close = format.indexOf('}', index + 1);
    if (close < 0) {
      parts.push({ kind: 'unclosed', text: format.slice(index) });
      return parts;
    }
    parts.push(classify(format.slice(index, close + 1)));
    index = close + 1;
  }
  if (text) {
    parts.push({ kind: 'text', text });
  }
  return parts;
}

/** A calendar date in the hospital's time zone (India Standard Time), as numbers are dated. */
export interface HospitalDate {
  year: number;
  month: number;
  day: number;
}

const isoDate = new Intl.DateTimeFormat('en-CA', {
  timeZone: HOSPITAL_TIME_ZONE,
  year: 'numeric',
  month: '2-digit',
  day: '2-digit',
});

export function hospitalDate(now: Date = new Date()): HospitalDate {
  const [year = 1970, month = 1, day = 1] = isoDate.format(now).split('-').map(Number);
  return { year, month, day };
}

/** "yyyy-MM-dd", as `formatDateOnly` takes it. */
export function toIsoDate(date: HospitalDate): string {
  return `${date.year}-${String(date.month).padStart(2, '0')}-${String(date.day).padStart(2, '0')}`;
}

/** The day numbers start again from 1, after `today`; null when they never do. */
export function nextRestart(policy: NumberResetPolicy, today: HospitalDate): HospitalDate | null {
  switch (policy) {
    case 'Yearly':
      return { year: today.year + 1, month: 1, day: 1 };
    case 'Monthly':
      return today.month === 12
        ? { year: today.year + 1, month: 1, day: 1 }
        : { ...today, month: today.month + 1, day: 1 };
    case 'Daily': {
      const next = new Date(Date.UTC(today.year, today.month - 1, today.day + 1));
      return { year: next.getUTCFullYear(), month: next.getUTCMonth() + 1, day: next.getUTCDate() };
    }
    default:
      return null;
  }
}

const two = (value: number) => String(value % 100).padStart(2, '0');

/**
 * The number `format` makes for running number `value`. Anything the format may not contain is written as it is. A
 * check digit ({CHK}) is worked out from the digits written before it.
 */
export function renderNumber(format: string, value: number, facilityCode: string | null, date: HospitalDate): string {
  let number = '';
  for (const part of parseFormat(format)) {
    switch (part.kind) {
      case 'facilityCode':
        number += facilityCode ?? '';
        break;
      case 'year':
        number += String(date.year).padStart(4, '0');
        break;
      case 'shortYear':
        number += two(date.year);
        break;
      case 'month':
        number += two(date.month);
        break;
      case 'day':
        number += two(date.day);
        break;
      case 'sequence':
        // A width the rules refuse (saved before they existed) pads no further than they allow.
        number += String(value).padStart(Math.min(part.width ?? 0, MAX_SEQUENCE_WIDTH), '0');
        break;
      case 'checkDigit':
        number += dammCheckDigit(number);
        break;
      default:
        number += part.text;
    }
  }
  return number;
}

/** "a", "a and b", "a, b and c". */
function joinWords(words: readonly string[], conjunction: string): string {
  if (words.length <= 1) {
    return words[0] ?? '';
  }
  return `${words.slice(0, -1).join(', ')} ${conjunction} ${words[words.length - 1]}`;
}

const isFixedTextCharacter = (c: string) => /^[A-Z0-9/-]$/.test(c);

/** "small letters, spaces and ".": the characters in the order first seen, described for a reader. */
function describeCharacters(characters: readonly string[]): string {
  const words: string[] = [];
  for (const c of characters) {
    const word = /^[a-z]$/.test(c) ? 'small letters' : /^\s$/.test(c) ? 'spaces' : `"${c}"`;
    if (!words.includes(word)) {
      words.push(word);
    }
  }
  return joinWords(words, 'and');
}

/** What is wrong with how a format is written, most important first (empty when it is well formed). */
export function formatProblems(format: string | null | undefined): string[] {
  if (!format || !format.trim()) {
    return ['Enter a format, for example {FAC}{YY}{SEQ:6}.'];
  }
  const problems: string[] = [];
  if (format.length > FORMAT_COLUMN_LENGTH) {
    problems.push(`Use at most ${FORMAT_COLUMN_LENGTH} characters.`);
  }
  const parts = parseFormat(format);
  if (parts.some((p) => p.kind === 'unclosed')) {
    problems.push('A { has no closing }. Parts in braces look like {YY} or {SEQ:6}.');
  }
  const unknown = [...new Set(parts.filter((p) => p.kind === 'unknown').map((p) => p.text))];
  if (unknown.length > 0) {
    problems.push(
      `${joinWords(unknown, 'and')} ${unknown.length === 1 ? 'is not a part' : 'are not parts'} a number can have. ` +
        'Use {FAC}, {YYYY}, {YY}, {MM}, {DD}, {SEQ:n} and {CHK}.',
    );
  }
  const notAllowed = parts
    .filter((p) => p.kind === 'text')
    .flatMap((p) => [...p.text])
    .filter((c) => !isFixedTextCharacter(c));
  if (notAllowed.length > 0) {
    problems.push(
      `Outside the braces use only capital letters A to Z, digits, - and /. Not allowed: ${describeCharacters(notAllowed)}.`,
    );
  }
  const sequences = parts.filter((p) => p.kind === 'sequence');
  if (sequences.length === 0) {
    problems.push('Add {SEQ} or {SEQ:n} for the running number.');
  } else if (sequences.length > 1) {
    problems.push('Use the running number {SEQ} only once.');
  }
  if (sequences.some((s) => s.width !== undefined && (s.width < 1 || s.width > MAX_SEQUENCE_WIDTH))) {
    problems.push(`In {SEQ:n}, n is the number of digits and must be from 1 to ${MAX_SEQUENCE_WIDTH}.`);
  }
  // The check digit is worked out from the digits before it: once, and last, so the running number comes before it.
  const checks = parts.filter((p) => p.kind === 'checkDigit').length;
  if (checks > 1) {
    problems.push('Use the check digit {CHK} only once.');
  } else if (checks === 1 && parts[parts.length - 1]?.kind !== 'checkDigit') {
    problems.push('Put the check digit {CHK} at the end, after the running number: it checks every digit before it.');
  }
  return problems;
}

/** Why numbers that restart with `policy` cannot use `format` (the date of the period is missing); null when they can. */
export function resetProblem(format: string, policy: NumberResetPolicy): string | null {
  const kinds = new Set(parseFormat(format).map((p) => p.kind));
  const year = kinds.has('year') || kinds.has('shortYear');
  const month = kinds.has('month');
  const day = kinds.has('day');
  if (policy === 'Yearly' && !year) {
    return 'Numbers that start again every year must contain the year ({YY} or {YYYY}), or numbers from earlier years would be issued again.';
  }
  if (policy === 'Monthly' && !(year && month)) {
    return 'Numbers that start again every month must contain the year and the month ({YY} or {YYYY}, and {MM}), or earlier numbers would be issued again.';
  }
  if (policy === 'Daily' && !(year && month && day)) {
    return 'Numbers that start again every day must contain the year, the month and the day ({YY} or {YYYY}, {MM} and {DD}), or earlier numbers would be issued again.';
  }
  return null;
}

export interface NumberLength {
  facilityCode: number;
  date: number;
  runningNumber: number;
  /** 1 for a check digit ({CHK}). */
  checkDigit: number;
  fixedText: number;
  total: number;
}

/**
 * The longest number `format` can make: the facility code at `facilityCodeLength` letters, the date parts, the running
 * number at its padding or 8 digits, whichever is more, its check digit, and the fixed text.
 */
export function longestNumber(format: string, facilityCodeLength: number): NumberLength {
  let facilityCode = 0;
  let date = 0;
  let runningNumber = 0;
  let checkDigit = 0;
  let fixedText = 0;
  for (const part of parseFormat(format)) {
    switch (part.kind) {
      case 'facilityCode':
        facilityCode += facilityCodeLength;
        break;
      case 'year':
        date += 4;
        break;
      case 'shortYear':
      case 'month':
      case 'day':
        date += 2;
        break;
      case 'sequence':
        runningNumber += Math.max(part.width ?? 0, ASSUMED_SEQUENCE_DIGITS);
        break;
      case 'checkDigit':
        checkDigit += 1;
        break;
      default:
        fixedText += part.text.length;
    }
  }
  return {
    facilityCode,
    date,
    runningNumber,
    checkDigit,
    fixedText,
    total: facilityCode + date + runningNumber + checkDigit + fixedText,
  };
}

/**
 * The running number issued after `lastNumber`: the one after it, or the series' first number when the counter is
 * below that (the server's NumberFormat.NextNumber).
 */
export function nextNumber(lastNumber: number, firstNumber = 1): number {
  return Math.max(lastNumber + 1, firstNumber, 1);
}

/**
 * The largest next number `format` allows: as many digits as the running number is measured with, or for a locked
 * series its padding, so its numbers keep their shape. Null when the format has no single, valid running number.
 */
export function largestStartAt(isLocked: boolean, format: string): number | null {
  const [sequence, ...more] = parseFormat(format).filter((p) => p.kind === 'sequence');
  if (!sequence || more.length > 0) {
    return null;
  }
  const width = sequence.width;
  if (width !== undefined && (width < 1 || width > MAX_SEQUENCE_WIDTH)) {
    return null;
  }
  const digits = isLocked ? (width ?? ASSUMED_SEQUENCE_DIGITS) : Math.max(width ?? 0, ASSUMED_SEQUENCE_DIGITS);
  return 10 ** digits - 1;
}

/**
 * Another series' format now, whether that is the series' own default, and the facility code its numbers carry for
 * {FAC} (missing when unknown).
 */
export interface OtherFormat {
  name: string;
  format: string;
  isDefault: boolean;
  facilityCode?: string | null;
}

/** What the administrator asks to change in one series, and what the rules need to know about the hospital. */
export interface FormatChange {
  name: string;
  perFacility: boolean;
  /** Why the format must carry {FAC} whatever the number of facilities (the server's words); null or absent otherwise. */
  facilityCodeReason?: string | null;
  isLocked: boolean;
  maxLength: number;
  /** A GST invoice or note series (rule 46: at most 16 characters, not starting with 0). */
  gstDocument?: boolean;
  defaultFormat: string;
  format: string;
  resetPolicy: NumberResetPolicy;
  startAt: number | null;
  currentFormat: string;
  currentResetPolicy: NumberResetPolicy;
  lastNumber: number;
  /** The lowest running number the series issues (1 when absent); the next number cannot be below it. */
  firstNumber?: number;
  facilityCount: number;
  longestFacilityCode: number;
  otherFormats: readonly OtherFormat[];
  /** The facility code this series' numbers carry for {FAC}: the facility's, or the main one's for a shared series. */
  facilityCode?: string | null;
}

export type FormatField = 'format' | 'resetPolicy' | 'startAt';

export type FormatErrors = Partial<Record<FormatField, string[]>>;

function tooLong(change: FormatChange, parts: FormatPart[], length: NumberLength): string {
  const pieces: string[] = [];
  if (length.facilityCode > 0) {
    pieces.push(`facility code ${length.facilityCode}`);
  }
  if (length.date > 0) {
    pieces.push(`date ${length.date}`);
  }
  pieces.push(`running number ${length.runningNumber}`);
  if (length.checkDigit > 0) {
    pieces.push(`check digit ${length.checkDigit}`);
  }
  if (length.fixedText > 0) {
    pieces.push(`fixed text ${length.fixedText}`);
  }
  const fixes: string[] = [];
  if (length.fixedText > 0) {
    fixes.push('shorten the fixed text');
  }
  if (parts.some((p) => p.kind === 'year')) {
    fixes.push('use {YY} instead of {YYYY}');
  }
  if (parts.some((p) => p.kind === 'sequence' && (p.width ?? 0) > ASSUMED_SEQUENCE_DIGITS)) {
    fixes.push('use fewer digits in {SEQ:n}');
  }
  if (!change.perFacility && length.facilityCode > 0) {
    fixes.push('leave out {FAC}');
  }
  const joined = joinWords(fixes, 'or');
  const fix = fixes.length === 0 ? 'Leave out a part.' : `${joined.charAt(0).toUpperCase()}${joined.slice(1)}.`;
  return `Numbers in this format can be up to ${length.total} characters long (${pieces.join(', ')}), and only ${change.maxLength} fit. ${fix}`;
}

const PERIOD_WORDS: Record<NumberResetPolicy, string> = {
  Never: '',
  Yearly: ' this year',
  Monthly: ' this month',
  Daily: ' today',
};

/**
 * The other series a changed format must differ from: those of this facility and the shared ones (the list's), with
 * the facility code each one's numbers carry. The server also checks the other facilities' formats when saving.
 */
export function otherFormats(series: readonly NumberSeriesItem[], key: string): OtherFormat[] {
  return series
    .filter((s) => s.key !== key)
    .map((s) => ({
      name: s.name,
      format: s.format,
      isDefault: s.format === s.defaultFormat,
      facilityCode: s.facilityCode,
    }));
}

const FACILITY_CODE_NEEDED =
  'Add {FAC}. Each facility counts its own numbers, so without the facility code two facilities would issue the same numbers.';

/**
 * True when the facility code is missing although two facilities count these numbers separately, or the series must
 * always carry it.
 */
function needsFacilityCode(change: FormatChange, parts: FormatPart[]): boolean {
  return (
    (Boolean(change.facilityCodeReason) || (change.perFacility && change.facilityCount > 1)) &&
    !parts.some((p) => p.kind === 'facilityCode')
  );
}

/** What the screen says when {FAC} is missing: the series' own reason, or the general one. */
function facilityCodeNeeded(change: FormatChange): string {
  return change.facilityCodeReason ? `Add {FAC}. ${change.facilityCodeReason}` : FACILITY_CODE_NEEDED;
}

/**
 * What stops `format` from numbering a GST document: numbers longer than 16 characters (GST rule 46) with the longest
 * facility code in use, and numbers that can start with 0, which the e-invoice portal refuses. The server's words.
 */
export function gstProblems(format: string, policy: NumberResetPolicy, facilityCodeLength: number): string[] {
  const problems: string[] = [];
  const parts = parseFormat(format);
  const base = longestNumber(format, facilityCodeLength);
  const width = Math.max(0, ...parts.filter((p) => p.kind === 'sequence').map((p) => p.width ?? 0));
  const runningNumber =
    policy === 'Never' ? Math.max(width, ASSUMED_SEQUENCE_DIGITS) : Math.max(width, GST_ASSUMED_SEQUENCE_DIGITS);
  const total = base.facilityCode + base.date + runningNumber + base.checkDigit + base.fixedText;
  if (total > GST_MAX_LENGTH) {
    const pieces: string[] = [];
    if (base.facilityCode > 0) pieces.push(`facility code ${base.facilityCode}`);
    if (base.date > 0) pieces.push(`date ${base.date}`);
    pieces.push(
      policy === 'Never'
        ? `running number ${runningNumber}, since it never starts again`
        : `running number ${runningNumber}`,
    );
    if (base.checkDigit > 0) pieces.push(`check digit ${base.checkDigit}`);
    if (base.fixedText > 0) pieces.push(`fixed text ${base.fixedText}`);
    problems.push(
      `GST rule 46 allows at most ${GST_MAX_LENGTH} characters in an invoice or note number; numbers in this format can reach ${total} ` +
        `(${pieces.join(', ')}). Shorten the fixed text, use {YY} instead of {YYYY}, or use fewer digits in {SEQ:n}` +
        (policy === 'Never' ? ', and start again every year.' : '.'),
    );
  }
  const first = parts[0];
  if (
    first &&
    (first.kind === 'sequence' ||
      first.kind === 'month' ||
      first.kind === 'day' ||
      (first.kind === 'text' && first.text.startsWith('0')))
  ) {
    problems.push(
      'The e-invoice portal refuses invoice and note numbers that start with 0. Start the format with a letter, {FAC} or the year.',
    );
  }
  return problems;
}

function gstProblemsOf(change: FormatChange): string[] {
  return change.gstDocument
    ? gstProblems(
        change.format,
        change.resetPolicy,
        Math.min(Math.max(change.longestFacilityCode, 0), MAX_FACILITY_CODE_LENGTH),
      )
    : [];
}

function lengthOf(change: FormatChange): NumberLength {
  return longestNumber(change.format, Math.min(Math.max(change.longestFacilityCode, 0), MAX_FACILITY_CODE_LENGTH));
}

/**
 * How the numbers of `format` read with every run of digits (the date parts, the running number, its check digit and
 * digits in the fixed text) taken as one place, "#": {FAC}OB{YY}{SEQ:7}, {FAC}OB{SEQ:9} and {FAC}OB26{SEQ} all read
 * "{FAC}OB#". Two formats that read alike can make the same number: once a running number outgrows its padding
 * ({SEQ:6} reaching 1000000 matches {SEQ:7}), in the year written into one of them, or as {SEQ} and {SEQ:1}. With
 * `facilityCode`, {FAC} reads as that code, so {FAC}AB{SEQ} and AB{FAC}{SEQ} both read "ABAB#" at facility AB; without
 * it, {FAC} stays as written.
 */
export function outline(format: string, facilityCode?: string | null): string {
  let result = '';
  const digits = () => {
    if (!result.endsWith('#')) {
      result += '#';
    }
  };
  const characters = (text: string) => {
    for (const c of text) {
      if (/^[0-9]$/.test(c)) {
        digits();
      } else {
        result += c;
      }
    }
  };
  for (const part of parseFormat(format)) {
    switch (part.kind) {
      case 'year':
      case 'shortYear':
      case 'month':
      case 'day':
      case 'sequence':
      case 'checkDigit':
        digits();
        break;
      case 'text':
        characters(part.text);
        break;
      case 'facilityCode':
        if (facilityCode != null) {
          characters(facilityCode);
        } else {
          result += part.text;
        }
        break;
      default:
        result += part.text;
    }
  }
  return result;
}

const hasFacilityCode = (format: string) => parseFormat(format).some((p) => p.kind === 'facilityCode');

/** A character of a number, or a run of digits: its fixed first and last digits, and how long it can be. */
type ShapePiece =
  | { character: string; run?: undefined }
  | { character?: undefined; run: { prefix: string; suffix: string; min: number; max: number } };

/** The characters and digit runs of the numbers a format makes, in order. */
function shape(format: string, facilityCode?: string | null): ShapePiece[] {
  const pieces: ShapePiece[] = [];
  let run: { digit: string | null; length: number; grows: boolean }[] = [];
  const endRun = () => {
    if (run.length === 0) {
      return;
    }
    const firstVarying = run.findIndex((e) => e.digit === null);
    const lastVarying = run.map((e) => e.digit === null).lastIndexOf(true);
    const digits = (from: number, to: number) =>
      run
        .slice(from, to)
        .map((e) => e.digit)
        .join('');
    const prefix = firstVarying < 0 ? digits(0, run.length) : digits(0, firstVarying);
    const suffix = lastVarying < 0 ? digits(0, run.length) : digits(lastVarying + 1, run.length);
    const length = run.reduce((sum, e) => sum + e.length, 0);
    pieces.push({ run: { prefix, suffix, min: length, max: run.some((e) => e.grows) ? Infinity : length } });
    run = [];
  };
  const characters = (text: string) => {
    for (const c of text) {
      if (/^[0-9]$/.test(c)) {
        run.push({ digit: c, length: 1, grows: false });
      } else {
        endRun();
        pieces.push({ character: c });
      }
    }
  };
  for (const part of parseFormat(format)) {
    switch (part.kind) {
      case 'year':
        run.push({ digit: null, length: 4, grows: false });
        break;
      case 'shortYear':
      case 'month':
      case 'day':
        run.push({ digit: null, length: 2, grows: false });
        break;
      case 'sequence':
        // A running number is at least its padding long (and at least one digit), and grows past it.
        run.push({ digit: null, length: Math.max(Math.min(part.width ?? 0, MAX_SEQUENCE_WIDTH), 1), grows: true });
        break;
      case 'checkDigit':
        run.push({ digit: null, length: 1, grows: false });
        break;
      case 'facilityCode':
        characters(facilityCode ?? part.text);
        break;
      default:
        characters(part.text);
    }
  }
  endRun();
  return pieces;
}

/**
 * Whether `format` and `other` can make the same number, with the facility codes in place of {FAC} (as written where a
 * code is missing). A number is characters (letters, -, / and the facility code's) and runs of digits. Two numbers can
 * only be equal when their characters are the same in the same places, as `outline` shows, and each pair of digit runs
 * can come out the same: lengths that can meet, and the same fixed digits where both start or end with some. So {SEQ:6}
 * and {SEQ:7}, or {YY}{SEQ} and 26{SEQ}, can make the same number, while B1{SEQ} and B2{SEQ}, or {FAC}OB{SEQ} at
 * facilities NH1 and NH2, never can. Dates are taken as any digits and running numbers as growing without end, so
 * formats that might meet are never missed.
 */
export function canMakeSameNumbers(
  format: string,
  facilityCode: string | null | undefined,
  other: string,
  otherFacilityCode: string | null | undefined,
): boolean {
  const a = shape(format, facilityCode);
  const b = shape(other, otherFacilityCode);
  return (
    a.length === b.length &&
    a.every((piece, i) => {
      const otherPiece = b[i];
      if (!otherPiece) {
        return false;
      }
      if (!piece.run || !otherPiece.run) {
        return !piece.run && !otherPiece.run && piece.character === otherPiece.character;
      }
      const [x, y] = [piece.run, otherPiece.run];
      return (
        Math.max(x.min, y.min) <= Math.min(x.max, y.max) &&
        (x.prefix.startsWith(y.prefix) || y.prefix.startsWith(x.prefix)) &&
        (x.suffix.endsWith(y.suffix) || y.suffix.endsWith(x.suffix))
      );
    })
  );
}

/**
 * Whether two formats can make the same numbers: with their facility codes in place of {FAC}, or as written when a
 * code they need is unknown.
 */
function alike(format: string, code: string | null | undefined, other: string, otherCode: string | null | undefined) {
  const known = (code != null || !hasFacilityCode(format)) && (otherCode != null || !hasFacilityCode(other));
  return known ? canMakeSameNumbers(format, code, other, otherCode) : canMakeSameNumbers(format, null, other, null);
}

/**
 * The other series a changed format would be confused with: one whose numbers read alike, with the facility codes in
 * place of {FAC}. Two defaults that look alike were chosen that way (they are kept in different tables), so restoring
 * a default is always allowed.
 */
function sameFormatAs(change: FormatChange): OtherFormat | undefined {
  if (change.format === change.currentFormat) {
    return undefined;
  }
  return change.otherFormats.find(
    (other) =>
      alike(change.format, change.facilityCode, other.format, other.facilityCode) &&
      !(other.isDefault && change.format === change.defaultFormat),
  );
}

/** Why `other` can make the numbers the change would make, and what to do about it. */
function sameFormatMessage(other: OtherFormat, change: FormatChange): string {
  const fix = 'Change the letters, - or / so the two kinds of number can be told apart.';
  const withCode = [
    ...new Set(
      [
        { format: change.format, code: change.facilityCode },
        { format: other.format, code: other.facilityCode },
      ]
        .filter((f) => f.code != null && hasFacilityCode(f.format))
        .map((f) => f.code as string),
    ),
  ];
  // Alike as written, and not because of where a code is filled in: the plainer explanations apply.
  const codesAgree = withCode.length <= 1 && hasFacilityCode(change.format) === hasFacilityCode(other.format);
  if (codesAgree && other.format === change.format) {
    return `${other.name} already uses this format. Change the fixed text so the two kinds of number can be told apart.`;
  }
  if (codesAgree && canMakeSameNumbers(other.format, null, change.format, null)) {
    return `${other.name} uses ${other.format}, which can make the same numbers: the two differ only in digits, dates or the length of the running number. ${fix}`;
  }
  const codes = withCode.length === 1 ? `code ${withCode[0]}` : `codes ${joinWords(withCode, 'and')}`;
  return `${other.name} uses ${other.format}. With the facility ${codes} in place of {FAC}, the two can make the same numbers. ${fix}`;
}

/** Whether two formats have the same parts in the same order, the running number's padding aside. */
function paddingAlone(format: string, other: string): boolean {
  const parts = parseFormat(format);
  const otherParts = parseFormat(other);
  return (
    parts.length === otherParts.length &&
    parts.every((part, i) => {
      const otherPart = otherParts[i];
      return (
        otherPart !== undefined &&
        part.kind === otherPart.kind &&
        (part.kind === 'sequence' || part.text === otherPart.text)
      );
    })
  );
}

/**
 * Why a changed format can make numbers this series has issued already, in the server's words, or null. The numbers so
 * far keep the format they were made in ({FAC} in front of a stored format without it, for a series that must carry
 * it), and the count goes on from them, but a new format that can make the same numbers makes them again: OP bills
 * counted every year as {FAC}OB{YY}{SEQ:6}, changed to start again every month as {FAC}OB{YY}{MM}{SEQ:4}, make bill
 * 110001 of the year again on 1 November. Changing only the running number's padding never can, when the format in use
 * contains the date of its period.
 */
function issuedNumbersMessage(change: FormatChange): string | null {
  if (change.format === change.currentFormat) {
    return null;
  }
  const issued =
    change.facilityCodeReason && !hasFacilityCode(change.currentFormat)
      ? `{FAC}${change.currentFormat}`
      : change.currentFormat;
  if (
    (paddingAlone(issued, change.format) && resetProblem(issued, change.currentResetPolicy) === null) ||
    !alike(change.format, change.facilityCode, issued, change.facilityCode)
  ) {
    return null;
  }
  const fix = 'Change the letters, - or / so that new numbers can be told apart from those already issued.';
  return hasFacilityCode(issued) === hasFacilityCode(change.format) &&
    canMakeSameNumbers(issued, null, change.format, null)
    ? `This series has issued numbers in ${issued}, which can make the same numbers: the two differ only in digits, dates or the length of the running number. ${fix}`
    : `This series has issued numbers in ${issued}. With the facility code ${change.facilityCode} in place of {FAC}, the two can make the same numbers. ${fix}`;
}

/**
 * Everything that stops the change from being saved, by field (empty when it can be saved). The format is checked in
 * full when it or the reset changes; only the next number otherwise. A locked series' format cannot change at all.
 */
export function checkChange(change: FormatChange): FormatErrors {
  const errors: FormatErrors = {};
  const add = (field: FormatField, message: string) => {
    (errors[field] ??= []).push(message);
  };
  const formatChanged = change.format !== change.currentFormat;
  const resetChanged = change.resetPolicy !== change.currentResetPolicy;
  const syntax = formatProblems(change.format);
  syntax.forEach((problem) => add('format', problem));

  if (syntax.length === 0 && (formatChanged || resetChanged)) {
    const reset = resetProblem(change.format, change.resetPolicy);
    if (reset) {
      add('resetPolicy', reset);
    }
    const parts = parseFormat(change.format);
    if (needsFacilityCode(change, parts)) {
      add('format', facilityCodeNeeded(change));
    }
    const length = lengthOf(change);
    if (length.total > change.maxLength) {
      add('format', tooLong(change, parts, length));
    }
    gstProblemsOf(change).forEach((problem) => add('format', problem));
    const same = sameFormatAs(change);
    if (same) {
      add('format', sameFormatMessage(same, change));
    }
    const issued = issuedNumbersMessage(change);
    if (issued) {
      add('format', issued);
    }
  }

  if (change.startAt !== null) {
    const largest = syntax.length === 0 ? largestStartAt(change.isLocked, change.format) : null;
    const first = change.firstNumber ?? 1;
    if (first > 1 && change.startAt < first) {
      add(
        'startAt',
        `The next number must be ${first} or more, so that these numbers keep the shape other systems read.`,
      );
    } else if (change.startAt < 1) {
      add('startAt', 'Enter a number of 1 or more.');
    } else if (change.startAt <= change.lastNumber) {
      add(
        'startAt',
        `Number ${change.lastNumber} has already been issued${PERIOD_WORDS[change.currentResetPolicy]}. Enter a number above ${change.lastNumber}.`,
      );
    } else if (largest !== null && change.startAt > largest) {
      add(
        'startAt',
        change.isLocked
          ? `The next number can be at most ${largest}, so that these numbers keep the shape other systems read.`
          : `The next number can have at most ${String(largest).length} digits.`,
      );
    }
  }
  return errors;
}

export interface FormatCheck {
  ok: boolean;
  text: string;
}

const RESET_KEEPS_NUMBERS_UNIQUE: Partial<Record<NumberResetPolicy, string>> = {
  Yearly: 'Contains the year, so numbers stay unique when they start again each year.',
  Monthly: 'Contains the year and the month, so numbers stay unique when they start again each month.',
  Daily: 'Contains the date, so numbers stay unique when they start again each day.',
};

/**
 * The rules as a checklist for the editor, passed or not, in the server's words: what a well-formed format needs for
 * its reset, the facility code, its length, and a difference from the other formats.
 */
export function formatChecks(change: FormatChange): FormatCheck[] {
  const problems = formatProblems(change.format);
  if (problems.length > 0) {
    return problems.map((text) => ({ ok: false, text }));
  }
  const checks: FormatCheck[] = [];
  const parts = parseFormat(change.format);
  const reset = resetProblem(change.format, change.resetPolicy);
  const resetOk = RESET_KEEPS_NUMBERS_UNIQUE[change.resetPolicy];
  if (reset) {
    checks.push({ ok: false, text: reset });
  } else if (resetOk) {
    checks.push({ ok: true, text: resetOk });
  }
  if (change.facilityCodeReason || (change.perFacility && change.facilityCount > 1)) {
    checks.push(
      needsFacilityCode(change, parts)
        ? { ok: false, text: facilityCodeNeeded(change) }
        : { ok: true, text: 'Contains the facility code, so no two facilities issue the same number.' },
    );
  }
  const length = lengthOf(change);
  checks.push(
    length.total > change.maxLength
      ? { ok: false, text: tooLong(change, parts, length) }
      : {
          ok: true,
          text: `Numbers are at most ${length.total} characters long, and there is room for ${change.maxLength}.`,
        },
  );
  if (change.gstDocument) {
    const gst = gstProblemsOf(change);
    checks.push(
      ...(gst.length > 0
        ? gst.map((text) => ({ ok: false, text }))
        : [{ ok: true, text: `Invoice and note numbers stay within the ${GST_MAX_LENGTH} characters GST allows.` }]),
    );
  }
  const same = sameFormatAs(change);
  checks.push(
    same
      ? { ok: false, text: sameFormatMessage(same, change) }
      : { ok: true, text: 'Different from the other number formats.' },
  );
  if (change.format !== change.currentFormat) {
    const issued = issuedNumbersMessage(change);
    checks.push(
      issued ? { ok: false, text: issued } : { ok: true, text: 'Cannot make a number this series has already issued.' },
    );
  }
  return checks;
}

/** "123 this year", "None yet": how many numbers the series has issued in its current period. */
export function lastIssuedText(lastNumber: number, policy: NumberResetPolicy): string {
  const period = PERIOD_WORDS[policy].trim();
  if (lastNumber > 0) {
    return period ? `${lastNumber} ${period}` : `${lastNumber}`;
  }
  return period ? `None ${period}` : 'None yet';
}

/**
 * The format with `token` typed over the selection `start`–`end`, and what to select afterwards: the place after the
 * token, or for {SEQ:6} the 6, so typing a digit replaces it.
 */
export function insertToken(
  value: string,
  start: number,
  end: number,
  token: string,
): { value: string; selectionStart: number; selectionEnd: number } {
  const from = Math.max(0, Math.min(start, value.length));
  const to = Math.max(from, Math.min(end, value.length));
  const next = value.slice(0, from) + token + value.slice(to);
  const after = from + token.length;
  const digits = /^\{SEQ:(\d+)\}$/.exec(token)?.[1];
  return digits
    ? { value: next, selectionStart: after - 1 - digits.length, selectionEnd: after - 1 }
    : { value: next, selectionStart: after, selectionEnd: after };
}
