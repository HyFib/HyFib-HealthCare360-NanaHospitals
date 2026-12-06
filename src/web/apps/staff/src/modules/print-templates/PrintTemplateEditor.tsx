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
  DrawerBody,
  DrawerFooter,
  DrawerHeader,
  DrawerHeaderTitle,
  makeStyles,
  OverlayDrawer,
  Spinner,
  Text,
  tokens,
} from '@fluentui/react-components';
import {
  AddRegular,
  ArrowLeftRegular,
  DeleteRegular,
  DismissRegular,
  DocumentSearchRegular,
  HistoryRegular,
} from '@fluentui/react-icons';
import { zodResolver } from '@hookform/resolvers/zod';
import { formatDateTime, isApiError, type PrintableDocumentDto } from '@hc360/core';
import {
  applyServerErrors,
  ChoiceField,
  CloseRequestScope,
  DataTable,
  NumberField,
  SelectField,
  SwitchField,
  TextAreaField,
  TextField,
  useCloseRequests,
  useNotify,
  useUnsavedChanges,
} from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useId, useState, type ReactNode } from 'react';
import { Controller, useFieldArray, useForm, useFormState, useWatch, type Control } from 'react-hook-form';
import { LETTERHEAD_KEY } from '@/lib/letterhead';
import {
  DEFAULT_TEMPLATE_OPTIONS,
  documentTemplateKeys,
  documentTemplateQueries,
  documentTemplatesApi,
  PAPER_LABEL,
  printsWithLabel,
  templateSummary,
  type DocumentTemplateCatalog,
  type DocumentTemplateDetail,
  type DocumentTemplateSummary,
  type DocumentTypeDto,
} from './api';
import {
  LIMITS,
  offersScope,
  templateFormSchema,
  toCreateRequest,
  toForm,
  toSaveRequest,
  type TemplateForm,
} from './form';
import { previewOf, previewRequest, previewTitle } from './preview';

const useStyles = makeStyles({
  stack: { display: 'flex', flexDirection: 'column', gap: '14px' },
  muted: { color: tokens.colorNeutralForeground3 },
  grid: { display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(140px, 1fr))', gap: '12px' },
  row: { display: 'flex', gap: '8px', alignItems: 'center', flexWrap: 'wrap' },
  badges: { display: 'flex', gap: '4px', flexWrap: 'wrap' },
  name: { display: 'flex', flexDirection: 'column', gap: '2px', minWidth: 0, whiteSpace: 'normal' },
  group: {
    display: 'flex',
    flexDirection: 'column',
    gap: '8px',
    padding: '10px 12px',
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
  },
  groupTitle: { fontWeight: tokens.fontWeightSemibold },
  error: { color: tokens.colorPaletteRedForeground1 },
  signatory: { display: 'grid', gridTemplateColumns: '1fr 1fr 1fr auto', gap: '8px', alignItems: 'end' },
  surface: { maxWidth: 'min(900px, 96vw)', width: '900px' },
  frame: {
    width: '100%',
    height: 'min(70vh, 720px)',
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: '#e9e9e9',
  },
});

type DrawerMode = { kind: 'list' } | { kind: 'new' } | { kind: 'edit'; id: string } | { kind: 'history'; id: string };

/**
 * One kind or type of document in Hospital setup › Print templates: its variants, each one's newest version and history,
 * and the editor that saves a new version (TPL-01, TPL-08).
 */
export function TemplateTypeDrawer({
  type,
  catalog,
  onClose,
}: {
  type: DocumentTypeDto;
  catalog: DocumentTemplateCatalog;
  onClose: () => void;
}) {
  const closing = useCloseRequests({ onClose });
  const [mode, setMode] = useState<DrawerMode>({ kind: 'list' });
  const back = () => setMode({ kind: 'list' });
  return (
    <OverlayDrawer open position="end" size="medium" onOpenChange={closing.onOpenChange}>
      <CloseRequestScope value={closing}>
        {mode.kind === 'list' && (
          <VariantList
            type={type}
            catalog={catalog}
            onNew={() => setMode({ kind: 'new' })}
            onEdit={(id) => setMode({ kind: 'edit', id })}
            onHistory={(id) => setMode({ kind: 'history', id })}
            onClose={onClose}
          />
        )}
        {mode.kind === 'new' && <TemplateEditor type={type} catalog={catalog} onDone={back} />}
        {mode.kind === 'edit' && <VariantEditor id={mode.id} type={type} catalog={catalog} onDone={back} />}
        {mode.kind === 'history' && <VersionHistory id={mode.id} type={type} onBack={back} />}
      </CloseRequestScope>
    </OverlayDrawer>
  );
}

