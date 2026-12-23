import type {
  CanteenSaleDto,
  CanteenSaleListItem,
  DailySalesSummary,
  MenuItemDto,
  StaffBalanceDto,
  StaffStatement,
} from '@/modules/canteen/api';
import type { RoomOrderDto, RoomQrListDto } from '@/modules/canteen/roomOrders';
import { paged, type FakeAnswers, type FakeRequest } from '../fakeApi';
import { RECORD_ID, WARD_ID } from '../roleAccessIds';

// The staff canteen: today's menu (food made in the kitchen, and packaged goods whose stock is tracked), today's bills
// (completed and cancelled), the day report and staff credit balances.

const now = Date.now();
const minutesAgo = (minutes: number) => new Date(now - minutes * 60_000).toISOString();
const today = new Date(now).toISOString().slice(0, 10);
const month = today.slice(0, 7);

const id = (suffix: string) => `0192a000-0000-7000-8000-0000000ca${suffix}`;

const IDLI = id('101');
const THALI = id('102');
const CHAI = id('103');
const WATER = id('104');

const item = (
  overrides: Partial<MenuItemDto> & Pick<MenuItemDto, 'id' | 'code' | 'name' | 'category' | 'price'>,
): MenuItemDto => ({
  gstRate: 5,
  hsnSac: null,
  priceIncludesGst: true,
  isVeg: true,
  isAvailable: true,
  trackStock: false,
  stockOnHand: 0,
  displayOrder: 0,
  description: null,
  version: 1,
  offeredToRooms: true,
  ...overrides,
});

const MENU: MenuItemDto[] = [
  item({ id: IDLI, code: 'IDL', name: 'Idli sambar (2 pcs)', category: 'Breakfast', price: 40, displayOrder: 1 }),
  item({
    id: THALI,
    code: 'THL',
    name: 'Veg thali',
    category: 'Meals',
    price: 90,
    displayOrder: 2,
    description: 'Chapati, rice, dal, sabzi, salad',
  }),
  item({ id: CHAI, code: 'CHA', name: 'Masala chai', category: 'Beverages', price: 15, displayOrder: 3 }),
  item({
    id: WATER,
    code: 'BIS1L',
    name: 'Packaged drinking water 1 L',
    category: 'Packaged',
    price: 20,
    gstRate: 18,
    hsnSac: '220190',
    trackStock: true,
    stockOnHand: 46,
    displayOrder: 4,
  }),
];

const SALES: CanteenSaleListItem[] = [
  {
    id: RECORD_ID,
    billNumber: 'CN2600412',
    soldAt: minutesAgo(20),
    customerType: 'Staff',
    customerName: null,
    employeeCode: 'EMP0217',
    netAmount: 145,
    paymentMode: 'StaffCredit',
    status: 'Completed',
    cashierName: 'Sanjay Gaikwad',
  },
  {
    id: id('202'),
    billNumber: 'CN2600411',
    soldAt: minutesAgo(35),
    customerType: 'Attendant',
    customerName: 'Rekha Pawar',
    employeeCode: null,
    netAmount: 110,
    paymentMode: 'Upi',
    status: 'Completed',
    cashierName: 'Sanjay Gaikwad',
  },
  {
    id: id('203'),
    billNumber: 'CN2600409',
    soldAt: minutesAgo(70),
    customerType: 'Visitor',
    customerName: null,
    employeeCode: null,
    netAmount: 40,
    paymentMode: 'Cash',
    status: 'Cancelled',
    cashierName: 'Sanjay Gaikwad',
  },
];

