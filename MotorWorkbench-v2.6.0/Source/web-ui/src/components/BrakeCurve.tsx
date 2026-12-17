import {useEffect,useRef} from 'react';
import uPlot from 'uplot';
import {num} from '../utils/engineering';
import type {AppState, FeedforwardPt} from '../types';
import type {CalibrationDraft} from './useCalibrationDraft';

export function BrakeCurve({state,dark,data,curveOverride,isScan}:{state:AppState;dark:boolean;data:CalibrationDraft;curveOverride?:FeedforwardPt[];isScan?:boolean}) {
  const {source:effectiveSource,curve:draftCurve,fit,verified}=data;
  const draft = curveOverride ?? draftCurve;
  const showScan = isScan ?? (effectiveSource === 'scan');
  const chartRef=useRef<HTMLDivElement>(null);
  const activeCurve = (() => {
    if (showScan && !draft?.length) {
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
  const hasDetails=!!(activeCurve.length||result?.levels?.length||fit||(showScan&&state.calPoints.length));
  const badgeText=!last
    ? (!state.connected?'未连接台架':'尚未标定')
    : !result?'待验证':!verified?'验证条件已变化':result.passed?'稳态验证通过':result.status||'验证超限';
  return <>
    <div className="mw-row">
      <h2>制动器特性</h2>
      <strong className={last&&verified?(result?.passed?'ready-text':'mw-advice'):''}>
        {badgeText}
      </strong>
    </div>
    {last ? (
      <>
        <div className="curve-plot" ref={chartRef}/>
        <div className="mw-row">
          <b>覆盖 0 – {num(Math.max(...activeCurve.map(p=>p.t)))} N·m · {activeCurve.length} 点</b>
          {fit?.virtual&&<span className="mw-advice">虚拟扫描 · 仅供演练</span>}
        </div>
      </>
    ) : (
      <div className="rounded-lg p-5 text-center space-y-2 hairline" style={{background:'var(--elevated)'}}>
        <div className="text-sm font-medium">{!state.connected ? '当前未连接台架，暂无制动曲线' : '台架暂无制动曲线'}</div>
        <p className="text-xs" style={{color:'var(--muted)'}}>
          {!state.connected
            ? '可先在右上角连接台架读取板卡曲线，或直接点「下一步」保存装夹草稿。'
            : '若仅使用开环电流/位置控制，可直接点「下一步」跳过；如需带载扭矩闭环，请展开左侧「重新标定」扫点。'}
        </p>
      </div>
    )}
    {hasDetails&&<details className="hairline-t pt-3">
      <summary>原始点表与验证结果</summary>
      {result?.levels?.map(level=><p key={level.targetNm}>{level.targetNm} N·m · {level.Status} · {level.samples} 点 · 平均误差 {num(level.avgErrorNm)} N·m</p>)}
      {fit&&<><p>扫描 Kt {num(fit.ktNmPerA)} N·m/A · {fit.reason} {fit.conditions}</p>
        {[fit.forward,fit.reverse].map((side,i)=>side&&<p key={i}>{i?'反向':'正向'} Kt {num(side.ktNmPerA)} · 空载 {num(side.idleA)} A · R² {num(side.r2)} · {side.points} 点</p>)}</>}
      {showScan&&<><p>{state.calStopReason}</p>
        <table><thead><tr><th>方向</th><th>V</th><th>N·m</th><th>rpm</th><th>A</th><th>有效</th></tr></thead>
          <tbody>{state.calPoints.map((pt,i)=><tr key={i}><td>{pt.dir}</td><td>{num(pt.v)}</td><td>{num(pt.torqueNm)}</td>
            <td>{num(pt.speedRpm)}</td><td>{num(pt.phaseA)}</td><td>{pt.valid===false?'否':'是'}</td></tr>)}</tbody>
        </table></>}
      {!!draft?.length&&<table><thead><tr><th>曲线点</th><th>OUT1 (mV)</th><th>扭矩 (mN·m)</th></tr></thead>
        <tbody>{draft.map((pt,i)=><tr key={i}><td>{i+1}</td><td>{pt.mv}</td><td>{pt.torqueMnm}</td></tr>)}</tbody>
      </table>}
    </details>}
  </>;
}
