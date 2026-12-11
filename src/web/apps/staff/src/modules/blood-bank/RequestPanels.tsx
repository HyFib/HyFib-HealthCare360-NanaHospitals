import {
  Badge,
  Button,
  Caption1,
  Checkbox,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Field,
  Input,
  makeStyles,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  Radio,
  RadioGroup,
  SearchBox,
  Select,
  Spinner,
  Switch,
  Text,
  Textarea,
  tokens,
} from '@fluentui/react-components';
import {
  ArrowUndoRegular,
  BarcodeScannerRegular,
  BeakerRegular,
  HeartPulseWarningRegular,
  PrintRegular,
  ShieldErrorRegular,
  WarningRegular,
} from '@fluentui/react-icons';
import { formatDateTime, formatTime, isApiError, useSession, type BloodGroup } from '@hc360/core';
import {
  ConfirmDialog,
  DataTable,
  StatusBadge,
  useLeaveGuard,
  useNotify,
  useUnsavedChanges,
  useValuesChanged,
} from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState, type KeyboardEvent } from 'react';
import { useLetterhead } from '@/lib/letterhead';
import { formatDuration, fromIstInput } from '@/modules/ot/shared/datetime';
import { ActionError, ChargeBadge, WhoWhen } from '@/modules/ot/shared/feedback';
import {
  bloodApi,
  bloodKeys,
  bloodQueries,
  CROSSMATCH_METHODS,
  KNOWN_GROUPS,
  type BloodIssueDto,
  type BloodRequestDetail,
  type CompatibleUnitDto,
  type CrossMatchDto,
  type CrossmatchMethod,
  type CrossmatchResult,
} from './api';
import { BloodGroupBadge, ExpiryText, OnHoldBadge, TtiBadge, UnitStatusBadge } from './BloodBadges';
import { componentLabel, componentShort, crossmatchMethodLabel, groupLabel } from './labels';
import { printIssueSlip } from './print';
import {
  compatibilityText,
  CROSSMATCH_VALIDITY_HOURS,
  crossmatchValidity,
  freshSampleProblem,
  isKnownGroup,
  isRequestOpen,
  issueCheck,
  ownChecksReason,
  returnOutcome,
  sampleDrawProblem,
  sampleTooOldToCrossMatch,
  ttiState,
} from './rules';

const useStyles = makeStyles({
  stack: { display: 'flex', flexDirection: 'column', gap: '12px' },
  row: { display: 'flex', gap: '12px', alignItems: 'center', flexWrap: 'wrap' },
  muted: { color: tokens.colorNeutralForeground3 },
  mono: { fontFamily: tokens.fontFamilyMonospace },
  emergency: {
    padding: '12px 14px',
    borderRadius: tokens.borderRadiusLarge,
    border: `2px solid ${tokens.colorPaletteRedBorder2}`,
    backgroundColor: tokens.colorPaletteRedBackground1,
    display: 'flex',
    flexDirection: 'column',
    gap: '8px',
  },
  unit: {
    display: 'flex',
    flexDirection: 'column',
    gap: '6px',
    padding: '10px 12px',
    borderRadius: tokens.borderRadiusLarge,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
  },
  picks: { display: 'flex', gap: '6px', flexWrap: 'wrap' },
  valid: { color: tokens.colorPaletteGreenForeground1 },
  invalid: { color: tokens.colorPaletteRedForeground1, fontWeight: tokens.fontWeightSemibold },
});

// ---------------------------------------------------------------- grouping

/** When and by whom a sample was drawn, as the screen says it. */
function drawnText(drawnAt: string | null, drawnBy: string | null): string {
  return `drawn ${drawnAt ? formatDateTime(drawnAt) : 'at an unrecorded time'} by ${drawnBy ?? 'an unrecorded collector'}`;
}

/**
 * The sample that disagreed with the one a request waiting for its second rests on: a later sample of its own, or one
 * grouped on another request of the patient, with that sample's draw.
 */
function disagreementText(request: BloodRequestDetail, disagreeing: BloodGroup): string {
  const draw = drawnText(request.disagreeingSampleDrawnAt, request.disagreeingSampleDrawnBy);
  return request.disagreeingSampleRequestNumber
    ? `A sample grouped on the patient’s request ${request.disagreeingSampleRequestNumber} came out ${groupLabel(disagreeing)}, this request’s one sample ${groupLabel(request.patientBloodGroup)}. That sample was ${draw}.`
    : `A later sample grouped ${groupLabel(disagreeing)}, the first ${groupLabel(request.patientBloodGroup)}. The later sample was ${draw}.`;
}

/**
 * The patient's group from the blood bank's own grouping of the request sample (never the registration group), with who
 * grouped it and when and by whom the sample was drawn. A grouping that disagrees with the patient's earlier requests holds
 * the request: another officer groups a new sample, which replaces the first. A patient with no group on record waits for
 * a second, separately drawn sample (the two-sample rule), which another officer groups as a new sample and which must
 * agree with the first. One that disagrees, or a sample grouped on another request of the patient that disagrees, holds
 * the request, whatever a doctor authorised on one sample, until a fresh sample groups the same as the first; the
 * disagreeing sample's draw is shown for the investigation. A group that waits for a sample takes it once the request is
 * over too, as the server does: the blood issued may be at the bedside, or given.
 */
