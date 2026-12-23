import type { AuthUser } from '@hc360/core';
import type { FakeAnswers, FakeRequest } from '@hc360/ui/testing/fake-api';
import type {
  CommunicationPreferences,
  DirectoryFilters,
  OtpChallenge,
  PortalAppointment,
  PortalBillListItem,
  PortalPrescriptionListItem,
  PortalReceipt,
  PortalRefund,
  PortalProfile,
  PortalReportItem,
  PortalTelehealthSession,
  PortalWaitlistEntry,
  PublicDoctor,
  PublicDoctorProfile,
  PublicRateList,
  PublicRateListFacility,
  PublicSlotDay,
  RateLine,
} from '@/lib/types';
import type { PublicRoomMenu, PublicRoomOrder } from '@/modules/roomOrder/api';

// The portal's pages with canned data, for the accessibility checks in jsdom (accessibility.test.tsx) and in a real
// browser (a11y/*.spec.ts). No test framework in here.

export const PATIENT_ID = '5f0c6d3e-8c1a-4a53-9a3f-2b1d6f7e9a10';
export const DOCTOR_ID = '7b8c9d0e-1f2a-4b3c-8d4e-5f6a7b8c9d0e';
const hours = (count: number) => new Date(Date.now() + count * 3600_000).toISOString();

export const PROFILE: PortalProfile = {
  id: PATIENT_ID,
  uhid: 'NH26000123',
  fullName: 'Asha Verma',
  gender: 'Female',
  dateOfBirth: '1987-03-14',
  isDateOfBirthEstimated: false,
  age: '39Y',
  phone: '+91******3210',
  bloodGroup: 'BPositive',
  category: 'General',
  isVip: false,
  isDeceased: false,
  photoFileId: null,
};

export const USER: AuthUser = {
  id: 'user-1',
  userName: '+919876543210',
  displayName: 'Asha Verma',
  type: 'patient',
  facilityId: null,
  facilityName: null,
  practitionerId: null,
  patientId: PATIENT_ID,
  roles: [],
  permissions: ['portal.access'],
  facilities: [],
  mfaEnabled: false,
  hasPin: false,
  mustChangePassword: false,
  restriction: null,
};

const appointment = (overrides: Partial<PortalAppointment> & Pick<PortalAppointment, 'id' | 'number'>) =>
  ({
    patientId: PATIENT_ID,
    patientName: 'Asha Verma',
    practitionerId: DOCTOR_ID,
    practitionerName: 'Dr. Meera Iyer',
    specialtyName: 'General medicine',
    departmentName: 'General medicine',
    facilityId: 'f1',
    facilityName: 'Nana Hospitals, Pune',
    startsAt: hours(26),
    endsAt: hours(26.25),
    status: 'Booked',
    visitType: 'New',
    isTelehealth: false,
    paymentStatus: 'PayAtHospital',
    feeAmount: 500,
    currency: 'INR',
    reason: 'Knee pain',
    canCancel: true,
    canReschedule: true,
    canPay: false,
    ...overrides,
  }) satisfies PortalAppointment;

export const APPOINTMENTS: PortalAppointment[] = [
  appointment({ id: 'a1', number: 'AP2600101' }),
  appointment({
    id: 'a2',
    number: 'AP2600102',
    startsAt: hours(50),
    endsAt: hours(50.25),
    isTelehealth: true,
    paymentStatus: 'Unpaid',
    canPay: true,
    status: 'Confirmed',
  }),
];

export const WAITLIST: PortalWaitlistEntry[] = [
  {
    id: 'w1',
    patientId: PATIENT_ID,
    patientName: 'Asha Verma',
    practitionerId: DOCTOR_ID,
    practitionerName: 'Dr. Anil Rao',
    preferredFrom: '2026-10-12',
    preferredTo: '2026-10-19',
    preferredSession: 'Morning',
    isTelehealth: false,
    status: 'Waiting',
    offeredSlotStartsAt: null,
    createdAt: hours(-30),
  },
];

