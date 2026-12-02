import React, { useEffect, useMemo, useRef, useState } from 'react';
import uPlot from 'uplot';
import { api } from '../api';
import { GlobalPlanConfig, TrialGroup, TrialPlanPreview } from '../types';
import { attachPlotInteractions } from '../utils/plotInteractions';

interface Props {
  groups: TrialGroup[];
  globalPlan: GlobalPlanConfig;
  selectedGroupId?: string;
  dark: boolean;
  onSwitchScope?: () => void;
}

function durationLabel(seconds: number): string {
  if (seconds >= 3600) return `${(seconds / 3600).toFixed(2)} 小时`;
  if (seconds >= 60) return `${(seconds / 60).toFixed(1)} min`;
  return `${seconds.toFixed(seconds > 0 && seconds < 1 ? 2 : 1)} s`;
}

function motorAxisLabel(groups: TrialGroup[], focusGroupId?: string): string {
  const target = focusGroupId ? groups.filter((g) => g.id === focusGroupId) : groups.filter((g) => g.enabled);
  const modes = new Set<string>();
  for (const g of target) {
    for (const s of g.steps) {
      if (!s.enabled) continue;
      if (s.mode === 'stall') modes.add('堵转 (N·m)');
      else if (s.mode === 'sine_stall') modes.add('正弦堵转 (N·m)');
      else if (s.motorMode === 'speed') modes.add('转速 (rpm)');
      else if (s.motorMode === 'current') modes.add('电流 (A)');
      else if (s.motorMode === 'position' || s.motorMode === 'mit') modes.add('角度 (°)');
      else if (s.motorMode === 'torque') modes.add('电机扭矩 (N·m)');
      else modes.add('休眠');
    }
  }
  return modes.size ? Array.from(modes).join(' / ') : '电机给定';
}

function extractUnit(label: string): string {
  const m = label.match(/\(([^)]+)\)/);
  return m ? m[1] : '';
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

interface PeakSpec {
  seriesIdx: number;
  scale: 'y' | 'y2';
  side: 1 | 3;
  color: string;
  unit: string;
}

function paddedYRange(_u: uPlot, dMin: number, dMax: number): [number, number] {
  if (dMin == null || dMax == null || !Number.isFinite(dMin) || !Number.isFinite(dMax)) return [0, 1];
  const span = dMax - dMin;
  if (span < 1e-4) {
    const pad = Math.max(0.5, Math.abs(dMax) * 0.25);
    return [dMin - pad, dMax + pad];
  }
  const pad = span * 0.14;
  return [dMin - pad, dMax + pad];
}

