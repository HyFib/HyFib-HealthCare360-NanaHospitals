import {
  Button,
  Caption1,
  Link,
  makeStyles,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  Text,
  tokens,
  type MessageBarProps,
} from '@fluentui/react-components';
import { formatDateTime } from '@hc360/core';
import { ConfirmDialog, ErrorState, Section, useNotify } from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { usePermission } from '@/lib/permissions';
import {
  codePage,
  connectDocumentsOneDrive,
  disconnectDocumentsOneDrive,
  documentsOneDriveQueries,
  spaceText,
  waitingText,
  type DocumentsOneDriveStatus,
} from './documentsOneDriveApi';

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', gap: '12px' },
  rows: { display: 'grid', gridTemplateColumns: 'minmax(120px, auto) 1fr', gap: '6px 16px' },
  label: { color: tokens.colorNeutralForeground3 },
  steps: { margin: 0, paddingLeft: '20px', display: 'flex', flexDirection: 'column', gap: '6px' },
  code: {
    fontFamily: tokens.fontFamilyMonospace,
    fontSize: tokens.fontSizeBase500,
    fontWeight: tokens.fontWeightSemibold,
  },
  buttons: { display: 'flex', flexWrap: 'wrap', gap: '8px' },
});

const TITLE = 'Documents in OneDrive';

const CONNECT_LABEL: Record<DocumentsOneDriveStatus['state'], string> = {
  off: 'Connect OneDrive',
  not_connected: 'Connect OneDrive',
  connecting: 'Get a new code',
  connected: 'Connect again',
  ended: 'Connect again',
};

/**
 * The copy of every document to a personal account's OneDrive, for a hospital without Microsoft 365: whether it is
 * connected, to whose account, and what is wrong when it is not; and, for holders of `admin.system.manage`, connecting it
 * with a code its owner types at Microsoft's own page. HC360 never asks for the account's password. Shown only when HC360
 * is set up for a personal account's OneDrive.
 */
export function DocumentsOneDrive() {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const canConnect = usePermission('admin.system.manage');
  const [confirming, setConfirming] = useState(false);
  const { queryKey } = documentsOneDriveQueries.status();
  const query = useQuery(documentsOneDriveQueries.status());
  const show = (status: DocumentsOneDriveStatus) => queryClient.setQueryData(queryKey, status);

  const connect = useMutation({
    mutationFn: connectDocumentsOneDrive,
    onSuccess: show,
    onError: (error) => notify.error(error, 'Could not start connecting the OneDrive'),
  });
  const disconnect = useMutation({
    mutationFn: disconnectDocumentsOneDrive,
    onSuccess: (status) => {
      show(status);
      setConfirming(false);
      notify.info('OneDrive disconnected', 'Documents are kept on this server alone until one is connected again.');
    },
    onError: (error) => notify.error(error, 'Could not disconnect the OneDrive'),
  });

  if (query.error) {
    return (
      <Section title={TITLE}>
        <ErrorState
          error={query.error}
          title="Could not load the OneDrive connection"
          onRetry={() => void query.refetch()}
        />
      </Section>
    );
  }
  const status = query.data;
  if (!status || status.state === 'off') {
    return null;
  }

  const connected = status.state === 'connected';
  const space = spaceText(status);
  return (
    <Section
      title={TITLE}
      description="Every document is copied to HC360's own folder in this OneDrive, locked with the hospital's keys before it leaves this server: whoever opens the OneDrive cannot read it. Saving goes on when OneDrive cannot be reached."
    >
      <div className={styles.root}>
        <State status={status} />
        {status.spaceProblem && (
          <MessageBar intent="warning" layout="multiline">
            <MessageBarBody>
              <MessageBarTitle>{space ? 'The OneDrive is filling' : 'Space left not known'}</MessageBarTitle>
              {status.spaceProblem}
            </MessageBarBody>
          </MessageBar>
        )}
        {status.state === 'connecting' && <Steps status={status} />}
        <div className={styles.rows}>
          {status.account && (
            <>
              <Caption1 className={styles.label}>Account</Caption1>
              <Text>{status.account}</Text>
            </>
          )}
          {status.connectedAt && (
            <>
              <Caption1 className={styles.label}>Last connected</Caption1>
              <Text>
                {formatDateTime(status.connectedAt)}
                {status.connectedBy ? ` by ${status.connectedBy}` : ''}
              </Text>
            </>
          )}
          <Caption1 className={styles.label}>Not copied yet</Caption1>
          <Text>{waitingText(status.waiting)}</Text>
          {space && (
            <>
              <Caption1 className={styles.label}>Space left</Caption1>
              <Text>{space}, shared with the account&apos;s other files and mail</Text>
            </>
          )}
          {status.reachedAt && (
            <>
              <Caption1 className={styles.label}>OneDrive last answered</Caption1>
              <Text>{formatDateTime(status.reachedAt)}</Text>
            </>
          )}
        </div>
        {canConnect ? (
          <div className={styles.buttons}>
            <Button
              appearance={connected ? 'secondary' : 'primary'}
              disabled={connect.isPending}
              onClick={() => connect.mutate()}
            >
              {CONNECT_LABEL[status.state]}
            </Button>
            {(connected || status.state === 'ended') && (
              <Button disabled={disconnect.isPending} onClick={() => setConfirming(true)}>
                Disconnect
              </Button>
            )}
          </div>
        ) : (
          <Caption1 className={styles.label}>A system administrator connects and disconnects it.</Caption1>
        )}
      </div>
      <ConfirmDialog
        open={confirming}
        title="Disconnect the OneDrive?"
        confirmLabel="Disconnect"
        busy={disconnect.isPending}
        onConfirm={() => disconnect.mutate()}
        onCancel={() => setConfirming(false)}
      >
        <Text block>
          New documents are then kept on this server alone, until a OneDrive is connected again. The copies made so far
          stay in the OneDrive. Its owner can also take HC360&apos;s permission away in the Microsoft account&apos;s own
          settings.
        </Text>
      </ConfirmDialog>
    </Section>
  );
}

