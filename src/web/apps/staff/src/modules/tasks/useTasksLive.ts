import { useRealtimeEvent, useSession } from '@hc360/core';
import { useQueryClient } from '@tanstack/react-query';
import { taskKeys } from './api';

/**
 * Keeps the task screens and the menu badge current. The server pushes "tasks.changed" (ids only, never the patient) on
 * the facility's tasks topic after each change commits; a change is a reason to ask again, not a copy of the task.
 */
export function useTasksLive(): void {
  const facilityId = useSession((s) => s.user?.facilityId);
  const queryClient = useQueryClient();
  useRealtimeEvent(facilityId ? `tasks:${facilityId}` : null, 'tasks.changed', () => {
    void queryClient.invalidateQueries({ queryKey: taskKeys.all });
  });
}
