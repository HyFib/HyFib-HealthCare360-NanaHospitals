import { ReceiptRegular } from '@fluentui/react-icons';
import { ErrorState, LoadingState, Page, PageHeader } from '@hc360/ui';
import { useQuery } from '@tanstack/react-query';
import { createFileRoute } from '@tanstack/react-router';
import { RequirePermission } from '@/modules/hr/shared/NoAccess';
import { gstRegistrationQuery } from '@/modules/pharmacy/gstRegistration';
import { GstRegistrationForm } from '@/modules/pharmacy/GstRegistrationForm';
import { PHARMACY_PERMISSIONS } from '@/modules/pharmacy/permissions';

export const Route = createFileRoute('/_app/pharmacy/gst-registration')({
  component: () => (
    <RequirePermission permission={PHARMACY_PERMISSIONS.gstConfigure} what="the pharmacy's GST registration">
      <GstRegistrationPage />
    </RequirePermission>
  ),
});

function GstRegistrationPage() {
  const saved = useQuery({ ...gstRegistrationQuery(), refetchOnWindowFocus: false });
  return (
    <Page maxWidth={900}>
      <PageHeader
        title="Pharmacy GST registration"
        subtitle="The pharmacy's own GSTIN, the names its tax invoices print, and the day it starts selling under them."
        icon={<ReceiptRegular />}
      />
      {saved.data ? (
        <GstRegistrationForm key={saved.dataUpdatedAt} view={saved.data} />
      ) : saved.error ? (
        <ErrorState error={saved.error} onRetry={() => void saved.refetch()} />
      ) : (
        <LoadingState />
      )}
    </Page>
  );
}
