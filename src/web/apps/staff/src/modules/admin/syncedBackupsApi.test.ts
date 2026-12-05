import { describe, expect, it } from 'vitest';
import {
  cloudText,
  cloudTone,
  manifestText,
  retentionText,
  showsSyncedFolder,
  vaultNearlyFull,
  vaultText,
  witnessText,
  witnessTone,
  type SyncedCloudCheck,
} from './syncedBackupsApi';

const GB = 1024 ** 3;

function cloud(patch: Partial<SyncedCloudCheck> = {}): SyncedCloudCheck {
  return {
    configured: true,
    path: 'HC360-Backups',
    backupId: 'hc360-20261024-020000-scheduled',
    confirmedAt: null,
    checkedAt: null,
    problem: null,
    ...patch,
  };
}

describe('showsSyncedFolder', () => {
  it('shows the synced folder when it is the second copy, or a lab PC reports on one', () => {
    expect(showsSyncedFolder({ folder: 'D:\\OneDrive\\HC360-Backups', witnesses: [] })).toBe(true);
    expect(showsSyncedFolder({ folder: null, witnesses: [{} as never] })).toBe(true);
  });

  it('shows nothing for a second copy on a disk or NAS, or before the state is read', () => {
    expect(showsSyncedFolder({ folder: null, witnesses: [] })).toBe(false);
    expect(showsSyncedFolder(undefined)).toBe(false);
  });
});

describe('retentionText', () => {
  it('names each kind of backup kept', () => {
    expect(retentionText({ retentionDaily: 7, retentionWeekly: 4, retentionMonthly: 3 })).toBe(
      '7 daily, 4 weekly and 3 monthly backups',
    );
  });

  it('leaves out a kind that keeps none', () => {
    expect(retentionText({ retentionDaily: 14, retentionWeekly: 0, retentionMonthly: 0 })).toBe('14 daily backups');
    expect(retentionText({ retentionDaily: 7, retentionWeekly: 0, retentionMonthly: 3 })).toBe(
      '7 daily and 3 monthly backups',
    );
  });
});

describe('manifestText', () => {
  it('counts the files, the documents among them, and their size', () => {
    expect(manifestText({ files: 18_210, documents: 18_204, bytes: 6.2 * GB })).toBe(
      '18,210 files (18,204 of them documents), 6.2 GB',
    );
    expect(manifestText({ files: 4, documents: 1, bytes: 2 * GB })).toBe('4 files (1 of them a document), 2.0 GB');
  });

  it('says nothing of documents for a backup without them', () => {
    expect(manifestText({ files: 3, documents: 0, bytes: 900 * 1024 ** 2 })).toBe('3 files, 900 MB');
  });
});

describe('cloudText and cloudTone', () => {
  it('says the cloud check is not set up, and does not colour it: System health says what that means', () => {
    const notSetUp = cloud({ configured: false, backupId: null });
    expect(cloudText(notSetUp)).toBe('Not set up: nothing asks OneDrive whether it holds the backups');
    expect(cloudTone(notSetUp)).toBeUndefined();
  });

  it('waits for the first backup copied to the folder', () => {
    expect(cloudText(cloud({ backupId: null }))).toBe('No backup copied to the folder yet');
  });

  it('is green once OneDrive is shown to hold the newest backup', () => {
    const confirmed = cloud({ confirmedAt: '2026-10-24T03:10:00Z', checkedAt: '2026-10-24T03:10:00Z' });
    expect(cloudText(confirmed)).toBe(
      'OneDrive holds hc360-20261024-020000-scheduled, each file as the server wrote it',
    );
    expect(cloudTone(confirmed)).toBe('ok');
  });

  it('is red with the reason when the last check did not confirm it', () => {
    const failed = cloud({ checkedAt: '2026-10-24T03:10:00Z', problem: '2 of its files are not in OneDrive yet.' });
    expect(cloudText(failed)).toBe(
      'Not confirmed for hc360-20261024-020000-scheduled: 2 of its files are not in OneDrive yet.',
    );
    expect(cloudTone(failed)).toBe('bad');
  });

  it('says whether it was asked yet while there is no answer', () => {
    expect(cloudText(cloud())).toBe('Not checked yet for hc360-20261024-020000-scheduled');
    expect(cloudText(cloud({ checkedAt: '2026-10-24T03:10:00Z' }))).toBe(
      'Not confirmed yet for hc360-20261024-020000-scheduled',
    );
    expect(cloudTone(cloud())).toBeUndefined();
  });
});

describe('witnessText and witnessTone', () => {
  const newest = 'hc360-20261024-020000-scheduled';

  it('is green when the lab PC holds the newest backup whole', () => {
    const witness = { verifiedBackupId: newest, manifestMatches: true };
    expect(witnessText(witness, newest)).toBe('hc360-20261024-020000-scheduled, the newest backup, whole');
    expect(witnessTone(witness, newest)).toBe('ok');
  });

  it('names an older backup it holds without colouring it: the next one may still be on its way', () => {
    const witness = { verifiedBackupId: 'hc360-20261023-020000-scheduled', manifestMatches: null };
    expect(witnessText(witness, newest)).toBe('hc360-20261023-020000-scheduled whole');
    expect(witnessTone(witness, newest)).toBeUndefined();
  });

  it('warns while the lab PC holds no backup whole', () => {
    const witness = { verifiedBackupId: null, manifestMatches: null };
    expect(witnessText(witness, newest)).toBe('No backup whole on this PC yet');
    expect(witnessTone(witness, newest)).toBe('warn');
  });

  it('is red when the manifest it checked is not the one HC360 wrote', () => {
    const witness = { verifiedBackupId: newest, manifestMatches: false };
    expect(witnessText(witness, newest)).toBe(
      'hc360-20261024-020000-scheduled, checked against a manifest HC360 did not write: its copy may have been changed',
    );
    expect(witnessTone(witness, newest)).toBe('bad');
  });
});

describe('vaultText and vaultNearlyFull', () => {
  it('says what the vault holds within its quota', () => {
    expect(vaultText({ vaultBytes: 41 * GB, vaultQuotaBytes: 120 * GB, vaultSets: 3 })).toBe(
      '41 GB of 120 GB, 3 backups',
    );
    expect(vaultText({ vaultBytes: 0, vaultQuotaBytes: 120 * GB, vaultSets: 1 })).toBe('0 B of 120 GB, 1 backup');
  });

  it('is nearly full from nine-tenths of its quota', () => {
    expect(vaultNearlyFull({ vaultBytes: 108 * GB, vaultQuotaBytes: 120 * GB })).toBe(true);
    expect(vaultNearlyFull({ vaultBytes: 107 * GB, vaultQuotaBytes: 120 * GB })).toBe(false);
    expect(vaultNearlyFull({ vaultBytes: 0, vaultQuotaBytes: 0 })).toBe(false);
  });
});
