import {
  Button,
  Checkbox,
  Field,
  FieldContextProvider,
  Input,
  makeStyles,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  Select,
  Spinner,
  Subtitle2,
  tokens,
} from '@fluentui/react-components';
import { SaveRegular } from '@fluentui/react-icons';
import { isApiError } from '@hc360/core';
import { FormGrid } from '@hc360/ui';
import { useId, useRef, useState, type ReactNode } from 'react';
import {
  celsiusToFahrenheit,
  computeBmi,
  fahrenheitToCelsius,
  limitFor,
  validateVitals,
  type GlucoseTiming,
  type VitalField,
  type VitalsValues,
} from '@/modules/emr/vitals';
import { AADHAAR_CONSENT_LABEL } from '@/modules/patients/aadhaar';
import { asksMonths, personProblems, type PersonValues, type VisitorValues } from './campVisitors';

const useStyles = makeStyles({
  form: { display: 'flex', flexDirection: 'column', gap: '12px' },
  inline: { display: 'flex', gap: '8px', alignItems: 'flex-start' },
  grow: { flex: 1, minWidth: 0 },
  bp: { display: 'grid', gridTemplateColumns: 'minmax(0, 1fr) auto minmax(0, 1fr)', alignItems: 'end', gap: '4px' },
  slash: { paddingBottom: '6px', color: tokens.colorNeutralForeground3 },
  actions: { display: 'flex', gap: '8px', justifyContent: 'flex-end', alignItems: 'center', flexWrap: 'wrap' },
});

/**
 * A person seen at a camp, on one short form: name, age and phone numbers, the Aadhaar number of whoever gives it, then whichever vital signs were taken (the
 * chart's own, with its units and limits). Enter saves. What is missing is said once the person tries to save, so an
 * empty form for the next person is not full of complaints. Nothing changes while a save is on its way: what was typed then
 * would be in neither the saved person nor the next one's form.
 */
