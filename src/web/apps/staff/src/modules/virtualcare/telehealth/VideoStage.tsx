import { Avatar, Button, Caption1, makeStyles, mergeClasses, Spinner, Text, tokens } from '@fluentui/react-components';
import {
  ArrowClockwiseRegular,
  PersonAvailableRegular,
  PersonProhibitedRegular,
  Speaker2Regular,
  VideoOffRegular,
} from '@fluentui/react-icons';
import { formatTime } from '@hc360/core';
import { useEffect, useRef, useState, type ReactNode } from 'react';
import type { AdmittedPerson } from './api';
import { alreadyAdmittedNotice, roleLabel } from './labels';
import type { CallState } from './TelehealthCall';

const useStyles = makeStyles({
  stage: {
    position: 'relative',
    width: '100%',
    aspectRatio: '16 / 9',
    maxHeight: 'calc(100vh - 330px)',
    minHeight: '260px',
    backgroundColor: '#101418',
    borderRadius: tokens.borderRadiusXLarge,
    overflow: 'hidden',
  },
  remote: { width: '100%', height: '100%', objectFit: 'contain', display: 'block', backgroundColor: '#101418' },
  local: {
    position: 'absolute',
    right: '12px',
    bottom: '12px',
    width: '22%',
    minWidth: '140px',
    aspectRatio: '4 / 3',
    objectFit: 'cover',
    transform: 'scaleX(-1)',
    borderRadius: tokens.borderRadiusLarge,
    border: '2px solid rgba(255, 255, 255, 0.6)',
    backgroundColor: '#1d232a',
    boxShadow: tokens.shadow16,
  },
  localOff: { display: 'flex', alignItems: 'center', justifyContent: 'center', color: '#e6e6e6', transform: 'none' },
  hidden: { visibility: 'hidden' },
  overlay: {
    position: 'absolute',
    inset: '0',
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    justifyContent: 'center',
    gap: '12px',
    padding: '24px',
    textAlign: 'center',
    color: '#f5f5f5',
  },
  overlayText: { color: '#f5f5f5', maxWidth: '520px' },
  queue: {
    display: 'flex',
    flexDirection: 'column',
    gap: '10px',
    width: 'min(560px, 100%)',
    maxHeight: '100%',
    overflowY: 'auto',
  },
  queueList: { listStyle: 'none', margin: 0, padding: 0, display: 'flex', flexDirection: 'column', gap: '8px' },
  queueItem: {
    display: 'flex',
    alignItems: 'center',
    flexWrap: 'wrap',
    gap: '10px',
    padding: '8px 10px',
    borderRadius: tokens.borderRadiusLarge,
    backgroundColor: 'rgba(255, 255, 255, 0.1)',
    textAlign: 'left',
  },
  queueText: { display: 'flex', flexDirection: 'column', minWidth: 0, flex: 1 },
  queueMeta: { color: '#d6d6d6' },
  warning: { color: '#ffd666', maxWidth: '560px' },
  front: { zIndex: 3, backgroundColor: 'rgba(0, 0, 0, 0.45)' },
  banner: {
    position: 'absolute',
    top: '12px',
    left: '50%',
    transform: 'translateX(-50%)',
    padding: '6px 12px',
    borderRadius: tokens.borderRadiusCircular,
    backgroundColor: 'rgba(0, 0, 0, 0.7)',
    color: '#ffd666',
    fontSize: tokens.fontSizeBase200,
    whiteSpace: 'nowrap',
  },
  name: {
    position: 'absolute',
    left: '12px',
    bottom: '12px',
    padding: '4px 10px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: 'rgba(0, 0, 0, 0.55)',
    color: '#ffffff',
    fontSize: tokens.fontSizeBase200,
  },
});

/**
 * Plays a MediaStream in a <video>. When the browser blocks autoplay with sound, a button lets the doctor start it
 * (browsers allow sound once the user has interacted with the page).
 */
