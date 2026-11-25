import { todayIso } from '@hc360/core';
import { queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';
import { istDate } from '@/modules/inpatient/time';

// The mortuary (server `MortuaryEndpoints`): cold-storage slots set by the administrator, the register of bodies
// received and released, and the release slip. A patient who died here comes in only once the death is on record; a
// body leaves only to someone named, on the authority its case needs.

export type BodySource = 'InHospitalDeath' | 'BroughtDead' | 'Police';
export type BodyStatus = 'InStorage' | 'Released';
export type ReleaseTo = 'Relatives' | 'PoliceForPostMortem' | 'BodyDonation' | 'Municipality';

/** The patient's bill as the release saw it: a body is never held for dues, but dues with no approval are flagged to billing. */
export type BodyBillStatus = 'Settled' | 'DuesApproved' | 'DuesOutstanding';

export const BILL_STATUS_LABELS: Record<BodyBillStatus, string> = {
  Settled: 'Settled',
  DuesApproved: 'Dues approved by management',
  DuesOutstanding: 'Dues outstanding',
};

/** The police's clearance in parts (the server's `PoliceClearanceDetails`); the date is a calendar date. */
export interface PoliceClearance {
  station: string | null;
  caseNumber: string | null;
  officerName: string | null;
  officerNumber: string | null;
  date: string | null;
}

/** The two identifiers read from the tag on the body: its number, and the patient's UHID (or the name and age on the tag). */
export interface BodyTag {
  tagNumber: string | null;
  uhid: string | null;
  name: string | null;
  ageYears: number | null;
}

/** What the release dialog shows before the body goes (`GET /bodies/{id}/release-check`). */
export interface ReleaseCheck {
  bodyId: string;
  /** The releases that ask for the MCCD. */
  mccdRequiredFor: ReleaseTo[];
  /** Whether the death is medico-legal: marked so, the police's case, or called so by the hospital's own MCCD (never the authority then). */
  medicoLegal?: boolean;
  /** The releases that ask for the police's clearance and a witness. */
  clearanceRequiredFor?: ReleaseTo[] | null;
  mccd: { serialNumber: string; settled: boolean; words: string } | null;
  billStatus: BodyBillStatus | null;
  duesAmount: number | null;
  duesApproved: boolean;
}

export const SOURCE_LABELS: Record<BodySource, string> = {
  InHospitalDeath: 'Died in the hospital',
  BroughtDead: 'Brought dead',
  Police: 'Brought by the police',
};

export const RELEASE_LABELS: Record<ReleaseTo, string> = {
  Relatives: 'Relatives',
  PoliceForPostMortem: 'Police, for post-mortem',
  BodyDonation: 'Body donation (medical college)',
  Municipality: 'Municipality (unclaimed)',
};

export interface MortuarySlot {
  id: string;
  code: string;
  chamber: string | null;
  isActive: boolean;
  bodyId: string | null;
  bodyNumber: string | null;
  name: string | null;
  receivedAt: string | null;
  unclaimed: boolean;
  version: number;
}

export interface Body {
  id: string;
  number: string;
  patientId: string | null;
  uhid: string | null;
  source: BodySource;
  name: string;
  identified: boolean;
  sex: string | null;
  ageYears: number | null;
  diedAt: string | null;
  receivedAt: string;
  receivedByName: string;
  broughtBy: string | null;
  isMlc: boolean;
  mlcNumber: string | null;
  policeStation: string | null;
  identificationMarks: string | null;
  belongings: string | null;
  slotCode: string | null;
  status: BodyStatus;
  unclaimed: boolean;
  releasedAt: string | null;
  releasedTo: ReleaseTo | null;
  receivedBy: string | null;
  relationship: string | null;
  idProof: string | null;
  policeClearance: string | null;
  belongingsHandedOver: boolean;
  releaseNotes: string | null;
  releasedByName: string | null;
  version: number;
  /** The second member of staff who witnessed a release on the police's clearance (maker-checker, slice 9). */
  releaseWitnessName?: string | null;
  /** The police's clearance of the release, in parts (`policeClearance` is the same in one line). */
  clearance?: PoliceClearance | null;
  /** The tag read at the release, the MCCD it stood on and the bill as it saw it. */
  tagNumber?: string | null;
  tagUhid?: string | null;
  tagName?: string | null;
  tagAgeYears?: number | null;
  mccdNumber?: string | null;
  billStatus?: BodyBillStatus | null;
  duesAmount?: number | null;
}

export interface SlotInput {
  id: string | null;
  code: string;
  chamber: string | null;
  isActive: boolean;
  version: number | null;
}

export interface ReceiveBodyRequest {
  source: BodySource;
  patientId: string | null;
  name: string | null;
  identified: boolean;
  sex: string | null;
  ageYears: number | null;
  diedAt: string | null;
  broughtBy: string | null;
  isMlc: boolean;
  mlcNumber: string | null;
  policeStation: string | null;
  identificationMarks: string | null;
  belongings: string | null;
  slotId: string;
}

export interface ReleaseBodyRequest {
  to: ReleaseTo;
  receivedBy: string;
  relationship: string | null;
  idProof: string | null;
  /** Required for a medico-legal body to relatives or an unclaimed body to the municipality. */
  clearance: PoliceClearance | null;
  belongingsHandedOver: boolean;
  notes: string | null;
  version: number;
  /**
   * A second member of the mortuary staff's confirmation, given at this screen with their own user name and password;
   * required for a release on the police's clearance (`needsPoliceClearance`).
   */
  witnessConfirmationId: string | null;
  /** The two identifiers read from the body's tag, which must match the record. */
  tag: BodyTag | null;
}

export const mortuaryKeys = {
  all: ['mortuary'] as const,
  slots: () => ['mortuary', 'slots'] as const,
  releaseCheck: (id: string) => ['mortuary', 'release-check', id] as const,
  register: (status: BodyStatus | null, from: string, to: string) =>
    ['mortuary', 'register', status, from, to] as const,
};

const base = '/api/v1/mortuary';

export const mortuaryQueries = {
  slots: () =>
    queryOptions({
      queryKey: mortuaryKeys.slots(),
      queryFn: ({ signal }) => api.get<MortuarySlot[]>(`${base}/slots`, { signal }),
    }),
  releaseCheck: (id: string) =>
    queryOptions({
      queryKey: mortuaryKeys.releaseCheck(id),
      queryFn: ({ signal }) => api.get<ReleaseCheck>(`${base}/bodies/${id}/release-check`, { signal }),
    }),
  register: (status: BodyStatus | null, from: string, to: string) =>
    queryOptions({
      queryKey: mortuaryKeys.register(status, from, to),
      queryFn: ({ signal }) =>
        api.get<Body[]>(`${base}/bodies`, { query: { status: status ?? undefined, from, to }, signal }),
    }),
};

export const mortuaryApi = {
  saveSlots: (slots: SlotInput[]) => api.put<MortuarySlot[]>(`${base}/slots`, { slots }),
  get: (id: string) => api.get<Body>(`${base}/bodies/${id}`),
  receive: (request: ReceiveBodyRequest) => api.post<Body>(`${base}/bodies`, request),
  release: (id: string, request: ReleaseBodyRequest) => api.post<Body>(`${base}/bodies/${id}/release`, request),
  slip: (id: string) => `${base}/bodies/${id}/slip`,
};

export const MORTUARY_PERMISSIONS = {
  /** Receive and release bodies, and keep the register (mortuary nurses, administration). */
  manage: 'mortuary.manage',
  /** Set up the cold-storage slots (administration). */
  configure: 'mortuary.configure',
} as const;

export const MORTUARY_READERS = [MORTUARY_PERMISSIONS.manage, MORTUARY_PERMISSIONS.configure] as const;

/**
 * A release on the police's clearance: a medico-legal body to the relatives, or an unclaimed body to the municipality.
 * The clearance is recorded and a second member of the mortuary staff witnesses the release at this screen
 * (maker-checker, slice 9).
 */
/**
 * Whether the body is a medico-legal one: marked so, the police's case (brought dead, or by the police), or a death the
 * hospital's own certificate calls medico-legal (`certified`, from the release check).
 */
export const isMedicoLegal = (body: Pick<Body, 'isMlc'> & { source?: BodySource }, certified = false) =>
  body.isMlc || body.source === 'BroughtDead' || body.source === 'Police' || certified;

export const needsPoliceClearance = (
  body: Pick<Body, 'isMlc'> & { source?: BodySource },
  to: ReleaseTo | '',
  certified = false,
) => (to === 'Relatives' && isMedicoLegal(body, certified)) || to === 'Municipality';

/** Text that stands in for an answer ("N/A", "xxx", "----", "pending"): the server refuses it in the police's clearance too. */
const PLACEHOLDERS = new Set([
  'na',
  'nil',
  'nill',
  'none',
  'null',
  'tbd',
  'tba',
  'unknown',
  'pending',
  'test',
  'dummy',
  'notavailable',
  'notapplicable',
  'same',
  'asdf',
  'abc',
  'later',
  'yes',
  'no',
]);

export function isPlaceholderText(text: string) {
  const letters = text.toLowerCase().replace(/[^\p{L}\p{N}]/gu, '');
  // "xxx" and "----" stand in for an answer; "111" is a real buckle number, so a run of one character is a placeholder only in letters.
  return letters.length === 0 || (!/\p{N}/u.test(letters) && new Set(letters).size === 1) || PLACEHOLDERS.has(letters);
}

/** The police's clearance as typed in the dialog, each part a string. */
export interface ClearanceForm {
  station: string;
  caseNumber: string;
  officerName: string;
  officerNumber: string;
  date: string;
}

export const EMPTY_CLEARANCE: ClearanceForm = {
  station: '',
  caseNumber: '',
  officerName: '',
  officerNumber: '',
  date: '',
};

/** The tag as typed in the dialog. */
export interface TagForm {
  tagNumber: string;
  uhid: string;
  name: string;
  ageYears: string;
}

export const EMPTY_TAG: TagForm = { tagNumber: '', uhid: '', name: '', ageYears: '' };

/**
 * The police's clearance, part by part, as the server checks it: each part meant, none a placeholder, the date neither in the
 * future nor before the death (`notBefore`: the hospital's date of the death, or of the body's receipt where the time of death
 * is not known).
 */
export function clearanceProblems(c: ClearanceForm, notBefore?: string) {
  return {
    station:
      isPlaceholderText(c.station) || c.station.trim().length < 2
        ? 'Name the police station that cleared the body.'
        : null,
    caseNumber:
      isPlaceholderText(c.caseNumber) || !/\d/.test(c.caseNumber)
        ? 'Record the inquest or FIR number, with its digits as the police wrote it.'
        : null,
    officerName:
      isPlaceholderText(c.officerName) || !/\p{L}/u.test(c.officerName) || c.officerName.trim().length < 3
        ? 'Record the name of the police officer who cleared the body.'
        : null,
    officerNumber:
      isPlaceholderText(c.officerNumber) || !/\d/.test(c.officerNumber)
        ? "Record the officer's number (buckle, PC or phone number)."
        : null,
    date: !c.date
      ? 'Record the date of the police clearance.'
      : c.date > todayIso()
        ? 'The police clearance cannot be dated in the future.'
        : notBefore && c.date < notBefore
          ? `The police clearance cannot be dated before the death (${notBefore.split('-').reverse().join('-')}).`
          : null,
  };
}

/** The tag's two identifiers: the number, and the patient's UHID, or for a body with no patient record its name and age. */
export function tagProblems(body: Pick<Body, 'patientId' | 'ageYears'>, t: TagForm) {
  const blank = (s: string) => !s.trim();
  return {
    tagNumber: blank(t.tagNumber) ? "Read the number on the body's tag." : null,
    uhid: body.patientId !== null && blank(t.uhid) ? "Read the patient's UHID on the body's tag." : null,
    name: body.patientId === null && blank(t.name) ? 'Read the name or description on the body’s tag.' : null,
    ageYears:
      body.patientId === null && body.ageYears !== null && !/^\d{1,3}$/.test(t.ageYears.trim())
        ? "Read the age on the body's tag."
        : null,
  };
}

/** The tag as the request carries it. */
export function tagFromForm(body: Pick<Body, 'patientId'>, t: TagForm): BodyTag {
  const text = (s: string) => (s.trim() ? s.trim() : null);
  return body.patientId !== null
    ? { tagNumber: text(t.tagNumber), uhid: text(t.uhid), name: null, ageYears: null }
    : {
        tagNumber: text(t.tagNumber),
        uhid: null,
        name: text(t.name),
        ageYears: /^\d+$/.test(t.ageYears.trim()) ? Number(t.ageYears) : null,
      };
}

/** The clearance as the request carries it. */
export function clearanceFromForm(c: ClearanceForm): PoliceClearance {
  const text = (s: string) => (s.trim() ? s.trim() : null);
  return {
    station: text(c.station),
    caseNumber: text(c.caseNumber),
    officerName: text(c.officerName),
    officerNumber: text(c.officerNumber),
    date: c.date || null,
  };
}

/**
 * What the release still needs, as the server checks it: relatives give their relationship and identity proof and
 * take only an identified body, a medico-legal one only on police clearance, in parts; the police give the officer's
 * details; the municipality takes an unclaimed body on police clearance; a medico-legal body cannot be donated; a patient
 * who died here goes to relatives or for donation only once the MCCD is issued and confirmed; and every release reads the
 * body's tag. The bill is never a problem: a body is not held for dues.
 */
export function releaseProblems(
  body: Pick<Body, 'isMlc' | 'identified' | 'patientId' | 'ageYears'> &
    Partial<Pick<Body, 'source' | 'diedAt' | 'receivedAt'>>,
  input: {
    to: ReleaseTo | '';
    receivedBy: string;
    relationship: string;
    idProof: string;
    clearance: ClearanceForm;
    tag: TagForm;
    /** What the release dialog loaded: when it is known, the MCCD of a release that asks for one. */
    check?: (Pick<ReleaseCheck, 'mccdRequiredFor' | 'mccd'> & Partial<Pick<ReleaseCheck, 'medicoLegal'>>) | null;
    /** Whether a second member of staff has confirmed at this screen. */
    witnessed?: boolean;
  },
) {
  const blank = (s: string) => !s.trim();
  const certified = input.check?.medicoLegal === true;
  const wanted = needsPoliceClearance(body, input.to, certified);
  const diedOrReceived = body.diedAt ?? body.receivedAt;
  const clearance = wanted
    ? clearanceProblems(input.clearance, diedOrReceived ? istDate(diedOrReceived) : undefined)
    : null;
  const tag = tagProblems(body, input.tag);
  const mccdAsked = input.to !== '' && (input.check?.mccdRequiredFor.includes(input.to) ?? false);
  return {
    to: !input.to
      ? 'Choose who takes the body.'
      : input.to === 'BodyDonation' && isMedicoLegal(body, certified)
        ? 'A medico-legal body, or one brought dead or by the police, cannot be donated.'
        : input.to === 'Relatives' && !body.identified
          ? 'An unidentified body goes to relatives only once the police identify it.'
          : null,
    receivedBy: blank(input.receivedBy) ? 'Name who receives the body.' : null,
    relationship: input.to === 'Relatives' && blank(input.relationship) ? "Record the relative's relationship." : null,
    idProof:
      (input.to === 'Relatives' || input.to === 'PoliceForPostMortem') && blank(input.idProof)
        ? input.to === 'Relatives'
          ? 'Record their identity proof.'
          : "Record the officer's name, number and police station."
        : null,
    clearanceStation: clearance?.station ?? null,
    clearanceCaseNumber: clearance?.caseNumber ?? null,
    clearanceOfficerName: clearance?.officerName ?? null,
    clearanceOfficerNumber: clearance?.officerNumber ?? null,
    clearanceDate: clearance?.date ?? null,
    tagNumber: tag.tagNumber,
    tagUhid: tag.uhid,
    tagName: tag.name,
    tagAge: tag.ageYears,
    mccd: !mccdAsked
      ? null
      : input.check?.mccd == null
        ? 'The MCCD is not issued yet: the body goes to the relatives, or for donation, once the doctor has issued it.'
        : !input.check.mccd.settled
          ? `The MCCD (${input.check.mccd.words}) is not confirmed yet: the body goes once a second doctor has confirmed it.`
          : null,
    witness:
      wanted && !input.witnessed
        ? 'A second member of the mortuary staff witnesses this release here with their own user name and password.'
        : null,
  };
}

/** Labels typed for new slots, one per line or separated by commas, in capitals and each once. */
export function parseSlotCodes(text: string): string[] {
  return [
    ...new Set(
      text
        .split(/[\n,;]+/)
        .map((c) => c.trim().toUpperCase())
        .filter(Boolean),
    ),
  ];
}