export function GroupingCard({ request, canGroup }: { request: BloodRequestDetail; canGroup: boolean }) {
  const styles = useStyles();
  const userId = useSession((s) => s.user?.id);
  const [open, setOpen] = useState<'second' | 'new' | null>(null);
  const grouped = isKnownGroup(request.patientBloodGroup) && request.groupedAt !== null;
  const over = !isRequestOpen(request.status);
  const groupedByMe = request.groupedByUserId !== null && request.groupedByUserId === userId;
  const historyHeld = request.earlierGroup !== null && request.regroupedAt === null;
  const awaiting = request.awaitingSecondSample;
  const groupable = canGroup && (!over || ((historyHeld || awaiting) && request.unitsIssued > 0));
  const disagreeing = awaiting ? request.disagreeingSampleGroup : null;
  const confirmed = request.secondSampleRequired && request.regroupedAt !== null;
  return (
    <div className={styles.stack}>
      <div className={styles.row}>
        <BloodGroupBadge
          group={grouped ? request.patientBloodGroup : 'Unknown'}
          size="extra-large"
          note="blood bank grouping"
        />
        {grouped ? (
          <WhoWhen
            prefix={
              confirmed ? 'Second sample grouped by' : request.regroupedAt ? 'New sample grouped by' : 'Grouped by'
            }
            by={request.groupedByName}
            at={request.groupedAt}
          />
        ) : (
          <Text>Not grouped yet. Group the request sample before cross-matching.</Text>
        )}
      </div>
      {grouped && request.sampleDrawnAt && (
        <Caption1 className={styles.muted}>
          Sample drawn {formatDateTime(request.sampleDrawnAt)} by {request.sampleDrawnBy ?? 'an unrecorded collector'}
          {request.sampleReceivedAt ? ` · received ${formatDateTime(request.sampleReceivedAt)}` : ''}
        </Caption1>
      )}
      {grouped && request.sampleReplacedAt && (
        <Caption1 className={styles.muted}>
          A fresh sample: it replaced the sample{' '}
          {drawnText(request.previousSampleDrawnAt, request.previousSampleDrawnBy)}. Cross-matches recorded since count
          72 hours from the fresh sample’s draw.
        </Caption1>
      )}
      {disagreeing ? (
        <MessageBar intent="error" layout="multiline" icon={<ShieldErrorRegular />}>
          <MessageBarBody>
            <MessageBarTitle>The samples disagree: possible wrong blood in tube</MessageBarTitle>
            {disagreementText(request, disagreeing)} Nothing group-specific is cross-matched or issued until a fresh
            sample, drawn separately, groups the same as the first.
            {request.singleSampleOverrideBy
              ? ` The blood on one sample ${request.singleSampleOverrideBy} authorised no longer goes, and units already issued on it may be incompatible: check the patient.`
              : ''}{' '}
            Collect a fresh sample and investigate. In an emergency the doctor can still release O Rh(D)-negative red
            cells or AB plasma uncross-matched.
          </MessageBarBody>
        </MessageBar>
      ) : (
        awaiting && (
          <MessageBar intent="warning" layout="multiline" icon={<BeakerRegular />}>
            <MessageBarBody>
              <MessageBarTitle>A second sample is needed</MessageBarTitle>
              {request.patientName} has no blood group on record. Before group-specific red cells or plasma are
              cross-matched or issued, a second sample, drawn separately (at another time, its collector named on the
              tube), must group the same. Another blood bank officer groups it as a new sample.
              {request.singleSampleOverrideBy
                ? ''
                : ' In an emergency the doctor can release O Rh(D)-negative red cells or AB plasma uncross-matched, or authorise group-specific blood on this one sample.'}
            </MessageBarBody>
          </MessageBar>
        )
      )}
      {confirmed && (
        <Caption1>
          Group confirmed on two samples: the first drawn{' '}
          {request.firstSampleDrawnAt ? formatDateTime(request.firstSampleDrawnAt) : 'at an unrecorded time'} by{' '}
          {request.firstSampleDrawnBy ?? 'an unrecorded collector'}, the second{' '}
          {request.sampleDrawnAt ? formatDateTime(request.sampleDrawnAt) : 'at an unrecorded time'} by{' '}
          {request.sampleDrawnBy ?? 'an unrecorded collector'}.
          {request.disagreeingSampleGroup
            ? ` A sample grouped between them${request.disagreeingSampleRequestNumber ? ` on request ${request.disagreeingSampleRequestNumber}` : ''} came out ${groupLabel(request.disagreeingSampleGroup)}, ${drawnText(request.disagreeingSampleDrawnAt, request.disagreeingSampleDrawnBy)}: investigate it (possible wrong blood in tube).`
            : ''}
        </Caption1>
      )}
      {historyHeld && request.earlierGroup && (
        <MessageBar intent="error" layout="multiline" icon={<ShieldErrorRegular />}>
          <MessageBarBody>
            <MessageBarTitle>The group differs from the patient’s earlier requests</MessageBarTitle>
            This sample grouped {groupLabel(request.patientBloodGroup)}; earlier requests were grouped{' '}
            {groupLabel(request.earlierGroup)}. Nothing is cross-matched or issued until another blood bank officer
            groups a new sample. In an emergency the doctor can still release O Rh(D)-negative red cells
            uncross-matched.
          </MessageBarBody>
        </MessageBar>
      )}
      {request.regroupedAt && request.firstSampleGroup && !request.secondSampleRequired && (
        <Caption1 className={styles.muted}>
          The first sample grouped {groupLabel(request.firstSampleGroup)}
          {request.earlierGroup ? ` and earlier requests ${groupLabel(request.earlierGroup)}` : ''}; the new sample
          decides.
        </Caption1>
      )}
      <Caption1 className={styles.muted}>The group recorded at registration is never used for transfusion.</Caption1>
      {groupable && over && (
        <Caption1>
          Blood issued on this request may be at the bedside or already given, so another sample is still grouped.
        </Caption1>
      )}
      {groupable && (
        <div>
          {historyHeld ? (
            groupedByMe ? (
              <Text>You grouped the first sample: another blood bank officer groups the new one.</Text>
            ) : (
              <Button icon={<BeakerRegular />} appearance="primary" onClick={() => setOpen('new')}>
                Group a new sample
              </Button>
            )
          ) : awaiting ? (
            groupedByMe && request.separateVerifier ? (
              // The officer who grouped the first sample does not confirm it, but a second tube that groups otherwise is
              // recorded whoever groups it: possible wrong blood in tube is not left unsaid.
              <div className={styles.stack}>
                <Text>You grouped the first sample: another blood bank officer groups the second.</Text>
                <div>
                  <Button icon={<ShieldErrorRegular />} onClick={() => setOpen('new')}>
                    Record a sample that disagrees
                  </Button>
                </div>
              </div>
            ) : (
              <Button icon={<BeakerRegular />} appearance="primary" onClick={() => setOpen('new')}>
                {disagreeing ? 'Group a fresh sample' : 'Group the second sample'}
              </Button>
            )
          ) : (
            <Button
              icon={<BeakerRegular />}
              appearance={grouped ? 'secondary' : 'primary'}
              onClick={() => setOpen('second')}
            >
              {grouped ? 'Group another sample' : 'Record the patient’s group'}
            </Button>
          )}
        </div>
      )}
      {open && <GroupDialog request={request} newSample={open === 'new'} onClose={() => setOpen(null)} />}
    </div>
  );
}