function drawPeakGuides(plot: uPlot, specs: PeakSpec[], dark: boolean) {
  const xs = plot.data[0];
  if (!xs || xs.length < 2) return;
  const { left, top, width, height } = plot.bbox;
  const ctx = plot.ctx;
  const dpr = window.devicePixelRatio || 1;
  const usedLeftYs: number[] = [];
  const usedRightYs: number[] = [];

  ctx.save();
  ctx.beginPath();
  ctx.rect(left, top, width, height);
  ctx.clip();

  for (const spec of specs) {
    const arr = plot.data[spec.seriesIdx];
    if (!arr || arr.length < 2) continue;

    let maxVal = -Infinity, maxIdx = -1;
    let minVal = Infinity, minIdx = -1;
    for (let i = 0; i < arr.length; i++) {
      const v = arr[i];
      if (typeof v === 'number' && Number.isFinite(v)) {
        if (v > maxVal) { maxVal = v; maxIdx = i; }
        if (v < minVal) { minVal = v; minIdx = i; }
      }
    }
    if (maxIdx < 0 || minIdx < 0) continue;
    const span = maxVal - minVal;
    if (span <= 1e-3) continue; // skip flat constant lines

    const markers: { kind: '峰' | '谷'; val: number; idx: number }[] = [];
    if (Math.abs(maxVal) > 1e-4) markers.push({ kind: '峰', val: maxVal, idx: maxIdx });
    // Draw valley line when curve swings negative or has a distinct non-zero lower extremum
    if (minVal < -1e-3 || (minVal > 1e-3 && minIdx > 0 && minIdx < arr.length - 1)) {
      markers.push({ kind: '谷', val: minVal, idx: minIdx });
    }

    const usedYs = spec.side === 3 ? usedLeftYs : usedRightYs;

    for (const m of markers) {
      const yPos = plot.valToPos(m.val, spec.scale, true);
      if (!Number.isFinite(yPos) || yPos < top - 2 || yPos > top + height + 2) continue;

      // Full-width horizontal dashed line across to Y-axis
      ctx.save();
      ctx.strokeStyle = spec.color;
      ctx.globalAlpha = 0.65;
      ctx.lineWidth = 1.15 * dpr;
      ctx.setLineDash([5 * dpr, 4 * dpr]);
      ctx.beginPath();
      ctx.moveTo(left, yPos);
      ctx.lineTo(left + width, yPos);
      ctx.stroke();

      // Highlight dot at the peak/valley point on the curve
      const xPt = plot.valToPos(xs[m.idx], 'x', true);
      if (Number.isFinite(xPt) && xPt >= left && xPt <= left + width) {
        ctx.setLineDash([]);
        ctx.globalAlpha = 0.95;
        ctx.fillStyle = spec.color;
        ctx.beginPath();
        ctx.arc(xPt, yPos, 3 * dpr, 0, Math.PI * 2);
        ctx.fill();
        ctx.strokeStyle = dark ? '#0b101b' : '#ffffff';
        ctx.lineWidth = 1.2 * dpr;
        ctx.stroke();
      }
      ctx.restore();

      // Rounded label pill anchored next to the corresponding Y-axis
      const decimals = Math.abs(m.val) >= 100 ? 1 : 2;
      const sign = m.val > 0 ? '+' : '';
      const text = `${m.kind} ${sign}${m.val.toFixed(decimals)}${spec.unit ? ' ' + spec.unit : ''}`;
      ctx.font = `600 ${Math.round(10.5 * dpr)}px "JetBrains Mono", Consolas, monospace`;
      const textW = ctx.measureText(text).width;
      const padX = 5.5 * dpr;
      const pillH = 17 * dpr;
      const pillW = textW + padX * 2;
      const pillX = spec.side === 3 ? left + 5 * dpr : left + width - pillW - 5 * dpr;
      let pillY = Math.max(top + 2 * dpr, Math.min(top + height - pillH - 2 * dpr, yPos - pillH / 2));

      for (const prevY of usedYs) {
        if (Math.abs(pillY - prevY) < pillH + 2 * dpr) {
          pillY = pillY >= prevY ? prevY + pillH + 2 * dpr : prevY - pillH - 2 * dpr;
          pillY = Math.max(top + 2 * dpr, Math.min(top + height - pillH - 2 * dpr, pillY));
        }
      }
      usedYs.push(pillY);

      ctx.save();
      ctx.setLineDash([]);
      drawRoundedRect(ctx, pillX, pillY, pillW, pillH, 4 * dpr);
      ctx.fillStyle = dark ? 'rgba(15, 23, 42, 0.88)' : 'rgba(255, 255, 255, 0.94)';
      ctx.fill();
      ctx.strokeStyle = spec.color;
      ctx.lineWidth = 1.05 * dpr;
      ctx.stroke();

      ctx.fillStyle = dark ? '#f1f5f9' : '#0f172a';
      ctx.textAlign = 'left';
      ctx.textBaseline = 'middle';
      ctx.fillText(text, pillX + padX, pillY + pillH / 2 + 0.5 * dpr);
      ctx.restore();
    }
  }

  ctx.restore();
}

