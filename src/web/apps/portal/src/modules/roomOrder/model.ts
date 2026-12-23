import type { MessageKey } from '@/i18n';
import type {
  PublicMenuItem,
  PublicRoomMenu,
  RoomMenuCategory,
  RoomOrderCancellation,
  RoomOrderFor,
  RoomOrderStatus,
} from './api';

/** The longest note for the kitchen the server takes (`RoomOrderRules.NotesMaxLength`). */
export const NOTES_MAX = 200;

/** The menu's sections, in the order a day's meals come. */
export const CATEGORY_ORDER: readonly RoomMenuCategory[] = [
  'Breakfast',
  'Meals',
  'Snacks',
  'Beverages',
  'Juices',
  'Sweets',
  'Packaged',
  'Other',
];

export const CATEGORY_KEY: Record<RoomMenuCategory, MessageKey> = {
  Breakfast: 'roomOrder.category.Breakfast',
  Meals: 'roomOrder.category.Meals',
  Snacks: 'roomOrder.category.Snacks',
  Beverages: 'roomOrder.category.Beverages',
  Juices: 'roomOrder.category.Juices',
  Sweets: 'roomOrder.category.Sweets',
  Packaged: 'roomOrder.category.Packaged',
  Other: 'roomOrder.category.Other',
};

export const STATUS_KEY: Record<RoomOrderStatus, MessageKey> = {
  Placed: 'roomOrder.status.Placed',
  Accepted: 'roomOrder.status.Accepted',
  OnTheWay: 'roomOrder.status.OnTheWay',
  Delivered: 'roomOrder.status.Delivered',
  Cancelled: 'roomOrder.status.Cancelled',
};

export const CANCELLED_KEY: Record<RoomOrderCancellation, MessageKey> = {
  Orderer: 'roomOrder.cancelled.Orderer',
  Kitchen: 'roomOrder.cancelled.Kitchen',
  NotAccepted: 'roomOrder.cancelled.NotAccepted',
  StayEnded: 'roomOrder.cancelled.StayEnded',
};

export const FOR_KEY: Record<RoomOrderFor, MessageKey> = {
  Patient: 'roomOrder.forShort.Patient',
  Attendant: 'roomOrder.forShort.Attendant',
};

/** How many of each item are in the order being put together, by menu item id. */
export type Cart = Readonly<Record<string, number>>;

/** Integer division rounded half away from zero, as the server's money is. */
function divRound(numerator: number, denominator: number): number {
  const quotient = Math.floor(numerator / denominator);
  return (numerator - quotient * denominator) * 2 >= denominator ? quotient + 1 : quotient;
}

/**
 * What `quantity` of an item comes to, GST included, worked out as the server's canteen bill does (in paise, the GST
 * of an exclusive price rounded to the paisa), so the total shown is the one charged.
 */
export function lineAmount(
  item: Pick<PublicMenuItem, 'price' | 'gstRate' | 'priceIncludesGst'>,
  quantity: number,
): number {
  const paise = Math.round(item.price * 100) * quantity;
  if (item.priceIncludesGst || item.gstRate <= 0) {
    return paise / 100;
  }
  const scale = Number.isInteger(item.gstRate) ? 1 : 100;
  return (paise + divRound(paise * Math.round(item.gstRate * scale), 100 * scale)) / 100;
}

/** The lines of the cart in the menu's order, leaving out what is no longer on the menu or has sold out. */
export function cartLines(menu: PublicRoomMenu, cart: Cart): { item: PublicMenuItem; quantity: number }[] {
  return menu.items
    .filter((item) => !item.soldOut && (cart[item.id] ?? 0) > 0)
    .map((item) => ({ item, quantity: cart[item.id]! }));
}

/** What the cart comes to, GST included, to the paisa. */
export function cartTotal(menu: PublicRoomMenu, cart: Cart): number {
  return (
    cartLines(menu, cart).reduce((paise, line) => paise + Math.round(lineAmount(line.item, line.quantity) * 100), 0) /
    100
  );
}

/** The cart with one more (or one less) of an item, kept within 0 and the most the server takes of one item. */
export function changeQuantity(cart: Cart, itemId: string, by: 1 | -1, maxQuantity: number): Cart {
  const next = Math.min(maxQuantity, Math.max(0, (cart[itemId] ?? 0) + by));
  const { [itemId]: _, ...rest } = cart;
  return next === 0 ? rest : { ...rest, [itemId]: next };
}

/** The items on the menu, grouped into its sections in {@link CATEGORY_ORDER}; empty sections are left out. */
export function menuSections(
  items: readonly PublicMenuItem[],
): { category: RoomMenuCategory; items: PublicMenuItem[] }[] {
  return CATEGORY_ORDER.map((category) => ({
    category,
    items: items.filter((item) => item.category === category),
  })).filter((section) => section.items.length > 0);
}

export const isOpenOrder = (status: RoomOrderStatus) => status !== 'Delivered' && status !== 'Cancelled';

// ---------------------------------------------------------------------------------------- the orders this phone placed

/** How long this phone remembers an order it placed from the bed: room orders are for the day. */
export const REMEMBER_MS = 24 * 3600_000;

/** At most this many orders are remembered for a bed. */
export const REMEMBER_MAX = 10;

interface Remembered {
  id: string;
  at: number;
}

const storageKey = (token: string) => `hc360:portal:room-orders:${token}`;

function read(token: string): Remembered[] {
  try {
    const parsed: unknown = JSON.parse(localStorage.getItem(storageKey(token)) ?? '[]');
    return Array.isArray(parsed)
      ? parsed.filter(
          (entry): entry is Remembered =>
            typeof entry === 'object' &&
            entry !== null &&
            typeof (entry as Remembered).id === 'string' &&
            typeof (entry as Remembered).at === 'number',
        )
      : [];
  } catch {
    return [];
  }
}

function write(token: string, entries: Remembered[]): void {
  try {
    if (entries.length === 0) {
      localStorage.removeItem(storageKey(token));
    } else {
      localStorage.setItem(storageKey(token), JSON.stringify(entries));
    }
  } catch {
    // Without storage the orders show until the page is closed.
  }
}

/**
 * The orders this phone placed from the bed in the last day, newest first. Only their ids are kept on the phone (no
 * names, no items): the server answers for an order only with the bed's code, and only while the stay lasts.
 */
export function rememberedOrders(token: string, now = Date.now()): string[] {
  const kept = read(token).filter((entry) => now - entry.at < REMEMBER_MS);
  return kept.sort((a, b) => b.at - a.at).map((entry) => entry.id);
}

export function rememberOrder(token: string, orderId: string, now = Date.now()): void {
  const kept = read(token).filter((entry) => entry.id !== orderId && now - entry.at < REMEMBER_MS);
  write(token, [{ id: orderId, at: now }, ...kept].slice(0, REMEMBER_MAX));
}

/** Forgets an order the server no longer answers for (the stay ended, or the bed has a new code). */
export function forgetOrder(token: string, orderId: string): void {
  write(
    token,
    read(token).filter((entry) => entry.id !== orderId),
  );
}