function GroupDialog({
  request,
  newSample,
  onClose,
}: {
  request: BloodRequestDetail;
  newSample: boolean;
  onClose: () => void;
}) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const userId = useSession((s) => s.user?.id);
  // Another sample of a request already grouped (not a new or second one): drawn later and grouping the same, it becomes
  // the request's sample, and cross-matches recorded after it count 72 hours from its draw.
  const replacing = !newSample && isKnownGroup(request.patientBloodGroup) && request.groupedAt !== null;
  const second = newSample && request.awaitingSecondSample;
  // A later sample disagreed with the first: the sample grouped now decides, and must group the same as the first.
  const fresh = second && request.disagreeingSampleGroup !== null;
  // The officer who grouped the first sample records a second only when it groups otherwise.
  const ownFirst =
    second && request.separateVerifier && request.groupedByUserId !== null && request.groupedByUserId === userId;
  const [group, setGroup] = useState<BloodGroup | ''>('');
  const [drawnAt, setDrawnAt] = useState('');
  const [drawnBy, setDrawnBy] = useState('');
  // The dialog reads the clock once when it opens: a draw time is checked against then.
  const [openedAt] = useState(() => Date.now());
  const drawnIso = fromIstInput(drawnAt);
  const strictProblem = drawnAt
    ? sampleDrawProblem(
        drawnIso,
        openedAt,
        newSample ? request.sampleDrawnAt : null,
        fresh ? request.disagreeingSampleDrawnAt : null,
      )
    : null;
  // A sample that groups differently from the first of a request waiting for its second is recorded as a disagreement
  // (possible wrong blood in tube) before the server checks its draw time, so the same draw minute only warns: the screen
  // must let the officer record it.
  const disagrees = second && group !== '' && group !== request.patientBloodGroup;
  // The request's own sample again, or an older tube, replaces nothing (a sample that groups otherwise goes to the server,
  // which refuses it as possible wrong blood in tube and keeps a trace).
  const replacingProblem =
    replacing && drawnIso && group === request.patientBloodGroup
      ? freshSampleProblem(drawnIso, request.sampleDrawnAt)
      : null;
  const drawProblem =
    (disagrees && drawnAt ? sampleDrawProblem(drawnIso, openedAt) : strictProblem) ?? replacingProblem;
  const drawWarning = disagrees && !drawProblem ? strictProblem : null;
  const record = useMutation({
    mutationFn: () =>
      bloodApi.groupPatient(
        request.id,
        group || 'Unknown',
        { drawnAt: drawnIso ?? '', drawnBy: drawnBy.trim() },
        newSample,
      ),
    onSuccess: () => {
      notify.success(
        fresh
          ? 'Fresh sample grouped'
          : second
            ? 'Second sample grouped'
            : newSample
              ? 'New sample grouped'
              : replacing
                ? 'Fresh sample grouped: it is now the request’s sample'
                : 'Patient grouped',
      );
      void queryClient.invalidateQueries({ queryKey: bloodKeys.request(request.id) });
      void queryClient.invalidateQueries({ queryKey: bloodKeys.compatible(request.id) });
      onClose();
    },
    // A disagreement with the first sample of a request waiting for its second is refused and holds the request: the
    // screen shows the hold.
    onError: (error) => {
      if (isApiError(error) && error.code === 'bloodbank.grouping_discrepancy') {
        void queryClient.invalidateQueries({ queryKey: bloodKeys.request(request.id) });
        void queryClient.invalidateQueries({ queryKey: bloodKeys.compatible(request.id) });
      }
    },
  });
  const discrepancy = isApiError(record.error) && record.error.code === 'bloodbank.grouping_discrepancy';
  return (
    <Dialog open onOpenChange={(_, d) => !d.open && onClose()}>
      <DialogSurface style={{ maxWidth: 520 }}>
        <DialogBody>
          <DialogTitle>
            {ownFirst
              ? 'Record a sample that disagrees'
              : fresh
                ? 'Group a fresh sample'
                : second
                  ? 'Group the second sample'
                  : newSample
                    ? 'Group a new sample'
                    : replacing
                      ? 'Group another sample'
                      : 'Group the patient’s sample'}
            <Caption1 block className={styles.muted}>
              {request.patientName} · {request.uhid} · {request.requestNumber}
            </Caption1>
          </DialogTitle>
          <DialogContent className={styles.stack}>
            <Field
              label={
                fresh
                  ? 'ABO and Rh(D) group of the fresh sample'
                  : second
                    ? 'ABO and Rh(D) group of the second sample'
                    : newSample
                      ? 'ABO and Rh(D) group of the new sample'
                      : replacing
                        ? 'ABO and Rh(D) group of the fresh sample'
                        : 'ABO and Rh(D) group of this sample'
              }
              required
            >
              <Select value={group} onChange={(_, d) => setGroup(d.value as BloodGroup | '')} autoFocus>
                <option value="">Choose the group</option>
                {KNOWN_GROUPS.map((g) => (
                  <option key={g} value={g}>
                    {groupLabel(g)}
                  </option>
                ))}
              </Select>
            </Field>
            <Field
              label="Drawn at"
              required
              hint="When the sample was taken from the patient, as the tube or the form says, not when it reached the blood bank."
              validationMessage={
                drawProblem ??
                (drawWarning
                  ? `${drawWarning} This sample groups differently from the first, so it is recorded all the same: possible wrong blood in tube.`
                  : undefined)
              }
              validationState={drawProblem ? 'error' : drawWarning ? 'warning' : 'none'}
            >
              <Input type="datetime-local" value={drawnAt} onChange={(_, d) => setDrawnAt(d.value)} />
            </Field>
            <Field label="Drawn by" required hint="The collector named on the tube or the form.">
              <Input value={drawnBy} onChange={(_, d) => setDrawnBy(d.value)} maxLength={200} />
            </Field>
            {ownFirst && (
              <MessageBar intent="info" layout="multiline">
                <MessageBarBody>
                  <MessageBarTitle>
                    You grouped the first sample ({groupLabel(request.patientBloodGroup)})
                  </MessageBarTitle>
                  A second sample that groups the same is grouped by another blood bank officer to confirm the group;
                  one that groups otherwise is recorded whoever groups it, and holds the request as possible wrong blood
                  in tube.
                </MessageBarBody>
              </MessageBar>
            )}
            <Caption1 className={styles.muted}>
              {fresh
                ? `Two samples disagreed: the first grouped ${groupLabel(request.patientBloodGroup)} (${drawnText(request.sampleDrawnAt, request.sampleDrawnBy)}), ${request.disagreeingSampleRequestNumber ? `one grouped on request ${request.disagreeingSampleRequestNumber}` : 'a later one'} ${groupLabel(request.disagreeingSampleGroup ?? 'Unknown')} (${drawnText(request.disagreeingSampleDrawnAt, request.disagreeingSampleDrawnBy)}). Group a fresh sample, drawn separately, not either tube again. It must group the same as the first; one that does not is refused.`
                : second
                  ? `The patient has no blood group on record. Group a second sample, drawn separately from the first (drawn ${request.sampleDrawnAt ? formatDateTime(request.sampleDrawnAt) : 'at an unrecorded time'} by ${request.sampleDrawnBy ?? 'an unrecorded collector'}), not the first tube again. It must group the same as the first; one that does not is refused as possible wrong blood in tube.`
                  : newSample
                    ? 'Group a sample freshly collected from the patient, not the first one. Its group replaces the first sample’s; one that matches neither the first sample nor the earlier requests is refused.'
                    : replacing
                      ? `A cross-match stands ${CROSSMATCH_VALIDITY_HOURS} hours from when the sample was drawn. A sample drawn after the request’s sample (${drawnText(request.sampleDrawnAt, request.sampleDrawnBy)}) that groups the same becomes the request’s sample, and cross-matches recorded after it count from its draw: take one when the sample is too old to cross-match on. The same tube grouped again changes nothing. One that groups otherwise is refused: it may be the wrong blood in the tube.`
                      : 'A result that disagrees with an earlier grouping of this request is refused: it may be the wrong blood in the tube. Collect a fresh sample and investigate. One that disagrees with the patient’s earlier requests holds the request until another officer groups a new sample, and a patient with no group on record waits for a second sample.'}
            </Caption1>
            {discrepancy ? (
              <MessageBar intent="error" layout="multiline" politeness="assertive" icon={<ShieldErrorRegular />}>
                <MessageBarBody>
                  <MessageBarTitle>Grouping does not match — possible wrong blood in tube</MessageBarTitle>
                  {isApiError(record.error) ? record.error.userMessage : ''} Do not cross-match or issue until this is
                  resolved.
                </MessageBarBody>
              </MessageBar>
            ) : (
              <ActionError error={record.error} />
            )}
          </DialogContent>
          <DialogActions>
            <Button onClick={onClose} disabled={record.isPending}>
              Cancel
            </Button>
            <Button
              appearance="primary"
              disabled={!group || !drawnIso || !drawnBy.trim() || drawProblem !== null || record.isPending}
              icon={record.isPending ? <Spinner size="tiny" aria-hidden /> : undefined}
              onClick={() => record.mutate()}
            >
              Save group
            </Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}

export function CompatibilityHint({ request }: { request: BloodRequestDetail }) {
  return (
    <MessageBar intent="info" layout="multiline">
      <MessageBarBody>
        <MessageBarTitle>Compatible groups</MessageBarTitle>
        {compatibilityText(request.componentType, request.patientBloodGroup)}
      </MessageBarBody>
    </MessageBar>
  );
}

