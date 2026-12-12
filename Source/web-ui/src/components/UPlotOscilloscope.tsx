import React, { useEffect, useMemo, useRef, useState } from 'react';
import uPlot from 'uplot';
import { CHANNELS, ChannelMeta, Sample } from '../types';
import { attachPlotInteractions } from '../utils/plotInteractions';
import type { ThermalFitPhase, ThermalFitPrediction } from '../utils/thermalFit';
import { Pause, Play, Maximize2, Minimize2, RotateCcw } from 'lucide-react';

export type LayoutMode = 'triple' | 'dual' | 'single';

export interface ScopePrefs {
  layout: LayoutMode;
  windowS: number;
  enabled: Record<string, boolean>;
}

export function defaultScopePrefs(): ScopePrefs {
  const enabled: Record<string, boolean> = {};
  CHANNELS.forEach((c) => (enabled[c.key] = c.defaultOn));
  return { layout: 'triple', windowS: 0, enabled };
}

interface Props {
  samples: Sample[];
  dark: boolean;
  fullscreen: boolean;
  prefs: ScopePrefs;
  onChangePrefs: (next: ScopePrefs) => void;
  onToggleFullscreen: () => void;
  onSwitchPreview?: () => void;
  thermalFit?: ThermalFitPrediction;
  thermalFitMessage?: string;
  thermalFitPhase?: ThermalFitPhase;
  thermalFitAnchor?: number;
  thermalTargets?: { coil: number; mos: number };
  preserveThermalFitZoom?: boolean;
  onRunThermalFit?: () => boolean;
  onClearThermalFit?: () => void;
}

const WINDOWS = [
  { label: '5s', value: 5 },
  { label: '10s', value: 10 },
  { label: '30s', value: 30 },
  { label: '60s', value: 60 },
  { label: '全部', value: 0 }
];

interface PaneProps {
  title: string;
  yLabel: string;
  yBounds: [number, number] | null;
  channels: ChannelMeta[];
  data: uPlot.AlignedData;
  dark: boolean;
  sync: uPlot.SyncPubSub;
  resetSignal: number;
  isLast: boolean;
  autoLoadRanges: [number, number][];
  showLiveLine: boolean;
  thermalFit: ThermalFitTrace[];
  thermalFitTime?: number;
  thermalTargets: ThermalTarget[];
}

function drawRoundedRect(ctx: CanvasRenderingContext2D, x: number, y: number, w: number, h: number, r: number) {
  ctx.beginPath();
  ctx.moveTo(x + r, y);
  ctx.lineTo(x + w - r, y);
  ctx.quadraticCurveTo(x + w, y, x + w, y + r);
  ctx.lineTo(x + w, y + h - r);
  ctx.quadraticCurveTo(x + w, y + h, x + w - r, y + h);
  ctx.lineTo(x + r, y + h);
  ctx.quadraticCurveTo(x, y + h, x, y + h - r);
  ctx.lineTo(x, y + r);
  ctx.quadraticCurveTo(x, y, x + r, y);
  ctx.closePath();
}

const LIVE_LINE_PRIORITY = ['torque', 'current', 'speed', 'brakeV', 'targetTorque'];

const THERMAL_FIT_CHANNELS = [
  { key: 'motorC', source: 'coil', label: '线圈预计', targetLabel: '目标', dark: '#c4b5fd', light: '#6d28d9' },
  { key: 'mosC', source: 'mos', label: 'MOS 预计', targetLabel: 'MOS 目标', dark: '#fbbf24', light: '#b45309' },
] as const;

function thermalFitTraces(prediction?: ThermalFitPrediction) {
  return THERMAL_FIT_CHANNELS.flatMap(channel => {
    const fit = prediction?.[channel.source];
    return fit ? [{ ...channel, fit }] : [];
  });
}

type ThermalFitTrace = ReturnType<typeof thermalFitTraces>[number];
type ThermalTarget = typeof THERMAL_FIT_CHANNELS[number] & { c: number };