const SALE: CanteenSaleDto = {
  id: RECORD_ID,
  billNumber: 'CN2600412',
  soldAt: minutesAgo(20),
  businessDate: today,
  customerType: 'Staff',
  customerName: null,
  employeeCode: 'EMP0217',
  employeeName: 'Sr. Lata Pawar',
  taxableAmount: 138.1,
  cgstAmount: 3.45,
  sgstAmount: 3.45,
  grossAmount: 145,
  roundOff: 0,
  netAmount: 145,
  paymentMode: 'StaffCredit',
  paymentReference: null,
  status: 'Completed',
  cashierName: 'Sanjay Gaikwad',
  cancelledAt: null,
  cancelReason: null,
  cancelRequestedByName: null,
  cancelledByName: null,
  refundMode: null,
  refundAmount: null,
  version: 1,
  lines: [
    {
      menuItemId: THALI,
      itemName: 'Veg thali',
      hsnSac: '996333',
      quantity: 1,
      unitPrice: 90,
      gstRate: 5,
      taxableAmount: 85.71,
      cgstAmount: 2.14,
      sgstAmount: 2.15,
      lineTotal: 90,
    },
    {
      menuItemId: IDLI,
      itemName: 'Idli sambar (2 pcs)',
      hsnSac: '996333',
      quantity: 1,
      unitPrice: 40,
      gstRate: 5,
      taxableAmount: 38.1,
      cgstAmount: 0.95,
      sgstAmount: 0.95,
      lineTotal: 40,
    },
    {
      menuItemId: CHAI,
      itemName: 'Masala chai',
      hsnSac: '996333',
      quantity: 1,
      unitPrice: 15,
      gstRate: 5,
      taxableAmount: 14.29,
      cgstAmount: 0.36,
      sgstAmount: 0.35,
      lineTotal: 15,
    },
  ],
};

const DAILY: DailySalesSummary = {
  date: today,
  bills: 214,
  cancelledBills: 1,
  taxableAmount: 18_342.5,
  cgst: 486.25,
  sgst: 486.25,
  roundOff: 0,
  netSales: 19_315,
  byPaymentMode: [
    { key: 'Cash', bills: 96, amount: 7_820 },
    { key: 'Upi', bills: 81, amount: 7_465 },
    { key: 'StaffCredit', bills: 37, amount: 4_030 },
  ],
  byCustomerType: [
    { key: 'Staff', bills: 92, amount: 8_640 },
    { key: 'Attendant', bills: 88, amount: 7_910 },
    { key: 'Visitor', bills: 34, amount: 2_765 },
  ],
  byCategory: [
    { key: 'Meals', bills: 110, amount: 9_900 },
    { key: 'Breakfast', bills: 72, amount: 3_960 },
    { key: 'Beverages', bills: 160, amount: 3_615 },
    { key: 'Packaged', bills: 92, amount: 1_840 },
  ],
  items: [
    {
      menuItemId: THALI,
      itemName: 'Veg thali',
      category: 'Meals',
      quantitySold: 110,
      amount: 9_900,
      closingStock: null,
    },
    {
      menuItemId: WATER,
      itemName: 'Packaged drinking water 1 L',
      category: 'Packaged',
      quantitySold: 92,
      amount: 1_840,
      closingStock: 46,
    },
  ],
  byHsnSac: [
    { hsnSac: '996333', gstRate: 5, quantity: 512, taxableAmount: 16_783.4, cgst: 419.6, sgst: 419.6, total: 17_622.6 },
    { hsnSac: '220190', gstRate: 18, quantity: 92, taxableAmount: 1_559.3, cgst: 140.35, sgst: 140.35, total: 1_840 },
  ],
};

const BALANCES: StaffBalanceDto[] = [
  { employeeCode: 'EMP0217', employeeName: 'Sr. Lata Pawar', balance: 1_265, lastEntryDate: today },
  { employeeCode: 'EMP0144', employeeName: 'Dr. Farah Khan', balance: 2_480, lastEntryDate: today },
  { employeeCode: 'EMP0390', employeeName: 'Ganesh Shinde', balance: 340, lastEntryDate: today },
];

const STATEMENT: StaffStatement = {
  employeeCode: 'EMP0217',
  employeeName: 'Sr. Lata Pawar',
  period: month,
  openingBalance: 980,
  purchases: 1_265,
  credits: 980,
  closingBalance: 1_265,
  lines: [
    { date: `${month}-01`, kind: 'PayrollDeduction', amount: -980, reference: 'Salary deduction', balance: 0 },
    { date: today, kind: 'Sale', amount: 145, reference: 'CN2600412', balance: 1_265 },
  ],
};

