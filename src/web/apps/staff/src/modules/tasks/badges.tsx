import { Badge } from '@fluentui/react-components';
import { PRIORITY_LABEL, STATUS_LABEL, type TaskPriority, type TaskStatus } from './api';

const STATUS_COLOR: Record<TaskStatus, 'informative' | 'brand' | 'warning' | 'success' | 'subtle'> = {
  Open: 'informative',
  InProgress: 'brand',
  Blocked: 'warning',
  Done: 'success',
  Cancelled: 'subtle',
};

const PRIORITY_COLOR: Record<TaskPriority, 'danger' | 'warning' | 'informative' | 'subtle'> = {
  Urgent: 'danger',
  High: 'warning',
  Normal: 'informative',
  Low: 'subtle',
};

export function StatusBadge({ status }: { status: TaskStatus }) {
  return (
    <Badge appearance="tint" color={STATUS_COLOR[status]}>
      {STATUS_LABEL[status]}
    </Badge>
  );
}

export function PriorityBadge({ priority }: { priority: TaskPriority }) {
  return (
    <Badge appearance="outline" color={PRIORITY_COLOR[priority]}>
      {PRIORITY_LABEL[priority]}
    </Badge>
  );
}
