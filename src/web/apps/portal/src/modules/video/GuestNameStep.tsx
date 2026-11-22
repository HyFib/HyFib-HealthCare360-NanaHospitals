import { Button, Field, Input, makeStyles, tokens } from '@fluentui/react-components';
import { PersonRegular } from '@fluentui/react-icons';
import { useState, type FormEvent } from 'react';
import { useT } from '@/i18n';
import { cleanGuestName, GUEST_NAME_MAX } from './guestName';

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    gap: '16px',
    padding: '16px',
    borderRadius: tokens.borderRadiusXLarge,
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    '@media (min-width: 900px)': { padding: '24px' },
  },
  heading: { margin: 0, fontSize: tokens.fontSizeBase500, fontWeight: tokens.fontWeightSemibold },
  lead: { margin: 0, color: tokens.colorNeutralForeground2 },
  form: { display: 'flex', flexDirection: 'column', gap: '16px', maxWidth: '420px' },
  actions: { display: 'flex' },
});

/**
 * Before a guest joins with the SMS link: who is joining (TEL-03). The link works for whoever it reaches, so the doctor
 * sees each person waiting by the name they give here, and admits or declines them. The field starts empty, never with
 * the patient's name: whoever joins for her says who they are.
 */
export function GuestNameStep({ onContinue }: { onContinue: (name: string) => void }) {
  const styles = useStyles();
  const t = useT();
  const [name, setName] = useState('');
  const [invalid, setInvalid] = useState(false);

  const submit = (event: FormEvent) => {
    event.preventDefault();
    const clean = cleanGuestName(name);
    if (!clean) {
      setInvalid(true);
      return;
    }
    onContinue(clean);
  };

  return (
    <section className={styles.root} aria-labelledby="guest-name-title">
      <h2 id="guest-name-title" className={styles.heading}>
        {t('video.guest.name.title')}
      </h2>
      <p className={styles.lead}>{t('video.guest.name.body')}</p>
      <form className={styles.form} onSubmit={submit} noValidate>
        <Field
          label={t('video.guest.name.label')}
          hint={t('video.guest.name.hint')}
          required
          validationState={invalid ? 'error' : 'none'}
          validationMessage={invalid ? t('video.guest.name.invalid') : undefined}
        >
          <Input
            value={name}
            onChange={(_, data) => {
              setName(data.value);
              setInvalid(false);
            }}
            autoComplete="name"
            maxLength={GUEST_NAME_MAX}
            size="large"
            contentBefore={<PersonRegular aria-hidden />}
          />
        </Field>
        <div className={styles.actions}>
          <Button type="submit" appearance="primary" size="large">
            {t('video.guest.name.continue')}
          </Button>
        </div>
      </form>
    </section>
  );
}