function drawThermalFit(plot: uPlot, traces: ThermalFitTrace[], tEq: number | undefined, targets: ThermalTarget[], dark: boolean) {
  const { left, top, width, height } = plot.bbox;
  const right = left + width;
  const bottom = top + height;
  const dpr = window.devicePixelRatio || 1;
  const margin = 6 * dpr;
  const ctx = plot.ctx;

  ctx.save();
  ctx.beginPath();
  ctx.rect(left, top, width, height);
  ctx.clip();
  ctx.font = `600 ${Math.round(11 * dpr)}px "Microsoft YaHei UI", sans-serif`;
  ctx.textAlign = 'left';
  ctx.textBaseline = 'top';
  let targetLabelRight = right - margin;
  for (const target of [...targets].reverse()) {
    const y = plot.valToPos(target.c, 'y', true);
    if (y < top || y > bottom) continue;
    ctx.strokeStyle = ctx.fillStyle = dark ? target.dark : target.light;
    ctx.globalAlpha = 0.55;
    ctx.lineWidth = dpr;
    ctx.setLineDash([2 * dpr, 5 * dpr]);
    ctx.beginPath();
    ctx.moveTo(left, y);
    ctx.lineTo(right, y);
    ctx.stroke();
    const label = `${target.targetLabel} ${target.c} °C`;
    targetLabelRight -= ctx.measureText(label).width;
    ctx.fillText(label, targetLabelRight, Math.max(top, y - 15 * dpr));
    targetLabelRight -= 12 * dpr;
  }
  ctx.globalAlpha = 1;

  for (const trace of traces) {
    const { fit } = trace;
    ctx.strokeStyle = dark ? trace.dark : trace.light;
    ctx.lineWidth = 2 * dpr;
    ctx.setLineDash([7 * dpr, 4 * dpr]);
    ctx.beginPath();
    for (const [i, point] of fit.points.entries()) {
      const x = plot.valToPos(point.t, 'x', true);
      const y = plot.valToPos(point.c, 'y', true);
      if (i === 0) ctx.moveTo(x, y);
      else ctx.lineTo(x, y);
    }
    ctx.stroke();

    const y = plot.valToPos(fit.equilibriumC, 'y', true);
    ctx.lineWidth = dpr;
    ctx.setLineDash([3 * dpr, 4 * dpr]);
    ctx.beginPath();
    ctx.moveTo(left, y);
    ctx.lineTo(right, y);
    ctx.stroke();
    if (y >= top && y <= bottom) {
      const label = `${trace.label} ${fit.equilibriumC.toFixed(1)} °C`;
      const labelWidth = ctx.measureText(label).width;
      const center = left + width * (trace.source === 'coil' ? 0.37 : 0.77);
      const x = Math.max(left + margin, Math.min(center - labelWidth / 2, right - margin - labelWidth));
      const labelY = y - top < 20 * dpr ? y + margin : y - 16 * dpr;
      ctx.fillStyle = dark ? '#0b0d12' : '#fafbfd';
      ctx.fillRect(x - 3 * dpr, labelY, labelWidth + 6 * dpr, 14 * dpr);
      ctx.fillStyle = ctx.strokeStyle;
      ctx.fillText(label, x, labelY);
    }
  }
  const equilibriumX = tEq === undefined ? NaN : plot.valToPos(tEq, 'x', true);
  if (tEq !== undefined && equilibriumX >= left && equilibriumX <= right) {
    ctx.strokeStyle = dark ? '#cbd5e1' : '#475569';
    ctx.fillStyle = ctx.strokeStyle;
    ctx.beginPath();
    ctx.moveTo(equilibriumX, top);
    ctx.lineTo(equilibriumX, bottom);
    ctx.stroke();
    const label = `预计达标 ${(tEq / 60).toFixed(1)} min`;
    const x = Math.min(equilibriumX + margin, right - margin - ctx.measureText(label).width);
    ctx.fillText(label, Math.max(left + margin, x), bottom - 18 * dpr);
  }
  ctx.restore();
}