export const REPORTS: PortalReportItem[] = [
  {
    kind: 'Laboratory',
    id: 'r1',
    patientId: PATIENT_ID,
    patientName: 'Asha Verma',
    title: 'Complete blood count',
    reference: 'LAB2600123',
    releasedAt: hours(-20),
    isAmended: false,
    isPartial: true,
  },
  {
    kind: 'Radiology',
    id: 'r2',
    patientId: PATIENT_ID,
    patientName: 'Asha Verma',
    title: 'Chest X-ray',
    reference: 'RAD2600045',
    releasedAt: hours(-200),
    isAmended: true,
    isPartial: false,
  },
  {
    kind: 'Cardiology',
    id: 'r3',
    patientId: PATIENT_ID,
    patientName: 'Asha Verma',
    title: 'Resting ECG',
    reference: 'CAR2600007',
    releasedAt: hours(-400),
    isAmended: false,
    isPartial: false,
  },
];

export const BILLS: PortalBillListItem[] = [
  {
    id: 'b1',
    billNumber: 'OP2600001',
    type: 'OutPatient',
    status: 'PartiallyPaid',
    patientId: PATIENT_ID,
    patientName: 'Asha Verma',
    billedAt: hours(-48),
    netAmount: 1250,
    patientAmount: 1250,
    paidAmount: 500,
    dueAmount: 750,
  },
];

/** An online payment (PP-02): ₹500 of the bill above, paid on the payment gateway from the portal. */
export const RECEIPTS: PortalReceipt[] = [
  {
    id: 'rc1',
    receiptNumber: 'NHRC2600000042',
    purpose: 'BillPayment',
    patientId: PATIENT_ID,
    patientName: 'Asha Verma',
    amount: 500,
    modes: 'PaymentGateway',
    paidOnline: true,
    paymentReference: 'pay_Q1x2y3z4w5',
    receivedAt: hours(-40),
    billId: 'b1',
    billNumber: 'OP2600001',
    appointmentId: null,
    appointmentNumber: null,
    reversedAmount: 0,
  },
];

/** A refund in each kind of pill: credited (done), with the bank (waiting) and returned by the bank (refused). */
export const REFUNDS: PortalRefund[] = [
  {
    id: 'r1',
    refundNumber: 'RF2600017',
    patientId: PATIENT_ID,
    patientName: 'Asha Verma',
    billId: 'b1',
    billNumber: 'OP2600001',
    purpose: 'Bill',
    amount: 250,
    stage: 'Credited',
    requestedAt: hours(-120),
    sentAt: hours(-96),
    mode: 'PaymentGateway',
    reference: '74332745123456789012345',
    creditedAt: hours(-24),
  },
  {
    id: 'r2',
    refundNumber: 'RF2600018',
    patientId: PATIENT_ID,
    patientName: 'Asha Verma',
    billId: null,
    billNumber: null,
    purpose: 'Advance',
    amount: 300,
    stage: 'WithTheBank',
    requestedAt: hours(-72),
    sentAt: hours(-48),
    mode: 'PaymentGateway',
    reference: null,
    creditedAt: null,
  },
  {
    id: 'r3',
    refundNumber: 'RF2600019',
    patientId: PATIENT_ID,
    patientName: 'Asha Verma',
    billId: 'b1',
    billNumber: 'OP2600001',
    purpose: 'Bill',
    amount: 120,
    stage: 'BankReturned',
    requestedAt: hours(-60),
    sentAt: hours(-50),
    mode: 'PaymentGateway',
    reference: null,
    creditedAt: null,
  },
];

export const PRESCRIPTIONS: PortalPrescriptionListItem[] = [
  {
    id: 'p1',
    prescriptionNumber: 'RX2600123',
    patientId: PATIENT_ID,
    status: 'Signed',
    signedAt: hours(-24),
    doctor: 'Dr. Meera Iyer',
    medicines: ['Paracetamol 500 mg', 'Pantoprazole 40 mg'],
    refillsRemaining: 1,
  },
];

