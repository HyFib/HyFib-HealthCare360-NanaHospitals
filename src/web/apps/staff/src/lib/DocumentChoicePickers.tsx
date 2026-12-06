import { Select } from '@fluentui/react-components';
import { ALL_COPIES, copyOptionLabel, type DocumentChoiceState } from './documentChoice';

/**
 * The template and copy pickers for one document, each shown only when there is a choice to make. The default
 * template and the template's usual copies print when nothing is chosen.
 */
export function DocumentChoicePickers({
  state,
  documentName,
  disabled = false,
}: {
  state: DocumentChoiceState;
  /** What the document is, for the pickers' accessible names: "bill" gives "Template for the bill". */
  documentName?: string;
  disabled?: boolean;
}) {
  const what = documentName ? ` for the ${documentName}` : '';
  const hasDefault = state.variants.some((v) => v.isDefault);
  return (
    <>
      {state.offersTemplates && (
        <Select
          aria-label={`Template${what}`}
          value={state.template}
          disabled={disabled}
          onChange={(_, data) => state.setTemplate(data.value)}
        >
          {!hasDefault && <option value="">Usual template</option>}
          {state.variants.map((variant) => (
            <option key={variant.id} value={variant.isDefault ? '' : variant.id}>
              {variant.isDefault ? `${variant.name} (usual)` : variant.name}
            </option>
          ))}
        </Select>
      )}
      {state.offersCopies && (
        <Select
          aria-label={`Copies${what}`}
          value={state.copy}
          disabled={disabled}
          onChange={(_, data) => state.setCopy(data.value)}
        >
          <option value="">Usual copies</option>
          {state.copies.map((copy) => (
            <option key={copy.key} value={copy.key}>
              {copyOptionLabel(copy)}
            </option>
          ))}
          <option value={ALL_COPIES}>All copies</option>
        </Select>
      )}
    </>
  );
}