function StreamVideo({
  stream,
  className,
  label,
  muted = false,
  resumeLabel,
  overlayClassName,
}: {
  stream: MediaStream | null;
  className: string;
  label: string;
  muted?: boolean;
  resumeLabel?: string;
  overlayClassName?: string;
}) {
  const video = useRef<HTMLVideoElement>(null);
  const [blocked, setBlocked] = useState(false);

  useEffect(() => {
    const element = video.current;
    if (!element) {
      return;
    }
    if (element.srcObject !== stream) {
      element.srcObject = stream;
    }
    if (stream) {
      element.play().then(
        () => setBlocked(false),
        (error: unknown) => setBlocked((error as { name?: string } | null)?.name === 'NotAllowedError'),
      );
    }
  }, [stream]);

  const resume = () => {
    void video.current?.play().then(
      () => setBlocked(false),
      () => undefined,
    );
  };

  return (
    <>
      <video ref={video} className={className} autoPlay playsInline muted={muted} aria-label={label} />
      {blocked && resumeLabel && (
        <div className={overlayClassName}>
          <Button appearance="primary" size="large" icon={<Speaker2Regular />} onClick={resume}>
            {resumeLabel}
          </Button>
        </div>
      )}
    </>
  );
}

export interface VideoStageProps {
  state: CallState;
  patientName: string;
  earlyJoinMinutes: number;
  /** Who the server has admitted to the call (the session's list): it stays when the patient's connection drops. */
  admitted?: AdmittedPerson[];
  admitting: boolean;
  onAdmit: (participantId: string) => void;
  declining?: boolean;
  onDecline: (participantId: string) => void;
  onRetryJoin: () => void;
  onReconnectVideo: () => void;
}

/**
 * The patient's video with the doctor's own camera picture-in-picture, and a plain-language status overlay. While nobody
 * is in the call (before it starts, or once the patient's connection dropped), the overlay lists everyone waiting, each
 * by the name they gave and the time they joined, to admit or decline one by one: the SMS link reaches whoever it is
 * forwarded to, so nobody is let in as "the first in the queue". The warning that whoever waits joined separately comes
 * from the server's list of who is admitted, so it is there after a drop too.
 */
