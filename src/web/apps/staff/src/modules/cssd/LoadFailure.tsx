import { Button, MessageBar, MessageBarActions, MessageBarBody, MessageBarTitle } from '@fluentui/react-components';
import type { LoadDto } from './api';

function otherLoads(count: number, sterilizer: string): string {
  return count === 1
    ? ` 1 other load run on ${sterilizer} since its last passing biological indicator was recalled or failed with it.`
    : ` ${count} other loads run on ${sterilizer} since its last passing biological indicator were recalled or failed with it.`;
}

/**
 * What a failed load means, at the top of its page. A recall when it failed after release, or when its failed biological
 * indicator failed or recalled other loads in its look-back: an empty BI test cycle's too, though it was never released
 * itself. Otherwise its packs were never released and go back for reprocessing. A load failed in another load's look-back
 * names that load and opens it.
 */
export function LoadFailureBanner({ load, onOpenLoad }: { load: LoadDto; onOpenLoad: (loadId: string) => void }) {
  if (load.status !== 'Failed') {
    return null;
  }

  const lookBack = load.loadsRecalledInLookBack;
  const released = load.releasedAt !== null;
  const recalledBy = load.recalledByLoadId;
  const open = recalledBy ? (
    <MessageBarActions>
      <Button onClick={() => onOpenLoad(recalledBy)}>Open load {load.recalledByCycleNumber}</Button>
    </MessageBarActions>
  ) : null;

  if (!released && lookBack === 0) {
    return (
      <MessageBar intent="warning" layout="multiline">
        <MessageBarBody>
          <MessageBarTitle>Load failed</MessageBarTitle>
          {load.failureReason} The packs were never released: send them back for reprocessing.
        </MessageBarBody>
        {open}
      </MessageBar>
    );
  }

  const title = recalledBy
    ? `Recall: in the look-back of load ${load.recalledByCycleNumber ?? ''}`
    : released
      ? 'Recall: this load failed after release'
      : load.packs.length === 0
        ? 'Recall: the biological indicator of this BI test cycle failed'
        : 'Recall: the biological indicator of this load failed';
  const own = released
    ? ' Every issue of this load has been flagged.'
    : load.packs.length === 0
      ? ' The test cycle held no packs of its own.'
      : ' Its own packs were never released: send them back for reprocessing.';
  return (
    <MessageBar intent="error" layout="multiline">
      <MessageBarBody>
        <MessageBarTitle>{title}</MessageBarTitle>
        {load.failureReason}
        {lookBack > 0 ? otherLoads(lookBack, load.sterilizerName) : ''}
        {own} See the recall report for departments and patients.
      </MessageBarBody>
      {open}
    </MessageBar>
  );
}
