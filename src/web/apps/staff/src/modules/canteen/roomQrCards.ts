import { escapeHtml, formatDate, printDocument, printHtml } from '@hc360/core';
import { barcodeSvg } from '@hc360/ui';
import { placeLabel, type RoomQrBedDto } from './roomOrders';

/** A bed's card: where the bed is, and the address its QR code holds. */
export interface RoomQrCard {
  wardName: string;
  roomNumber: string | null;
  bedLabel: string;
  url: string;
  issuedAt: string;
}

/** Cards to a printed A4 page, two across and two down, to cut along the dashed lines. */
export const CARDS_PER_PAGE = 4;

/**
 * The cards' styles. A QR code needs four of its squares clear on every side for a phone to find it. One is in the
 * picture; the card's gap and the code's margin, 5 mm, hold the other three at the largest a square gets (1.6 mm, for
 * the shortest address a portal can have).
 */
export const ROOM_QR_CARD_STYLES = `
.sheet { display: grid; grid-template-columns: 1fr 1fr; grid-auto-rows: 135mm; break-after: page; page-break-after: always; }
.sheet:last-child { break-after: auto; page-break-after: auto; }
.card { border: 1px dashed #999; padding: 5mm 6mm; display: flex; flex-direction: column; align-items: center; text-align: center; gap: 2.5mm; overflow: hidden; break-inside: avoid; }
.hospital { font-size: 12px; font-weight: 600; letter-spacing: 0.02em; color: #0f6cbd; }
.headline { font-size: 22px; font-weight: 700; line-height: 1.15; }
.qr { margin: 2.5mm 0; }
.qr svg { width: 56mm; height: 56mm; display: block; }
.how { font-size: 12px; color: #222; }
.bill { font-size: 11px; color: #444; }
.place { font-size: 15px; font-weight: 700; margin-top: auto; }
.whole { display: inline-block; }
.foot { font-size: 9px; color: #666; }
`;

/** The cards of the beds whose code is in use and has an address to print, in the order given. */
export function cardsOf(beds: readonly RoomQrBedDto[]): RoomQrCard[] {
  return beds.flatMap((bed) =>
    bed.code?.isActive && bed.code.url
      ? [
          {
            wardName: bed.wardName,
            roomNumber: bed.roomNumber,
            bedLabel: bed.bedLabel,
            url: bed.code.url,
            issuedAt: bed.code.issuedAt,
          },
        ]
      : [],
  );
}

/**
 * Where the card goes up, its room and its bed each in one piece: "GW-12-1" broken at its hyphen reads as another bed.
 */
function placeHtml(c: RoomQrCard): string {
  const ward = placeLabel({ wardName: c.wardName, roomNumber: null, bedLabel: null });
  const room = placeLabel({ wardName: null, roomNumber: c.roomNumber, bedLabel: null });
  const bed = placeLabel({ wardName: null, roomNumber: null, bedLabel: c.bedLabel });
  const whole = (text: string) => (text ? `<span class="whole">${escapeHtml(text)}</span>` : '');
  return [escapeHtml(ward), whole(room), whole(bed)].filter(Boolean).join(' · ');
}

/**
 * The cards, four to a page, to put up at the beds. Every text is escaped; the QR SVGs, one for each card in the same
 * order, come from the local encoder.
 */
export function roomQrCardsHtml(facilityName: string, cards: readonly RoomQrCard[], qrSvgs: readonly string[]): string {
  const card = (c: RoomQrCard, index: number) => `<div class="card">
  <div class="hospital">${escapeHtml(facilityName)}</div>
  <div class="headline">Order food to this bed</div>
  <div class="qr">${qrSvgs[index] ?? ''}</div>
  <div class="how">Scan with your phone camera, choose from the canteen menu and order. The canteen brings it to the bed.</div>
  <div class="bill">What is delivered is added to the patient's hospital bill.</div>
  <div class="place">${placeHtml(c)}</div>
  <div class="foot">Menu in English · हिन्दी · தமிழ் · Card of ${escapeHtml(formatDate(c.issuedAt))}</div>
</div>`;
  const sheets: string[] = [];
  for (let start = 0; start < cards.length; start += CARDS_PER_PAGE) {
    const page = cards.slice(start, start + CARDS_PER_PAGE).map((c, offset) => card(c, start + offset));
    sheets.push(`<div class="sheet">${page.join('\n')}</div>`);
  }
  return sheets.join('\n');
}

/** Prints the beds' cards on A4. The QR codes are drawn locally: the addresses never leave the computer to be drawn. */
export async function printRoomQrCards(facilityName: string, cards: readonly RoomQrCard[]): Promise<void> {
  const qrSvgs = await Promise.all(cards.map((c) => barcodeSvg(c.url, 'qrcode', { scale: 4 })));
  await printHtml(
    printDocument(roomQrCardsHtml(facilityName, cards, qrSvgs), {
      title:
        cards.length === 1 ? `Food ordering QR - ${cards[0]!.bedLabel}` : `Food ordering QR codes (${cards.length})`,
      pageSize: 'A4',
      styles: ROOM_QR_CARD_STYLES,
    }),
  );
}
