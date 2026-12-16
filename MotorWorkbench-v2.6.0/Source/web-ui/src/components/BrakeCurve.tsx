import {useEffect,useRef} from 'react';
import uPlot from 'uplot';
import {num} from '../utils/engineering';
import type {AppState} from '../types';
import type {CalibrationDraft} from './useCalibrationDraft';

export function BrakeCurve({state,dark,data}:{state:AppState;dark:boolean;data:CalibrationDraft}) {
  const {source:effectiveSource,curve:draft,fit,verified}=data;
  const chartRef=useRef<HTMLDivElement>(null);
  const activeCurve = (() => {
    if (effectiveSource === 'scan' && !draft?.length) {
      const dir = state.calPoints[state.calPoints.length - 1]?.dir;
      return state.calPoints.filter(p => p.dir === dir && p.valid !== false).map(p => ({v:p.v,t:p.torqueNm})).sort((a,b)=>a.v-b.v);
    }
    return (draft || []).map(p=>({v:p.mv/1000,t:p.torqueMnm/1000}));
  })();
  // State events repeat the same point arrays. Keep the chart and cursor until a point changes.
  const dataKey=JSON.stringify(activeCurve);

  useEffect(() => {
    const el = chartRef.current;
    if (!el||!activeCurve.length) return;
    const xs = activeCurve.map(p=>p.v);
    const ys = activeCurve.map(p=>p.t);
    const axisStroke = dark ? '#707a8d' : '#64748b';
    const gridStroke = dark ? 'rgba(255,255,255,0.06)' : 'rgba(15,23,42,0.07)';
    const u = new uPlot(
      {
        width: el.clientWidth,
        height: Math.max(185, el.clientHeight - 42),
        scales: { x: { time: false }, y: { auto: true } },
        axes: [
          { stroke: axisStroke, grid: { stroke: gridStroke, dash: [2, 3] }, label: 'OUT1 励磁电压 (V)', font: '10.5px "JetBrains Mono", Consolas, monospace' },
          { stroke: axisStroke, grid: { stroke: gridStroke, dash: [2, 3] }, label: '扭矩 (N·m)', font: '10.5px "JetBrains Mono", Consolas, monospace', size: 54 }
        ],
        series: [
          { label: 'OUT1', value: (_u, v) => (v == null ? '--' : `${v.toFixed(2)} V`) },
          {
            label: '扭矩',
            stroke: '#2776df',
            width: 2.2,
            fill: 'rgba(39,118,223,0.09)',
            points: { show: true, size: 6, fill: '#2776df', stroke: dark ? '#0b0d12' : '#ffffff', width: 1.5 },
            value: (_u, v) => (v == null ? '--' : `${v.toFixed(3)} N·m`)
          }
        ]
      },
      [xs, ys],
      el
    );
    const ro = new ResizeObserver(() => {
      if (chartRef.current) u.setSize({ width: chartRef.current.clientWidth, height: Math.max(185, chartRef.current.clientHeight - 42) });
    });
    ro.observe(el);
    return () => { ro.disconnect(); u.destroy(); };
  }, [dataKey, dark]);


  const result=state.calVerify;
  const last=activeCurve[activeCurve.length-1];
  return <>
    <div className="mw-row">
      <h2>制动器特性</h2>
      <strong className={verified?(result?.passed?'ready-text':'mw-advice'):''}>
        {!result?'未验证':!verified?'验证条件已变化':result.passed?'稳态验证通过':result.status||'验证超限'}
      </strong>
    </div>
    <div className="curve-plot" ref={chartRef}>
      {!last&&<p>完成扫点或选择已有曲线后，在这里查看量程。</p>}
    </div>
    <div className="mw-row">
      <b>{last?'覆盖 0 – '+num(Math.max(...activeCurve.map(p=>p.t)))+' N·m':'暂无曲线'} · {activeCurve.length} 点</b>
      {fit?.virtual&&<span className="mw-advice">虚拟扫描 · 仅供演练</span>}
    </div>
    <details className="hairline-t pt-3">
      <summary>查看原始点表与判据详情</summary>
      <p>转速 ±10%，扭矩容差为 0.05 N·m 与目标值 4% 中的较大值。稳定 0.5 s 后独立采集 1 s，至少 10 个新样本。每档允许等待 0.5–3600 s。</p>
      {result?.levels?.map(level=><p key={level.targetNm}>{level.targetNm} N·m · {level.Status} · {level.samples} 点 · 平均误差 {num(level.avgErrorNm)} N·m</p>)}
      {fit&&<><p>扫描 Kt {num(fit.ktNmPerA)} N·m/A · {fit.reason} {fit.conditions}</p>
        {[fit.forward,fit.reverse].map((side,i)=>side&&<p key={i}>{i?'反向':'正向'} Kt {num(side.ktNmPerA)} · 空载 {num(side.idleA)} A · R² {num(side.r2)} · {side.points} 点</p>)}</>}
      {effectiveSource==='scan'&&<><p>{state.calStopReason}</p>
        <table><thead><tr><th>方向</th><th>V</th><th>N·m</th><th>rpm</th><th>A</th><th>有效</th></tr></thead>
          <tbody>{state.calPoints.map((pt,i)=><tr key={i}><td>{pt.dir}</td><td>{num(pt.v)}</td><td>{num(pt.torqueNm)}</td>
            <td>{num(pt.speedRpm)}</td><td>{num(pt.phaseA)}</td><td>{pt.valid===false?'否':'是'}</td></tr>)}</tbody>
        </table></>}
      <table><thead><tr><th>曲线点</th><th>OUT1 (mV)</th><th>扭矩 (mN·m)</th></tr></thead>
        <tbody>{draft?.map((pt,i)=><tr key={i}><td>{i+1}</td><td>{pt.mv}</td><td>{pt.torqueMnm}</td></tr>)}</tbody>
      </table>
    </details>
  </>;
}