/** Where a variant applies, whether it is the default and whether it is in use. */
export function VariantBadges({ variant, several }: { variant: DocumentTemplateSummary; several: boolean }) {
  const styles = useStyles();
  return (
    <span className={styles.badges}>
      {variant.isDefault && (
        <Badge appearance="filled" color="brand" size="small">
          Default
        </Badge>
      )}
      {several && (
        <Badge appearance="outline" color={variant.forThisFacility ? 'brand' : 'informative'} size="small">
          {variant.forThisFacility ? "This facility's own" : 'Every facility'}
        </Badge>
      )}
      {!variant.isActive && (
        <Badge appearance="tint" color="subtle" size="small">
          Not in use
        </Badge>
      )}
    </span>
  );
}

function VariantList({
  type,
  catalog,
  onNew,
  onEdit,
  onHistory,
  onClose,
}: {
  type: DocumentTypeDto;
  catalog: DocumentTemplateCatalog;
  onNew: () => void;
  onEdit: (id: string) => void;
  onHistory: (id: string) => void;
  onClose: () => void;
}) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const several = catalog.facilityCount > 1;
  const kind = type.kind ? catalog.types.find((t) => t.key === type.kind) : undefined;
  const [busy, setBusy] = useState<string | null>(null);

  const change = useMutation({
    mutationFn: ({
      variant,
      action,
    }: {
      variant: DocumentTemplateSummary;
      action: 'default' | 'deactivate' | 'activate';
    }) =>
      action === 'default'
        ? documentTemplatesApi.makeDefault(variant.id, variant.version)
        : action === 'deactivate'
          ? documentTemplatesApi.deactivate(variant.id, variant.version)
          : documentTemplatesApi.activate(variant.id, variant.version),
    onMutate: ({ variant }) => setBusy(variant.id),
    onSettled: () => setBusy(null),
    onSuccess: (detail, { action }) => {
      notify.success(
        action === 'default'
          ? `${type.name} print with "${detail.variant.name}" from now on`
          : action === 'deactivate'
            ? `"${detail.variant.name}" taken out of use`
            : `"${detail.variant.name}" back in use`,
        action === 'deactivate'
          ? 'Its versions are kept; reprints of documents issued with it still print with it.'
          : undefined,
      );
      void queryClient.invalidateQueries({ queryKey: documentTemplateKeys.all });
      void queryClient.invalidateQueries({ queryKey: ['print', 'templates'] });
      void queryClient.invalidateQueries({ queryKey: LETTERHEAD_KEY });
    },
    onError: (error) => notify.error(error, 'The template was not changed'),
  });

  return (
    <>
      <DrawerHeader>
        <DrawerHeaderTitle
          action={<Button appearance="subtle" icon={<DismissRegular />} aria-label="Close" onClick={onClose} />}
        >
          {type.name}
        </DrawerHeaderTitle>
      </DrawerHeader>
      <DrawerBody>
        <div className={styles.stack}>
          <Text>{type.covers}</Text>
          <Caption1 className={styles.muted}>
            {kind
              ? `Without a default of their own, these print with the default of ${kind.name.toLowerCase()}.`
              : 'Every type of these documents without a default of its own prints with this default.'}
          </Caption1>
          <Text>
            Prints here with: <strong>{printsWithLabel(type, catalog.types)}</strong>
          </Text>
          {type.registered && (
            <Caption1 className={styles.muted}>
              A financial document: its first print is the original and keeps the template version it was printed with;
              every later print is marked as a reprint.
            </Caption1>
          )}
          {type.statutoryCopies !== 'None' && (
            <Caption1 className={styles.muted}>
              {type.statutoryCopies === 'Goods'
                ? 'The law names the copies (CGST rule 48): original for recipient, duplicate for transporter, triplicate for supplier.'
                : 'The law names the copies (CGST rule 48): original for recipient, duplicate for supplier.'}
            </Caption1>
          )}
          <DataTable
            ariaLabel={`Templates for ${type.name.toLowerCase()}`}
            rows={type.variants}
            getRowId={(v) => v.id}
            size="small"
            columns={[
              {
                key: 'name',
                header: 'Template',
                render: (v) => (
                  <span className={styles.name}>
                    <Text weight="semibold">{v.name}</Text>
                    <VariantBadges variant={v} several={several} />
                  </span>
                ),
              },
              {
                key: 'version',
                header: 'Version',
                width: 170,
                render: (v) => (
                  <span className={styles.name}>
                    <Text>Version {v.currentVersion}</Text>
                    <Caption1 className={styles.muted}>
                      {formatDateTime(v.updatedAt)}
                      {v.updatedBy ? ` · ${v.updatedBy}` : ''}
                    </Caption1>
                  </span>
                ),
              },
            ]}
            rowActions={(v) => (
              <span className={styles.row}>
                <Button size="small" onClick={() => onEdit(v.id)} aria-label={`Edit ${v.name}`}>
                  Edit
                </Button>
                <Button
                  size="small"
                  icon={<HistoryRegular />}
                  aria-label={`History of ${v.name}`}
                  onClick={() => onHistory(v.id)}
                />
                {v.isActive && !v.isDefault && (
                  <Button
                    size="small"
                    disabled={busy === v.id}
                    onClick={() => change.mutate({ variant: v, action: 'default' })}
                    aria-label={`Make ${v.name} the default`}
                  >
                    Make default
                  </Button>
                )}
                <Button
                  size="small"
                  appearance="subtle"
                  disabled={busy === v.id}
                  onClick={() => change.mutate({ variant: v, action: v.isActive ? 'deactivate' : 'activate' })}
                  aria-label={v.isActive ? `Take ${v.name} out of use` : `Put ${v.name} back in use`}
                >
                  {v.isActive ? 'Take out of use' : 'Put back in use'}
                </Button>
              </span>
            )}
            emptyTitle="No templates of their own"
            emptyDescription={`These print with ${printsWithLabel(type, catalog.types).toLowerCase()}.`}
          />
        </div>
      </DrawerBody>
      <DrawerFooter>
        <Button appearance="primary" icon={<AddRegular />} onClick={onNew}>
          New template
        </Button>
        <Button onClick={onClose}>Close</Button>
      </DrawerFooter>
    </>
  );
}

