import {
  Button,
  Caption1,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Field,
  makeStyles,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  Text,
  Textarea,
  ToggleButton,
  tokens,
} from '@fluentui/react-components';
import {
  CheckmarkCircleRegular,
  DocumentArrowLeftRegular,
  DocumentTextRegular,
  PrintRegular,
} from '@fluentui/react-icons';
import { formatPhone, formatRelative, isApiError, normalizePhone, useSession } from '@hc360/core';
import { applyServerErrors, LEAVE_KEEPING_DRAFT, Page, PageHeader, Section, useNotify } from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute, useCanGoBack, useNavigate, useRouter } from '@tanstack/react-router';
import { useMemo, useState } from 'react';
import type { UseFormReturn } from 'react-hook-form';
import { printUhidCard } from '@/lib/print';
import { usePermission } from '@/lib/permissions';
import { useFormDraft } from '@/lib/useFormDraft';
import { abhaShareApi, abhaShareQueries, formFromShare, tokenLabel } from '@/modules/front-office/abhaShares';
import { CheckInDialog } from '@/modules/front-office/CheckInDialog';
import { NOT_DUPLICATE_REASON_LIMITS, patientApi, patientKeys, type DuplicateCandidate } from '@/modules/patients/api';
import { MobileVerification } from '@/modules/patients/MobileVerification';
import { PatientForm } from '@/modules/patients/PatientForm';
import { NOT_ON_PAPER, paperOf, type PaperEntry } from '@/modules/patients/downtimeApi';
import { PaperRegistrationFields } from '@/modules/patients/PaperRegistrationFields';
import {
  emptyPatientForm,
  toPatientPayload,
  whatsAppOptInOf,
  type PatientFormValues,
} from '@/modules/patients/validation';

interface RegisterSearch {
  name?: string;
  phone?: string;
  /** An ABHA profile shared at the counter (scan and share): the form is filled in from it. */
  share?: string;
}

export const Route = createFileRoute('/_app/patients/register')({
  validateSearch: (search: Record<string, unknown>): RegisterSearch => ({
    name: typeof search.name === 'string' ? search.name : undefined,
    phone: typeof search.phone === 'string' ? search.phone : undefined,
    share: typeof search.share === 'string' ? search.share : undefined,
  }),
  component: RegisterPatientPage,
});

const useStyles = makeStyles({
  done: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    gap: '6px',
    textAlign: 'center',
    padding: '8px 0',
  },
  uhid: {
    fontFamily: tokens.fontFamilyMonospace,
    fontSize: '32px',
    lineHeight: '40px',
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorBrandForeground1,
  },
  muted: { color: tokens.colorNeutralForeground3 },
  mobile: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    gap: '8px',
    flexWrap: 'wrap',
    marginTop: '8px',
  },
  candidates: { display: 'flex', flexDirection: 'column', gap: '8px', marginTop: '12px' },
  candidate: {
    padding: '8px 12px',
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
  },
});

interface Registered {
  id: string;
  uhid: string;
  fullName: string;
  ageSex: string;
  phone: string | null;
  /** When the desk verified the mobile number with a code (Verify mobile), if it did: optional, the registration is done either way. */
  phoneVerifiedAt: string | null;
}

function fullNameOf(values: PatientFormValues): string {
  return [values.title, values.firstName, values.middleName, values.lastName]
    .map((v) => v.trim())
    .filter(Boolean)
    .join(' ');
}

function ageSexOf(values: PatientFormValues): string {
  const sex = values.gender.charAt(0);
  if (values.ageMode === 'age') {
    return `${values.ageYears ?? 0}Y${values.ageMonths ? ` ${values.ageMonths}M` : ''} / ${sex}`;
  }
  const dob = new Date(values.dateOfBirth);
  const years = Number.isNaN(dob.getTime())
    ? null
    : Math.floor((Date.now() - dob.getTime()) / (365.25 * 24 * 3600 * 1000));
  return `${years ?? '—'}Y / ${sex}`;
}