export const VIDEO: PortalTelehealthSession[] = [
  {
    id: 'v1',
    patientId: PATIENT_ID,
    patientName: 'Asha Verma',
    practitionerId: DOCTOR_ID,
    practitionerName: 'Dr. Meera Iyer',
    appointmentNumber: 'AP2600102',
    status: 'Scheduled',
    scheduledStartAt: hours(50),
    scheduledEndAt: hours(50.25),
    joinOpensAt: hours(49.75),
    canJoinNow: false,
  },
];

export const CHALLENGE: OtpChallenge = { challengeId: 'c1', expiresAt: hours(0.1), maskedPhone: '+91******3210' };

const FACILITY = { id: 'f1', name: 'Nana Hospitals, Pune', city: 'Pune' };

export const DOCTOR: PublicDoctor = {
  id: DOCTOR_ID,
  name: 'Dr. Meera Iyer',
  gender: 'Female',
  qualification: 'MBBS, MD (General Medicine)',
  specialtyId: 's1',
  specialtyName: 'General medicine',
  departmentId: 'd1',
  departmentName: 'General medicine',
  languages: ['English', 'Hindi', 'Marathi'],
  feeNew: 500,
  feeFollowUp: 300,
  currency: 'INR',
  offersTelehealth: true,
  facilities: [FACILITY],
  nextAvailableAt: hours(26),
  nextTelehealthAt: hours(50),
};

export const DOCTORS: PublicDoctor[] = [
  DOCTOR,
  {
    ...DOCTOR,
    id: '7b8c9d0e-1f2a-4b3c-8d4e-5f6a7b8c9d0f',
    name: 'Dr. Anil Rao',
    gender: 'Male',
    qualification: 'MBBS, MS (Orthopaedics)',
    specialtyId: 's2',
    specialtyName: 'Orthopaedics',
    departmentName: 'Orthopaedics',
    languages: ['English', 'Kannada'],
    feeNew: 700,
    offersTelehealth: false,
    nextTelehealthAt: null,
  },
];

export const DIRECTORY_FILTERS: DirectoryFilters = {
  specialties: [
    { id: 's1', name: 'General medicine', doctors: 1 },
    { id: 's2', name: 'Orthopaedics', doctors: 1 },
  ],
  departments: [
    { id: 'd1', name: 'General medicine', doctors: 1 },
    { id: 'd2', name: 'Orthopaedics', doctors: 1 },
  ],
  languages: ['English', 'Hindi', 'Kannada', 'Marathi'],
  facilities: [FACILITY],
  cutoffMinutes: 60,
  windowDays: 30,
};

export const DOCTOR_PROFILE: PublicDoctorProfile = {
  doctor: DOCTOR,
  bio: 'Fifteen years in general medicine: fevers, diabetes, blood pressure and preventive check-ups.',
  followUpValidityDays: 7,
  weeklySessions: [
    { weekday: 'Monday', startTime: '09:00:00', endTime: '13:00:00', mode: 'InPerson', facilityId: FACILITY.id },
    { weekday: 'Wednesday', startTime: '16:00:00', endTime: '18:00:00', mode: 'Both', facilityId: FACILITY.id },
  ],
};

/** The hospital's calendar date (IST) `days` from today, "yyyy-MM-dd". */
const istDate = (days: number) =>
  new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Kolkata' }).format(new Date(Date.now() + days * 86_400_000));

/** Free seats over the next week: three morning slots a day, in person. */
export const SLOT_DAYS: PublicSlotDay[] = [1, 2, 3, 4, 5, 6, 7].map((days) => ({
  date: istDate(days),
  slots: ['09:00', '09:15', '09:30'].map((time, index) => ({
    startsAt: `${istDate(days)}T${time}:00+05:30`,
    endsAt: `${istDate(days)}T${time.slice(0, 3)}${String(Number(time.slice(3)) + 15).padStart(2, '0')}:00+05:30`,
    localTime: time,
    mode: 'InPerson',
    facilityId: FACILITY.id,
    seatsLeft: 3 - index,
  })),
}));

