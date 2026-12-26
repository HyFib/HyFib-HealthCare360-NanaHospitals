import { describe, expect, it } from 'vitest';
import { z } from 'zod';
import { attendantAadhaarIssues } from './attendantAadhaar';

// Numbers here are made up: the check digit fits, and they are nobody's.
const schema = z
  .object({
    attendantName: z.string(),
    attendantAadhaarNumber: z.string(),
    attendantAadhaarConsent: z.boolean(),
  })
  .superRefine(attendantAadhaarIssues);

const wrong = (values: Partial<z.infer<typeof schema>>) =>
  schema
    .safeParse({ attendantName: '', attendantAadhaarNumber: '', attendantAadhaarConsent: false, ...values })
    .error?.issues.map((i) => i.path.join('.')) ?? [];

describe("an attendant's Aadhaar number", () => {
  it('is never needed', () => {
    expect(wrong({})).toEqual([]);
    expect(wrong({ attendantName: 'Lakshmi' })).toEqual([]);
  });

  it('takes a valid number, whose it is, and the tick that they agreed', () => {
    const number = '2345 6789 0124';
    expect(wrong({ attendantAadhaarNumber: number })).toEqual(['attendantName', 'attendantAadhaarConsent']);
    expect(
      wrong({ attendantName: 'Lakshmi', attendantAadhaarNumber: '2345 6789 0123', attendantAadhaarConsent: true }),
    ).toEqual(['attendantAadhaarNumber']);
    expect(wrong({ attendantName: 'Lakshmi', attendantAadhaarNumber: number, attendantAadhaarConsent: true })).toEqual(
      [],
    );
  });
});
