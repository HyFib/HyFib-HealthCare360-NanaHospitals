import type {
  DeliveryStatus,
  DeliveryTrigger,
  ExportFormat,
  ExtractState,
  RecipientStatus,
  ReportCategory,
  ReportChartType,
  ScheduleFrequency,
  ScheduleRunStatus,
  Weekday,
  WidgetWidth,
} from './api';

/** Server permission names (docs/modules/analytics.md). */
export const ANALYTICS_PERMISSIONS = {
  misRead: 'analytics.mis.read',
  financeRead: 'analytics.finance.read',
  clinicalRead: 'analytics.clinical.read',
  pharmacyRead: 'analytics.pharmacy.read',
  pharmacyPatientsRead: 'analytics.pharmacy.patients.read',
  dashboardsManage: 'analytics.dashboards.manage',
  schedulesManage: 'analytics.schedules.manage',
  kpiTargetsManage: 'analytics.kpi_targets.manage',
} as const;

/** Any analytics reader: the server filters the catalogue per report. */
export const ANY_ANALYTICS: readonly string[] = [
  ANALYTICS_PERMISSIONS.misRead,
  ANALYTICS_PERMISSIONS.financeRead,
  ANALYTICS_PERMISSIONS.clinicalRead,
  ANALYTICS_PERMISSIONS.pharmacyRead,
  ANALYTICS_PERMISSIONS.pharmacyPatientsRead,
];

/**
 * Those the server gives the hospital's headline figures (KPIs) to: a reader of MIS, clinical or finance reports
 * (KpiService). A reader of the pharmacy's reports alone is refused them.
 */
export const KPI_READERS: readonly string[] = [
  ANALYTICS_PERMISSIONS.misRead,
  ANALYTICS_PERMISSIONS.clinicalRead,
  ANALYTICS_PERMISSIONS.financeRead,
];

/** Who opens and downloads the stock reports (the server's Audience.Stock): the pharmacy, MIS and accounts. */
export const STOCK_REPORT_READERS: readonly string[] = [
  ANALYTICS_PERMISSIONS.pharmacyRead,
  ANALYTICS_PERMISSIONS.misRead,
  ANALYTICS_PERMISSIONS.financeRead,
];

export const CATEGORY_ORDER: readonly ReportCategory[] = [
  'OutPatient',
  'InPatient',
  'Revenue',
  'Diagnostics',
  'Pharmacy',
  'SpecialtyCare',
  'Quality',
  'Experience',
  'People',
  'Statutory',
  'Purchase',
  'Sales',
  'Margin',
  'Tax',
  'Mis',
  'Indent',
  'Stock',
];

export const CATEGORY_LABELS: Record<ReportCategory, string> = {
  OutPatient: 'Out-patient',
  InPatient: 'In-patient and beds',
  Revenue: 'Revenue and collections',
  Diagnostics: 'Laboratory and radiology',
  Pharmacy: 'Pharmacy and stores',
  SpecialtyCare: 'OT, dialysis and blood bank',
  Quality: 'Quality and safety',
  Experience: 'Patient experience',
  People: 'People',
  Statutory: 'Tax, payroll and claims',
  Purchase: 'Pharmacy: purchase',
  Sales: 'Pharmacy: sales',
  Margin: 'Pharmacy: margin',
  Tax: 'Pharmacy: tax',
  Mis: 'Pharmacy: MIS',
  Indent: 'Pharmacy: indent',
  Stock: 'Pharmacy: stock',
};

export const CHART_TYPES: readonly ReportChartType[] = ['Bar', 'StackedBar', 'Line', 'Area', 'Pie', 'Table', 'Summary'];

export const CHART_TYPE_LABELS: Record<ReportChartType, string> = {
  Bar: 'Bars',
  StackedBar: 'Stacked bars',
  Line: 'Line',
  Area: 'Area',
  Pie: 'Pie',
  Table: 'Table',
  Summary: 'Headline figures',
};

/** The period keys every report shares (mirrors the server's ReportPeriods; the catalogue sends the same list). */
export const CUSTOM_PERIOD = 'custom';

