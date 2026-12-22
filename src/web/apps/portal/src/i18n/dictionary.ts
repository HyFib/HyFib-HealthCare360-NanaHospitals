import type { Language } from './define';
import { appointmentMessages } from './messages/appointments';
import { authMessages } from './messages/auth';
import { billMessages } from './messages/bills';
import { common } from './messages/common';
import { confirmMessages } from './messages/confirm';
import { doctorMessages } from './messages/doctors';
import { dpdpMessages } from './messages/dpdp';
import { familyMessages } from './messages/family';
import { featureMessages } from './messages/features';
import { feedbackMessages } from './messages/feedback';
import { homeMessages } from './messages/home';
import { myPrivacyMessages } from './messages/myPrivacy';
import { prescriptionMessages } from './messages/prescriptions';
import { profileMessages } from './messages/profile';
import { rateMessages } from './messages/rates';
import { recordMessages } from './messages/records';
import { reportMessages } from './messages/reports';
import { roomOrderMessages } from './messages/roomOrder';
import { verifyMessages } from './messages/verify';
import { videoMessages } from './messages/video';

/**
 * Every feature's message set. Adding a feature = add its `messages/<feature>.ts` here; the dictionary tests then
 * check it (every language complete, same placeholders, no key defined twice).
 */
export const MESSAGE_SETS = {
  common,
  features: featureMessages,
  auth: authMessages,
  doctors: doctorMessages,
  appointments: appointmentMessages,
  video: videoMessages,
  reports: reportMessages,
  prescriptions: prescriptionMessages,
  bills: billMessages,
  rates: rateMessages,
  records: recordMessages,
  feedback: feedbackMessages,
  roomOrder: roomOrderMessages,
  profile: profileMessages,
  family: familyMessages,
  confirm: confirmMessages,
  myPrivacy: myPrivacyMessages,
  dpdp: dpdpMessages,
  verify: verifyMessages,
  home: homeMessages,
} as const;

type Sets = typeof MESSAGE_SETS;
type KeysOf<T> = T extends { en: infer E } ? keyof E : never;

export type MessageKey = { [K in keyof Sets]: KeysOf<Sets[K]> }[keyof Sets] & string;

function compose(language: Language): Readonly<Record<MessageKey, string>> {
  const table: Record<string, string> = {};
  for (const set of Object.values(MESSAGE_SETS)) {
    Object.assign(table, set[language]);
  }
  return table as Record<MessageKey, string>;
}

export const DICTIONARIES: Readonly<Record<Language, Readonly<Record<MessageKey, string>>>> = {
  en: compose('en'),
  hi: compose('hi'),
  ta: compose('ta'),
};
