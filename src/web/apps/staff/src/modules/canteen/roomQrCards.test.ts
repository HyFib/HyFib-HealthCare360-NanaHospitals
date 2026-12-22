import { describe, expect, it } from 'vitest';
import { nextStep, placeLabel, type RoomQrBedDto } from './roomOrders';
import { CARDS_PER_PAGE, cardsOf, roomQrCardsHtml, type RoomQrCard } from './roomQrCards';

// The beds' food-ordering cards (CAN-05): one for each bed whose code is in use, four to an A4 page, each saying where
// it belongs so it goes up at the right bed.

const bed = (label: string, code: RoomQrBedDto['code'], roomNumber: string | null = '12'): RoomQrBedDto => ({
  bedId: `bed-${label}`,
  bedLabel: label,
  wardId: 'ward',
  wardName: 'General Ward',
  roomNumber,
  isCriticalCare: false,
  isIsolation: false,
  code,
});

const code = (isActive: boolean, url: string | null = 'https://portal.example.test/portal/room-order/token') => ({
  id: 'code',
  url,
  isActive,
  issuedAt: '2026-12-10T04:30:00Z',
  version: 3,
});

describe('room QR cards', () => {
  it('prints a card only for a bed whose code is in use and has an address', () => {
    const cards = cardsOf([
      bed('GW-12-1', code(true)),
      bed('GW-12-2', code(false)),
      bed('GW-12-3', null),
      bed('GW-12-4', code(true, null)),
      bed('GW-12-5', code(true, 'https://portal.example.test/portal/room-order/other'), null),
    ]);
    expect(cards.map((c) => c.bedLabel)).toEqual(['GW-12-1', 'GW-12-5']);
    expect(cards[1]).toEqual({
      wardName: 'General Ward',
      roomNumber: null,
      bedLabel: 'GW-12-5',
      url: 'https://portal.example.test/portal/room-order/other',
      issuedAt: '2026-12-10T04:30:00Z',
    });
  });

  it('puts four cards on a page, each with its own QR code and place, and escapes every text', () => {
    const cards: RoomQrCard[] = Array.from({ length: CARDS_PER_PAGE + 1 }, (_, index) => ({
      wardName: index === 0 ? 'Ward <A> & "B"' : 'General Ward',
      roomNumber: `${10 + index}`,
      bedLabel: `B${index + 1}`,
      url: `https://portal.example.test/portal/room-order/t${index}`,
      // Two in the morning of the 10th at the hospital.
      issuedAt: '2026-12-09T20:30:00Z',
    }));
    const svgs = cards.map((_, index) => `<svg data-card="${index}"></svg>`);
    const html = roomQrCardsHtml('Nana <Hospitals>', cards, svgs);

    const page = new DOMParser().parseFromString(html, 'text/html');
    const sheets = page.querySelectorAll('.sheet');
    expect(sheets).toHaveLength(2);
    expect(sheets[0]!.querySelectorAll('.card')).toHaveLength(CARDS_PER_PAGE);
    expect(sheets[1]!.querySelectorAll('.card')).toHaveLength(1);
    // Each card carries the QR code made for it, in order across the pages.
    expect([...page.querySelectorAll('.card svg')].map((svg) => svg.getAttribute('data-card'))).toEqual([
      '0',
      '1',
      '2',
      '3',
      '4',
    ]);
    expect([...page.querySelectorAll('.place')].map((p) => p.textContent)).toEqual([
      'Ward <A> & "B" · Room 10 · Bed B1',
      'General Ward · Room 11 · Bed B2',
      'General Ward · Room 12 · Bed B3',
      'General Ward · Room 13 · Bed B4',
      'General Ward · Room 14 · Bed B5',
    ]);
    // The room and the bed are never broken over two lines, where "GW-12-1" would read as another bed.
    expect([...page.querySelectorAll('.card:first-child .place .whole')].map((part) => part.textContent)).toEqual([
      'Room 10',
      'Bed B1',
      'Room 14',
      'Bed B5',
    ]);
    // The day the code was made, by the hospital's clock.
    expect(page.querySelector('.foot')!.textContent).toBe('Menu in English · हिन्दी · தமிழ் · Card of 10 Dec 2026');
    expect(page.querySelector('.hospital')!.textContent).toBe('Nana <Hospitals>');
    expect(html).not.toContain('<A>');
    expect(html).not.toContain('<Hospitals>');
    expect(page.querySelector('.bill')!.textContent).toBe("What is delivered is added to the patient's hospital bill.");
  });
});

describe('room orders', () => {
  it('reads a place out as ward, room and bed, leaving out what is not known', () => {
    expect(placeLabel({ wardName: 'General Ward', roomNumber: '12', bedLabel: 'GW-12-1' })).toBe(
      'General Ward · Room 12 · Bed GW-12-1',
    );
    expect(placeLabel({ wardName: 'ICU', roomNumber: null, bedLabel: 'ICU-3' })).toBe('ICU · Bed ICU-3');
    expect(placeLabel({ wardName: null, roomNumber: null, bedLabel: null })).toBe('');
  });

  it('moves an open order on one step at a time, and a closed one not at all', () => {
    expect(nextStep('Placed')).toEqual({ step: 'accept', label: 'Accept' });
    expect(nextStep('Accepted')).toEqual({ step: 'dispatch', label: 'Send out' });
    expect(nextStep('OnTheWay')).toEqual({ step: 'deliver', label: 'Delivered' });
    expect(nextStep('Delivered')).toBeNull();
    expect(nextStep('Cancelled')).toBeNull();
  });
});
