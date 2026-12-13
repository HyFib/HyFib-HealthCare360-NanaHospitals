import { Button, Spinner, Tooltip, type ButtonProps } from '@fluentui/react-components';
import { ArrowDownloadRegular, PrintRegular } from '@fluentui/react-icons';
import { useDocumentChoice } from './documentChoice';
import { DocumentChoicePickers } from './DocumentChoicePickers';
import { useServerDocuments, type DocumentRequest } from './documents';

interface DocumentButtonsProps {
  /** The document's resource path, from the module's api.ts. */
  path: string;
  /**
   * The document's type in the print templates (`report.lab`, `bill.op`; see Hospital setup › Print templates). With
   * it, staff choose the template to print with when there are two or more, and the copy when there are two or more.
   */
  documentType?: string;
  /** What the document is, for the pickers' accessible names ("lab report"). */
  documentName?: string;
  /** The query the document itself takes, such as what a provisional bill is for (`{ purpose: 'Enhancement' }`). */
  query?: Record<string, string>;
  printLabel?: string;
  /** What the document contains, shown as the print button's tooltip. */
  printHint?: string;
  printAppearance?: ButtonProps['appearance'];
  disabled?: boolean;
}

/**
 * Print and Download PDF for one document the server makes (see documents.ts). Both give the same document, so a
 * screen offers them side by side where it used to have only a print button. With the document's type, the template
 * and copy pickers come first (TPL-04).
 */
export function DocumentButtons({ documentType, documentName, query, ...props }: DocumentButtonsProps) {
  return documentType ? (
    <ChoosingDocumentButtons documentType={documentType} documentName={documentName} query={query} {...props} />
  ) : (
    <Buttons request={query ? { path: props.path, query } : props.path} {...props} />
  );
}

function ChoosingDocumentButtons({
  documentType,
  documentName,
  query,
  ...props
}: DocumentButtonsProps & { documentType: string }) {
  const state = useDocumentChoice(documentType);
  return (
    <>
      <DocumentChoicePickers state={state} documentName={documentName} disabled={props.disabled} />
      <Buttons request={{ path: props.path, choice: state.choice, query }} {...props} />
    </>
  );
}

function Buttons({
  request,
  printLabel = 'Print',
  printHint,
  printAppearance = 'secondary',
  disabled = false,
}: Omit<DocumentButtonsProps, 'documentType' | 'documentName' | 'query'> & { request: DocumentRequest }) {
  const { print, downloadPdf } = useServerDocuments();
  // While its request runs, each button stays focusable (aria-disabled) and ignores clicks: a disabled button drops
  // keyboard focus to the page, or out of an open dialog.
  const printButton = (
    <Button
      appearance={printAppearance}
      icon={print.isPending ? <Spinner size="tiny" aria-hidden /> : <PrintRegular />}
      disabled={disabled}
      disabledFocusable={print.isPending}
      onClick={() => print.mutate(request)}
    >
      {printLabel}
    </Button>
  );

  return (
    <>
      {printHint ? (
        <Tooltip content={printHint} relationship="description">
          {printButton}
        </Tooltip>
      ) : (
        printButton
      )}
      <Button
        icon={downloadPdf.isPending ? <Spinner size="tiny" aria-hidden /> : <ArrowDownloadRegular />}
        disabled={disabled}
        disabledFocusable={downloadPdf.isPending}
        onClick={() => downloadPdf.mutate(request)}
      >
        Download PDF
      </Button>
    </>
  );
}
