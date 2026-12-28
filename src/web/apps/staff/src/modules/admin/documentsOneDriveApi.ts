import { queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';
import { formatBytes } from './api';

/** How the copy of documents to a personal account's OneDrive stands (PersonalOneDriveStatusDto). */
export interface DocumentsOneDriveStatus {
  /** `off` when HC360 is not set up for a personal account's OneDrive: the screen then shows nothing. */
  state: 'off' | 'not_connected' | 'connecting' | 'connected' | 'ended';
  /** The account's e-mail address. */
  account: string | null;
  connectedAt: string | null;
  connectedBy: string | null;
  /** While connecting, for the administrator who asked for it alone: the code to type at Microsoft's page. */
  userCode: string | null;
  verificationUri: string | null;
  codeExpiresAt: string | null;
  /** Why the connection ended, why the last try did not work, or why copies fail now. */
  problem: string | null;
  /** The documents on this server alone. */
  waiting: number;
  /** When OneDrive last took a copy, or answered a check, since HC360 started. */
  reachedAt: string | null;
  /** While connected: the account's storage in bytes, when Microsoft says it, and how many are left. */
  spaceTotal: number | null;
  spaceLeft: number | null;
  /** That the storage fills, or cannot be seen, and what to do; null while there is room. */
  spaceProblem: string | null;
}

const PATH = '/api/v1/admin/documents/onedrive';

export const documentsOneDriveQueries = {
  status: () =>
    queryOptions({
      queryKey: ['admin', 'documents', 'onedrive'],
      queryFn: ({ signal }) => api.get<DocumentsOneDriveStatus>(PATH, { signal }),
      // While a code waits at Microsoft's page, often enough to show at once that it was used.
      refetchInterval: (query) => (query.state.data?.state === 'connecting' ? 3_000 : 60_000),
    }),
};

export const connectDocumentsOneDrive = () => api.post<DocumentsOneDriveStatus>(`${PATH}/connect`);
export const disconnectDocumentsOneDrive = () => api.post<DocumentsOneDriveStatus>(`${PATH}/disconnect`);

/** The documents on this server alone, in words. */
export function waitingText(waiting: number): string {
  if (waiting === 0) {
    return 'None: every document has its copy';
  }
  return `${waiting.toLocaleString('en-IN')} ${waiting === 1 ? 'document' : 'documents'} on this server alone`;
}

/** How much of the account's storage is left, in words; null when it is not known. */
export function spaceText(status: DocumentsOneDriveStatus): string | null {
  return status.spaceTotal === null || status.spaceLeft === null
    ? null
    : `${formatBytes(Math.max(0, status.spaceLeft))} of ${formatBytes(status.spaceTotal)}`;
}

/** Microsoft's page for the code, only when it is a web address over https; else null, and no link is shown. */
export function codePage(uri: string | null): string | null {
  return uri !== null && uri.startsWith('https://') ? uri : null;
}
