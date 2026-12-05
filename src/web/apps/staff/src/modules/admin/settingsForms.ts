import type { SettingDto } from './api';
import type { IntegrationName } from './integrationsApi';

/**
 * Structured forms over the platform settings API (`/api/v1/admin/settings`, permission `admin.settings.manage`).
 *
 * * Non-secret settings are JSON (`integrations.sms` is one object, `ai.enabled` a plain value). The forms below
 *   mirror the server's settings records field by field; keys the form does not know are kept as they are.
 * * Secrets live in separate encrypted keys (`integrations.sms.secret`, `ai.anthropic.secret`) holding one JSON
 *   object. The server never returns them and says only whether the key has a value, so a secret key can only be
 *   replaced as a whole: the form shows "Set" / "Not set" and a Replace switch, never the values.
 * * Rows can apply to all facilities or to one facility (which overrides). Background work uses the global rows.
 *
 * Everything here is pure and unit-tested; `SettingsForm.tsx` renders it.
 */

export type FieldKind =
  'text' | 'url' | 'email' | 'number' | 'switch' | 'select' | 'textarea' | 'list' | 'map' | 'json';

export interface FieldCondition {
  /** Id of the controlling field (see `fieldId`). */
  field: string;
  values: readonly string[];
}

export interface SettingField {
  /** Setting key, e.g. "integrations.sms" or "ai.enabled". */
  key: string;
  /** Dotted path inside the key's JSON object; absent for a plain value. */
  path?: string;
  label: string;
  kind: FieldKind;
  hint?: string;
  placeholder?: string;
  /** Switches and selects: the server's default, shown when nothing is stored and not written unless changed. */
  defaultValue?: string | boolean;
  /** Numbers: the server's default (shown in the hint; empty means default). */
  defaultNumber?: number;
  options?: readonly { value: string; label: string }[];
  min?: number;
  max?: number;
  /** URLs: internet services must use https. */
  https?: boolean;
  /**
   * URLs that must use https: plain http is accepted too when it goes to the HC360 server itself (`localhost`), as the
   * server allows for AI services, where nothing crosses the network.
   */
  localHttp?: boolean;
  /** Lists: whole numbers. */
  numeric?: boolean;
  /** JSON: the expected shape. */
  shape?: 'array' | 'object';
  /** Keep spaces ("Bearer "). */
  keepSpaces?: boolean;
  maxLength?: number;
  pattern?: { regex: RegExp; message: string };
  /** Extra check of the parsed value. */
  check?: (value: unknown) => string | null;
  /** Shown only when another field has one of these values. */
  when?: FieldCondition;
  /** Required when another field has one of these values (with several conditions, when any of them holds). */
  requiredWhen?: FieldCondition | readonly FieldCondition[];
  /** Heading above this field. */
  group?: string;
}

export interface SecretField {
  /** Encrypted setting key, e.g. "integrations.sms.secret". */
  key: string;
  /** Property inside the secret's JSON object. */
  prop: string;
  label: string;
  hint?: string;
}

/** A warning the form shows below a field while it has one of some values, such as a provider's risks once chosen. */
export interface SettingsNotice {
  when: FieldCondition;
  title: string;
  text: string;
}

export interface SettingsSpec {
  id: string;
  title: string;
  intro: string;
  /** Prefix covering every key of the form, for `GET /api/v1/admin/settings?prefix=`. */
  prefix: string;
  fields: readonly SettingField[];
  secrets: readonly SecretField[];
  notices?: readonly SettingsNotice[];
  /** Stored for all facilities only (read without a facility on the server). */
  globalOnly?: boolean;
  /** Background sending (reminders, reports, the Tally day book) uses the settings for all facilities. */
  backgroundUsesGlobal?: boolean;
}

export type FormValue = string | number | boolean | null;
export type FormValues = Record<string, FormValue>;
export type Scope = 'global' | 'facility';
export type SecretStatus = 'set' | 'inherited' | 'not-set';
export type SettingRow = Pick<SettingDto, 'key' | 'facilityId' | 'value' | 'hasValue'>;

// ---------------------------------------------------------------------------------------------------- keys

/**
 * A setting name the server accepts (`PUT /api/v1/admin/settings/{key}`): 1 to 128 letters, digits, dots, dashes or
 * underscores, such as `ui.idleLockMinutes` or `pharmacy.discount.max_percent`.
 */
export function isValidSettingKey(key: string): boolean {
  return /^[A-Za-z0-9._-]{1,128}$/.test(key);
}

/** A feature switch: changed on Hospital setup > Features, which explains what each one turns off. */
export function isFeatureSettingKey(key: string): boolean {
  return key.startsWith('features.');
}

/**
 * What an administrator must know before changing a setting, shown as a warning beside it (null for most settings).
 * Unlocking with Windows Hello (`ui.biometricUnlock`, off unless true) is one: Windows Hello proves who owns the Windows
 * login, not who owns the HC360 account (SRS UX-11). Letting browsers administer (`security.administrationRequiresDesktop`
 * false) is the other: an administrator's password alone then opens administration anywhere (SRS SEC-08).
 */
export function settingWarning(key: string): string | null {
  switch (key) {
    case 'ui.biometricUnlock':
      return (
        'Turn this on only where every staff member signs in to Windows with their own account. Windows Hello answers ' +
        'for whoever owns the Windows login, not for the HC360 user: on a computer where staff share one Windows ' +
        "login, as at many nursing stations and counters, anyone who knows that login's Windows Hello PIN, or whose " +
        "finger or face is set up on it, could unlock a colleague's locked screen. For a facility with shared logins, " +
        'leave it off there (false for that facility).'
      );
    case 'security.administrationRequiresDesktop':
      return (
        'Set to false, administration opens in any browser on the hospital network that signs in as an administrator: ' +
        'a stolen or guessed administrator password is then enough, without one of the computers IT enrolled. ' +
        'Leave it on unless no computer can run HC360 Desktop.'
      );
    default:
      return null;
  }
}

// ---------------------------------------------------------------------------------------------------- ids

const safeId = (text: string) => text.replace(/[^A-Za-z0-9]/g, '_');

export function fieldId(field: { key: string; path?: string }): string {
  return safeId(field.path ? `${field.key}.${field.path}` : field.key);
}

export function secretFieldId(secret: { key: string; prop: string }): string {
  return `secret__${safeId(secret.key)}__${safeId(secret.prop)}`;
}

export function replaceFlagId(secretKey: string): string {
  return `replace__${safeId(secretKey)}`;
}

export function specKeys(spec: SettingsSpec): string[] {
  return [...new Set(spec.fields.map((field) => field.key))];
}

export function specSecretKeys(spec: SettingsSpec): string[] {
  return [...new Set(spec.secrets.map((secret) => secret.key))];
}

// ---------------------------------------------------------------------------------------------------- JSON helpers

