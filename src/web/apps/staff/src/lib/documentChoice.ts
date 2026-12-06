import { queryOptions, useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { api } from './api';
import type { DocumentChoice } from './documents';

/**
 * The template variant and copy staff choose when they print a document (TPL-04). Mirrors
 * `GET /api/v1/print/templates/{type}`, which any member of staff may read. A choice is offered only where there is one
 * to make: two or more variants in use for the document at this facility, or two or more copies.
 */

/** A template variant the document may print with. */
export interface TemplateChoice {
  id: string;
  name: string;
  /** The type it is of: the document's own, or its kind's when the type has none of its own. */
  documentType: string;
  /** The one the document prints with when none is chosen. */
  isDefault: boolean;
  /** The facility's own, rather than every facility's. */
  forThisFacility: boolean;
}

/** A copy the document may print: its key, as the print request names it, and the label printed on it. */
export interface CopyChoice {
  key: string;
  label: string;
}

/** What staff choose from when they print a document of one type. */
export interface DocumentTemplateChoices {
  documentType: string;
  name: string;
  /** The variants in use, the default first. */
  variants: TemplateChoice[];
  copies: CopyChoice[];
  /** A financial document: its first print is the original, and every later print is marked as a reprint. */
  registered: boolean;
}

/** The key that prints every copy at once. */
export const ALL_COPIES = 'all';

export const documentChoiceQueries = {
  forType: (documentType: string) =>
    queryOptions({
      queryKey: ['print', 'templates', documentType] as const,
      queryFn: ({ signal }) =>
        api.get<DocumentTemplateChoices>(`/api/v1/print/templates/${encodeURIComponent(documentType)}`, { signal }),
      // Templates change seldom; a variant taken out of use since is refused by the server with a reason.
      staleTime: 5 * 60_000,
    }),
};

export type DocumentChoiceState = ReturnType<typeof useDocumentChoice>;

/**
 * The template and copy chosen for documents of `documentType`, with what there is to choose from. Until the choices
 * load, or if they cannot be read, the document prints with its defaults.
 */
export function useDocumentChoice(documentType: string | undefined) {
  const choices = useQuery({ ...documentChoiceQueries.forType(documentType ?? ''), enabled: Boolean(documentType) });
  const [template, setTemplate] = useState('');
  const [copy, setCopy] = useState('');
  const data = choices.data;
  const variants = data && Array.isArray(data.variants) ? data.variants : [];
  const copies = data && Array.isArray(data.copies) ? data.copies : [];
  // A choice no longer on offer (the variant was taken out of use) falls back to the default.
  const chosenTemplate = variants.some((v) => v.id === template && !v.isDefault) ? template : '';
  const chosenCopy = copy === ALL_COPIES || copies.some((c) => c.key === copy) ? copy : '';
  const choice: DocumentChoice = { template: chosenTemplate || undefined, copy: chosenCopy || undefined };
  return {
    choice,
    variants,
    copies,
    registered: data?.registered === true,
    template: chosenTemplate,
    setTemplate,
    copy: chosenCopy,
    setCopy,
    /** Two or more variants: staff choose which to print with. */
    offersTemplates: variants.length > 1,
    /** Two or more copies: staff choose which to print. */
    offersCopies: copies.length > 1,
  };
}

/** A copy's label as the list shows it: "Original for recipient" for "ORIGINAL FOR RECIPIENT". */
export function copyOptionLabel(copy: CopyChoice): string {
  return copy.label === copy.label.toUpperCase()
    ? copy.label.charAt(0) + copy.label.slice(1).toLowerCase()
    : copy.label;
}
