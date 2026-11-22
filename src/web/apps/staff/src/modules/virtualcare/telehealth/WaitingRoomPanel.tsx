import {
  Avatar,
  Button,
  Caption1,
  makeStyles,
  MessageBar,
  MessageBarBody,
  Text,
  tokens,
} from '@fluentui/react-components';
import {
  PeopleCheckmarkRegular,
  PersonAvailableRegular,
  PersonDeleteRegular,
  PersonProhibitedRegular,
  SendRegular,
} from '@fluentui/react-icons';
import { formatDateTime, formatTime } from '@hc360/core';
import { ConfirmDialog } from '@hc360/ui';
import { useState } from 'react';
import { formatDuration, minutesSince } from '@/modules/scheduling/dates';
import { useNow } from '@/modules/scheduling/useNow';
import type { AdmittedPerson, TelehealthSessionDetail, WaitingParticipant } from './api';
import { admittedLabel, alreadyAdmittedNotice, roleLabel } from './labels';

const useStyles = makeStyles({
  panel: { display: 'flex', flexDirection: 'column', gap: '10px' },
  section: { display: 'flex', flexDirection: 'column', gap: '8px' },
  person: {
    display: 'flex',
    alignItems: 'center',
    flexWrap: 'wrap',
    gap: '10px',
    padding: '10px',
    borderRadius: tokens.borderRadiusLarge,
    backgroundColor: tokens.colorNeutralBackground2,
  },
  text: { display: 'flex', flexDirection: 'column', minWidth: 0, flex: 1 },
  actions: { display: 'flex', gap: '6px' },
  muted: { color: tokens.colorNeutralForeground3 },
  long: { color: tokens.colorPaletteRedForeground1 },
  empty: { display: 'flex', flexDirection: 'column', gap: '8px', color: tokens.colorNeutralForeground2 },
  list: { margin: '8px 0 0', paddingLeft: '20px', display: 'flex', flexDirection: 'column', gap: '4px' },
});

export interface WaitingRoomPanelProps {
  waiting: WaitingParticipant[];
  session: TelehealthSessionDetail | undefined;
  /**
   * Who the server has admitted to the call (the session's list): stays when a connection drops, unlike the live video,
   * so the warning that whoever waits joined separately stays too.
   */
  admitted?: AdmittedPerson[];
  canAdmit: boolean;
  admitting: boolean;
  onAdmit: (participantId: string) => void;
  /** Admits each of these people, once the doctor confirmed the list ("Admit everyone"). */
  onAdmitEach?: (participantIds: string[]) => void;
  declining?: boolean;
  onDecline?: (participantId: string) => void;
  removing?: boolean;
  /** Removes a guest from the call (one admitted by mistake), once the doctor confirmed it. */
  onRemove?: (participantId: string) => void;
  canResend: boolean;
  resending: boolean;
  onResend: () => void;
}

/**
 * Who is in the call and who is waiting to be let in (TEL-03). The SMS link works for whoever it reaches, so each join of
 * it is a person of their own, shown by the name they gave and the time they joined, to admit or decline one by one; a
 * second join (a forwarded link, the patient on another device) waits here as a new person, even while the patient is
 * in the call or has lost the connection. "Admit everyone" names each person before it admits them, and a guest admitted
 * by mistake can be removed from the call. With nobody waiting, the join-link status.
 */