export const DualPreviewChart: React.FC<Props> = React.memo(({ groups, globalPlan, selectedGroupId, dark, onSwitchScope }) => {
  const motorRef = useRef<HTMLDivElement>(null);
  const brakeRef = useRef<HTMLDivElement>(null);
  const singleRef = useRef<HTMLDivElement>(null);
  const [previewScope, setPreviewScope] = useState<'all' | 'group'>('all');
  const [chartLayout, setChartLayout] = useState<'dual' | 'single'>('dual');
  const [showMotor, setShowMotor] = useState(true);
  const [showTorque, setShowTorque] = useState(true);
  const [showVoltage, setShowVoltage] = useState(true);
  const [showPeaks, setShowPeaks] = useState(true);

  const showBrakePane = showTorque || showVoltage;
  const hasAnySeries = showMotor || showBrakePane;

  const focusGroupId = previewScope === 'group' ? selectedGroupId : undefined;
  const activeGroupCount = useMemo(
    () => groups.filter((g) => g.enabled && g.steps.some((s) => s.enabled)).length,
    [groups]
  );
  const yMotorLabel = useMemo(() => motorAxisLabel(groups, focusGroupId), [groups, focusGroupId]);

  const [result, setResult] = useState<{
    key: string;
    preview?: TrialPlanPreview;
    error?: string;
  } | null>(null);

  const reqKey = useMemo(
    () => JSON.stringify({ groups, globalPlan, focusGroupId }),
    [groups, globalPlan, focusGroupId]
  );

  useEffect(() => {
    const request = new AbortController();
    const timer = window.setTimeout(() => {
      api.previewTrialGroups(groups, globalPlan, focusGroupId, request.signal).then((preview) => {
        if (!request.signal.aborted) setResult({ key: reqKey, preview });
      }).catch((error) => {
        if (!request.signal.aborted) {
          setResult({ key: reqKey, error: error instanceof Error ? error.message : '计划预览生成失败' });
        }
      });
    }, 100);
    return () => {
      window.clearTimeout(timer);
      request.abort();
    };
  }, [groups, globalPlan, focusGroupId, reqKey]);

  const currentResult = result?.key === reqKey ? result : null;
  const preview = currentResult?.preview;
  const sampledS = preview?.time[preview.time.length - 1] ?? 0;

  useEffect(() => {
    const axisStroke = dark ? '#94a3b8' : '#475569';
    const gridStroke = dark ? 'rgba(255,255,255,0.065)' : 'rgba(15,23,42,0.075)';
    const xAxis = (showLabel: boolean): uPlot.Axis => ({
      stroke: axisStroke,
      grid: { stroke: gridStroke, dash: [2, 3] },
      font: '12px "JetBrains Mono", Consolas, monospace',
      label: showLabel ? '时间 (s)' : undefined,
      labelFont: '600 12px "Microsoft YaHei UI", sans-serif',
      labelSize: showLabel ? 20 : 0,
      size: 28
    });
    const yAxis = (label: string, side: 1 | 3 = 3): uPlot.Axis => ({
      side,
      stroke: axisStroke,
      grid: side === 3 ? { stroke: gridStroke, dash: [2, 3] } : { show: false },
      font: '12px "JetBrains Mono", Consolas, monospace',
      label,
      labelFont: '600 12px "Microsoft YaHei UI", sans-serif',
      labelSize: 22,
      gap: 6,
      size: 64
    });

    if (!hasAnySeries) return;

    const brakeYLabel = showTorque && showVoltage
      ? '扭矩 (N·m) / 电压 (V)'
      : showTorque
        ? '目标扭矩 (N·m)'
        : '固定 / 抱死电压 (V)';

    const motorUnit = extractUnit(yMotorLabel);

    if (chartLayout === 'single') {
      const el = singleRef.current;
      if (!el) return;
      const timeArr = preview?.time.length ? preview.time : [0, 1];
      const emptyArr = [null, null];
      const singleData: (number[] | (number | null)[])[] = [timeArr];
      const singleSeries: uPlot.Series[] = [
        { label: '时间', value: (_u, v) => (v == null ? '--' : `${v.toFixed(2)}s`) }
      ];
      const singlePeaks: PeakSpec[] = [];
      const useDualY = showMotor && showBrakePane;
      const brakeScale: 'y' | 'y2' = useDualY ? 'y2' : 'y';
      const brakeSide: 1 | 3 = useDualY ? 1 : 3;

      if (showMotor) {
        singleData.push(preview?.time.length ? preview.motor : emptyArr);
        singlePeaks.push({ seriesIdx: singleSeries.length, scale: 'y', side: 3, color: '#34d399', unit: motorUnit });
        singleSeries.push({ label: `电机给定 (${yMotorLabel})`, scale: 'y', stroke: '#34d399', width: 2.2, fill: 'rgba(52,211,153,0.06)', points: { show: false } });
      }
      if (showTorque) {
        singleData.push(preview?.time.length ? preview.brakeNm : emptyArr);
        singlePeaks.push({ seriesIdx: singleSeries.length, scale: brakeScale, side: brakeSide, color: '#38bdf8', unit: 'N·m' });
        singleSeries.push({ label: '目标扭矩 (N·m)', scale: brakeScale, stroke: '#38bdf8', width: 2.2, fill: 'rgba(56,189,248,0.07)', points: { show: false }, spanGaps: false });
      }
      if (showVoltage) {
        singleData.push(preview?.time.length ? preview.brakeV : emptyArr);
        singlePeaks.push({ seriesIdx: singleSeries.length, scale: brakeScale, side: brakeSide, color: '#f59e0b', unit: 'V' });
        singleSeries.push({ label: '固定/抱死电压 (V)', scale: brakeScale, stroke: '#f59e0b', width: 1.8, dash: [5, 4], points: { show: false }, spanGaps: false });
      }

      const axes: uPlot.Axis[] = [xAxis(true)];
      const scales: uPlot.Scales = { x: { time: false }, y: { auto: true, range: paddedYRange } };
      if (showMotor) {
        axes.push(yAxis(yMotorLabel, 3));
      } else {
        axes.push(yAxis(brakeYLabel, 3));
      }
      if (useDualY) {
        scales.y2 = { auto: true, range: paddedYRange };
        axes.push({ ...yAxis(brakeYLabel, 1), scale: 'y2' });
      }

      const u = new uPlot(
        {
          width: Math.max(220, Math.floor(el.clientWidth)),
          height: Math.max(180, Math.floor(el.clientHeight - 28)),
          cursor: { drag: { x: true, y: false, uni: 30 } },
          scales,
          axes,
          series: singleSeries,
          hooks: showPeaks ? { draw: [(plot) => drawPeakGuides(plot, singlePeaks, dark)] } : undefined
        },
        singleData as uPlot.AlignedData,
        el
      );
      const detach = attachPlotInteractions(u);
      let lastW = 0, lastH = 0;
      const ro = new ResizeObserver(() => {
        if (!singleRef.current) return;
        const w = Math.max(220, Math.floor(singleRef.current.clientWidth));
        const h = Math.max(180, Math.floor(singleRef.current.clientHeight - 28));
        if (Math.abs(w - lastW) > 2 || Math.abs(h - lastH) > 2) {
          lastW = w; lastH = h;
          u.setSize({ width: w, height: h });
        }
      });
      ro.observe(el);
      return () => { detach(); ro.disconnect(); u.destroy(); };
    }

    const elM = showMotor ? motorRef.current : null;
    const elB = showBrakePane ? brakeRef.current : null;
    if ((showMotor && !elM) || (showBrakePane && !elB)) return;

    const timeArr = preview?.time.length ? preview.time : [0, 1];
    const emptyArr = [null, null];
    const sync = uPlot.sync('mwb-preview');

    const makeOpts = (el: HTMLDivElement, yLbl: string, showXLabel: boolean, series: uPlot.Series[], peaks: PeakSpec[]): uPlot.Options => ({
      width: Math.max(200, Math.floor(el.clientWidth)),
      height: Math.max(120, Math.floor(el.clientHeight - 26)),
      cursor: { sync: { key: sync.key }, drag: { x: true, y: false, uni: 30 } },
      scales: { x: { time: false }, y: { auto: true, range: paddedYRange } },
      axes: [xAxis(showXLabel), yAxis(yLbl, 3)],
      series,
      hooks: showPeaks ? { draw: [(plot) => drawPeakGuides(plot, peaks, dark)] } : undefined
    });

    let uM: uPlot | null = null;
    let detachM: (() => void) | null = null;
    if (elM) {
      const motorData: uPlot.AlignedData = preview?.time.length ? [preview.time, preview.motor] : [[0, 1], [null, null]];
      uM = new uPlot(
        makeOpts(
          elM,
          yMotorLabel,
          !elB,
          [
            { label: '时间', value: (_u, v) => (v == null ? '--' : `${v.toFixed(2)}s`) },
            { label: `电机控制计划给定 (${yMotorLabel})`, stroke: '#34d399', width: 2.2, fill: 'rgba(52,211,153,0.07)', points: { show: false } }
          ],
          [{ seriesIdx: 1, scale: 'y', side: 3, color: '#34d399', unit: motorUnit }]
        ),
        motorData,
        elM
      );
      detachM = attachPlotInteractions(uM);
    }

    let uB: uPlot | null = null;
    let detachB: (() => void) | null = null;
    if (elB) {
      const brakeData: (number[] | (number | null)[])[] = [timeArr];
      const brakeSeries: uPlot.Series[] = [
        { label: '时间', value: (_u, v) => (v == null ? '--' : `${v.toFixed(2)}s`) }
      ];
      const brakePeaks: PeakSpec[] = [];
      if (showTorque) {
        brakeData.push(preview?.time.length ? preview.brakeNm : emptyArr);
        brakePeaks.push({ seriesIdx: brakeSeries.length, scale: 'y', side: 3, color: '#38bdf8', unit: 'N·m' });
        brakeSeries.push({ label: '目标扭矩曲线 (N·m)', stroke: '#38bdf8', width: 2.2, fill: 'rgba(56,189,248,0.08)', points: { show: false }, spanGaps: false });
      }
      if (showVoltage) {
        brakeData.push(preview?.time.length ? preview.brakeV : emptyArr);
        brakePeaks.push({ seriesIdx: brakeSeries.length, scale: 'y', side: 3, color: '#f59e0b', unit: 'V' });
        brakeSeries.push({ label: '固定 / 抱死电压 (V)', stroke: '#f59e0b', width: 1.8, dash: [5, 4], points: { show: false }, spanGaps: false });
      }
      uB = new uPlot(
        makeOpts(elB, brakeYLabel, true, brakeSeries, brakePeaks),
        brakeData as uPlot.AlignedData,
        elB
      );
      detachB = attachPlotInteractions(uB);
    }

    let lastMW = 0, lastMH = 0, lastBW = 0, lastBH = 0;
    const ro = new ResizeObserver(() => {
      if (uM && motorRef.current) {
        const w = Math.max(200, Math.floor(motorRef.current.clientWidth));
        const h = Math.max(120, Math.floor(motorRef.current.clientHeight - 26));
        if (Math.abs(w - lastMW) > 2 || Math.abs(h - lastMH) > 2) {
          lastMW = w; lastMH = h;
          uM.setSize({ width: w, height: h });
        }
      }
      if (uB && brakeRef.current) {
        const w = Math.max(200, Math.floor(brakeRef.current.clientWidth));
        const h = Math.max(120, Math.floor(brakeRef.current.clientHeight - 26));
        if (Math.abs(w - lastBW) > 2 || Math.abs(h - lastBH) > 2) {
          lastBW = w; lastBH = h;
          uB.setSize({ width: w, height: h });
        }
      }
    });
    if (elM) ro.observe(elM);
    if (elB) ro.observe(elB);

    return () => {
      detachM?.();
      detachB?.();
      ro.disconnect();
      uM?.destroy();
      uB?.destroy();
    };
  }, [preview, dark, chartLayout, yMotorLabel, showMotor, showTorque, showVoltage, showBrakePane, hasAnySeries, showPeaks]);

  return (
    <div className="flex flex-col h-full min-h-0" style={{ background: 'var(--scope-bg)' }}>
      <div
        className="h-[36px] shrink-0 px-3 hairline-b flex items-center justify-between gap-2 text-[11.5px]"
        style={{ background: 'var(--chrome)' }}
      >
        <div className="flex items-center gap-2">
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

          <div className="inline-flex rounded-md p-0.5 hairline" style={{ background: 'var(--surface-2)' }}>
            <button
              onClick={() => setChartLayout('dual')}
              className="px-2 py-0.5 rounded text-[11px]"
              style={{
                background: chartLayout === 'dual' ? 'var(--elevated)' : 'transparent',
                color: chartLayout === 'dual' ? 'var(--ink)' : 'var(--muted)',
                fontWeight: chartLayout === 'dual' ? 600 : 400
              }}
            >
              双图分轨
            </button>
            <button
              onClick={() => setChartLayout('single')}
              className="px-2 py-0.5 rounded text-[11px]"
              style={{
                background: chartLayout === 'single' ? 'var(--elevated)' : 'transparent',
                color: chartLayout === 'single' ? 'var(--ink)' : 'var(--muted)',
                fontWeight: chartLayout === 'single' ? 600 : 400
              }}
            >
              单图叠加
            </button>
          </div>

          {activeGroupCount > 1 && (
            <div className="inline-flex rounded-md p-0.5 hairline" style={{ background: 'var(--surface-2)' }}>
              <button
                onClick={() => setPreviewScope('all')}
                className="px-2 py-0.5 rounded text-[11px]"
                style={{
                  background: previewScope === 'all' ? 'var(--elevated)' : 'transparent',
                  color: previewScope === 'all' ? 'var(--ink)' : 'var(--muted)',
                  fontWeight: previewScope === 'all' ? 600 : 400
                }}
              >
                全部组合 (各1周期)
              </button>
              <button
                onClick={() => setPreviewScope('group')}
                className="px-2 py-0.5 rounded text-[11px]"
                style={{
                  background: previewScope === 'group' ? 'var(--elevated)' : 'transparent',
                  color: previewScope === 'group' ? 'var(--ink)' : 'var(--muted)',
                  fontWeight: previewScope === 'group' ? 600 : 400
                }}
              >
                当前组合 (1周期)
              </button>
            </div>
          )}

          {preview ? (
            <span className="tabular text-[11px]" style={{ color: 'var(--muted)' }}>
              {preview.focusGroupName ? `${preview.focusGroupName} · ` : ''}
              单周期 <strong style={{ color: 'var(--ink)' }}>{durationLabel(sampledS)}</strong> · 预计总时长{' '}
              <strong style={{ color: 'var(--ink)' }}>{preview.hasInfinite ? '无限' : durationLabel(preview.totalS)}</strong>
              {preview.groupSummaries?.some((g) => g.truncated) && (
                <span className="ml-1.5 text-amber-500">· 含时长截断组</span>
              )}
            </span>
          ) : !currentResult && <span className="text-[11px]" style={{ color: 'var(--muted)' }}>正在生成计划预览…</span>}
        </div>
        <span className="hidden xl:inline text-[10.5px]" style={{ color: 'var(--muted)' }}>
          {preview?.hasAutoLoad ? '寻压在运行中确定 · ' : ''}滚轮缩放 · 双击复位
        </span>
      </div>

      <div
        className="min-h-[30px] shrink-0 px-3 py-1 hairline-b flex flex-wrap items-center gap-1.5 text-[11px]"
        style={{ background: 'var(--chrome)' }}
      >
        <span style={{ color: 'var(--muted)' }}>显示参数:</span>
        {[
          { key: 'motor', label: `电机给定 (${yMotorLabel})`, checked: showMotor, color: '#34d399', toggle: () => setShowMotor((v) => !v) },
          { key: 'torque', label: '目标扭矩 (N·m)', checked: showTorque, color: '#38bdf8', toggle: () => setShowTorque((v) => !v) },
          { key: 'voltage', label: '固定/抱死电压 (V)', checked: showVoltage, color: '#f59e0b', toggle: () => setShowVoltage((v) => !v) }
        ].map((item) => (
          <button
            key={item.key}
            type="button"
            onClick={item.toggle}
            aria-pressed={item.checked}
            className="inline-flex items-center gap-1.5 px-2 py-0.5 rounded hairline transition-colors"
            style={{
              background: item.checked ? 'var(--surface-2)' : 'transparent',
              color: item.checked ? 'var(--ink)' : 'var(--muted)',
              opacity: item.checked ? 1 : 0.6
            }}
          >
            <span
              className="w-2 h-2 rounded-full shrink-0"
              style={{ background: item.checked ? item.color : 'var(--muted)' }}
            />
            <span>{item.label}</span>
          </button>
        ))}
        <div className="ml-auto flex items-center gap-2">
          <button
            type="button"
            onClick={() => setShowPeaks((v) => !v)}
            aria-pressed={showPeaks}
            className="inline-flex items-center gap-1.5 px-2 py-0.5 rounded hairline transition-colors"
            style={{
              background: showPeaks ? 'var(--surface-2)' : 'transparent',
              color: showPeaks ? 'var(--ink)' : 'var(--muted)',
              opacity: showPeaks ? 1 : 0.65
            }}
            title="在波动/正弦曲线的峰谷处绘制水平虚线横跨至 Y 轴"
          >
            <span className="w-2.5 h-0 border-t border-dashed" style={{ borderColor: showPeaks ? '#34d399' : 'var(--muted)' }} />
            <span>峰值标线</span>
          </button>
          <button
            type="button"
            onClick={() => { setShowMotor(true); setShowTorque(true); setShowVoltage(true); }}
            className="px-1.5 py-0.5 rounded text-[10.5px] hover:underline"
            style={{ color: 'var(--muted)' }}
          >
            全选
          </button>
        </div>
      </div>

      {currentResult?.error && (
        <p role="alert" className="shrink-0 px-3.5 py-2 text-xs text-red-700 dark:text-red-300">
          计划预览失败。{currentResult.error}
        </p>
      )}

      {!hasAnySeries ? (
        <div className="flex-1 min-h-0 flex items-center justify-center text-xs" style={{ color: 'var(--muted)' }}>
          请至少勾选一个预览参数
        </div>
      ) : chartLayout === 'single' ? (
        <div className="flex-1 min-h-0 flex flex-col overflow-hidden">
          <div className="px-3.5 pt-2 flex items-center justify-between text-[11.5px] shrink-0" style={{ color: 'var(--muted)' }}>
            <span className="font-medium" style={{ color: 'var(--ink-2)' }}>
              计划叠加预览（{[
                showMotor ? yMotorLabel : null,
                showTorque ? '目标扭矩' : null,
                showVoltage ? '励磁/抱死电压' : null
              ].filter(Boolean).join(' + ')}）
            </span>
            <span>滚轮缩放 · 左键框选 · 右键平移 · 双击复位</span>
          </div>
          <div ref={singleRef} className="flex-1 w-full min-h-0 px-1 overflow-hidden" />
        </div>
      ) : (
        <div className="flex-1 min-h-0 flex flex-col overflow-hidden">
          {showMotor && (
            <div className={`flex-1 min-h-[140px] flex flex-col overflow-hidden ${showBrakePane ? 'hairline-b' : ''}`}>
              <div className="px-3.5 pt-2 flex items-center justify-between text-[11px] shrink-0" style={{ color: 'var(--muted)' }}>
                <span className="flex items-center gap-1.5 font-medium" style={{ color: 'var(--ink-2)' }}>
                  <span className="w-1.5 h-1.5 rounded-full bg-emerald-400" />
                  电机控制计划曲线
                </span>
                <span>{yMotorLabel}</span>
              </div>
              <div ref={motorRef} className="flex-1 w-full min-h-0 px-1 overflow-hidden" />
            </div>
          )}

          {showBrakePane && (
            <div className="flex-1 min-h-[140px] flex flex-col overflow-hidden">
              <div className="px-3.5 pt-2 flex items-center justify-between text-[11px] shrink-0" style={{ color: 'var(--muted)' }}>
                <span className="flex items-center gap-1.5 font-medium" style={{ color: 'var(--ink-2)' }}>
                  <span className="w-1.5 h-1.5 rounded-full bg-sky-400" />
                  磁粉制动器 / 堵转目标扭矩曲线
                </span>
                <span>{showTorque && showVoltage ? '扭矩 (N·m) / 励磁电压 (V)' : showTorque ? '扭矩 (N·m)' : '励磁电压 (V)'}</span>
              </div>
              <div ref={brakeRef} className="flex-1 w-full min-h-0 px-1 overflow-hidden" />
            </div>
          )}
        </div>
      )}
    </div>
  );
});
