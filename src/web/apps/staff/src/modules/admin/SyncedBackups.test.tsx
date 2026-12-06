import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { SyncedBackups } from './SyncedBackups';
import type * as SyncedApi from './syncedBackupsApi';
import type { BackupWitness, SyncedBackupStatus } from './syncedBackupsApi';

// The server is outside the test: the section reads the state it is given.
const readStatus = vi.hoisted(() => vi.fn());
vi.mock('./syncedBackupsApi', async (importOriginal) => {
  const actual = await importOriginal<typeof SyncedApi>();
  return {
    ...actual,
    syncedBackupQueries: { status: () => ({ queryKey: ['admin', 'backups', 'synced'], queryFn: () => readStatus() }) },
  };
});

const NEWEST = 'hc360-20261024-020000-scheduled';

function witness(patch: Partial<BackupWitness> = {}): BackupWitness {
  return {
    deviceId: '0192a000-0000-7000-8000-00000000bw01',
    deviceName: 'Lab PC',
    receivedAt: '2026-10-24T04:00:00Z',
    databaseOnly: false,
    newestBackupId: NEWEST,
    verifiedBackupId: NEWEST,
    verifiedBackupStartedAt: '2026-10-24T02:00:00Z',
    manifestMatches: true,
    verifiedAt: '2026-10-24T03:50:00Z',
    filesVerified: 18_210,
    bytesVerified: 6.2 * 1024 ** 3,
    notDownloaded: 0,
    problems: [],
    vaultBytes: 41 * 1024 ** 3,
    vaultQuotaBytes: 120 * 1024 ** 3,
    vaultSets: 3,
    ...patch,
  };
}

function status(patch: Partial<SyncedBackupStatus> = {}): SyncedBackupStatus {
  return {
    folder: 'D:\\OneDrive - Nana Hospitals\\HC360-Backups',
    stagingFolder: 'D:\\HC360\\BackupStaging',
    retentionDaily: 7,
    retentionWeekly: 4,
    retentionMonthly: 3,
    latestManifest: {
      backupId: NEWEST,
      writtenAt: '2026-10-24T02:40:00Z',
      sha256: '3c9a0f1e2d3b4a5968778695a4b3c2d1e0f9a8b7c6d5e4f3a2b1c0d9e8f7a6b5',
      files: 18_210,
      bytes: 6.2 * 1024 ** 3,
      documents: 18_204,
    },
    cloud: {
      configured: true,
      path: 'HC360-Backups',
      backupId: NEWEST,
      confirmedAt: '2026-10-24T03:05:00Z',
      checkedAt: '2026-10-24T03:05:00Z',
      problem: null,
    },
    witnesses: [witness()],
    findings: [],
    ...patch,
  };
}

function renderSection() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const { container } = render(
    <QueryClientProvider client={client}>
      <FluentProvider theme={webLightTheme}>
        <SyncedBackups />
      </FluentProvider>
    </QueryClientProvider>,
  );
  return { client, container };
}

describe('SyncedBackups', () => {
  beforeEach(() => {
    readStatus.mockReset();
  });

  it('shows the folder, the newest manifest, OneDrive holding it, and the lab PC holding it whole in its vault', async () => {
    readStatus.mockResolvedValue(status());
    renderSection();

    expect(await screen.findByRole('heading', { name: 'OneDrive folder and lab PC' })).toBeInTheDocument();
    expect(screen.getByText('D:\\OneDrive - Nana Hospitals\\HC360-Backups')).toBeInTheDocument();
    expect(screen.getByText('7 daily, 4 weekly and 3 monthly backups')).toBeInTheDocument();
    expect(
      screen.getByText(/18,210 files \(18,204 of them documents\), 6\.2 GB · SHA-256 3c9a0f1e2d3b4a59…/),
    ).toBeInTheDocument();
    expect(screen.getByText(`OneDrive holds ${NEWEST}, each file as the server wrote it`)).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Lab PC: Lab PC' })).toBeInTheDocument();
    expect(screen.getByText(`${NEWEST}, the newest backup, whole`)).toBeInTheDocument();
    expect(screen.getByText('41 GB of 120 GB, 3 backups')).toBeInTheDocument();
    expect(screen.queryByText('Problems')).not.toBeInTheDocument();
    expect(screen.queryByText('Online-only')).not.toBeInTheDocument();
  });

  it('shows what System health says, and each problem the lab PC reported', async () => {
    readStatus.mockResolvedValue(
      status({
        cloud: { ...status().cloud, confirmedAt: null, problem: '2 of its files are not in OneDrive yet.' },
        witnesses: [
          witness({
            verifiedBackupId: 'hc360-20261023-020000-scheduled',
            notDownloaded: 2,
            problems: ['First problem.', 'Second problem.'],
          }),
        ],
        findings: [
          {
            code: 'backup.lab_copy_stale',
            severity: 'critical',
            message: 'The lab PC has no copy of a backup newer than 36 hours.',
          },
        ],
      }),
    );
    renderSection();

    expect(await screen.findByText('The lab PC has no copy of a backup newer than 36 hours.')).toBeInTheDocument();
    expect(screen.getByText('Backup lab copy stale')).toBeInTheDocument();
    expect(
      screen.getByText(`Not confirmed for ${NEWEST}: 2 of its files are not in OneDrive yet.`),
    ).toBeInTheDocument();
    expect(screen.getByText('hc360-20261023-020000-scheduled whole')).toBeInTheDocument();
    expect(screen.getByText(`${NEWEST}, not yet whole on this PC`)).toBeInTheDocument();
    expect(screen.getByText(/2 files: set the folder to "Always keep on this device"/)).toBeInTheDocument();
    expect(screen.getByText('First problem.')).toBeInTheDocument();
    expect(screen.getByText('Second problem.')).toBeInTheDocument();
  });

  it('says how to set up the witness while no lab PC reports', async () => {
    readStatus.mockResolvedValue(status({ witnesses: [], cloud: { ...status().cloud, configured: false } }));
    renderSection();

    expect(await screen.findByText(/No lab PC has reported on its copy of the folder/)).toBeInTheDocument();
    expect(screen.getByText('Install-HC360LabAgent.ps1 -BackupSyncedFolder')).toBeInTheDocument();
    expect(screen.getByText('Not set up: nothing asks OneDrive whether it holds the backups')).toBeInTheDocument();
  });

  it('shows nothing when the second copy is on a disk or NAS', async () => {
    readStatus.mockResolvedValue(status({ folder: null, stagingFolder: null, latestManifest: null, witnesses: [] }));
    const { client, container } = renderSection();

    await waitFor(() => expect(client.getQueryState(['admin', 'backups', 'synced'])?.status).toBe('success'));
    expect(container.querySelector('section')).toBeNull();
  });

  it('says when the state could not be read', async () => {
    readStatus.mockRejectedValue(new Error('The server did not answer.'));
    renderSection();

    expect(await screen.findByText("Could not load the OneDrive folder's state")).toBeInTheDocument();
  });
});
