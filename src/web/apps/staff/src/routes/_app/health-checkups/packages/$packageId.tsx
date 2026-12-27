import { EmptyState, ErrorState, LoadingState, Page, PageHeader, Section } from '@hc360/ui';
import { useQuery } from '@tanstack/react-query';
import { createFileRoute, useNavigate } from '@tanstack/react-router';
import { usePermission } from '@/lib/permissions';
import { checkupQueries } from '@/modules/health-checkups/api';
import { PackageForm } from '@/modules/health-checkups/PackageForm';
import { PackageView } from '@/modules/health-checkups/PackageView';

export const Route = createFileRoute('/_app/health-checkups/packages/$packageId')({
  component: PackageEditorPage,
});

/** Create ("new") or edit a health package; read-only for whoever may book check-ups but not edit packages. */
function PackageEditorPage() {
  const { packageId } = Route.useParams();
  const navigate = useNavigate();
  const isNew = packageId === 'new';
  const canEdit = usePermission('healthcheck.packages.manage');
  const pkg = useQuery({ ...checkupQueries.package(packageId), enabled: !isNew });
  const toList = () => void navigate({ to: '/health-checkups/packages' });

  if (isNew && !canEdit) {
    return (
      <Page maxWidth={900}>
        <PageHeader
          title="New health package"
          breadcrumbs={[{ label: 'Health packages', onClick: toList }, { label: 'New' }]}
        />
        <Section>
          <EmptyState
            title="You don't have access to edit health packages"
            description="Ask your administrator to add editing packages to your role if you need it for your work."
          />
        </Section>
      </Page>
    );
  }
  if (!isNew && pkg.isLoading) {
    return <LoadingState />;
  }
  if (!isNew && (pkg.error || !pkg.data)) {
    return (
      <Page maxWidth={900}>
        <ErrorState error={pkg.error} onRetry={() => void pkg.refetch()} />
      </Page>
    );
  }

  return (
    <Page maxWidth={1200}>
      <PageHeader
        title={isNew ? 'New health package' : (pkg.data?.name ?? 'Health package')}
        subtitle={isNew ? 'Code, price, who it is for, and the tests and consultations it includes.' : pkg.data?.code}
        breadcrumbs={[
          { label: 'Health packages', onClick: toList },
          { label: isNew ? 'New' : (pkg.data?.code ?? 'Package') },
        ]}
      />
      {!canEdit && pkg.data ? (
        <PackageView pkg={pkg.data} />
      ) : (
        <PackageForm
          key={isNew ? 'new' : packageId}
          pkg={isNew ? null : (pkg.data ?? null)}
          onSaved={(saved) => {
            if (isNew) {
              void navigate({
                to: '/health-checkups/packages/$packageId',
                params: { packageId: saved.id },
                replace: true,
              });
            }
          }}
        />
      )}
    </Page>
  );
}
