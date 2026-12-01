import React, { useEffect, useMemo, useRef, useState } from 'react';
import uPlot from 'uplot';
import { CHANNELS, ChannelMeta, Sample } from '../types';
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
  return { layout: 'triple', windowS: 10, enabled };
}

interface Props {
  samples: Sample[];
  dark: boolean;
  fullscreen: boolean;
  prefs: ScopePrefs;
  onChangePrefs: (next: ScopePrefs) => void;
  onToggleFullscreen: () => void;
  onSwitchPreview?: () => void;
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
  channels: ChannelMeta[];
  data: uPlot.AlignedData;
  dark: boolean;
  sync: uPlot.SyncPubSub;
  resetSignal: number;
  isLast: boolean;
  autoLoadRanges: [number, number][];
}

const ScopePane: React.FC<PaneProps> = React.memo(({ title, channels, data, dark, sync, resetSignal, isLast, autoLoadRanges }) => {
  const hostRef = useRef<HTMLDivElement>(null);
  const plotRef = useRef<uPlot | null>(null);
  const sizeRef = useRef<{ w: number; h: number }>({ w: 0, h: 0 });
  const autoLoadRangesRef = useRef(autoLoadRanges);
  const seriesKey = useMemo(() => channels.map((c) => c.key).join(','), [channels]);

  useEffect(() => { autoLoadRangesRef.current = autoLoadRanges; }, [autoLoadRanges]);

  useEffect(() => {
    const el = hostRef.current;
    if (!el) return;

    const axisStroke = dark ? '#707a8d' : '#64748b';
    const gridStroke = dark ? 'rgba(255,255,255,0.055)' : 'rgba(15,23,42,0.065)';

    const series: uPlot.Series[] = [
      { label: 't', value: (_u, v) => (v == null ? '--' : `${v.toFixed(3)}s`) },
      ...channels.map((c) => ({
        label: c.unit ? `${c.label} (${c.unit})` : c.label,
        stroke: c.color,
        width: c.dashed ? 1.5 : 2.0,
        dash: c.dashed ? [5, 4] : undefined,
        points: { show: false },
        spanGaps: true,
        value: (_u: uPlot, v: number | null) =>
          v == null ? '--' : `${v.toFixed(3)}${c.unit ? ' ' + c.unit : ''}`
      }))
    ];

    const w0 = Math.max(200, Math.floor(el.clientWidth));
    const h0 = Math.max(100, Math.floor(el.clientHeight - 24));
    sizeRef.current = { w: w0, h: h0 };

    const opts: uPlot.Options = {
      width: w0,
      height: h0,
      cursor: {
        sync: { key: sync.key, setSeries: true },
        drag: { x: true, y: false, uni: 30 }
      },
      scales: { x: { time: false }, y: { auto: true } },
      axes: [
        {
          stroke: axisStroke,
          grid: { stroke: gridStroke, width: 1, dash: [2, 3] },
          ticks: { stroke: gridStroke, width: 1 },
          font: '10.5px "JetBrains Mono", Consolas, monospace',
          size: 24
        },
        {
          stroke: axisStroke,
          grid: { stroke: gridStroke, width: 1, dash: [2, 3] },
          ticks: { stroke: gridStroke, width: 1 },
          font: '10.5px "JetBrains Mono", Consolas, monospace',
          size: 52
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
        }]
      }
    };

    const u = new uPlot(opts, data, el);
    plotRef.current = u;

    // Guard ResizeObserver with >2px threshold so fixed-height legend updates NEVER cause layout jitter
    const ro = new ResizeObserver(() => {
      if (!hostRef.current || !plotRef.current) return;
      const w = Math.max(200, Math.floor(hostRef.current.clientWidth));
      const h = Math.max(100, Math.floor(hostRef.current.clientHeight - 24));
      if (Math.abs(w - sizeRef.current.w) > 2 || Math.abs(h - sizeRef.current.h) > 2) {
        sizeRef.current = { w, h };
        plotRef.current.setSize({ width: w, height: h });
      }
    });
    ro.observe(el);

    return () => {
      ro.disconnect();
      u.destroy();
      plotRef.current = null;
    };
  }, [seriesKey, dark, sync]);

  // Only update uPlot when memoized data reference or resetSignal truly changes!
  useEffect(() => {
    if (plotRef.current) plotRef.current.setData(data, true);
  }, [data, resetSignal]);

  return (
    <div
      className={`flex-1 min-h-[125px] flex flex-col relative overflow-hidden ${isLast ? '' : 'hairline-b'}`}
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
  samples, dark, fullscreen, prefs, onChangePrefs, onToggleFullscreen, onSwitchPreview
}) => {
  const { layout, windowS, enabled } = prefs;
  const setLayout = (next: LayoutMode) => onChangePrefs({ ...prefs, layout: next });
  const setWindowS = (next: number) => onChangePrefs({ ...prefs, windowS: next });
  const setEnabled = (updater: Record<string, boolean> | ((prev: Record<string, boolean>) => Record<string, boolean>)) => {
    const next = typeof updater === 'function' ? updater(prefs.enabled) : updater;
    onChangePrefs({ ...prefs, enabled: next });
  };
  const [paused, setPaused] = useState<boolean>(false);
  const [frozenSamples, setFrozenSamples] = useState<Sample[]>([]);
  const [resetSignal, setResetSignal] = useState<number>(0);

  const sync = useMemo(() => uPlot.sync('mwb-scope'), []);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const tag = (e.target as HTMLElement)?.tagName;
      if (tag === 'INPUT' || tag === 'SELECT' || tag === 'TEXTAREA') return;
      if (e.code === 'Space') {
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

  const sliced = useMemo(() => {
    if (activeSamples.length === 0) return [];
    if (windowS <= 0) return activeSamples;
    const lastT = activeSamples[activeSamples.length - 1].t;
    const minT = lastT - windowS;
    let startIdx = 0;
    for (let i = activeSamples.length - 1; i >= 0; i--) {
      if (activeSamples[i].t < minT) { startIdx = i + 1; break; }
    }
    return activeSamples.slice(startIdx);
  }, [activeSamples, windowS]);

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
    const torqueTitle = 'CH1 · 扭矩参考与 DYN-200 实测';
    if (layout === 'single') {
      const list = active.length > 0 ? active : CHANNELS.slice(0, 2);
      return [{ title: '多通道自由叠加', channels: list }];
    }
    if (layout === 'dual') {
      const p0 = active.filter((c) => c.pane === 0);
      const p1 = active.filter((c) => c.pane !== 0);
      const out = [];
      if (p0.length) out.push({ title: torqueTitle, channels: p0 });
      if (p1.length) out.push({ title: 'CH2 · 电机与驱动状态', channels: p1 });
      if (out.length === 0) out.push({ title: torqueTitle, channels: CHANNELS.slice(0, 2) });
      return out;
    }
    const p0 = active.filter((c) => c.pane === 0);
    const p1 = active.filter((c) => c.pane === 1);
    const p2 = active.filter((c) => c.pane === 2);
    const out = [];
    if (p0.length) out.push({ title: torqueTitle, channels: p0 });
    if (p1.length) out.push({ title: 'CH2 · 运动与电流（转速 / 相电流 / 累计角度）', channels: p1 });
    if (p2.length) out.push({ title: 'CH3 · 制动器驱动与状态（OUT1 / 母线 / 温度）', channels: p2 });
    if (out.length === 0) out.push({ title: torqueTitle, channels: CHANNELS.slice(0, 2) });
    return out;
  }, [layout, enabled]);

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
      return [ts, ...cols] as uPlot.AlignedData;
    });
  }, [sliced, panes]);

  const togglePause = () => {
    if (!paused) { setFrozenSamples(samples); setPaused(true); }
    else setPaused(false);
  };

  return (
    <div className="flex flex-col h-full min-h-0" style={{ background: 'var(--scope-bg)' }}>
      {/* Sleek Single-Row 36px Oscilloscope Toolbar */}
      <div
        className="h-[36px] shrink-0 px-3 hairline-b flex items-center justify-between gap-2 text-[11.5px]"
        style={{ background: 'var(--chrome)' }}
      >
        <div className="flex items-center gap-2">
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
            {WINDOWS.map((w) => (
              <button
                key={w.value}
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
        </div>

        <div className="flex items-center gap-1.5">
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
        {panes.map((pane, idx) => (
          <ScopePane
            key={pane.title}
            title={pane.title}
            channels={pane.channels}
            data={paneDatas[idx]}
            dark={dark}
            sync={sync}
            resetSignal={resetSignal}
            isLast={idx === panes.length - 1}
            autoLoadRanges={autoLoadRanges}
          />
        ))}
      </div>
    </div>
  );
});
