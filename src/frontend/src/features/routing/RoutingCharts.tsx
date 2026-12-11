import { useEffect, useMemo, useRef } from 'react';
import * as echarts from 'echarts/core';
import { BarChart } from 'echarts/charts';
import { GridComponent, LegendComponent, TooltipComponent } from 'echarts/components';
import { CanvasRenderer } from 'echarts/renderers';
import type { EChartsCoreOption } from 'echarts/core';
import type { InstanceRoutingStatsDto } from '../../shared/types';

echarts.use([BarChart, GridComponent, LegendComponent, TooltipComponent, CanvasRenderer]);

const MUTED = '#94a3b8';
const GRID_LINE = '#1f2a3c';
const AXIS_LINE = '#334155';

export const shortInstanceId = (id: string) => id.replace(/^inst-/i, '').slice(0, 6);
export const instanceLabel = (i: InstanceRoutingStatsDto) => `${i.nodeId} · inst-${shortInstanceId(i.instanceId)}`;

function baseOption(labels: string[], yName: string, series: object[]): EChartsCoreOption {
  return {
    animation: false,
    backgroundColor: 'transparent',
    textStyle: { color: MUTED, fontFamily: 'Inter, system-ui, sans-serif' },
    grid: { left: 48, right: 12, top: 36, bottom: 44 },
    legend: { top: 0, right: 0, textStyle: { color: MUTED }, itemWidth: 10, itemHeight: 10 },
    tooltip: {
      trigger: 'axis',
      axisPointer: { type: 'shadow' },
      backgroundColor: '#111827',
      borderColor: AXIS_LINE,
      textStyle: { color: '#e2e8f0', fontSize: 12 },
    },
    xAxis: {
      type: 'category',
      data: labels,
      axisLine: { lineStyle: { color: AXIS_LINE } },
      axisLabel: { color: MUTED, fontSize: 10, interval: 0, hideOverlap: true },
    },
    yAxis: {
      type: 'value',
      name: yName,
      nameTextStyle: { color: MUTED, align: 'left' },
      axisLabel: { color: MUTED },
      splitLine: { lineStyle: { color: GRID_LINE } },
    },
    series,
  };
}

const bar = (name: string, data: Array<number | null>, color: string) => ({
  name, type: 'bar', data, barMaxWidth: 28, itemStyle: { color, borderRadius: [3, 3, 0, 0] },
});

function BarPanel({ title, option, empty }: { title: string; option: EChartsCoreOption; empty: boolean }) {
  const hostRef = useRef<HTMLDivElement>(null);
  const chartRef = useRef<echarts.ECharts | null>(null);

  // Init/dispose once per mount (StrictMode mounts twice: the cleanup disposes the first instance).
  useEffect(() => {
    const host = hostRef.current;
    if (!host) return undefined;
    const chart = echarts.init(host);
    chartRef.current = chart;
    const observer = new ResizeObserver(() => chart.resize());
    observer.observe(host);
    return () => {
      observer.disconnect();
      chart.dispose();
      chartRef.current = null;
    };
  }, []);

  useEffect(() => {
    chartRef.current?.setOption(option, true);
  }, [option]);

  return (
    <figure className="chart-box">
      <figcaption>{title}</figcaption>
      <div className="charts">
        <div ref={hostRef} className="chart" />
        {empty && <p className="chart-empty muted small">No instances to chart yet.</p>}
      </div>
    </figure>
  );
}

export function RoutingCharts({ instances }: { instances: InstanceRoutingStatsDto[] }) {
  const shareOption = useMemo(() => baseOption(
    instances.map(instanceLabel), 'count',
    [
      bar('Requests', instances.map((i) => i.totalRequests), '#38bdf8'),
      bar('Errors', instances.map((i) => i.totalErrors), '#ef4444'),
    ],
  ), [instances]);

  const latencyOption = useMemo(() => baseOption(
    instances.map(instanceLabel), 'ms',
    [
      bar('EWMA', instances.map((i) => i.ewmaLatencyMs), '#2dd4bf'),
      bar('P50', instances.map((i) => i.p50LatencyMs), '#60a5fa'),
      bar('P95', instances.map((i) => i.p95LatencyMs), '#f59e0b'),
    ],
  ), [instances]);

  return (
    <div className="charts-row">
      <BarPanel title="Traffic share" option={shareOption} empty={instances.length === 0} />
      <BarPanel title="Latency (ms)" option={latencyOption} empty={instances.length === 0} />
    </div>
  );
}
