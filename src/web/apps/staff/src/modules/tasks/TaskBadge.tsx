import { Badge } from '@fluentui/react-components';
import { useQuery } from '@tanstack/react-query';
import { taskQueries } from './api';
import { useTasksLive } from './useTasksLive';

/**
 * The count of the user's open tasks beside the Tasks menu entry; red while any of them is overdue. Shown only when
 * there is something to do, and kept current by the realtime push (with a slow poll as the fallback).
 */
export function MyTasksBadge() {
  useTasksLive();
  const summary = useQuery({ ...taskQueries.summary(), refetchInterval: 120_000 });
  const open = summary.data?.mineOpen ?? 0;
  if (open <= 0) {
    return null;
  }
  const overdue = summary.data?.mineOverdue ?? 0;
  return (
    <Badge
      size="small"
      appearance="filled"
      color={overdue > 0 ? 'danger' : 'brand'}
      aria-label={`${open} open task${open === 1 ? '' : 's'}${overdue > 0 ? `, ${overdue} overdue` : ''}`}
      style={{ marginInlineStart: 8 }}
    >
      {open > 99 ? '99+' : open}
    </Badge>
  );
}
