import {useEffect,useState} from 'react';
import type {Session} from './session';
import type {AppState,AxisRequest,SampleWindow,Out1Options} from '../types';
import {api,req} from '../api';
import {AdvancedFields,axisFields} from './AdvancedFields';
import {workspace} from '../utils/workspace';
import {num} from '../utils/engineering';

export type AxisKind='motor'|'dynamic';
type RecordSet={kt?:number;stiffness?:number;clearanceDeg?:number;t50?:number;frictionNm?:number;at:string;
  plus?:{r2:number};minus?:{r2:number};rows:{requested:number;amps:number;nm:number;angle?:number}[]};
type Slot={candidate?:RecordSet;selected?:RecordSet};
type Evidence={motor:Slot;dynamicResult:Slot;simulated:boolean};
const axis=(body:object)=>req<{fixtureKey:string;records:Evidence}>('/api/axis',{method:'POST',body:JSON.stringify(body)});
type SweepSettings=Pick<AxisRequest,'maxA'|'volts'|'slew'> & SampleWindow & Out1Options;
function SweepForm({state,disabled,fixture,kind,run}:{
  state:AppState;disabled:boolean;fixture:string;kind:AxisKind;run:(v:SweepSettings)=>Promise<void>
}){
  const key='sweep:'+kind+fixture+state.transport;
  const [fields,setFields]=useState(()=>{
    const {maxA='',volts='',slew=''}=workspace.get<Record<string,string>>(key,{});
    return {maxA,volts,slew};
  });
  const [options,setOptions]=useState(()=>workspace.get<SampleWindow & Out1Options>(key+':options',{}));
  const [confirm,setConfirm]=useState(false);
  useEffect(()=>{setConfirm(false)},[state.connectionId,state.bootId,disabled]);
  const names={maxA:'最大相电流 A',volts:'抱闸电压 V',slew:'电流斜率 A/s'};
  return <form onSubmit={e=>{
    e.preventDefault();
    if(!confirm){setConfirm(true);return}
    setConfirm(false);
    void run({...options,maxA:+fields.maxA,volts:+fields.volts,slew:+fields.slew});
  }}>
    <div className="mw-fields">{(Object.keys(names) as (keyof typeof names)[]).map(k=><label key={k}>{names[k]}
      <input aria-label={names[k]} className="studio-input" value={fields[k]} type="number" step="any" required onChange={e=>{
        const next={...fields,[k]:e.target.value};setConfirm(false);setFields(next);workspace.set(key,next)
      }}/></label>)}</div>
    <AdvancedFields fields={axisFields} values={options} change={patch=>{
      const next={...options,...patch};
      setConfirm(false);setOptions(next);workspace.set(key+':options',next);
    }}/>
    {confirm&&<p className="text-amber-600">{state.port} · ±{fields.maxA} A · 抱闸 {fields.volts} V，请确认装夹。</p>}
    <button className="studio-btn py-2 px-3" disabled={disabled}>{confirm?'确认并开始双向扫流':'核对辨识参数'}</button>
    {confirm&&<button type="button" className="studio-btn px-3 py-2" onClick={()=>setConfirm(false)}>取消</button>}
  </form>
}

export function useEvidence(key:string,state:AppState,notify:Session['notify']) {
  const [evidence,update]=useState<Evidence>();
  useEffect(()=>{
    let live=true;
    update(undefined);
    if(!state.calibrating)axis({}).then(r=>{if(live&&r.fixtureKey===key)update(r.records)})
      .catch(e=>{if(live)notify(e.message,true)});
    return ()=>{live=false};
  },[key,state.connectionId,state.calibrating,notify]);
  return {evidence,update};
}

export function AxisIdentification({session,kind,records,run}:{
  session:Session;kind:AxisKind;records:ReturnType<typeof useEvidence>;
  run:(action:()=>Promise<void>)=>Promise<void>;
}) {
  const {state,params,notify,busy,refresh}=session;
  const {evidence,update}=records;
  const key=session.bench!.fixtureKey;
  const motor=kind==='motor';
  const slot=motor?evidence?.motor:evidence?.dynamicResult;
  const selected=slot?.selected, result=slot?.candidate;
  const adopt=(clear=false)=>run(async()=>{
    const r=await axis({fixtureKey:key,kind,select:true,at:result?.at,clear,simulation:evidence?.simulated});
    update(r.records);
    await refresh();
    notify(clear?'已解除选用':r.records.simulated?'虚拟结果已单独保存，不用于实机':'已采用当前装夹辨识结果');
  });
  return <div className="setup-columns">
    <section className="mw-panel">
      <div className="mw-row"><h2>双向阶梯辨识</h2><span className="mw-tag">{evidence?.simulated?'虚拟记录':'当前装夹'}</span></div>
      <SweepForm key={kind+key+state.transport} state={state} disabled={busy||!params||!state.connected} fixture={key} kind={kind}
        run={settings=>run(async()=>{
          await api.identifyAxis({...settings,connectionId:state.connectionId,bootId:state.bootId,identify:kind,fixtureKey:key});
          const r=await axis({});
          if(r.fixtureKey===key)update(r.records);
          notify('本次记录已保存，请核对后选择是否采用');
        })}/>
    </section>
    <section className="mw-panel">
      <h2>{motor?'电机与传动 Kt':'动态响应'} · 辨识结果</h2>
      {selected&&<div className="mw-row"><p>已采用 {motor?num(selected.kt)+' N·m/A':num(selected.stiffness)+' N·m/°'} · {selected.at}</p>
        <button className="studio-btn p-2" disabled={busy} onClick={()=>adopt(true)}>解除选用</button></div>}
      {result?<><b>{motor?'Kt '+num(result.kt)+' N·m/A · 摩擦等效 '+num(result.frictionNm)+' N·m':
        '整链 '+num(result.stiffness)+' N·m/° · 空程 '+num(result.clearanceDeg)+'° · t50 '+num(result.t50)+' s'}</b>
        <p>{result.at}</p>
        {(motor?result.kt:result.stiffness)?<button disabled={busy||result.at===selected?.at} className="studio-btn p-2" onClick={()=>adopt()}>采用此结果</button>:<p>双向有效点或响应跨度不足。</p>}
        <details><summary>查看原始点表与拟合详情</summary>
          <p>正 / 反 R²　{num(result.plus?.r2)} / {num(result.minus?.r2)}</p>
          <table><thead><tr><th>请求 A</th><th>实测 A</th><th>扭矩 N·m</th><th>角度 °</th></tr></thead>
            <tbody>{result.rows.map((r,i)=><tr key={i}><td>{num(r.requested)}</td><td>{num(r.amps)}</td><td>{num(r.nm)}</td><td>{num(r.angle)}</td></tr>)}</tbody>
          </table>
        </details>
      </>:<p>暂无辨识结果</p>}
    </section>
  </div>;
}
