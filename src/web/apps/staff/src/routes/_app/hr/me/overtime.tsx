import { Button, Caption1, Text } from '@fluentui/react-components';
import { ClockAlarmRegular, DismissRegular } from '@fluentui/react-icons';
import { formatDateOnly, formatDateTime } from '@hc360/core';
import { ConfirmDialog, DataTable, Section, useNotify } from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute } from '@tanstack/react-router';
import { useState } from 'react';
import { hrApi, hrKeys, hrQueries, type OvertimeRequestDto } from '@/modules/hr/api';
import { overtimeCategoryLabel, overtimeLocationLabel } from '@/modules/hr/labels';
import { canCancelOvertime, overtimeTimes, paidWith } from '@/modules/hr/overtime';
import { OvertimeApplyForm } from '@/modules/hr/OvertimeApplyForm';
import { OvertimeEvidence } from '@/modules/hr/OvertimeEvidence';
import { OvertimeStages, OvertimeStatusBadge } from '@/modules/hr/OvertimeTable';
import { SelfServicePage } from '@/modules/hr/SelfServicePage';
import { formatMinutes } from '@/modules/hr/shared/dates';
import { Stack } from '@/modules/hr/shared/layout';

export const Route = createFileRoute('/_app/hr/me/overtime')({
  component: MyOvertimePage,
});

function MyOvertimePage() {
  return (
    <SelfServicePage
      title="My overtime"
      subtitle="Apply for overtime here, and press OT-In and OT-Out on the attendance reader. It is approved by Operations and then by HR."
      icon={<ClockAlarmRegular />}
      maxWidth={1300}
    >
      {() => <MyOvertime />}
    </SelfServicePage>
  );
}

function MyOvertime() {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [page, setPage] = useState(1);
  const [withdrawing, setWithdrawing] = useState<OvertimeRequestDto | null>(null);
  const requests = useQuery(hrQueries.myOvertime(page));

  const withdraw = useMutation({
    mutationFn: (id: string) => hrApi.myCancelOvertime(id),
    onSuccess: () => {
      setWithdrawing(null);
      notify.success('Request withdrawn');
      void queryClient.invalidateQueries({ queryKey: hrKeys.me });
      void queryClient.invalidateQueries({ queryKey: hrKeys.overtime });
    },
    onError: (error) => notify.error(error, 'Could not withdraw the request'),
  });

  return (
    <>
      <Stack gap={16}>
        <Section title="Apply for overtime">
          <OvertimeApplyForm
            submit={async (request) => {
              await hrApi.myRaiseOvertime(request);
              notify.success('Overtime request sent', 'Operations decides first, then HR.');
              void queryClient.invalidateQueries({ queryKey: hrKeys.me });
              void queryClient.invalidateQueries({ queryKey: hrKeys.overtime });
              setPage(1);
            }}
          />
        </Section>
        <Section title="My requests" flush>
          <DataTable
            ariaLabel="My overtime requests"
            rows={requests.data?.items}
            loading={requests.isLoading}
            error={requests.error}
            onRetry={() => void requests.refetch()}
            getRowId={(r) => r.id}
            columns={[
              {
                key: 'day',
                header: 'Overtime',
                render: (r) => (
                  <span>
                    <Text weight="semibold">{formatDateOnly(r.workDate)}</Text>
                    <Caption1 block>{overtimeTimes(r)}</Caption1>
                    <Caption1 block>{formatMinutes(r.minutes)} asked</Caption1>
                  </span>
                ),
              },
              {
                key: 'what',
                header: 'What for',
                render: (r) => (
                  <span>
                    <Text>{overtimeCategoryLabel[r.category]}</Text>
                    <Caption1 block>
                      {overtimeLocationLabel[r.location]}
                      {r.place ? `: ${r.place}` : ''}
                    </Caption1>
                    <Caption1 block>{r.reason}</Caption1>
                    <Caption1 block>Asked {formatDateTime(r.requestedAt)}</Caption1>
                  </span>
                ),
              },
              {
                key: 'status',
                header: 'Decisions',
                render: (r) => (
                  <span>
                    <OvertimeStatusBadge status={r.status} />
                    <OvertimeStages request={r} />
                    {paidWith(r) && <Caption1 block>{paidWith(r)}</Caption1>}
                  </span>
                ),
              },
              {
                key: 'evidence',
                header: 'What the reader shows',
                render: (r) => <OvertimeEvidence request={r} />,
              },
            ]}
            rowActions={(r) =>
              canCancelOvertime(r) ? (
                <Button size="small" icon={<DismissRegular />} onClick={() => setWithdrawing(r)}>
                  Cancel request
                </Button>
              ) : null
            }
            emptyTitle="No overtime requests yet"
            emptyDescription="Apply when you have worked, or are about to work, beyond your shift."
            page={page}
            pageSize={25}
            totalCount={requests.data?.totalCount}
            onPageChange={setPage}
          />
        </Section>
      </Stack>
      <ConfirmDialog
        open={withdrawing !== null}
        title="Cancel this overtime request?"
        confirmLabel="Cancel request"
        cancelLabel="Keep it"
        busy={withdraw.isPending}
        onConfirm={() => withdrawing && withdraw.mutate(withdrawing.id)}
        onCancel={() => setWithdrawing(null)}
      >
        {withdrawing ? `${formatDateOnly(withdrawing.workDate)}, ${overtimeTimes(withdrawing)}.` : null}
      </ConfirmDialog>
    </>
  );
}
