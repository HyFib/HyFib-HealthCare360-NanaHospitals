import {
  Button,
  Caption1,
  Checkbox,
  Field,
  Input,
  makeStyles,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  Spinner,
  Text,
  tokens,
} from '@fluentui/react-components';
import { ArrowClockwiseRegular, ArrowSyncRegular, SendRegular, SignOutRegular } from '@fluentui/react-icons';
import { formatDateTime, formatNumber, formatRelative } from '@hc360/core';
import { ConfirmDialog, ErrorState, LoadingState, Page, PageHeader, Section, StatusBadge, useNotify } from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute, Link } from '@tanstack/react-router';
import { useState } from 'react';
import { usePermission } from '@/lib/permissions';
import { IntegrationsTabs } from '@/modules/admin/IntegrationsTabs';
import { NoAccess } from '@/modules/admin/NoAccess';
import {
  COMMAND_LABELS,
  commandOutcome,
  testPhone,
  waitForCommand,
  whatsAppWebApi,
  whatsAppWebKeys,
  whatsAppWebQueries,
  whatsAppWebStateDisplay,
  type WhatsAppWebStatus,
} from '@/modules/admin/whatsAppWebApi';

export const Route = createFileRoute('/_app/admin/integrations/whatsapp-web')({
  component: WhatsAppWebPage,
});

const useStyles = makeStyles({
  column: { display: 'flex', flexDirection: 'column', gap: '12px' },
  row: { display: 'flex', gap: '8px', alignItems: 'center', flexWrap: 'wrap' },
  facts: { display: 'grid', gridTemplateColumns: 'auto 1fr', gap: '6px 16px', alignItems: 'baseline' },
  muted: { color: tokens.colorNeutralForeground3 },
  link: { display: 'flex', gap: '24px', flexWrap: 'wrap', alignItems: 'flex-start' },
  qr: {
    width: '264px',
    height: '264px',
    padding: '8px',
    backgroundColor: '#ffffff',
    borderRadius: tokens.borderRadiusMedium,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
  },
  steps: { margin: 0, paddingLeft: '20px', display: 'flex', flexDirection: 'column', gap: '4px', maxWidth: '420px' },
  test: { display: 'flex', gap: '8px', alignItems: 'flex-end', flexWrap: 'wrap' },
});

/**
 * WhatsApp Web (SRS WAW-02, WAW-08): the risks an administrator acknowledges before anything is sent, the session's
 * state, the QR code to link the hospital's WhatsApp Business app, relink, log out and a test message. The session runs
 * on the server that runs the background jobs; this page reads what it published and leaves it requests.
 */
function WhatsAppWebPage() {
  const styles = useStyles();
  const allowed = usePermission('admin.integrations.manage');
  const status = useQuery({ ...whatsAppWebQueries.status(), enabled: allowed });

  if (!allowed) {
    return (
      <Page>
        <PageHeader title="Integrations" />
        <NoAccess what="WhatsApp Web" />
      </Page>
    );
  }

  return (
    <Page>
      <PageHeader
        title="Integrations"
        subtitle="WhatsApp Web: the hospital’s own WhatsApp Business app, linked as a device, sends the WhatsApp messages. Unofficial: the Meta WhatsApp Cloud API is the supported way."
        actions={
          <Button icon={<ArrowClockwiseRegular />} onClick={() => void status.refetch()} disabled={status.isFetching}>
            Refresh
          </Button>
        }
      />
      <IntegrationsTabs selected="whatsapp-web" />
      {status.isLoading ? (
        <LoadingState label="Loading WhatsApp Web…" />
      ) : status.error || !status.data ? (
        <ErrorState
          error={status.error}
          onRetry={() => void status.refetch()}
          title="Could not load WhatsApp Web’s state"
        />
      ) : (
        <div className={styles.column}>
          <Risks status={status.data} />
          <Device status={status.data} />
          <TestMessage status={status.data} />
          <Limits status={status.data} />
        </div>
      )}
    </Page>
  );
}

