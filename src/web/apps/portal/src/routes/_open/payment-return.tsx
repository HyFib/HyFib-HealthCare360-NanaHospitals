import { useSession } from '@hc360/core';
import { useQuery } from '@tanstack/react-query';
import { createFileRoute, useNavigate } from '@tanstack/react-router';
import { useEffect } from 'react';
import { ButtonLink } from '@/components/links';
import { PortalPage } from '@/components/PortalPage';
import { Notice, PageSpinner } from '@/components/States';
import { useT } from '@/i18n';
import { latestPayment } from '@/lib/payments';

/**
 * Where the payment gateway sends the patient back after its own (hosted) payment page: the gateway has one return
 * address for the whole hospital (`integrations.payment.paymentLinkCallbackUrl`). Nothing about the payment was kept in
 * the browser: the page asks the server which payment the patient started last, within the hour, and opens that bill
 * or appointment, whose page confirms the payment with the gateway. That works in a new tab too, as when the phone
 * closed the browser while the patient was in a UPI app. Anyone else (not signed in here, or with nothing started here
 * within the hour, such as a patient who paid a link the hospital sent by SMS) is thanked: the gateway's webhook
 * records their payment anyway.
 */
export const Route = createFileRoute('/_open/payment-return')({
  component: PaymentReturnPage,
});

function PaymentReturnPage() {
  const t = useT();
  const navigate = useNavigate();
  const patient = useSession((s) => s.status === 'authenticated' && s.user?.type === 'patient');
  const latest = useQuery({
    queryKey: ['portal', 'payments', 'latest'],
    queryFn: ({ signal }) => latestPayment(signal),
    enabled: patient,
    retry: 1,
    // Asked once each time the gateway sends the patient here, never again while the page is open.
    staleTime: Infinity,
    gcTime: 0,
    refetchOnWindowFocus: false,
    refetchOnReconnect: false,
  });
  const payment = latest.data;

  useEffect(() => {
    if (payment?.kind === 'Bill') {
      void navigate({
        to: '/bills/$billId',
        params: { billId: payment.billId },
        search: { payment: payment.orderRowId },
        replace: true,
      });
    } else if (payment?.kind === 'Appointment') {
      void navigate({
        to: '/appointments/$appointmentId',
        params: { appointmentId: payment.appointmentId },
        search: { returned: true },
        replace: true,
      });
    }
  }, [navigate, payment]);

  if (payment || (patient && latest.isPending)) {
    return <PageSpinner label={t('payment.return.opening')} />;
  }
  return (
    <PortalPage title={t('payment.return.title')} width="narrow">
      <Notice intent="success">{t('payment.return.body')}</Notice>
      <ButtonLink appearance="primary" to="/bills">
        {t('nav.bills')}
      </ButtonLink>
    </PortalPage>
  );
}