export function CampVisitorForm({
  values,
  onChange,
  onSave,
  busy,
  error,
  saveLabel,
  aadhaarOnFile = null,
  extraActions,
  autoFocus = false,
  nameRef,
}: {
  values: VisitorValues;
  onChange: (values: VisitorValues) => void;
  /** `confirmed`: staff looked at the person already recorded with this name and number, and this is someone else. */
  onSave: (confirmed: boolean) => void;
  busy: boolean;
  error: unknown;
  saveLabel: string;
  /** The last four digits on record, for a correction: the number itself is not shown again. */
  aadhaarOnFile?: string | null;
  extraActions?: ReactNode;
  autoFocus?: boolean;
  nameRef?: React.RefObject<HTMLInputElement | null>;
}) {
  const styles = useStyles();
  const bpMessageId = useId();
  const [tried, setTried] = useState(false);
  const ownRef = useRef<HTMLInputElement>(null);
  const { person, vitals } = values;

  const problems = personProblems(person);
  const vitalProblems = validateVitals(vitals);
  const serverFields = isApiError(error) && error.isValidation ? error.fieldErrors : {};
  const repeated = isApiError(error) && error.code === 'camp_visitor.repeated';
  const setPerson = (patch: Partial<PersonValues>) => onChange({ vitals, person: { ...person, ...patch } });
  const setVitals = (patch: Partial<VitalsValues>) => onChange({ person, vitals: { ...vitals, ...patch } });

  const save = (confirmed: boolean) => {
    if (busy) return;
    if (Object.keys(problems).length > 0 || Object.keys(vitalProblems).length > 0) {
      setTried(true);
      return;
    }
    setTried(false);
    onSave(confirmed);
  };

  const personState = (field: keyof PersonValues) => {
    const sentAs = field === 'aadhaar' ? 'aadhaarNumber' : field;
    const message = (tried ? problems[field] : undefined) ?? serverFields[sentAs]?.[0];
    return { validationMessage: message, validationState: message ? ('error' as const) : ('none' as const) };
  };

  const vital = (field: VitalField, label: string, options: { step?: number; placeholder?: string } = {}) => {
    const limit = limitFor(field, vitals.temperatureUnit);
    const message = vitalProblems[field] ?? serverFields[field]?.[0];
    const unit = limit.unit.replace(/^\//, 'per ');
    return (
      <Field
        label={`${label} (${unit})`}
        validationMessage={message}
        validationState={message ? 'error' : 'none'}
        className={styles.grow}
      >
        <Input
          readOnly={busy}
          type="number"
          inputMode="decimal"
          value={vitals[field] === null ? '' : String(vitals[field])}
          onChange={(_, d) => setVitals({ [field]: d.value === '' ? null : Number(d.value) })}
          min={limit.min}
          max={limit.max}
          step={options.step ?? 1}
          placeholder={options.placeholder}
        />
      </Field>
    );
  };

  const switchUnit = (unit: VitalsValues['temperatureUnit']) => {
    const typed = vitals.temperature;
    const convert = unit === 'Celsius' ? fahrenheitToCelsius : celsiusToFahrenheit;
    setVitals({
      temperatureUnit: unit,
      temperature: typed === null || unit === vitals.temperatureUnit ? typed : convert(typed),
    });
  };

  const bmi = computeBmi(vitals.heightCm, vitals.weightKg);
  const bpMessage = [
    vitalProblems.systolicBp ?? serverFields.systolicBp?.[0],
    vitalProblems.diastolicBp ?? serverFields.diastolicBp?.[0],
  ]
    .filter(Boolean)
    .join(' ');

  return (
    <form
      className={styles.form}
      noValidate
      onSubmit={(event) => {
        event.preventDefault();
        save(false);
      }}
    >
      <FormGrid columns={3} minColumnWidth={200}>
        <Field label="Name" required {...personState('name')}>
          <Input
            readOnly={busy}
            ref={nameRef ?? ownRef}
            value={person.name}
            maxLength={200}
            autoFocus={autoFocus}
            autoComplete="off"
            onChange={(_, d) => setPerson({ name: d.value })}
          />
        </Field>
        <div className={styles.inline}>
          <Field label="Age (years)" required className={styles.grow} {...personState('ageYears')}>
            <Input
              readOnly={busy}
              type="number"
              inputMode="numeric"
              min={0}
              max={130}
              value={person.ageYears}
              onChange={(_, d) => setPerson({ ageYears: d.value })}
            />
          </Field>
          {asksMonths(person.ageYears) && (
            <Field label="Months" className={styles.grow} {...personState('ageMonths')}>
              <Input
                readOnly={busy}
                type="number"
                inputMode="numeric"
                min={0}
                max={11}
                value={person.ageMonths}
                onChange={(_, d) => setPerson({ ageMonths: d.value })}
              />
            </Field>
          )}
        </div>
        <div>
          <Field label="Phone number" required={!person.noPhone} {...personState('phone')}>
            <Input
              readOnly={busy}
              type="tel"
              inputMode="tel"
              value={person.noPhone ? '' : person.phone}
              maxLength={20}
              disabled={person.noPhone}
              autoComplete="off"
              onChange={(_, d) => setPerson({ phone: d.value })}
            />
          </Field>
          <Checkbox
            label="No phone"
            disabled={busy}
            checked={person.noPhone}
            onChange={(_, d) => setPerson({ noPhone: d.checked === true })}
          />
        </div>
        <Field label="Alternate number" hint="Optional, such as a relative's." {...personState('alternatePhone')}>
          <Input
            readOnly={busy}
            type="tel"
            inputMode="tel"
            value={person.alternatePhone}
            maxLength={20}
            autoComplete="off"
            onChange={(_, d) => setPerson({ alternatePhone: d.value })}
          />
        </Field>
        <div>
          <Field
            label="Aadhaar number"
            hint={
              aadhaarOnFile
                ? `On file: XXXX XXXX ${aadhaarOnFile}. Leave blank to keep it.`
                : 'Only if the person agrees. Kept encrypted; staff see the last 4 digits.'
            }
            {...personState('aadhaar')}
          >
            <Input
              readOnly={busy}
              inputMode="numeric"
              value={person.removeAadhaar ? '' : person.aadhaar}
              maxLength={14}
              disabled={person.removeAadhaar}
              autoComplete="off"
              onChange={(_, d) => setPerson({ aadhaar: d.value })}
            />
          </Field>
          <Field {...personState('aadhaarConsent')}>
            <Checkbox
              label={AADHAAR_CONSENT_LABEL}
              disabled={busy || person.removeAadhaar}
              checked={person.aadhaarConsent && !person.removeAadhaar}
              onChange={(_, d) => setPerson({ aadhaarConsent: d.checked === true })}
            />
          </Field>
          {aadhaarOnFile && (
            <Checkbox
              label="Take it off the record"
              disabled={busy}
              checked={person.removeAadhaar}
              onChange={(_, d) => setPerson({ removeAadhaar: d.checked === true })}
            />
          )}
        </div>
      </FormGrid>
      <Checkbox
        label="Agreed that the hospital may call them. Only then can they be added to the CRM."
        disabled={busy}
        checked={person.mayContact}
        onChange={(_, d) => setPerson({ mayContact: d.checked === true })}
      />
      <Subtitle2 as="h3">Vital signs</Subtitle2>
      <FormGrid columns={4} minColumnWidth={180}>
        <Field
          label="Blood pressure (mmHg)"
          validationMessage={bpMessage ? { id: bpMessageId, children: bpMessage } : undefined}
          validationState={bpMessage ? 'error' : 'none'}
        >
          <div className={styles.bp}>
            <Input
              readOnly={busy}
              type="number"
              aria-label="Systolic"
              placeholder="120"
              value={vitals.systolicBp === null ? '' : String(vitals.systolicBp)}
              onChange={(_, d) => setVitals({ systolicBp: d.value === '' ? null : Number(d.value) })}
            />
            <span className={styles.slash}>/</span>
            {/* Out of the field, so the two inputs never share the id its label points to (as in VitalsPanel). */}
            <FieldContextProvider value={undefined}>
              <Input
                readOnly={busy}
                type="number"
                aria-label="Diastolic"
                aria-describedby={bpMessage ? bpMessageId : undefined}
                aria-invalid={bpMessage ? true : undefined}
                placeholder="80"
                value={vitals.diastolicBp === null ? '' : String(vitals.diastolicBp)}
                onChange={(_, d) => setVitals({ diastolicBp: d.value === '' ? null : Number(d.value) })}
              />
            </FieldContextProvider>
          </div>
        </Field>
        {vital('pulse', 'Pulse')}
        {vital('spO2', 'SpO₂')}
        <div className={styles.inline}>
          {vital('temperature', 'Temperature', {
            step: 0.1,
            placeholder: vitals.temperatureUnit === 'Fahrenheit' ? '98.6' : '37.0',
          })}
          <Field label="Unit">
            <Select
              disabled={busy}
              value={vitals.temperatureUnit}
              onChange={(_, d) => switchUnit(d.value as VitalsValues['temperatureUnit'])}
              aria-label="Temperature unit"
            >
              <option value="Fahrenheit">°F</option>
              <option value="Celsius">°C</option>
            </Select>
          </Field>
        </div>
        {vital('respiratoryRate', 'Respiratory rate')}
        {vital('weightKg', 'Weight', { step: 0.1 })}
        <Field
          label="Height (cm)"
          hint={bmi === null ? undefined : `BMI ${bmi}`}
          validationMessage={vitalProblems.heightCm ?? serverFields.heightCm?.[0]}
          validationState={(vitalProblems.heightCm ?? serverFields.heightCm) ? 'error' : 'none'}
        >
          <Input
            readOnly={busy}
            type="number"
            inputMode="decimal"
            step={0.5}
            value={vitals.heightCm === null ? '' : String(vitals.heightCm)}
            onChange={(_, d) => setVitals({ heightCm: d.value === '' ? null : Number(d.value) })}
          />
        </Field>
        <div className={styles.inline}>
          {vital('bloodGlucose', 'Blood glucose')}
          <Field label="Taken">
            <Select
              disabled={busy}
              value={vitals.glucoseTiming}
              onChange={(_, d) => setVitals({ glucoseTiming: d.value as GlucoseTiming })}
              aria-label="Glucose timing"
            >
              <option value="Random">Random</option>
              <option value="Fasting">Fasting</option>
              <option value="PostPrandial">After food</option>
            </Select>
          </Field>
        </div>
      </FormGrid>
      {error !== null && error !== undefined && !(isApiError(error) && error.isValidation) && (
        <MessageBar intent={repeated ? 'warning' : 'error'} layout="multiline">
          <MessageBarBody>
            {isApiError(error) ? error.userMessage : 'Nothing was saved.'}
            {repeated && ' If this is another person, save them anyway.'}
          </MessageBarBody>
          {repeated && (
            <MessageBarActions>
              <Button size="small" onClick={() => save(true)} disabled={busy}>
                Save anyway
              </Button>
            </MessageBarActions>
          )}
        </MessageBar>
      )}
      <div className={styles.actions}>
        {extraActions}
        <Button
          type="submit"
          appearance="primary"
          icon={busy ? <Spinner size="tiny" aria-hidden /> : <SaveRegular />}
          disabled={busy}
        >
          {saveLabel}
        </Button>
      </div>
    </form>
  );
}