export function WaitingRoomPanel({
  waiting,
  session,
  admitted = [],
  canAdmit,
  admitting,
  onAdmit,
  onAdmitEach,
  declining = false,
  onDecline,
  removing = false,
  onRemove,
  canResend,
  resending,
  onResend,
}: WaitingRoomPanelProps) {
  const styles = useStyles();
  const now = useNow();
  // "Admit everyone" admits the people it named, never someone who joined while the question was open.
  const [confirmingAll, setConfirmingAll] = useState<WaitingParticipant[] | null>(null);
  const [confirmingRemoval, setConfirmingRemoval] = useState<AdmittedPerson | null>(null);
  const notice = alreadyAdmittedNotice(admitted);

  const inCall = admitted.length > 0 && (
    <div className={styles.section} aria-label="In this call" role="group">
      <Text weight="semibold">In this call</Text>
      {admitted.map((person) => (
        <div key={person.participantId} className={styles.person}>
          <Avatar
            name={person.displayName}
            color="colorful"
            badge={{ status: person.inCall ? 'available' : 'offline' }}
          />
          <span className={styles.text}>
            <Text weight="semibold" truncate>
              {person.displayName}
            </Text>
            <Caption1 className={styles.muted}>
              {roleLabel[person.role]} · {admittedLabel(person)}
            </Caption1>
          </span>
          {canAdmit && onRemove && person.role === 'Guest' && (
            <Button
              icon={<PersonDeleteRegular />}
              disabled={removing}
              onClick={() => setConfirmingRemoval(person)}
              aria-label={`Remove ${person.displayName}, admitted ${formatTime(person.admittedAt)}, from the call`}
            >
              Remove from call
            </Button>
          )}
        </div>
      ))}
    </div>
  );

  return (
    <div className={styles.panel} aria-live="polite">
      {inCall}
      {waiting.length === 0 ? (
        <div className={styles.empty}>
          <Text weight="semibold">No one is waiting</Text>
          <Caption1>
            Patients join from the link sent by SMS/WhatsApp or from the patient portal. A desktop notification tells
            you when someone arrives.
          </Caption1>
          {session && (
            <Caption1 className={styles.muted}>
              {session.linkSentAt
                ? `Link sent ${session.linkSendCount} time${session.linkSendCount === 1 ? '' : 's'}, last at ${formatDateTime(session.linkSentAt)}.`
                : 'The link has not been sent yet.'}
              {session.joinTokenExpiresAt ? ` It works until ${formatTime(session.joinTokenExpiresAt)}.` : ''}
            </Caption1>
          )}
          {canResend && (
            <div>
              <Button icon={<SendRegular />} disabled={resending} onClick={onResend}>
                Send a new link
              </Button>
            </div>
          )}
        </div>
      ) : (
        <div className={styles.section} aria-label="Waiting room" role="group">
          {admitted.length > 0 && <Text weight="semibold">Waiting to join</Text>}
          {notice && (
            <MessageBar intent="warning" layout="multiline">
              <MessageBarBody>{notice}</MessageBarBody>
            </MessageBar>
          )}
          {waiting.map((person) => {
            const minutes = minutesSince(person.joinedAt, now);
            return (
              <div key={person.participantId} className={styles.person}>
                <Avatar name={person.displayName} color="colorful" />
                <span className={styles.text}>
                  <Text weight="semibold" truncate>
                    {person.displayName}
                  </Text>
                  <Caption1 className={minutes >= 10 ? styles.long : styles.muted}>
                    {roleLabel[person.role]} · joined {formatTime(person.joinedAt)} · waiting {formatDuration(minutes)}
                  </Caption1>
                </span>
                {canAdmit && (
                  <span className={styles.actions}>
                    {onDecline && (
                      <Button
                        icon={<PersonProhibitedRegular />}
                        disabled={declining}
                        onClick={() => onDecline(person.participantId)}
                        aria-label={`Decline ${person.displayName}, joined ${formatTime(person.joinedAt)}`}
                      >
                        Decline
                      </Button>
                    )}
                    <Button
                      appearance="primary"
                      icon={<PersonAvailableRegular />}
                      disabled={admitting}
                      onClick={() => onAdmit(person.participantId)}
                      aria-label={`Admit ${person.displayName}, joined ${formatTime(person.joinedAt)}`}
                    >
                      Admit
                    </Button>
                  </span>
                )}
              </div>
            );
          })}
          {canAdmit && onAdmitEach && waiting.length > 1 && (
            <div>
              <Button icon={<PeopleCheckmarkRegular />} disabled={admitting} onClick={() => setConfirmingAll(waiting)}>
                Admit everyone…
              </Button>
            </div>
          )}
          <Caption1 className={styles.muted}>
            Check who it is before admitting. A guest from the SMS link is shown by the name they gave, and anyone the
            link was forwarded to waits here too.
          </Caption1>
        </div>
      )}

      <ConfirmDialog
        open={confirmingAll !== null}
        title={`Admit all ${confirmingAll?.length ?? 0} people waiting?`}
        confirmLabel={`Admit all ${confirmingAll?.length ?? 0}`}
        busy={admitting}
        onCancel={() => setConfirmingAll(null)}
        onConfirm={() => {
          const chosen = confirmingAll ?? [];
          setConfirmingAll(null);
          onAdmitEach?.(chosen.map((person) => person.participantId));
        }}
      >
        Each of them joined separately. Admit them all only if you know who every one of them is:
        <ul className={styles.list}>
          {(confirmingAll ?? []).map((person) => (
            <li key={person.participantId}>
              {person.displayName} · {roleLabel[person.role]} · joined {formatTime(person.joinedAt)}
            </li>
          ))}
        </ul>
      </ConfirmDialog>

      <ConfirmDialog
        open={confirmingRemoval !== null}
        title={`Remove ${confirmingRemoval?.displayName ?? ''} from the call?`}
        confirmLabel="Remove from call"
        destructive
        busy={removing}
        onCancel={() => setConfirmingRemoval(null)}
        onConfirm={() => {
          const person = confirmingRemoval;
          setConfirmingRemoval(null);
          if (person) {
            onRemove?.(person.participantId);
          }
        }}
      >
        {confirmingRemoval &&
          `${confirmingRemoval.displayName} (${roleLabel[confirmingRemoval.role]}, ${admittedLabel(confirmingRemoval)}) ` +
            'leaves the call at once, on every device they joined from, and comes back only if you admit them again ' +
            'from the waiting room.'}
      </ConfirmDialog>
    </div>
  );
}
