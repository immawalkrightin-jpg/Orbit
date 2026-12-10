import { useEffect, useRef } from 'react';
import * as echarts from 'echarts/core';
import { LineChart } from 'echarts/charts';
import { GridComponent, LegendComponent, TooltipComponent } from 'echarts/components';
import { CanvasRenderer } from 'echarts/renderers';
import { utcMs } from '../../shared/api';
import type { TelemetrySampleDto } from '../../shared/types';

echarts.use([LineChart, GridComponent, LegendComponent, TooltipComponent, CanvasRenderer]);

// Canvas cannot read CSS variables, so the palette mirrors styles.css.
const C = {
  text: '#94a3b8',
  grid: '#1e293b',
  axis: '#334155',
  tooltipBg: '#0f172a',
  cpu: '#38bdf8',
  mem: '#a78bfa',
  rtt: '#2dd4bf',
};

const base = (unit: string, max?: number): echarts.EChartsCoreOption => ({
  animation: false,
  backgroundColor: 'transparent',
  textStyle: { color: C.text, fontFamily: 'inherit' },
  grid: { left: 44, right: 16, top: 32, bottom: 28 },
  legend: { top: 0, right: 0, textStyle: { color: C.text }, itemWidth: 14, itemHeight: 3, icon: 'rect' },
  tooltip: {
    trigger: 'axis',
    backgroundColor: C.tooltipBg,
    borderColor: C.axis,
    textStyle: { color: '#e2e8f0' },
    valueFormatter: (v: unknown) => (typeof v === 'number' ? `${v.toFixed(1)} ${unit}` : '–'),
  },
  xAxis: {
    type: 'time',
    axisLine: { lineStyle: { color: C.axis } },
    axisLabel: { color: C.text, hideOverlap: true },
    splitLine: { show: false },
  },
  yAxis: {
    type: 'value',
    min: 0,
    max,
    axisLabel: { color: C.text, formatter: `{value}${unit === '%' ? '%' : ''}` },
    splitLine: { lineStyle: { color: C.grid } },
  },
});

const line = (name: string, color: string, data: [number, number | null][]) => ({
  name,
  type: 'line',
  data,
  showSymbol: false,
  connectNulls: false,
  lineStyle: { width: 2, color },
  itemStyle: { color },
  areaStyle: { color, opacity: 0.08 },
});

export function TelemetryCharts({ samples }: { samples: TelemetrySampleDto[] }) {
  const usageEl = useRef<HTMLDivElement>(null);
  const rttEl = useRef<HTMLDivElement>(null);
  const charts = useRef<{ usage: echarts.ECharts; rtt: echarts.ECharts } | null>(null);

  useEffect(() => {
    if (!usageEl.current || !rttEl.current) return;
    const usage = echarts.init(usageEl.current, undefined, { renderer: 'canvas' });
    const rtt = echarts.init(rttEl.current, undefined, { renderer: 'canvas' });
    usage.setOption(base('%', 100));
    rtt.setOption(base('ms'));
    charts.current = { usage, rtt };

    const observer = new ResizeObserver(() => {
      usage.resize();
      rtt.resize();
    });
    observer.observe(usageEl.current);
    observer.observe(rttEl.current);

    return () => {
      observer.disconnect();
      charts.current = null;
      usage.dispose();
      rtt.dispose();
    };
  }, []);

  useEffect(() => {
    const current = charts.current;
    if (!current) return;
    const points = samples.map((s) => {
      const total = s.usedRamMb + s.availableRamMb;
      return {
        t: utcMs(s.capturedAtUtc),
        cpu: s.cpuUsagePercent,
        mem: total > 0 ? (s.usedRamMb / total) * 100 : null,
        rtt: s.rttMs,
      };
    });
    current.usage.setOption({
      series: [
        line('CPU %', C.cpu, points.map((p) => [p.t, p.cpu])),
        line('Memory %', C.mem, points.map((p) => [p.t, p.mem])),
      ],
    });
    current.rtt.setOption({ series: [line('TCP RTT (ms)', C.rtt, points.map((p) => [p.t, p.rtt]))] });
  }, [samples]);

  return (
    <div className="charts">
      <figure className="chart-box">
        <figcaption>CPU &amp; memory</figcaption>
        <div ref={usageEl} className="chart" />
      </figure>
      <figure className="chart-box">
        <figcaption>TCP RTT</figcaption>
        <div ref={rttEl} className="chart" />
      </figure>
      {samples.length === 0 && <p className="muted chart-empty">Waiting for telemetry…</p>}
    </div>
  );
}
