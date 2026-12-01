import {
  Badge,
  Button,
  Caption1,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Field,
  Input,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  SearchBox,
  Switch,
  Text,
  Textarea,
  tokens,
} from '@fluentui/react-components';
import { AddRegular, LockClosedRegular } from '@fluentui/react-icons';
import { formatRelative } from '@hc360/core';
import {
  DataTable,
  FilterBar,
  Page,
  PageHeader,
  Section,
  useNotify,
  useUnsavedChanges,
  useValuesChanged,
} from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute, Link } from '@tanstack/react-router';
import { useMemo, useState } from 'react';
import { PUBLIC_SETTINGS_KEY } from '@/lib/lookups';
import {
  adminQueries,
  settingsApi,
  type SaveSettingBody,
  type SettingChangeCheck,
  type SettingDto,
} from '@/modules/admin/api';
import { PendingGrantNotice } from '@/modules/admin/PendingGrantNotice';
import { isFeatureSettingKey, isValidSettingKey, settingWarning } from '@/modules/admin/settingsForms';

export const Route = createFileRoute('/_app/admin/settings')({
  component: SettingsPage,
});

/**
 * Well-known settings with a friendly explanation (any other key can still be added). Feature switches
 * (`features.*`) have their own screen, Hospital setup > Features.
 */
const KNOWN: Record<string, string> = {
  'ui.idleLockMinutes':
    'Minutes of inactivity before a workstation locks (10 if not set, 0 turns it off). The server keeps the lock.',
  'ui.biometricUnlock':
    "Whether staff may unlock their locked screen with the device's Windows Hello, fingerprint or face (off if not set, true turns it on, for the hospital or one facility). Only where each staff member has their own Windows login: on a shared Windows login, whoever can unlock it with Windows Hello could unlock a colleague's screen. The PIN and the password always work.",
  'security.administrationRequiresDesktop':
    'Whether administration (users and roles, settings, devices, backups, integrations, the audit log) works only in HC360 Desktop on a computer IT has enrolled (on if not set; false lets any browser signed in as an administrator do it too). For the whole hospital.',
  'security.maxSessionsPerUser':
    'How many sessions one staff account may have at once (3 if not set, 0 for no limit). Signing in once more signs out the one used least recently.',
  'alerts.oncallPhone':
    "IT's mobile number, or several separated by commas (each gets every alert), which gets an SMS for each critical warning in System health (a day later again while it lasts), and when the server's WiFi drops or its adapter disappears, its signal stays weak, or its network is not secure. With MSG91, the system.alert SMS template needs its DLT template id.",
  'alerts.oncallWhatsApp':
    'Also send those alerts to the on-call number on WhatsApp (off if not set, true turns it on). The WhatsApp provider must have the system_alert template approved.',
  'alerts.escalationPhone':
    'The second contact (say, the IT head): gets the SMS of a critical alert nobody acknowledged in time, or that reached nobody at IT on-call. Not set: it goes on to HyFib support.',
  'alerts.supportPhone':
    "HyFib support's number: gets the SMS of a critical alert the second contact did not acknowledge in time either, with the hospital's name. Not set: nobody is paged after the second contact.",
  'alerts.escalateMinutes':
    'Minutes IT on-call has to acknowledge a critical alert before the second contact is paged (15 if not set, 0 to 1440; 0 pages at the next check, within five minutes).',
  'alerts.supportMinutes': 'Minutes the second contact has before HyFib support is paged (30 if not set, 0 to 1440).',
  'alerts.heartbeatUrl.secret':
    "The address a heartbeat monitor outside the hospital gives (a dead-man's switch): the server that runs the jobs fetches it every few minutes while the database answers, and the monitor raises its alarm when that stops, as in a power cut or a stopped server. https, or http to a private address on the hospital's network. Kept encrypted and never shown again: whoever has it could fetch it and hide an outage.",
  'alerts.heartbeatMinutes':
    'Minutes between heartbeats (5 if not set, 1 to 60). Give the monitor a period to match, and a grace time of a few minutes.',
  'backup.offsite':
    'The off-site copy of the backups, for the whole hospital: the S3-compatible bucket outside the building that every verified backup is uploaded to within 15 minutes (enabled, endpoint, region, bucket, prefix, pathStyle), how long each copy is locked there (retainDays, 35 if not set, 0 for no lock) and how far back older backups go too (backfillDays, 7 if not set). Easiest set under Administration › Backups, Off-site copy. A change waits for a second administrator.',
  'backup.offsite.secret':
    'The access key the off-site uploads are signed with ({ "accessKeyId": …, "secretAccessKey": … }): one that may upload but not delete. Kept encrypted and never shown again.',
  'security.antiAutomation.enabled':
    'Ask the patient portal’s sign-in and feedback forms for a proof of work, against scripts (on unless set to false).',
  'security.antiAutomation.bits':
    'Work asked of every browser, in bits (14 if not set: under a second on a mid-range phone). Each bit doubles it; at most 20.',
  'security.antiAutomation.maxBits':
    'The most work asked of an address or number that keeps failing, in bits (18 if not set; at most 20, which a mid-range phone does in under a minute).',
  'billing.rateList.language':
    "A facility's local language, which its rate list is displayed in beside English and its services' names are printed in: a code or name, such as kn or Kannada (if not set, the official language of the facility's state). For the hospital or one facility.",
  'billing.rateList.publish':
    "Whether a facility's rate list is on the patient portal for anyone to read without signing in (on if not set, false keeps it off, for the hospital or one facility). The counter prints it either way.",
  'cssd.biIntervalDays':
    "How many hospital days a sterilizer's biological indicator (BI) test cycle covers the loads without a BI of their own that run after it (1 if not set: a BI on each day the sterilizer is used, as AAMI ST79 prefers; at most 7). Past it such a load is held until it is released early on a clinical reason. Lengthening it waits for a second administrator.",
  'cssd.biMaxIncubationHours':
    "How many hours after a sterilizer cycle its biological indicator (BI) is read (48 if not set, at most 168 for ethylene oxide BIs). A BI still unread past it no longer counts as the sterilizer's BI test, so the loads without a BI of their own after it are held, and CSSD is told to read it. Raising it waits for a second administrator.",
  'cssd.requalificationPasses':
    'How many empty BI test cycles in a row must pass after a failed biological indicator before the sterilizer takes loads again (1 if not set, at most 10). The number in force when a BI fails applies to that failure. AAMI ST79 advises three after a failure with no cause found. Lowering it waits for a second administrator.',
  'supportservices.diet.chargesEnabled':
    "Whether an admitted patient's diet is charged to the in-patient bill, once a day at the diet's rate (off if not set, true turns it on, for the hospital or one facility). Leave it off where food is included in the bed charge.",
};

