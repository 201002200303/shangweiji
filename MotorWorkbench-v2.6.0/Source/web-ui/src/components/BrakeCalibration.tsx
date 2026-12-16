import {useState} from 'react';
import {api} from '../api';
import type {CurveSource} from '../types';
import {ffKey} from '../utils/bench';
import {num} from '../utils/engineering';
import type {Session} from './session';
import type {CalibrationDraft} from './useCalibrationDraft';
import {NumericInput} from './NumericInput';
import {AdvancedFields,scanFields,verificationFields} from './AdvancedFields';
import {BrakeCurve} from './BrakeCurve';

export const sources={scan:'本次扫描',local:'本机方案',board:'板卡运行表',empty:'暂不标定'};
type Props={session:Session;data:CalibrationDraft;dark:boolean;run:(action:()=>Promise<void>)=>void};

export function BrakeCalibration({session,data,dark,run}:Props) {
  const {state,params,busy,commit,notify,preset}=session;
  const {fields:f,setFields,scanOptions,setScanOptions,test,setTest,sensor,editSensor,changed,curve,source,choose}=data;
  const [zeroed,setZeroed]=useState<string>();
  const board={...sensor,connectionId:state.connectionId,bootId:state.bootId};
  const ready=params&&state.connected&&!changed&&!busy;
  const mismatch=!!params&&ffKey(curve)!==ffKey(params.feedforward);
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
    notify(verify.passed?'板卡运行表验证通过':verify.status||'验证未通过',!verify.passed);
  });
  return <div className="setup-columns">
    <section className="mw-panel">
      <div className="mw-row">
        <h2>空载调零</h2><b>{num(state.latest?.torque)} N·m</b>
        <button className="studio-btn p-2" disabled={!ready} onClick={zero}>传感器归零</button>
      </div>
      <p>制动器断励磁，联轴器静止。{zeroed===JSON.stringify(board)&&'已归零。'}</p>
      <div className="mw-row">
        <label>表头小数位 <select className="studio-input p-1" disabled={busy} value={sensor.dynDecimals}
          onChange={e=>editSensor({...sensor,dynDecimals:+e.target.value})}>
          {[0,1,2,3,4,5,6].map(n=><option key={n}>{n}</option>)}</select></label>
        <label>方向 <select className="studio-input p-1" disabled={busy} value={sensor.dynSign}
          onChange={e=>editSensor({...sensor,dynSign:+e.target.value})}><option value={1}>正向 (+1)</option><option value={-1}>反向 (−1)</option></select></label>
      </div>
      {changed&&<div className="mw-row">
        <button className="studio-btn p-2" disabled={busy} onClick={()=>editSensor(undefined)}>采用读值 {params?.dynDecimals} 位 / {params?.dynSign}</button>
        <button className="studio-btn p-2" disabled={busy} onClick={async()=>{if(await commit(sensor)){editSensor(undefined);setZeroed(undefined)}}}>应用表头设置至 RAM</button>
      </div>}
      <div className="mw-row hairline-t pt-3"><h2>自动扫点</h2><button disabled={busy} onClick={data.reset}>{preset?'恢复方案设置':'恢复默认设置'}</button></div>
      <div className="mw-fields">
        {field('maxTorqueNm','扭矩上限 N·m')}{field('currentA','相电流上限 A')}{field('speedRpm','转速 rpm',1)}
        {field('maxMv','电压上限 mV',500)}{field('stepMv','最大步长 mV',100)}
        <label className="self-end pb-2"><input type="checkbox" checked={f.bidirectional} onChange={e=>setFields({...f,bidirectional:e.target.checked})}/> 正反转扫点</label>
      </div>
      <AdvancedFields fields={scanFields} values={scanOptions} change={patch=>setScanOptions({...scanOptions,...patch})}/>
      {params&&f.currentA>params.motorLimitMa/1000&&<div className="mw-advice">
        超出板卡上限 {params.motorLimitMa/1000} A。
        <button disabled={busy} className="underline" onClick={()=>commit({motorLimitMa:Math.round(f.currentA*1000)})}>临时提高至 {f.currentA} A</button>
      </div>}
      <div className="mw-row"><button className="studio-btn p-2" disabled={!ready} onClick={scan}>自动扫点标定</button>
        {state.calibrating&&<progress value={state.calProgress} max={1}/>}</div>
      {state.calMessage&&(state.calibrating||!state.scanId)&&<p role="status">{state.calMessage}</p>}
      <div className="mw-row hairline-t pt-3"><h2>稳态验证</h2>
        <label><input type="checkbox" checked={test.threeLoads} onChange={e=>setTest({...test,threeLoads:e.target.checked})}/> 低、中、高三档</label>
      </div>
      <div className="mw-fields">
        {field('verifyTargetNm',test.threeLoads?'高载 N·m':'目标 N·m')}
        {test.threeLoads&&(['lowNm','middleNm'] as const).map((k,i)=><label key={k}>{['低载 N·m','中载 N·m'][i]}
          <NumericInput className="studio-input" value={test[k]} step={.1} onChange={n=>setTest({...test,[k]:n})}/></label>)}
      </div>
      <AdvancedFields fields={verificationFields} values={test} change={patch=>setTest({...test,...patch})}/>
      {mismatch&&<p>板卡运行表与所选曲线不一致。</p>}
      <div className="mw-row">
        <button className="studio-btn p-2" disabled={!ready} onClick={verify}>稳态验证</button>
        {source==='scan'&&mismatch&&!!curve?.length&&<button disabled={!ready} className="studio-btn p-2"
          onClick={()=>commit({feedforward:curve})}>临时载入扫点结果供验证</button>}
        {source==='local'&&mismatch&&<p>请在顶栏方案中同步。</p>}
      </div>
    </section>
    <section className="mw-panel self-start">
      <div className="mw-row"><label>保存来源　<select className="studio-input p-1.5" value={source} disabled={busy} onChange={e=>choose(e.target.value as CurveSource)}>
        <option value="scan" disabled={!state.scanId}>{sources.scan}</option>
        <option value="local" disabled={!preset}>{sources.local}</option>
        <option value="board" disabled={!params?.feedforward.length}>{sources.board}</option>
        <option value="empty">{sources.empty}</option>
      </select></label>
        {state.connected&&<button disabled={busy||session.loading} onClick={session.refreshBoard}>刷新板卡读值</button>}
      </div>
      <BrakeCurve state={state} data={data} dark={dark}/>
    </section>
  </div>;
}