const ScopePane: React.FC<PaneProps> = React.memo(({ title, yLabel, yBounds, channels, data, dark, sync, resetSignal, isLast, autoLoadRanges, showLiveLine, thermalFit, thermalFitTime, thermalTargets }) => {
  const hostRef = useRef<HTMLDivElement>(null);
  const plotRef = useRef<uPlot | null>(null);
  const zoomedRef = useRef<boolean>(false);
  const viewport = useRef<{ x: { min: number; max: number }; y: { min: number; max: number } }>();
  const yBoundsRef = useRef<[number, number] | null>(yBounds);
  const showLiveLineRef = useRef<boolean>(showLiveLine);
  const channelsRef = useRef<ChannelMeta[]>(channels);
  const sizeRef = useRef<{ w: number; h: number }>({ w: 0, h: 0 });
  const autoLoadRangesRef = useRef(autoLoadRanges);
  const thermalFitRef = useRef(thermalFit);
  const thermalFitTimeRef = useRef(thermalFitTime);
  const thermalTargetsRef = useRef(thermalTargets);
  const seriesKey = useMemo(() => channels.map((c) => c.key).join(','), [channels]);

  useEffect(() => { autoLoadRangesRef.current = autoLoadRanges; }, [autoLoadRanges]);
  useEffect(() => { channelsRef.current = channels; }, [channels]);
  useEffect(() => {
    thermalFitRef.current = thermalFit;
    thermalFitTimeRef.current = thermalFitTime;
    thermalTargetsRef.current = thermalTargets;
    plotRef.current?.redraw(false);
  }, [thermalFit, thermalFitTime, thermalTargets]);
  useEffect(() => {
    showLiveLineRef.current = showLiveLine;
    plotRef.current?.redraw();
  }, [showLiveLine]);
  useEffect(() => {
    yBoundsRef.current = yBounds;
    if (plotRef.current && !zoomedRef.current && yBounds) {
      plotRef.current.setScale('y', { min: yBounds[0], max: yBounds[1] });
    }
  }, [yBounds]);

  useEffect(() => {
    const el = hostRef.current;
    if (!el) return;

    const axisStroke = dark ? '#94a3b8' : '#475569';
    const gridStroke = dark ? 'rgba(255,255,255,0.065)' : 'rgba(15,23,42,0.075)';

    const series: uPlot.Series[] = [
      { label: 't', value: (_u, v) => (v == null ? '--' : `${v.toFixed(3)}s`) },
      ...channels.map((c) => ({
        label: c.unit ? `${c.label} (${c.unit})` : c.label,
        stroke: c.color,
        width: c.dashed ? 1.6 : 2.1,
        dash: c.dashed ? [5, 4] : undefined,
        points: { show: false },
        spanGaps: true,
        value: (_u: uPlot, v: number | null) =>
          v == null ? '--' : `${v.toFixed(3)}${c.unit ? ' ' + c.unit : ''}`
      }))
    ];

    const w0 = Math.max(200, el.clientWidth - 8);
    const h0 = Math.max(60, el.clientHeight - 24);
    sizeRef.current = { w: w0, h: h0 };

    const opts: uPlot.Options = {
      width: w0,
      height: h0,
      cursor: {
        sync: { key: sync.key, setSeries: true },
        drag: { x: true, y: false, uni: 30 }
      },
      scales: {
        x: { time: false },
        y: {
          auto: true,
          range: (_u, dMin, dMax) => {
            const b = yBoundsRef.current;
            if (b) return b;
            if (dMin == null || dMax == null || !Number.isFinite(dMin) || !Number.isFinite(dMax)) return [0, 1];
            const span = dMax - dMin;
            const minSpan = 0.25;
            if (span < minSpan) {
              const mid = 0.5 * (dMin + dMax);
              return [mid - minSpan * 0.5, mid + minSpan * 0.5];
            }
            const pad = span * 0.08;
            return [dMin - pad, dMax + pad];
          }
        }
      },
      axes: [
        {
          stroke: axisStroke,
          grid: { stroke: gridStroke, width: 1, dash: [2, 3] },
          ticks: { stroke: gridStroke, width: 1 },
          font: '11.5px "JetBrains Mono", Consolas, monospace',
          label: isLast ? '时间 (s)' : undefined,
          labelFont: '600 11.5px "Microsoft YaHei UI", sans-serif',
          labelSize: isLast ? 18 : 0,
          size: 26
        },
        {
          stroke: axisStroke,
          grid: { stroke: gridStroke, width: 1, dash: [2, 3] },
          ticks: { stroke: gridStroke, width: 1 },
          font: '11.5px "JetBrains Mono", Consolas, monospace',
          label: yLabel,
          labelFont: '600 11.5px "Microsoft YaHei UI", sans-serif',
          labelSize: 20,
          gap: 6,
          size: 62
        }
      ],
      series,
      hooks: {
        drawClear: [(plot) => {
          const { left, top, width, height } = plot.bbox;
          const ctx = plot.ctx;
          ctx.save();
          ctx.fillStyle = dark ? 'rgba(245,158,11,0.16)' : 'rgba(217,119,6,0.13)';
          for (const [start, end] of autoLoadRangesRef.current) {
            const x0 = Math.max(left, plot.valToPos(start, 'x', true));
            const x1 = Math.min(left + width, plot.valToPos(end, 'x', true));
            if (x1 > x0) ctx.fillRect(x0, top, x1 - x0, height);
          }
          ctx.restore();
        }],
        draw: [(plot) => {
          if (!showLiveLineRef.current) return;
          const chs = channelsRef.current;
          if (!chs.length || !plot.data || plot.data.length < 2) return;
          const xs = plot.data[0];
          if (!xs || xs.length === 0) return;

          // Pick up to 2 primary measured channels to avoid cluttering multi-channel panes
          const ranked = chs
            .map((ch, idx) => ({ ch, idx, prio: LIVE_LINE_PRIORITY.indexOf(ch.key) }))
            .sort((a, b) => {
              const pa = a.prio === -1 ? 99 : a.prio;
              const pb = b.prio === -1 ? 99 : b.prio;
              if (pa !== pb) return pa - pb;
              if (!!a.ch.dashed !== !!b.ch.dashed) return a.ch.dashed ? 1 : -1;
              return a.idx - b.idx;
            });
          const targets = ranked.slice(0, chs.length > 2 ? 2 : 1);

          const { left, top, width, height } = plot.bbox;
          const ctx = plot.ctx;
          const dpr = window.devicePixelRatio || 1;
          const drawnPillYs: number[] = [];

          ctx.save();
          ctx.beginPath();
          ctx.rect(left, top, width, height);
          ctx.clip();

          for (const { ch, idx } of targets) {
            const arr = plot.data[idx + 1];
            if (!arr || arr.length === 0) continue;
            let lastIdx = -1;
            let lastVal: number | null = null;
            for (let i = arr.length - 1; i >= 0; i--) {
              const v = arr[i];
              if (typeof v === 'number' && Number.isFinite(v)) {
                lastIdx = i;
                lastVal = v;
                break;
              }
            }
            if (lastVal === null || lastIdx < 0) continue;

            const yPos = plot.valToPos(lastVal, 'y', true);
            if (!Number.isFinite(yPos) || yPos < top - 2 || yPos > top + height + 2) continue;

            // Horizontal dashed reference line across to the Y-axis
            ctx.save();
            ctx.strokeStyle = ch.color;
            ctx.globalAlpha = 0.72;
            ctx.lineWidth = 1.2 * dpr;
            ctx.setLineDash([5 * dpr, 4 * dpr]);
            ctx.beginPath();
            ctx.moveTo(left, yPos);
            ctx.lineTo(left + width, yPos);
            ctx.stroke();

            // Highlight dot at latest sample point
            const xLast = plot.valToPos(xs[lastIdx], 'x', true);
            if (Number.isFinite(xLast) && xLast >= left && xLast <= left + width) {
              ctx.setLineDash([]);
              ctx.globalAlpha = 1;
              ctx.fillStyle = ch.color;
              ctx.beginPath();
              ctx.arc(xLast, yPos, 3.2 * dpr, 0, Math.PI * 2);
              ctx.fill();
              ctx.strokeStyle = dark ? '#0b101b' : '#ffffff';
              ctx.lineWidth = 1.3 * dpr;
              ctx.stroke();
            }
            ctx.restore();

            // Crisp value pill anchored right next to Y-axis
            const decimals = Math.abs(lastVal) >= 100 ? 1 : 2;
            const text = `${lastVal.toFixed(decimals)}${ch.unit ? ' ' + ch.unit : ''}`;
            ctx.font = `600 ${Math.round(11 * dpr)}px "JetBrains Mono", Consolas, monospace`;
            const textW = ctx.measureText(text).width;
            const padX = 6 * dpr;
            const pillH = 18 * dpr;
            const pillW = textW + padX * 2 + 6 * dpr;
            const pillX = left + 5 * dpr;
            let pillY = Math.max(top + 2 * dpr, Math.min(top + height - pillH - 2 * dpr, yPos - pillH / 2));

            // Avoid overlapping with another pill
            for (const prevY of drawnPillYs) {
              if (Math.abs(pillY - prevY) < pillH + 3 * dpr) {
                pillY = pillY >= prevY ? prevY + pillH + 3 * dpr : prevY - pillH - 3 * dpr;
                pillY = Math.max(top + 2 * dpr, Math.min(top + height - pillH - 2 * dpr, pillY));
              }
            }
            drawnPillYs.push(pillY);

            ctx.save();
            ctx.setLineDash([]);
            drawRoundedRect(ctx, pillX, pillY, pillW, pillH, 4 * dpr);
            ctx.fillStyle = dark ? 'rgba(15, 23, 42, 0.90)' : 'rgba(255, 255, 255, 0.94)';
            ctx.fill();
            ctx.strokeStyle = ch.color;
            ctx.lineWidth = 1.1 * dpr;
            ctx.stroke();

            // Color dot inside pill
            ctx.fillStyle = ch.color;
            ctx.beginPath();
            ctx.arc(pillX + 6 * dpr, pillY + pillH / 2, 2.5 * dpr, 0, Math.PI * 2);
            ctx.fill();

            ctx.fillStyle = dark ? '#f1f5f9' : '#0f172a';
            ctx.textAlign = 'left';
            ctx.textBaseline = 'middle';
            ctx.fillText(text, pillX + 11.5 * dpr, pillY + pillH / 2 + 0.5 * dpr);
            ctx.restore();
          }

          ctx.restore();
        }, (plot) => {
          const fit = thermalFitRef.current;
          const targets = thermalTargetsRef.current;
          if (fit.length || targets.length) drawThermalFit(plot, fit, thermalFitTimeRef.current, targets, dark);
          if (fit.length) plot.root.dataset.thermalFit = fit.map(trace => trace.key).join(' ');
          else delete plot.root.dataset.thermalFit;
        }],
        setSelect: [(plot) => {
          if (plot.select.width > 0) zoomedRef.current = true;
        }],
        setScale: [(plot, key) => {
          if (key === 'x' || key === 'y') {
            plot.root.dataset[`${key}Min`] = String(plot.scales[key].min);
            plot.root.dataset[`${key}Max`] = String(plot.scales[key].max);
          }
        }]
      }
    };

    const u = new uPlot(opts, data, el);
    u.root.dataset.xMin = String(u.scales.x.min);
    u.root.dataset.xMax = String(u.scales.x.max);
    plotRef.current = u;
    const saved = viewport.current;
    if (saved) u.batch(() => { u.setScale('x', saved.x); u.setScale('y', saved.y); });
    const detach = attachPlotInteractions(u, {
      onZoomStateChange: (z) => { zoomedRef.current = z; }
    });

    // Guard ResizeObserver with >2px threshold so fixed-height legend updates NEVER cause layout jitter
    const ro = new ResizeObserver(() => {
      if (!hostRef.current || !plotRef.current) return;
      const w = Math.max(200, hostRef.current.clientWidth - 8);
      const h = Math.max(60, hostRef.current.clientHeight - 24);
      if (Math.abs(w - sizeRef.current.w) > 2 || Math.abs(h - sizeRef.current.h) > 2) {
        sizeRef.current = { w, h };
        plotRef.current.setSize({ width: w, height: h });
      }
    });
    ro.observe(el);

    return () => {
      const { x, y } = u.scales;
      viewport.current = zoomedRef.current && x.min != null && x.max != null && y.min != null && y.max != null
        ? { x: { min: x.min, max: x.max }, y: { min: y.min, max: y.max } } : undefined;
      detach();
      ro.disconnect();
      u.destroy();
      plotRef.current = null;
    };
  }, [seriesKey, yLabel, isLast, dark, sync]);

  // Reset zoom explicitly when user clicks the toolbar reset button
  useEffect(() => {
    zoomedRef.current = false;
    if (plotRef.current) plotRef.current.setData(data, true);
  }, [resetSignal]);

  // Preserve manual zoom/pan when new streaming samples arrive
  useEffect(() => {
    const plot = plotRef.current;
    if (!plot) return;
    const { x, y } = plot.scales;
    if (zoomedRef.current && x.min != null && x.max != null && y.min != null && y.max != null) {
      const xRange = { min: x.min, max: x.max };
      const yRange = { min: y.min, max: y.max };
      plot.batch(() => {
        plot.setData(data, false);
        plot.setScale('x', xRange);
        plot.setScale('y', yRange);
      });
    } else {
      plot.setData(data);
    }
  }, [data]);

  return (
    <div
      data-scope-pane=""
      data-channels={channels.map(c=>c.key).join(' ')}
      data-thermal-targets={thermalTargets.length ? thermalTargets.map(target=>target.key).join(' ') : undefined}
      className={`flex-1 min-h-0 flex flex-col relative overflow-hidden ${isLast ? '' : 'hairline-b'}`}
      style={{ background: 'var(--scope-bg)' }}
    >
      <div className="px-3 pt-1.5 flex items-center justify-between text-[11px] pointer-events-none select-none shrink-0">
        <span className="font-medium tracking-wide" style={{ color: 'var(--muted)' }}>{title}</span>
      </div>
      <div ref={hostRef} className="flex-1 w-full min-h-0 px-1 overflow-hidden" />
    </div>
  );
});

