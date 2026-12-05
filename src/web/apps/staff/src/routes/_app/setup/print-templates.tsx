import { Caption1, makeStyles, Text, tokens } from '@fluentui/react-components';
import { PrintRegular } from '@fluentui/react-icons';
import { DataTable, Page, PageHeader, Section } from '@hc360/ui';
import { useQuery } from '@tanstack/react-query';
import { createFileRoute } from '@tanstack/react-router';
import { useState } from 'react';
import { usePermission } from '@/lib/permissions';
import { NoAccess } from '@/modules/admin/NoAccess';
import {
  documentTemplateQueries,
  orderedTypes,
  PRINT_TEMPLATES_PERMISSION,
  printsWithLabel,
  type DocumentTypeDto,
} from '@/modules/print-templates/api';
import { TemplateTypeDrawer } from '@/modules/print-templates/PrintTemplateEditor';

export const Route = createFileRoute('/_app/setup/print-templates')({
  component: PrintTemplatesPage,
});

const useStyles = makeStyles({
  muted: { color: tokens.colorNeutralForeground3 },
  // The name and what it covers wrap rather than being cut off on narrow screens.
  name: { display: 'flex', flexDirection: 'column', minWidth: 0, whiteSpace: 'normal' },
  type: { paddingLeft: '20px' },
});

/**
 * Print templates (Hospital setup, SRS HMS-04, TPL-01 to TPL-08): how each kind and type of document prints. Each has
 * named variants, for every facility or one; each save is a new version, one variant is the default at each facility,
 * and staff may choose another when they print. A type without a default of its own prints with its kind's.
 */
function PrintTemplatesPage() {
  const styles = useStyles();
  const allowed = usePermission(PRINT_TEMPLATES_PERMISSION);
  const catalog = useQuery({ ...documentTemplateQueries.catalog(), enabled: allowed });
  const [open, setOpen] = useState<string | null>(null);

  if (!allowed) {
    return (
      <Page>
        <PageHeader title="Print templates" />
        <NoAccess what="print templates" />
      </Page>
    );
  }

  const types = catalog.data ? orderedTypes(catalog.data.types) : undefined;
  const openType = open ? catalog.data?.types.find((t) => t.key === open) : undefined;
  const inUse = (t: DocumentTypeDto) => t.variants.filter((v) => v.isActive).length;

  return (
    <Page>
      <PageHeader
        title="Print templates"
        icon={<PrintRegular />}
        subtitle="How each document prints: the letterhead or your pre-printed stationery, margins, header and footer, sections, signatories and copies. Every save is a new version; documents printed after it follow it, and reprints of bills and receipts keep to the version their original was printed with."
      />
      <Section
        flush
        description={
          (catalog.data?.facilityCount ?? 0) > 1
            ? `Templates as ${catalog.data?.facilityName ?? 'this facility'} prints them: its own and every facility's.`
            : undefined
        }
      >
        <DataTable
          ariaLabel="Print templates"
          rows={types}
          loading={catalog.isLoading}
          error={catalog.error}
          onRetry={() => void catalog.refetch()}
          getRowId={(t) => t.key}
          onRowClick={(t) => setOpen(t.key)}
          columns={[
            {
              key: 'name',
              header: 'Documents',
              render: (t) => (
                <span className={`${styles.name} ${t.kind ? styles.type : ''}`}>
                  <Text weight="semibold">{t.name}</Text>
                  <Caption1 className={styles.muted}>{t.covers}</Caption1>
                </span>
              ),
            },
            { key: 'area', header: 'Area', width: 130, priority: 'low', render: (t) => t.area },
            {
              key: 'prints',
              header: 'Prints with',
              width: 240,
              render: (t) => printsWithLabel(t, catalog.data?.types ?? []),
            },
            {
              key: 'variants',
              header: 'Templates in use',
              width: 130,
              priority: 'low',
              render: (t) => (inUse(t) === 0 ? 'None of its own' : inUse(t)),
            },
          ]}
          emptyTitle="No print templates"
          emptyDescription="The server has no documents to set up."
        />
      </Section>
      {openType && catalog.data && (
        <TemplateTypeDrawer type={openType} catalog={catalog.data} onClose={() => setOpen(null)} />
      )}
    </Page>
  );
}
