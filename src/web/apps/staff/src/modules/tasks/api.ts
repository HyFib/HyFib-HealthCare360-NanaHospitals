import type { PagedResult } from '@hc360/core';
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';

export const TASK_PERMISSIONS = { read: 'tasks.read', create: 'tasks.create', manage: 'tasks.manage' } as const;

export type TaskStatus = 'Open' | 'InProgress' | 'Blocked' | 'Done' | 'Cancelled';
export type TaskPriority = 'Normal' | 'High' | 'Urgent' | 'Low';
export type TaskView = 'mine' | 'queues' | 'all';
export type TaskAction =
  'Created' | 'Assigned' | 'Started' | 'Blocked' | 'Resumed' | 'Completed' | 'Cancelled' | 'Reopened' | 'Escalated';

export interface TaskListItem {
  id: string;
  typeCode: string;
  title: string;
  priority: TaskPriority;
  status: TaskStatus;
  assigneeUserId: string | null;
  assigneeName: string | null;
  assigneeRole: string | null;
  departmentId: string | null;
  patientId: string | null;
  uhid: string | null;
  patientName: string | null;
  sourceModule: string | null;
  sourceReference: string | null;
  openedAt: string;
  dueAt: string | null;
  isOverdue: boolean;
  escalationLevel: number;
}

export interface TaskHistoryItem {
  action: TaskAction;
  at: string;
  byUserId: string | null;
  byName: string | null;
  status: TaskStatus;
  detail: string | null;
}

export interface TaskCommentItem {
  id: string;
  at: string;
  byUserId: string | null;
  byName: string | null;
  text: string;
}

export interface TaskDetail {
  task: TaskListItem;
  description: string | null;
  blockedReason: string | null;
  cancelReason: string | null;
  origin: 'System' | 'Manual';
  startedAt: string | null;
  completedAt: string | null;
  waitMinutes: number | null;
  turnaroundMinutes: number | null;
  /** The signed-in user may start, block and complete it. */
  canWork: boolean;
  /** The signed-in user supervises tasks: may assign it to anyone. */
  canManage: boolean;
  /** The signed-in user may cancel it: anyone who may work a task raised by hand; only a supervisor a task the system opened. */
  canCancel: boolean;
  /** The signed-in user may reopen it, by the same rule. */
  canReopen: boolean;
  history: TaskHistoryItem[];
  comments: TaskCommentItem[];
  version: number;
}

/** The counts behind the badge on the Tasks menu entry. */
export interface TaskSummary {
  mineOpen: number;
  mineOverdue: number;
  queueOpen: number;
}

export interface TaskTypeItem {
  code: string;
  title: string;
  defaultRole: string | null;
  slaMinutes: number;
}

export interface TatRow {
  typeCode: string;
  title: string;
  count: number;
  averageMinutes: number;
  medianMinutes: number;
  p90Minutes: number;
  averageWaitMinutes: number;
  late: number;
}

export interface TatSummary {
  from: string;
  to: string;
  types: TatRow[];
}

export interface TaskFilters {
  view: TaskView;
  status?: TaskStatus;
  type?: string;
  overdue?: boolean;
  includeClosed?: boolean;
  page?: number;
}

export interface CreateTaskInput {
  title: string;
  description: string | null;
  priority: TaskPriority;
  assigneeUserId: string | null;
  assigneeRole: string | null;
  departmentId: null;
  patientId: string | null;
  dueAt: string | null;
}

export const taskKeys = {
  all: ['tasks'] as const,
  list: (filters: TaskFilters) => ['tasks', 'list', filters] as const,
  detail: (id: string) => ['tasks', 'detail', id] as const,
  summary: ['tasks', 'summary'] as const,
  types: ['tasks', 'types'] as const,
  tat: (from: string, to: string, type?: string) => ['tasks', 'tat', from, to, type ?? ''] as const,
};

const PATH = { mine: '/api/v1/tasks/mine', queues: '/api/v1/tasks/queues', all: '/api/v1/tasks' } as const;

export const taskQueries = {
  list: (filters: TaskFilters) => {
    const { view, ...query } = filters;
    return queryOptions({
      queryKey: taskKeys.list(filters),
      queryFn: ({ signal }) =>
        api.get<PagedResult<TaskListItem>>(PATH[view], { query: { pageSize: 25, ...query }, signal }),
      placeholderData: keepPreviousData,
    });
  },
  detail: (id: string) =>
    queryOptions({
      queryKey: taskKeys.detail(id),
      queryFn: ({ signal }) => api.get<TaskDetail>(`/api/v1/tasks/${id}`, { signal }),
    }),
  summary: () =>
    queryOptions({
      queryKey: taskKeys.summary,
      queryFn: ({ signal }) => api.get<TaskSummary>('/api/v1/tasks/summary', { signal }),
      staleTime: 30_000,
    }),
  types: () =>
    queryOptions({
      queryKey: taskKeys.types,
      queryFn: ({ signal }) => api.get<TaskTypeItem[]>('/api/v1/tasks/types', { signal }),
      staleTime: 5 * 60_000,
    }),
  tat: (from: string, to: string, type?: string) =>
    queryOptions({
      queryKey: taskKeys.tat(from, to, type),
      queryFn: ({ signal }) => api.get<TatSummary>('/api/v1/tasks/tat', { query: { from, to, type }, signal }),
    }),
};

export const tasksApi = {
  create: (input: CreateTaskInput) => api.post<string>('/api/v1/tasks', input),
  assign: (id: string, body: { assigneeUserId: string | null; assigneeRole: string | null }) =>
    api.post<void>(`/api/v1/tasks/${id}/assign`, { departmentId: null, ...body }),
  claim: (id: string) => api.post<void>(`/api/v1/tasks/${id}/claim`),
  start: (id: string) => api.post<void>(`/api/v1/tasks/${id}/start`),
  block: (id: string, reason: string) => api.post<void>(`/api/v1/tasks/${id}/block`, { reason }),
  complete: (id: string, note: string | null) => api.post<void>(`/api/v1/tasks/${id}/complete`, { note }),
  cancel: (id: string, reason: string) => api.post<void>(`/api/v1/tasks/${id}/cancel`, { reason }),
  reopen: (id: string, reason: string) => api.post<void>(`/api/v1/tasks/${id}/reopen`, { reason, dueAt: null }),
  comment: (id: string, text: string) => api.post<void>(`/api/v1/tasks/${id}/comments`, { text }),
};

export const STATUS_LABEL: Record<TaskStatus, string> = {
  Open: 'Open',
  InProgress: 'In progress',
  Blocked: 'Blocked',
  Done: 'Done',
  Cancelled: 'Cancelled',
};

export const PRIORITY_LABEL: Record<TaskPriority, string> = {
  Urgent: 'Urgent',
  High: 'High',
  Normal: 'Normal',
  Low: 'Low',
};

export const ACTION_LABEL: Record<TaskAction, string> = {
  Created: 'Opened',
  Assigned: 'Assigned',
  Started: 'Started',
  Blocked: 'Blocked',
  Resumed: 'Resumed',
  Completed: 'Completed',
  Cancelled: 'Cancelled',
  Reopened: 'Reopened',
  Escalated: 'Escalated',
};

/** Whole minutes as "12 min" or "1 h 05 min". */
export function formatMinutes(minutes: number | null | undefined): string {
  if (minutes === null || minutes === undefined) {
    return '-';
  }
  const rounded = Math.round(minutes);
  if (rounded < 60) {
    return `${rounded} min`;
  }
  return `${Math.floor(rounded / 60)} h ${String(rounded % 60).padStart(2, '0')} min`;
}
