import {
  Button,
  Caption1,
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
  Radio,
  RadioGroup,
  Spinner,
  Text,
  tokens,
} from '@fluentui/react-components';
import { BarcodeScannerRegular, LinkRegular } from '@fluentui/react-icons';
import { formatDateTime, isApiError } from '@hc360/core';
import { useNotify, useUnsavedChanges } from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { errorMessage, hasErrorCode } from './common/errors';
import { labApi, labKeys, labQueries, type ResultSheetLine, type UnmatchedResultDto } from './api';
import { unmatchedReasonLabel } from './labels';
import { isMistypedTubeNumber, MISTYPED_TUBE_NUMBER, normalizeScan } from './scan';
import { analyserReading } from './unmatched';

const useStyles = makeStyles({
  content: { display: 'flex', flexDirection: 'column', gap: '14px' },
  reading: {
    display: 'flex',
    flexDirection: 'column',
    gap: '2px',
    padding: '10px 12px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground3,
  },
  value: { fontWeight: tokens.fontWeightSemibold, fontSize: tokens.fontSizeBase400 },
  muted: { color: tokens.colorNeutralForeground3 },
  mono: { fontFamily: tokens.fontFamilyMonospace },
  find: { display: 'flex', gap: '8px', alignItems: 'end' },
  grow: { flex: '1 1 auto' },
  lines: { display: 'flex', flexDirection: 'column' },
  tubes: { display: 'flex', flexDirection: 'column', gap: '4px' },
});

/** How a sample's test reads in the choice of where the result goes. */
function lineLabel(line: ResultSheetLine): string {
  const value = line.value ? `${line.value}${line.unit ? ` ${line.unit}` : ''}` : null;
  if (line.status === 'Verified') {
    return `${line.testName}: verified as ${value ?? '—'} (a pathologist reopens it first)`;
  }
  return value ? `${line.testName}: ${value} entered, to be replaced` : `${line.testName}: no result yet`;
}

/**
 * Puts an analyser's unmatched result on the right sample's test (INT-LAB). The sample is found by its barcode, the
 * one the analyser sent or the one on the tube; the test is chosen from the sample's result sheet. The result is then
 * an entered result with the analyser's reading, which a person verifies: it is never auto-verified.
 */