/** The statement, and who acknowledged it when; or the box to tick and the button, for an administrator who accepts it. */
function Risks({ status }: { status: WhatsAppWebStatus }) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [accepted, setAccepted] = useState(false);
  const acknowledge = useMutation({
    mutationFn: () => whatsAppWebApi.acknowledge(status.statementVersion),
    onSuccess: () => {
      notify.success('Risks acknowledged', 'Your name and the time are recorded.');
      void queryClient.invalidateQueries({ queryKey: whatsAppWebKeys.all });
    },
    onError: (error) => notify.error(error, 'Could not record the acknowledgement'),
  });
  const done = status.acknowledgement;

  return (
    <Section
      title="Risks"
      description="What an administrator accepts for the hospital before WhatsApp Web sends anything."
    >
      <div className={styles.column}>
        <MessageBar intent="warning" layout="multiline">
          <MessageBarBody>
            <MessageBarTitle>Unofficial, and against WhatsApp’s terms of service</MessageBarTitle>
            {status.statement}
          </MessageBarBody>
        </MessageBar>
        {done ? (
          <Text>
            Acknowledged by <strong>{done.acknowledgedByName}</strong> on {formatDateTime(done.acknowledgedAt)}{' '}
            <span className={styles.muted}>(statement version {done.statementVersion})</span>.
          </Text>
        ) : (
          <>
            <Text>
              Nobody has acknowledged this statement yet: the session does not start, and WhatsApp messages wait, until
              an administrator does.
            </Text>
            <Checkbox
              checked={accepted}
              onChange={(_, data) => setAccepted(data.checked === true)}
              label="I have read the statement above and accept these risks for the hospital."
            />
            <div className={styles.row}>
              <Button
                appearance="primary"
                disabled={!accepted || acknowledge.isPending}
                icon={acknowledge.isPending ? <Spinner size="tiny" aria-hidden /> : undefined}
                onClick={() => acknowledge.mutate()}
              >
                Acknowledge the risks
              </Button>
              <Caption1 className={styles.muted}>Your name and the time are recorded.</Caption1>
            </div>
          </>
        )}
      </div>
    </Section>
  );
}