// Food ordered with the beds' QR codes (CAN-05): one new order for a patient on a diabetic diet, one on its way to an
// attendant in an isolation room after the patient moved, and the codes of a ward's beds (one retired, one not made).
const roomOrder = (
  overrides: Partial<RoomOrderDto> & Pick<RoomOrderDto, 'id' | 'orderNumber' | 'status' | 'for'>,
): RoomOrderDto => ({
  placedAt: minutesAgo(6),
  businessDate: today,
  admissionId: id('301'),
  admissionNumber: 'IP2600231',
  patientId: id('302'),
  uhid: 'NH2600123',
  patientName: 'Kamala Devi',
  deliverTo: { wardId: WARD_ID, wardName: 'General Ward', roomNumber: '12', bedLabel: 'GW-12-1', isIsolation: false },
  orderedFrom: null,
  notes: null,
  amount: 80,
  chargedAmount: null,
  diet: null,
  acceptedAt: null,
  dispatchedAt: null,
  deliveredAt: null,
  deliveredByName: null,
  cancelledAt: null,
  cancelledAs: null,
  cancelReason: null,
  cancelledByName: null,
  lines: [
    {
      id: id('311'),
      menuItemId: IDLI,
      itemName: 'Idli (2 pcs)',
      quantity: 2,
      unitPrice: 40,
      gstRate: 5,
      priceIncludesGst: true,
      amount: 80,
      chargedAmount: null,
    },
  ],
  version: 1,
  ...overrides,
});

const ROOM_ORDERS: RoomOrderDto[] = [
  roomOrder({
    id: id('201'),
    orderNumber: 'NHRO26000041',
    status: 'Placed',
    for: 'Patient',
    diet: {
      dietName: 'Diabetic diet',
      category: 'Therapeutic',
      preference: 'Vegetarian',
      restrictions: ['No added sugar'],
      allergyNotes: null,
      check: true,
    },
  }),
  roomOrder({
    id: id('202'),
    orderNumber: 'NHRO26000039',
    status: 'OnTheWay',
    for: 'Attendant',
    placedAt: minutesAgo(25),
    acceptedAt: minutesAgo(22),
    dispatchedAt: minutesAgo(4),
    admissionId: id('303'),
    admissionNumber: 'IP2600228',
    patientId: id('304'),
    uhid: 'NH2600098',
    patientName: 'Ravi Kumar',
    deliverTo: { wardId: WARD_ID, wardName: 'General Ward', roomNumber: '14', bedLabel: 'GW-14-2', isIsolation: true },
    orderedFrom: { wardId: WARD_ID, wardName: 'General Ward', roomNumber: '9', bedLabel: 'GW-9-1', isIsolation: false },
    notes: 'Less sugar in the tea',
    amount: 40,
    lines: [
      {
        id: id('312'),
        menuItemId: CHAI,
        itemName: 'Masala chai',
        quantity: 2,
        unitPrice: 20,
        gstRate: 5,
        priceIncludesGst: true,
        amount: 40,
        chargedAmount: null,
      },
    ],
  }),
];

const bedCode = (suffix: string, isActive: boolean) => ({
  id: id(suffix),
  url: `https://portal.nanahospitals.test/portal/room-order/AbCdEfGhIjKlMnOpQrSt${suffix.slice(-2)}`,
  isActive,
  issuedAt: minutesAgo(60 * 24 * 12),
  version: 1,
});

const ROOM_QR: RoomQrListDto = {
  portalReady: true,
  beds: [
    {
      bedId: id('401'),
      bedLabel: 'GW-12-1',
      wardId: WARD_ID,
      wardName: 'General Ward',
      roomNumber: '12',
      isCriticalCare: false,
      isIsolation: false,
      code: bedCode('411', true),
    },
    {
      bedId: id('402'),
      bedLabel: 'GW-12-2',
      wardId: WARD_ID,
      wardName: 'General Ward',
      roomNumber: '12',
      isCriticalCare: false,
      isIsolation: false,
      code: bedCode('412', false),
    },
    {
      bedId: id('403'),
      bedLabel: 'GW-14-2',
      wardId: WARD_ID,
      wardName: 'General Ward',
      roomNumber: '14',
      isCriticalCare: false,
      isIsolation: true,
      code: null,
    },
  ],
};

export const ANSWERS: FakeAnswers = {
  'GET /api/v1/canteen/menu': MENU,
  'GET /api/v1/canteen/sales': paged(SALES),
  'GET /api/v1/canteen/sales/*': (request: FakeRequest) => (request.path.endsWith(RECORD_ID) ? SALE : undefined),
  'GET /api/v1/canteen/reports/daily': DAILY,
  'GET /api/v1/canteen/staff-credit/balances': BALANCES,
  'GET /api/v1/canteen/staff-credit/statement': STATEMENT,
  'GET /api/v1/canteen/room-orders': ROOM_ORDERS,
  'GET /api/v1/canteen/room-qr': ROOM_QR,
};