// ---------------------------------------------------------------- compatible units and cross-matching

/** Units the server offers: compatible, in date, first-expiry-first-out; a compatible cross-match reserves one. */
export function CompatibleUnitsPanel({ request, now }: { request: BloodRequestDetail; now: number }) {
  const styles = useStyles();
  const grouped = isKnownGroup(request.patientBloodGroup);
  const units = useQuery({ ...bloodQueries.compatibleUnits(request.id), enabled: grouped && !request.groupingHeld });
  const [crossMatching, setCrossMatching] = useState<CompatibleUnitDto | null>(null);
  if (!grouped) {
    return <Text className={styles.muted}>Compatible units appear once the patient’s sample is grouped.</Text>;
  }
  if (request.groupingHeld) {
    return (
      <Text className={styles.muted}>
        {request.awaitingSecondSample && request.disagreeingSampleGroup
          ? 'Compatible units appear once a fresh sample, drawn separately, groups the same as the first: two samples of this patient disagree.'
          : request.awaitingSecondSample
            ? 'Compatible units appear once a second, separately drawn sample confirms the group, or the doctor authorises group-specific blood on this one sample.'
            : 'Compatible units appear once another officer has grouped a new sample: this grouping differs from the patient’s earlier requests.'}
      </Text>
    );
  }
  return (
    <>
      <DataTable
        ariaLabel="Compatible units"
        rows={units.data}
        loading={units.isLoading}
        error={units.error}
        onRetry={() => void units.refetch()}
        getRowId={(u) => u.id}
        size="small"
        columns={[
          { key: 'number', header: 'Unit', render: (u) => <Text className={styles.mono}>{u.unitNumber}</Text> },
          { key: 'group', header: 'Group', width: 110, render: (u) => groupLabel(u.bloodGroup) },
          { key: 'volume', header: 'Volume', width: 90, align: 'end', render: (u) => `${u.volumeMl} ml` },
          {
            key: 'expiry',
            header: 'Expiry (use first)',
            render: (u) => <ExpiryText expiresAt={u.expiresAt} now={now} />,
          },
          {
            key: 'state',
            header: 'For this request',
            render: (u) =>
              u.reservedForThisRequest ? (
                <Badge appearance="tint" color="brand">
                  Reserved
                </Badge>
              ) : (
                '—'
              ),
          },
        ]}
        rowActions={(u) => (
          <Button size="small" onClick={() => setCrossMatching(u)}>
            {u.reservedForThisRequest ? 'Cross-match again' : 'Record cross-match'}
          </Button>
        )}
        emptyTitle={`No compatible ${componentLabel[request.componentType].toLowerCase()} in stock`}
        emptyDescription="Check units in quarantine awaiting results, arrange replacement donors, or contact another blood bank."
      />
      {crossMatching && (
        <CrossMatchDialog request={request} unit={crossMatching} onClose={() => setCrossMatching(null)} />
      )}
    </>
  );
}

function CrossMatchDialog({
  request,
  unit,
  onClose,
}: {
  request: BloodRequestDetail;
  unit: CompatibleUnitDto;
  onClose: () => void;
}) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  // The dialog reads the clock once when it opens: whether the sample is too old is judged as of then.
  const [openedAt] = useState(() => Date.now());
  const drawnAt = request.crossMatchDrawnAt;
  const tooOld = sampleTooOldToCrossMatch(drawnAt, openedAt);
  const [method, setMethod] = useState<CrossmatchMethod>('AntiHumanGlobulin');
  const [result, setResult] = useState<CrossmatchResult | ''>('');
  const [remarks, setRemarks] = useState('');
  const save = useMutation({
    mutationFn: () =>
      bloodApi.crossMatch(request.id, unit.id, method, result || 'Incompatible', remarks.trim() || null),
    onSuccess: (dto) => {
      notify.success(
        dto.result === 'Compatible'
          ? `Unit ${dto.unitNumber} compatible and reserved`
          : `Unit ${dto.unitNumber} incompatible`,
      );
      void queryClient.invalidateQueries({ queryKey: bloodKeys.request(request.id) });
      void queryClient.invalidateQueries({ queryKey: bloodKeys.compatible(request.id) });
      void queryClient.invalidateQueries({ queryKey: bloodKeys.inventory });
      onClose();
    },
  });
  const guard = useUnsavedChanges({
    dirty: useValuesChanged({ method, result, remarks }),
    busy: save.isPending,
    onClose,
  });

  return (
    <Dialog open onOpenChange={guard.onOpenChange}>
      <DialogSurface style={{ maxWidth: 560 }}>
        <DialogBody>
          <DialogTitle>
            Cross-match unit {unit.unitNumber}
            <Caption1 block className={styles.muted}>
              {groupLabel(unit.bloodGroup)} {componentShort[request.componentType]} for {request.patientName} (
              {groupLabel(request.patientBloodGroup)})
            </Caption1>
          </DialogTitle>
          <DialogContent className={styles.stack}>
            <Field label="Method">
              <Select value={method} onChange={(_, d) => setMethod(d.value as CrossmatchMethod)}>
                {CROSSMATCH_METHODS.map((m) => (
                  <option key={m} value={m}>
                    {crossmatchMethodLabel[m]}
                  </option>
                ))}
              </Select>
            </Field>
            <Field label="Result" required>
              <RadioGroup
                layout="horizontal"
                value={result}
                onChange={(_, d) => setResult(d.value as CrossmatchResult)}
              >
                <Radio value="Compatible" label="Compatible" />
                <Radio value="Incompatible" label="Incompatible" />
              </RadioGroup>
            </Field>
            <Field label="Remarks">
              <Textarea value={remarks} onChange={(_, d) => setRemarks(d.value)} rows={2} maxLength={500} />
            </Field>
            {tooOld && drawnAt ? (
              <MessageBar intent="warning" layout="multiline">
                <MessageBarBody>
                  <MessageBarTitle>The sample is too old for a compatible result</MessageBarTitle>
                  It was drawn {formatDateTime(drawnAt)}, more than {CROSSMATCH_VALIDITY_HOURS} hours ago: a compatible
                  cross-match is refused. Draw a fresh sample from the patient and group it on this request (Group
                  another sample), then cross-match on it.
                </MessageBarBody>
              </MessageBar>
            ) : (
              <Caption1 className={styles.muted}>
                A compatible result reserves the unit for this patient. It stands {CROSSMATCH_VALIDITY_HOURS} hours from
                when the sample was drawn
                {drawnAt
                  ? ` (${formatDateTime(drawnAt)}), until ${formatDateTime(new Date(Date.parse(drawnAt) + CROSSMATCH_VALIDITY_HOURS * 3_600_000).toISOString())}`
                  : ''}
                .
              </Caption1>
            )}
            <ActionError error={save.error} />
          </DialogContent>
          <DialogActions>
            <Button onClick={guard.requestClose} disabled={save.isPending}>
              Cancel
            </Button>
            <Button
              appearance="primary"
              disabled={!result || save.isPending}
              icon={save.isPending ? <Spinner size="tiny" aria-hidden /> : undefined}
              onClick={() => save.mutate()}
            >
              Save cross-match
            </Button>
          </DialogActions>
        </DialogBody>
        {guard.dialogs}
      </DialogSurface>
    </Dialog>
  );
}

