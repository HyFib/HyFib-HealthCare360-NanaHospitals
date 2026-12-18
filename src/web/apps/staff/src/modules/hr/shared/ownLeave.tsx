import { Button, Caption1, tokens } from '@fluentui/react-components';
import { CalendarAddRegular } from '@fluentui/react-icons';
import { useQuery } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { usePermission } from '@/lib/permissions';
import { hrQueries } from '../api';
import { HR_PERMISSIONS as P } from '../labels';

// HR staff take leave too (Nana Hospitals, 18 December 2026: the HR sign-in had no way to apply for its own). They
// apply under My HR like everyone else, and their request goes to their reporting manager, or to someone else who
// decides leave: nobody approves, rejects or cancels their own (the server refuses it, hr.leave_own). These pieces put
// the way to apply on the HR leave screens, and keep the decision buttons off the HR person's own requests there.

/** The employee record of the person signed in, when their sign-in is linked to one; undefined otherwise. */
export function useMyEmployeeId(): string | undefined {
  const canSelf = usePermission(P.self);
  const profile = useQuery({ ...hrQueries.myProfile(), retry: false, enabled: canSelf });
  return profile.data?.employeeId;
}

/** Opens "Apply for leave" under My HR, for staff who also decide others' leave. */
export function ApplyOwnLeaveButton({ appearance = 'secondary' }: { appearance?: 'primary' | 'secondary' }) {
  const canSelf = usePermission(P.self);
  const navigate = useNavigate();
  if (!canSelf) {
    return null;
  }
  return (
    <Button
      appearance={appearance}
      icon={<CalendarAddRegular />}
      onClick={() => void navigate({ to: '/hr/me/apply-leave' })}
    >
      Apply for my leave
    </Button>
  );
}

/** In place of the decision buttons on the signed-in person's own request. */
export function OwnLeaveNote() {
  return <Caption1 style={{ color: tokens.colorNeutralForeground3 }}>Your own leave: someone else decides it</Caption1>;
}