export function VideoStage({
  state,
  patientName,
  earlyJoinMinutes,
  admitted = [],
  admitting,
  onAdmit,
  declining = false,
  onDecline,
  onRetryJoin,
  onReconnectVideo,
}: VideoStageProps) {
  const styles = useStyles();
  const remoteName = state.remote?.name ?? patientName;
  const remoteHasVideo =
    Boolean(state.remoteStream?.getVideoTracks().some((track) => track.readyState === 'live')) &&
    !state.remoteAudioOnly;
  const notice = alreadyAdmittedNotice(admitted);
  const dropped = admitted.find((person) => !person.inCall);

  let overlay: ReactNode = null;
  if (state.phase === 'joining') {
    overlay = <Spinner appearance="inverted" label="Joining the consultation…" labelPosition="below" />;
  } else if (state.phase === 'failed') {
    overlay = (
      <>
        <Text className={styles.overlayText} weight="semibold">
          Could not join the consultation
        </Text>
        <Text className={styles.overlayText}>{state.joinError}</Text>
        <Button appearance="primary" icon={<ArrowClockwiseRegular />} onClick={onRetryJoin}>
          Try again
        </Button>
      </>
    );
  } else if (state.phase === 'ended') {
    overlay = <Text className={styles.overlayText}>The consultation has ended.</Text>;
  } else if (!state.remote && state.waiting.length > 0) {
    overlay = (
      <div className={styles.queue} role="group" aria-label="Waiting to join">
        <Text className={styles.overlayText} size={500} weight="semibold">
          {state.waiting.length === 1
            ? '1 person is waiting to join'
            : `${state.waiting.length} people are waiting to join`}
        </Text>
        {notice ? (
          <Text className={styles.warning}>{notice}</Text>
        ) : (
          <Text className={styles.overlayText}>
            {state.waiting.length === 1
              ? 'The link works for whoever it reaches: check who it is before you admit them.'
              : 'Each one joined separately. Admit only someone you know, and decline anyone else.'}
          </Text>
        )}
        <ul className={styles.queueList}>
          {state.waiting.map((person) => (
            <li key={person.participantId} className={styles.queueItem}>
              <Avatar name={person.displayName} color="colorful" />
              <span className={styles.queueText}>
                <Text className={styles.overlayText} weight="semibold" truncate>
                  {person.displayName}
                </Text>
                <Caption1 className={styles.queueMeta}>
                  {roleLabel[person.role]} · joined {formatTime(person.joinedAt)}
                </Caption1>
              </span>
              <Button
                icon={<PersonProhibitedRegular />}
                disabled={declining}
                onClick={() => onDecline(person.participantId)}
                aria-label={`Decline ${person.displayName}, joined ${formatTime(person.joinedAt)}`}
              >
                Decline
              </Button>
              <Button
                appearance="primary"
                icon={<PersonAvailableRegular />}
                disabled={admitting}
                onClick={() => onAdmit(person.participantId)}
                aria-label={`Admit ${person.displayName}, joined ${formatTime(person.joinedAt)}`}
              >
                Admit
              </Button>
            </li>
          ))}
        </ul>
      </div>
    );
  } else if (!state.remote && dropped) {
    overlay = (
      <>
        <Spinner appearance="inverted" size="small" aria-hidden />
        <Text className={styles.overlayText} weight="semibold">
          Waiting for {dropped.displayName} to reconnect
        </Text>
        <Text className={styles.overlayText}>
          {dropped.leftAt ? `The connection was lost at ${formatTime(dropped.leftAt)}. ` : ''}
          They come back into the call by themselves when it returns; you do not need to admit them.
        </Text>
      </>
    );
  } else if (!state.remote) {
    overlay = (
      <>
        <Spinner appearance="inverted" size="small" aria-hidden />
        <Text className={styles.overlayText} weight="semibold">
          Waiting for {patientName} to join
        </Text>
        <Text className={styles.overlayText}>
          The patient joins from the link sent by SMS/WhatsApp or from the patient portal, from {earlyJoinMinutes}{' '}
          minutes before the time. You are told here when they arrive.
        </Text>
      </>
    );
  } else if (state.peer === 'connecting') {
    overlay = <Spinner appearance="inverted" label={`Connecting video with ${remoteName}…`} labelPosition="below" />;
  } else if (state.peer === 'reconnecting') {
    overlay = (
      <Spinner appearance="inverted" label="The connection was interrupted. Reconnecting…" labelPosition="below" />
    );
  } else if (state.peer === 'failed') {
    overlay = (
      <>
        <Text className={styles.overlayText} weight="semibold">
          The video could not connect
        </Text>
        <Text className={styles.overlayText}>
          The network may be blocking it. Try again, or continue by chat and phone.
        </Text>
        <Button appearance="primary" icon={<ArrowClockwiseRegular />} onClick={onReconnectVideo}>
          Try again
        </Button>
      </>
    );
  } else if (!remoteHasVideo) {
    overlay = (
      <>
        <Avatar name={remoteName} size={96} color="colorful" />
        <Text className={styles.overlayText} weight="semibold">
          <Speaker2Regular aria-hidden style={{ verticalAlign: 'middle', marginRight: 6 }} />
          {remoteName} · audio only
        </Text>
      </>
    );
  }

  return (
    <div className={styles.stage} role="region" aria-label="Video consultation">
      <StreamVideo
        stream={state.remoteStream}
        className={mergeClasses(styles.remote, !remoteHasVideo && styles.hidden)}
        label={`Video of ${remoteName}`}
        resumeLabel={`Click to hear ${remoteName}`}
        overlayClassName={mergeClasses(styles.overlay, styles.front)}
      />
      {overlay && <div className={styles.overlay}>{overlay}</div>}
      {state.remote && state.peer === 'connected' && <span className={styles.name}>{remoteName}</span>}
      {state.localStream && (
        <StreamVideo
          stream={state.localStream}
          className={mergeClasses(styles.local, !state.cameraOn && styles.hidden)}
          label="Your camera"
          muted
        />
      )}
      {state.phase === 'joined' && (!state.localStream || !state.cameraOn) && (
        <div className={mergeClasses(styles.local, styles.localOff)} role="img" aria-label="Your camera is off">
          <VideoOffRegular fontSize={28} />
        </div>
      )}
      {state.hub === 'reconnecting' && (
        <span className={styles.banner}>Connection to the server lost. Reconnecting… the call may continue.</span>
      )}
    </div>
  );
}
