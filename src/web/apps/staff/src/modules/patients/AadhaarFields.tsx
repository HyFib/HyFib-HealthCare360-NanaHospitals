import { Checkbox, Field } from '@fluentui/react-components';
import { Controller, type Control, type FieldValues, type Path } from 'react-hook-form';
import { AADHAAR_CONSENT_LABEL } from './aadhaar';

/** The tick that goes with an Aadhaar number typed on a form: the person agreed to give it. */
export function AadhaarConsentField<T extends FieldValues>({ control, name }: { control: Control<T>; name: Path<T> }) {
  return (
    <Controller
      control={control}
      name={name}
      render={({ field, fieldState }) => (
        <Field
          validationMessage={fieldState.error?.message}
          validationState={fieldState.error ? 'error' : 'none'}
          style={{ gridColumn: '1 / -1' }}
        >
          <Checkbox
            checked={Boolean(field.value)}
            onChange={(_, data) => field.onChange(data.checked === true)}
            label={AADHAAR_CONSENT_LABEL}
          />
        </Field>
      )}
    />
  );
}
