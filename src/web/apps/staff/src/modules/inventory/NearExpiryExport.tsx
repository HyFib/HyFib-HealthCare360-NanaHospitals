import { usePermission } from '@/lib/permissions';
import { ExportMenu } from '@/modules/analytics/ExportMenu';
import { STOCK_REPORT_READERS } from '@/modules/analytics/labels';

/**
 * Downloads a list of stock nearing its expiry as Excel, CSV or PDF, for those who may download the stock reports. The file
 * is the "Near-expiry and expired stock" report run with the list's own store and days and without what has already
 * expired, so it holds every batch of the list, also those the Pharmacy overview has no room for.
 */
export function NearExpiryExport({
  storeId,
  days,
  pharmaciesOnly,
  disabled,
}: {
  storeId?: string | null;
  days: number;
  /** With no store chosen, the active pharmacy stores rather than every store. */
  pharmaciesOnly?: boolean;
  disabled?: boolean;
}) {
  const canExport = usePermission(STOCK_REPORT_READERS);
  if (!canExport) {
    return null;
  }
  const parameters: Record<string, string> = { days: String(days), show: 'notYetExpired' };
  if (storeId) {
    parameters.storeId = storeId;
  } else if (pharmaciesOnly) {
    parameters.storeType = 'pharmacy';
  }
  return (
    <ExportMenu
      disabled={disabled}
      result={{
        reportId: 'near-expiry-stock',
        parameters,
        from: null,
        to: null,
        sort: null,
        desc: false,
        containsPatientIdentifiers: false,
        pdfNotice: null,
      }}
    />
  );
}