export const PERIOD_PRESETS: readonly { value: string; label: string }[] = [
  { value: 'today', label: 'Today' },
  { value: 'yesterday', label: 'Yesterday' },
  { value: 'last7Days', label: 'Last 7 days' },
  { value: 'last30Days', label: 'Last 30 days' },
  { value: 'thisWeek', label: 'This week' },
  { value: 'lastWeek', label: 'Last week' },
  { value: 'thisMonth', label: 'This month' },
  { value: 'lastMonth', label: 'Last month' },
  { value: 'thisQuarter', label: 'This quarter' },
  { value: 'lastQuarter', label: 'Last quarter' },
  { value: 'thisFinancialYear', label: 'This financial year' },
  { value: 'lastFinancialYear', label: 'Last financial year' },
  { value: CUSTOM_PERIOD, label: 'Custom dates' },
];

export const DEFAULT_PERIOD = 'thisMonth';

export const WEEKDAYS: readonly Weekday[] = [
  'Monday',
  'Tuesday',
  'Wednesday',
  'Thursday',
  'Friday',
  'Saturday',
  'Sunday',
];

/** Day-of-month value that means "the last day of the month". */
export const LAST_DAY_OF_MONTH = 31;

/** How often an e-mail can go. */
export const FREQUENCIES: readonly ScheduleFrequency[] = ['Daily', 'Weekly', 'Monthly'];

/** How often a BI extract can be refreshed. */
export const EXTRACT_FREQUENCIES: readonly ScheduleFrequency[] = ['Hourly', 'Daily', 'Weekly', 'Monthly'];

/** The period a BI extract covers until one is chosen, as the server sets it: enough history for a BI report's trends. */
export const EXTRACT_DEFAULT_PERIOD = 'thisFinancialYear';

/** The longest extract file name (without ".csv"), as the server allows. */
export const MAX_EXTRACT_NAME_LENGTH = 64;

export const FREQUENCY_LABELS: Record<ScheduleFrequency, string> = {
  Hourly: 'Every hour',
  Daily: 'Every day',
  Weekly: 'Every week',
  Monthly: 'Every month',
};

export const FORMAT_LABELS: Record<ExportFormat, string> = {
  Xlsx: 'Excel workbook (.xlsx)',
  Csv: 'CSV file (.csv)',
  Pdf: 'PDF, print-ready (.pdf)',
};

/** File name extension of each export format (the server names its files the same way). */
export const FORMAT_EXTENSIONS: Record<ExportFormat, string> = { Xlsx: 'xlsx', Csv: 'csv', Pdf: 'pdf' };

export const RUN_STATUS_LABELS: Record<ScheduleRunStatus, string> = {
  Succeeded: 'Sent',
  Failed: 'Failed',
  Skipped: 'Skipped',
};

export const DELIVERY_STATUS_LABELS: Record<DeliveryStatus, string> = {
  Generating: 'Generating',
  Ready: 'Ready',
  Failed: 'Failed',
  Skipped: 'Skipped',
};

export const DELIVERY_TRIGGER_LABELS: Record<DeliveryTrigger, string> = {
  Scheduled: 'On schedule',
  Manual: 'Sent now',
};

export const EXTRACT_TRIGGER_LABELS: Record<DeliveryTrigger, string> = {
  Scheduled: 'On schedule',
  Manual: 'Refreshed now',
};

export const EXTRACT_STATE_LABELS: Record<ExtractState, string> = {
  Waiting: 'Waiting for the first refresh',
  Fresh: 'Up to date',
  Late: 'Late',
  Failing: 'Not refreshing',
  Paused: 'Paused',
};

export const EXTRACT_STATE_TONES: Record<ExtractState, 'success' | 'warning' | 'danger' | 'informative' | 'subtle'> = {
  Waiting: 'informative',
  Fresh: 'success',
  Late: 'warning',
  Failing: 'danger',
  Paused: 'subtle',
};

export const RECIPIENT_STATUS_LABELS: Record<RecipientStatus, string> = {
  Pending: 'Waiting to send',
  Sent: 'Sent',
  Cancelled: 'Not sent',
};

export const WIDGET_WIDTHS: readonly { value: WidgetWidth; label: string }[] = [
  { value: 1, label: 'Small' },
  { value: 2, label: 'Medium' },
  { value: 4, label: 'Full width' },
];

/** Most-used reports, offered as shortcuts on the executive dashboard (only those the user may open are shown). */
export const FEATURED_REPORTS: readonly string[] = [
  'op-census',
  'bed-occupancy',
  'revenue-by-department',
  'daily-revenue',
  'lab-volume-tat',
  'discharge-outcomes',
  'outstanding-ageing',
  'feedback-nps',
];

export const PAGE_SIZES: readonly number[] = [25, 50, 100, 200];
export const DEFAULT_PAGE_SIZE = 50;
