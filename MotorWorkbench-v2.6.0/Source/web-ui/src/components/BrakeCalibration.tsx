import {useState} from 'react';
import {api} from '../api';
import type {FeedforwardPt} from '../types';
import {ffKey} from '../utils/bench';
import {num} from '../utils/engineering';
import type {BrakeChoice} from '../utils/setupDraft';
import type {Bench} from './Bench';
import type {Session} from './session';
import type {CalibrationDraft} from './useCalibrationDraft';
import {NumericInput} from './NumericInput';
import {AdvancedFields,scanFields,verificationFields} from './AdvancedFields';
import {BrakeCurve} from './BrakeCurve';

export const sources={scan:'本次扫点曲线',local:'本机方案曲线',board:'台架当前曲线',empty:'不绑定曲线（仅开环）'};

type Props={
  session:Session;
  bench:Bench;
  data:CalibrationDraft;
  dark:boolean;
  run:(action:()=>Promise<void>)=>void;
  brakeCurve:FeedforwardPt[];
  brakeCurveSourceLabel:string;
  isFreshScan:boolean;
  needNewBrake?:boolean;
  brakeChoice?:BrakeChoice;
  isUnknownProduct?:boolean;
};

export function BrakeCalibration({
  session,bench,data,dark,run,brakeCurve,brakeCurveSourceLabel,isFreshScan,needNewBrake,brakeChoice,isUnknownProduct
}:Props) {
  const {state,params,busy,commit,notify,preset}=session;
  const {fields:f,setFields,scanOptions,setScanOptions,test,setTest,sensor,editSensor,changed,choose}=data;
  const [zeroed,setZeroed]=useState<string>();
  const board={...sensor,connectionId:state.connectionId,bootId:state.bootId};
  const ready=params&&state.connected&&!changed&&!busy;
  const hasCurve=brakeCurve.length>0;
  const boardHasCurve=!!params?.feedforward.length;
  const mismatch=!!params&&hasCurve&&ffKey(brakeCurve)!==ffKey(params.feedforward);

  const m=bench.jointModule;
  const t=bench.transmission;
  const suggestedRated=typeof bench.suggested?.rated==='number' && Number.isFinite(bench.suggested.rated) ? bench.suggested.rated : null;
  const ratedOutput=t.mode==='series_gearbox' ? suggestedRated : (m.catalog?.rotationNm ?? m.ratedTorqueNm);
  const scanKt=data.fit?.ktNmPerA && !data.fit.virtual ? data.fit.ktNmPerA : null;
  const kt=t.effectiveKt ?? scanKt ?? (t.mode==='direct' ? (m.measuredKtNmPerA ?? m.ktNmPerA) : null);
  const recTorque=ratedOutput ? Math.max(1, Math.round(ratedOutput * 0.6 * 10) / 10) : 5;
  const recCurrent=kt && kt > 0 ? Math.max(2, Math.min(Math.round((recTorque / kt) * 1.5 * 10) / 10, (params?.motorLimitMa ?? 30000) / 1000)) : (m.ratedCurrentA ?? 10);
  const recSpeed=20;
  const curveMaxNm=hasCurve ? Math.max(...brakeCurve.map(p=>p.torqueMnm/1000)) : 0;
  const canVerify=!!ready && boardHasCurve && !!kt && !mismatch;

  const applyRecommended=()=>{
    setFields({...f, verifyTargetNm: recTorque, maxTorqueNm: Math.max(recTorque, ratedOutput ?? recTorque), currentA: recCurrent, speedRpm: recSpeed});
    notify(`已填入推荐参数：${recTorque} N·m · ${recCurrent} A · ${recSpeed} rpm`);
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
    notify(verify.passed?`稳态抽检通过 · ${summary}`:`抽检未通过 · ${verify.status}（${summary}）`,!verify.passed);
  });

  const scanSection = (
    <div className="space-y-3 pt-2">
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
      <div className="mw-row hairline-t pt-3">
        <h3>自动扫点</h3>
        <div className="flex items-center gap-2">
          <button type="button" className="text-xs underline" disabled={busy||!kt} onClick={applyRecommended}>填入推荐值</button>
          <button type="button" className="text-xs underline" disabled={busy} onClick={data.reset}>{preset?'恢复方案设置':'恢复默认'}</button>
        </div>
      </div>
      <div className="mw-fields">
        {field('maxTorqueNm','扫点扭矩上限 N·m')}{field('currentA','扫点限流 A')}{field('speedRpm','扫点转速 rpm',1)}
        {field('maxMv','电压上限 mV',500)}{field('stepMv','最大步长 mV',100)}
        <label className="self-end pb-2"><input type="checkbox" checked={f.bidirectional} onChange={e=>setFields({...f,bidirectional:e.target.checked})}/> 正反转扫点</label>
      </div>
      <AdvancedFields fields={scanFields} values={scanOptions} change={patch=>setScanOptions({...scanOptions,...patch})}/>
      {params&&f.currentA>params.motorLimitMa/1000&&<div className="mw-advice">
        超出台架安全上限 {params.motorLimitMa/1000} A。
        <button disabled={busy} className="underline" onClick={()=>commit({motorLimitMa:Math.round(f.currentA*1000)})}>临时提高至 {f.currentA} A</button>
      </div>}
      <div className="mw-row">
        <button className="studio-btn-primary px-4 py-2" disabled={!ready} onClick={scan}>开始自动扫点标定</button>
        {state.calibrating&&<progress value={state.calProgress} max={1}/>}
      </div>
      {state.calMessage&&(state.calibrating||!state.scanId)&&<p role="status">{state.calMessage}</p>}
    </div>
  );

  const verifySection = (
    <div className="space-y-2.5 pt-2">
      <div className="mw-row">
        <button type="button" className="text-xs underline" disabled={busy||!kt} onClick={applyRecommended}>填入推荐抽检值（{recTorque} N·m）</button>
        <label className="text-xs"><input type="checkbox" checked={test.threeLoads} onChange={e=>setTest({...test,threeLoads:e.target.checked})}/> 低、中、高三档</label>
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
      <p className="text-xs" style={{color:'var(--muted)'}}>
        {!state.connected
          ? '未连接台架，连接后可抽检。'
          : !hasCurve
            ? '当前制动器尚无曲线，请先扫点标定。'
            : mismatch
              ? '当前制动器库曲线尚未同步至台架 RAM，请先点下方按钮同步。'
              : !kt
                ? '未知新产品请先在「② 电机与传动 Kt」测出 Kt 后再抽检。'
                : `抽检依据：当前装夹（Kt ${num(kt,2)} N·m/A）+ ${brakeCurveSourceLabel}（${brakeCurve.length} 点 · 0–${num(curveMaxNm,1)} N·m）`}
      </p>
      <div className="mw-row">
        {mismatch&&<button disabled={!ready} className="studio-btn-primary px-3 py-2"
          onClick={()=>commit({feedforward:brakeCurve})}>同步制动器曲线至台架 RAM</button>}
        <button className="studio-btn px-4 py-2" disabled={!canVerify} onClick={verify}>开始稳态抽检</button>
      </div>
    </div>
  );

  return <div className="setup-columns">
    <section className="mw-panel">
      {brakeChoice==='none' ? (
        <div className="rounded-lg p-3 text-xs hairline" style={{background:'var(--elevated)'}}>
          已选择「无制动器（仅开环控制）」，无需标定制动器。{isUnknownProduct && !kt ? '如需标定电机 Kt，请切换上方「② 电机与传动 Kt」。' : '可直接点右下角保存方案。'}
        </div>
      ) : needNewBrake || !hasCurve ? (
        <>
          <h2>标定新磁粉制动器：{bench.context.brakeName || '新制动器'}</h2>
          {scanSection}
          {hasCurve && <details className="hairline-t pt-3">
            <summary className="cursor-pointer font-semibold text-sm">可选：扫点后稳态抽检验证</summary>
            {verifySection}
          </details>}
        </>
      ) : (
        <>
          <div className="rounded-lg p-3 text-xs hairline space-y-2" style={{background:'var(--elevated)'}}>
            <div className="mw-row">
              <strong className="ready-text">✓ 已绑定：{bench.context.brakeName || '默认制动器'}</strong>
              <span className="tabular">{brakeCurve.length} 点 · 0–{num(curveMaxNm,1)} N·m</span>
            </div>
            {mismatch && <div className="mw-row pt-1">
              <span className="text-amber-500">该制动器曲线与台架当前 RAM 不一致</span>
              <button disabled={!ready} className="studio-btn-primary px-3 py-1 text-xs"
                onClick={()=>commit({feedforward:brakeCurve})}>同步到台架 RAM</button>
            </div>}
          </div>
          <details className="hairline-t pt-3">
            <summary className="cursor-pointer font-semibold text-sm">可选：上机稳态抽检验证</summary>
            {verifySection}
          </details>
          <details className="hairline-t pt-3">
            <summary className="cursor-pointer font-semibold text-sm">重新标定该磁粉制动器（调零 + 自动扫点）</summary>
            {scanSection}
          </details>
        </>
      )}
    </section>
    <section className="mw-panel self-start">
      <div className="mw-row text-xs" style={{color:'var(--muted)'}}>
        <span>数据来源：<strong>{brakeCurveSourceLabel}</strong></span>
        {state.connected&&<button disabled={busy||session.loading} onClick={session.refreshBoard}>刷新台架</button>}
      </div>
      <BrakeCurve state={state} data={data} dark={dark} curveOverride={brakeCurve} isScan={isFreshScan}/>
    </section>
  </div>;
}
