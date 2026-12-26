import { TextField } from '@hc360/ui';
import { useWatch, type Control, type Path } from 'react-hook-form';
import { maskedAadhaar } from '@/modules/patients/aadhaar';
import { AadhaarConsentField } from '@/modules/patients/AadhaarFields';
import type { AttendantAadhaarValues } from './attendantAadhaar';

/** The attendant's Aadhaar number, optional, with the tick that they agreed once one is typed. */
export function AttendantAadhaarFields<T extends AttendantAadhaarValues>({
  control,
  onFile,
}: {
  control: Control<T>;
  /** The last four digits of the number already on the stay. */
  onFile?: string | null;
}) {
  const number = String(useWatch({ control, name: 'attendantAadhaarNumber' as Path<T> }) ?? '');
  return (
    <>
      <TextField
        control={control}
        name={'attendantAadhaarNumber' as Path<T>}
        label="Attendant Aadhaar number"
        maxLength={14}
        autoComplete="off"
        hint={
          onFile
            ? `On file: ${maskedAadhaar(onFile)}. Leave blank to keep it.`
            : 'Optional. Kept encrypted; staff see the last 4 digits.'
        }
      />
      {number.trim() !== '' && <AadhaarConsentField control={control} name={'attendantAadhaarConsent' as Path<T>} />}
    </>
  );
}