function VariantEditor({
  id,
  type,
  catalog,
  onDone,
}: {
  id: string;
  type: DocumentTypeDto;
  catalog: DocumentTemplateCatalog;
  onDone: () => void;
}) {
  const detail = useQuery(documentTemplateQueries.variant(id));
  if (!detail.data) {
    return (
      <DrawerBody>
        {detail.error ? <Text>The template could not be opened.</Text> : <Spinner label="Opening the template" />}
        <Button icon={<ArrowLeftRegular />} onClick={onDone}>
          Back
        </Button>
      </DrawerBody>
    );
  }
  return <TemplateEditor type={type} catalog={catalog} detail={detail.data} onDone={onDone} />;
}

/** A new variant of the type, or (with `detail`) a new version of a variant: the versions before it stay as they were. */
export function TemplateEditor({
  type,
  catalog,
  detail,
  onDone,
}: {
  type: DocumentTypeDto;
  catalog: DocumentTemplateCatalog;
  detail?: DocumentTemplateDetail;
  onDone: () => void;
}) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [preview, setPreview] = useState<{ title: string; document: PrintableDocumentDto } | null>(null);
  const form = useForm<TemplateForm>({
    resolver: zodResolver(templateFormSchema),
    defaultValues: detail
      ? toForm(detail.template, type, { name: detail.variant.name })
      : toForm(DEFAULT_TEMPLATE_OPTIONS, type, { makeDefault: type.variants.every((v) => !v.isActive) }),
  });

  const save = useMutation({
    mutationFn: (values: TemplateForm) =>
      detail
        ? documentTemplatesApi.save(detail.variant.id, toSaveRequest(values, type, detail.variant))
        : documentTemplatesApi.create(type.key, toCreateRequest(values, type)),
    onSuccess: (saved) => {
      notify.success(
        detail
          ? `Version ${saved.variant.currentVersion} of "${saved.variant.name}" saved`
          : `"${saved.variant.name}" added`,
        saved.variant.isDefault
          ? `${type.name} printed from now on follow it; reprints keep to the version their original was printed with.`
          : 'Staff can choose it when they print.',
      );
      void queryClient.invalidateQueries({ queryKey: documentTemplateKeys.all });
      void queryClient.invalidateQueries({ queryKey: ['print', 'templates'] });
      // This computer's own prints follow at once.
      void queryClient.invalidateQueries({ queryKey: LETTERHEAD_KEY });
      onDone();
    },
    onError: (error) => {
      applyServerErrors(error, form.setError);
      notify.error(error, 'The template was not saved');
      if (isApiError(error) && error.code === 'concurrency') {
        void queryClient.invalidateQueries({ queryKey: documentTemplateKeys.all });
      }
    },
  });

  const showPreview = useMutation({
    mutationFn: ({ reprint }: { reprint: boolean }) =>
      documentTemplatesApi.preview(previewRequest(form.getValues(), type, { reprint })),
    onSuccess: (document, { reprint }) => setPreview({ title: previewTitle(type, { reprint }), document }),
    onError: (error) => {
      applyServerErrors(error, form.setError);
      notify.error(error, 'The preview could not be made');
    },
  });

  const guard = useUnsavedChanges({ dirty: form.formState.isDirty, busy: save.isPending, onClose: onDone });
  const several = offersScope(catalog);

  return (
    <form onSubmit={form.handleSubmit((values) => save.mutate(values))} noValidate style={{ display: 'contents' }}>
      <DrawerHeader>
        <DrawerHeaderTitle
          action={
            <Button appearance="subtle" icon={<ArrowLeftRegular />} aria-label="Back" onClick={guard.requestClose} />
          }
        >
          {detail ? `${detail.variant.name}: new version` : `New template for ${type.name.toLowerCase()}`}
        </DrawerHeaderTitle>
      </DrawerHeader>
      <DrawerBody>
        <div className={styles.stack}>
          {detail && (
            <Caption1 className={styles.muted}>
              Saving makes version {detail.variant.currentVersion + 1}. Version {detail.variant.currentVersion} and the
              ones before it stay as they were.
            </Caption1>
          )}
          <TextField control={form.control} name="name" label="Name" required />
          {!detail && several && (
            <ChoiceField
              control={form.control}
              name="scope"
              label="Applies to"
              options={[
                { value: 'hospital', label: 'Every facility' },
                { value: 'facility', label: `Only ${catalog.facilityName ?? 'this facility'}` },
              ]}
            />
          )}
          {!detail && (
            <SwitchField
              control={form.control}
              name="makeDefault"
              label="Make it the default"
              hint={`${type.name} print with it unless staff choose another.`}
            />
          )}
          <TemplateFields control={form.control} type={type} />
          <TextField
            control={form.control}
            name="note"
            label={detail ? 'What changed' : 'What it is for'}
            hint="Kept with the version, in its history."
          />
        </div>
      </DrawerBody>
      <DrawerFooter>
        <Button type="submit" appearance="primary" disabled={save.isPending || (detail && !form.formState.isDirty)}>
          {detail ? 'Save new version' : 'Add template'}
        </Button>
        <Button
          icon={<DocumentSearchRegular />}
          disabled={showPreview.isPending}
          onClick={() => showPreview.mutate({ reprint: false })}
        >
          Preview
        </Button>
        {type.registered && (
          <Button disabled={showPreview.isPending} onClick={() => showPreview.mutate({ reprint: true })}>
            Preview a reprint
          </Button>
        )}
        <Button onClick={guard.requestClose}>Cancel</Button>
      </DrawerFooter>
      {preview !== null && (
        <PreviewDialog title={preview.title} html={preview.document.html} onClose={() => setPreview(null)} />
      )}
      {guard.dialogs}
    </form>
  );
}

