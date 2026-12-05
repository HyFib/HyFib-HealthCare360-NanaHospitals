import { Button, Caption1, makeStyles, Tab, TabList, Text, tokens } from '@fluentui/react-components';
import { AddRegular, TaskListLtrRegular } from '@fluentui/react-icons';
import { formatDateTime } from '@hc360/core';
import { DataTable, Page, PageHeader, Section } from '@hc360/ui';
import { useQuery } from '@tanstack/react-query';
import { createFileRoute, useNavigate } from '@tanstack/react-router';
import { useState } from 'react';
import { usePermission } from '@/lib/permissions';
import { pageParam, textParam } from '@/modules/billing/searchParams';
import { TASK_PERMISSIONS as P, taskQueries, type TaskListItem, type TaskView } from '@/modules/tasks/api';
import { PriorityBadge, StatusBadge } from '@/modules/tasks/badges';
import { CreateTaskDrawer } from '@/modules/tasks/CreateTaskDrawer';
import { TaskDrawer } from '@/modules/tasks/TaskDrawer';
import { useTasksLive } from '@/modules/tasks/useTasksLive';

interface TasksSearch {
  view?: TaskView;
  page?: number;
  task?: string;
}

export const Route = createFileRoute('/_app/tasks/')({
  validateSearch: (s: Record<string, unknown>): TasksSearch => ({
    view: s.view === 'queues' || s.view === 'all' ? s.view : undefined,
    page: pageParam(s.page),
    task: textParam(s.task, 36),
  }),
  component: TasksPage,
});

const useStyles = makeStyles({
  muted: { color: tokens.colorNeutralForeground3 },
});

const EMPTY: Record<TaskView, { title: string; description: string }> = {
  mine: { title: 'Nothing is assigned to you', description: 'Tasks given to you, and the ones you take, appear here.' },
  queues: {
    title: 'The queues are empty',
    description: 'Tasks waiting for anyone with your role appear here until somebody takes them.',
  },
  all: { title: 'No open tasks', description: 'Every open task of the hospital appears here.' },
};

/**
 * Tasks: mine, my role queues, and (for supervisors) all of them. The journey tasks (vitals, consultation, dispensing,
 * settling the bill) open and close by themselves as the visit moves; anyone may also raise a task by hand.
 */
function TasksPage() {
  const styles = useStyles();
  useTasksLive();
  const search = Route.useSearch();
  const navigate = useNavigate({ from: Route.fullPath });
  const canManage = usePermission(P.manage);
  const canCreate = usePermission(P.create);
  const view: TaskView = search.view === 'all' && !canManage ? 'mine' : (search.view ?? 'mine');
  const page = search.page ?? 1;
  const tasks = useQuery(taskQueries.list({ view, page }));
  const [creating, setCreating] = useState(false);
  const open = (id: string | undefined) => void navigate({ search: (prev) => ({ ...prev, task: id }) });

  return (
    <Page>
      <PageHeader
        title="Tasks"
        subtitle="What has to be done next, by whom, and how long it has waited"
        icon={<TaskListLtrRegular />}
        actions={
          canCreate ? (
            <Button appearance="primary" icon={<AddRegular />} onClick={() => setCreating(true)}>
              New task
            </Button>
          ) : undefined
        }
      />
      <Section flush>
        <div style={{ padding: '0 8px' }}>
          <TabList
            selectedValue={view}
            onTabSelect={(_, d) =>
              void navigate({
                search: (prev) => ({
                  ...prev,
                  view: d.value === 'mine' ? undefined : (d.value as TaskView),
                  page: undefined,
                }),
              })
            }
          >
            <Tab value="mine">My tasks</Tab>
            <Tab value="queues">Queues</Tab>
            {canManage && <Tab value="all">All tasks</Tab>}
          </TabList>
        </div>
        <DataTable
          ariaLabel={view === 'mine' ? 'My tasks' : view === 'queues' ? 'Tasks in my queues' : 'All open tasks'}
          rows={tasks.data?.items}
          loading={tasks.isLoading}
          error={tasks.error}
          onRetry={() => void tasks.refetch()}
          getRowId={(r: TaskListItem) => r.id}
          onRowClick={(r) => open(r.id)}
          columns={[
            {
              key: 'task',
              header: 'Task',
              render: (r: TaskListItem) => (
                <span>
                  <Text weight="semibold">{r.title}</Text>
                  {(r.patientName || r.uhid) && (
                    <Caption1 block className={styles.muted}>
                      {[r.uhid, r.patientName].filter(Boolean).join(' · ')}
                    </Caption1>
                  )}
                </span>
              ),
            },
            {
              key: 'priority',
              header: 'Priority',
              render: (r: TaskListItem) => <PriorityBadge priority={r.priority} />,
            },
            { key: 'status', header: 'Status', render: (r: TaskListItem) => <StatusBadge status={r.status} /> },
            {
              key: 'assignee',
              header: 'With',
              priority: 'low',
              render: (r: TaskListItem) => r.assigneeName ?? (r.assigneeRole ? `${r.assigneeRole} queue` : '-'),
            },
            {
              key: 'due',
              header: 'Due',
              render: (r: TaskListItem) =>
                r.dueAt ? (
                  <span style={r.isOverdue ? { color: tokens.colorPaletteRedForeground1 } : undefined}>
                    {formatDateTime(r.dueAt)}
                    {r.isOverdue ? ' (overdue)' : ''}
                  </span>
                ) : (
                  '-'
                ),
            },
          ]}
          emptyTitle={EMPTY[view].title}
          emptyDescription={EMPTY[view].description}
          page={page}
          pageSize={25}
          totalCount={tasks.data?.totalCount}
          onPageChange={(next) => void navigate({ search: (prev) => ({ ...prev, page: next > 1 ? next : undefined }) })}
          size="small"
        />
      </Section>
      {search.task && <TaskDrawer taskId={search.task} onClose={() => open(undefined)} />}
      {creating && (
        <CreateTaskDrawer
          onClose={() => setCreating(false)}
          onCreated={(id) => {
            setCreating(false);
            open(id);
          }}
        />
      )}
    </Page>
  );
}
