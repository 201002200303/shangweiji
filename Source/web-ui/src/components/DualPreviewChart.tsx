import React, { useEffect, useRef, useState } from 'react';
import uPlot from 'uplot';
import { api } from '../api';
import { TrialGroup, TrialPlanPreview } from '../types';

interface Props {
  groups: TrialGroup[];
  dark: boolean;
  onSwitchScope?: () => void;
}

function durationLabel(seconds: number): string {
  if (seconds >= 60) return `${(seconds / 60).toFixed(1)} min`;
  return `${seconds.toFixed(seconds > 0 && seconds < 1 ? 2 : 1)} s`;
}

export const DualPreviewChart: React.FC<Props> = React.memo(({ groups, dark, onSwitchScope }) => {
  const motorRef = useRef<HTMLDivElement>(null);
  const brakeRef = useRef<HTMLDivElement>(null);

  const [result, setResult] = useState<{
    groups: TrialGroup[];
    preview?: TrialPlanPreview;
    error?: string;
  } | null>(null);

  useEffect(() => {
    const request = new AbortController();
    const timer = window.setTimeout(() => {
      api.previewTrialGroups(groups, request.signal).then((preview) => {
        if (!request.signal.aborted) setResult({ groups, preview });
      }).catch((error) => {
        if (!request.signal.aborted) {
          setResult({ groups, error: error instanceof Error ? error.message : '计划预览生成失败' });
        }
      });
    }, 100);
    return () => {
      window.clearTimeout(timer);
      request.abort();
    };
  }, [groups]);

  const currentResult = result?.groups === groups ? result : null;
  const preview = currentResult?.preview;
  const sampledS = preview?.time[preview.time.length - 1] ?? 0;
  useEffect(() => {
    const elM = motorRef.current;
    const elB = brakeRef.current;
    if (!elM || !elB) return;

    const motorData: uPlot.AlignedData = preview?.time.length ? [preview.time, preview.motor] : [[0, 1], [null, null]];
    const brakeData: uPlot.AlignedData = preview?.time.length
      ? [preview.time, preview.brakeNm, preview.brakeV] : [[0, 1], [null, null], [null, null]];

    const axisStroke = dark ? '#707a8d' : '#64748b';
    const gridStroke = dark ? 'rgba(255,255,255,0.055)' : 'rgba(15,23,42,0.065)';
    const sync = uPlot.sync('mwb-preview');

    const makeOpts = (el: HTMLDivElement, series: uPlot.Series[]): uPlot.Options => ({
      width: Math.max(200, Math.floor(el.clientWidth)),
      height: Math.max(120, Math.floor(el.clientHeight - 24)),
      cursor: { sync: { key: sync.key } },
      scales: { x: { time: false }, y: { auto: true } },
      axes: [
        { stroke: axisStroke, grid: { stroke: gridStroke, dash: [2, 3] }, font: '10.5px "JetBrains Mono", Consolas, monospace', size: 24 },
        { stroke: axisStroke, grid: { stroke: gridStroke, dash: [2, 3] }, font: '10.5px "JetBrains Mono", Consolas, monospace', size: 52 }
      ],
      series
    });

    const uM = new uPlot(
      makeOpts(elM, [
        { label: 't', value: (_u, v) => (v == null ? '--' : `${v.toFixed(2)}s`) },
        { label: '电机控制计划给定', stroke: '#34d399', width: 2.0, fill: 'rgba(52,211,153,0.07)', points: { show: false } }
      ]),
      motorData,
      elM
    );

    const uB = new uPlot(
      makeOpts(elB, [
        { label: 't', value: (_u, v) => (v == null ? '--' : `${v.toFixed(2)}s`) },
        { label: '目标扭矩曲线 (N·m)', stroke: '#38bdf8', width: 2.0, fill: 'rgba(56,189,248,0.08)', points: { show: false }, spanGaps: false },
        { label: '固定 / 抱死电压 (V)', stroke: '#f59e0b', width: 1.7, dash: [5, 4], points: { show: false }, spanGaps: false }
      ]),
      brakeData,
      elB
    );

    let lastW = 0, lastH = 0;
    const ro = new ResizeObserver(() => {
      if (!motorRef.current || !brakeRef.current) return;
      const w = Math.max(200, Math.floor(motorRef.current.clientWidth));
      const h = Math.max(120, Math.floor(motorRef.current.clientHeight - 24));
      if (Math.abs(w - lastW) > 2 || Math.abs(h - lastH) > 2) {
        lastW = w; lastH = h;
        uM.setSize({ width: w, height: h });
        uB.setSize({ width: w, height: Math.max(120, Math.floor(brakeRef.current.clientHeight - 24)) });
      }
    });
    ro.observe(elM);
    ro.observe(elB);

    return () => { ro.disconnect(); uM.destroy(); uB.destroy(); };
  }, [preview, dark]);

  return (
    <div className="flex flex-col h-full min-h-0" style={{ background: 'var(--scope-bg)' }}>
      <div
        className="h-[36px] shrink-0 px-3 hairline-b flex items-center justify-between gap-2 text-[11.5px]"
        style={{ background: 'var(--chrome)' }}
      >
        <div className="flex items-center gap-2.5">
          {onSwitchScope && (
            <div className="inline-flex rounded-md p-0.5 hairline" style={{ background: 'var(--surface-2)' }}>
              <button className="px-2 py-0.5 rounded text-[11px] font-semibold" style={{ background: 'var(--elevated)', color: 'var(--ink)' }}>
                计划预览
              </button>
              <button onClick={onSwitchScope} className="px-2 py-0.5 rounded text-[11px]" style={{ color: 'var(--muted)' }}>
                实时示波器
              </button>
            </div>
          )}
          {preview ? (
            <span className="tabular text-[11px]" style={{ color: 'var(--muted)' }}>
              已勾选 <strong style={{ color: 'var(--ink)' }}>{preview.activeStepCount}</strong> 段 · 计划时长{' '}
              <strong style={{ color: 'var(--ink)' }}>{preview.hasInfinite ? '无限' : durationLabel(preview.totalS)}</strong>
              {(preview.hasInfinite || sampledS < preview.totalS - 0.001) && ` · 已绘制 ${durationLabel(sampledS)}`}
            </span>
          ) : !currentResult && <span className="text-[11px]" style={{ color: 'var(--muted)' }}>正在生成计划预览…</span>}
        </div>
        {preview?.hasAutoLoad && (
          <span className="text-[11px]" style={{ color: 'var(--muted)' }}>寻压时长与锁压电压在运行中确定</span>
        )}
      </div>

      {currentResult?.error && (
        <p role="alert" className="shrink-0 px-3.5 py-2 text-xs text-red-700 dark:text-red-300">
          计划预览失败。{currentResult.error}
        </p>
      )}

      <div className="flex-1 min-h-0 flex flex-col overflow-hidden">
        <div className="flex-1 min-h-[140px] flex flex-col hairline-b overflow-hidden">
          <div className="px-3.5 pt-2 flex items-center justify-between text-[11px] shrink-0" style={{ color: 'var(--muted)' }}>
            <span className="flex items-center gap-1.5 font-medium" style={{ color: 'var(--ink-2)' }}>
              <span className="w-1.5 h-1.5 rounded-full bg-emerald-400" />
              电机控制计划曲线
            </span>
            <span>速度 / 位置角度 / 电流 / 混合 MIT / 电机扭矩</span>
          </div>
          <div ref={motorRef} className="flex-1 w-full min-h-0 px-1 overflow-hidden" />
        </div>

        <div className="flex-1 min-h-[140px] flex flex-col overflow-hidden">
          <div className="px-3.5 pt-2 flex items-center justify-between text-[11px] shrink-0" style={{ color: 'var(--muted)' }}>
            <span className="flex items-center gap-1.5 font-medium" style={{ color: 'var(--ink-2)' }}>
              <span className="w-1.5 h-1.5 rounded-full bg-sky-400" />
              磁粉制动器 / 堵转目标扭矩曲线
            </span>
            <span>扭矩参考 / 励磁电压设定</span>
          </div>
          <div ref={brakeRef} className="flex-1 w-full min-h-0 px-1 overflow-hidden" />
        </div>
      </div>
    </div>
  );
});
