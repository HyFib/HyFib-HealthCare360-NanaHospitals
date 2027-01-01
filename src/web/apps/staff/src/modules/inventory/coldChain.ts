import { queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';
import { isoToIstLocal, istLocalToIso } from '@/modules/scheduling/dates';

/** The cold-chain temperature log (docs/modules/supplychain.md, Cold chain). */
const BASE = '/api/v1/inventory/cold-chain';

export const COLD_UNIT_KINDS = ['Refrigerator', 'Freezer', 'ColdRoom'] as const;
export type ColdUnitKind = (typeof COLD_UNIT_KINDS)[number];
export const coldUnitKindLabel: Record<ColdUnitKind, string> = {
  Refrigerator: 'Refrigerator (2–8 °C)',
  Freezer: 'Freezer (−25 to −15 °C)',
  ColdRoom: 'Cold room (2–8 °C)',
};

export type ColdChainCheckStatus = 'Upcoming' | 'Due' | 'Taken' | 'Missed';
export type ColdChainSlot = 'Morning' | 'Evening';
export type TemperatureSource = 'Manual' | 'Logger';

export interface ColdStorageUnitDto {
  id: string;
  storeId: string;
  storeName: string;
  code: string;
  name: string;
  kind: ColdUnitKind;
  minCelsius: number;
  maxCelsius: number;
  isActive: boolean;
  hasLogger: boolean;
  loggerKeyIssuedAt: string | null;
  lastReadingAt: string | null;
  lastCelsius: number | null;
  lastOutOfRange: boolean;
  openExcursionId: string | null;
  lastLoggerReadingAt: string | null;
  morningCheck: ColdChainCheckStatus;
  eveningCheck: ColdChainCheckStatus;
  version: number;
  /** For a unit out of use: since when (null for one in use, or out of use since before this was kept). */
  outOfUseFrom: string | null;
}

export interface SaveColdStorageUnitRequest {
  storeId: string;
  code: string;
  name: string;
  kind: ColdUnitKind;
  minCelsius: number | null;
  maxCelsius: number | null;
  isActive: boolean;
  version: number | null;
  /**
   * Why the unit is taken out of use (isActive false), and where its stock went: needed, at least
   * {@link MIN_OUT_OF_USE_REASON_LENGTH} characters, whenever a unit in use is taken out of use (an excursion open on it
   * then ends). A unit saved again while already out of use needs none.
   */
  outOfUseReason?: string | null;
}

/** A unit taken out of use needs a reason at least this long, why and where its stock went (the server refuses less). */
export const MIN_OUT_OF_USE_REASON_LENGTH = 10;

/** A reading entered by hand may have been taken up to this long ago (a night reading entered at handover). */
export const MANUAL_BACKDATE_HOURS = 12;

export interface TemperatureReadingDto {
  id: string;
  takenAt: string;
  celsius: number;
  source: TemperatureSource;
  outOfRange: boolean;
  minCelsius: number;
  maxCelsius: number;
  recordedBy: string | null;
  note: string | null;
  /** Taken while the unit was out of use: it holds nothing, and is no check nor the day's low or high. */
  whileOutOfUse: boolean;
}

export interface ColdChainExcursionDto {
  id: string;
  unitId: string;
  startedAt: string;
  endedAt: string | null;
  lowestCelsius: number;
  highestCelsius: number;
  readingsOutOfRange: number;
  minCelsius: number;
  maxCelsius: number;
  extreme: string;
  itemsAtRisk: string | null;
  /** For an excursion found in readings sent late: the cold-chain stock that had already left the store since it began, which it does not hold. */
  stockMovedOut: string | null;
  actionTaken: string | null;
  actionBy: string | null;
  actionAt: string | null;
  /** Set when the excursion ended because the unit was taken out of use (at endedAt): why, and by whom. */
  outOfUseReason: string | null;
  outOfUseBy: string | null;
  /** Batches the excursion holds (those in the store when it began, and any received while it was open), and how many still wait for a decision. */
  batchesBlocked: number;
  batchesWaiting: number;
  batches: ColdChainHeldBatchDto[];
}

/** A cold-chain medicine of a store, with the refrigerator and the rack it is kept on (none until it is given a place). */
export interface ColdStoragePlaceDto {
  storeId: string;
  storeName: string;
  itemId: string;
  itemCode: string;
  itemName: string;
  baseUnit: string;
  onHand: number;
  unitId: string | null;
  unitName: string | null;
  /** False when its refrigerator is out of use: the stock was moved, and the place needs setting again. */
  unitInUse: boolean;
  rack: string | null;
  version: number | null;
}

/** The longest name of a rack the server keeps. */
export const MAX_RACK_LENGTH = 40;

export type ColdChainHoldStatus = 'Pending' | 'Released' | 'Discarded';

export interface ColdChainHeldBatchDto {
  batchId: string;
  itemName: string;
  batchNumber: string;
  quantity: number;
  status: ColdChainHoldStatus;
  batchReleased: boolean;
  evidence: string | null;
  decidedBy: string | null;
  decidedAt: string | null;
  adjustmentId: string | null;
  /** When a release was asked for and waits for a second person. */
  releaseAskedAt: string | null;
  /** The batch now: blocked or not, why (its own quality hold or recall, another excursion's hold, a discard), and what is on it. */
  batchBlocked: boolean;
  heldFor: string | null;
  onHand: number;
}

/** Evidence a held batch is usable must be at least this long (the server refuses less). */
export const MIN_EVIDENCE_LENGTH = 10;

export interface ColdChainCheck {
  slot: ColdChainSlot;
  status: ColdChainCheckStatus;
  takenAt: string | null;
  celsius: number | null;
  recordedBy: string | null;
}

export interface ColdChainDailyRegister {
  unitId: string;
  code: string;
  name: string;
  storeName: string;
  kind: ColdUnitKind;
  date: string;
  minCelsius: number;
  maxCelsius: number;
  lowestCelsius: number | null;
  highestCelsius: number | null;
  checks: ColdChainCheck[];
  readings: TemperatureReadingDto[];
  excursions: ColdChainExcursionDto[];
}

export interface TemperatureReadingRecorded {
  id: string;
  celsius: number;
  outOfRange: boolean;
  allowedRange: string;
  excursionId: string | null;
  /** Taken while the unit was out of use: kept, marked so, holding nothing (one out of range is alerted). */
  whileOutOfUse: boolean;
}

export interface ColdChainLoggerKey {
  unitId: string;
  key: string;
  path: string;
  header: string;
}

export const coldChainKeys = {
  all: ['inventory', 'cold-chain'] as const,
};

export const coldChainQueries = {
  units: (storeId?: string) =>
    queryOptions({
      queryKey: [...coldChainKeys.all, 'units', storeId ?? null],
      queryFn: ({ signal }) => api.get<ColdStorageUnitDto[]>(`${BASE}/units`, { query: { storeId }, signal }),
      refetchInterval: 60_000,
    }),
  register: (unitId: string, date: string) =>
    queryOptions({
      queryKey: [...coldChainKeys.all, 'register', unitId, date],
      queryFn: ({ signal }) =>
        api.get<ColdChainDailyRegister>(`${BASE}/units/${unitId}/register`, { query: { date }, signal }),
    }),
  excursions: (storeId?: string, openOnly = true) =>
    queryOptions({
      queryKey: [...coldChainKeys.all, 'excursions', storeId ?? null, openOnly],
      queryFn: ({ signal }) =>
        api.get<ColdChainExcursionDto[]>(`${BASE}/excursions`, { query: { storeId, openOnly }, signal }),
    }),
  places: (storeId?: string) =>
    queryOptions({
      queryKey: [...coldChainKeys.all, 'places', storeId ?? null],
      queryFn: ({ signal }) => api.get<ColdStoragePlaceDto[]>(`${BASE}/places`, { query: { storeId }, signal }),
    }),
};

export const coldChainApi = {
  saveUnit: (id: string | null, body: SaveColdStorageUnitRequest) =>
    id ? api.put<void>(`${BASE}/units/${id}`, body) : api.post<{ id: string } | string>(`${BASE}/units`, body),
  /** The unit as it is now (each reading moves its version on): null when it is gone. */
  currentUnit: async (unit: Pick<ColdStorageUnitDto, 'id' | 'storeId'>) =>
    (await api.get<ColdStorageUnitDto[]>(`${BASE}/units`, { query: { storeId: unit.storeId } })).find(
      (u) => u.id === unit.id,
    ) ?? null,
  record: (unitId: string, body: { celsius: number; takenAt: string | null; note: string | null }) =>
    api.post<TemperatureReadingRecorded>(`${BASE}/units/${unitId}/readings`, body),
  issueLoggerKey: (unitId: string) => api.post<ColdChainLoggerKey>(`${BASE}/units/${unitId}/logger-key`, {}),
  revokeLoggerKey: (unitId: string) => api.post<void>(`${BASE}/units/${unitId}/logger-key/revoke`, {}),
  savePlace: (
    place: Pick<ColdStoragePlaceDto, 'storeId' | 'itemId' | 'version'>,
    body: { unitId: string; rack: string },
  ) => api.put<void>(`${BASE}/places/${place.storeId}/${place.itemId}`, { ...body, version: place.version }),
  recordAction: (excursionId: string, action: string) =>
    api.post<void>(`${BASE}/excursions/${excursionId}/action`, { action }),
  /** Asks a second person to release a held batch as usable (202, an approval). */
  batchUsable: (excursionId: string, batchId: string, evidence: string) =>
    api.post<unknown>(`${BASE}/excursions/${excursionId}/batches/${batchId}/usable`, { evidence }),
  /** Discards a held batch: it stays blocked and a write-off is raised for approval. */
  batchDiscard: (excursionId: string, batchId: string, note: string | null) =>
    api.post<{ adjustmentId: string | null; adjustmentNumber: string | null }>(
      `${BASE}/excursions/${excursionId}/batches/${batchId}/discard`,
      { note },
    ),
};

/**
 * A `datetime-local` value read as India time (the hospital's clock and the paper register's, whatever the workstation's
 * own clock is set to), to the minute, as the UTC instant the server takes; null when incomplete.
 */
export function localToIso(local: string): string | null {
  const iso = istLocalToIso(local);
  if (iso === null) {
    return null;
  }
  const at = new Date(iso);
  return Number.isNaN(at.getTime()) ? null : at.toISOString();
}

/** The instant as a `datetime-local` value in India time, to the minute. */
export function isoToLocal(at: Date): string {
  return isoToIstLocal(at.toISOString());
}

/** "2 to 8 °C", "−25 to −15 °C". */
export function rangeWords(min: number, max: number): string {
  return `${celsius(min, false)} to ${celsius(max)}`;
}

export function celsius(value: number, unit = true): string {
  const text = (Math.round(value * 10) / 10).toString().replace('-', '−');
  return unit ? `${text} °C` : text;
}