/**
 * The bounded options of a template (TPL-02): the letterhead, pre-printed stationery or none, margins and the logo,
 * header lines and footer text, a closing note, the paper and its orientation, the text size, the sections that print
 * (statutory ones always do), signatories, copies and their labels, and the word printed across a reprint.
 */
export function TemplateFields({ control, type }: { control: Control<TemplateForm>; type: DocumentTypeDto }) {
  const styles = useStyles();
  const letterhead = useWatch({ control, name: 'letterhead' });
  const paper = useWatch({ control, name: 'paper' });
  const copies = useWatch({ control, name: 'copies' });
  const signatories = useFieldArray({ control, name: 'signatories' });
  const preprinted = type.allowsPreprinted && letterhead === 'Preprinted';
  const roll = (paper ?? type.papers[0]) === 'Receipt80';
  const optional = type.sections.filter((s) => !s.statutory);
  const statutory = type.sections.filter((s) => s.statutory);

  return (
    <>
      <ChoiceField
        control={control}
        name="letterhead"
        label="Top of the page"
        hint={
          letterhead === 'Preprinted'
            ? 'For paper with the hospital letterhead already printed: HC360 leaves room for it. What the law asks for (GSTIN and PAN on a tax invoice) still prints.'
            : letterhead === 'None'
              ? 'Plain paper with no letterhead and no room kept for one, such as an office copy. What the law asks for still prints.'
              : 'HC360 prints the letterhead from Facilities and letterhead.'
        }
        options={[
          { value: 'Printed', label: 'Print the letterhead' },
          ...(type.allowsPreprinted ? [{ value: 'Preprinted', label: 'Pre-printed stationery' }] : []),
          { value: 'None', label: 'No letterhead' },
        ]}
      />
      {preprinted && (
        <div className={styles.grid}>
          <NumberField
            control={control}
            name="topSpaceMm"
            label="Space at the top (mm)"
            hint="From the top edge to below the printed letterhead."
            min={0}
            max={LIMITS.spaceMm}
          />
          <NumberField
            control={control}
            name="bottomSpaceMm"
            label="Space at the foot (mm)"
            hint="For a printed footer; 0 when there is none."
            min={0}
            max={LIMITS.spaceMm}
          />
        </div>
      )}
      <SwitchField control={control} name="showLogo" label="Print the logo" />
      {type.papers.length > 0 && (
        <div className={styles.grid}>
          <SelectField
            control={control}
            name="paper"
            label="Paper"
            placeholder={`Usual (${PAPER_LABEL[type.papers[0]!]})`}
            options={type.papers.map((p) => ({ value: p, label: PAPER_LABEL[p] }))}
          />
          {!roll && (
            <SelectField
              control={control}
              name="orientation"
              label="Orientation"
              placeholder="Usual"
              options={[
                { value: 'portrait', label: 'Portrait' },
                { value: 'landscape', label: 'Landscape' },
              ]}
            />
          )}
        </div>
      )}
      <div className={styles.grid}>
        <NumberField
          control={control}
          name="marginTopMm"
          label="Top margin (mm)"
          min={LIMITS.marginMm[0]}
          max={LIMITS.marginMm[1]}
        />
        <NumberField
          control={control}
          name="marginSideMm"
          label="Side margins (mm)"
          min={LIMITS.marginMm[0]}
          max={LIMITS.marginMm[1]}
        />
        <NumberField
          control={control}
          name="marginBottomMm"
          label="Bottom margin (mm)"
          min={LIMITS.marginMm[0]}
          max={LIMITS.marginMm[1]}
        />
        <NumberField
          control={control}
          name="baseFontSizePt"
          label="Text size (pt)"
          hint="Blank for 10 pt."
          min={LIMITS.fontPt[0]}
          max={LIMITS.fontPt[1]}
        />
      </div>
      <Caption1 className={styles.muted}>Leave a margin blank for the document&apos;s usual one.</Caption1>
      <ListGroup
        control={control}
        name="headerLines"
        title="Header lines"
        hint="Printed under the letterhead, such as an emergency number."
      >
        {Array.from({ length: LIMITS.headerLines }, (_, index) => (
          <TextField key={index} control={control} name={`headerLines.${index}`} label={`Line ${index + 1}`} />
        ))}
      </ListGroup>
      <TextField
        control={control}
        name="footerText"
        label="Footer"
        hint="Printed at the foot of every page, such as the registered office."
      />
      <TextAreaField
        control={control}
        name="closingNote"
        label="Closing note"
        hint="Printed at the end, such as terms or a thank-you line. Plain text; line breaks are kept."
        rows={3}
        maxLength={LIMITS.closingNote}
      />
      {type.sections.length > 0 && <SectionsField control={control} optional={optional} statutory={statutory} />}
      <div className={styles.group}>
        <Text className={styles.groupTitle}>Signatories</Text>
        <Caption1 className={styles.muted}>
          Signature blocks at the end of the document, at most {LIMITS.signatories}.
        </Caption1>
        <SignatoriesError control={control} />
        {signatories.fields.map((field, index) => (
          <div key={field.id} className={styles.signatory}>
            <TextField control={control} name={`signatories.${index}.label`} label="Label" required />
            <TextField control={control} name={`signatories.${index}.name`} label="Name" />
            <TextField control={control} name={`signatories.${index}.designation`} label="Designation" />
            <Button
              icon={<DeleteRegular />}
              aria-label={`Remove signatory ${index + 1}`}
              onClick={() => signatories.remove(index)}
            />
          </div>
        ))}
        {signatories.fields.length < LIMITS.signatories && (
          <span>
            <Button
              icon={<AddRegular />}
              onClick={() => signatories.append({ label: 'Authorised signatory', name: '', designation: '' })}
            >
              Add signatory
            </Button>
          </span>
        )}
      </div>
      <div className={styles.group}>
        <Text className={styles.groupTitle}>Copies</Text>
        <NumberField
          control={control}
          name="copies"
          label="Copies one print makes"
          min={1}
          max={type.statutoryCopies === 'Services' ? 2 : LIMITS.copies}
        />
        {type.statutoryCopies === 'None' ? (
          <ListGroup
            control={control}
            name="copyLabels"
            title="Copy labels"
            hint='Printed at the top of each copy, such as "Patient copy".'
          >
            {Array.from({ length: Math.min(Math.max(copies || 1, 1), LIMITS.copies) }, (_, index) => (
              <TextField key={index} control={control} name={`copyLabels.${index}`} label={`Copy ${index + 1}`} />
            ))}
          </ListGroup>
        ) : (
          <Caption1 className={styles.muted}>The law names these copies; their labels cannot be changed.</Caption1>
        )}
        {type.registered && (
          <TextField
            control={control}
            name="reprintWatermark"
            label="Word across a reprint"
            hint="Blank for DUPLICATE. A reprint never says it is the original."
          />
        )}
      </div>
    </>
  );
}