export const UPlotOscilloscope: React.FC<Props> = React.memo(({
  samples, dark, fullscreen, prefs, onChangePrefs, onToggleFullscreen, onSwitchPreview,
  thermalFit, thermalFitMessage, thermalFitPhase, thermalFitAnchor, thermalTargets, preserveThermalFitZoom,
  onRunThermalFit, onClearThermalFit
}) => {
  const { layout, windowS, enabled } = prefs;
  const setLayout = (next: LayoutMode) => onChangePrefs({ ...prefs, layout: next });
  const setWindowS = (next: number) => onChangePrefs({ ...prefs, windowS: next });
  const setEnabled = (updater: Record<string, boolean> | ((prev: Record<string, boolean>) => Record<string, boolean>)) => {
    const next = typeof updater === 'function' ? updater(prefs.enabled) : updater;
    onChangePrefs({ ...prefs, enabled: next });
  };
  const [paused, setPaused] = useState<boolean>(false);
  const [globalY, setGlobalY] = useState<boolean>(true);
  const [showLiveLine, setShowLiveLine] = useState<boolean>(true);
  const [frozenSamples, setFrozenSamples] = useState<Sample[]>([]);
  const [resetSignal, setResetSignal] = useState<number>(0);

  const sync = useMemo(() => uPlot.sync('mwb-scope'), []);
  const windows = windowS > 0 && !WINDOWS.some(w => w.value === windowS)
    ? [...WINDOWS.slice(0,-1), {label: `${windowS}s`, value: windowS}, WINDOWS[WINDOWS.length-1]]
    : WINDOWS;

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const tag = (e.target as HTMLElement)?.tagName;
      if (tag === 'INPUT' || tag === 'SELECT' || tag === 'TEXTAREA') return;
      if (e.code === 'Space') {
        if (tag === 'BUTTON' || tag === 'A' || tag === 'SUMMARY') return;
        e.preventDefault();
        setPaused((p) => {
          if (!p) setFrozenSamples(samples);
          return !p;
        });
      } else if (e.key === 'f' || e.key === 'F') {
        onToggleFullscreen();
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [samples, onToggleFullscreen]);

  const activeSamples = paused ? frozenSamples : samples;
  const lastT = activeSamples[activeSamples.length - 1]?.t ?? 0;
  const fitEnd = thermalFit && thermalFit.xEnd > lastT ? thermalFit.xEnd : undefined;
  const fitTraces = useMemo(() => thermalFitTraces(thermalFit), [thermalFit]);
  const hasThermalFit = Boolean(thermalFit);

  const sliced = useMemo(() => {
    if (activeSamples.length === 0) return [];
    if (hasThermalFit || windowS <= 0) return activeSamples;
    const minT = lastT - windowS;
    let startIdx = 0;
    for (let i = activeSamples.length - 1; i >= 0; i--) {
      if (activeSamples[i].t < minT) { startIdx = i + 1; break; }
    }
    return activeSamples.slice(startIdx);
  }, [activeSamples, lastT, hasThermalFit, windowS]);

  const autoLoadRanges = useMemo<[number, number][]>(() => {
    const ranges: [number, number][] = [];
    let start: number | undefined;
    for (const sample of sliced) {
      if (sample.stage === 'AutoLoad') {
        start ??= sample.t;
      } else if (start !== undefined) {
        ranges.push([start, sample.t]);
        start = undefined;
      }
    }
    if (start !== undefined) ranges.push([start, sliced[sliced.length - 1].t]);
    return ranges;
  }, [sliced]);

  const panes = useMemo(() => {
    const active = CHANNELS.filter((c) => enabled[c.key]);
    if (!active.length) return [];
    const torqueTitle = 'CH1 · 扭矩参考与 DYN-200 实测';
    const unitLabel = (chs: ChannelMeta[], fallback: string) => {
      const units = Array.from(new Set(chs.map((c) => c.unit).filter(Boolean)));
      return units.length ? units.join(' / ') : fallback;
    };
    if (layout === 'single') {
      return [{ title: '多通道自由叠加', yLabel: unitLabel(active, '数值'), channels: active }];
    }
    const p0 = active.filter((c) => c.pane === 0);
    const p1 = active.filter((c) => c.pane === 1);
    const p2 = active.filter((c) => c.pane === 2);
    if (layout === 'dual') {
      if (p1.length && p2.length && p2.every(c => c.unit === '°C')) {
        const signals = [...p0, ...p1];
        return [
          { title: 'CH1 · 扭矩与电机状态', yLabel: unitLabel(signals, '状态'), channels: signals },
          { title: 'CH2 · 温度', yLabel: '温度 (°C)', channels: p2 },
        ];
      }
      const drive = [...p1, ...p2];
      const out = [];
      if (p0.length) out.push({ title: torqueTitle, yLabel: '扭矩 (N·m)', channels: p0 });
      if (drive.length) out.push({ title: 'CH2 · 电机与驱动状态', yLabel: unitLabel(drive, '状态'), channels: drive });
      return out;
    }
    const out = [];
    if (p0.length) out.push({ title: torqueTitle, yLabel: '扭矩 (N·m)', channels: p0 });
    if (p1.length) out.push({ title: 'CH2 · 运动与电流（转速 / 相电流 / 累计角度）', yLabel: unitLabel(p1, 'rpm / A'), channels: p1 });
    if (p2.length) out.push({ title: 'CH3 · 制动器驱动与状态（OUT1 / 母线 / 温度）', yLabel: unitLabel(p2, 'V / °C'), channels: p2 });
    return out;
  }, [layout, enabled]);

  const paneFitTraces = useMemo(() => panes.map(pane =>
    fitTraces.filter(trace => pane.channels.some(channel => channel.key === trace.key))
  ), [panes, fitTraces]);
  const paneThermalTargets = useMemo(() => panes.map(pane => {
    if (!thermalTargets) return [];
    return THERMAL_FIT_CHANNELS.flatMap(channel => {
      const c = thermalTargets[channel.source];
      return Number.isFinite(c) && pane.channels.some(series => series.key === channel.key) ? [{ ...channel, c }] : [];
    });
  }), [panes, thermalTargets]);

  // Memoize AlignedData strictly on [sliced, panes] so background state heartbeats NEVER trigger setData!
  const paneDatas = useMemo<uPlot.AlignedData[]>(() => {
    const n = sliced.length;
    return panes.map((pane) => {
      const chs = pane.channels;
      if (n === 0) return [[0, 1], ...chs.map(() => [null, null])] as uPlot.AlignedData;
      const ts = new Array<number>(n);
      const cols: (number | null)[][] = chs.map(() => new Array<number | null>(n));
      for (let i = 0; i < n; i++) {
        const s = sliced[i];
        ts[i] = s.t;
        for (let j = 0; j < chs.length; j++) {
          const v = s[chs[j].key];
          cols[j][i] = typeof v === 'number' && Number.isFinite(v) ? v : null;
        }
      }
      if (fitEnd !== undefined) {
        // Extend uPlot's natural reset range without adding a measured value.
        ts.push(fitEnd);
        cols.forEach(col => col.push(null));
      }
      return [ts, ...cols] as uPlot.AlignedData;
    });
  }, [sliced, panes, fitEnd]);

  // Global Y bounds across the full run so transitioning from a long ramp to a steady hold never blows up 0.01 Nm ripples
  const paneGlobalYBounds = useMemo<([number, number] | null)[]>(() => {
    return panes.map((pane, index) => {
      const traces = paneFitTraces[index];
      const targets = paneThermalTargets[index];
      if (!globalY && !traces.length && !targets.length) return null;
      let lo = Infinity, hi = -Infinity;
      for (const s of globalY ? activeSamples : sliced) {
        for (const ch of pane.channels) {
          const v = s[ch.key];
          if (typeof v === 'number' && Number.isFinite(v)) {
            if (v < lo) lo = v;
            if (v > hi) hi = v;
          }
        }
      }
      for (const { fit } of traces) {
        lo = Math.min(lo, fit.points[0].c, fit.equilibriumC);
        hi = Math.max(hi, fit.points[0].c, fit.equilibriumC);
      }
      for (const { c } of targets) {
        lo = Math.min(lo, c);
        hi = Math.max(hi, c);
      }
      if (!Number.isFinite(lo) || !Number.isFinite(hi)) return null;
      const span = hi - lo;
      const minSpan = pane.channels.some((c) => c.key === 'torque' || c.key === 'targetTorque') ? 0.5 : 0.3;
      if (span < minSpan) {
        const mid = 0.5 * (lo + hi);
        return [mid - minSpan * 0.5, mid + minSpan * 0.5];
      }
      const pad = span * 0.08;
      return [lo - pad, hi + pad];
    });
  }, [globalY, activeSamples, sliced, panes, paneFitTraces, paneThermalTargets]);

  const togglePause = () => {
    if (!paused) { setFrozenSamples(samples); setPaused(true); }
    else setPaused(false);
  };

  return (
    <div className="flex flex-col h-full min-h-0" style={{ background: 'var(--scope-bg)' }}>
      <div
        className="min-h-[36px] shrink-0 px-3 py-1 hairline-b flex flex-wrap items-center justify-between gap-x-2 gap-y-1 text-[11.5px]"
        style={{ background: 'var(--chrome)' }}
      >
        <div className="flex flex-wrap items-center gap-2">
          {onSwitchPreview && (
            <div className="inline-flex rounded-md p-0.5 hairline" style={{ background: 'var(--surface-2)' }}>
              <button onClick={onSwitchPreview} className="px-2 py-0.5 rounded text-[11px]" style={{ color: 'var(--muted)' }}>
                计划预览
              </button>
              <button className="px-2 py-0.5 rounded text-[11px] font-semibold" style={{ background: 'var(--elevated)', color: 'var(--ink)' }}>
                实时示波器
              </button>
            </div>
          )}

          <div className="inline-flex rounded-md p-0.5 hairline" style={{ background: 'var(--surface-2)' }}>
            {([['triple', '三联'], ['dual', '双联'], ['single', '单图']] as [LayoutMode, string][]).map(([m, lbl]) => (
              <button
                key={m}
                aria-pressed={layout === m}
                onClick={() => setLayout(m)}
                className="px-2 py-0.5 rounded text-[11px] transition-colors duration-75"
                style={{
                  background: layout === m ? 'var(--elevated)' : 'transparent',
                  color: layout === m ? 'var(--ink)' : 'var(--muted)',
                  fontWeight: layout === m ? 600 : 400
                }}
              >
                {lbl}
              </button>
            ))}
          </div>

          <div className="inline-flex rounded-md p-0.5 hairline tabular" style={{ background: 'var(--surface-2)' }}>
            {windows.map((w) => (
              <button
                key={w.value}
                aria-pressed={windowS === w.value}
                onClick={() => setWindowS(w.value)}
                className="px-1.5 py-0.5 rounded text-[11px] transition-colors duration-75"
                style={{
                  background: windowS === w.value ? 'var(--elevated)' : 'transparent',
                  color: windowS === w.value ? 'var(--ink)' : 'var(--muted)',
                  fontWeight: windowS === w.value ? 600 : 400
                }}
              >
                {w.label}
              </button>
            ))}
          </div>

          <div className="inline-flex rounded-md p-0.5 hairline" style={{ background: 'var(--surface-2)' }}>
            <button
              onClick={() => setGlobalY(true)}
              className="px-2 py-0.5 rounded text-[11px]"
              style={{
                background: globalY ? 'var(--elevated)' : 'transparent',
                color: globalY ? 'var(--ink)' : 'var(--muted)',
                fontWeight: globalY ? 600 : 400
              }}
              title="按整轮试验全局范围锁定 Y 轴比例，稳态保持不再放大微小噪声"
            >
              全局 Y
            </button>
            <button
              onClick={() => setGlobalY(false)}
              className="px-2 py-0.5 rounded text-[11px]"
              style={{
                background: !globalY ? 'var(--elevated)' : 'transparent',
                color: !globalY ? 'var(--ink)' : 'var(--muted)',
                fontWeight: !globalY ? 600 : 400
              }}
              title="随当前时间窗口局部自动缩放 Y 轴"
            >
              局部 Y
            </button>
          </div>
        </div>

        <div className="flex items-center gap-1.5">
          <span className="hidden 2xl:inline text-[10.5px] mr-1" style={{ color: 'var(--muted)' }}>
            滚轮缩放 · 左键框选 · 右键平移 · 双击复位
          </span>
          {onRunThermalFit && <button onClick={() => {
            if (onRunThermalFit() && !preserveThermalFitZoom) setResetSignal(x => x + 1);
          }} className="h-[24px] px-2 studio-btn whitespace-nowrap text-[11px]">
            拟合预测
          </button>}
          {(thermalFit || thermalFitPhase) && onClearThermalFit && <button onClick={() => {
            onClearThermalFit();
            if (!preserveThermalFitZoom) setResetSignal(x => x + 1);
          }} className="h-[24px] px-2 studio-btn whitespace-nowrap text-[11px]">
            取消拟合
          </button>}
          <button
            onClick={() => setShowLiveLine((v) => !v)}
            className="h-[24px] px-2 studio-btn text-[11px] flex items-center gap-1"
            style={showLiveLine ? { borderColor: 'var(--accent)', color: 'var(--ink)' } : { color: 'var(--muted)' }}
            title="在当前最新采样值处绘制水平虚线横跨至 Y 轴，方便快速读数"
          >
            <span className="w-1.5 h-1.5 rounded-full" style={{ background: showLiveLine ? '#f97316' : 'var(--muted)' }} />
            实时标线
          </button>
          <button
            onClick={togglePause}
            className="h-[24px] px-2 studio-btn text-[11px] flex items-center gap-1"
            style={paused ? { borderColor: '#f59e0b', color: '#f59e0b' } : undefined}
            title="空格键切换冻结回看"
          >
            {paused ? <Play className="w-3 h-3" /> : <Pause className="w-3 h-3" />}
            {paused ? '继续' : '冻结'}
          </button>
          <button
            onClick={() => setResetSignal((x) => x + 1)}
            className="h-[24px] w-[24px] studio-btn flex items-center justify-center"
            title="复位坐标缩放"
          >
            <RotateCcw className="w-3 h-3" />
          </button>
          <button
            onClick={onToggleFullscreen}
            className="h-[24px] px-2 studio-btn text-[11px] flex items-center gap-1"
            title="按 F 键切换全屏波形"
          >
            {fullscreen ? <Minimize2 className="w-3 h-3" /> : <Maximize2 className="w-3 h-3" />}
            {fullscreen ? '分屏' : '全屏'}
          </button>
        </div>
      </div>

      {thermalFit && <div data-thermal-fit-result data-thermal-fit-phase={thermalFitPhase} data-thermal-fit-anchor={thermalFitAnchor}
        className="flex flex-wrap items-center gap-x-1.5 shrink-0 px-3 py-1 hairline-b text-xs tabular-nums"
        style={{color: 'var(--ink)'}}>
        {fitTraces.map(trace => <React.Fragment key={trace.key}>
          <span className="whitespace-nowrap" style={{color: dark ? trace.dark : trace.light}}>
            {trace.label} {trace.fit.equilibriumC.toFixed(1)} °C (R² {trace.fit.r2.toFixed(3)})
          </span>
          <span aria-hidden="true">·</span>
        </React.Fragment>)}
        <span className="whitespace-nowrap">
          预计达标 {(thermalFit.tEq / 60).toFixed(1)} min (还剩 {(Math.max(0, thermalFit.tEq - lastT) / 60).toFixed(1)} min)
        </span>
      </div>}
      {thermalFitMessage && <p role="status" className="shrink-0 px-3 py-1 hairline-b text-xs" style={{color:'var(--muted)'}}>
        {thermalFitMessage}
      </p>}

      {/* Quiet Inline Signal Selector Strip */}
      <div
        className="px-3 py-1.5 hairline-b flex items-center gap-1 flex-wrap text-[11px]"
        style={{ background: 'var(--surface)' }}
      >
        {CHANNELS.map((c) => {
          const on = !!enabled[c.key];
          return (
            <button
              key={c.key}
              data-channel={c.key}
              aria-pressed={on}
              onClick={() => setEnabled((prev) => ({ ...prev, [c.key]: !prev[c.key] }))}
              className="inline-flex items-center gap-1.5 px-2 py-0.5 rounded transition-colors duration-75"
              style={{
                background: on ? 'var(--accent-soft)' : 'transparent',
                color: on ? 'var(--ink)' : 'var(--muted)',
                opacity: on ? 1 : 0.55
              }}
            >
              <span className="w-1.5 h-1.5 rounded-full" style={{ backgroundColor: c.color }} />
              <span>{c.label}</span>
            </button>
          );
        })}
        {autoLoadRanges.length > 0 && (
          <span className="flex items-center gap-1.5 px-2 py-0.5 text-amber-700 dark:text-amber-300">
            <span className="w-1.5 h-1.5 rounded-sm bg-amber-500" />
            恒速寻压区间
          </span>
        )}
        <div className="ml-auto flex items-center gap-2 text-[11px]" style={{ color: 'var(--muted)' }}>
          <button onClick={() => { const m: Record<string, boolean> = {}; CHANNELS.forEach((c) => (m[c.key] = true)); setEnabled(m); }} className="hover:underline">全选</button>
          <button onClick={() => { const m: Record<string, boolean> = {}; CHANNELS.forEach((c) => (m[c.key] = c.defaultOn)); setEnabled(m); }} className="hover:underline">默认</button>
        </div>
      </div>

      {/* Seamless Hairline-Divided Synchronized Panes */}
      <div className="flex-1 min-h-0 flex flex-col overflow-hidden">
        {panes.length === 0 && <p className="m-auto text-xs" style={{color:'var(--muted)'}}>未选择通道</p>}
        {panes.map((pane, idx) => (
          <ScopePane
            key={pane.title}
            title={pane.title}
            yLabel={pane.yLabel}
            yBounds={paneGlobalYBounds[idx]}
            channels={pane.channels}
            data={paneDatas[idx]}
            dark={dark}
            sync={sync}
            resetSignal={resetSignal}
            isLast={idx === panes.length - 1}
            autoLoadRanges={autoLoadRanges}
            showLiveLine={showLiveLine}
            thermalFit={paneFitTraces[idx]}
            thermalFitTime={thermalFit?.tEq}
            thermalTargets={paneThermalTargets[idx]}
          />
        ))}
      </div>
    </div>
  );
});
