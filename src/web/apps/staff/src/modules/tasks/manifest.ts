import { TaskListLtrRegular } from '@fluentui/react-icons';
import type { ModuleManifest } from '@/lib/modules';
import { MyTasksBadge } from './TaskBadge';
import { TASK_PERMISSIONS as P } from './api';

const manifest: ModuleManifest = {
  id: 'tasks',
  title: 'Tasks',
  section: 'patients',
  icon: TaskListLtrRegular,
  order: 1,
  badge: MyTasksBadge,
  links: [
    {
      label: 'Tasks',
      to: '/tasks',
      permission: P.read,
      keywords: ['to do', 'queue', 'assigned', 'my tasks', 'vitals', 'dispense', 'settle bill', 'overdue'],
    },
    {
      label: 'Task turnaround',
      to: '/tasks/turnaround',
      permission: P.manage,
      keywords: ['tat', 'sla', 'median', 'p90', 'waiting time', 'turnaround'],
    },
  ],
};

export default manifest;
