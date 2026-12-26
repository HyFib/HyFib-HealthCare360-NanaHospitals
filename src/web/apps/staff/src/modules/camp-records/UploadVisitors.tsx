import {
  Button,
  Checkbox,
  makeStyles,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  Spinner,
  Table,
  TableBody,
  TableCell,
  TableHeader,
  TableHeaderCell,
  TableRow,
  Text,
  tokens,
} from '@fluentui/react-components';
import { ArrowDownloadRegular, ArrowUploadRegular, SaveRegular } from '@fluentui/react-icons';
import { isApiError, saveFile } from '@hc360/core';
import { useNotify } from '@hc360/ui';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useRef, useState, type ChangeEvent } from 'react';
import { usePermission } from '@/lib/permissions';
import { crmKeys } from '@/modules/crm/api';
import { CRM_PERMISSIONS } from '@/modules/crm/labels';
import { campKeys } from '@/modules/pharmacy/camps';
import {
  campVisitorApi,
  checkCampFile,
  leadsAddedText,
  people,
  type CampFileResult,
  type CampForVisitors,
  type CampLeadsAdded,
} from './campVisitors';

const useStyles = makeStyles({
  panel: { display: 'flex', flexDirection: 'column', gap: '12px' },
  row: { display: 'flex', gap: '8px 12px', flexWrap: 'wrap', alignItems: 'center' },
  problems: { maxHeight: '320px', overflowY: 'auto' },
  number: { width: '64px' },
  column: { width: '34%' },
  wrap: { overflowWrap: 'anywhere', paddingTop: '6px', paddingBottom: '6px' },
  list: { margin: 0, paddingLeft: '20px' },
  muted: { color: tokens.colorNeutralForeground3 },
});

const reasonOf = (error: unknown) =>
  isApiError(error) ? error.userMessage : 'The file could not be read. Choose it again.';

/**
 * Many people of a camp at once, from the hospital's Excel format. The file is read as soon as it is chosen and nothing is
 * saved until someone has seen what is in it; a file with a row to correct saves nobody.
 */
export function UploadVisitors({ camp }: { camp: CampForVisitors }) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const input = useRef<HTMLInputElement>(null);
  const worksLeads = usePermission(CRM_PERMISSIONS.leadsManage);
  const [file, setFile] = useState<File | null>(null);
  const [toCrm, setToCrm] = useState(true);
  const [saved, setSaved] = useState<{ result: CampFileResult; leads: CampLeadsAdded | null; leadsFailed: boolean }>();

  const download = useMutation({
    mutationFn: async () => {
      const format = await campVisitorApi.format(camp.id);
      saveFile(format.blob, format.fileName ?? `camp-visitors-${camp.number}.xlsx`);
    },
    onSuccess: () => notify.success('Excel format downloaded', 'It is in your Downloads folder.'),
    onError: (error) => notify.error(error, 'Could not download the format'),
  });
  const check = useMutation({ mutationFn: (chosen: File) => campVisitorApi.upload(camp.id, chosen, true) });
  const save = useMutation({
    mutationFn: async (chosen: File) => {
      const result = await campVisitorApi.upload(camp.id, chosen, false);
      if (result.checked || !worksLeads || !toCrm) {
        return { result, leads: null, leadsFailed: false };
      }
      // The people are saved by now, so a CRM that does not answer is said, not taken for a failed upload.
      try {
        return { result, leads: await campVisitorApi.addToCrm(camp.id), leadsFailed: false };
      } catch {
        return { result, leads: null, leadsFailed: true };
      }
    },
    onSuccess: (done, chosen) => {
      if (done.result.checked) {
        // Someone was recorded on the screen since the check: show what the file says now.
        check.mutate(chosen);
        return;
      }
      setSaved(done);
      setFile(null);
      check.reset();
      void queryClient.invalidateQueries({ queryKey: campKeys.all });
      void queryClient.invalidateQueries({ queryKey: crmKeys.leads });
    },
  });

  const choose = (event: ChangeEvent<HTMLInputElement>) => {
    const chosen = event.target.files?.[0];
    // Choosing the same file again, once it is corrected, must count as a choice.
    event.target.value = '';
    if (!chosen) return;
    setSaved(undefined);
    save.reset();
    check.reset();
    setFile(chosen);
    if (checkCampFile(chosen) === null) check.mutate(chosen);
  };

  const busy = check.isPending || save.isPending;
  const refused = file && checkCampFile(file);
  const error = refused ?? (save.error ? reasonOf(save.error) : check.error ? reasonOf(check.error) : null);
  const found = busy && !save.isPending ? undefined : check.data;

  return (
    <div className={styles.panel}>
      <Text>
        Download the format, fill in one person in each row, then choose the filled file. Nothing is saved until you
        have seen what is in it.
      </Text>
      <div className={styles.row}>
        <Button
          icon={<ArrowDownloadRegular />}
          onClick={() => download.mutate()}
          disabledFocusable={download.isPending}
        >
          Download Excel format
        </Button>
        <Button icon={<ArrowUploadRegular />} onClick={() => input.current?.click()} disabledFocusable={busy}>
          Choose filled file
        </Button>
        {file && <Text className={styles.wrap}>{file.name}</Text>}
        <input
          ref={input}
          type="file"
          accept=".xlsx"
          hidden
          tabIndex={-1}
          aria-label="Filled Excel file"
          onChange={choose}
        />
      </div>
      {check.isPending && <Spinner size="tiny" labelPosition="after" label="Reading the file" />}
      {error && (
        <MessageBar intent="error" layout="multiline" role="alert">
          <MessageBarBody>{error}</MessageBarBody>
        </MessageBar>
      )}
      {file && found && !error && (
        <>
          <Found result={found} />
          {found.problems.length === 0 && found.added > 0 && (
            <>
              {worksLeads && found.mayContact > 0 && (
                <Checkbox
                  label={`Add the ${people(found.mayContact)} who agreed to a call to the CRM as leads`}
                  checked={toCrm}
                  disabled={busy}
                  onChange={(_, d) => setToCrm(d.checked === true)}
                />
              )}
              <div className={styles.row}>
                <Button
                  appearance="primary"
                  icon={save.isPending ? <Spinner size="tiny" aria-hidden /> : <SaveRegular />}
                  onClick={() => save.mutate(file)}
                  disabledFocusable={busy}
                >
                  Save {people(found.added)}
                </Button>
              </div>
            </>
          )}
        </>
      )}
      {saved && (
        <>
          <MessageBar intent="success" layout="multiline">
            <MessageBarBody>
              <MessageBarTitle>Saved {people(saved.result.added)}.</MessageBarTitle>{' '}
              {saved.leads && leadsAddedText(saved.leads)} You can delete the Excel file now.
            </MessageBarBody>
          </MessageBar>
          {saved.leadsFailed && (
            <MessageBar intent="warning" layout="multiline">
              <MessageBarBody>
                They are saved, but could not be added to the CRM. Open Find camp visitors, choose this camp and use Add
                to CRM.
              </MessageBarBody>
            </MessageBar>
          )}
          <Critical result={saved.result} />
        </>
      )}
    </div>
  );
}

