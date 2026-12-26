import { Tab, TabList } from '@fluentui/react-components';
import { useMemo } from 'react';
import { EChart } from '@/lib/EChart';
import type { ReportChartData, ReportChartType } from './api';
import { reportChartOption } from './charts';
import { VIEW_ICONS } from './icons';
import { CHART_TYPE_LABELS } from './labels';

/** A report chart drawn with the shared ECharts wrapper. */
export function ReportChart({
  chart,
  title,
  height = 320,
  compact,
}: {
  chart: ReportChartData;
  title: string;
  height?: number;
  compact?: boolean;
}) {
  const option = useMemo(() => reportChartOption(chart, { compact }), [chart, compact]);
  const series = chart.series.map((s) => s.label).join(', ');
  return (
    <EChart
      option={option}
      height={height}
      ariaLabel={`${title}: ${series} by ${chart.categoryLabel.toLowerCase()}. The same figures are in the table.`}
    />
  );
}

/** Chart / table switch with icons; keyboard friendly (arrow keys move between views). */
export function ViewSwitcher({
  views,
  value,
  onChange,
  size = 'small',
}: {
  views: ReportChartType[];
  value: ReportChartType;
  onChange: (view: ReportChartType) => void;
  size?: 'small' | 'medium';
}) {
  return (
    <TabList
      size={size}
      selectedValue={value}
      onTabSelect={(_, data) => onChange(data.value as ReportChartType)}
      aria-label="Show as"
    >
      {views.map((view) => {
        const Icon = VIEW_ICONS[view];
        return (
          <Tab key={view} value={view} icon={<Icon />}>
            {CHART_TYPE_LABELS[view]}
          </Tab>
        );
      })}
    </TabList>
  );
}
