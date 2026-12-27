/**
 * Reports of the catalogue (docs/modules/analytics.md) as the server sends them: the staff app's report screens and the
 * executive dashboard reached from outside the hospital both show them. Enums are strings, a DateOnly is "yyyy-MM-dd" and
 * money is in rupees.
 */

export type ReportCategory =
  | 'OutPatient'
  | 'InPatient'
  | 'Revenue'
  | 'Diagnostics'
  | 'Pharmacy'
  | 'SpecialtyCare'
  | 'Quality'
  | 'Experience'
  | 'People'
  | 'Statutory'
  | 'Purchase'
  | 'Sales'
  | 'Margin'
  | 'Tax'
  | 'Mis'
  | 'Indent'
  | 'Stock';
export type ReportValueType =
  'Text' | 'Integer' | 'Decimal' | 'Money' | 'Percent' | 'Days' | 'Minutes' | 'Date' | 'DateTime' | 'Month';
export type ReportParameterKind =
  | 'Period'
  | 'Facility'
  | 'Department'
  | 'Practitioner'
  | 'Payer'
  | 'Ward'
  | 'Store'
  | 'Theatre'
  | 'Vendor'
  | 'Item'
  | 'Manufacturer'
  | 'Choice'
  | 'Number';
export type ReportChartType = 'Bar' | 'StackedBar' | 'Line' | 'Area' | 'Pie' | 'Table' | 'Summary';

export interface ReportChoice {
  value: string;
  label: string;
}

export interface ReportParameter {
  key: string;
  label: string;
  kind: ReportParameterKind;
  required: boolean;
  defaultValue: string | null;
  choices: ReportChoice[] | null;
  min: number | null;
  max: number | null;
  hint: string | null;
}

export interface ReportColumn {
  key: string;
  label: string;
  type: ReportValueType;
  isPatientIdentifier: boolean;
}

export interface ReportChartHint {
  type: ReportChartType;
  categoryKey: string;
  seriesKeys: string[];
  timeSeries: boolean;
  topN: number;
}

export interface ReportCatalogueItem {
  id: string;
  title: string;
  category: ReportCategory;
  categoryLabel: string;
  description: string;
  definition: string;
  parameters: ReportParameter[];
  columns: ReportColumn[];
  chart: ReportChartHint | null;
  containsPatientIdentifiers: boolean;
  canSchedule: boolean;
  maxDays: number;
}

export interface PeriodPreset {
  value: string;
  label: string;
}

export type CellValue = string | number | boolean | null;

export interface ReportFigure {
  key: string;
  label: string;
  value: CellValue;
  type: ReportValueType;
}

export interface ReportChartSeries {
  key: string;
  label: string;
  type: ReportValueType;
  values: (number | null)[];
}

export interface ReportChartData {
  type: ReportChartType;
  categoryKey: string;
  categoryLabel: string;
  categoryType: ReportValueType;
  categories: string[];
  series: ReportChartSeries[];
  timeSeries: boolean;
  keys: (string | null)[] | null;
}

export interface ReportDrillDown {
  reportId: string;
  parameterKey: string;
  label: string;
  parameters: Record<string, string> | null;
}

export interface ReportFilter {
  label: string;
  value: string;
}

export interface ReportResult {
  reportId: string;
  title: string;
  category: ReportCategory;
  from: string | null;
  to: string | null;
  facilityName: string;
  filters: ReportFilter[];
  parameters: Record<string, string>;
  columns: ReportColumn[];
  rows: CellValue[][];
  rowKeys: (string | null)[] | null;
  totals: CellValue[] | null;
  summary: ReportFigure[];
  chart: ReportChartData | null;
  drillDown: ReportDrillDown | null;
  notes: string[];
  page: number;
  pageSize: number;
  totalRows: number;
  truncated: boolean;
  sort: string | null;
  desc: boolean;
  generatedAt: string;
  dataSource: string;
  containsPatientIdentifiers: boolean;
  /** Set when the report is longer than a PDF holds: what the PDF leaves out (the Excel file has every row). */
  pdfNotice: string | null;
}

/** Report inputs by parameter key (period, from, to, facilityId, departmentId, groupBy…). */
export type ReportInputs = Record<string, string>;

export type LookupKind =
  | 'facilities'
  | 'departments'
  | 'practitioners'
  | 'payers'
  | 'wards'
  | 'stores'
  | 'theatres'
  | 'vendors'
  | 'items'
  | 'manufacturers';