/** The message for a whole list (too many lines, for example), from the form's rules or the server. */
function useListError(
  control: Control<TemplateForm>,
  name: 'headerLines' | 'copyLabels' | 'signatories',
): string | undefined {
  const { errors } = useFormState({ control, name });
  const error = errors[name] as { message?: string; root?: { message?: string } } | undefined;
  return error?.message ?? error?.root?.message;
}

/** A group of fields with the message for the whole list. */
function ListGroup({
  control,
  name,
  title,
  hint,
  children,
}: {
  control: Control<TemplateForm>;
  name: 'headerLines' | 'copyLabels';
  title: string;
  hint: string;
  children: ReactNode;
}) {
  const styles = useStyles();
  const message = useListError(control, name);
  return (
    <div className={styles.group}>
      <Text className={styles.groupTitle}>{title}</Text>
      <Caption1 className={styles.muted}>{hint}</Caption1>
      {message && (
        <Text role="alert" className={styles.error}>
          {message}
        </Text>
      )}
      {children}
    </div>
  );
}

function SignatoriesError({ control }: { control: Control<TemplateForm> }) {
  const styles = useStyles();
  const message = useListError(control, 'signatories');
  return message ? (
    <Text role="alert" className={styles.error}>
      {message}
    </Text>
  ) : null;
}