/** The session's state, the QR code while it waits to be linked, and Relink and Log out. */
function Device({ status }: { status: WhatsAppWebStatus }) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const canConfigure = usePermission('admin.settings.manage');
  const [confirming, setConfirming] = useState<'Relink' | 'LogOut' | null>(null);
  const display = whatsAppWebStateDisplay(status);
  const qr = useQuery({ ...whatsAppWebQueries.qr(), enabled: status.hasQr });
  // The session carries a request out within seconds; it is followed until then, and the state looked at again.
  const follow = useMutation({
    mutationFn: (id: string) => waitForCommand(id),
    onSettled: () => void queryClient.invalidateQueries({ queryKey: whatsAppWebKeys.status }),
  });
  const request = useMutation({
    mutationFn: (kind: 'Relink' | 'LogOut') => (kind === 'Relink' ? whatsAppWebApi.relink() : whatsAppWebApi.logOut()),
    onSuccess: (command) => {
      setConfirming(null);
      follow.mutate(command.id);
    },
    onError: (error) => notify.error(error, 'Could not send the request'),
  });
  const shown = follow.data ?? request.data ?? status.lastCommand;
  const outcome = shown ? commandOutcome(shown) : null;
  const usable = status.chosen && status.acknowledgement !== null;

  return (
    <Section
      title="Linked device"
      description="The hospital’s WhatsApp Business app links HC360 as one of its devices, as WhatsApp Web on a computer would be."
      actions={
        <>
          <Button icon={<ArrowSyncRegular />} disabled={!usable} onClick={() => setConfirming('Relink')}>
            Relink
          </Button>
          <Button icon={<SignOutRegular />} disabled={!usable} onClick={() => setConfirming('LogOut')}>
            Log out
          </Button>
        </>
      }
    >
      <div className={styles.column}>
        <div className={styles.facts}>
          <Text weight="semibold">State</Text>
          <span className={styles.row}>
            <StatusBadge status={status.state} tone={display.tone} label={display.label} />
            {status.stateSince && (
              <Caption1 className={styles.muted} title={formatDateTime(status.stateSince)}>
                since {formatRelative(status.stateSince)}
              </Caption1>
            )}
          </span>
          <Text weight="semibold">What to do</Text>
          <Text>{display.hint}</Text>
          {status.detail && (
            <>
              <Text weight="semibold">Details</Text>
              <Text>{status.detail}</Text>
            </>
          )}
          <Text weight="semibold">Sent today</Text>
          <Text>
            {formatNumber(status.sentToday)} of {formatNumber(status.limits.dailyCap)}
            {status.lastSentAt && <span className={styles.muted}> · last {formatRelative(status.lastSentAt)}</span>}
          </Text>
          {status.server && (
            <>
              <Text weight="semibold">Runs on</Text>
              <Text>
                {status.server}
                <span className={styles.muted}> (the server that runs the background jobs)</span>
              </Text>
            </>
          )}
        </div>

        {!status.chosen && (
          <MessageBar intent="info" layout="multiline">
            <MessageBarBody>
              WhatsApp Web runs only when it is the provider in the WhatsApp settings for all facilities, with WhatsApp
              switched on.{' '}
              {canConfigure ? (
                <Link to="/admin/integrations/configure/$name" params={{ name: 'whatsapp' }}>
                  Open the WhatsApp settings
                </Link>
              ) : (
                'Changing it needs the “Change system settings” permission.'
              )}
            </MessageBarBody>
          </MessageBar>
        )}

        {status.hasQr && (
          <div className={styles.link}>
            {qr.data ? (
              <img
                className={styles.qr}
                src={qr.data.image}
                alt="QR code that links the hospital’s WhatsApp Business app to HC360"
              />
            ) : (
              <div className={styles.qr}>
                <LoadingState label="Loading the QR code…" />
              </div>
            )}
            <ol className={styles.steps}>
              <li>Open WhatsApp Business on the hospital’s phone.</li>
              <li>Tap Settings (or the ⋮ menu), then Linked devices, then Link a device.</li>
              <li>Point the phone at this code.</li>
              <li className={styles.muted}>
                WhatsApp shows a new code every 20 seconds or so; this page shows the newest. Only the hospital’s own
                phone should scan it: whichever phone scans it is the one HC360 sends from.
              </li>
            </ol>
          </div>
        )}

        {shown && (
          <Caption1 className={outcome?.tone === 'danger' ? undefined : styles.muted}>
            {COMMAND_LABELS[shown.kind]} asked {formatRelative(shown.requestedAt)}:{' '}
            {outcome ? outcome.text : 'waiting for the server that runs WhatsApp Web…'}
          </Caption1>
        )}
      </div>

      <ConfirmDialog
        open={confirming === 'Relink'}
        title="Relink WhatsApp Web?"
        confirmLabel="Relink"
        busy={request.isPending}
        onConfirm={() => request.mutate('Relink')}
        onCancel={() => setConfirming(null)}
      >
        Unlinks the device if it is linked and shows a new QR code to scan. WhatsApp messages wait until it is linked
        again.
      </ConfirmDialog>
      <ConfirmDialog
        open={confirming === 'LogOut'}
        title="Log WhatsApp Web out?"
        confirmLabel="Log out"
        destructive
        busy={request.isPending}
        onConfirm={() => request.mutate('LogOut')}
        onCancel={() => setConfirming(null)}
      >
        Unlinks the device and deletes its keys from the server. Nothing is sent through WhatsApp Web until someone
        presses Relink and links it again; meanwhile WhatsApp messages wait, and those older than seven days are given
        up.
      </ConfirmDialog>
    </Section>
  );
}