export function CrossMatchesTable({ crossMatches, now }: { crossMatches: CrossMatchDto[]; now: number }) {
  const styles = useStyles();
  return (
    <DataTable
      ariaLabel="Cross-matches"
      rows={crossMatches}
      getRowId={(c) => c.id}
      size="small"
      columns={[
        { key: 'unit', header: 'Unit', render: (c) => <Text className={styles.mono}>{c.unitNumber}</Text> },
        {
          key: 'result',
          header: 'Result',
          render: (c) => <StatusBadge status={c.result} tone={c.result === 'Compatible' ? 'success' : 'danger'} />,
        },
        { key: 'method', header: 'Method', priority: 'low', render: (c) => crossmatchMethodLabel[c.method] },
        {
          key: 'when',
          header: 'Cross-matched by',
          render: (c) => `${c.performedByName ?? 'unknown user'} · ${formatDateTime(c.performedAt)}`,
        },
        {
          key: 'validity',
          header: 'Valid for issue',
          render: (c) => {
            if (c.result !== 'Compatible') {
              return '—';
            }
            const validity = crossmatchValidity(c, now);
            const drawn = c.sampleDrawnAt ? ` · sample drawn ${formatDateTime(c.sampleDrawnAt)}` : '';
            return validity.valid ? (
              <span>
                <span className={styles.valid}>
                  Until {formatDateTime(validity.expiresAt)} ({validity.hoursLeft} h left)
                </span>
                <Caption1 block className={styles.muted}>
                  {CROSSMATCH_VALIDITY_HOURS} h from the draw{drawn}
                </Caption1>
              </span>
            ) : (
              <span>
                <span className={styles.invalid}>Expired {formatDateTime(c.validUntil)}: repeat before issue</span>
                <Caption1 block className={styles.muted}>
                  More than {CROSSMATCH_VALIDITY_HOURS} h since the sample was drawn{drawn}. Group a fresh sample, then
                  cross-match on it.
                </Caption1>
              </span>
            );
          },
        },
        { key: 'bill', header: 'Billing', priority: 'low', render: (c) => <ChargeBadge status={c.chargeStatus} /> },
      ]}
      emptyTitle="No cross-matches yet"
    />
  );
}

// ---------------------------------------------------------------- emergency release

/**
 * Release of uncross-matched blood for life-threatening bleeding, authorised by the treating doctor from their own
 * sign-in (never a name the blood bank types): only group O Rh(D)-negative packed red cells, or AB plasma if the patient
 * is not grouped yet. The doctor's account and practitioner record are recorded and audited.
 */
export function EmergencyReleasePanel({
  request,
  canAuthorise,
}: {
  request: BloodRequestDetail;
  canAuthorise: boolean;
}) {
  const styles = useStyles();
  const [open, setOpen] = useState(false);
  if (request.urgency !== 'Emergency' || !isRequestOpen(request.status)) {
    return null;
  }
  if (request.emergencyReleaseAuthorisedBy) {
    return (
      <MessageBar intent="error" layout="multiline" icon={<WarningRegular />}>
        <MessageBarBody>
          <MessageBarTitle>
            Uncross-matched release authorised by {request.emergencyReleaseAuthorisedBy}
            {request.emergencyReleaseAt ? ` · ${formatDateTime(request.emergencyReleaseAt)}` : ''}
          </MessageBarTitle>
          {request.emergencyReleaseReason} Uncross-matched issue is limited to O Rh(D)-negative packed red cells, or AB
          plasma while the patient is ungrouped. Group and cross-match as soon as the sample arrives.
        </MessageBarBody>
      </MessageBar>
    );
  }
  return (
    <div className={styles.emergency}>
      <Text weight="semibold">
        <WarningRegular /> Life-threatening bleeding and no time to cross-match?
      </Text>
      <Text>
        The treating doctor can authorise release of uncross-matched blood from their own sign-in: only group O
        Rh(D)-negative packed red cells, or AB plasma if the patient is not grouped yet. The blood bank issues it only
        once the doctor has.
      </Text>
      {canAuthorise ? (
        <div>
          <Button
            appearance="primary"
            icon={<WarningRegular />}
            style={{ backgroundColor: tokens.colorPaletteRedBackground3 }}
            onClick={() => setOpen(true)}
          >
            Authorise uncrossmatched release
          </Button>
        </div>
      ) : (
        <Caption1>Ask the treating doctor to authorise it on this request, signed in as themselves.</Caption1>
      )}
      {open && <EmergencyReleaseDialog request={request} onClose={() => setOpen(false)} />}
    </div>
  );
}

function EmergencyReleaseDialog({ request, onClose }: { request: BloodRequestDetail; onClose: () => void }) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const doctor = useSession((s) => s.user?.displayName);
  const [reason, setReason] = useState('');
  const [confirmed, setConfirmed] = useState(false);
  const authorise = useMutation({
    mutationFn: () => bloodApi.emergencyRelease(request.id, reason.trim()),
    onSuccess: () => {
      notify.warning(
        'Uncross-matched release authorised',
        'The blood bank issues only O Rh(D)-negative red cells or AB plasma until the patient is cross-matched.',
      );
      void queryClient.invalidateQueries({ queryKey: bloodKeys.request(request.id) });
      onClose();
    },
  });
  const valid = reason.trim().length >= 10 && confirmed;
  const guard = useUnsavedChanges({
    dirty: useValuesChanged({ reason, confirmed }),
    busy: authorise.isPending,
    onClose,
  });

  return (
    <Dialog open onOpenChange={guard.onOpenChange} modalType="alert">
      <DialogSurface style={{ maxWidth: 600 }}>
        <DialogBody>
          <DialogTitle>Authorise uncross-matched blood</DialogTitle>
          <DialogContent className={styles.stack}>
            <MessageBar intent="error" layout="multiline" icon={<WarningRegular />}>
              <MessageBarBody>
                <MessageBarTitle>Risk of a fatal transfusion reaction</MessageBarTitle>
                Uncross-matched blood is given only when waiting for a cross-match would endanger life. Only O
                Rh(D)-negative packed red cells (or AB plasma for an ungrouped patient) can be issued this way. Send the
                patient’s sample for grouping and cross-matching at once.
              </MessageBarBody>
            </MessageBar>
            <Text>
              Patient: <Text weight="semibold">{request.patientName}</Text> ({request.uhid}) · request{' '}
              {request.requestNumber}
            </Text>
            <Field
              label="Clinical reason"
              required
              hint="At least 10 characters, e.g. haemorrhagic shock after trauma, BP 70/40."
            >
              <Textarea value={reason} onChange={(_, d) => setReason(d.value)} rows={3} maxLength={500} autoFocus />
            </Field>
            <Checkbox
              checked={confirmed}
              onChange={(_, d) => setConfirmed(d.checked === true)}
              label={`I, ${doctor ?? 'the signed-in doctor'}, am treating this patient and authorise release of uncross-matched blood for this life-threatening situation.`}
            />
            <ActionError error={authorise.error} />
          </DialogContent>
          <DialogActions>
            <Button onClick={guard.requestClose} disabled={authorise.isPending}>
              Cancel
            </Button>
            <Button
              appearance="primary"
              disabled={!valid || authorise.isPending}
              icon={authorise.isPending ? <Spinner size="tiny" aria-hidden /> : <WarningRegular />}
              style={{ backgroundColor: tokens.colorPaletteRedBackground3 }}
              onClick={() => authorise.mutate()}
            >
              Authorise release
            </Button>
          </DialogActions>
        </DialogBody>
        {guard.dialogs}
      </DialogSurface>
    </Dialog>
  );
}

