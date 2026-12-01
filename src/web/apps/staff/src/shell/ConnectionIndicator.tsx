import {
  Button,
  Caption1,
  makeStyles,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  MessageBarTitle,
  Popover,
  PopoverSurface,
  PopoverTrigger,
  Text,
  tokens,
} from '@fluentui/react-components';
import {
  ArrowClockwiseRegular,
  DismissRegular,
  LockClosedRegular,
  PlugConnectedRegular,
  PlugDisconnectedRegular,
  Wifi1Regular,
  Wifi3Regular,
  WifiWarningRegular,
} from '@fluentui/react-icons';
import {
  checkConnection,
  connectionHealth,
  formatLinkSpeed,
  formatRelative,
  onCable,
  serverOutage,
  serverStatus,
  useConnection,
  weakWifiSignal,
} from '@hc360/core';
import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';

const useStyles = makeStyles({
  pill: { minWidth: 'auto' },
  good: { color: tokens.colorPaletteGreenForeground1 },
  degraded: { color: tokens.colorPaletteMarigoldForeground1 },
  offline: { color: tokens.colorPaletteRedForeground1 },
  details: { display: 'grid', gridTemplateColumns: 'auto 1fr', gap: '6px 16px', minWidth: '260px' },
  label: { color: tokens.colorNeutralForeground3 },
  banner: { borderRadius: 0 },
});

const LABELS = { good: 'Connected', degraded: 'Connection is weak', offline: 'Offline' } as const;

/**
 * Top-bar pill: green/amber/red with details about this computer's link (its network cable, or its WiFi), the server and
 * live updates (SRS DED-07).
 */
export function ConnectionIndicator() {
  const styles = useStyles();
  const state = useConnection();
  const health = connectionHealth(state);
  const label = serverStatus(state) === 'database-down' ? 'HealthCare360 database down' : LABELS[health];
  const cable = onCable(state);
  const Icon = cable
    ? health === 'offline'
      ? PlugDisconnectedRegular
      : PlugConnectedRegular
    : health === 'good'
      ? Wifi3Regular
      : health === 'degraded'
        ? Wifi1Regular
        : WifiWarningRegular;

  return (
    <Popover withArrow positioning="below-end">
      <PopoverTrigger disableButtonEnhancement>
        <Button
          appearance="subtle"
          className={styles.pill}
          icon={<Icon className={styles[health]} />}
          aria-label={`Connection: ${label}`}
        />
      </PopoverTrigger>
      <PopoverSurface aria-label="Connection details">
        <div className={styles.details}>
          <Text weight="semibold" style={{ gridColumn: '1 / -1' }} className={styles[health]}>
            {label}
          </Text>
          <Caption1 className={styles.label}>Server</Caption1>
          <Caption1>
            {!state.serverReachable
              ? 'Not reachable'
              : state.databaseDown
                ? 'Answering, but its database is not'
                : 'Reachable'}
          </Caption1>
          <Caption1 className={styles.label}>Live updates</Caption1>
          <Caption1>
            {state.realtime === 'connected'
              ? 'On'
              : state.realtime === 'disconnected'
                ? 'Off (retrying)'
                : 'Connecting…'}
          </Caption1>
          {state.wifi && cable && (
            <>
              <Caption1 className={styles.label}>Network</Caption1>
              <Caption1>
                Cable
                {state.wifi.cableSpeedMbps ? ` · ${formatLinkSpeed(state.wifi.cableSpeedMbps)}` : ''}
              </Caption1>
            </>
          )}
          {state.wifi && !cable && (
            <>
              <Caption1 className={styles.label}>WiFi</Caption1>
              <Caption1>
                {state.wifi.wifiConnected
                  ? `${state.wifi.ssid ?? 'Connected'}${state.wifi.detailsAvailable && state.wifi.signalQuality !== null ? ` · ${state.wifi.signalQuality}% signal` : ''}`
                  : 'Not connected'}
              </Caption1>
            </>
          )}
          {state.lastOkAt && (
            <>
              <Caption1 className={styles.label}>Last contact</Caption1>
              <Caption1>{formatRelative(new Date(state.lastOkAt).toISOString())}</Caption1>
            </>
          )}
        </div>
      </PopoverSurface>
    </Popover>
  );
}

/**
 * Full-width banner while the server is unreachable, or answers but its database is down. Work in progress stays on
 * screen. A save whose outcome is not known keeps its idempotency key, so saving it again with the same details cannot
 * save it twice; one changed meanwhile is a new save, so users are told to check first whether the first one was saved.
 */