/** A test message to a number the administrator enters, sent through the linked device like any other message. */
function TestMessage({ status }: { status: WhatsAppWebStatus }) {
  const styles = useStyles();
  const notify = useNotify();
  const [number, setNumber] = useState('');
  const [problem, setProblem] = useState<string | null>(null);
  const follow = useMutation({
    mutationFn: (id: string) => waitForCommand(id),
    onSuccess: (command) => {
      if (!command.completedAt) {
        return;
      }
      if (command.succeeded) {
        notify.success('Test message sent', 'Check the phone you sent it to.');
      } else {
        notify.warning('Test message not sent', command.result ?? undefined);
      }
    },
  });
  const send = useMutation({
    mutationFn: (phone: string) => whatsAppWebApi.test(phone),
    onSuccess: (command) => follow.mutate(command.id),
    onError: (error) => notify.error(error, 'Could not ask for the test'),
  });
  const command = follow.data ?? send.data;
  const waiting = follow.isPending;
  const outcome = command ? commandOutcome(command) : null;

  const submit = () => {
    const checked = testPhone(number);
    if ('problem' in checked) {
      setProblem(checked.problem);
      return;
    }
    setProblem(null);
    send.mutate(checked.phone);
  };

  return (
    <Section
      title="Test message"
      description="Sends a short test message through the linked device. It waits its turn like any other message and counts towards the daily caps."
    >
      <div className={styles.column}>
        <div className={styles.test}>
          <Field
            label="Mobile number"
            validationMessage={problem ?? undefined}
            validationState={problem ? 'error' : 'none'}
          >
            <Input
              value={number}
              onChange={(_, data) => setNumber(data.value)}
              placeholder="98765 43210"
              inputMode="tel"
              autoComplete="off"
            />
          </Field>
          <Button
            icon={send.isPending || waiting ? <Spinner size="tiny" aria-hidden /> : <SendRegular />}
            disabled={send.isPending || waiting || status.state !== 'Linked' || !status.live}
            onClick={submit}
          >
            Send test
          </Button>
        </div>
        {status.state !== 'Linked' && (
          <Caption1 className={styles.muted}>Link the device first: a test goes only through a linked device.</Caption1>
        )}
        {command && (
          <Caption1 className={outcome?.tone === 'danger' ? undefined : styles.muted}>
            {outcome
              ? outcome.text
              : waiting
                ? 'Waiting for its turn on the server that runs WhatsApp Web…'
                : 'Not carried out yet: the server that runs WhatsApp Web has not taken it. Look at the integration log later.'}
          </Caption1>
        )}
      </div>
    </Section>
  );
}

/** The pace and caps in force, and which page selectors; changed in the WhatsApp settings. */
function Limits({ status }: { status: WhatsAppWebStatus }) {
  const styles = useStyles();
  const canConfigure = usePermission('admin.settings.manage');
  const { limits } = status;
  const custom = status.selectorVersion !== status.shippedSelectorVersion;
  return (
    <Section
      title="Pace and limits"
      description="Slow, small sending lowers the risk of a ban but does not remove it."
      actions={
        canConfigure ? (
          <Link to="/admin/integrations/configure/$name" params={{ name: 'whatsapp' }}>
            Change in the WhatsApp settings
          </Link>
        ) : undefined
      }
    >
      <div className={styles.facts}>
        <Text weight="semibold">Between messages</Text>
        <Text>
          At least {formatNumber(limits.minimumSecondsBetweenSends)} seconds, plus up to{' '}
          {formatNumber(limits.jitterSeconds)} at random
        </Text>
        <Text weight="semibold">Each day</Text>
        <Text>
          At most {formatNumber(limits.dailyCap)} messages, and {formatNumber(limits.perRecipientDailyCap)} to any one
          number
        </Text>
        <Text weight="semibold">STOP and START</Text>
        <Text>
          {limits.scanForOptOuts
            ? 'Looked for in unread chats while idle; nothing else in a chat is read or kept'
            : 'Not looked for: patients’ STOP replies must be handled by hand'}
        </Text>
        <Text weight="semibold">System health warns</Text>
        <Text>
          After {formatNumber(limits.alertAfterMinutes)} minutes unlinked or offline, and when the daily cap is reached
        </Text>
        <Text weight="semibold">Page selectors</Text>
        <Text>
          {custom ? `Your own, version ${status.selectorVersion}` : `As shipped, version ${status.selectorVersion}`}
          {custom && <span className={styles.muted}> (HC360 ships {status.shippedSelectorVersion})</span>}
        </Text>
      </div>
    </Section>
  );
}
