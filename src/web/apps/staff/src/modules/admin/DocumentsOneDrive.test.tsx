import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import type * as Ui from '@hc360/ui';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { DocumentsOneDrive } from './DocumentsOneDrive';
import { codePage, waitingText, type DocumentsOneDriveStatus } from './documentsOneDriveApi';

// The server is outside the test: the section reads the state it is given, and posts what is pressed.
const server = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn() }));
vi.mock('@/lib/api', () => ({ api: server }));
const notify = vi.hoisted(() => ({ success: vi.fn(), info: vi.fn(), warning: vi.fn(), error: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));
const permissions = vi.hoisted(() => ({ manage: true }));
vi.mock('@/lib/permissions', () => ({ usePermission: () => permissions.manage }));

function status(patch: Partial<DocumentsOneDriveStatus> = {}): DocumentsOneDriveStatus {
  return {
    state: 'connected',
    account: 'owner@example.com',
    connectedAt: '2026-12-27T06:00:00Z',
    connectedBy: 'Asha',
    userCode: null,
    verificationUri: null,
    codeExpiresAt: null,
    problem: null,
    waiting: 0,
    reachedAt: '2026-12-27T06:30:00Z',
    spaceTotal: 5 * 1024 ** 3,
    spaceLeft: 4 * 1024 ** 3,
    spaceProblem: null,
    ...patch,
  };
}

function renderSection() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <FluentProvider theme={webLightTheme}>
        <DocumentsOneDrive />
      </FluentProvider>
    </QueryClientProvider>,
  );
}

describe('DocumentsOneDrive', () => {
  beforeEach(() => {
    server.get.mockReset();
    server.post.mockReset();
    permissions.manage = true;
  });

  it('shows nothing when HC360 is not set up for a personal account', async () => {
    server.get.mockResolvedValue(status({ state: 'off' }));
    renderSection();
    await waitFor(() => expect(server.get).toHaveBeenCalled());
    expect(screen.queryByText('Documents in OneDrive')).toBeNull();
  });

  it('says whose account it is connected to, and that every document has its copy', async () => {
    server.get.mockResolvedValue(status());
    renderSection();
    expect(await screen.findByText('owner@example.com')).toBeInTheDocument();
    expect(screen.getByText('Connected')).toBeInTheDocument();
    expect(screen.getByText('None: every document has its copy')).toBeInTheDocument();
    expect(screen.getByText(/4\.0 GB of 5\.0 GB/)).toBeInTheDocument();
    expect(screen.queryByText('The OneDrive is filling')).toBeNull();
  });

  it('says in time that the OneDrive fills', async () => {
    server.get.mockResolvedValue(
      status({ spaceLeft: 600 * 1024 ** 2, spaceProblem: 'Give the account more storage, or free space in it.' }),
    );
    renderSection();
    expect(await screen.findByText('The OneDrive is filling')).toBeInTheDocument();
    expect(screen.getByText(/Give the account more storage/)).toBeInTheDocument();
    expect(screen.getByText(/600 MB of 5\.0 GB/)).toBeInTheDocument();
  });

  it('gives the code and the page to type it at when it is connected', async () => {
    server.get.mockResolvedValue(status({ state: 'not_connected', account: null, connectedAt: null, waiting: 3 }));
    server.post.mockResolvedValue(
      status({
        state: 'connecting',
        account: null,
        connectedAt: null,
        userCode: 'ABCD-EFGH',
        verificationUri: 'https://www.microsoft.com/link',
        codeExpiresAt: '2026-12-27T06:15:00Z',
      }),
    );
    renderSection();
    await userEvent.click(await screen.findByRole('button', { name: 'Connect OneDrive' }));
    expect(await screen.findByText('ABCD-EFGH')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'www.microsoft.com/link' })).toHaveAttribute(
      'href',
      'https://www.microsoft.com/link',
    );
    expect(server.post).toHaveBeenCalledWith('/api/v1/admin/documents/onedrive/connect');
  });

  it('says plainly that the connection has ended, why, and that it is to be made again', async () => {
    server.get.mockResolvedValue(
      status({ state: 'ended', problem: 'Microsoft no longer takes the sign-in.', waiting: 2 }),
    );
    renderSection();
    expect(await screen.findByText('The connection has ended')).toBeInTheDocument();
    expect(screen.getByText(/Microsoft no longer takes the sign-in\./)).toBeInTheDocument();
    expect(screen.getByText('2 documents on this server alone')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Connect again' })).toBeInTheDocument();
  });

  it('lets only a system administrator connect it', async () => {
    permissions.manage = false;
    server.get.mockResolvedValue(status({ state: 'connecting' }));
    renderSection();
    expect(await screen.findByText('Another administrator is connecting it now.')).toBeInTheDocument();
    expect(screen.queryByRole('button')).toBeNull();
  });

  it('asks before it disconnects', async () => {
    server.get.mockResolvedValue(status());
    server.post.mockResolvedValue(status({ state: 'not_connected' }));
    renderSection();
    await userEvent.click(await screen.findByRole('button', { name: 'Disconnect' }));
    expect(server.post).not.toHaveBeenCalled();
    const dialog = await screen.findByRole('alertdialog', { name: 'Disconnect the OneDrive?' });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Disconnect' }));
    await waitFor(() => expect(server.post).toHaveBeenCalledWith('/api/v1/admin/documents/onedrive/disconnect'));
  });
});

describe('the words', () => {
  it('counts the documents without a copy', () => {
    expect(waitingText(1)).toBe('1 document on this server alone');
    expect(waitingText(1200)).toBe('1,200 documents on this server alone');
  });

  it('links to a page over https alone', () => {
    expect(codePage('https://www.microsoft.com/link')).toBe('https://www.microsoft.com/link');
    expect(codePage('javascript:alert(1)')).toBeNull();
    expect(codePage(null)).toBeNull();
  });
});
