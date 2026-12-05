import {
  Caption1,
  makeStyles,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  Text,
  tokens,
} from '@fluentui/react-components';
import { formatDateTime, humanize } from '@hc360/core';
import { ErrorState, FormGrid, Section } from '@hc360/ui';
import { useQuery } from '@tanstack/react-query';
import type { ReactNode } from 'react';
import { formatBytes } from './api';
import {
  cloudText,
  cloudTone,
  manifestText,
  retentionText,
  showsSyncedFolder,
  syncedBackupQueries,
  vaultNearlyFull,
  vaultText,
  witnessText,
  witnessTone,
  type BackupWitness,
  type Tone,
} from './syncedBackupsApi';

const useStyles = makeStyles({
  findings: { display: 'flex', flexDirection: 'column', gap: '8px', marginBottom: '12px' },
  block: { display: 'flex', flexDirection: 'column', gap: '8px' },
  rows: { display: 'grid', gridTemplateColumns: 'minmax(120px, auto) 1fr', gap: '6px 16px' },
  label: { color: tokens.colorNeutralForeground3 },
  mono: { fontFamily: tokens.fontFamilyMonospace, wordBreak: 'break-all' },
  problem: { display: 'block' },
  bad: { color: tokens.colorPaletteRedForeground1, fontWeight: tokens.fontWeightSemibold },
  warn: { color: tokens.colorPaletteMarigoldForeground1, fontWeight: tokens.fontWeightSemibold },
  ok: { color: tokens.colorPaletteGreenForeground1, fontWeight: tokens.fontWeightSemibold },
});

function Row({ label, children, tone }: { label: string; children: ReactNode; tone?: Tone }) {
  const styles = useStyles();
  return (
    <>
      <Caption1 className={styles.label}>{label}</Caption1>
      <Text className={tone ? styles[tone] : undefined}>{children ?? '—'}</Text>
    </>
  );
}

/**
 * The backups' second copy in a folder the OneDrive client syncs (SRS BKS-05): the folder on the server, the newest
 * manifest written into it, whether OneDrive is shown to hold that backup, each lab PC's witness with its vault, and what
 * System health says of them. Shown when the second copy is a synced folder, or a lab PC reports on one.
 */
export function SyncedBackups() {
  const styles = useStyles();
  const synced = useQuery(syncedBackupQueries.status());
  const title = 'OneDrive folder and lab PC';

  if (synced.error) {
    return (
      <Section title={title}>
        <ErrorState
          error={synced.error}
          title="Could not load the OneDrive folder's state"
          onRetry={() => void synced.refetch()}
        />
      </Section>
    );
  }
  const status = synced.data;
  if (!status || !showsSyncedFolder(status)) {
    return null;
  }

  const newest = status.latestManifest?.backupId ?? status.cloud.backupId;
  return (
    <Section
      title={title}
      description="Sync is not a backup: OneDrive passes on a deletion or an encryption too. These show whether each backup left the server whole, and the lab PC keeps the ones it found whole in a vault OneDrive does not reach."
    >
      {status.findings.length > 0 && (
        <div className={styles.findings}>
          {status.findings.map((w) => (
            <MessageBar
              key={w.code}
              intent={w.severity === 'critical' ? 'error' : w.severity === 'warning' ? 'warning' : 'info'}
              layout="multiline"
            >
              <MessageBarBody>
                <MessageBarTitle>{humanize(w.code.replace(/[._]/g, ' '))}</MessageBarTitle>
                {w.message}
              </MessageBarBody>
            </MessageBar>
          ))}
        </div>
      )}
      <FormGrid columns={2} minColumnWidth={320}>
        <div className={styles.block}>
          <Text as="h3" weight="semibold">
            On the server
          </Text>
          <div className={styles.rows}>
            <Row label="Folder">
              {status.folder ? <span className={styles.mono}>{status.folder}</span> : 'Not the second copy'}
            </Row>
            {status.stagingFolder && (
              <Row label="Written first to">
                <span className={styles.mono}>{status.stagingFolder}</span>
              </Row>
            )}
            {status.folder && <Row label="Keeps">{retentionText(status)}</Row>}
            {status.folder && (
              <Row label="Newest manifest">
                {status.latestManifest ? (
                  <>
                    {status.latestManifest.backupId}, written {formatDateTime(status.latestManifest.writtenAt)}
                    <Caption1 block className={styles.label}>
                      {manifestText(status.latestManifest)} · SHA-256 {status.latestManifest.sha256.slice(0, 16)}…
                    </Caption1>
                  </>
                ) : (
                  'None yet'
                )}
              </Row>
            )}
            <Row label="In OneDrive" tone={cloudTone(status.cloud)}>
              {cloudText(status.cloud)}
              {status.cloud.confirmedAt ? (
                <Caption1 block className={styles.label}>
                  Confirmed {formatDateTime(status.cloud.confirmedAt)}
                </Caption1>
              ) : (
                status.cloud.checkedAt && (
                  <Caption1 block className={styles.label}>
                    Last asked {formatDateTime(status.cloud.checkedAt)}
                  </Caption1>
                )
              )}
            </Row>
          </div>
        </div>
        {status.witnesses.length === 0 ? (
          <div className={styles.block}>
            <Text as="h3" weight="semibold">
              Lab PC
            </Text>
            <Text>
              No lab PC has reported on its copy of the folder. Set up the backup witness on the lab PC with{' '}
              <Text font="monospace">Install-HC360LabAgent.ps1 -BackupSyncedFolder</Text>, as the deployment guide says.
            </Text>
          </div>
        ) : (
          status.witnesses.map((w) => <Witness key={w.deviceId} witness={w} newest={newest} />)
        )}
      </FormGrid>
    </Section>
  );
}

function Witness({ witness: w, newest }: { witness: BackupWitness; newest: string | null }) {
  const styles = useStyles();
  return (
    <div className={styles.block}>
      <Text as="h3" weight="semibold">
        Lab PC: {w.deviceName}
      </Text>
      <div className={styles.rows}>
        <Row label="Last report">{formatDateTime(w.receivedAt)}</Row>
        <Row label="Holds" tone={witnessTone(w, newest)}>
          {witnessText(w, newest)}
          {w.verifiedAt && (
            <Caption1 block className={styles.label}>
              Checked {formatDateTime(w.verifiedAt)}: {w.filesVerified.toLocaleString('en-IN')}{' '}
              {w.filesVerified === 1 ? 'file' : 'files'}, {formatBytes(w.bytesVerified)}
              {w.databaseOnly ? ', without the documents' : ''}
            </Caption1>
          )}
        </Row>
        {w.newestBackupId && w.newestBackupId !== w.verifiedBackupId && (
          <Row label="Arriving">{w.newestBackupId}, not yet whole on this PC</Row>
        )}
        {w.notDownloaded > 0 && (
          <Row label="Online-only" tone="warn">
            {w.notDownloaded.toLocaleString('en-IN')} {w.notDownloaded === 1 ? 'file' : 'files'}: set the folder to
            &quot;Always keep on this device&quot;
          </Row>
        )}
        <Row label="Vault" tone={vaultNearlyFull(w) ? 'warn' : undefined}>
          {vaultText(w)}
        </Row>
        {w.problems.length > 0 && (
          <Row label="Problems" tone="bad">
            {w.problems.map((p) => (
              <span key={p} className={styles.problem}>
                {p}
              </span>
            ))}
          </Row>
        )}
      </div>
    </div>
  );
}