/** How it stands, in one line, with what is wrong. */
function State({ status }: { status: DocumentsOneDriveStatus }) {
  const states: Record<DocumentsOneDriveStatus['state'], [MessageBarProps['intent'], string]> = {
    off: ['info', ''],
    not_connected: ['warning', 'Not connected'],
    connecting: ['info', 'Waiting for the sign-in at Microsoft'],
    connected: status.problem ? ['warning', 'Connected, but copies fail'] : ['success', 'Connected'],
    ended: ['error', 'The connection has ended'],
  };
  const [intent, title] = states[status.state];
  const says =
    status.state === 'ended'
      ? 'Documents are no longer copied. Connect it again. '
      : status.state === 'not_connected'
        ? 'Documents are kept on this server alone. '
        : '';
  return (
    <MessageBar intent={intent} layout="multiline">
      <MessageBarBody>
        <MessageBarTitle>{title}</MessageBarTitle>
        {says}
        {status.problem}
      </MessageBarBody>
    </MessageBar>
  );
}

/** What the account's owner does with the code, or that another administrator has it. */
function Steps({ status }: { status: DocumentsOneDriveStatus }) {
  const styles = useStyles();
  if (!status.userCode) {
    return <Text>Another administrator is connecting it now.</Text>;
  }
  const page = codePage(status.verificationUri);
  return (
    <ol className={styles.steps} aria-label="Connect the OneDrive">
      <li>
        On any phone or computer, the account&apos;s owner opens{' '}
        {page ? (
          <Link href={page} target="_blank" rel="noreferrer">
            {page.replace('https://', '')}
          </Link>
        ) : (
          'microsoft.com/link'
        )}
        .
      </li>
      <li>
        They type the code <span className={styles.code}>{status.userCode}</span>
        {status.codeExpiresAt ? `, good until ${formatDateTime(status.codeExpiresAt)}` : ''}.
      </li>
      <li>They sign in to the OneDrive account there, and agree that HC360 keeps files in its own folder.</li>
    </ol>
  );
}
