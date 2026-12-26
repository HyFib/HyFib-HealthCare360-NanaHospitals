import { useQuery } from '@tanstack/react-query';
import { ReportParameterForm as SharedForm, type ReportParameterFormProps, type UseReportLookup } from '@hc360/ui';
import { analyticsQueries } from './api';

const useLookup: UseReportLookup = (kind, { facilityId, search, enabled }) =>
  useQuery({ ...analyticsQueries.lookup(kind, facilityId, search), enabled });

/** The report's inputs (shared with the executive dashboard, apps/executive), their choices from the analytics API. */
export function ReportParameterForm(props: Omit<ReportParameterFormProps, 'useLookup'>) {
  return <SharedForm {...props} useLookup={useLookup} />;
}
