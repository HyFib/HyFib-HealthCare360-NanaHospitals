import {
  Body1,
  Button,
  Caption1,
  Field,
  Input,
  makeStyles,
  MessageBar,
  MessageBarBody,
  Spinner,
  Subtitle1,
  Title2,
  tokens,
} from '@fluentui/react-components';
import { DataTrendingRegular, LockClosedRegular } from '@fluentui/react-icons';
import { auth, isApiError } from '@hc360/core';
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { signInMessage } from '@/lib/signInMessage';

const useStyles = makeStyles({
  page: {
    minHeight: '100vh',
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    padding: '24px 16px',
    boxSizing: 'border-box',
    backgroundColor: tokens.colorNeutralBackground2,
  },
  card: {
    width: '100%',
    maxWidth: '400px',
    display: 'flex',
    flexDirection: 'column',
    gap: '16px',
    padding: '28px 24px',
    boxSizing: 'border-box',
    borderRadius: tokens.borderRadiusXLarge,
    backgroundColor: tokens.colorNeutralBackground1,
    boxShadow: tokens.shadow8,
  },
  brand: { display: 'flex', alignItems: 'center', gap: '12px' },
  brandIcon: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    width: '40px',
    height: '40px',
    flexShrink: 0,
    borderRadius: tokens.borderRadiusLarge,
    backgroundColor: tokens.colorBrandBackground,
    color: tokens.colorNeutralForegroundOnBrand,
    fontSize: '24px',
  },
  heading: { display: 'flex', flexDirection: 'column' },
  title: { margin: 0 },
  muted: { color: tokens.colorNeutralForeground3 },
  form: { display: 'flex', flexDirection: 'column', gap: '12px' },
  actions: { display: 'flex', flexDirection: 'column', gap: '8px', marginTop: '4px' },
  note: { display: 'flex', gap: '6px', alignItems: 'flex-start', color: tokens.colorNeutralForeground3 },
  noteIcon: { flexShrink: 0, fontSize: '16px' },
});

type Step = { kind: 'password' } | { kind: 'code'; challengeId: string };

/**
 * Sign-in to the executive dashboard: the user name and password, then always a code from the authenticator app (the
 * server refuses an account without two-step verification here, and one that must change its password first). An
 * account that is not given the dashboard is told the same as a wrong password: this address is on the internet.
 */
