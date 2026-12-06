import { Badge, Caption1, makeStyles, Text, tokens } from '@fluentui/react-components';
import { WarningRegular } from '@fluentui/react-icons';
import { formatDateOnly } from '@hc360/core';
import { parseAttendanceFlags } from './attendance';
import type { OvertimeRequestDto } from './api';
import { attendanceFlagLabel } from './labels';
import { evidenceVerdict, hasInferredStart, hasUnclosedOtIn, payableMinutes } from './overtime';
import { formatMinutes } from './shared/dates';

const useStyles = makeStyles({
  box: { display: 'flex', flexDirection: 'column', gap: '2px', minWidth: '190px' },
  muted: { color: tokens.colorNeutralForeground3 },
  warn: { display: 'flex', alignItems: 'center', gap: '4px', color: tokens.colorPaletteRedForeground1 },
  flags: { display: 'flex', flexWrap: 'wrap', gap: '4px' },
});

/**
 * What the attendance reader proves for the day, beside what was asked: worked time, the overtime the reader shows and
 * the minutes inside OT-In/OT-Out windows. When the reader shows less than was asked, it says so: at most the smaller is
 * paid. An OT-In with no OT-Out is highlighted, as it proves nothing until the return time is corrected. Overtime the
 * morning after a night shift is read from the night's attendance, and the day it is read from is named.
 */
export function OvertimeEvidence({ request }: { request: OvertimeRequestDto }) {
  const styles = useStyles();
  const { evidence } = request;
  if (!evidence.computed) {
    return (
      <div className={styles.box}>
        <Text>Not computed yet</Text>
        <Caption1 className={styles.muted}>The day&apos;s attendance is worked out overnight.</Caption1>
      </div>
    );
  }
  const verdict = evidenceVerdict(request);
  const flags = parseAttendanceFlags(evidence.flags).filter((f) => f === 'OvertimeWindow' || f === 'OvertimeUnclosed');
  return (
    <div className={styles.box}>
      {evidence.date && evidence.date !== request.workDate && (
        <Caption1 className={styles.muted}>
          From the attendance of {formatDateOnly(evidence.date)}, the night shift&apos;s day
        </Caption1>
      )}
      <Text>Worked {formatMinutes(evidence.workedMinutes)}</Text>
      <Text weight="semibold">Reader overtime {formatMinutes(evidence.overtimeMinutes)}</Text>
      {evidence.overtimeWindowMinutes !== undefined && (
        <Caption1 className={styles.muted}>OT-In to OT-Out {formatMinutes(evidence.overtimeWindowMinutes)}</Caption1>
      )}
      {hasUnclosedOtIn(request) && (
        <div className={styles.warn} role="alert">
          <WarningRegular aria-hidden />
          <Caption1>{attendanceFlagLabel.OvertimeUnclosed}</Caption1>
        </div>
      )}
      {hasInferredStart(request) && (
        <div className={styles.warn} role="alert">
          <WarningRegular aria-hidden />
          <Caption1>{attendanceFlagLabel.OvertimeStartInferred}. Check the start against what was asked.</Caption1>
        </div>
      )}
      {flags.includes('OvertimeWindow') && (
        <span className={styles.flags}>
          <Badge appearance="tint" color="informative" size="small">
            {attendanceFlagLabel.OvertimeWindow}
          </Badge>
        </span>
      )}
      {(verdict === 'short' || verdict === 'none') && (
        <div className={styles.warn} role="status">
          <WarningRegular aria-hidden />
          <Caption1>
            {verdict === 'none'
              ? `Asked for ${formatMinutes(request.minutes)}, the reader shows none: nothing is paid unless the day's attendance is corrected.`
              : `Asked for ${formatMinutes(request.minutes)}, the reader shows ${formatMinutes(evidence.overtimeMinutes)}: at most ${formatMinutes(payableMinutes(request))} is paid, in whole blocks.`}
          </Caption1>
        </div>
      )}
    </div>
  );
}
