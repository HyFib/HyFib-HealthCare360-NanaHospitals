import { Body1, MessageBar, MessageBarBody, MessageBarTitle } from '@fluentui/react-components';
import { PrintRegular } from '@fluentui/react-icons';
import {
  BridgeError,
  formatDateTime,
  isDesktop,
  PRINTER_ROLE_LABEL,
  type PrinterRole,
  type PrinterTerminal,
  type RolePrinter,
} from '@hc360/core';
import { EmptyState, ErrorState, LoadingState, Page, PageHeader, Section, useNotify } from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute } from '@tanstack/react-router';
import { usePermission } from '@/lib/permissions';
import { PrinterChangeNotRecordedError, printerKeys, printerQueries, printersApi } from '@/modules/printers/api';
import { PRINTERS_SETUP, toSetup, type PrinterSetupForm } from '@/modules/printers/form';
import { PrinterSetupForm as PrinterSetupFields } from '@/modules/printers/PrinterSetupForm';
import { ScannerSetupSection } from '@/modules/printers/ScannerSetupSection';

export const Route = createFileRoute('/_app/workstation/printers')({
  component: PrintersPage,
});

const TITLE = 'Printers on this computer';
const TERMINAL_TITLE = 'Printers on this terminal';

/**
 * Printers on this computer (INT-BAR): which printer this workstation uses for labels, wristbands, 80 mm slips and A4/A5
 * documents, and the barcode scanner on its COM port, if it has one. HC360 Desktop keeps them for the computer; staff
 * allowed to set up printers change them, and anyone may see them, print a test and try a scan. At a terminal of a
 * computer that serves several (vCloudPoint zero clients, Remote Desktop or Citrix thin clients, VMware Horizon), the
 * printers are the terminal's own, and the serial scanner is not used.
 */
function PrintersPage() {
  if (!isDesktop) {
    return (
      <Page maxWidth={900}>
        <PageHeader title={TITLE} />
        <EmptyState
          icon={<PrintRegular />}
          title="Printers are set up in HC360 Desktop"
          description="Open HealthCare360 from HC360 Desktop on the computer the printers are connected to. In a browser, HC360 shows the print dialog for every print."
        />
      </Page>
    );
  }
  return <DesktopPrinters />;
}