// ---------------------------------------------------------------- group-specific blood on one sample

/**
 * The emergency override of the two-sample rule: the treating doctor authorises group-specific blood on the one sample a
 * patient with no group on record was grouped on, from their own sign-in, with the clinical reason (at least 10
 * characters), on an emergency request only (for others the blood bank groups the second sample first). It is audited at
 * Critical, and the second sample is still grouped when it comes. Shown once authorised; offered only to the doctor. Once
 * a sample disagrees with the one the request rests on (a later sample of its own, or one grouped on another request of
 * the patient), it neither stands nor is offered: the grouping card says why.
 */
export function SingleSampleOverridePanel({
  request,
  canAuthorise,
}: {
  request: BloodRequestDetail;
  canAuthorise: boolean;
}) {
  const styles = useStyles();
  const [open, setOpen] = useState(false);
  if (!request.awaitingSecondSample || request.disagreeingSampleGroup !== null || !isRequestOpen(request.status)) {
    return null;
  }
  if (request.singleSampleOverrideBy) {
    return (
      <MessageBar intent="error" layout="multiline" icon={<WarningRegular />}>
        <MessageBarBody>
          <MessageBarTitle>
            Group-specific blood on one sample authorised by {request.singleSampleOverrideBy}
            {request.singleSampleOverrideAt ? ` · ${formatDateTime(request.singleSampleOverrideAt)}` : ''}
          </MessageBarTitle>
          {request.singleSampleOverrideReason} The patient’s group rests on one sample: group the second sample as soon
          as it arrives.
        </MessageBarBody>
      </MessageBar>
    );
  }
  if (!canAuthorise || request.urgency !== 'Emergency') {
    return null;
  }
  return (
    <div className={styles.emergency}>
      <Text weight="semibold">
        <WarningRegular /> Blood needed before the second sample?
      </Text>
      <Text>
        This patient’s group rests on one sample. If that tube held another patient’s blood, group-specific blood
        cross-matched on it can still be ABO-incompatible. In this emergency the treating doctor can authorise it on
        this one sample from their own sign-in, with the clinical reason; the emergency release (O Rh(D)-negative red
        cells, AB plasma) needs no group.
      </Text>
      <div>
        <Button
          appearance="primary"
          icon={<WarningRegular />}
          style={{ backgroundColor: tokens.colorPaletteRedBackground3 }}
          onClick={() => setOpen(true)}
        >
          Authorise blood on one sample
        </Button>
      </div>
      {open && <SingleSampleOverrideDialog request={request} onClose={() => setOpen(false)} />}
    </div>
  );
}

function SingleSampleOverrideDialog({ request, onClose }: { request: BloodRequestDetail; onClose: () => void }) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const doctor = useSession((s) => s.user?.displayName);
  const [reason, setReason] = useState('');
  const [confirmed, setConfirmed] = useState(false);
  const authorise = useMutation({
    mutationFn: () => bloodApi.singleSampleOverride(request.id, reason.trim()),
    onSuccess: () => {
      notify.warning(
        'Blood on one sample authorised',
        'The blood bank may cross-match and issue group-specific blood. The second sample is still grouped when it comes.',
      );
      void queryClient.invalidateQueries({ queryKey: bloodKeys.request(request.id) });
      void queryClient.invalidateQueries({ queryKey: bloodKeys.compatible(request.id) });
      onClose();
    },
  });
  const valid = reason.trim().length >= 10 && confirmed;
  const guard = useUnsavedChanges({
    dirty: useValuesChanged({ reason, confirmed }),
    busy: authorise.isPending,
    onClose,
  });

  return (
    <Dialog open onOpenChange={guard.onOpenChange} modalType="alert">
      <DialogSurface style={{ maxWidth: 600 }}>
        <DialogBody>
          <DialogTitle>Authorise blood on one sample</DialogTitle>
          <DialogContent className={styles.stack}>
            <MessageBar intent="error" layout="multiline" icon={<WarningRegular />}>
              <MessageBarBody>
                <MessageBarTitle>The patient’s group is not confirmed</MessageBarTitle>
                {request.patientName} has no blood group on record, and this request’s one sample grouped{' '}
                {groupLabel(request.patientBloodGroup)}. Authorise group-specific blood on it only when waiting for the
                second sample would endanger life, and send the second sample at once.
              </MessageBarBody>
            </MessageBar>
            <Text>
              Patient: <Text weight="semibold">{request.patientName}</Text> ({request.uhid}) · request{' '}
              {request.requestNumber}
            </Text>
            <Field
              label="Clinical reason"
              required
              hint="At least 10 characters, e.g. ongoing haemorrhage, O-negative stock used up."
            >
              <Textarea value={reason} onChange={(_, d) => setReason(d.value)} rows={3} maxLength={500} autoFocus />
            </Field>
            <Checkbox
              checked={confirmed}
              onChange={(_, d) => setConfirmed(d.checked === true)}
              label={`I, ${doctor ?? 'the signed-in doctor'}, am treating this patient and authorise group-specific blood on one sample’s grouping.`}
            />
            <ActionError error={authorise.error} />
          </DialogContent>
          <DialogActions>
            <Button onClick={guard.requestClose} disabled={authorise.isPending}>
              Cancel
            </Button>
            <Button
              appearance="primary"
              disabled={!valid || authorise.isPending}
              icon={authorise.isPending ? <Spinner size="tiny" aria-hidden /> : <WarningRegular />}
              style={{ backgroundColor: tokens.colorPaletteRedBackground3 }}
              onClick={() => authorise.mutate()}
            >
              Authorise
            </Button>
          </DialogActions>
        </DialogBody>
        {guard.dialogs}
      </DialogSurface>
    </Dialog>
  );
}

// ---------------------------------------------------------------- issue

/**
 * The counter check: scan the unit, see every safety check the server will apply (a cross-match standing 72 hours from
 * when the sample was drawn, as the server reckons it, or a valid emergency release; ABO/Rh, expiry, screening, a hold
 * after a reaction to another unit of its donation, reservation), name the person collecting it, and issue.
 */
