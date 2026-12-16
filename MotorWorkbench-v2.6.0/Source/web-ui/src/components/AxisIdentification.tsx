import {useEffect,useState} from 'react';
import type {Session} from './session';
import type {AppState} from '../types';
import {req} from '../api';
import {workspace} from '../utils/workspace';
import {num} from '../utils/engineering';

export type AxisKind='motor'|'dynamic';
type RecordSet={kt?:number;stiffness?:number;clearanceDeg?:number;t50?:number;frictionNm?:number;at:string;
  plus?:{r2:number};minus?:{r2:number};rows:{requested:number;amps:number;nm:number;angle?:number}[]};
type Slot={candidate?:RecordSet;selected?:RecordSet};
type Evidence={motor:Slot;dynamicResult:Slot;simulated:boolean};
const axis=(body:object)=>req<{fixtureKey:string;records:Evidence}>('/api/axis',{method:'POST',body:JSON.stringify(body)});
function SweepForm({state,disabled,fixture,kind,run}:{state:AppState;disabled:boolean;fixture:string;kind:string;run:(v:object)=>Promise<void>}){
  const key='sweep:'+kind+fixture+state.transport;
  const [fields,setFields]=useState(()=>workspace.get<Record<string,string>>(key,{maxA:'',volts:'',slew:'',slip:'',trip:''}));
  const [confirm,setConfirm]=useState(false);
  useEffect(()=>{setConfirm(false)},[state.connectionId,disabled]);
  const names:Record<string,string>={maxA:'最大相电流 A',volts:'抱闸电压 V',slew:'电流斜率 A/s',slip:'滑移中止 rpm',trip:'过矩中止 N·m'};
  return <form onSubmit={e=>{
    e.preventDefault();
    if(!confirm){setConfirm(true);return}
    setConfirm(false);
    void run(Object.fromEntries(Object.entries(fields).map(([k,v])=>[k,Number(v)])));
  }}>
    <div className="mw-fields">{Object.entries(names).map(([k,n])=><label key={k}>{n}
      <input aria-label={n} className="studio-input" value={fields[k]} type="number" step="any" required onChange={e=>{
        const next={...fields,[k]:e.target.value};setConfirm(false);setFields(next);workspace.set(key,next)
      }}/></label>)}</div>
    <details><summary>查看阶梯时序与中止条件</summary><p>均须为正。抱闸到位 0.3 s 后按 0 → ⅓ → ⅔ → 全幅 → 0 依次正反扫流，每档保持 0.8 s，末 0.3 s 取均值。触及滑移、过矩或反馈无效即停止。t50 含给定斜坡。</p></details>
    {confirm&&<p className="text-amber-600">将向 {state.port} 输出双向电流 ±{fields.maxA} A 和 {fields.volts} V，请核对装夹与制动能力。</p>}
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
      <p>{motor?'核对抱闸能力，依次测量正反向电流与扭矩。':'记录整链刚度、空程和响应时间。无输出端角度时无法分离工装柔度。'}</p>
      <SweepForm key={kind+key+state.transport} state={state} disabled={busy||!params||!state.connected} fixture={key} kind={kind}
        run={settings=>run(async()=>{
          await req('/api/calibrate/verify',{method:'POST',body:JSON.stringify({...settings,connectionId:state.connectionId,bootId:state.bootId,identify:kind,fixtureKey:key})});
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
      </>:<p>暂无候选记录。完成辨识后，可在这里核对并采用结果。</p>}
    </section>
  </div>;
}
