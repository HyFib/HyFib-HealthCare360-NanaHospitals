import { Badge, Caption1, makeStyles, Text, tokens, Tooltip } from '@fluentui/react-components';
import { useRealtimeEvent, useSession } from '@hc360/core';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { usePermission } from '@/lib/permissions';
import { OUTPATIENT_STEP_LABEL, outpatientStepKeys, outpatientStepQueries } from './outpatientSteps';

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', gap: '2px', minWidth: 0, overflowWrap: 'anywhere' },
  heading: { display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: '4px 8px' },
  outstanding: { margin: 0, paddingLeft: '18px', color: tokens.colorNeutralForeground3 },
});

/**
 * Where one out-patient visit stands, small enough for a desk's own screen (SRS 2.3.D, OPW-09): the step it is at
 * ("Next: Vital signs") or "All steps done", the messages of what is still outstanding, and whether the facility
 * enforces the steps. It reads the same query as the steps card on the patient page, so the two share one request, and
 * it shows nothing for a visit the steps do not cover, for staff who may not read visits, or while the answer is not
 * there. A screen whose own actions change a step invalidates `outpatientStepKeys.visit(visitId)` when they settle.
 */
export function OutpatientStepStatus({ visitId }: { visitId: string | null | undefined }) {
  const canRead = usePermission('visits.read');
  return canRead && visitId ? <Status visitId={visitId} /> : null;
}

function Status({ visitId }: { visitId: string }) {
  const styles = useStyles();
  const queryClient = useQueryClient();
  const facilityId = useSession((s) => s.user?.facilityId);
  const journey = useQuery(outpatientStepQueries.forVisit(visitId));

  useRealtimeEvent(facilityId ? `facility:${facilityId}` : null, 'visits.changed', () => {
    void queryClient.invalidateQueries({ queryKey: outpatientStepKeys.visit(visitId) });
  });

  const data = journey.data;
  if (!data?.covered) {
    return null;
  }
  return (
    <div className={styles.root} role="group" aria-label="Out-patient visit steps">
      <div className={styles.heading}>
        <Text weight="semibold">
          {data.currentStep ? `Next: ${OUTPATIENT_STEP_LABEL[data.currentStep]}` : 'All steps done'}
        </Text>
        <Tooltip
          relationship="description"
          content={
            data.mandatory
              ? 'The steps are mandatory at this facility: a step taken out of order is refused.'
              : 'The steps are not mandatory at this facility: they are shown, and nothing is refused.'
          }
        >
          <Badge appearance="outline" color="informative" size="small" tabIndex={0}>
            {data.mandatory ? 'Steps enforced' : 'Steps advisory'}
          </Badge>
        </Tooltip>
      </div>
      {data.outstanding.length > 0 && (
        <ul className={styles.outstanding} aria-label="Still outstanding">
          {data.outstanding.map((hold) => (
            <li key={`${hold.step}-${hold.code}`}>
              <Caption1>{hold.message}</Caption1>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