const FEATURE_SWITCH_NOTE = 'A feature switch. Turn it on or off under Hospital setup, Features.';

function explanation(key: string): string | undefined {
  return KNOWN[key] ?? (isFeatureSettingKey(key) ? FEATURE_SWITCH_NOTE : undefined);
}

function display(value: unknown): string {
  if (value === null || value === undefined) {
    return '—';
  }
  return typeof value === 'string' ? value : JSON.stringify(value);
}

/**
 * Key/value configuration (SRS MNT-03). Values are JSON; secrets (API keys for SMS/WhatsApp/payment gateways) are
 * encrypted on the server and never sent back to the screen. A change that loosens a control (switched off, a limit
 * raised, a value cleared) or changes where money, patients' data or alerts go waits for a second administrator: the
 * dialog asks why before it asks, and the list shows the change waiting.
 */
function SettingsPage() {
  const settings = useQuery(adminQueries.settings());
  const [term, setTerm] = useState('');
  const [editing, setEditing] = useState<SettingDto | 'new' | null>(null);

  const rows = useMemo(() => {
    const t = term.trim().toLowerCase();
    return (settings.data ?? []).filter(
      (s) => !t || s.key.toLowerCase().includes(t) || (s.description ?? '').toLowerCase().includes(t),
    );
  }, [settings.data, term]);

  return (
    <Page>
      <PageHeader
        title="Settings"
        subtitle="Hospital-wide configuration. Changes take effect within five minutes."
        actions={
          <Button appearance="primary" icon={<AddRegular />} onClick={() => setEditing('new')}>
            Add setting
          </Button>
        }
      />
      <Section flush>
        <div style={{ padding: '0 16px 12px' }}>
          <FilterBar>
            <Field label="Search" style={{ flex: '1 1 260px' }}>
              <SearchBox value={term} onChange={(_, d) => setTerm(d.value)} placeholder="Setting name or description" />
            </Field>
          </FilterBar>
        </div>
        <DataTable
          ariaLabel="Settings"
          rows={rows}
          loading={settings.isLoading}
          error={settings.error}
          onRetry={() => void settings.refetch()}
          getRowId={(s) => s.id}
          onRowClick={setEditing}
          columns={[
            {
              key: 'key',
              header: 'Setting',
              render: (s) => (
                <span>
                  <Text font="monospace" weight="semibold">
                    {s.key}
                  </Text>
                  {(s.description ?? explanation(s.key)) && (
                    <Caption1 block style={{ color: tokens.colorNeutralForeground3 }}>
                      {s.description ?? explanation(s.key)}
                    </Caption1>
                  )}
                </span>
              ),
            },
            {
              key: 'value',
              header: 'Value',
              render: (s) => (
                <span>
                  {s.isSecret ? (
                    <Badge appearance="tint" icon={<LockClosedRegular />}>
                      {s.hasValue ? 'Set (hidden)' : 'Not set'}
                    </Badge>
                  ) : (
                    <Text font="monospace">{display(s.value)}</Text>
                  )}
                  {s.pending && (
                    <Caption1 block style={{ color: tokens.colorNeutralForeground3 }}>
                      Waiting for approval: {s.pending.summary}
                    </Caption1>
                  )}
                </span>
              ),
            },
            {
              key: 'scope',
              header: 'Applies to',
              priority: 'low',
              width: 130,
              render: (s) => (s.facilityId ? 'This facility' : 'All facilities'),
            },
            {
              key: 'updated',
              header: 'Changed',
              priority: 'low',
              width: 130,
              render: (s) => (s.updatedAt ? formatRelative(s.updatedAt) : '—'),
            },
          ]}
          emptyTitle="No settings yet"
          emptyDescription="Defaults are used until a setting is added here."
          size="small"
        />
      </Section>
      {editing && <SettingDialog setting={editing === 'new' ? null : editing} onClose={() => setEditing(null)} />}
    </Page>
  );
}