/** What the file holds, before anything is saved. */
function Found({ result }: { result: CampFileResult }) {
  const styles = useStyles();
  const { problems, alreadyRecorded: already } = result;
  return (
    <>
      <Text>
        <Text weight="semibold">{people(result.people)}</Text> in the file
        {already.length > 0 && `, ${already.length} already recorded at this camp`}
        {problems.length === 0 && result.added > 0 && `, ${result.added} to add`}.
      </Text>
      {already.length > 0 && (
        <Text className={styles.muted}>
          Those already recorded stay as they are:{' '}
          {already
            .slice(0, 10)
            .map((p) => `row ${p.row} is No. ${p.serialNumber}`)
            .join(', ')}
          {already.length > 10 && ` and ${already.length - 10} more`}. Correct them under Find camp visitors.
        </Text>
      )}
      {problems.length > 0 && (
        <>
          <MessageBar intent="warning" layout="multiline">
            <MessageBarBody>
              <MessageBarTitle>Nothing is saved yet.</MessageBarTitle> Correct these cells in Excel, save the file and
              choose it again.
            </MessageBarBody>
          </MessageBar>
          {/* Focusable, so the keyboard scrolls it too. */}
          <div className={styles.problems} tabIndex={0} role="region" aria-label="Cells to correct">
            <Table size="small">
              <TableHeader>
                <TableRow>
                  <TableHeaderCell className={styles.number}>Row</TableHeaderCell>
                  <TableHeaderCell className={styles.column}>Column</TableHeaderCell>
                  <TableHeaderCell>What to correct</TableHeaderCell>
                </TableRow>
              </TableHeader>
              <TableBody>
                {problems.map((p) => (
                  <TableRow key={`${p.row} ${p.column}`}>
                    <TableCell className={styles.number}>{p.row}</TableCell>
                    <TableCell className={styles.wrap}>{p.column}</TableCell>
                    <TableCell className={styles.wrap}>{p.message}</TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </div>
        </>
      )}
    </>
  );
}

function Critical({ result }: { result: CampFileResult }) {
  const styles = useStyles();
  if (result.critical.length === 0) return null;
  return (
    <MessageBar intent="error" layout="multiline">
      <MessageBarBody>
        <MessageBarTitle>
          {result.critical.length === 1 ? 'One person needs' : `${result.critical.length} people need`} a doctor to look
          at their vital signs now.
        </MessageBarTitle>
        <ul className={styles.list}>
          {result.critical.map((c) => (
            <li key={c.row}>
              No. {c.serialNumber}, {c.name}: {c.messages.join('; ')}
            </li>
          ))}
        </ul>
      </MessageBarBody>
    </MessageBar>
  );
}