export function isPlainObject(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function getPath(root: unknown, path: string): unknown {
  let current: unknown = root;
  for (const part of path.split('.')) {
    if (!isPlainObject(current)) {
      return undefined;
    }
    current = current[part];
  }
  return current;
}

function setPath(root: Record<string, unknown>, path: string, value: unknown): void {
  const parts = path.split('.');
  let current = root;
  for (const part of parts.slice(0, -1)) {
    const next = current[part];
    if (!isPlainObject(next)) {
      current[part] = {};
    }
    current = current[part] as Record<string, unknown>;
  }
  current[parts[parts.length - 1] as string] = value;
}

function deletePath(root: Record<string, unknown>, path: string): void {
  const parts = path.split('.');
  const parent = parts.length > 1 ? getPath(root, parts.slice(0, -1).join('.')) : root;
  if (isPlainObject(parent)) {
    delete parent[parts[parts.length - 1] as string];
  }
}

function cloneJson<T>(value: T): T {
  return value === undefined ? value : (JSON.parse(JSON.stringify(value)) as T);
}

function canonical(value: unknown): string {
  if (value === undefined || value === null) {
    return 'null';
  }
  if (Array.isArray(value)) {
    return `[${value.map(canonical).join(',')}]`;
  }
  if (isPlainObject(value)) {
    return `{${Object.keys(value)
      .filter((key) => value[key] !== undefined)
      .sort()
      .map((key) => `${JSON.stringify(key)}:${canonical(value[key])}`)
      .join(',')}}`;
  }
  return JSON.stringify(value);
}

export function sameJson(a: unknown, b: unknown): boolean {
  return canonical(a) === canonical(b);
}

// ---------------------------------------------------------------------------------------------------- stored ↔ form

function readField(stored: Record<string, unknown>, field: SettingField): unknown {
  const root = stored[field.key];
  return field.path ? getPath(root, field.path) : root;
}

function toFieldValue(field: SettingField, raw: unknown): FormValue {
  switch (field.kind) {
    case 'switch':
      return typeof raw === 'boolean' ? raw : typeof field.defaultValue === 'boolean' ? field.defaultValue : false;
    case 'number':
      if (typeof raw === 'number' && Number.isFinite(raw)) {
        return raw;
      }
      return typeof raw === 'string' && raw.trim() && Number.isFinite(Number(raw)) ? Number(raw) : null;
    case 'list':
      return Array.isArray(raw)
        ? raw
            .filter((item) => item !== null && item !== undefined)
            .map(String)
            .join('\n')
        : typeof raw === 'string'
          ? raw
          : '';
    case 'map':
      return isPlainObject(raw)
        ? Object.entries(raw)
            .map(([name, value]) => `${name} = ${typeof value === 'string' ? value : JSON.stringify(value)}`)
            .join('\n')
        : '';
    case 'json':
      return raw === undefined || raw === null ? '' : JSON.stringify(raw, null, 2);
    case 'select': {
      const text = typeof raw === 'string' ? raw.trim() : '';
      const option = field.options?.find((item) => item.value.toLowerCase() === text.toLowerCase());
      return option?.value ?? (text || (typeof field.defaultValue === 'string' ? field.defaultValue : ''));
    }
    default:
      if (typeof raw === 'string') {
        return raw;
      }
      return raw === undefined || raw === null ? '' : typeof raw === 'object' ? JSON.stringify(raw) : String(raw);
  }
}

/** Form values for the stored settings of one scope. Secret inputs always start empty. */
export function toFormValues(spec: SettingsSpec, stored: Record<string, unknown>): FormValues {
  const values: FormValues = {};
  for (const field of spec.fields) {
    values[fieldId(field)] = toFieldValue(field, readField(stored, field));
  }
  for (const secret of spec.secrets) {
    values[secretFieldId(secret)] = '';
  }
  for (const key of specSecretKeys(spec)) {
    values[replaceFlagId(key)] = false;
  }
  return values;
}

type Parsed = { ok: true; value: unknown } | { ok: false; error: string };

const ok = (value: unknown): Parsed => ({ ok: true, value });
const fail = (error: string): Parsed => ({ ok: false, error });
const EMAIL = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;

/**
 * Why an address cannot be used, or null: absolute http(s), no credentials in it, https for internet services. With
 * `localHttp`, plain http is accepted to the HC360 server itself (see `isLoopbackHost`), as the server allows for AI.
 */
export function urlProblem(text: string, httpsOnly: boolean, localHttp = false): string | null {
  let url: URL;
  try {
    url = new URL(text);
  } catch {
    return httpsOnly
      ? 'Enter a full address starting with https://'
      : 'Enter a full address starting with http:// or https://';
  }
  if (url.protocol !== 'https:' && url.protocol !== 'http:') {
    return 'Use an http:// or https:// address.';
  }
  if (url.username || url.password) {
    return 'Do not put a user name or password in the address. Use the credentials section.';
  }
  if (httpsOnly && url.protocol !== 'https:' && !(localHttp && isLoopbackHost(url.hostname))) {
    return localHttp
      ? 'Use a secure https:// address. Plain http:// is only for a server on the HC360 server itself (http://localhost).'
      : 'Internet services must use a secure https:// address.';
  }
  return null;
}

/**
 * A host name that is the computer making the call: `localhost`, `127.x.x.x` or `[::1]`, as the server's loopback
 * check. The HC360 server makes AI calls, so for it this is the HC360 server itself.
 */
export function isLoopbackHost(hostname: string): boolean {
  const host = hostname.toLowerCase();
  return host === 'localhost' || host === '[::1]' || /^127(?:\.\d{1,3}){3}$/.test(host);
}

/** The AI server address goes to the server as it is: it refuses a query or fragment (and a key must not ride in one). */
export function aiServerAddressProblem(value: unknown): string | null {
  return typeof value === 'string' && /[?#]/.test(value)
    ? 'Leave out the part from ? or #: the server needs neither, and keys go in the credentials below.'
    : null;
}

/** Parses one form value; `value: undefined` means "not set" (the server default applies). */
export function parseFieldValue(field: SettingField, raw: FormValue | undefined): Parsed {
  switch (field.kind) {
    case 'switch':
      return ok(Boolean(raw));

    case 'number': {
      if (raw === null || raw === undefined || raw === '') {
        return ok(undefined);
      }
      const number = typeof raw === 'number' ? raw : Number(raw);
      if (!Number.isInteger(number)) {
        return fail('Enter a whole number.');
      }
      if ((field.min !== undefined && number < field.min) || (field.max !== undefined && number > field.max)) {
        return fail(`Enter a number from ${field.min ?? 0} to ${field.max ?? 'any'}.`);
      }
      const problem = field.check?.(number);
      return problem ? fail(problem) : ok(number);
    }

    case 'list': {
      const items = String(raw ?? '')
        .split(/[\n,]/)
        .map((item) => item.trim())
        .filter(Boolean);
      if (items.length === 0) {
        return ok(undefined);
      }
      if (field.numeric) {
        const numbers = items.map(Number);
        return numbers.some((number) => !Number.isInteger(number))
          ? fail('Use whole numbers, one per line.')
          : ok(numbers);
      }
      return ok(items);
    }

    case 'map': {
      const lines = String(raw ?? '')
        .split('\n')
        .map((line) => line.trim())
        .filter(Boolean);
      if (lines.length === 0) {
        return ok(undefined);
      }
      const map: Record<string, string> = {};
      for (const line of lines) {
        const at = line.indexOf('=');
        const name = at > 0 ? line.slice(0, at).trim() : '';
        const value = at > 0 ? line.slice(at + 1).trim() : '';
        if (!name || !value) {
          return fail(`Write one per line as name = value. Check “${line.slice(0, 40)}”.`);
        }
        map[name] = value;
      }
      return ok(map);
    }

    case 'json': {
      const text = String(raw ?? '').trim();
      if (!text) {
        return ok(undefined);
      }
      let parsed: unknown;
      try {
        parsed = JSON.parse(text);
      } catch {
        return fail('This is not valid JSON. Check the brackets, quotes and commas.');
      }
      if (field.shape === 'array' && !Array.isArray(parsed)) {
        return fail('Enter a list in square brackets: [ … ].');
      }
      if (field.shape === 'object' && !isPlainObject(parsed)) {
        return fail('Enter an object in curly brackets: { … }.');
      }
      const problem = field.check?.(parsed);
      return problem ? fail(problem) : ok(parsed);
    }

    default: {
      const text =
        typeof raw === 'string'
          ? field.keepSpaces
            ? raw
            : raw.trim()
          : raw === null || raw === undefined
            ? ''
            : String(raw);
      if (!text.trim()) {
        return ok(undefined);
      }
      if (field.maxLength !== undefined && text.length > field.maxLength) {
        return fail(`Keep it to ${field.maxLength} characters.`);
      }
      if (field.kind === 'url') {
        const problem = urlProblem(text, field.https ?? false, field.localHttp ?? false);
        if (problem) {
          return fail(problem);
        }
      }
      if (field.kind === 'email' && !EMAIL.test(text)) {
        return fail('Enter a valid e-mail address.');
      }
      if (field.kind === 'select' && field.options && !field.options.some((option) => option.value === text)) {
        return fail('Choose one of the options.');
      }
      if (field.pattern && !field.pattern.regex.test(text)) {
        return fail(field.pattern.message);
      }
      const problem = field.check?.(text);
      return problem ? fail(problem) : ok(text);
    }
  }
}

function conditionMet(condition: FieldCondition, values: FormValues): boolean {
  return condition.values.includes(String(values[condition.field] ?? ''));
}

function anyConditionMet(condition: FieldCondition | readonly FieldCondition[], values: FormValues): boolean {
  return 'field' in condition ? conditionMet(condition, values) : condition.some((c) => conditionMet(c, values));
}

export function isFieldVisible(field: SettingField, values: FormValues): boolean {
  return !field.when || conditionMet(field.when, values);
}

/** The notices that apply to the values on screen. */
export function visibleNotices(spec: SettingsSpec, values: FormValues): SettingsNotice[] {
  return (spec.notices ?? []).filter((notice) => conditionMet(notice.when, values));
}

function isBlank(value: FormValue | undefined): boolean {
  return value === null || value === undefined || (typeof value === 'string' && !value.trim());
}

/** Problems keyed by form field id (only fields on screen are checked). */
export function validateSettings(spec: SettingsSpec, values: FormValues): Record<string, string> {
  const errors: Record<string, string> = {};
  for (const field of spec.fields) {
    if (!isFieldVisible(field, values)) {
      continue;
    }
    const id = fieldId(field);
    const parsed = parseFieldValue(field, values[id]);
    if (!parsed.ok) {
      errors[id] = parsed.error;
    } else if (field.requiredWhen && anyConditionMet(field.requiredWhen, values) && isBlank(values[id])) {
      errors[id] = field.kind === 'select' ? 'Choose one.' : 'Fill this in.';
    }
  }
  for (const key of specSecretKeys(spec)) {
    if (values[replaceFlagId(key)] !== true) {
      continue;
    }
    const fields = spec.secrets.filter((secret) => secret.key === key);
    const [first] = fields;
    if (first && fields.every((secret) => isBlank(values[secretFieldId(secret)]))) {
      errors[secretFieldId(first)] = 'Enter at least one credential, or turn off Replace.';
    }
  }
  return errors;
}

/**
 * The settings to save: for each key of the form, the stored JSON with the form's fields applied, only when it
 * changed. Fields that are hidden or cannot be parsed keep their stored value; server defaults that were never stored
 * are not written.
 */
export function buildSettingChanges(
  spec: SettingsSpec,
  values: FormValues,
  stored: Record<string, unknown>,
): { key: string; value: unknown }[] {
  const next = new Map<string, unknown>(specKeys(spec).map((key) => [key, cloneJson(stored[key])]));
  for (const field of spec.fields) {
    const parsed = parseFieldValue(field, values[fieldId(field)]);
    if (!parsed.ok) {
      continue;
    }
    const before = readField(stored, field);
    let value = parsed.value;
    if (before === undefined && value === (field.defaultValue ?? (field.kind === 'switch' ? false : undefined))) {
      value = undefined;
    }

    if (!field.path) {
      if (value !== undefined || before !== undefined) {
        next.set(field.key, value ?? null);
      }
      continue;
    }

    const root = next.get(field.key);
    if (value === undefined) {
      if (isPlainObject(root)) {
        deletePath(root, field.path);
      }
      continue;
    }
    const target = isPlainObject(root) ? root : {};
    setPath(target, field.path, value);
    next.set(field.key, target);
  }
  return specKeys(spec)
    .filter((key) => !sameJson(next.get(key), stored[key]))
    .map((key) => ({ key, value: next.get(key) ?? null }));
}

/** Secrets to replace: each secret key whose Replace switch is on, with the credentials that were typed. */
export function buildSecretChanges(
  spec: SettingsSpec,
  values: FormValues,
): { key: string; value: Record<string, string> }[] {
  return specSecretKeys(spec)
    .filter((key) => values[replaceFlagId(key)] === true)
    .map((key) => {
      const value: Record<string, string> = {};
      for (const secret of spec.secrets.filter((item) => item.key === key)) {
        const typed = String(values[secretFieldId(secret)] ?? '').trim();
        if (typed) {
          value[secret.prop] = typed;
        }
      }
      return { key, value };
    })
    .filter((change) => Object.keys(change.value).length > 0);
}

// ---------------------------------------------------------------------------------------------------- scope

export interface ScopedSettings {
  /** What the form starts from: this scope's rows, or for a facility without its own, the rows for all facilities. */
  stored: Record<string, unknown>;
  /** Keys shown from the rows for all facilities because this facility has none of its own. */
  inherited: string[];
  secretStatus: Record<string, SecretStatus>;
}

export function scopedSettings(
  rows: readonly SettingRow[],
  spec: SettingsSpec,
  scope: Scope,
  facilityId: string | null,
): ScopedSettings {
  const target = scope === 'facility' ? facilityId : null;
  const own = (key: string) => rows.find((row) => row.key === key && (row.facilityId ?? null) === target);
  const global = (key: string) => rows.find((row) => row.key === key && row.facilityId === null);
  const stored: Record<string, unknown> = {};
  const inherited: string[] = [];
  for (const key of specKeys(spec)) {
    const row = own(key);
    if (row) {
      stored[key] = row.value ?? undefined;
      continue;
    }
    const fallback = scope === 'facility' ? global(key) : undefined;
    if (fallback) {
      stored[key] = fallback.value ?? undefined;
      inherited.push(key);
    }
  }
  const secretStatus: Record<string, SecretStatus> = {};
  for (const key of specSecretKeys(spec)) {
    secretStatus[key] = own(key)?.hasValue
      ? 'set'
      : scope === 'facility' && global(key)?.hasValue
        ? 'inherited'
        : 'not-set';
  }
  return { stored, inherited, secretStatus };
}

/** The scope to show first: this facility when it has its own rows, otherwise all facilities. */
export function defaultScope(rows: readonly SettingRow[], spec: SettingsSpec, facilityId: string | null): Scope {
  if (spec.globalOnly || !facilityId) {
    return 'global';
  }
  const keys = new Set([...specKeys(spec), ...specSecretKeys(spec)]);
  return rows.some((row) => keys.has(row.key) && row.facilityId === facilityId) ? 'facility' : 'global';
}

// ---------------------------------------------------------------------------------------------------- the forms

const when = (key: string, path: string | undefined, ...values: string[]): FieldCondition => ({
  field: fieldId({ key, path }),
  values,
});
const switchedOn = (key: string): FieldCondition => when(key, 'enabled', 'true');

const IDENTIFIER = /^[A-Za-z0-9_-]{1,32}$/;

/** POS terminals: `[{ id, name, imei, storePosCode }]`, ids as billing counters use them. */
export function checkTerminals(value: unknown): string | null {
  if (!Array.isArray(value)) {
    return null;
  }
  const seen = new Set<string>();
  for (const [index, item] of value.entries()) {
    if (!isPlainObject(item) || typeof item.id !== 'string' || !IDENTIFIER.test(item.id)) {
      return `Terminal ${index + 1} needs an "id" of 1–32 letters, digits, - or _.`;
    }
    if (seen.has(item.id)) {
      return `Two terminals have the id ${item.id}.`;
    }
    seen.add(item.id);
  }
  return null;
}

/** A DICOM AE title: 1–16 letters, digits, inner spaces, dots, dashes or underscores. */
const AE_TITLE = /^[A-Za-z0-9._-](?:[A-Za-z0-9 ._-]{0,14}[A-Za-z0-9._-])?$/;
const WORKLIST_MODALITIES = new Set(['CR', 'DX', 'XR', 'CT', 'MR', 'US', 'MG', 'RF']);

/** An IPv4 address, or an IPv6 one (hex groups and colons). */
export function isIpAddress(text: string): boolean {
  const value = text.trim();
  const v4 = /^(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})$/.exec(value);
  if (v4) {
    return v4.slice(1).every((part) => Number(part) <= 255);
  }
  return value.includes(':') && /^[0-9A-Fa-f:.]{2,45}$/.test(value);
}

/** A viewer link must be a web address that names the study, so it opens that study. */
export function viewerLinkProblem(value: unknown): string | null {
  if (typeof value !== 'string') {
    return null;
  }
  if (!/^https?:\/\//i.test(value)) {
    return 'The viewer link must start with http:// or https://.';
  }
  return /\{(studyUid|accession)\}/i.test(value)
    ? null
    : 'Put {studyUid} or {accession} in the link, so it opens the study.';
}

/** Worklist modalities: `[{ aeTitle, name, allowedIps[], facility, modalities[], enabled }]`. */
export function checkWorklistModalities(value: unknown): string | null {
  if (!Array.isArray(value)) {
    return null;
  }
  const titles = new Set<string>();
  for (const [index, item] of value.entries()) {
    if (!isPlainObject(item) || typeof item.aeTitle !== 'string' || !AE_TITLE.test(item.aeTitle.trim())) {
      return `Modality ${index + 1} needs an "aeTitle" of 1 to 16 letters, digits, spaces, dots, dashes or underscores.`;
    }
    const title = item.aeTitle.trim();
    const ips = item.allowedIps;
    if (!Array.isArray(ips) || ips.length === 0 || !ips.every((ip) => typeof ip === 'string' && isIpAddress(ip))) {
      return `Modality ${title}: list its IP addresses in "allowedIps", e.g. ["10.0.5.31"].`;
    }
    const kinds = item.modalities;
    if (
      !Array.isArray(kinds) ||
      kinds.length === 0 ||
      !kinds.every((kind) => typeof kind === 'string' && WORKLIST_MODALITIES.has(kind.trim().toUpperCase()))
    ) {
      return `Modality ${title}: "modalities" lists the kinds of study it does: CR or DX for X-ray, CT, MR, US, MG or RF.`;
    }
    if (item.facility !== undefined && item.facility !== null && typeof item.facility !== 'string') {
      return `Modality ${title}: "facility" is the facility code, such as NH.`;
    }
    if (titles.has(title.toUpperCase())) {
      return `Two modalities have the AE title ${title}.`;
    }
    titles.add(title.toUpperCase());
  }
  return null;
}

const SMS = 'integrations.sms';
const SMS_SECRET = 'integrations.sms.secret';
const smsBy = (...providers: string[]) => when(SMS, 'provider', ...providers);

const smsSpec: SettingsSpec = {
  id: 'sms',
  title: 'SMS',
  intro:
    'Reminders, OTPs, bills and reports by SMS. Indian routes need TRAI DLT registration: each message template carries its approved DLT template id.',
  prefix: SMS,
  backgroundUsesGlobal: true,
  fields: [
    {
      key: SMS,
      path: 'enabled',
      label: 'Send SMS',
      kind: 'switch',
      hint: 'Turn off to stop all SMS without losing these settings.',
    },
    {
      key: SMS,
      path: 'provider',
      label: 'Provider',
      kind: 'select',
      options: [
        { value: 'msg91', label: 'MSG91' },
        { value: 'twilio', label: 'Twilio' },
        { value: 'generic', label: 'Other gateway (HTTP)' },
        { value: 'simulator', label: 'Simulator (training: nothing is sent)' },
      ],
      requiredWhen: switchedOn(SMS),
    },
    {
      key: SMS,
      path: 'senderId',
      label: 'Sender id (header)',
      kind: 'text',
      placeholder: 'NANAHS',
      maxLength: 11,
      hint: 'The TRAI-registered header patients see.',
    },
    {
      key: SMS,
      path: 'dltEntityId',
      label: 'DLT entity id',
      kind: 'text',
      maxLength: 30,
      hint: 'Your principal entity id from the DLT portal.',
    },
    {
      key: SMS,
      path: 'msg91.baseUrl',
      label: 'MSG91 address',
      kind: 'url',
      https: true,
      placeholder: 'https://control.msg91.com',
      when: smsBy('msg91'),
      group: 'MSG91',
    },
    {
      key: SMS,
      path: 'msg91.templateIds',
      label: 'Template ids (DLT id = MSG91 id)',
      kind: 'map',
      when: smsBy('msg91'),
      hint: 'Only where MSG91’s template id differs from the DLT id. One per line.',
    },
    {
      key: SMS,
      path: 'msg91.textVariable',
      label: 'Whole-text variable',
      kind: 'text',
      when: smsBy('msg91'),
      hint: 'When a message cannot be matched to its template, send the whole text in this MSG91 variable. Leave empty to refuse instead.',
    },
    { key: SMS, path: 'msg91.shortUrl', label: 'Shorten links with MSG91', kind: 'switch', when: smsBy('msg91') },
    {
      key: SMS,
      path: 'twilio.baseUrl',
      label: 'Twilio address',
      kind: 'url',
      https: true,
      placeholder: 'https://api.twilio.com',
      when: smsBy('twilio'),
      group: 'Twilio',
    },
    {
      key: SMS,
      path: 'twilio.accountSid',
      label: 'Account SID',
      kind: 'text',
      when: smsBy('twilio'),
      pattern: {
        regex: /^AC[0-9a-fA-F]{32}$/,
        message: 'A Twilio account SID starts with AC followed by 32 letters and digits.',
      },
    },
    {
      key: SMS,
      path: 'twilio.from',
      label: 'From number',
      kind: 'text',
      placeholder: '+14155550100',
      when: smsBy('twilio'),
      hint: 'In international format. Or use a messaging service below.',
    },
    {
      key: SMS,
      path: 'twilio.messagingServiceSid',
      label: 'Messaging service SID',
      kind: 'text',
      when: smsBy('twilio'),
    },
    {
      key: SMS,
      path: 'twilio.statusCallbackUrl',
      label: 'Delivery report address',
      kind: 'url',
      https: true,
      when: smsBy('twilio'),
      hint: 'HC360’s public Twilio webhook exactly as Twilio calls it, ending in /api/v1/integrations/webhooks/sms/twilio.',
    },
    {
      key: SMS,
      path: 'generic.url',
      label: 'Gateway address',
      kind: 'url',
      when: smsBy('generic'),
      group: 'Other gateway',
      hint: 'May contain {{to}}, {{toDigits}}, {{to10}}, {{text}}, {{senderId}}, {{dltTemplateId}}, {{dltEntityId}}, {{reference}} and {{apiKey}}.',
    },
    {
      key: SMS,
      path: 'generic.method',
      label: 'Method',
      kind: 'select',
      defaultValue: 'POST',
      options: [
        { value: 'POST', label: 'POST' },
        { value: 'GET', label: 'GET' },
      ],
      when: smsBy('generic'),
    },
    {
      key: SMS,
      path: 'generic.contentType',
      label: 'Content type',
      kind: 'text',
      placeholder: 'application/json',
      when: smsBy('generic'),
    },
    {
      key: SMS,
      path: 'generic.bodyTemplate',
      label: 'Request body',
      kind: 'textarea',
      when: smsBy('generic'),
      hint: 'Uses the same placeholders as the address.',
    },
    {
      key: SMS,
      path: 'generic.headers',
      label: 'Extra headers (name = value)',
      kind: 'map',
      when: smsBy('generic'),
      hint: 'Not for keys: the API key goes in the credentials.',
    },
    {
      key: SMS,
      path: 'generic.apiKeyHeader',
      label: 'API key header',
      kind: 'text',
      placeholder: 'Authorization',
      when: smsBy('generic'),
    },
    {
      key: SMS,
      path: 'generic.apiKeyPrefix',
      label: 'API key prefix',
      kind: 'text',
      placeholder: 'Bearer ',
      keepSpaces: true,
      when: smsBy('generic'),
      hint: 'Include the space, e.g. “Bearer ”.',
    },
    {
      key: SMS,
      path: 'generic.messageIdPath',
      label: 'Message id in the reply',
      kind: 'text',
      placeholder: 'data.id',
      when: smsBy('generic'),
    },
    {
      key: SMS,
      path: 'generic.successContains',
      label: 'A successful reply contains',
      kind: 'text',
      when: smsBy('generic'),
      hint: 'For gateways that answer OK even when sending failed.',
    },
    {
      key: SMS,
      path: 'webhookAllowedIps',
      label: 'Delivery reports only from these IP addresses',
      kind: 'list',
      hint: 'Optional. One address per line.',
      group: 'Delivery reports',
    },
  ],
  secrets: [
    { key: SMS_SECRET, prop: 'msg91AuthKey', label: 'MSG91 auth key', hint: 'Used by MSG91.' },
    { key: SMS_SECRET, prop: 'twilioAuthToken', label: 'Twilio auth token', hint: 'Used by Twilio.' },
    { key: SMS_SECRET, prop: 'genericApiKey', label: 'Gateway API key', hint: 'Used by other gateways ({{apiKey}}).' },
    {
      key: SMS_SECRET,
      prop: 'webhookToken',
      label: 'Delivery report token',
      hint: 'MSG91 and other gateways add ?token=… to their delivery report calls.',
    },
  ],
};

const WA = 'integrations.whatsapp';
const WA_SECRET = 'integrations.whatsapp.secret';
const waBy = (...providers: string[]) => when(WA, 'provider', ...providers);

/** WhatsAppWebSelectors on the server: the names an override may use (camelCase, as settings are read). */
export const WHATSAPP_WEB_SELECTOR_NAMES = [
  'version',
  'chatList',
  'qrCode',
  'qrReload',
  'offline',
  'composeBox',
  'sendButton',
  'popup',
  'invalidNumberText',
  'popupButton',
  'attachButton',
  'documentInput',
  'captionBox',
  'mediaSendButton',
  'outgoingMessage',
  'incomingMessage',
  'messageText',
  'tickPending',
  'tickSent',
  'tickDelivered',
  'tickRead',
  'unreadChat',
  'chatTitle',
  'chatPreview',
  'messageIdAttribute',
  'senderPattern',
  'menuButton',
  'logOutText',
] as const;

/** WhatsAppWebTimings on the server, in seconds. */
export const WHATSAPP_WEB_TIMING_NAMES = [
  'startSeconds',
  'chatOpenSeconds',
  'sendConfirmSeconds',
  'attachSeconds',
] as const;

/**
 * WhatsApp Web selectors that override the shipped ones: known names only (the server ignores a misspelt one, so the
 * shipped selector would stay in use unnoticed), text values, and a version of their own, so the WhatsApp Web page shows
 * which selectors are in use.
 */
export function whatsAppWebSelectorsProblem(value: unknown): string | null {
  if (!isPlainObject(value) || Object.keys(value).length === 0) {
    return null;
  }
  for (const [name, selector] of Object.entries(value)) {
    if (!(WHATSAPP_WEB_SELECTOR_NAMES as readonly string[]).includes(name)) {
      return `“${name}” is not a WhatsApp Web selector. Use the names listed in the WhatsApp Web guide.`;
    }
    if (typeof selector !== 'string' || !selector.trim() || selector.length > 1000) {
      return `Give “${name}” as text in quotes, at most 1000 characters.`;
    }
  }
  return typeof value.version === 'string' && value.version.trim()
    ? value.version.trim().length > 32
      ? 'Keep the version to 32 characters.'
      : null
    : 'Give your selectors a "version" of your own, such as "2027.01-local", so the WhatsApp Web page shows which are in use.';
}

/** WhatsApp Web timings: known names only, whole seconds. */
export function whatsAppWebTimingsProblem(value: unknown): string | null {
  if (!isPlainObject(value)) {
    return null;
  }
  for (const [name, seconds] of Object.entries(value)) {
    if (!(WHATSAPP_WEB_TIMING_NAMES as readonly string[]).includes(name)) {
      return `“${name}” is not a WhatsApp Web timing. Use ${WHATSAPP_WEB_TIMING_NAMES.join(', ')}.`;
    }
    if (typeof seconds !== 'number' || !Number.isInteger(seconds) || seconds < 1 || seconds > 600) {
      return `Give “${name}” as whole seconds, from 1 to 600.`;
    }
  }
  return null;
}

const whatsAppSpec: SettingsSpec = {
  id: 'whatsapp',
  title: 'WhatsApp',
  intro:
    'Template messages and documents (reports, bills) through the Meta WhatsApp Cloud API, the supported way, or through the hospital’s own WhatsApp Business app linked as WhatsApp Web, which breaches WhatsApp’s terms. Patients’ replies appear in the WhatsApp inbox.',
  prefix: WA,
  backgroundUsesGlobal: true,
  notices: [
    {
      when: waBy('whatsapp-web'),
      title: 'WhatsApp Web is not an API, and using it breaches WhatsApp’s terms of service',
      text:
        'HC360 would drive the hospital’s own WhatsApp Business app, linked as a device, the way a person at a browser ' +
        'would. WhatsApp can restrict or ban the hospital’s number for it at any time, without warning, and messages may ' +
        'stop or go twice when WhatsApp changes its page. The Meta WhatsApp Cloud API remains the supported way. HC360 ' +
        'sends slowly, within the daily caps below, and honours STOP, which lowers the risk but does not remove it. ' +
        'Nothing is sent until an administrator acknowledges these risks and links the device under Integrations › ' +
        'WhatsApp Web. Choose it in the settings for all facilities: the session runs only when they choose it.',
    },
  ],
  fields: [
    { key: WA, path: 'enabled', label: 'Send WhatsApp messages', kind: 'switch' },
    {
      key: WA,
      path: 'provider',
      label: 'Provider',
      kind: 'select',
      options: [
        { value: 'meta', label: 'Meta WhatsApp Cloud API' },
        { value: 'whatsapp-web', label: 'WhatsApp Web (unofficial: the number can be banned)' },
        { value: 'simulator', label: 'Simulator (training: nothing is sent)' },
      ],
      requiredWhen: switchedOn(WA),
    },
    {
      key: WA,
      path: 'graphBaseUrl',
      label: 'Graph API address',
      kind: 'url',
      https: true,
      placeholder: 'https://graph.facebook.com',
      when: waBy('meta'),
      group: 'Meta',
    },
    {
      key: WA,
      path: 'apiVersion',
      label: 'API version',
      kind: 'text',
      placeholder: 'v21.0',
      when: waBy('meta'),
      pattern: { regex: /^v\d{1,3}\.\d{1,2}$/, message: 'Use a version such as v21.0.' },
    },
    {
      key: WA,
      path: 'phoneNumberId',
      label: 'Phone number id',
      kind: 'text',
      when: waBy('meta'),
      hint: 'The id from WhatsApp Manager, not the phone number itself.',
      pattern: { regex: /^\d{5,25}$/, message: 'The phone number id is a long number.' },
    },
    { key: WA, path: 'businessAccountId', label: 'Business account id', kind: 'text', when: waBy('meta') },
    {
      key: WA,
      path: 'languageCodes',
      label: 'Template languages (HC360 = WhatsApp)',
      kind: 'map',
      hint: 'For example en = en_US and hi = hi.',
      // WhatsApp Web has no templates: it sends the text HC360 rendered from its own.
      when: waBy('', 'meta', 'simulator'),
    },
    {
      key: WA,
      path: 'parameters',
      label: 'Template parameters',
      kind: 'select',
      defaultValue: 'text',
      options: [
        { value: 'text', label: 'One parameter: the whole message as {{1}}' },
        { value: 'positional', label: 'Numbered: each placeholder in turn, {{1}}, {{2}}…' },
        { value: 'named', label: 'By name: each placeholder, {{billNumber}} as {{bill_number}}' },
      ],
      hint:
        'How the templates are registered in WhatsApp Manager, all alike: as the one variable {{1}}, or as the HC360 ' +
        'template’s text with its placeholders numbered or renamed. By name is best for new templates.',
      when: waBy('', 'meta', 'simulator'),
    },
    {
      key: WA,
      path: 'maxDocumentMegabytes',
      label: 'Largest document (MB)',
      kind: 'number',
      defaultNumber: 20,
      min: 1,
      max: 100,
    },
    {
      key: WA,
      path: 'testTemplateName',
      label: 'Template for “Send test”',
      kind: 'text',
      placeholder: 'hello_world',
      pattern: {
        regex: /^[a-z0-9_]{1,512}$/,
        message: 'Template names use lower-case letters, digits and underscores.',
      },
    },
    {
      key: WA,
      path: 'testTemplateLanguage',
      label: 'Its language',
      kind: 'text',
      placeholder: 'en_US',
      pattern: { regex: /^[a-z]{2,3}(_[A-Z]{2})?$/, message: 'Use a code such as en or en_US.' },
    },
    {
      key: WA,
      path: 'web.minimumSecondsBetweenSends',
      label: 'Seconds between messages, at least',
      kind: 'number',
      defaultNumber: 30,
      min: 10,
      max: 3600,
      when: waBy('whatsapp-web'),
      group: 'WhatsApp Web: pace and limits',
      hint: 'Messages go one at a time, never closer than this.',
    },
    {
      key: WA,
      path: 'web.jitterSeconds',
      label: 'Up to this many seconds more, at random',
      kind: 'number',
      defaultNumber: 30,
      min: 0,
      max: 3600,
      when: waBy('whatsapp-web'),
      hint: 'So the messages do not go like clockwork.',
    },
    {
      key: WA,
      path: 'web.dailyCap',
      label: 'Most messages a day',
      kind: 'number',
      defaultNumber: 200,
      min: 1,
      max: 1000,
      when: waBy('whatsapp-web'),
      hint: 'In the hospital’s day. The rest wait for the next day.',
    },
    {
      key: WA,
      path: 'web.perRecipientDailyCap',
      label: 'Most messages to one number a day',
      kind: 'number',
      defaultNumber: 5,
      min: 1,
      max: 50,
      when: waBy('whatsapp-web'),
    },
    {
      key: WA,
      path: 'web.alertAfterMinutes',
      label: 'Warn after this many minutes unlinked or disconnected',
      kind: 'number',
      defaultNumber: 30,
      min: 5,
      max: 1440,
      when: waBy('whatsapp-web'),
      hint: 'System health warns when the QR code waits to be scanned, or the phone stays offline, this long.',
    },
    {
      key: WA,
      path: 'web.scanForOptOuts',
      label: 'Look at unread chats for STOP and START',
      kind: 'switch',
      defaultValue: true,
      when: waBy('whatsapp-web'),
      hint:
        'While idle, HC360 opens only unread chats whose last message is STOP or START, records the number and the ' +
        'keyword, and reads nothing else. Opening a chat marks it read on the phone too.',
    },
    {
      key: WA,
      path: 'web.userAgent',
      label: 'Browser identity',
      kind: 'text',
      maxLength: 400,
      when: waBy('whatsapp-web'),
      group: 'WhatsApp Web: page (change only when the guide says so)',
      hint: 'Empty: the browser’s own.',
    },
    {
      key: WA,
      path: 'web.selectors',
      label: 'Selectors that replace the shipped ones',
      kind: 'json',
      shape: 'object',
      check: whatsAppWebSelectorsProblem,
      when: waBy('whatsapp-web'),
      hint:
        'Where things are on WhatsApp Web’s page, which WhatsApp changes without notice. Empty: the selectors HC360 ' +
        'ships. Give only those that change, with a "version" of your own.',
    },
    {
      key: WA,
      path: 'web.timings',
      label: 'Page timings (seconds)',
      kind: 'json',
      shape: 'object',
      check: whatsAppWebTimingsProblem,
      when: waBy('whatsapp-web'),
      hint: 'Empty: the shipped timings, for example { "chatOpenSeconds": 15 }.',
    },
  ],
  secrets: [
    {
      key: WA_SECRET,
      prop: 'accessToken',
      label: 'Access token',
      hint: 'A system-user token with whatsapp_business_messaging permission.',
    },
    { key: WA_SECRET, prop: 'appSecret', label: 'App secret', hint: 'Checks the signature on incoming webhooks.' },
    {
      key: WA_SECRET,
      prop: 'verifyToken',
      label: 'Webhook verify token',
      hint: 'The token you typed when subscribing the webhook in Meta.',
    },
  ],
};

const EMAIL_KEY = 'integrations.email';
const emailBy = (...providers: string[]) => when(EMAIL_KEY, 'provider', ...providers);

const emailSpec: SettingsSpec = {
  id: 'email',
  title: 'E-mail',
  intro: 'Reports, bills and notices by e-mail through your mail server (SMTP with STARTTLS, usually port 587).',
  prefix: EMAIL_KEY,
  backgroundUsesGlobal: true,
  fields: [
    { key: EMAIL_KEY, path: 'enabled', label: 'Send e-mail', kind: 'switch' },
    {
      key: EMAIL_KEY,
      path: 'provider',
      label: 'Provider',
      kind: 'select',
      options: [
        { value: 'smtp', label: 'Mail server (SMTP)' },
        { value: 'simulator', label: 'Simulator (training: nothing is sent)' },
      ],
      requiredWhen: switchedOn(EMAIL_KEY),
    },
    {
      key: EMAIL_KEY,
      path: 'host',
      label: 'Mail server',
      kind: 'text',
      placeholder: 'smtp.office365.com',
      when: emailBy('smtp'),
      group: 'Mail server',
    },
    {
      key: EMAIL_KEY,
      path: 'port',
      label: 'Port',
      kind: 'number',
      defaultNumber: 587,
      min: 1,
      max: 65535,
      when: emailBy('smtp'),
      check: (port) => (port === 465 ? 'Port 465 (implicit TLS) is not supported. Use 587 with STARTTLS.' : null),
    },
    {
      key: EMAIL_KEY,
      path: 'useStartTls',
      label: 'Encrypt the connection (STARTTLS)',
      kind: 'switch',
      defaultValue: true,
      when: emailBy('smtp'),
      hint: 'Keep this on for any server outside the hospital network.',
    },
    {
      key: EMAIL_KEY,
      path: 'userName',
      label: 'User name',
      kind: 'text',
      when: emailBy('smtp'),
      hint: 'Or keep it with the password in the credentials.',
    },
    {
      key: EMAIL_KEY,
      path: 'fromAddress',
      label: 'From address',
      kind: 'email',
      placeholder: 'noreply@nanahospitals.in',
    },
    { key: EMAIL_KEY, path: 'fromName', label: 'From name', kind: 'text', placeholder: 'Nana Hospitals' },
    {
      key: EMAIL_KEY,
      path: 'timeoutSeconds',
      label: 'Time limit (seconds)',
      kind: 'number',
      defaultNumber: 20,
      min: 5,
      max: 300,
    },
    {
      key: EMAIL_KEY,
      path: 'maxAttachmentMegabytes',
      label: 'Largest attachment (MB)',
      kind: 'number',
      defaultNumber: 15,
      min: 1,
      max: 50,
    },
  ],
  secrets: [
    { key: 'integrations.email.secret', prop: 'userName', label: 'User name', hint: 'Used by the mail server.' },
    { key: 'integrations.email.secret', prop: 'password', label: 'Password', hint: 'Used by the mail server.' },
  ],
};

const PAY = 'integrations.payment';
const PAY_SECRET = 'integrations.payment.secret';
/** Cashfree's client secret has a row of its own, so that replacing one gateway's credentials never wipes the other's. */
const PAY_CASHFREE_SECRET = 'integrations.payment.cashfree.secret';
const payBy = (...providers: string[]) => when(PAY, 'provider', ...providers);

const paymentSpec: SettingsSpec = {
  id: 'payment',
  title: 'Payment gateway',
  intro:
    'Online payment links and portal prepayments through Razorpay or Cashfree. Amounts from ₹1 to ₹1,00,00,000. ' +
    'New payments go through the provider chosen here; keep the other gateway set up after a switch, so the payments it ' +
    'took are still checked, refunded and reconciled with its account.',
  prefix: PAY,
  fields: [
    { key: PAY, path: 'enabled', label: 'Take online payments', kind: 'switch' },
    {
      key: PAY,
      path: 'provider',
      label: 'Provider',
      kind: 'select',
      options: [
        { value: 'razorpay', label: 'Razorpay' },
        { value: 'cashfree', label: 'Cashfree' },
        { value: 'simulator', label: 'Simulator (training: no money moves)' },
      ],
      requiredWhen: switchedOn(PAY),
    },
    {
      key: PAY,
      path: 'baseUrl',
      label: 'Razorpay address',
      kind: 'url',
      https: true,
      placeholder: 'https://api.razorpay.com',
      when: payBy('razorpay'),
      group: 'Razorpay',
    },
    {
      key: PAY,
      path: 'keyId',
      label: 'Key id',
      kind: 'text',
      when: payBy('razorpay'),
      hint: 'rzp_live_… or rzp_test_…. It is public by design; the key secret goes in the credentials.',
      pattern: {
        regex: /^rzp_(live|test)_[A-Za-z0-9]+$/,
        message: 'A Razorpay key id starts with rzp_live_ or rzp_test_.',
      },
    },
    {
      key: PAY,
      path: 'cashfreeBaseUrl',
      label: 'Cashfree address',
      kind: 'url',
      https: true,
      placeholder: 'https://api.cashfree.com/pg',
      when: payBy('cashfree'),
      group: 'Cashfree',
      hint: 'https://sandbox.cashfree.com/pg for Cashfree’s test mode.',
    },
    {
      key: PAY,
      path: 'cashfreeClientId',
      label: 'Client id (App ID)',
      kind: 'text',
      when: payBy('cashfree'),
      hint: 'From Cashfree’s dashboard (Developers → API keys); the client secret goes in the credentials. Webhooks go to /api/v1/billing/webhooks/cashfree on this server.',
      pattern: {
        regex: /^[A-Za-z0-9_-]{4,100}$/,
        message: 'A Cashfree client id is letters and digits.',
      },
    },
    {
      key: PAY,
      path: 'paymentLinkCallbackUrl',
      label: 'Page after paying a link',
      kind: 'url',
      https: true,
      when: payBy('razorpay', 'cashfree'),
      hint: 'Optional.',
    },
    {
      key: PAY,
      path: 'notifyByRazorpay',
      label: 'Let the gateway also send payment links by SMS or e-mail',
      kind: 'switch',
      when: payBy('razorpay', 'cashfree'),
      hint: 'Off: HC360 sends links with its own templates.',
    },
    {
      key: PAY,
      path: 'paymentLinkExpiryHours',
      label: 'Payment links expire after (hours)',
      kind: 'number',
      defaultNumber: 72,
      min: 1,
      max: 2160,
    },
    {
      key: PAY,
      path: 'simulatorSettlementDays',
      label: 'Simulator pays the bank after (days)',
      kind: 'number',
      defaultNumber: 1,
      min: 0,
      max: 7,
      when: payBy('simulator'),
      hint: '1 settles at 10:00 the next day, like Razorpay. 0 settles at once when settlements are read, for training.',
    },
  ],
  secrets: [
    {
      key: PAY_SECRET,
      prop: 'keySecret',
      label: 'Key secret',
      hint: 'Used by Razorpay (API and checkout signatures).',
    },
    { key: PAY_SECRET, prop: 'webhookSecret', label: 'Webhook secret', hint: 'From Razorpay Dashboard → Webhooks.' },
    {
      key: PAY_SECRET,
      prop: 'simulatorSecret',
      label: 'Simulator signing key',
      hint: 'Optional, simulator only: for test tools that sign simulated payments.',
    },
    {
      key: PAY_CASHFREE_SECRET,
      prop: 'clientSecret',
      label: 'Cashfree client secret',
      hint: 'Used by Cashfree’s API and to check its webhooks. Kept apart from Razorpay’s credentials.',
    },
  ],
};

const POS = 'integrations.pos';
const posBy = (...providers: string[]) => when(POS, 'provider', ...providers);

const posSpec: SettingsSpec = {
  id: 'pos',
  title: 'Card/UPI POS',
  intro:
    'Pushes the bill amount to the card/UPI terminal at the counter (Pine Labs Plutus Cloud) and reads the result.',
  prefix: POS,
  fields: [
    { key: POS, path: 'enabled', label: 'Use POS terminals', kind: 'switch' },
    {
      key: POS,
      path: 'provider',
      label: 'Provider',
      kind: 'select',
      options: [
        { value: 'pinelabs', label: 'Pine Labs' },
        { value: 'simulator', label: 'Simulator (training: no card is charged)' },
      ],
      requiredWhen: switchedOn(POS),
    },
    {
      key: POS,
      path: 'baseUrl',
      label: 'Pine Labs address',
      kind: 'url',
      https: true,
      placeholder: 'https://www.plutuscloudserviceuat.in:8201',
      when: posBy('pinelabs'),
      group: 'Pine Labs',
    },
    { key: POS, path: 'merchantId', label: 'Merchant id', kind: 'text', when: posBy('pinelabs') },
    { key: POS, path: 'userId', label: 'User id', kind: 'text', when: posBy('pinelabs') },
    {
      key: POS,
      path: 'uploadPath',
      label: 'Upload path',
      kind: 'text',
      placeholder: '/API/CloudBasedIntegration/V1/UploadBilledTransaction',
      when: posBy('pinelabs'),
    },
    {
      key: POS,
      path: 'statusPath',
      label: 'Status path',
      kind: 'text',
      placeholder: '/API/CloudBasedIntegration/V1/GetCloudBasedTxnStatus',
      when: posBy('pinelabs'),
    },
    {
      key: POS,
      path: 'cancelPath',
      label: 'Cancel path',
      kind: 'text',
      placeholder: '/API/CloudBasedIntegration/V1/CancelTransaction',
      when: posBy('pinelabs'),
    },
    {
      key: POS,
      path: 'paymentModes',
      label: 'Payment mode codes (mode = code)',
      kind: 'map',
      when: posBy('pinelabs'),
      hint: 'Defaults: all = 0, card = 1, upi = 10.',
    },
    {
      key: POS,
      path: 'pendingResponseCodes',
      label: 'Codes that mean “still waiting”',
      kind: 'list',
      numeric: true,
      when: posBy('pinelabs'),
      hint: 'Default 1001. One per line.',
    },
    {
      key: POS,
      path: 'autoCancelMinutes',
      label: 'Terminal cancels an unpaid sale after (minutes)',
      kind: 'number',
      defaultNumber: 5,
      min: 1,
      max: 30,
      hint: 'At most 30: HC360 asks the terminal for no longer.',
    },
    {
      key: POS,
      path: 'terminals',
      label: 'Terminals',
      kind: 'json',
      shape: 'array',
      check: checkTerminals,
      group: 'Terminals',
      hint: 'One entry per counter, e.g. [{ "id": "OPD-1", "name": "OPD counter 1", "imei": "…", "storePosCode": "…" }]. Billing counters use the id.',
    },
    {
      key: POS,
      path: 'simulatorApproveAfterSeconds',
      label: 'Simulator approves a sale after (seconds)',
      kind: 'number',
      defaultNumber: 8,
      min: 0,
      max: 120,
      when: posBy('simulator'),
    },
    {
      key: POS,
      path: 'simulatorLoseUploadAnswer',
      label: 'Simulator loses the answer to a sale upload',
      kind: 'switch',
      when: posBy('simulator'),
      hint: 'Training only: the sale is taken but HC360 is told the call timed out, as when the terminal’s network cable is pulled.',
    },
  ],
  secrets: [
    { key: 'integrations.pos.secret', prop: 'securityToken', label: 'Security token', hint: 'Used by Pine Labs.' },
  ],
};

const TALLY = 'integrations.tally';

const tallySpec: SettingsSpec = {
  id: 'tally',
  title: 'Tally',
  intro:
    'Posts the billing day book to Tally Prime over its XML port (Tally → F1 Help → Settings → Connectivity). Tally’s port has no password.',
  prefix: TALLY,
  backgroundUsesGlobal: true,
  fields: [
    { key: TALLY, path: 'enabled', label: 'Post to Tally', kind: 'switch' },
    {
      key: TALLY,
      path: 'provider',
      label: 'Provider',
      kind: 'select',
      options: [
        { value: 'tally', label: 'Tally Prime' },
        { value: 'simulator', label: 'Simulator (training: nothing is posted)' },
      ],
      requiredWhen: switchedOn(TALLY),
    },
    {
      key: TALLY,
      path: 'url',
      label: 'Tally address',
      kind: 'url',
      placeholder: 'http://localhost:9000',
      when: when(TALLY, 'provider', 'tally'),
      hint: 'Usually the accounts computer, for example http://192.168.1.20:9000.',
    },
    {
      key: TALLY,
      path: 'companyName',
      label: 'Company',
      kind: 'text',
      hint: 'Must be open in Tally. Leave empty for the active company.',
    },
    {
      key: TALLY,
      path: 'ledgerMap',
      label: 'Ledger names (HC360 = Tally)',
      kind: 'map',
      hint: 'Only where the Tally ledger has a different name.',
    },
    { key: TALLY, path: 'costCategory', label: 'Cost category', kind: 'text', placeholder: 'Primary Cost Category' },
    {
      key: TALLY,
      path: 'batchSize',
      label: 'Vouchers per import',
      kind: 'number',
      defaultNumber: 50,
      min: 1,
      max: 500,
    },
  ],
  secrets: [],
};

const PACS = 'integrations.pacs';
const PACS_SECRET = 'integrations.pacs.secret';
const pacsBy = (...providers: string[]) => when(PACS, 'provider', ...providers);

const pacsSpec: SettingsSpec = {
  id: 'pacs',
  title: 'PACS',
  intro:
    'Finds radiology studies on the PACS (DICOMweb QIDO-RS, e.g. Orthanc or dcm4chee), shows their images in HC360 (WADO-RS) and opens them in the viewer. Cardiology sends the DICOM files of echos and other studies to it (STOW-RS). PACS sign-in details stay on the server.',
  prefix: PACS,
  fields: [
    { key: PACS, path: 'enabled', label: 'Look up studies on the PACS', kind: 'switch' },
    {
      key: PACS,
      path: 'provider',
      label: 'Provider',
      kind: 'select',
      options: [
        { value: 'dicomweb', label: 'DICOMweb' },
        { value: 'simulator', label: 'Simulator (training)' },
      ],
      requiredWhen: switchedOn(PACS),
    },
    {
      key: PACS,
      path: 'qidoUrl',
      label: 'DICOMweb address',
      kind: 'url',
      placeholder: 'http://orthanc:8042/dicom-web',
      when: pacsBy('dicomweb'),
      group: 'DICOMweb',
    },
    {
      key: PACS,
      path: 'wadoUrl',
      label: 'Image address (WADO-RS)',
      kind: 'url',
      placeholder: 'The DICOMweb address',
      when: pacsBy('dicomweb'),
      hint: 'Only when the PACS serves images at another address. Leave empty to use the DICOMweb address.',
    },
    {
      key: PACS,
      path: 'stowUrl',
      label: 'Sending address (STOW-RS)',
      kind: 'url',
      placeholder: 'The DICOMweb address',
      when: pacsBy('dicomweb'),
      hint: 'Only when the PACS takes files at another address. Leave empty to use the DICOMweb address.',
    },
    {
      key: PACS,
      path: 'authType',
      label: 'Sign-in',
      kind: 'select',
      defaultValue: 'none',
      options: [
        { value: 'none', label: 'None' },
        { value: 'basic', label: 'User name and password' },
        { value: 'bearer', label: 'Token' },
      ],
      when: pacsBy('dicomweb'),
    },
    {
      key: PACS,
      path: 'userName',
      label: 'User name',
      kind: 'text',
      when: pacsBy('dicomweb'),
      hint: 'For sign-in with a user name and password.',
    },
    {
      key: PACS,
      path: 'viewerUrlTemplate',
      label: 'Viewer link',
      kind: 'text',
      hint: "With {studyUid} or {accession}, e.g. https://pacs.local/ohif/viewer?StudyInstanceUIDs={studyUid}. A link with only {accession} also works before a study is linked, once PACS confirms the study is the patient's.",
      check: viewerLinkProblem,
    },
    { key: PACS, path: 'limit', label: 'Studies per search', kind: 'number', defaultNumber: 50, min: 1, max: 500 },
    { key: PACS, path: 'timeZone', label: 'PACS time zone', kind: 'text', placeholder: 'Asia/Kolkata' },
  ],
  secrets: [
    { key: PACS_SECRET, prop: 'password', label: 'Password', hint: 'For sign-in with a user name and password.' },
    { key: PACS_SECRET, prop: 'bearerToken', label: 'Token', hint: 'For token sign-in.' },
  ],
};

const MWL = 'integrations.mwl';

const mwlSpec: SettingsSpec = {
  id: 'mwl',
  title: 'Modality worklist',
  intro:
    'Modalities (CT, MR, X-ray, ultrasound…) read the day’s patients from HC360 over DICOM, so nobody types names or IDs at the console. Only the modalities listed below may ask, from their own IP addresses. Keep facility codes to five letters: with six, radiology accession numbers are longer than DICOM allows and are sent without them.',
  prefix: MWL,
  globalOnly: true,
  fields: [
    { key: MWL, path: 'enabled', label: 'Serve the worklist to modalities', kind: 'switch' },
    {
      key: MWL,
      path: 'aeTitle',
      label: 'Server AE title',
      kind: 'text',
      placeholder: 'HC360MWL',
      hint: 'The AE title modalities call. Set the same on each modality.',
      pattern: {
        regex: AE_TITLE,
        message: 'An AE title has 1 to 16 letters, digits, spaces, dots, dashes or underscores.',
      },
    },
    {
      key: MWL,
      path: 'port',
      label: 'Port',
      kind: 'number',
      defaultNumber: 11112,
      min: 1,
      max: 65535,
      hint: 'Open it in the server’s firewall for the modalities only (see the deployment guide).',
    },
    {
      key: MWL,
      path: 'bindAddress',
      label: 'Listen on address',
      kind: 'text',
      placeholder: '0.0.0.0',
      hint: 'Use the imaging network’s address to keep the port off other networks.',
      check: (text) =>
        typeof text === 'string' && !isIpAddress(text) ? 'Enter an IP address, such as 0.0.0.0 or 10.0.5.2.' : null,
    },
    {
      key: MWL,
      path: 'characterSet',
      label: 'Character set',
      kind: 'select',
      defaultValue: 'ISO_IR 100',
      options: [
        { value: 'ISO_IR 100', label: 'Latin-1 (ISO_IR 100), which every modality reads' },
        { value: 'ISO_IR 192', label: 'Unicode (ISO_IR 192), for names in other scripts' },
      ],
    },
    {
      key: MWL,
      path: 'maxAssociations',
      label: 'Connections at once',
      kind: 'number',
      defaultNumber: 10,
      min: 1,
      max: 64,
    },
    {
      key: MWL,
      path: 'idleTimeoutSeconds',
      label: 'Close idle connections after (seconds)',
      kind: 'number',
      defaultNumber: 60,
      min: 10,
      max: 3600,
    },
    {
      key: MWL,
      path: 'daysBack',
      label: 'Offer studies from this many days back',
      kind: 'number',
      defaultNumber: 3,
      min: 0,
      max: 30,
      hint: 'Unscheduled orders and arrivals can wait a day or two.',
    },
    {
      key: MWL,
      path: 'daysAhead',
      label: 'Offer appointments this many days ahead',
      kind: 'number',
      defaultNumber: 1,
      min: 0,
      max: 30,
    },
    {
      key: MWL,
      path: 'maxResults',
      label: 'Most patients in one answer',
      kind: 'number',
      defaultNumber: 500,
      min: 1,
      max: 1000,
    },
    {
      key: MWL,
      path: 'modalities',
      label: 'Modalities allowed to ask',
      kind: 'json',
      shape: 'array',
      check: checkWorklistModalities,
      group: 'Modalities',
      hint: 'One entry per modality, e.g. [{ "aeTitle": "CT1", "name": "CT scanner", "allowedIps": ["10.0.5.31"], "facility": "NH", "modalities": ["CT"] }]. Modalities are CR or DX for X-ray, CT, MR, US, MG, RF. The facility code may be left out when there is one facility.',
    },
  ],
  secrets: [],
};

const ICD = 'integrations.icd';
const icdBy = (...providers: string[]) => when(ICD, 'provider', ...providers);

const icdSpec: SettingsSpec = {
  id: 'icd',
  title: 'ICD lookup',
  intro:
    'Online ICD-11 search and ICD-10 code lookup with the WHO ICD-API, or with the simulator for training. The local ICD-10 list always works.',
  prefix: ICD,
  fields: [
    { key: ICD, path: 'enabled', label: 'Search ICD online', kind: 'switch' },
    {
      key: ICD,
      path: 'provider',
      label: 'Provider',
      kind: 'select',
      options: [
        { value: 'who', label: 'WHO ICD-API' },
        { value: 'simulator', label: 'Simulator (training: a short built-in list, no internet)' },
        { value: 'disabled', label: 'Off (local ICD-10 list only)' },
      ],
      requiredWhen: switchedOn(ICD),
    },
    {
      key: ICD,
      path: 'tokenUrl',
      label: 'Sign-in address',
      kind: 'url',
      https: true,
      placeholder: 'https://icdaccessmanagement.who.int/connect/token',
      when: icdBy('who'),
      group: 'WHO ICD-API',
    },
    {
      key: ICD,
      path: 'apiBaseUrl',
      label: 'API address',
      kind: 'url',
      https: true,
      placeholder: 'https://id.who.int',
      when: icdBy('who'),
    },
    {
      key: ICD,
      path: 'icd11Release',
      label: 'ICD-11 release',
      kind: 'text',
      placeholder: '2025-01',
      when: icdBy('who'),
    },
    { key: ICD, path: 'icd10Release', label: 'ICD-10 release', kind: 'text', placeholder: '2019', when: icdBy('who') },
    {
      key: ICD,
      path: 'language',
      label: 'Language',
      kind: 'text',
      placeholder: 'en',
      when: icdBy('who'),
      pattern: { regex: /^[a-z]{2}(-[A-Za-z]{2})?$/, message: 'Use a code such as en.' },
    },
    {
      key: ICD,
      path: 'cacheHours',
      label: 'Keep answers for (hours)',
      kind: 'number',
      defaultNumber: 24,
      min: 1,
      max: 720,
      when: icdBy('who'),
    },
  ],
  secrets: [
    {
      key: 'integrations.icd.secret',
      prop: 'clientId',
      label: 'Client id',
      hint: 'From the WHO ICD-API access portal.',
    },
    { key: 'integrations.icd.secret', prop: 'clientSecret', label: 'Client secret' },
  ],
};

const IRP = 'integrations.irp';
const IRP_SECRET = 'integrations.irp.secret';
const irpBy = (...providers: string[]) => when(IRP, 'provider', ...providers);

const irpSpec: SettingsSpec = {
  id: 'irp',
  title: 'E-invoice portal (IRP)',
  intro:
    'Ask the Invoice Registration Portal for the IRN of B2B invoices and notes, cancel IRNs within 24 hours, and generate e-way bills, through the NIC e-invoice API directly or a GST suvidha provider. Credentials are per GSTIN: set them at each facility. The simulator is for training servers only.',
  prefix: IRP,
  fields: [
    { key: IRP, path: 'enabled', label: 'Ask the portal for IRNs', kind: 'switch' },
    {
      key: IRP,
      path: 'provider',
      label: 'Provider',
      kind: 'select',
      options: [
        { value: 'nic', label: 'NIC e-invoice API (encrypted)' },
        { value: 'gsp', label: 'GST suvidha provider (NIC API passed through)' },
        { value: 'simulator', label: 'Simulator (training: made-up IRNs)' },
      ],
      requiredWhen: switchedOn(IRP),
    },
    {
      key: IRP,
      path: 'baseUrl',
      label: 'API address',
      kind: 'url',
      https: true,
      placeholder: 'https://einv-apisandbox.nic.in',
      when: irpBy('nic', 'gsp'),
    },
    {
      key: IRP,
      path: 'authPath',
      label: 'Sign-in path',
      kind: 'text',
      placeholder: '/eivital/v1.04/auth',
      when: irpBy('nic', 'gsp'),
    },
    {
      key: IRP,
      path: 'invoicePath',
      label: 'Invoice path',
      kind: 'text',
      placeholder: '/eicore/v1.03/Invoice',
      when: irpBy('nic', 'gsp'),
    },
    {
      key: IRP,
      path: 'ewayBillPath',
      label: 'E-way bill path',
      kind: 'text',
      placeholder: '/eiewb/v1.03/ewaybill',
      when: irpBy('nic', 'gsp'),
    },
    { key: IRP, path: 'encrypt', label: 'Encrypt as NIC requires', kind: 'switch', when: irpBy('gsp') },
  ],
  secrets: [
    { key: IRP_SECRET, prop: 'clientId', label: 'Client id', hint: 'Issued by NIC or the GSP.' },
    { key: IRP_SECRET, prop: 'clientSecret', label: 'Client secret' },
    {
      key: IRP_SECRET,
      prop: 'userName',
      label: 'API user',
      hint: 'The API user created on the e-invoice portal for this GSTIN.',
    },
    { key: IRP_SECRET, prop: 'password', label: 'API password' },
    {
      key: IRP_SECRET,
      prop: 'publicKeyPem',
      label: "NIC's public key (PEM)",
      hint: 'For the NIC API: the key NIC publishes, pasted whole. Not needed for most GSPs.',
    },
  ],
};

const BIOMETRIC = 'integrations.biometric';

const biometricSpec: SettingsSpec = {
  id: 'biometric',
  title: 'Biometric attendance',
  intro:
    'Reads punches from attendance terminals that cannot send them to HC360: ZKTeco, eSSL and compatible terminals on TCP port 4370. Only attendance records and the clock are read, never fingerprints or faces. Terminals that send their punches (ADMS) need none of this. Register each terminal in HR › Attendance terminals.',
  prefix: BIOMETRIC,
  fields: [
    { key: BIOMETRIC, path: 'enabled', label: 'Read attendance terminals', kind: 'switch' },
    {
      key: BIOMETRIC,
      path: 'provider',
      label: 'Provider',
      kind: 'select',
      options: [
        { value: 'zkteco', label: 'ZKTeco / eSSL terminals (TCP 4370)' },
        { value: 'simulator', label: 'Simulator (training: punch from HR › Attendance terminals)' },
      ],
      requiredWhen: switchedOn(BIOMETRIC),
    },
    {
      key: BIOMETRIC,
      path: 'timeoutSeconds',
      label: 'Give a terminal up to (seconds)',
      kind: 'number',
      defaultNumber: 30,
      min: 5,
      max: 300,
      when: when(BIOMETRIC, 'provider', 'zkteco'),
      hint: 'For connecting and reading every punch it holds.',
    },
  ],
  secrets: [
    {
      key: 'integrations.biometric.secret',
      prop: 'commKey',
      label: 'Communication key (COMM Key)',
      hint: 'The number set in each terminal’s menu under Comm. settings, 0 to 999999. Leave it empty when the terminals have none.',
    },
  ],
};

const LAB = 'integrations.lab';

const labSpec: SettingsSpec = {
  id: 'lab',
  title: 'Laboratory equipment',
  intro:
    'Exchanges results and orders with analysers (HL7 v2 over MLLP, or ASTM). Set up each analyser’s connection, a network port or a serial port through a lab agent, in Lab setup › Analysers › Connection. Changes apply within a minute.',
  prefix: LAB,
  globalOnly: true,
  fields: [
    { key: LAB, path: 'enabled', label: 'Exchange results and orders with analysers', kind: 'switch' },
    {
      key: LAB,
      path: 'bindAddress',
      label: 'Listen on address',
      kind: 'text',
      placeholder: '0.0.0.0',
      hint: 'Use the lab network address to keep analyser ports off other networks.',
    },
    {
      key: LAB,
      path: 'maxMessageKilobytes',
      label: 'Largest message (KB)',
      kind: 'number',
      defaultNumber: 1024,
      min: 16,
      max: 16_384,
    },
    {
      key: LAB,
      path: 'idleTimeoutSeconds',
      label: 'Close idle network connections after (seconds)',
      kind: 'number',
      defaultNumber: 300,
      min: 30,
      max: 86_400,
    },
    {
      key: LAB,
      path: 'maxConnectionsPerInstrument',
      label: 'Connections per analyser',
      kind: 'number',
      defaultNumber: 4,
      min: 1,
      max: 32,
    },
    { key: LAB, path: 'timeZone', label: 'Analyser time zone', kind: 'text', placeholder: 'Asia/Kolkata' },
  ],
  secrets: [],
};

const LABELS = 'integrations.labels';

const labelsSpec: SettingsSpec = {
  id: 'labels',
  title: 'Barcode labels',
  intro:
    'Each workstation chooses its label and wristband printers in HC360 Desktop, under Printers on this computer. For a ZPL or TSPL printer the server writes the printer commands; HC360 Desktop sends them to the printer. For training, the simulator prints nothing: each label shows in the print dialog, and the jobs are kept under Simulator.',
  prefix: LABELS,
  fields: [
    {
      key: LABELS,
      path: 'provider',
      label: 'Labels go to',
      kind: 'select',
      defaultValue: 'printers',
      options: [
        { value: 'printers', label: 'The workstations’ label and wristband printers' },
        { value: 'simulator', label: 'Simulator (training: nothing prints, labels show on screen)' },
      ],
    },
  ],
  secrets: [],
};

const AADHAAR = 'integrations.aadhaar';
const AADHAAR_SECRET = 'integrations.aadhaar.secret';
const throughUidai = when(AADHAAR, 'provider', 'uidai');
const AUA_CODE = { regex: /^[A-Za-z0-9]{1,10}$/, message: 'Up to 10 letters or digits, as the ASA gives it.' };

const aadhaarSpec: SettingsSpec = {
  id: 'aadhaar',
  title: 'Aadhaar authentication',
  intro:
    'Checks a patient’s identity with their Aadhaar fingerprint (patient record › Identity), under the hospital’s AUA licence through its authentication service agency (ASA), which gives every value below. Each workstation that checks needs HC360 Desktop and a UIDAI-certified fingerprint reader (a registered device) with its RD service. The licence keys and the signing certificate stay on the server.',
  prefix: AADHAAR,
  fields: [
    { key: AADHAAR, path: 'enabled', label: 'Check identities with Aadhaar fingerprints', kind: 'switch' },
    {
      key: AADHAAR,
      path: 'provider',
      label: 'Provider',
      kind: 'select',
      options: [
        { value: 'uidai', label: 'UIDAI (Aadhaar Auth API 2.5, through the ASA)' },
        { value: 'simulator', label: 'Simulator (training: nothing goes to UIDAI)' },
      ],
      requiredWhen: switchedOn(AADHAAR),
    },
    {
      key: AADHAAR,
      path: 'authUrl',
      label: 'ASA address',
      kind: 'url',
      https: true,
      placeholder: 'https://asa.example.in/2.5/{ac}/{uid0}/{uid1}/{asalk}',
      when: throughUidai,
      requiredWhen: throughUidai,
      hint: 'As the ASA gives it. {ac}, {uid0}, {uid1} and {asalk} are filled in for each check.',
    },
    {
      key: AADHAAR,
      path: 'auaCode',
      label: 'AUA code',
      kind: 'text',
      pattern: AUA_CODE,
      when: throughUidai,
      requiredWhen: throughUidai,
    },
    {
      key: AADHAAR,
      path: 'subAuaCode',
      label: 'Sub-AUA code',
      kind: 'text',
      pattern: AUA_CODE,
      when: throughUidai,
      requiredWhen: throughUidai,
      hint: 'The hospital’s own code when it is a sub-AUA; when the hospital is the AUA, its AUA code again.',
    },
    {
      key: AADHAAR,
      path: 'environment',
      label: 'UIDAI environment',
      kind: 'select',
      defaultValue: 'P',
      options: [
        { value: 'P', label: 'Production (P)' },
        { value: 'PP', label: 'Pre-production (PP)' },
        { value: 'S', label: 'Staging (S)' },
      ],
      hint: 'The one the licence is for: readers encrypt each fingerprint for it.',
    },
    {
      key: AADHAAR,
      path: 'fingerData',
      label: 'Fingerprint data',
      kind: 'select',
      defaultValue: 'FMR,FIR',
      options: [
        { value: 'FMR,FIR', label: 'Minutiae and image (FMR, FIR)' },
        { value: 'FMR', label: 'Minutiae (FMR)' },
        { value: 'FIR', label: 'Image (FIR)' },
      ],
      group: 'Fingerprint readers',
      hint: 'Change only if the ASA asks.',
    },
    {
      key: AADHAAR,
      path: 'fingerCount',
      label: 'Fingers per check',
      kind: 'number',
      defaultNumber: 1,
      min: 1,
      max: 2,
    },
    {
      key: AADHAAR,
      path: 'captureTimeoutSeconds',
      label: 'The reader waits for a finger (seconds)',
      kind: 'number',
      defaultNumber: 15,
      min: 5,
      max: 60,
    },
    {
      key: AADHAAR,
      path: 'registeredDeviceTid',
      label: 'Registered device code (tid)',
      kind: 'text',
      placeholder: 'registered',
      pattern: { regex: /^[A-Za-z]{1,16}$/, message: 'Use letters only, such as registered.' },
      when: throughUidai,
      group: 'Advanced',
      hint: 'Change only if the ASA asks: UIDAI answers 520 to a value it does not take.',
    },
    {
      key: AADHAAR,
      path: 'timeoutSeconds',
      label: 'Give UIDAI up to (seconds)',
      kind: 'number',
      defaultNumber: 20,
      min: 5,
      max: 60,
      when: throughUidai,
    },
    {
      key: AADHAAR,
      path: 'uidaiCertificate',
      label: 'UIDAI signing certificate (PEM)',
      kind: 'textarea',
      when: throughUidai,
      pattern: {
        regex: /^-----BEGIN CERTIFICATE-----[\s\S]+-----END CERTIFICATE-----\s*$/,
        message: 'Paste the certificate from -----BEGIN CERTIFICATE----- to -----END CERTIFICATE-----.',
      },
      hint: 'From the ASA. Once it is set, an answer UIDAI did not sign with it is refused.',
    },
  ],
  secrets: [
    { key: AADHAAR_SECRET, prop: 'licenceKey', label: 'AUA licence key' },
    {
      key: AADHAAR_SECRET,
      prop: 'asaLicenceKey',
      label: 'ASA licence key',
      hint: 'Goes into the ASA address as {asalk}.',
    },
    {
      key: AADHAAR_SECRET,
      prop: 'signingCertificate',
      label: 'AUA signing certificate (.pfx, base64)',
      hint: 'The certificate HC360 signs each request with, and its private key. In PowerShell: [Convert]::ToBase64String([IO.File]::ReadAllBytes("aua.pfx")).',
    },
    { key: AADHAAR_SECRET, prop: 'signingCertificatePassword', label: 'Signing certificate password' },
  ],
};

/** Integrations with settings. */
export const INTEGRATION_SETTINGS: Partial<Record<IntegrationName, SettingsSpec>> = {
  sms: smsSpec,
  whatsapp: whatsAppSpec,
  email: emailSpec,
  payment: paymentSpec,
  pos: posSpec,
  tally: tallySpec,
  pacs: pacsSpec,
  mwl: mwlSpec,
  lab: labSpec,
  labels: labelsSpec,
  icd: icdSpec,
  biometric: biometricSpec,
  aadhaar: aadhaarSpec,
  irp: irpSpec,
};

const OFFSITE = 'backup.offsite';
const OFFSITE_SECRET = 'backup.offsite.secret';
const offsiteOn = switchedOn(OFFSITE);

/**
 * The off-site store's address is its https origin alone, as the server checks: the bucket, the folder and the key are
 * set apart, and a key in the address would be logged with it.
 */
export function offsiteEndpointProblem(value: unknown): string | null {
  if (typeof value !== 'string') {
    return null;
  }
  try {
    const url = new URL(value);
    return url.pathname === '/' && !url.search && !url.hash
      ? null
      : 'Enter the store’s address alone, such as https://s3.ap-south-1.amazonaws.com: the bucket and the folder are set below.';
  } catch {
    return null;
  }
}

/**
 * The off-site copy of the backups (DEPLOYMENT.md section 8): an S3-compatible bucket outside the building, for the whole
 * hospital, and the access key the uploads are signed with. The server uploads each verified backup within 15 minutes.
 */
export const BACKUP_OFFSITE_SETTINGS: SettingsSpec = {
  id: 'backup-offsite',
  title: 'Off-site copy',
  intro:
    'Every verified backup is uploaded to a bucket outside the building (AWS Mumbai or Hyderabad, OCI, or any S3-compatible store in India), encrypted as it is on the server, and locked there so that nobody can delete it for the days set. Use an access key that may upload but not delete. A change here waits for a second administrator.',
  prefix: OFFSITE,
  globalOnly: true,
  fields: [
    {
      key: OFFSITE,
      path: 'enabled',
      label: 'Upload the backups off site',
      kind: 'switch',
      hint: 'The server that runs the background jobs uploads each new backup within 15 minutes, and goes on where it stopped after a failure.',
    },
    {
      key: OFFSITE,
      path: 'endpoint',
      label: 'Store address',
      kind: 'url',
      https: true,
      placeholder: 'https://s3.ap-south-1.amazonaws.com',
      when: offsiteOn,
      requiredWhen: offsiteOn,
      check: offsiteEndpointProblem,
      hint: 'The store’s https address alone. AWS Mumbai is https://s3.ap-south-1.amazonaws.com and Hyderabad https://s3.ap-south-2.amazonaws.com; OCI is https://<namespace>.compat.objectstorage.ap-mumbai-1.oraclecloud.com.',
    },
    {
      key: OFFSITE,
      path: 'region',
      label: 'Region',
      kind: 'text',
      placeholder: 'ap-south-1',
      when: offsiteOn,
      requiredWhen: offsiteOn,
      pattern: {
        regex: /^[a-z0-9][a-z0-9-]{1,39}$/,
        message: 'The region as the store names it, in lower case, such as ap-south-1 or ap-mumbai-1.',
      },
    },
    {
      key: OFFSITE,
      path: 'bucket',
      label: 'Bucket',
      kind: 'text',
      when: offsiteOn,
      requiredWhen: offsiteOn,
      pattern: {
        regex: /^[a-z0-9][a-z0-9.-]{1,61}[a-z0-9]$/,
        message: '3 to 63 lower-case letters, digits, dots or hyphens, starting and ending with a letter or digit.',
      },
      hint: 'Created with Object Lock and versioning on, as the deployment guide says.',
    },
    {
      key: OFFSITE,
      path: 'prefix',
      label: 'Folder in the bucket',
      kind: 'text',
      placeholder: 'hc360/',
      when: offsiteOn,
      pattern: {
        regex: /^(?!\/)[A-Za-z0-9._/-]{0,200}$/,
        message: 'Letters, digits, dots, hyphens, underscores and slashes, not starting with a slash.',
      },
      hint: 'Put before each backup’s file name. The access key’s policy can be limited to it.',
    },
    {
      key: OFFSITE,
      path: 'pathStyle',
      label: 'Bucket in the path (path-style addresses)',
      kind: 'switch',
      when: offsiteOn,
      hint: 'On for OCI and MinIO-based stores, and for a bucket with dots in its name; off for AWS.',
    },
    {
      key: OFFSITE,
      path: 'retainDays',
      label: 'Lock each copy for (days)',
      kind: 'number',
      defaultNumber: 35,
      min: 0,
      max: 3650,
      when: offsiteOn,
      hint: 'S3 Object Lock in compliance mode: nobody, not even the store’s own administrator, deletes or overwrites a copy before then. 0 uploads without a lock, for a store that locks the whole bucket instead (OCI’s retention rules).',
    },
    {
      key: OFFSITE,
      path: 'backfillDays',
      label: 'Also upload older backups from the last (days)',
      kind: 'number',
      defaultNumber: 7,
      min: 0,
      max: 365,
      when: offsiteOn,
      hint: 'After the newest backup, the older ones not yet off site that were made within this many days, newest first.',
    },
  ],
  secrets: [
    { key: OFFSITE_SECRET, prop: 'accessKeyId', label: 'Access key ID' },
    {
      key: OFFSITE_SECRET,
      prop: 'secretAccessKey',
      label: 'Secret access key',
      hint: 'Enter both. Use a key that may upload but not delete; the deployment guide has the policy to give it.',
    },
  ],
};

const SPEECH = 'ai.speech';
const whisper = when(SPEECH, 'provider', 'whisper');
const OPENAI = 'ai.openai';
const anthropic = when('ai.provider', undefined, 'anthropic');
const openAi = when('ai.provider', undefined, 'openai');
/** The OpenAI-compatible server is switched on as the model inside the hospital (beside Anthropic, or chosen). */
const localServer = when(OPENAI, 'local', 'true');
/** The OpenAI-compatible server is the chosen provider, or, beside Anthropic, the model inside the hospital. */
const anthropicOrServer = when('ai.provider', undefined, 'anthropic', 'openai');

/** AI settings (docs/modules/ai.md): per facility, falling back to all facilities. */
export const AI_SETTINGS: SettingsSpec = {
  id: 'ai',
  title: 'AI assistant',
  intro:
    'AI is off until you turn it on. Everyday voice and typed commands work without it; AI only helps with commands the built-in rules do not understand, and with structuring dictated notes. It uses Anthropic’s cloud service, or an OpenAI-compatible server, which can run inside the hospital. A cloud service gets text only under the facility’s AI processing agreement, only with a patient’s record open, and never for a restricted or confidential patient; a server inside the hospital takes the rest, or it is refused.',
  prefix: 'ai.',
  fields: [
    {
      key: 'ai.enabled',
      label: 'Allow AI help',
      kind: 'switch',
      hint: 'Names, UHIDs and phone numbers are removed from text before it is sent to the AI provider.',
    },
    {
      key: 'ai.provider',
      label: 'AI provider',
      kind: 'select',
      defaultValue: 'anthropic',
      options: [
        { value: 'anthropic', label: 'Anthropic Claude' },
        { value: 'openai', label: 'OpenAI-compatible server (in the hospital, or Azure OpenAI)' },
        { value: 'disabled', label: 'Off' },
      ],
      hint: 'Anthropic is a cloud service. An OpenAI-compatible server (vLLM, llama.cpp server or Ollama) can run inside the hospital, so that text does not leave it.',
    },
    {
      key: 'ai.processingAgreement',
      label: 'AI processing agreement recorded',
      kind: 'switch',
      hint: 'On once the hospital, or this facility, has a data processing agreement with the AI services outside the hospital. Until then no text goes to a cloud AI service and no dictation to the speech service; a server inside the hospital needs none. Turning it on waits for a second administrator.',
    },
    {
      key: 'ai.cloudWithoutPatient',
      label: 'Send text with no patient open to the cloud service',
      kind: 'switch',
      when: anthropicOrServer,
      hint: 'Names are removed only for the patient whose record is open, so a name typed with no record open would reach the cloud service. Off, such text goes to the server inside the hospital, or is refused. Turning it on waits for a second administrator.',
    },
    {
      key: 'ai.model',
      label: 'Model',
      kind: 'text',
      placeholder: 'claude-opus-5-5',
      when: anthropic,
      pattern: { regex: /^[a-z0-9][a-z0-9.-]{1,63}$/, message: 'Use a model id such as claude-opus-5-5.' },
    },
    {
      key: 'ai.timeoutSeconds',
      label: 'Time limit (seconds)',
      kind: 'number',
      defaultNumber: 90,
      min: 10,
      max: 300,
      when: anthropic,
    },
    {
      key: OPENAI,
      path: 'baseUrl',
      label: 'Server address',
      kind: 'url',
      https: true,
      localHttp: true,
      placeholder: 'https://llm.hospital.lan/v1',
      group: 'OpenAI-compatible server',
      when: anthropicOrServer,
      requiredWhen: [openAi, localServer],
      check: aiServerAddressProblem,
      hint: 'The server’s address without /chat/completions, usually ending in /v1; for Azure OpenAI, https://<resource>.openai.azure.com/openai/v1. Notes are clinical text, so it must be https, except http://localhost for a server on the HC360 server itself. With Anthropic chosen, set one up only as the model inside the hospital.',
    },
    {
      key: OPENAI,
      path: 'model',
      label: 'Model',
      kind: 'text',
      when: anthropicOrServer,
      requiredWhen: [openAi, localServer],
      pattern: {
        regex: /^[A-Za-z0-9][A-Za-z0-9._:/-]{0,127}$/,
        message: 'Use the model name as the server lists it: letters, digits and . _ : / -',
      },
      hint: 'As the server names it (its /v1/models list); for Azure OpenAI, the deployment name.',
    },
    {
      key: OPENAI,
      path: 'timeoutSeconds',
      label: 'Time limit (seconds)',
      kind: 'number',
      defaultNumber: 90,
      min: 10,
      max: 300,
      when: anthropicOrServer,
    },
    {
      key: OPENAI,
      path: 'local',
      label: 'Runs inside the hospital (local model)',
      kind: 'switch',
      when: anthropicOrServer,
      hint: 'Only for a server on the hospital’s own network, never Azure OpenAI or another outside service: the server refuses it unless the address is a private IP address (10.x, 172.16–31.x, 192.168.x, 127.x), a name with no dot, or a name ending in .local, .lan or .internal. Text sent to it does not leave the hospital, so it needs no processing agreement and takes what a cloud service may not have: text with no patient open, and restricted or confidential patients’ text. With Anthropic chosen, it takes only those.',
    },
    {
      key: SPEECH,
      path: 'provider',
      label: 'Speech-to-text for browsers',
      kind: 'select',
      defaultValue: 'none',
      group: 'Voice in browsers',
      options: [
        { value: 'none', label: 'Off (HC360 Desktop dictates offline)' },
        { value: 'whisper', label: 'Whisper-compatible server' },
      ],
      hint: 'HC360 Desktop always dictates with offline Windows speech. Browsers and tablets need a speech server.',
    },
    {
      key: SPEECH,
      path: 'url',
      label: 'Transcription address',
      kind: 'url',
      https: true,
      localHttp: true,
      placeholder: 'https://stt.lan:8000/v1/audio/transcriptions',
      when: whisper,
      requiredWhen: whisper,
      hint: 'An OpenAI-compatible /audio/transcriptions address, for example an on-premises faster-whisper server. Dictation is patient information, so it is sent only over https (or to http://localhost, a server on the HC360 server itself), and only while AI features are on.',
    },
    { key: SPEECH, path: 'model', label: 'Speech model', kind: 'text', placeholder: 'whisper-1', when: whisper },
    {
      key: SPEECH,
      path: 'language',
      label: 'Spoken language',
      kind: 'text',
      placeholder: 'en',
      when: whisper,
      pattern: { regex: /^[a-z]{2}$/, message: 'Use a two-letter code such as en or hi.' },
    },
    {
      key: SPEECH,
      path: 'timeoutSeconds',
      label: 'Speech time limit (seconds)',
      kind: 'number',
      defaultNumber: 120,
      min: 10,
      max: 600,
      when: whisper,
    },
    {
      key: 'ai.limits',
      path: 'perUserPerHour',
      label: 'AI requests per person per hour',
      kind: 'number',
      defaultNumber: 60,
      min: 1,
      max: 10_000,
      group: 'Limits',
    },
    {
      key: 'ai.limits',
      path: 'perUserPerDay',
      label: 'AI requests per person per day',
      kind: 'number',
      defaultNumber: 300,
      min: 1,
      max: 100_000,
    },
  ],
  secrets: [
    { key: 'ai.anthropic.secret', prop: 'apiKey', label: 'Anthropic API key', hint: 'Read only while AI is on.' },
    {
      key: 'ai.openai.secret',
      prop: 'apiKey',
      label: 'OpenAI-compatible server key',
      hint: 'Sent as a bearer key, and read only while AI is on. A server in the hospital may need none.',
    },
    {
      key: 'ai.speech.secret',
      prop: 'apiKey',
      label: 'Speech server key',
      hint: 'Optional bearer key for the speech server.',
    },
  ],
};
