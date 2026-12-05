import type { DocumentTemplateOptions, DocumentTypeDto, PreviewDocumentTemplateRequest } from './api';
import { toTemplate, type TemplateForm } from './form';

/**
 * The live preview of a template (TPL-08). The server renders it on sample data exactly as it prints documents with the
 * template (`POST /api/v1/admin/document-templates/preview`): letterhead, paper, margins, sections, signatories,
 * copies and the reprint marks. Nothing is rendered here, so the preview cannot drift from what prints.
 */

/** What to ask the server for: the values being edited (not yet saved), as an original or a reprint. */
export function previewRequest(
  values: TemplateForm,
  type: DocumentTypeDto,
  options: { reprint?: boolean; copy?: string | null } = {},
): PreviewDocumentTemplateRequest {
  return previewOf(toTemplate(values, type), type, options);
}

/** What to ask the server for a saved template (a version in the history). */
export function previewOf(
  template: DocumentTemplateOptions,
  type: Pick<DocumentTypeDto, 'key' | 'registered'>,
  options: { reprint?: boolean; copy?: string | null } = {},
): PreviewDocumentTemplateRequest {
  return {
    documentType: type.key,
    template,
    // Only a financial document has reprints.
    reprint: type.registered && options.reprint === true,
    copy: options.copy ?? null,
  };
}

/** The preview's title: "OP bills: preview", "OP bills: a reprint", "Standard, version 3". */
export function previewTitle(
  type: Pick<DocumentTypeDto, 'name'>,
  options: { reprint?: boolean; variant?: string; version?: number } = {},
): string {
  if (options.version !== undefined) {
    return `${options.variant ?? type.name}, version ${options.version}`;
  }
  return options.reprint ? `${type.name}: a reprint` : `${type.name}: preview`;
}
