import {useState} from 'react';
import {api} from '../api';
import type {CurveSource} from '../types';
import {ffKey} from '../utils/bench';
import {num} from '../utils/engineering';
import type {Bench} from './Bench';
import type {Session} from './session';
import type {CalibrationDraft} from './useCalibrationDraft';
import {NumericInput} from './NumericInput';
import {AdvancedFields,scanFields,verificationFields} from './AdvancedFields';
import {BrakeCurve} from './BrakeCurve';

export const sources={scan:'本次扫描',local:'本机方案',board:'台架当前曲线',empty:'暂不标定'};
type Props={session:Session;bench:Bench;data:CalibrationDraft;dark:boolean;run:(action:()=>Promise<void>)=>void};

export function BrakeCalibration({session,bench,data,dark,run}:Props) {
  const {state,params,busy,commit,notify,preset}=session;
  const {fields:f,setFields,scanOptions,setScanOptions,test,setTest,sensor,editSensor,changed,curve,source,choose}=data;
  const [zeroed,setZeroed]=useState<string>();
  const board={...sensor,connectionId:state.connectionId,bootId:state.bootId};
  const ready=params&&state.connected&&!changed&&!busy;
  const hasBoardCurve=!!params?.feedforward.length;
  const mismatch=!!params&&ffKey(curve)!==ffKey(params.feedforward);

  // Recommended verification parameters derived from selected fixture
  const m=bench.jointModule;
  const t=bench.transmission;
  const ratio=t.mode==='direct' ? m.gearRatio : (m.gearRatio && t.externalRatio ? m.gearRatio*t.externalRatio : t.externalRatio ?? m.gearRatio);
  const ratedRot=m.catalog?.rotationNm ?? m.ratedTorqueNm;
  const kt=t.effectiveKt ?? m.measuredKtNmPerA ?? m.ktNmPerA;
  const recTorque=ratedRot ? Math.max(1, Math.round(ratedRot * 0.6 * 10) / 10) : 5;
  const recCurrent=kt && kt > 0 ? Math.max(2, Math.min(Math.round((recTorque / kt) * 1.5 * 10) / 10, (params?.motorLimitMa ?? 30000) / 1000)) : (m.ratedCurrentA ?? 10);
  const recSpeed=20;
  const applyRecommended=()=>{
    setFields({...f, verifyTargetNm: recTorque, maxTorqueNm: Math.max(recTorque, ratedRot ?? recTorque), currentA: recCurrent, speedRpm: recSpeed});
    notify(`已填入推荐验证参数：${recTorque} N·m · ${recCurrent} A · ${recSpeed} rpm`);
  };

  const field=(k:Exclude<keyof typeof f,'bidirectional'>,title:string,step=.1)=>
    <label>{title}<NumericInput value={f[k]} step={step} className="studio-input" onChange={n=>setFields({...f,[k]:n})}/></label>;
  const zero=()=>run(async()=>{
    const r=await api.zeroTorque();
    setZeroed(JSON.stringify(board));
    await session.refreshBoard();
    notify('归零完成 · 零偏 '+r.dynZeroMilliNm+' mN·m');
  });
  const scan=()=>run(async()=>{
    const {maxTorqueNm,currentA,speedRpm,maxMv,stepMv,bidirectional}=f;
    await api.startCalibration({...board,...scanOptions,maxTorqueNm,currentA,speedRpm,maxMv,stepMv,bidirectional});
    choose('scan');
    notify('已启动自动扫点');
  });
  const verify=()=>run(async()=>{
    const {verify}=await api.verifyCalibration({...board,...test,targetNm:f.verifyTargetNm,currentA:f.currentA,speedRpm:f.speedRpm});
    data.recordVerification(verify);
    const summary=verify.samples?`实测均值 ${num(verify.avgMeasuredNm)} N·m（偏差 ${num(verify.avgErrorNm)} N·m）`:verify.status||'验证未通过';
    notify(verify.passed?`稳态验证通过 · ${summary}`:`验证未通过 · ${verify.status}（${summary}）`,!verify.passed);
  });
  return <div className="setup-columns">
    <section className="mw-panel">
      {/* 0. Fixture spec & recommended verification parameters */}
      <div className="mw-note" style={{marginTop:0}}>
        <div className="mw-row">
          <strong>装夹规格与推荐参数</strong>
          <button type="button" className="studio-btn px-2.5 py-1 text-xs" disabled={busy} onClick={applyRecommended}>一键填入推荐值</button>
        </div>
        <div className="grid grid-cols-2 sm:grid-cols-4 gap-2 pt-2 text-xs tabular">
          <div><span style={{color:'var(--muted)'}}>减速比</span><div><strong>{ratio ? ratio+':1' : '未指定'}</strong></div></div>
          <div><span style={{color:'var(--muted)'}}>有效 Kt</span><div><strong>{kt ? num(kt)+' N·m/A' : '待标定'}</strong></div></div>
          <div><span style={{color:'var(--muted)'}}>额定转动 / 堵转</span><div><strong>{ratedRot ? num(ratedRot) : '—'} / {m.ratedTorqueNm ? num(m.ratedTorqueNm) : '—'} N·m</strong></div></div>
          <div><span style={{color:'var(--muted)'}}>推荐验证</span><div><strong>{recTorque} N·m · {recCurrent} A · {recSpeed} rpm</strong></div></div>
        </div>
      </div>

      {/* 1. Primary action: Steady-state verification first */}
      <div className="mw-row pt-2">
        <h2>1. 先测稳态验证（通过即可直接跳过标定）</h2>
        <label><input type="checkbox" checked={test.threeLoads} onChange={e=>setTest({...test,threeLoads:e.target.checked})}/> 低、中、高三档</label>
      </div>
      <div className="mw-fields">
        {field('verifyTargetNm',test.threeLoads?'高载目标 N·m':'验证目标 N·m')}
        {field('currentA','相电流上限 A')}
        {field('speedRpm','验证转速 rpm',1)}
        <label>允许误差 N·m
          <input className="studio-input" type="number" min={0} step={0.1} placeholder="默认 0.5 / 10%"
            value={test.toleranceNm??''}
            onChange={e=>setTest({...test, toleranceNm: e.target.value===''?undefined:Number(e.target.value)})}/>
        </label>
        {test.threeLoads&&(['lowNm','middleNm'] as const).map((k,i)=><label key={k}>{['低载 N·m','中载 N·m'][i]}
          <NumericInput className="studio-input" value={test[k]} step={.1} onChange={n=>setTest({...test,[k]:n})}/></label>)}
      </div>
      <AdvancedFields fields={verificationFields} values={test} change={patch=>setTest({...test,...patch})}/>
      {mismatch&&<p>台架当前曲线与右侧所选来源不一致。</p>}
      <div className="mw-row">
        <button className="studio-btn-primary px-4 py-2" disabled={!ready} onClick={verify}>开始稳态验证</button>
        {source==='scan'&&mismatch&&!!curve?.length&&<button disabled={!ready} className="studio-btn px-3 py-2"
          onClick={()=>commit({feedforward:curve})}>载入本次扫点结果供验证</button>}
      </div>

      {/* 2. Secondary action: Recalibrate only if needed or no curve exists */}
      <details className="hairline-t pt-3" open={!hasBoardCurve}>
        <summary className="cursor-pointer font-semibold text-sm">
          2. 验证偏差大或换了新制动器？展开重新标定（调零 + 自动扫点）
        </summary>
        <div className="space-y-3 pt-3">
          <div className="mw-row">
            <h3>空载调零</h3><b>{num(state.latest?.torque)} N·m</b>
            <button className="studio-btn p-2" disabled={!ready} onClick={zero}>传感器归零</button>
          </div>
          <div className="mw-row">
            <label>表头小数位 <select className="studio-input p-1" disabled={busy} value={sensor.dynDecimals}
              onChange={e=>editSensor({...sensor,dynDecimals:+e.target.value})}>
              {[0,1,2,3,4,5,6].map(n=><option key={n}>{n}</option>)}</select></label>
            <label>方向 <select className="studio-input p-1" disabled={busy} value={sensor.dynSign}
              onChange={e=>editSensor({...sensor,dynSign:+e.target.value})}><option value={1}>正向 (+1)</option><option value={-1}>反向 (−1)</option></select></label>
          </div>
          {changed&&<div className="mw-row">
            <button className="studio-btn p-2" disabled={busy} onClick={()=>editSensor(undefined)}>采用读值 {params?.dynDecimals} 位 / {params?.dynSign}</button>
            <button className="studio-btn p-2" disabled={busy} onClick={async()=>{if(await commit(sensor)){editSensor(undefined);setZeroed(undefined)}}}>应用表头设置到台架</button>
          </div>}
          <div className="mw-row hairline-t pt-3"><h3>自动扫点</h3><button disabled={busy} onClick={data.reset}>{preset?'恢复方案设置':'恢复默认设置'}</button></div>
          <div className="mw-fields">
            {field('maxTorqueNm','扫点扭矩上限 N·m')}{field('maxMv','电压上限 mV',500)}{field('stepMv','最大步长 mV',100)}
            <label className="self-end pb-2"><input type="checkbox" checked={f.bidirectional} onChange={e=>setFields({...f,bidirectional:e.target.checked})}/> 正反转扫点</label>
          </div>
          <AdvancedFields fields={scanFields} values={scanOptions} change={patch=>setScanOptions({...scanOptions,...patch})}/>
          {params&&f.currentA>params.motorLimitMa/1000&&<div className="mw-advice">
            超出台架安全上限 {params.motorLimitMa/1000} A。
            <button disabled={busy} className="underline" onClick={()=>commit({motorLimitMa:Math.round(f.currentA*1000)})}>临时提高至 {f.currentA} A</button>
          </div>}
          <div className="mw-row"><button className="studio-btn px-3 py-2" disabled={!ready} onClick={scan}>开始自动扫点标定</button>
            {state.calibrating&&<progress value={state.calProgress} max={1}/>}</div>
          {state.calMessage&&(state.calibrating||!state.scanId)&&<p role="status">{state.calMessage}</p>}
        </div>
      </details>
    </section>
    <section className="mw-panel self-start">
      <div className="mw-row"><label>保存来源　<select className="studio-input p-1.5" value={source} disabled={busy} onChange={e=>choose(e.target.value as CurveSource)}>
        <option value="scan" disabled={!state.scanId}>{sources.scan}</option>
        <option value="local" disabled={!preset}>{sources.local}</option>
        <option value="board" disabled={!params?.feedforward.length}>{sources.board}</option>
        <option value="empty">{sources.empty}</option>
      </select></label>
        {state.connected&&<button disabled={busy||session.loading} onClick={session.refreshBoard}>刷新读取</button>}
      </div>
      <BrakeCurve state={state} data={data} dark={dark}/>
    </section>
  </div>;
}