export function OfflineBanner() {
  const styles = useStyles();
  const state = useConnection();
  const queryClient = useQueryClient();
  const offline = serverOutage(state);
  const databaseDown = serverStatus(state) === 'database-down';
  // On a cable that is up, this computer's own link is fine: what is down is beyond it.
  const beyondThisComputer = state.browserOnline && onCable(state);
  const wasOffline = useRef(false);

  // Back online: refresh everything on screen so nobody works from stale data.
  useEffect(() => {
    if (wasOffline.current && !offline) {
      void queryClient.invalidateQueries();
    }
    wasOffline.current = offline;
  }, [offline, queryClient]);

  if (!offline) {
    return null;
  }

  return (
    <MessageBar intent="warning" layout="multiline" className={styles.banner} icon={<PlugDisconnectedRegular />}>
      <MessageBarBody>
        <MessageBarTitle>
          {databaseDown
            ? 'HealthCare360 cannot reach its database'
            : state.browserOnline
              ? 'Cannot reach the HealthCare360 server'
              : 'This computer is offline'}
        </MessageBarTitle>
        {databaseDown
          ? 'The server answers, but its database does not, so nothing can be opened or saved until it is back: tell IT.'
          : beyondThisComputer
            ? "This computer's network cable is connected, so the server or the hospital network may be down: tell IT."
            : "Check this computer's network cable or WiFi."}{' '}
        Your unsaved work stays on this screen. Saving it again with the same details will not save it twice; if you
        change anything, first check whether it was saved.
      </MessageBarBody>
      <MessageBarActions>
        <Button icon={<ArrowClockwiseRegular />} onClick={() => void checkConnection()}>
          Check again
        </Button>
      </MessageBarActions>
    </MessageBar>
  );
}

/**
 * Full-width banner while saving is paused (strict replication's standby mode, SRS DED-20): the standby server does not
 * confirm saves, so the server refuses them, and nothing is saved, while viewing records goes on. It shows on every
 * workstation as soon as the server says so (`/health/live`, every 15 s) or refuses a save, and goes when it is over.
 * While the server cannot be reached at all, the offline banner speaks instead.
 */
export function SavingPausedBanner() {
  const styles = useStyles();
  const state = useConnection();
  if (!state.savingPausedSince || serverOutage(state)) {
    return null;
  }

  return (
    <MessageBar
      intent="error"
      layout="multiline"
      politeness="assertive"
      className={styles.banner}
      icon={<LockClosedRegular />}
    >
      <MessageBarBody>
        <MessageBarTitle>Saving is paused</MessageBarTitle>
        The standby server does not confirm saves, so a save now could be lost if this server failed. Keep your work on
        screen and save it again once this message goes. Viewing records goes on. IT has been told. (Since{' '}
        {formatRelative(state.savingPausedSince)}.)
      </MessageBarBody>
      <MessageBarActions>
        <Button icon={<ArrowClockwiseRegular />} onClick={() => void checkConnection()}>
          Check again
        </Button>
      </MessageBarActions>
    </MessageBar>
  );
}

/** How long the connection must stay weak before the banner says so: a reconnect that takes a moment is not news. */
export const DEGRADED_NOTICE_AFTER_MS = 15_000;

/**
 * Banner while the connection stays weak (SRS DED-07): live updates are off, or the WiFi signal is weak. Work goes on,
 * so it only says what may be out of date or slow. Hidden by the user, it stays hidden until the connection is good
 * again. While the server is unreachable, the offline banner speaks instead.
 */
export function DegradedBanner() {
  const styles = useStyles();
  const state = useConnection();
  const health = connectionHealth(state);
  const [due, setDue] = useState(false);
  const [hidden, setHidden] = useState(false);
  const [lastHealth, setLastHealth] = useState(health);

  // A new spell of weak connection waits its own time; one that ends in a good connection forgets the dismissal.
  if (health !== lastHealth) {
    setLastHealth(health);
    setDue(false);
    if (health === 'good') {
      setHidden(false);
    }
  }

  useEffect(() => {
    if (health !== 'degraded') {
      return;
    }
    const timer = window.setTimeout(() => setDue(true), DEGRADED_NOTICE_AFTER_MS);
    return () => window.clearTimeout(timer);
  }, [health]);

  if (health !== 'degraded' || !due || hidden) {
    return null;
  }

  const liveUpdatesOff = state.realtime !== 'connected';
  const signal = weakWifiSignal(state);
  const weakWifi = signal !== null ? `This computer's WiFi signal is weak (${signal}%).` : '';
  return (
    <MessageBar intent="info" layout="multiline" className={styles.banner} icon={<Wifi1Regular />}>
      <MessageBarBody>
        <MessageBarTitle>{liveUpdatesOff ? 'Live updates are paused' : 'The WiFi signal is weak'}</MessageBarTitle>
        {liveUpdatesOff
          ? `Queues, bed boards and alerts on this screen may be out of date until the connection recovers. HC360 keeps trying, and you can keep working. ${weakWifi}`.trim()
          : `${weakWifi} Screens may be slow and saving may take longer.`}
      </MessageBarBody>
      <MessageBarActions
        containerAction={
          <Button
            appearance="transparent"
            aria-label="Hide this message"
            icon={<DismissRegular />}
            onClick={() => setHidden(true)}
          />
        }
      />
    </MessageBar>
  );
}
