import { useQuery } from '@tanstack/react-query';
import { usePermission } from '@/lib/permissions';
import { hrQueries } from '../api';
import { HR_PERMISSIONS as P } from '../labels';

/** The employee record of the person signed in, when their sign-in is linked to one; undefined otherwise. */
export function useMyEmployeeId(): string | undefined {
  const canSelf = usePermission(P.self);
  const profile = useQuery({ ...hrQueries.myProfile(), retry: false, enabled: canSelf });
  return profile.data?.employeeId;
}