/** The sections that print: optional ones may be left out, the others always print (TPL-02). */
function SectionsField({
  control,
  optional,
  statutory,
}: {
  control: Control<TemplateForm>;
  optional: DocumentTypeDto['sections'];
  statutory: DocumentTypeDto['sections'];
}) {
  const styles = useStyles();
  const titleId = useId();
  // A group, not a Field: a Field names every checkbox inside it after itself.
  return (
    <Controller
      control={control}
      name="hiddenSections"
      render={({ field, fieldState }) => {
        const hidden = new Set(field.value);
        return (
          <div role="group" aria-labelledby={titleId} className={styles.group}>
            <Text id={titleId} className={styles.groupTitle}>
              Sections that print
            </Text>
            {fieldState.error?.message && (
              <Text role="alert" className={styles.error}>
                {fieldState.error.message}
              </Text>
            )}
            <div className={styles.stack} style={{ gap: '2px' }}>
              {statutory.map((section) => (
                <Checkbox key={section.key} checked disabled label={`${section.name} (always printed)`} />
              ))}
              {optional.map((section) => (
                <Checkbox
                  key={section.key}
                  label={section.name}
                  checked={!hidden.has(section.key)}
                  onChange={(_, data) =>
                    field.onChange(
                      data.checked ? field.value.filter((key) => key !== section.key) : [...field.value, section.key],
                    )
                  }
                />
              ))}
            </div>
          </div>
        );
      }}
    />
  );
}

