import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { api } from '@/lib/api';
import { formatMinutes, type TaskDetail, type TaskListItem } from './api';
import manifest from './manifest';
import { TaskDrawer } from './TaskDrawer';
import { MyTasksBadge } from './TaskBadge';

// The task drawer shows only the actions the server says the user may take, and the menu badge counts the user's open
// tasks. The server is replaced.

vi.mock('@/lib/api', () => ({ api: { get: vi.fn(), post: vi.fn() } }));

beforeAll(() => {
  vi.stubGlobal(
    'ResizeObserver',
    class {
      observe() {}
      unobserve() {}
      disconnect() {}
    },
  );
});

beforeEach(() => vi.clearAllMocks());

function wrap(children: ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return (
    <FluentProvider theme={webLightTheme}>
      <QueryClientProvider client={client}>{children}</QueryClientProvider>
    </FluentProvider>
  );
}

const task = (patch: Partial<TaskListItem> = {}): TaskListItem => ({
  id: 't1',
  typeCode: 'opd.vitals',
  title: 'Record vitals',
  priority: 'Normal',
  status: 'Open',
  assigneeUserId: null,
  assigneeName: null,
  assigneeRole: 'Nurse',
  departmentId: null,
  patientId: 'p1',
  uhid: 'NH00000042',
  patientName: 'Asha Menon',
  sourceModule: 'patients.visit',
  sourceReference: 'v1',
  openedAt: '2026-12-05T04:00:00Z',
  dueAt: '2026-12-05T04:15:00Z',
  isOverdue: false,
  escalationLevel: 0,
  ...patch,
});

const detail = (patch: Partial<TaskDetail> = {}): TaskDetail => ({
  task: task(),
  description: null,
  blockedReason: null,
  cancelReason: null,
  origin: 'System',
  startedAt: null,
  completedAt: null,
  waitMinutes: 4,
  turnaroundMinutes: null,
  canWork: true,
  canManage: false,
  canCancel: false,
  canReopen: false,
  history: [
    {
      action: 'Created',
      at: '2026-12-05T04:00:00Z',
      byUserId: null,
      byName: null,
      status: 'Open',
      detail: 'Opened by patients.visit.',
    },
  ],
  comments: [
    {
      id: 'c1',
      at: '2026-12-05T04:02:00Z',
      byUserId: 'u1',
      byName: 'Sr. Mary Thomas',
      text: 'Patient is in the corridor',
    },
  ],
  version: 1,
  ...patch,
});

describe('TaskDrawer', () => {
  it('shows the history and comments, and only the actions the user may take', async () => {
    vi.mocked(api.get).mockResolvedValue(detail());
    render(wrap(<TaskDrawer taskId="t1" onClose={() => undefined} />));

    expect(await screen.findByText('Patient is in the corridor')).toBeTruthy();
    expect(screen.getByText(/Opened - Opened by patients.visit./)).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Start' })).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Take it' })).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Cancel task' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Reopen' })).toBeNull();
  });

  it('offers no actions to someone who may only look', async () => {
    vi.mocked(api.get).mockResolvedValue(detail({ canWork: false, canManage: false }));
    render(wrap(<TaskDrawer taskId="t1" onClose={() => undefined} />));

    await screen.findByText('Patient is in the corridor');
    expect(screen.queryByRole('button', { name: 'Start' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Complete' })).toBeNull();
  });

  it('offers cancel and reopen only when the server says the user may', async () => {
    vi.mocked(api.get).mockResolvedValue(detail({ canCancel: true }));
    const first = render(wrap(<TaskDrawer taskId="t1" onClose={() => undefined} />));
    expect(await screen.findByRole('button', { name: 'Cancel task' })).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Reopen' })).toBeNull();
    first.unmount();

    vi.mocked(api.get).mockResolvedValue(detail({ task: task({ status: 'Done' }), canReopen: true }));
    render(wrap(<TaskDrawer taskId="t1" onClose={() => undefined} />));
    expect(await screen.findByRole('button', { name: 'Reopen' })).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Cancel task' })).toBeNull();
  });

  it('will not block a task without a reason', async () => {
    const user = userEvent.setup();
    vi.mocked(api.get).mockResolvedValue(detail({ task: task({ status: 'InProgress' }) }));
    vi.mocked(api.post).mockResolvedValue(undefined);
    render(wrap(<TaskDrawer taskId="t1" onClose={() => undefined} />));

    await user.click(await screen.findByRole('button', { name: 'Block' }));
    const confirm = await screen.findByRole('button', { name: 'Block', hidden: false });
    expect(screen.getAllByRole('button', { name: 'Block' }).some((b) => b.hasAttribute('disabled'))).toBe(true);
    expect(confirm).toBeTruthy();

    await user.type(screen.getByLabelText(/Why is it blocked/), 'Waiting for the doctor');
    const buttons = screen.getAllByRole('button', { name: 'Block' });
    await user.click(buttons[buttons.length - 1]!);
    await waitFor(() =>
      expect(api.post).toHaveBeenCalledWith('/api/v1/tasks/t1/block', { reason: 'Waiting for the doctor' }),
    );
  });
});

describe('MyTasksBadge', () => {
  it('shows the count of open tasks, and nothing when there are none', async () => {
    vi.mocked(api.get).mockResolvedValue({ mineOpen: 3, mineOverdue: 1, queueOpen: 7 });
    const { unmount } = render(wrap(<MyTasksBadge />));
    expect(await screen.findByLabelText('3 open tasks, 1 overdue')).toBeTruthy();
    unmount();

    vi.mocked(api.get).mockResolvedValue({ mineOpen: 0, mineOverdue: 0, queueOpen: 0 });
    const empty = render(wrap(<MyTasksBadge />));
    await waitFor(() => expect(api.get).toHaveBeenCalledTimes(2));
    expect(empty.container.textContent).toBe('');
  });
});

describe('Tasks module', () => {
  it('puts the badge on the menu and the turnaround view behind the manage permission', () => {
    expect(manifest.badge).toBe(MyTasksBadge);
    expect(manifest.links.find((l) => l.to === '/tasks')?.permission).toBe('tasks.read');
    expect(manifest.links.find((l) => l.to === '/tasks/turnaround')?.permission).toBe('tasks.manage');
  });

  it('writes minutes as minutes, then hours', () => {
    expect(formatMinutes(null)).toBe('-');
    expect(formatMinutes(12.4)).toBe('12 min');
    expect(formatMinutes(65)).toBe('1 h 05 min');
  });
});