export function AssignUnmatchedDialog({ result, onClose }: { result: UnmatchedResultDto; onClose: () => void }) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [barcode, setBarcode] = useState(result.sampleId ? (result.sampleBarcode ?? '') : '');
  const [lookedUp, setLookedUp] = useState(result.sampleId ? (result.sampleBarcode ?? '') : '');
  const [chosen, setChosen] = useState<string>(result.labResultId ?? '');
  // A tube numbered before the check digit is found by its patient or order once its number no longer finds it.
  const [searchText, setSearchText] = useState('');
  const [searched, setSearched] = useState('');
  const [picked, setPicked] = useState('');

  const sample = useQuery({ ...labQueries.sampleByBarcode(lookedUp), enabled: lookedUp !== '', retry: false });
  const found = useQuery({ ...labQueries.worklist({ search: searched }, 10), enabled: searched !== '', retry: false });
  const sampleId = picked || sample.data?.id || '';
  const sheet = useQuery({
    ...labQueries.sheet(sampleId),
    enabled: Boolean(sampleId),
    retry: false,
  });
  const lines = sheet.data?.lines ?? [];
  const target = lines.find((line) => line.resultId === chosen && line.status !== 'Verified');

  const assign = useMutation({
    mutationFn: (resultId: string) => labApi.assignUnmatched(result.id, resultId),
    onSuccess: () => {
      notify.success(
        'Result assigned',
        `${target?.testName ?? 'The test'} of sample ${sheet.data?.barcode ?? ''} has the analyser's result. A person verifies it.`,
      );
      void queryClient.invalidateQueries({ queryKey: labKeys.unmatched });
      void queryClient.invalidateQueries({ queryKey: labKeys.sheets });
      void queryClient.invalidateQueries({ queryKey: labKeys.worklist });
      onClose();
    },
  });

  const guard = useUnsavedChanges({ dirty: chosen !== (result.labResultId ?? ''), busy: assign.isPending, onClose });

  const find = () => {
    const code = normalizeScan(barcode);
    setBarcode(code);
    setLookedUp(code);
    setPicked('');
    setChosen('');
  };

  const search = () => {
    setSearched(searchText.trim());
    setPicked('');
    setChosen('');
  };

  const notFound = sample.error && isApiError(sample.error) && sample.error.status === 404;
  const beforeCheckDigit = hasErrorCode(sample.error, 'lab.tube_number_before_check_digit');

  return (
    <Dialog open onOpenChange={guard.onOpenChange}>
      <DialogSurface style={{ maxWidth: 640 }}>
        <form
          onSubmit={(event) => {
            event.preventDefault();
            if (target && !assign.isPending) {
              assign.mutate(target.resultId);
            }
          }}
        >
          <DialogBody>
            <DialogTitle>
              Assign the analyser&apos;s result to a test
              <Caption1 block className={styles.muted}>
                {result.instrumentCode} · channel {result.channelCode} · {unmatchedReasonLabel[result.reason]}
              </Caption1>
            </DialogTitle>
            <DialogContent className={styles.content}>
              <div className={styles.reading}>
                <Text className={styles.value}>{analyserReading(result)}</Text>
                <Caption1 className={styles.muted}>
                  Received {formatDateTime(result.receivedAt)}
                  {result.sampleBarcode ? ` for sample ${result.sampleBarcode}` : ' without a sample id'}
                </Caption1>
                <Caption1>{result.detail}</Caption1>
                {result.instrumentComment && <Caption1>Analyser comment: {result.instrumentComment}</Caption1>}
              </div>
              {assign.error && (
                <MessageBar intent="error">
                  <MessageBarBody>{errorMessage(assign.error, 'The result could not be assigned.')}</MessageBarBody>
                </MessageBar>
              )}
              <div className={styles.find}>
                <Field
                  label="Sample barcode"
                  hint="Scan the tube the analyser measured, then Enter"
                  className={styles.grow}
                  validationState={notFound ? 'error' : isMistypedTubeNumber(barcode) ? 'warning' : 'none'}
                  validationMessage={
                    notFound
                      ? `No sample has barcode ${lookedUp}. Check the label.`
                      : isMistypedTubeNumber(barcode)
                        ? MISTYPED_TUBE_NUMBER
                        : undefined
                  }
                >
                  <Input
                    value={barcode}
                    onChange={(_, data) => setBarcode(data.value.slice(0, 64))}
                    onKeyDown={(event) => {
                      if (event.key === 'Enter') {
                        event.preventDefault();
                        find();
                      }
                    }}
                    contentBefore={<BarcodeScannerRegular />}
                    autoComplete="off"
                    autoFocus={!result.sampleId}
                  />
                </Field>
                <Button onClick={find} disabled={!barcode.trim()}>
                  Find sample
                </Button>
              </div>
              <div className={styles.find}>
                <Field
                  label="Or find the tube by its patient or order"
                  hint={
                    beforeCheckDigit
                      ? 'This tube was numbered before check digits: search by the patient’s name or UHID, or the order number.'
                      : 'The patient’s name or UHID, or the order number'
                  }
                  className={styles.grow}
                >
                  <Input
                    value={searchText}
                    onChange={(_, data) => setSearchText(data.value.slice(0, 64))}
                    onKeyDown={(event) => {
                      if (event.key === 'Enter') {
                        event.preventDefault();
                        search();
                      }
                    }}
                    autoComplete="off"
                  />
                </Field>
                <Button onClick={search} disabled={!searchText.trim()}>
                  Search tubes
                </Button>
              </div>
              {searched !== '' && found.isFetching && <Spinner size="tiny" label="Searching…" />}
              {searched !== '' && found.data && found.data.items.length === 0 && (
                <Caption1 className={styles.muted}>No tube in the lab matches {searched}.</Caption1>
              )}
              {found.data && found.data.items.length > 0 && (
                <RadioGroup
                  aria-label="Tubes found"
                  value={picked}
                  onChange={(_, data) => {
                    setPicked(data.value);
                    setChosen('');
                  }}
                  className={styles.tubes}
                >
                  {found.data.items.map((item) => (
                    <Radio
                      key={item.sampleId}
                      value={item.sampleId}
                      label={`${item.barcode} · ${item.patientName} (${item.uhid}) · ${item.tests.join(', ')}`}
                    />
                  ))}
                </RadioGroup>
              )}
              {(sample.isFetching || sheet.isFetching) && <Spinner size="tiny" label="Opening the sample…" />}
              {sample.error && !notFound && !picked && (
                <MessageBar intent="error">
                  <MessageBarBody>{errorMessage(sample.error, 'The sample could not be opened.')}</MessageBarBody>
                </MessageBar>
              )}
              {sheet.error && (
                <MessageBar intent="error">
                  <MessageBarBody>
                    {errorMessage(sheet.error, "The sample's tests could not be opened.")}
                  </MessageBarBody>
                </MessageBar>
              )}
              {sheet.data && (
                <Field
                  label={`Test on sample ${sheet.data.barcode} · ${sheet.data.patientName} (${sheet.data.uhid})`}
                  required
                  hint="Only a test without a verified result can take it."
                >
                  <RadioGroup value={chosen} onChange={(_, data) => setChosen(data.value)} className={styles.lines}>
                    {lines.map((line) => (
                      <Radio
                        key={line.resultId}
                        value={line.resultId}
                        label={lineLabel(line)}
                        disabled={line.status === 'Verified'}
                      />
                    ))}
                  </RadioGroup>
                </Field>
              )}
            </DialogContent>
            <DialogActions>
              <Button onClick={guard.requestClose} disabled={assign.isPending}>
                Cancel
              </Button>
              <Button
                type="submit"
                appearance="primary"
                disabled={!target || assign.isPending}
                // Keeps focus while busy (a disabled button drops it); Enter can still submit, which is ignored.
                disabledFocusable={assign.isPending}
                icon={assign.isPending ? <Spinner size="tiny" aria-hidden /> : <LinkRegular />}
              >
                Assign to {target?.testName ?? 'the test'}
              </Button>
            </DialogActions>
          </DialogBody>
        </form>
        {guard.dialogs}
      </DialogSurface>
    </Dialog>
  );
}