function RegisterPatientPage() {
  const styles = useStyles();
  const navigate = useNavigate();
  const router = useRouter();
  const canGoBack = useCanGoBack();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const search = Route.useSearch();
  const facilityName = useSession((s) => s.user?.facilityName) ?? 'Nana Hospitals';
  // Verifying the mobile number with a code is for those who edit patients' details, as changing it is.
  const canRegister = usePermission('patients.register');
  const canReadContact = usePermission('patients.contact.read');
  const canVerifyPhone = canRegister && canReadContact;
  const [form, setForm] = useState<UseFormReturn<PatientFormValues> | null>(null);
  const draft = useFormDraft(form, 'patient-register');
  // The likely duplicates the server found; `note` when it found one more after the desk had looked (another desk's).
  const [duplicates, setDuplicates] = useState<{
    values: PatientFormValues;
    candidates: DuplicateCandidate[];
    note?: string;
  } | null>(null);
  // Why the patient is not the person in those records: the server needs it to register over them, and audits it.
  const [notDuplicateReason, setNotDuplicateReason] = useState('');
  const [reasonProblem, setReasonProblem] = useState<string | null>(null);
  const closeDuplicates = () => {
    setDuplicates(null);
    setNotDuplicateReason('');
    setReasonProblem(null);
  };
  const reasonGiven = notDuplicateReason.trim().length >= NOT_DUPLICATE_REASON_LIMITS.min;
  const [registered, setRegistered] = useState<Registered | null>(null);
  const [checkIn, setCheckIn] = useState(false);
  // A form filled in on paper while HC360 was down: the UHID and the time written on it.
  const [paperEntry, setPaperEntry] = useState<PaperEntry>(NOT_ON_PAPER);
  const [paperProblems, setPaperProblems] = useState<{ uhid?: string; at?: string }>({});

  const [firstName, ...rest] = (search.name ?? '').trim().split(/\s+/);
  const [defaults] = useState<PatientFormValues>(() => ({
    ...emptyPatientForm,
    firstName: firstName ?? '',
    lastName: rest.join(' '),
    phone: search.phone ?? '',
  }));

  // The share as it was when the page opened: registering takes it off the queue, which must not blank the form.
  const share = useQuery({
    ...abhaShareQueries.detail(search.share ?? ''),
    enabled: Boolean(search.share),
    staleTime: Infinity,
  });
  const fromShare = share.data?.status === 'Waiting' ? share.data : undefined;
  const formDefaults = useMemo(() => (fromShare ? formFromShare(fromShare) : defaults), [fromShare, defaults]);

  const register = useMutation({
    mutationFn: ({
      values,
      confirmed,
      reason = null,
      shown = null,
    }: {
      values: PatientFormValues;
      confirmed: boolean;
      reason?: string | null;
      shown?: string[] | null;
    }) =>
      patientApi.register({
        ...toPatientPayload(values),
        whatsAppOptIn: whatsAppOptInOf(values),
        privacyNoticeGiven: values.privacyNoticeGiven,
        confirmedNotDuplicate: confirmed,
        notDuplicateReason: reason,
        notDuplicateOf: shown,
        paper: paperOf(paperEntry).paper,
      }),
    onSuccess: (result, { values }) => {
      draft.clear();
      setPaperEntry(NOT_ON_PAPER);
      setPaperProblems({});
      // Saved: what the form shows is no longer an unsaved change, so leaving from the result does not ask.
      form?.reset(values);
      closeDuplicates();
      setRegistered({
        id: result.id,
        uhid: result.uhid,
        fullName: fullNameOf(values),
        ageSex: ageSexOf(values),
        phone: values.phone || null,
        phoneVerifiedAt: null,
      });
      void queryClient.invalidateQueries({ queryKey: patientKeys.all });
      if (fromShare) {
        // The share is done: the patient leaves the scan-and-share queue.
        abhaShareApi
          .registered(fromShare.id, result.id)
          .then(() => queryClient.invalidateQueries({ queryKey: ['abdm', 'shares'], exact: true }))
          .catch((error: unknown) => notify.error(error, 'Registered, but the ABHA share is still on the queue'));
      }
    },
    onError: (error, { values, confirmed }) => {
      const paperUhid = isApiError(error) ? (error.fieldErrors['paper.uhid']?.[0] ?? null) : null;
      const paperAt = isApiError(error) ? (error.fieldErrors['paper.registeredAt']?.[0] ?? null) : null;
      const reasonError = isApiError(error) ? (error.fieldErrors.notDuplicateReason?.[0] ?? null) : null;
      if (isApiError(error) && error.code === 'patient.possible_duplicate' && Array.isArray(error.data)) {
        // Asked again after the desk confirmed: another record was registered meanwhile, which the desk must see too.
        setDuplicates({
          values,
          candidates: error.data as DuplicateCandidate[],
          note: confirmed ? error.userMessage : undefined,
        });
      } else if (reasonError) {
        setReasonProblem(reasonError);
      } else if (paperUhid || paperAt) {
        setPaperProblems({ uhid: paperUhid ?? undefined, at: paperAt ?? undefined });
      } else if (isApiError(error) && error.code === 'downtime.uhid_entered') {
        setPaperProblems({ uhid: error.message });
      } else if (!(form && applyServerErrors(error, form.setError))) {
        notify.error(error, 'Could not register the patient');
      }
    },
  });

  const startAnother = () => {
    setRegistered(null);
    setCheckIn(false);
    form?.reset(emptyPatientForm);
    setTimeout(() => form?.setFocus('firstName'), 50);
  };

  // Done with this patient: back to the screen the desk came from (the front office board, a search), or the patient
  // list. The form was reset to what was saved, so leaving does not ask about unsaved changes.
  const finish = () => {
    setRegistered(null);
    setCheckIn(false);
    if (canGoBack) {
      router.history.back();
    } else {
      void navigate({ to: '/patients' });
    }
  };

  const printCard = () => {
    if (registered) {
      void printUhidCard({
        facilityName,
        uhid: registered.uhid,
        fullName: registered.fullName,
        ageSex: registered.ageSex,
        phone: registered.phone,
      }).catch((error: unknown) => notify.error(error, 'Printing failed'));
    }
  };

  return (
    <Page maxWidth={1400}>
      <PageHeader
        title="Register patient"
        subtitle="A UHID is issued on saving. Press Ctrl+S to save."
        breadcrumbs={[{ label: 'Patients', onClick: () => void navigate({ to: '/patients' }) }, { label: 'Register' }]}
        actions={
          // Rare (after downtime), so it does not take room on the form until asked for.
          <ToggleButton
            icon={<DocumentTextRegular />}
            checked={paperEntry.onPaper}
            onClick={() => {
              setPaperEntry((entry) => ({ ...entry, onPaper: !entry.onPaper }));
              setPaperProblems({});
            }}
          >
            Paper form
          </ToggleButton>
        }
      />

      {draft.saved && (
        <MessageBar intent="info" icon={<DocumentArrowLeftRegular />}>
          <MessageBarBody>
            An unsaved registration from {formatRelative(new Date(draft.saved.savedAt).toISOString())} was found on this
            computer.
          </MessageBarBody>
          <MessageBarActions>
            <Button onClick={draft.restore}>Restore it</Button>
            <Button appearance="subtle" onClick={draft.discard}>
              Discard
            </Button>
          </MessageBarActions>
        </MessageBar>
      )}

      {search.share && share.error && (
        <MessageBar intent="error">
          <MessageBarBody>The ABHA share could not be opened, so the form is blank.</MessageBarBody>
        </MessageBar>
      )}
      {share.data && !fromShare && (
        <MessageBar intent="warning">
          <MessageBarBody>
            Token {tokenLabel(share.data.tokenNumber)} has already left the queue, so the form is blank.
          </MessageBarBody>
        </MessageBar>
      )}
      {fromShare && (
        <MessageBar intent="info">
          <MessageBarBody>
            Filled in from the ABHA shared at token {tokenLabel(fromShare.tokenNumber)} ({fromShare.abhaAddress}). Check
            the details with the patient before saving.
          </MessageBarBody>
        </MessageBar>
      )}

      {paperEntry.onPaper && (
        <Section title="Paper form">
          <PaperRegistrationFields value={paperEntry} onChange={setPaperEntry} problems={paperProblems} />
        </Section>
      )}

      {!(search.share && share.isLoading) && (
        <PatientForm
          key={fromShare?.id ?? 'blank'}
          defaultValues={formDefaults}
          onSubmit={(values) => {
            const { problem } = paperOf(paperEntry);
            if (problem) {
              setPaperProblems(problem.includes('UHID') ? { uhid: problem } : { at: problem });
              return;
            }

            setPaperProblems({});
            register.mutate({ values, confirmed: false });
          }}
          busy={register.isPending}
          submitLabel="Register and issue UHID"
          checkDuplicates
          askWhatsAppOptIn
          onOpenCandidate={(c) => void navigate({ to: '/patients/$patientId', params: { patientId: c.id } })}
          onFormReady={setForm}
          leaveQuestion={LEAVE_KEEPING_DRAFT}
          secondaryActions={
            <Button appearance="subtle" onClick={() => void navigate({ to: '/patients' })}>
              Cancel
            </Button>
          }
        />
      )}

      <Dialog open={duplicates !== null} onOpenChange={(_, d) => !d.open && closeDuplicates()}>
        <DialogSurface>
          <DialogBody>
            <DialogTitle>This patient may already be registered</DialogTitle>
            <DialogContent>
              <Text>
                Registering the same person twice splits their medical history. Please check these records first.
              </Text>
              {duplicates?.note && (
                <MessageBar intent="warning" layout="multiline" style={{ marginTop: 8 }}>
                  <MessageBarBody>{duplicates.note}</MessageBarBody>
                </MessageBar>
              )}
              <div className={styles.candidates}>
                {duplicates?.candidates.map((c) => (
                  <div key={c.id} className={styles.candidate}>
                    <Text weight="semibold">{c.fullName}</Text>
                    <Caption1 block>
                      {c.uhid} · {c.age ?? '—'} / {c.gender.charAt(0)}
                      {c.phoneMasked ? ` · ${c.phoneMasked}` : ''} · {c.reason}
                    </Caption1>
                    <Button
                      size="small"
                      appearance="subtle"
                      onClick={() => void navigate({ to: '/patients/$patientId', params: { patientId: c.id } })}
                    >
                      Open this record
                    </Button>
                  </div>
                ))}
              </div>
              <Field
                label="Why is this a different person?"
                required
                style={{ marginTop: 12 }}
                hint={`For the audit trail, with the records above. At least ${NOT_DUPLICATE_REASON_LIMITS.min} characters.`}
                validationMessage={reasonProblem ?? undefined}
              >
                <Textarea
                  value={notDuplicateReason}
                  onChange={(_, data) => {
                    setNotDuplicateReason(data.value);
                    setReasonProblem(null);
                  }}
                  placeholder="For example: her sister; the same mobile number, another date of birth"
                  maxLength={NOT_DUPLICATE_REASON_LIMITS.max}
                  rows={2}
                  resize="vertical"
                />
              </Field>
            </DialogContent>
            <DialogActions>
              <Button onClick={closeDuplicates}>Go back</Button>
              <Button
                appearance="primary"
                disabled={register.isPending || !reasonGiven}
                onClick={() =>
                  duplicates &&
                  register.mutate({
                    values: duplicates.values,
                    confirmed: true,
                    reason: notDuplicateReason.trim(),
                    shown: duplicates.candidates.map((c) => c.id),
                  })
                }
              >
                It's a different person, register
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>

      <Dialog open={registered !== null && !checkIn} onOpenChange={(_, d) => !d.open && startAnother()}>
        <DialogSurface>
          <DialogBody>
            <DialogTitle>Patient registered</DialogTitle>
            <DialogContent>
              <div className={styles.done} role="status">
                <CheckmarkCircleRegular fontSize={40} color={tokens.colorPaletteGreenForeground1} />
                <Text size={400} weight="semibold">
                  {registered?.fullName}
                </Text>
                <Caption1 className={styles.muted}>UHID</Caption1>
                <span className={styles.uhid}>{registered?.uhid}</span>
                {registered?.phone && (
                  <div className={styles.mobile}>
                    <Caption1 className={styles.muted}>
                      Mobile {formatPhone(normalizePhone(registered.phone) ?? registered.phone)}
                    </Caption1>
                    <MobileVerification
                      patientId={registered.id}
                      phone={formatPhone(normalizePhone(registered.phone) ?? registered.phone)}
                      verifiedAt={registered.phoneVerifiedAt}
                      canVerify={canVerifyPhone}
                      onVerified={(done) =>
                        setRegistered((current) => current && { ...current, phoneVerifiedAt: done.verifiedAt })
                      }
                    />
                  </div>
                )}
              </div>
            </DialogContent>
            <DialogActions fluid>
              <Button icon={<PrintRegular />} onClick={printCard}>
                Print UHID card
              </Button>
              <Button
                onClick={() =>
                  registered && void navigate({ to: '/patients/$patientId', params: { patientId: registered.id } })
                }
              >
                Open profile
              </Button>
              <Button onClick={startAnother}>Register another</Button>
              <Button onClick={finish}>Done</Button>
              <Button appearance="primary" onClick={() => setCheckIn(true)} autoFocus>
                Check in now
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>

      {registered && (
        <CheckInDialog
          patient={{ id: registered.id, uhid: registered.uhid, fullName: registered.fullName }}
          open={checkIn}
          onClose={startAnother}
        />
      )}
    </Page>
  );
}