export function IssuePanel({ request, now }: { request: BloodRequestDetail; now: number }) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const letterhead = useLetterhead();
  const userId = useSession((s) => s.user?.id);
  const [term, setTerm] = useState('');
  const [number, setNumber] = useState('');
  const [collector, setCollector] = useState('');
  const [confirmEmergency, setConfirmEmergency] = useState(false);
  const unit = useQuery(bloodQueries.unitByNumber(number));
  const u = unit.data && unit.data.unitNumber === number ? unit.data : null;

  const issuedIds = new Set(request.issues.filter((i) => !i.returnedAt).map((i) => i.componentId));
  const ready = request.crossMatches.filter((c) => crossmatchValidity(c, now).valid && !issuedIds.has(c.componentId));
  const latestCrossMatch = u
    ? request.crossMatches
        .filter((c) => c.componentId === u.id)
        .sort((a, b) => Date.parse(b.performedAt) - Date.parse(a.performedAt))[0]
    : undefined;
  const validCrossMatch =
    !request.groupingHeld && latestCrossMatch && crossmatchValidity(latestCrossMatch, now).valid
      ? latestCrossMatch
      : undefined;
  const check = u
    ? u.componentType !== request.componentType
      ? {
          allowed: false,
          emergency: false,
          reasons: [
            `This is ${componentLabel[u.componentType].toLowerCase()}; the request is for ${componentLabel[request.componentType].toLowerCase()}.`,
          ],
        }
      : issueCheck({
          component: u.componentType,
          unitGroup: u.bloodGroup,
          patientGroup: request.groupingHeld ? 'Unknown' : request.patientBloodGroup,
          hasValidCompatibleCrossmatch: Boolean(validCrossMatch),
          emergencyReleaseAuthorised: Boolean(request.emergencyReleaseAuthorisedBy),
          unitStatus: u.status,
          unitExpired: u.isExpired || Date.parse(u.expiresAt) <= now,
          ttiCleared: ttiState(u.tti).cleared,
          reservedForOtherRequest: u.status === 'Reserved' && u.reservedForRequestId !== request.id,
          onHold: u.isOnHold,
          groupingHeld: request.groupingHeld,
          awaitingSecondSample: request.awaitingSecondSample,
          samplesDisagree: request.awaitingSecondSample && request.disagreeingSampleGroup !== null,
        })
    : null;
  // Grouping, cross-match and issue are not all one person: refused where the facility has a second officer, and
  // otherwise issued and listed for the medical officer's review.
  const ownChecks =
    check?.allowed && u
      ? ownChecksReason({
          userId,
          groupedByUserId: request.groupedByUserId,
          crossMatchedByUserId: validCrossMatch?.performedByUserId ?? null,
          crossMatched: Boolean(validCrossMatch),
          emergency: check.emergency,
          releaseAuthorisedByUserId: request.emergencyReleaseByUserId,
        })
      : null;
  const refusedOwnChecks = ownChecks !== null && request.separateVerifier;

  const issue = useMutation({
    mutationFn: () => bloodApi.issue(request.id, u?.id ?? '', collector.trim()),
    onSuccess: (dto) => {
      setConfirmEmergency(false);
      notify.success(
        `Unit ${dto.unitNumber} issued${dto.isEmergencyRelease ? ' under emergency release' : ''}`,
        'Printing the issue slip.',
      );
      void queryClient.invalidateQueries({ queryKey: bloodKeys.all });
      const refreshed = queryClient.getQueryData<BloodRequestDetail>(bloodKeys.request(request.id)) ?? request;
      void printIssueSlip(
        letterhead,
        refreshed,
        dto,
        validCrossMatch ?? null,
        u ? { expiresAt: u.expiresAt, volumeMl: u.volumeMl, componentType: u.componentType } : null,
      ).catch((error: unknown) => notify.error(error, 'Printing the issue slip failed'));
      setTerm('');
      setNumber('');
      setCollector('');
    },
    onError: () => setConfirmEmergency(false),
  });

  const scan = (value: string) => {
    setTerm(value);
    setNumber(value.trim().toUpperCase());
  };
  const onKeyDown = (event: KeyboardEvent) => {
    if (event.key === 'Enter') {
      event.preventDefault();
      scan(term);
    }
  };
  const submit = () => (check?.emergency ? setConfirmEmergency(true) : issue.mutate());
  const notFound = isApiError(unit.error) && unit.error.status === 404;

  // Leaving the screen or closing the window with unsaved changes asks first (SRS UX-08).
  useLeaveGuard({ dirty: number.trim() !== '' || collector.trim() !== '', busy: issue.isPending });

  return (
    <div className={styles.stack}>
      {ready.length > 0 && (
        <div>
          <Caption1 className={styles.muted}>Cross-matched and ready:</Caption1>
          <div className={styles.picks}>
            {ready.map((c) => (
              <Button key={c.id} size="small" onClick={() => scan(c.unitNumber)}>
                {c.unitNumber}
              </Button>
            ))}
          </div>
        </div>
      )}
      <Field
        label="Scan the unit label"
        hint="Always scan the bag in hand: the check runs on the unit you are about to hand over."
      >
        <SearchBox
          value={term}
          onChange={(_, d) => setTerm(d.value)}
          onKeyDown={onKeyDown}
          contentBefore={<BarcodeScannerRegular />}
          placeholder="Unit number"
          aria-label="Unit number to issue"
        />
      </Field>
      {unit.isFetching && <Spinner size="tiny" label="Checking the unit…" labelPosition="after" />}
      {notFound && <Text className={styles.invalid}>No unit with the number {number}. Check the label.</Text>}
      {u && (
        <div className={styles.unit}>
          <div className={styles.row}>
            <BloodGroupBadge group={u.bloodGroup} />
            <Text weight="semibold" className={styles.mono}>
              {u.unitNumber}
            </Text>
            <Text>
              {componentLabel[u.componentType]} · {u.volumeMl} ml
            </Text>
            <UnitStatusBadge status={u.status} />
            <TtiBadge tti={u.tti} />
          </div>
          <OnHoldBadge unit={u} />
          <Caption1>
            Expiry: <ExpiryText expiresAt={u.expiresAt} now={now} />
            {validCrossMatch
              ? ` · cross-matched compatible ${formatDateTime(validCrossMatch.performedAt)}, valid until ${formatDateTime(validCrossMatch.validUntil)}`
              : ' · no valid cross-match'}
          </Caption1>
          {check && !check.allowed && (
            <MessageBar intent="error" layout="multiline" politeness="assertive">
              <MessageBarBody>
                <MessageBarTitle>Do not issue this unit</MessageBarTitle>
                <ul style={{ margin: 0, paddingLeft: 18 }}>
                  {check.reasons.map((reason) => (
                    <li key={reason}>{reason}</li>
                  ))}
                </ul>
              </MessageBarBody>
            </MessageBar>
          )}
          {refusedOwnChecks && (
            <MessageBar intent="error" layout="multiline" politeness="assertive">
              <MessageBarBody>
                <MessageBarTitle>Another blood bank officer issues this unit</MessageBarTitle>
                {ownChecks}
              </MessageBarBody>
            </MessageBar>
          )}
          {ownChecks !== null && !request.separateVerifier && (
            <MessageBar intent="warning" layout="multiline">
              <MessageBarBody>
                <MessageBarTitle>Issued on your checks alone</MessageBarTitle>
                {ownChecks} This facility has no second officer on duty, so you may issue it: it is listed for the
                medical officer’s review.
              </MessageBarBody>
            </MessageBar>
          )}
          {check?.allowed && !refusedOwnChecks && check.emergency && (
            <MessageBar intent="warning" layout="multiline">
              <MessageBarBody>
                <MessageBarTitle>Uncross-matched — emergency release</MessageBarTitle>
                Allowed under the release authorised by {request.emergencyReleaseAuthorisedBy}. The slip is marked NOT
                CROSS-MATCHED.
              </MessageBarBody>
            </MessageBar>
          )}
          {check?.allowed && !refusedOwnChecks && !check.emergency && request.awaitingSecondSample && (
            <MessageBar intent="warning" layout="multiline">
              <MessageBarBody>
                <MessageBarTitle>Group-specific blood on one sample</MessageBarTitle>
                Allowed on the override {request.singleSampleOverrideBy} authorised: the patient’s group rests on one
                sample until the second is grouped. This is recorded in the audit log.
              </MessageBarBody>
            </MessageBar>
          )}
          {check?.allowed && !refusedOwnChecks && !check.emergency && !request.awaitingSecondSample && (
            <MessageBar intent="success">
              <MessageBarBody>All checks passed for {request.patientName}.</MessageBarBody>
            </MessageBar>
          )}
        </div>
      )}
      <Field
        label="Handed to (ward staff collecting the unit)"
        required
        hint="Check their identity card at the counter."
      >
        <Input value={collector} onChange={(_, d) => setCollector(d.value)} maxLength={200} />
      </Field>
      <ActionError error={issue.error} />
      <div className={styles.row}>
        <Button
          appearance="primary"
          size="large"
          disabled={!u || !check?.allowed || refusedOwnChecks || !collector.trim() || issue.isPending}
          icon={issue.isPending ? <Spinner size="tiny" aria-hidden /> : <PrintRegular />}
          onClick={submit}
        >
          Issue unit and print slip
        </Button>
      </div>
      <ConfirmDialog
        open={confirmEmergency}
        title="Issue uncross-matched blood?"
        confirmLabel="Issue under emergency release"
        destructive
        busy={issue.isPending}
        onConfirm={() => issue.mutate()}
        onCancel={() => setConfirmEmergency(false)}
      >
        {u ? `${groupLabel(u.bloodGroup)} ${componentShort[u.componentType]} ${u.unitNumber}` : 'This unit'} goes to{' '}
        {request.patientName} without a cross-match, as authorised by {request.emergencyReleaseAuthorisedBy}. This is
        recorded in the audit log.
      </ConfirmDialog>
    </div>
  );
}