/** Reminders and updates on, offers off; WhatsApp on, changeable as the patient signed in with their own number. */
export const PREFERENCES: CommunicationPreferences = {
  marketing: false,
  updates: true,
  marketingChangedAt: hours(-24 * 30),
  updatesChangedAt: null,
  whatsApp: true,
  whatsAppChangedAt: hours(-24 * 10),
  whatsAppEditable: true,
};

/** What the portal's pages ask the server for, signed in as USER. */
export const RATE_FACILITY: PublicRateListFacility = {
  id: '3c2b1a09-8f7e-4d6c-9b5a-4e3d2c1b0a99',
  name: 'Nana Hospitals',
  city: 'Chennai',
};

const line = (code: string, name: string, rate: number, gstRate = 0, extra: Partial<RateLine> = {}): RateLine => ({
  code,
  name,
  localName: null,
  rate,
  gstRate,
  payable: Math.round(rate * (100 + gstRate)) / 100,
  mayVary: false,
  ...extra,
});

/**
 * The list a facility in Tamil Nadu displays: Tamil names under some services, GST on one, a price that may vary, and
 * one the counter sets by what is used.
 */
export const RATE_LIST: PublicRateList = {
  facility: RATE_FACILITY,
  language: 'ta',
  localLanguage: { code: 'ta', name: 'Tamil' },
  rates: {
    asOn: '2026-10-29',
    planName: 'General',
    concessionPercent: 0,
    registration: line('REG-NEW', 'Registration fee (new patient)', 100, 0, { localName: 'பதிவுக் கட்டணம்' }),
    doctors: [
      {
        name: 'Dr. Meera Iyer',
        department: 'General medicine',
        fee: line('CONS-NEW', 'Consultation — new visit', 500),
        video: line('CONS-TELE', 'Tele-consultation', 400),
        freeFollowUpDays: 7,
      },
    ],
    rooms: [
      {
        day: line('BED-PVT', 'Private room', 4000, 0, { localName: 'தனி அறை' }),
        intensiveCare: false,
        wards: ['Ward 3A'],
        nursing: line('NUR-DAY', 'Nursing care (per day)', 750),
        visit: line('VIS-CONS', "Consultant's visit", 900),
        multiplier: 1.5,
      },
    ],
    sections: [
      {
        category: 'Laboratory',
        lines: [line('LAB-CBC', 'Complete blood count', 350, 0, { localName: 'முழு இரத்தப் பரிசோதனை' })],
      },
      {
        category: 'Procedure',
        lines: [
          line('PRC-DRS', 'Wound dressing — minor', 450, 18, { localName: 'சிறிய காயக் கட்டு' }),
          line('PRC-IMP', 'Implant fitting', 2000, 0, { mayVary: true }),
          line('PRC-CON', 'Consumables used in a procedure', 0, 0, { mayVary: true }),
        ],
      },
    ],
    packages: [
      {
        price: line('PKG-CAT', 'Cataract surgery package', 25000),
        lengthOfStayDays: 1,
        usedFor: 'InPatient',
      },
    ],
  },
};

/** The code on a bed's food-ordering card (CAN-05), made up. */
export const BED_CARD = 'Bed_0123456789abcdefgh';

export const ROOM_MENU: PublicRoomMenu = {
  hospital: 'Nana Hospitals',
  ward: 'General Ward',
  room: '12',
  bed: 'GW-12-1',
  closed: null,
  dailyLimit: 2000,
  maxLines: 20,
  maxQuantity: 20,
  items: [
    {
      id: '0199b0c4-0000-7000-8000-000000000001',
      name: 'Idli (2 pcs)',
      category: 'Breakfast',
      price: 40,
      gstRate: 5,
      priceIncludesGst: true,
      isVeg: true,
      description: 'With sambar and coconut chutney',
      soldOut: false,
    },
    {
      id: '0199b0c4-0000-7000-8000-000000000002',
      name: 'Chicken curry meals',
      category: 'Meals',
      price: 160,
      gstRate: 5,
      priceIncludesGst: true,
      isVeg: false,
      description: null,
      soldOut: false,
    },
    {
      id: '0199b0c4-0000-7000-8000-000000000003',
      name: 'Masala chai',
      category: 'Beverages',
      price: 20,
      gstRate: 5,
      priceIncludesGst: false,
      isVeg: true,
      description: null,
      soldOut: true,
    },
  ],
};