/** A variant's versions, newest first: who saved each, when and why, and what each printed. */
function VersionHistory({ id, type, onBack }: { id: string; type: DocumentTypeDto; onBack: () => void }) {
  const styles = useStyles();
  const notify = useNotify();
  const detail = useQuery(documentTemplateQueries.variant(id));
  const [preview, setPreview] = useState<{ title: string; html: string } | null>(null);
  const [showing, setShowing] = useState<number | null>(null);

  const view = useMutation({
    mutationFn: async (number: number) => {
      const version = await documentTemplatesApi.versionDetail(id, number);
      return documentTemplatesApi.preview(previewOf(version.template, type));
    },
    onMutate: (number) => setShowing(number),
    onSettled: () => setShowing(null),
    onSuccess: (document, number) =>
      setPreview({
        title: previewTitle(type, { variant: detail.data?.variant.name, version: number }),
        html: document.html,
      }),
    onError: (error) => notify.error(error, 'The version could not be shown'),
  });

  return (
    <>
      <DrawerHeader>
        <DrawerHeaderTitle
          action={<Button appearance="subtle" icon={<ArrowLeftRegular />} aria-label="Back" onClick={onBack} />}
        >
          {detail.data ? `${detail.data.variant.name}: history` : 'History'}
        </DrawerHeaderTitle>
      </DrawerHeader>
      <DrawerBody>
        <div className={styles.stack}>
          {detail.data && <Text>Prints now: {templateSummary(detail.data.template, type)}</Text>}
          <DataTable
            ariaLabel="Versions"
            rows={detail.data?.versions}
            loading={detail.isLoading}
            error={detail.error}
            onRetry={() => void detail.refetch()}
            getRowId={(v) => v.id}
            size="small"
            columns={[
              { key: 'number', header: 'Version', width: 80, render: (v) => v.number },
              {
                key: 'saved',
                header: 'Saved',
                render: (v) => (
                  <span className={styles.name}>
                    <Text>{formatDateTime(v.createdAt)}</Text>
                    <Caption1 className={styles.muted}>{v.createdBy ?? 'Set up when templates got versions'}</Caption1>
                  </span>
                ),
              },
              { key: 'note', header: 'Note', render: (v) => v.note ?? '' },
            ]}
            rowActions={(v) => (
              <Button
                size="small"
                icon={showing === v.number ? <Spinner size="tiny" aria-hidden /> : <DocumentSearchRegular />}
                disabled={view.isPending}
                onClick={() => view.mutate(v.number)}
                aria-label={`Preview version ${v.number}`}
              >
                Preview
              </Button>
            )}
          />
        </div>
      </DrawerBody>
      <DrawerFooter>
        <Button onClick={onBack}>Back</Button>
      </DrawerFooter>
      {preview && <PreviewDialog title={preview.title} html={preview.html} onClose={() => setPreview(null)} />}
    </>
  );
}

/**
 * The page the server rendered on sample data, exactly as it prints documents with the template (TPL-08). It is shown
 * in a sandbox that runs no scripts.
 */
export function PreviewDialog({ title, html, onClose }: { title: string; html: string; onClose: () => void }) {
  const styles = useStyles();
  return (
    <Dialog open onOpenChange={(_, data) => !data.open && onClose()}>
      <DialogSurface className={styles.surface}>
        <DialogBody>
          <DialogTitle>{title}</DialogTitle>
          <DialogContent>
            <iframe className={styles.frame} title={title} sandbox="" srcDoc={html} />
          </DialogContent>
          <DialogActions>
            <Button appearance="primary" onClick={onClose}>
              Close
            </Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
