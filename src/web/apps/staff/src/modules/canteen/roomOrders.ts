import { queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';
import type { DietCategory } from '@/modules/dietary/api';
import type { FoodPreference } from '@/modules/dietary/rules';

// Food ordered from the beds' QR codes (CAN-05): the administrators' codes for the beds, and the canteen's board of the
// orders placed with them. Delivering an order charges it to the patient's in-patient account.

export type RoomOrderStatus = 'Placed' | 'Accepted' | 'OnTheWay' | 'Delivered' | 'Cancelled';
export type RoomOrderFor = 'Patient' | 'Attendant';
export type RoomOrderCancellation = 'Orderer' | 'Kitchen' | 'NotAccepted' | 'StayEnded';
export type RoomOrderView = 'Open' | 'Delivered' | 'Cancelled';

export const ROOM_ORDER_STATUS_LABEL: Record<RoomOrderStatus, string> = {
  Placed: 'New',
  Accepted: 'Being made',
  OnTheWay: 'On the way',
  Delivered: 'Delivered',
  Cancelled: 'Cancelled',
};

export const ROOM_ORDER_FOR_LABEL: Record<RoomOrderFor, string> = {
  Patient: 'For the patient',
  Attendant: 'For the attendant',
};

export const CANCELLATION_LABEL: Record<RoomOrderCancellation, string> = {
  Orderer: 'Cancelled from the room',
  Kitchen: 'Cancelled by the canteen',
  NotAccepted: 'Not accepted at the bed',
  StayEnded: 'The stay ended',
};

/** Where an order goes: the patient's ward, room and bed. */
export interface RoomOrderPlace {
  wardId: string | null;
  wardName: string | null;
  roomNumber: string | null;
  bedLabel: string | null;
  isIsolation: boolean;
}

/** The diet in force for the patient, on an order for the patient. */
export interface RoomOrderDietDto {
  dietName: string;
  category: DietCategory;
  preference: FoodPreference;
  restrictions: string[];
  allergyNotes: string | null;
  /** Not a regular diet: check the food against it with the ward before serving it. */
  check: boolean;
}

export interface RoomOrderLineDto {
  id: string;
  menuItemId: string;
  itemName: string;
  quantity: number;
  unitPrice: number;
  gstRate: number;
  priceIncludesGst: boolean;
  /** The menu amount of the line, GST included. */
  amount: number;
  /** What delivering it charged the stay; null until then. */
  chargedAmount: number | null;
}

export interface RoomOrderDto {
  id: string;
  orderNumber: string;
  status: RoomOrderStatus;
  for: RoomOrderFor;
  placedAt: string;
  businessDate: string;
  admissionId: string;
  admissionNumber: string | null;
  patientId: string;
  uhid: string | null;
  /** Initials only, for a restricted (VIP) patient the reader may not open. */
  patientName: string;
  /** Where the patient is now. */
  deliverTo: RoomOrderPlace;
  /** The bed the order came from, when the patient has moved since. */
  orderedFrom: RoomOrderPlace | null;
  notes: string | null;
  amount: number;
  chargedAmount: number | null;
  diet: RoomOrderDietDto | null;
  acceptedAt: string | null;
  dispatchedAt: string | null;
  deliveredAt: string | null;
  deliveredByName: string | null;
  cancelledAt: string | null;
  cancelledAs: RoomOrderCancellation | null;
  cancelReason: string | null;
  cancelledByName: string | null;
  lines: RoomOrderLineDto[];
  version: number;
}

/** A bed's QR code: `url` is what the code holds, null while the portal's address is not set. */
export interface RoomQrCodeDto {
  id: string;
  url: string | null;
  isActive: boolean;
  issuedAt: string;
  version: number;
}

export interface RoomQrBedDto {
  bedId: string;
  bedLabel: string;
  wardId: string;
  wardName: string;
  roomNumber: string | null;
  /** An ICU, HDU or neonatal bed, where food is not usually ordered to the bed. */
  isCriticalCare: boolean;
  isIsolation: boolean;
  code: RoomQrCodeDto | null;
}

export interface RoomQrListDto {
  /** Whether the patient portal's address (`portal.baseUrl`) is set: without it a code has no address to print. */
  portalReady: boolean;
  beds: RoomQrBedDto[];
}

export interface CancelRoomOrderRequest {
  reason: string;
  /** Taken to the bed and turned down there; otherwise the canteen could not make it. */
  notAccepted: boolean;
  version: number;
}

/** The longest cancellation reason the server takes (`RoomOrderRules.ReasonMaxLength`). */
export const CANCEL_REASON_MAX = 300;

export const roomOrderKeys = {
  orders: ['canteen', 'room-orders'] as const,
  list: (view: RoomOrderView, date: string | undefined) => ['canteen', 'room-orders', view, date ?? 'today'] as const,
  codes: ['canteen', 'room-qr'] as const,
  codesOf: (wardId: string | undefined) => ['canteen', 'room-qr', wardId ?? 'all'] as const,
};

export const roomOrderQueries = {
  /** The orders still to take to the beds (oldest first), or a day's delivered or cancelled ones. */
  list: (view: RoomOrderView, date?: string) =>
    queryOptions({
      queryKey: roomOrderKeys.list(view, date),
      queryFn: ({ signal }) =>
        api.get<RoomOrderDto[]>('/api/v1/canteen/room-orders', { query: { view, date }, signal }),
      // New orders arrive over the live connection; this catches up after it drops.
      refetchInterval: 60_000,
    }),
  codes: (wardId?: string) =>
    queryOptions({
      queryKey: roomOrderKeys.codesOf(wardId),
      queryFn: ({ signal }) => api.get<RoomQrListDto>('/api/v1/canteen/room-qr', { query: { wardId }, signal }),
    }),
};

export const roomOrderApi = {
  accept: (id: string, version: number) =>
    api.post<RoomOrderDto>(`/api/v1/canteen/room-orders/${id}/accept`, { version }),
  dispatch: (id: string, version: number) =>
    api.post<RoomOrderDto>(`/api/v1/canteen/room-orders/${id}/dispatch`, { version }),
  /** Hands the food over at the bed: charges each line to the patient's in-patient account. */
  deliver: (id: string, version: number) =>
    api.post<RoomOrderDto>(`/api/v1/canteen/room-orders/${id}/deliver`, { version }),
  cancel: (id: string, body: CancelRoomOrderRequest) =>
    api.post<RoomOrderDto>(`/api/v1/canteen/room-orders/${id}/cancel`, body),
  /** Makes the codes of these beds; a bed that has one keeps it. */
  generateCodes: (bedIds: string[]) => api.post<RoomQrListDto>('/api/v1/canteen/room-qr/generate', { bedIds }),
  /** A new code for the bed: the card printed with the old one stops working. */
  rotateCode: (id: string, version: number) =>
    api.post<RoomQrCodeDto>(`/api/v1/canteen/room-qr/${id}/rotate`, { version }),
  activateCode: (id: string, version: number) =>
    api.post<RoomQrCodeDto>(`/api/v1/canteen/room-qr/${id}/activate`, { version }),
  deactivateCode: (id: string, version: number) =>
    api.post<RoomQrCodeDto>(`/api/v1/canteen/room-qr/${id}/deactivate`, { version }),
};

/** "General Ward — Male · Room 12 · Bed 3", as a place is read out to whoever takes the food. */
export function placeLabel(place: Pick<RoomOrderPlace, 'wardName' | 'roomNumber' | 'bedLabel'>): string {
  return [
    place.wardName,
    place.roomNumber ? `Room ${place.roomNumber}` : null,
    place.bedLabel ? `Bed ${place.bedLabel}` : null,
  ]
    .filter(Boolean)
    .join(' · ');
}

/** The step that moves an open order on, and what its button says. */
export function nextStep(status: RoomOrderStatus): { step: 'accept' | 'dispatch' | 'deliver'; label: string } | null {
  switch (status) {
    case 'Placed':
      return { step: 'accept', label: 'Accept' };
    case 'Accepted':
      return { step: 'dispatch', label: 'Send out' };
    case 'OnTheWay':
      return { step: 'deliver', label: 'Delivered' };
    default:
      return null;
  }
}