/** The order the canteen has once two plates of idli are ordered from the bed. */
export const ROOM_ORDER: PublicRoomOrder = {
  id: '0199b0c4-0000-7000-8000-0000000000a1',
  orderNumber: 'NHRO26000050',
  status: 'Placed',
  for: 'Patient',
  placedAt: hours(-0.1),
  deliveredAt: null,
  cancelledAs: null,
  notes: null,
  amount: 80,
  chargedAmount: null,
  canCancel: true,
  lines: [{ name: 'Idli (2 pcs)', quantity: 2, amount: 80 }],
};

export const PORTAL_ANSWERS: FakeAnswers = {
  'GET /api/v1/system/info': { facilityName: 'Nana Hospitals', features: { patientPortal: true, telehealth: true } },
  // The anti-automation check (lib/proofOfWork): a challenge with almost no work, which this server does not check.
  'POST /api/v1/public/challenge': { required: true, challenge: '1.otp.1.1.00.sig', bits: 1, expiresAt: null },
  'POST /api/v1/auth/otp/request': CHALLENGE,
  'GET /api/v1/portal/profiles': [PROFILE],
  // Nothing on the number waits for the patient's date of birth (modules/confirm).
  'GET /api/v1/portal/records-to-confirm': { unconfirmed: 0, attemptsLeft: 5, retryAfterSeconds: null },
  'GET /api/v1/portal/appointments': APPOINTMENTS,
  'GET /api/v1/portal/waitlist': WAITLIST,
  'GET /api/v1/portal/reports': REPORTS,
  'GET /api/v1/portal/bills': { items: BILLS, page: 1, pageSize: 50, totalCount: BILLS.length },
  'GET /api/v1/portal/refunds': REFUNDS,
  // The bills page asks for the patient's online payments, and an appointment's page for its own, as the server answers.
  'GET /api/v1/portal/receipts': ({ url }: FakeRequest) => {
    const appointmentId = url.searchParams.get('appointmentId');
    return appointmentId === null ? RECEIPTS : RECEIPTS.filter((receipt) => receipt.appointmentId === appointmentId);
  },
  'GET /api/v1/portal/prescriptions': { items: PRESCRIPTIONS, page: 1, pageSize: 20, totalCount: PRESCRIPTIONS.length },
  'GET /api/v1/portal/telehealth/sessions': VIDEO,
  'GET /api/v1/portal/privacy/notices': [],
  'GET /api/v1/portal/communication-preferences': PREFERENCES,
  'GET /api/v1/public/doctors/filters': DIRECTORY_FILTERS,
  'GET /api/v1/public/doctors': { items: DOCTORS, page: 1, pageSize: 12, totalCount: DOCTORS.length },
  [`GET /api/v1/public/doctors/${DOCTOR_ID}`]: DOCTOR_PROFILE,
  [`GET /api/v1/public/doctors/${DOCTOR_ID}/slots`]: SLOT_DAYS,
  'GET /api/v1/public/rate-list': [RATE_FACILITY],
  [`GET /api/v1/public/rate-list/${RATE_FACILITY.id}`]: RATE_LIST,
  [`GET /api/v1/public/room-orders/${BED_CARD}`]: ROOM_MENU,
  [`POST /api/v1/public/room-orders/${BED_CARD}/orders`]: ROOM_ORDER,
  [`GET /api/v1/public/room-orders/${BED_CARD}/orders/${ROOM_ORDER.id}`]: ROOM_ORDER,
};
