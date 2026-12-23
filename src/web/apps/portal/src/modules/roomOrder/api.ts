import { queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';
import { withProof } from '@/lib/proofOfWork';

// Food ordered from a bed's QR code (CAN-05): {portal}/portal/room-order/{token}. No sign-in: the token names the bed
// only, and whatever is ordered with it is charged to the stay of the patient admitted in that bed once the canteen
// hands it over. The server tells the room nothing about the patient.

export type RoomMenuCategory =
  'Breakfast' | 'Meals' | 'Snacks' | 'Beverages' | 'Juices' | 'Sweets' | 'Packaged' | 'Other';
export type RoomOrderStatus = 'Placed' | 'Accepted' | 'OnTheWay' | 'Delivered' | 'Cancelled';
export type RoomOrderFor = 'Patient' | 'Attendant';
export type RoomOrderCancellation = 'Orderer' | 'Kitchen' | 'NotAccepted' | 'StayEnded';

/** Why no order can be placed from the bed now (`PublicRoomMenu.closed`). */
export const ROOM_CLOSED_NO_PATIENT = 'noPatient';

export interface PublicMenuItem {
  id: string;
  name: string;
  category: RoomMenuCategory;
  /** The menu price of one, with or without GST as `priceIncludesGst` says. */
  price: number;
  gstRate: number;
  priceIncludesGst: boolean;
  isVeg: boolean;
  description: string | null;
  /** A packaged item the canteen has run out of. */
  soldOut: boolean;
}

export interface PublicRoomMenu {
  hospital: string;
  ward: string;
  room: string | null;
  bed: string;
  /** Why no order can be placed now ({@link ROOM_CLOSED_NO_PATIENT}); null while ordering is open. */
  closed: string | null;
  /** The most a stay's room orders may come to in a day, GST included; null for no limit. */
  dailyLimit: number | null;
  maxLines: number;
  maxQuantity: number;
  items: PublicMenuItem[];
}

export interface PlaceRoomOrderRequest {
  for: RoomOrderFor;
  lines: { menuItemId: string; quantity: number }[];
  notes: string | null;
}

export interface PublicRoomOrder {
  id: string;
  orderNumber: string;
  status: RoomOrderStatus;
  for: RoomOrderFor;
  placedAt: string;
  deliveredAt: string | null;
  cancelledAs: RoomOrderCancellation | null;
  notes: string | null;
  /** What the order comes to on the menu, GST included. */
  amount: number;
  /** What delivering it added to the bill; null until then. */
  chargedAmount: number | null;
  /** It may still be cancelled from the room: the kitchen has not taken it on. */
  canCancel: boolean;
  lines: { name: string; quantity: number; amount: number }[];
}

const segment = (value: string) => encodeURIComponent(value);
const base = (token: string) => `/api/v1/public/room-orders/${segment(token)}`;

export const roomOrderKeys = {
  menu: (token: string) => ['public', 'room-order', token, 'menu'] as const,
  order: (token: string, orderId: string) => ['public', 'room-order', token, 'order', orderId] as const,
};

/** Whether an order is over: delivered, or cancelled by whoever. Until then it can still change. */
export const isOver = (status: RoomOrderStatus) => status === 'Delivered' || status === 'Cancelled';

export const roomOrderQueries = {
  menu: (token: string) =>
    queryOptions({
      queryKey: roomOrderKeys.menu(token),
      queryFn: ({ signal }) => api.get<PublicRoomMenu>(base(token), { signal }),
      // What has sold out, and whether someone is admitted in the bed, changes through the day.
      staleTime: 60_000,
      retry: false,
    }),
  order: (token: string, orderId: string) =>
    queryOptions({
      queryKey: roomOrderKeys.order(token, orderId),
      queryFn: ({ signal }) => api.get<PublicRoomOrder>(`${base(token)}/orders/${segment(orderId)}`, { signal }),
      retry: false,
      // An order on its way is looked at again every half minute; a delivered or cancelled one no more.
      refetchInterval: (query) => {
        const status = query.state.data?.status;
        return (status && isOver(status)) || query.state.error ? false : 30_000;
      },
    }),
};

export const roomOrderApi = {
  /**
   * Places an order. It asks for a proof of work (SRS SEC-06, lib/proofOfWork): the card at the bed is open to anyone
   * who sees it. `onSlow` says when the check takes longer than usual, for "Checking your browser…".
   */
  place: (token: string, body: PlaceRoomOrderRequest, onSlow?: (slow: boolean) => void) =>
    withProof('roomorder', (headers) => api.post<PublicRoomOrder>(`${base(token)}/orders`, body, { headers }), {
      onSlow,
    }),
  /** Cancels an order the kitchen has not taken on yet. */
  cancel: (token: string, orderId: string) =>
    api.post<PublicRoomOrder>(`${base(token)}/orders/${segment(orderId)}/cancel`),
};