// ---------------------------------------------------------------- issued units: slip, return, reaction

export function IssuesTable({
  request,
  canIssue,
  canReport,
  onReportReaction,
}: {
  request: BloodRequestDetail;
  canIssue: boolean;
  canReport: boolean;
  onReportReaction: (issue: BloodIssueDto) => void;
}) {
  const styles = useStyles();
  const notify = useNotify();
  const letterhead = useLetterhead();
  const [returning, setReturning] = useState<BloodIssueDto | null>(null);

  const reprint = (issue: BloodIssueDto) => {
    const crossMatch =
      request.crossMatches.find((c) => c.componentId === issue.componentId && c.result === 'Compatible') ?? null;
    void printIssueSlip(letterhead, request, issue, crossMatch, null).catch((error: unknown) =>
      notify.error(error, 'Printing failed'),
    );
  };

  return (
    <>
      <DataTable
        ariaLabel="Issued units"
        rows={request.issues}
        getRowId={(i) => i.id}
        size="small"
        columns={[
          { key: 'unit', header: 'Unit', render: (i) => <Text className={styles.mono}>{i.unitNumber}</Text> },
          {
            key: 'what',
            header: 'Component',
            render: (i) => `${componentShort[i.componentType]} · ${groupLabel(i.unitBloodGroup)}`,
          },
          {
            key: 'issued',
            header: 'Issued',
            render: (i) => (
              <span>
                {formatDateTime(i.issuedAt)}
                <Caption1 block className={styles.muted}>
                  by {i.issuedByName ?? '—'} to {i.issuedToName}
                </Caption1>
              </span>
            ),
          },
          {
            key: 'state',
            header: 'Status',
            render: (i) => (
              <span className={styles.row}>
                {i.isEmergencyRelease && (
                  <Badge color="danger" appearance="filled">
                    Uncross-matched
                  </Badge>
                )}
                {i.issuedOnOwnChecks && (
                  <Badge color="warning" appearance="tint">
                    One officer — for review
                  </Badge>
                )}
                {i.returnedAt ? (
                  <StatusBadge
                    status={i.restocked ? 'Restocked' : 'Discarded'}
                    tone={i.restocked ? 'success' : 'danger'}
                    label={i.restocked ? 'Returned to stock' : 'Returned, discarded'}
                  />
                ) : (
                  <StatusBadge status="Issued" tone="brand" label="With the patient" />
                )}
              </span>
            ),
          },
          { key: 'bill', header: 'Billing', priority: 'low', render: (i) => <ChargeBadge status={i.chargeStatus} /> },
        ]}
        rowActions={(i) => (
          <span style={{ display: 'inline-flex', gap: 4 }}>
            <Button
              size="small"
              appearance="subtle"
              icon={<PrintRegular />}
              aria-label={`Print issue slip for ${i.unitNumber}`}
              onClick={() => reprint(i)}
            />
            {canIssue && !i.returnedAt && (
              <Button size="small" icon={<ArrowUndoRegular />} onClick={() => setReturning(i)}>
                Return
              </Button>
            )}
            {canReport && (
              <Button size="small" icon={<HeartPulseWarningRegular />} onClick={() => onReportReaction(i)}>
                Reaction
              </Button>
            )}
          </span>
        )}
        emptyTitle="No units issued yet"
      />
      {returning && <ReturnDialog issue={returning} onClose={() => setReturning(null)} />}
    </>
  );
}

function ReturnDialog({ issue, onClose }: { issue: BloodIssueDto; onClose: () => void }) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [maintained, setMaintained] = useState(false);
  const [notes, setNotes] = useState('');
  // The dialog reads the clock once when it opens: the outcome shown is for returning now.
  const [openedAt] = useState(() => Date.now());
  const outcome = returnOutcome(issue.componentType, issue.issuedAt, openedAt, maintained);
  const minutesOut = Math.max(0, Math.round((openedAt - Date.parse(issue.issuedAt)) / 60_000));
  const accept = useMutation({
    mutationFn: () => bloodApi.returnIssue(issue.id, maintained, notes.trim() || null),
    onSuccess: (dto) => {
      notify.success(
        dto.restocked ? `Unit ${dto.unitNumber} back in stock` : `Unit ${dto.unitNumber} discarded`,
        dto.restocked ? 'The charge was withdrawn.' : 'Recorded as wastage.',
      );
      void queryClient.invalidateQueries({ queryKey: bloodKeys.all });
      onClose();
    },
  });
  const guard = useUnsavedChanges({ dirty: useValuesChanged({ maintained, notes }), busy: accept.isPending, onClose });

  return (
    <Dialog open onOpenChange={guard.onOpenChange}>
      <DialogSurface style={{ maxWidth: 560 }}>
        <DialogBody>
          <DialogTitle>
            Return unit {issue.unitNumber}
            <Caption1 block className={styles.muted}>
              Issued at {formatTime(issue.issuedAt)} · out for {formatDuration(minutesOut)}
            </Caption1>
          </DialogTitle>
          <DialogContent className={styles.stack}>
            <Switch
              checked={maintained}
              onChange={(_, d) => setMaintained(d.checked)}
              label="Kept at the right temperature (approved transport box, not left out)"
            />
            <MessageBar intent={outcome.restock ? 'success' : 'warning'} layout="multiline">
              <MessageBarBody>
                <MessageBarTitle>{outcome.restock ? 'Goes back to stock' : 'Will be discarded'}</MessageBarTitle>
                {outcome.reason}
              </MessageBarBody>
            </MessageBar>
            <Field label="Notes">
              <Textarea value={notes} onChange={(_, d) => setNotes(d.value)} rows={2} maxLength={500} />
            </Field>
            <ActionError error={accept.error} />
          </DialogContent>
          <DialogActions>
            <Button onClick={guard.requestClose} disabled={accept.isPending}>
              Cancel
            </Button>
            <Button
              appearance="primary"
              disabled={accept.isPending}
              icon={accept.isPending ? <Spinner size="tiny" aria-hidden /> : <ArrowUndoRegular />}
              onClick={() => accept.mutate()}
            >
              Accept return
            </Button>
          </DialogActions>
        </DialogBody>
        {guard.dialogs}
      </DialogSurface>
    </Dialog>
  );
}