function SettingDialog({ setting, onClose }: { setting: SettingDto | null; onClose: () => void }) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [key, setKey] = useState(setting?.key ?? '');
  const [secret, setSecret] = useState(setting?.isSecret ?? false);
  const [raw, setRaw] = useState(
    setting && !setting.isSecret && setting.value !== undefined && setting.value !== null
      ? JSON.stringify(setting.value, null, 2)
      : '',
  );
  const [description, setDescription] = useState(setting?.description ?? '');

  // Anything that parses as JSON is stored as JSON; other text is stored as a plain string (no quotes needed).
  const value = useMemo<unknown>(() => {
    const text = raw.trim();
    if (!text) {
      return null;
    }
    try {
      return JSON.parse(text) as unknown;
    } catch {
      return text;
    }
  }, [raw]);

  const keyValid = isValidSettingKey(key);
  const keepSecret = secret && Boolean(setting?.hasValue) && !raw;
  const [reason, setReason] = useState('');

  const body: SaveSettingBody = {
    value,
    facilityId: setting?.facilityId ?? null,
    secret,
    description: description.trim() || null,
    // The value as shown (none when adding): one saved meanwhile is not overwritten (REL-04).
    version: setting?.version,
  };
  // What the server said this very change does; any edit after it asks again.
  const changeKey = JSON.stringify([key, value, secret]);
  const [checked, setChecked] = useState<{ change: string; check: SettingChangeCheck } | null>(null);
  const waits = checked?.change === changeKey && checked.check.waits ? checked.check : null;

  // Saving first asks the server whether the change waits for a second administrator; only then is a reason asked for,
  // and the change is sent once, with it.
  const save = useMutation({
    mutationFn: async () => {
      if (!waits) {
        const check = await settingsApi.check(key, body);
        if (check.waits) {
          return { kind: 'check' as const, check };
        }
      }
      return {
        kind: 'sent' as const,
        asked: await settingsApi.save(key, { ...body, reason: waits ? reason.trim() : null }),
      };
    },
    onSuccess: (outcome) => {
      if (outcome.kind === 'check') {
        setChecked({ change: changeKey, check: outcome.check });
        return;
      }
      if (outcome.asked) {
        notify.success(
          'Asked for approval',
          `${outcome.asked.summary}. Another administrator decides it; until then the setting stays as it is.`,
        );
      } else {
        notify.success('Setting saved');
      }
      void queryClient.invalidateQueries({ queryKey: ['admin', 'settings'] });
      void queryClient.invalidateQueries({ queryKey: PUBLIC_SETTINGS_KEY });
      onClose();
    },
    onError: (error) => notify.error(error, 'Could not save the setting'),
  });

  const guard = useUnsavedChanges({
    dirty: useValuesChanged({ key, secret, raw, description, reason }),
    busy: save.isPending,
    onClose,
  });

  return (
    <Dialog open onOpenChange={guard.onOpenChange}>
      <DialogSurface style={{ maxWidth: 640 }}>
        <DialogBody>
          <DialogTitle>{setting ? setting.key : 'Add setting'}</DialogTitle>
          <DialogContent style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
            {setting?.pending && (
              <PendingGrantNotice
                approvalId={setting.pending.approvalId}
                what={setting.pending.summary}
                requestedBy={setting.pending.requestedBy}
                requestedAt={setting.pending.requestedAt}
                decides="Another administrator who may change settings decides it; until then the setting stays as it is."
              />
            )}
            {!setting && (
              <Field
                label="Setting name"
                required
                hint="Dotted name, e.g. ui.idleLockMinutes or integrations.sms.apiKey"
                validationMessage={
                  key && !keyValid ? 'Use letters, digits, dots, dashes or underscores, like section.name' : undefined
                }
                validationState={key && !keyValid ? 'error' : 'none'}
              >
                <Input value={key} onChange={(_, d) => setKey(d.value.trim())} />
              </Field>
            )}
            {KNOWN[key] && <Caption1>{KNOWN[key]}</Caption1>}
            {settingWarning(key) && (
              <MessageBar intent="warning" layout="multiline">
                <MessageBarBody>{settingWarning(key)}</MessageBarBody>
              </MessageBar>
            )}
            {isFeatureSettingKey(key) && (
              <MessageBar intent="info" layout="multiline">
                <MessageBarBody>
                  Feature switches are turned on and off under Hospital setup,{' '}
                  <Link to="/setup/features" onClick={onClose}>
                    Features
                  </Link>
                  , which explains what each one turns off. A value saved here for one facility overrides it there.
                </MessageBarBody>
              </MessageBar>
            )}
            <Switch
              checked={secret}
              onChange={(_, d) => setSecret(d.checked)}
              label="Secret (API key or password). Stored encrypted and never shown again."
            />
            <Field label="Value" hint={secret ? 'Enter the new secret.' : 'Text, a number, true/false, or JSON'}>
              {secret ? (
                <Input type="password" value={raw} onChange={(_, d) => setRaw(d.value)} autoComplete="off" />
              ) : (
                <Textarea
                  value={raw}
                  onChange={(_, d) => setRaw(d.value)}
                  rows={4}
                  textarea={{ style: { fontFamily: 'Consolas, monospace' } }}
                />
              )}
            </Field>
            <Field label="Description">
              <Input value={description} onChange={(_, d) => setDescription(d.value)} maxLength={500} />
            </Field>
            {keepSecret && (
              <MessageBar intent="info">
                <MessageBarBody>The current secret stays as it is unless you type a new one.</MessageBarBody>
              </MessageBar>
            )}
            {waits && (
              <>
                <MessageBar intent="warning" layout="multiline">
                  <MessageBarBody>
                    <MessageBarTitle>Waits for a second administrator</MessageBarTitle>
                    {waits.setting}: {waits.from} → {waits.to}. {waits.controls} Another administrator who may change
                    settings decides it; until then the setting stays as it is.
                  </MessageBarBody>
                </MessageBar>
                <Field label="Reason, for the administrator who decides" required>
                  <Textarea value={reason} onChange={(_, d) => setReason(d.value)} rows={2} maxLength={500} />
                </Field>
              </>
            )}
          </DialogContent>
          <DialogActions>
            <Button onClick={guard.requestClose}>Cancel</Button>
            <Button
              appearance="primary"
              disabled={!keyValid || save.isPending || keepSecret || (waits !== null && !reason.trim())}
              onClick={() => save.mutate()}
            >
              {waits ? 'Ask for approval' : 'Save'}
            </Button>
          </DialogActions>
        </DialogBody>
        {guard.dialogs}
      </DialogSurface>
    </Dialog>
  );
}