function DesktopPrinters() {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const mayChange = usePermission(PRINTERS_SETUP);
  const setup = useQuery(printerQueries.setup());
  const installed = useQuery(printerQueries.installed());
  const device = useQuery(printerQueries.device());
  const host = device.data?.deviceName || device.data?.machineName || setup.data?.computerName || 'this computer';
  const terminal = setup.data?.terminal ?? null;
  // What the audit trail and the test prints name: at a terminal, the terminal and the computer that serves it.
  const computer = terminal ? `${terminal.name} on ${host}`.slice(0, 64) : host;

  const save = useMutation({
    mutationFn: (values: PrinterSetupForm) =>
      printersApi.save(toSetup(values), computer, device.data?.deviceId ?? null, terminal?.name ?? null),
    onSuccess: () => {
      notify.success(
        'Printers saved',
        `Prints from this ${terminal ? 'terminal' : 'computer'} now go to these printers.`,
      );
      void queryClient.invalidateQueries({ queryKey: printerKeys.setup });
    },
    onError: (error) => {
      if (error instanceof PrinterChangeNotRecordedError) {
        notify.warning('Printers saved, change not recorded', error.message);
        void queryClient.invalidateQueries({ queryKey: printerKeys.setup });
        return;
      }
      if (error instanceof BridgeError && (error.code === 'terminal_changed' || error.code === 'terminal_shared')) {
        // The session was taken up at another terminal (or the computer's own screen) since the printers were shown:
        // show the printers of the one it is on now.
        notify.warning('The printers were not saved', error.message);
        void queryClient.invalidateQueries({ queryKey: printerKeys.all });
        return;
      }
      notify.error(error, 'The printers were not saved');
    },
  });

  const test = useMutation({
    mutationFn: ({ role, printer }: { role: PrinterRole; printer: RolePrinter }) =>
      printersApi.test(role, printer, computer),
    onSuccess: (_, { role, printer }) =>
      notify.success(
        'Test sent',
        `Check the test ${role === 'documents' ? 'page' : 'print'} on ${printer.printer} (${PRINTER_ROLE_LABEL[role].toLowerCase()}).`,
      ),
    onError: (error) => notify.error(error, 'The test did not print'),
  });

  const header = (
    <PageHeader
      title={terminal ? TERMINAL_TITLE : TITLE}
      subtitle={`Choose the printer for each kind of print ${terminal ? `at terminal ${terminal.name} of ${host}` : `on ${host}`}. HC360 prints straight to it; a kind with no printer asks with the print dialog.`}
    />
  );

  if (setup.isLoading || installed.isLoading) {
    return (
      <Page maxWidth={900}>
        {header}
        <LoadingState label="Reading the printers of this computer…" />
      </Page>
    );
  }

  if (setup.error instanceof BridgeError && setup.error.code === 'method_not_found') {
    return (
      <Page maxWidth={900}>
        {header}
        <MessageBar intent="warning">
          <MessageBarBody>
            <MessageBarTitle>This HC360 Desktop cannot keep printers</MessageBarTitle>
            Install the latest HC360 Desktop on this computer (Install-HC360Desktop.ps1). Until then, prints go where
            they always went.
          </MessageBarBody>
        </MessageBar>
      </Page>
    );
  }

  if (setup.error || installed.error || !setup.data || !installed.data) {
    return (
      <Page maxWidth={900}>
        {header}
        <ErrorState
          error={setup.error ?? installed.error}
          title="Could not read the printers of this computer"
          onRetry={() => void queryClient.invalidateQueries({ queryKey: printerKeys.all })}
        />
      </Page>
    );
  }

  const info = setup.data;
  const shared = !!terminal?.nameShared;
  const canEdit = mayChange && !info.lockedByPolicy && !shared;
  const place = terminal ? 'this terminal' : 'this computer';
  return (
    <Page maxWidth={900}>
      {header}
      {terminal && <TerminalNotice terminal={terminal} host={host} />}
      {info.lockedByPolicy ? (
        <MessageBar intent="info">
          <MessageBarBody>
            IT set the printers of {place} in the HC360 Desktop policy. To change them, ask IT. You can still print a
            test.
          </MessageBarBody>
        </MessageBar>
      ) : (
        !mayChange &&
        !shared && (
          <MessageBar intent="info">
            <MessageBarBody>
              You can see the printers and print a test. To change them, ask an administrator: it needs the permission
              to set up printers.
            </MessageBarBody>
          </MessageBar>
        )
      )}
      {info.setup.updatedAt && (
        <MessageBar intent="success" layout="singleline">
          <MessageBarBody>
            Saved {info.setup.updatedBy ? `by ${info.setup.updatedBy} ` : ''}on {formatDateTime(info.setup.updatedAt)}.
          </MessageBarBody>
        </MessageBar>
      )}
      {!shared && info.problems && info.problems.length > 0 && (
        <MessageBar intent="warning">
          <MessageBarBody>
            <MessageBarTitle>Some printers are not used</MessageBarTitle>
            {info.problems.map((problem) => (
              <div key={problem}>{problem}</div>
            ))}
            Those prints show the print dialog until the printer is set again
            {info.lockedByPolicy ? ' in the HC360 Desktop policy (ask IT).' : '.'}
          </MessageBarBody>
        </MessageBar>
      )}
      {installed.data.length === 0 && (
        <MessageBar intent="warning">
          <MessageBarBody>
            {terminal
              ? "Windows has no printers in this terminal's session. Ask IT to connect the terminal's printers, then choose them here."
              : 'Windows has no printers on this computer. Install the printers first (Windows Settings › Printers and scanners), then choose them here.'}
          </MessageBarBody>
        </MessageBar>
      )}
      <PrinterSetupFields
        // A save (here or in another window), or the session taken up at another terminal, starts the form afresh.
        key={`${terminal?.name ?? ''}|${info.setup.updatedAt ?? 'not saved'}`}
        info={info}
        installed={installed.data}
        canEdit={canEdit}
        saving={save.isPending}
        testing={test.isPending ? (test.variables?.role ?? null) : null}
        onSave={(values) => save.mutate(values)}
        onTest={(role, printer) => test.mutate({ role, printer })}
      />
      {terminal ? (
        <Section title="Barcode scanner">
          <Body1>
            At a terminal, use the scanner in its keyboard mode: it types each scan into the field you are in, with
            nothing to set up. HC360 does not use a scanner on a COM port at a terminal: the port would be the
            computer&apos;s, shared by every terminal.
          </Body1>
        </Section>
      ) : (
        <ScannerSetupSection computer={computer} deviceId={device.data?.deviceId ?? null} mayChange={mayChange} />
      )}
    </Page>
  );
}

/**
 * Says the screen is one of the terminals the computer serves, how HC360 knows which (the name the terminal gives
 * Windows, or the Windows account), and that the printers here are the terminal's own; or, when another terminal goes
 * by the same name now, that HC360 cannot tell the two apart and shows the print dialog.
 */
function TerminalNotice({ terminal, host }: { terminal: PrinterTerminal; host: string }) {
  const byAccount = terminal.identifiedBy === 'account';
  if (terminal.nameShared) {
    return (
      <MessageBar intent="warning">
        <MessageBarBody>
          <MessageBarTitle>HC360 cannot tell this terminal from another</MessageBarTitle>
          {byAccount
            ? `Another terminal is signed in to Windows as ${terminal.name} too. `
            : `Another terminal gives Windows the name ${terminal.name} too. `}
          Until each terminal has a name of its own, every print here shows the print dialog and the printers cannot be
          set.{' '}
          {byAccount
            ? 'Sign in to Windows with an account of its own at each terminal.'
            : 'Ask IT to give each terminal a name of its own.'}
        </MessageBarBody>
      </MessageBar>
    );
  }
  return (
    <MessageBar intent="info">
      <MessageBarBody>
        <MessageBarTitle>This is a terminal of {host}</MessageBarTitle>
        HC360 keeps printers for each terminal, and knows this one by{' '}
        {byAccount
          ? `the Windows account signed in here, ${terminal.name}`
          : `the name it gives Windows, ${terminal.name}`}
        . Choose the printers beside this terminal: the other terminals, and the computer&apos;s own screen, keep their
        own.
      </MessageBarBody>
    </MessageBar>
  );
}
