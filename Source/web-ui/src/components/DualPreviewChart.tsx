import React, { useEffect, useMemo, useRef } from 'react';
import uPlot from 'uplot';
import { evalWave, toSeconds, TrialGroup } from '../types';

interface Props {
  groups: TrialGroup[];
  dark: boolean;
  onSwitchScope?: () => void;
}

export const DualPreviewChart: React.FC<Props> = React.memo(({ groups, dark, onSwitchScope }) => {
  const motorRef = useRef<HTMLDivElement>(null);
  const brakeRef = useRef<HTMLDivElement>(null);

  const preview = useMemo(() => {
    const ts: number[] = [];
    const motorVals: number[] = [];
    const brakeVals: (number | null)[] = [];
    const brakeV: (number | null)[] = [];
    let tBase = 0;
    let activeStepCount = 0;
    let hasInfinite = false;
    let hasAutoLoad = false;

    for (const grp of groups) {
      if (!grp.enabled) continue;
      const enabledSteps = grp.steps.filter((s) => s.enabled);
      if (enabledSteps.length === 0) continue;
      activeStepCount += enabledSteps.length;
      if (grp.repeatPolicy === 'infinite') hasInfinite = true;

      const oneRoundS = enabledSteps.reduce((acc, s) => acc + toSeconds(s.durationVal, s.durationUnit), 0);
      const maxPreviewRounds =
        grp.repeatPolicy === 'once' || grp.repeatPolicy === 'infinite'
          ? 1
          : grp.repeatPolicy === 'count'
            ? Math.min(grp.repeatCount, 5)
            : Math.min(5, Math.max(1, Math.ceil(toSeconds(grp.repeatDurationVal, grp.repeatDurationUnit) / Math.max(0.1, oneRoundS))));
      const groupCapS = grp.repeatPolicy === 'duration' ? toSeconds(grp.repeatDurationVal, grp.repeatDurationUnit) : Infinity;
      let grpElapsed = 0;

      for (let r = 0; r < maxPreviewRounds && grpElapsed < groupCapS; r++) {
        for (const st of enabledSteps) {
          if (grpElapsed >= groupCapS) break;
          if (st.mode === 'dual' && st.brakeMode === 'lock_nm') hasAutoLoad = true;
          const rawDur = toSeconds(st.durationVal, st.durationUnit);
          const dur = Math.min(rawDur, groupCapS - grpElapsed);
          const n = Math.max(16, Math.min(160, Math.round(Math.min(dur, 10) * 20)));
          for (let i = 0; i <= n; i++) {
            const dt = (dur * i) / n;
            ts.push(Number((tBase + dt).toFixed(4)));
            if (st.mode === 'stall') {
              const nm = evalWave(st.stallShape, dt, dur, st.stallStartNm, st.stallEndNm, st.stallAmpNm, st.stallFreqHz, st.stallDuty);
              motorVals.push(0);
              brakeVals.push(nm);
              brakeV.push(st.stallLockV);
            } else {
              motorVals.push(evalWave(st.motorShape, dt, dur, st.motorStart, st.motorEnd, st.motorAmp, st.motorFreqHz, st.motorDuty));
              if (st.brakeMode === 'lock_nm') {
                brakeVals.push(Math.max(0, st.brakeStart));
                brakeV.push(null);
              } else if (st.brakeMode === 'closed_nm') {
                brakeVals.push(Math.max(0, evalWave(st.brakeShape, dt, dur, st.brakeStart, st.brakeEnd, st.brakeAmp, st.brakeFreqHz, st.brakeDuty)));
                brakeV.push(null);
              } else if (st.brakeMode === 'direct_v') {
                brakeVals.push(null);
                brakeV.push(Math.max(0, Math.min(10, evalWave(st.brakeShape, dt, dur, st.brakeStart, st.brakeEnd, st.brakeAmp, st.brakeFreqHz, st.brakeDuty))));
              } else {
                brakeVals.push(0);
                brakeV.push(0);
              }
            }
          }
          tBase += dur;
          grpElapsed += dur;
        }
      }
    }

    if (ts.length === 0) {
      return {
        totalS: 0, activeStepCount: 0, hasInfinite: false, hasAutoLoad: false,
        motorData: [[0, 1], [0, 0]] as uPlot.AlignedData,
        brakeData: [[0, 1], [0, 0], [null, null]] as uPlot.AlignedData
      };
    }
    return {
      totalS: tBase,
      activeStepCount,
      hasInfinite,
      hasAutoLoad,
      motorData: [ts, motorVals] as uPlot.AlignedData,
      brakeData: [ts, brakeVals, brakeV] as uPlot.AlignedData
    };
  }, [groups]);

  useEffect(() => {
    const elM = motorRef.current;
    const elB = brakeRef.current;
    if (!elM || !elB) return;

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
      preview.motorData,
      elM
    );

    const uB = new uPlot(
      makeOpts(elB, [
        { label: 't', value: (_u, v) => (v == null ? '--' : `${v.toFixed(2)}s`) },
        { label: '目标扭矩曲线 (N·m)', stroke: '#38bdf8', width: 2.0, fill: 'rgba(56,189,248,0.08)', points: { show: false }, spanGaps: false },
        { label: '固定 / 抱死电压 (V)', stroke: '#f59e0b', width: 1.7, dash: [5, 4], points: { show: false }, spanGaps: false }
      ]),
      preview.brakeData,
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
          <span className="tabular text-[11px]" style={{ color: 'var(--muted)' }}>
            已勾选 <strong style={{ color: 'var(--ink)' }}>{preview.activeStepCount}</strong> 段 · 预览时长{' '}
            <strong style={{ color: 'var(--ink)' }}>
              {preview.totalS >= 60 ? `${(preview.totalS / 60).toFixed(1)} min` : `${preview.totalS.toFixed(1)} s`}
            </strong>
            {preview.hasInfinite && ' (含无限循环组合)'}
          </span>
        </div>
        {preview.hasAutoLoad && (
          <span className="text-[11px]" style={{ color: 'var(--muted)' }}>寻压时长与锁压电压在运行中确定</span>
        )}
      </div>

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
