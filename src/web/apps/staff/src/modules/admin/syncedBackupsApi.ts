import { queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';
import { formatBytes, type HealthWarning } from './api';

/** The newest manifest in the synced folder, as the server that writes it reads it (SRS BKS-03). */
export interface SyncedManifest {
  backupId: string;
  writtenAt: string;
  /** The manifest's SHA-256, which latest.json names and a lab PC checks its copy against. */
  sha256: string;
  /** The backup's files the manifest lists, the documents among them. */
  files: number;
  bytes: number;
  documents: number;
}

/** Whether OneDrive holds the newest backup's files as the server wrote them, as Microsoft Graph says (SRS BKS-02). */
export interface SyncedCloudCheck {
  /** The cloud check is set up: a path in the OneDrive, and the document copy's app registration. */
  configured: boolean;
  /** The synced folder's path in the OneDrive. */
  path: string | null;
  /** The newest backup copied to the synced folder; null before the first. */
  backupId: string | null;
  /** When OneDrive was shown to hold every file of it; null while it was not. */
  confirmedAt: string | null;
  /** When the cloud check last asked OneDrive about it. */
  checkedAt: string | null;
  /** Why the last check did not confirm it. */
  problem: string | null;
}

/** A lab PC's backup witness, as its newest report has it (SRS BKS-04). */
export interface BackupWitness {
  deviceId: string;
  deviceName: string;
  receivedAt: string;
  /** It checks and keeps the backups' own files alone, without the documents (-BackupDatabaseOnly). */
  databaseOnly: boolean;
  /** The newest backup latest.json names on the lab PC; null when OneDrive has brought none there. */
  newestBackupId: string | null;
  /** The newest backup it found whole, which its vault holds; null when none. */
  verifiedBackupId: string | null;
  verifiedBackupStartedAt: string | null;
  /** Whether the manifest it checked is the one HC360 wrote; null when HC360 no longer knows that backup. */
  manifestMatches: boolean | null;
  verifiedAt: string | null;
  filesVerified: number;
  bytesVerified: number;
  /** Files OneDrive keeps online-only on the lab PC, which the witness never makes it download. */
  notDownloaded: number;
  problems: string[];
  /** What its vault, outside OneDrive, holds, and may hold. */
  vaultBytes: number;
  vaultQuotaBytes: number;
  vaultSets: number;
}

/** The backups' second copy in a folder the OneDrive client syncs, for Administration › Backups (SRS BKS-05). */
export interface SyncedBackupStatus {
  /** The synced folder on the server; null when the second copy is no synced folder. */
  folder: string | null;
  /** Where each backup set is written whole before it is moved into the synced folder. */
  stagingFolder: string | null;
  /** The backups the synced folder keeps. */
  retentionDaily: number;
  retentionWeekly: number;
  retentionMonthly: number;
  latestManifest: SyncedManifest | null;
  cloud: SyncedCloudCheck;
  /** Each lab PC's newest report, the latest first. */
  witnesses: BackupWitness[];
  /** What System health says of the synced folder: whether anything shows the backups leave the server. */
  findings: HealthWarning[];
}

export const syncedBackupQueries = {
  status: () =>
    queryOptions({
      queryKey: ['admin', 'backups', 'synced'],
      queryFn: ({ signal }) => api.get<SyncedBackupStatus>('/api/v1/admin/backups/synced', { signal }),
      refetchInterval: 60_000,
    }),
};

/** Whether the screen shows the synced folder: when it is the second copy, or a lab PC reports on one. */
export function showsSyncedFolder(status: Pick<SyncedBackupStatus, 'folder' | 'witnesses'> | undefined): boolean {
  return status !== undefined && (status.folder !== null || status.witnesses.length > 0);
}

/** The backups the synced folder keeps, in words: "7 daily, 4 weekly and 3 monthly backups". */
export function retentionText(
  status: Pick<SyncedBackupStatus, 'retentionDaily' | 'retentionWeekly' | 'retentionMonthly'>,
): string {
  const parts = [`${status.retentionDaily} daily`];
  if (status.retentionWeekly > 0) {
    parts.push(`${status.retentionWeekly} weekly`);
  }
  if (status.retentionMonthly > 0) {
    parts.push(`${status.retentionMonthly} monthly`);
  }
  const last = parts.pop()!;
  return `${parts.length > 0 ? `${parts.join(', ')} and ${last}` : last} backups`;
}

/** What a manifest lists, in words: "18,210 files (18,204 of them documents), 6.2 GB". */
export function manifestText(manifest: Pick<SyncedManifest, 'files' | 'bytes' | 'documents'>): string {
  const files = `${manifest.files.toLocaleString('en-IN')} ${manifest.files === 1 ? 'file' : 'files'}`;
  const documents =
    manifest.documents > 0
      ? ` (${manifest.documents.toLocaleString('en-IN')} of them ${manifest.documents === 1 ? 'a document' : 'documents'})`
      : '';
  return `${files}${documents}, ${formatBytes(manifest.bytes)}`;
}

/** What the cloud check found of the newest backup, in words. */
export function cloudText(cloud: SyncedCloudCheck): string {
  if (!cloud.configured) {
    return 'Not set up: nothing asks OneDrive whether it holds the backups';
  }
  if (!cloud.backupId) {
    return 'No backup copied to the folder yet';
  }
  if (cloud.confirmedAt) {
    return `OneDrive holds ${cloud.backupId}, each file as the server wrote it`;
  }
  if (cloud.problem) {
    return `Not confirmed for ${cloud.backupId}: ${cloud.problem}`;
  }
  return cloud.checkedAt ? `Not confirmed yet for ${cloud.backupId}` : `Not checked yet for ${cloud.backupId}`;
}

export type Tone = 'ok' | 'warn' | 'bad';

/** How the cloud check's line reads: green once OneDrive is shown to hold the newest backup. */
export function cloudTone(cloud: SyncedCloudCheck): Tone | undefined {
  if (!cloud.configured || !cloud.backupId) {
    return undefined;
  }
  return cloud.confirmedAt ? 'ok' : cloud.problem ? 'bad' : undefined;
}

/** What a lab PC holds, in words; `newestBackupId` is the newest backup the server wrote to the synced folder. */
export function witnessText(
  witness: Pick<BackupWitness, 'verifiedBackupId' | 'manifestMatches'>,
  newestBackupId: string | null,
): string {
  if (!witness.verifiedBackupId) {
    return 'No backup whole on this PC yet';
  }
  if (witness.manifestMatches === false) {
    return `${witness.verifiedBackupId}, checked against a manifest HC360 did not write: its copy may have been changed`;
  }
  return witness.verifiedBackupId === newestBackupId
    ? `${witness.verifiedBackupId}, the newest backup, whole`
    : `${witness.verifiedBackupId} whole`;
}

/** How a lab PC's line reads: red when its copy may have been changed, green when it holds the newest backup whole. */
export function witnessTone(
  witness: Pick<BackupWitness, 'verifiedBackupId' | 'manifestMatches'>,
  newestBackupId: string | null,
): Tone | undefined {
  if (!witness.verifiedBackupId) {
    return 'warn';
  }
  if (witness.manifestMatches === false) {
    return 'bad';
  }
  return witness.verifiedBackupId === newestBackupId ? 'ok' : undefined;
}

/** A lab PC's vault, in words: "41 GB of 120 GB, 3 backups". */
export function vaultText(witness: Pick<BackupWitness, 'vaultBytes' | 'vaultQuotaBytes' | 'vaultSets'>): string {
  return `${formatBytes(witness.vaultBytes)} of ${formatBytes(witness.vaultQuotaBytes)}, ${witness.vaultSets} ${witness.vaultSets === 1 ? 'backup' : 'backups'}`;
}

/** Whether a lab PC's vault is nine-tenths full: older backups then make way sooner than the quota was meant for. */
export function vaultNearlyFull(witness: Pick<BackupWitness, 'vaultBytes' | 'vaultQuotaBytes'>): boolean {
  return witness.vaultQuotaBytes > 0 && witness.vaultBytes >= witness.vaultQuotaBytes * 0.9;
}