export function SignIn({ notice }: { notice?: string | null }) {
  const styles = useStyles();
  const [step, setStep] = useState<Step>({ kind: 'password' });
  const [userName, setUserName] = useState('');
  const [password, setPassword] = useState('');
  const [code, setCode] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const passwordInput = useRef<HTMLInputElement>(null);
  const codeInput = useRef<HTMLInputElement>(null);
  const opened = useRef(false);

  // The field to fill in next has the focus, so that a phone's keyboard stays and a screen reader reads on from it. Not
  // when the page opens: the keyboard would cover half of it before it was read.
  useEffect(() => {
    if (step.kind === 'code') {
      codeInput.current?.focus();
    } else if (opened.current) {
      passwordInput.current?.focus();
    }
    opened.current = true;
  }, [step]);

  const submitPassword = async (event: FormEvent) => {
    event.preventDefault();
    if (busy || userName.trim() === '' || password === '') {
      return;
    }
    setError(null);
    setBusy(true);
    try {
      const result = await auth.login(userName.trim(), password);
      setPassword('');
      if (result.mfaRequired && result.challengeId) {
        setCode('');
        setStep({ kind: 'code', challengeId: result.challengeId });
      } else if (!result.accessToken) {
        setError('Sign-in did not complete. Please try again.');
      }
      // With a token the session is signed in, and the dashboard takes the place of this page.
    } catch (failure) {
      setError(signInMessage(failure));
      passwordInput.current?.focus();
      passwordInput.current?.select();
    } finally {
      setBusy(false);
    }
  };

  const submitCode = async (event: FormEvent) => {
    event.preventDefault();
    if (busy || step.kind !== 'code' || code.trim() === '') {
      return;
    }
    setError(null);
    setBusy(true);
    try {
      const result = await auth.verifyMfa(step.challengeId, code.replace(/\s+/g, ''));
      if (!result.accessToken) {
        setError('Sign-in did not complete. Please try again.');
      }
    } catch (failure) {
      if (isApiError(failure) && failure.code === 'auth.challenge_expired') {
        // Too many wrong codes, or too long: the password is asked for again.
        setStep({ kind: 'password' });
      } else {
        codeInput.current?.focus();
      }
      setCode('');
      setError(signInMessage(failure));
    } finally {
      setBusy(false);
    }
  };

  const startAgain = () => {
    setStep({ kind: 'password' });
    setCode('');
    setError(null);
  };

  return (
    <main className={styles.page}>
      <div className={styles.card}>
        <div className={styles.brand}>
          <span className={styles.brandIcon} aria-hidden>
            <DataTrendingRegular />
          </span>
          <div className={styles.heading}>
            <Title2 as="h1" className={styles.title}>
              Executive dashboard
            </Title2>
            <Caption1 className={styles.muted}>HealthCare360</Caption1>
          </div>
        </div>

        {notice && !error && (
          <MessageBar intent="info" layout="multiline">
            <MessageBarBody>{notice}</MessageBarBody>
          </MessageBar>
        )}
        {error && (
          <MessageBar intent="error" layout="multiline" role="alert">
            <MessageBarBody>{error}</MessageBarBody>
          </MessageBar>
        )}

        {step.kind === 'password' ? (
          <form className={styles.form} onSubmit={(e) => void submitPassword(e)} noValidate>
            <Subtitle1 as="h2" className={styles.title}>
              Sign in
            </Subtitle1>
            <Field label="User name" required>
              <Input
                name="username"
                autoComplete="username"
                autoCapitalize="none"
                spellCheck={false}
                value={userName}
                onChange={(_, d) => setUserName(d.value)}
                readOnly={busy}
              />
            </Field>
            <Field label="Password" required>
              <Input
                ref={passwordInput}
                name="password"
                type="password"
                autoComplete="current-password"
                value={password}
                onChange={(_, d) => setPassword(d.value)}
                readOnly={busy}
              />
            </Field>
            <div className={styles.actions}>
              <Button
                type="submit"
                appearance="primary"
                disabledFocusable={busy || userName.trim() === '' || password === ''}
                icon={busy ? <Spinner size="tiny" aria-hidden /> : undefined}
              >
                {busy ? 'Signing in…' : 'Continue'}
              </Button>
            </div>
          </form>
        ) : (
          <form className={styles.form} onSubmit={(e) => void submitCode(e)} noValidate>
            <Subtitle1 as="h2" className={styles.title}>
              Enter your code
            </Subtitle1>
            <Body1>Open your authenticator app and enter the code it shows for HealthCare360.</Body1>
            <Field label="Code" required>
              <Input
                ref={codeInput}
                name="code"
                inputMode="numeric"
                autoComplete="one-time-code"
                maxLength={32}
                value={code}
                onChange={(_, d) => setCode(d.value)}
                readOnly={busy}
              />
            </Field>
            <div className={styles.actions}>
              <Button
                type="submit"
                appearance="primary"
                disabledFocusable={busy || code.trim() === ''}
                icon={busy ? <Spinner size="tiny" aria-hidden /> : undefined}
              >
                {busy ? 'Checking…' : 'Sign in'}
              </Button>
              <Button appearance="subtle" onClick={startAgain} disabledFocusable={busy}>
                Start again
              </Button>
            </div>
          </form>
        )}

        <Caption1 className={styles.note}>
          <LockClosedRegular className={styles.noteIcon} aria-hidden />
          Only accounts the hospital has given the dashboard can sign in here, always with a code from an authenticator
          app. You are signed out after a while without use.
        </Caption1>
      </div>
    </main>
  );
}
