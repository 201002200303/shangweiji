import React,{useEffect,useState} from 'react';
import type {Bench} from './Bench';
import type {AppState,BoardParams,BenchPreset} from '../types';
import {req} from '../api';
import {workspace} from '../utils/workspace';
import {num} from '../utils/engineering';

type Kind='brake'|'motor'|'dynamic';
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
    <p>均须为正。抱闸到位 0.3 s 后按 0 → ⅓ → ⅔ → 全幅 → 0 依次正反扫流，每档保持 0.8 s，末 0.3 s 取均值。触及滑移、过矩或反馈无效即停止。t50 含给定斜坡。</p>
    {confirm&&<p className="text-amber-600">将向 {state.port} 输出双向电流 ±{fields.maxA} A 和 {fields.volts} V，请核对装夹与制动能力。</p>}
    <button className="studio-btn-primary py-2 px-3" disabled={disabled}>{confirm?'确认并开始双向扫流':'核对辨识参数'}</button>
    {confirm&&<button type="button" className="studio-btn px-3 py-2" onClick={()=>setConfirm(false)}>取消</button>}
  </form>
}

type Props={
  bench?:Bench;state:AppState;params:BoardParams|null;preset?:BenchPreset;busy:boolean;
  tools:React.ReactNode;children:React.ReactNode;prepare:()=>void;skip:()=>void;
  refresh:()=>Promise<void>;notify:(msg:string,error?:boolean)=>void
};
export function MountWorkspace({bench:b,state,params,preset,busy,tools,children,prepare,skip,refresh,notify}:Props){
  const key=b?.fixtureKey||'', c=b?.context,t=b?.transmission;
  const [kind,open]=useState<Kind>(()=>workspace.get<Kind>('axisTab','brake'));
  const [evidence,update]=useState<Evidence>();
  const [pending,wait]=useState(false);
  useEffect(()=>{let live=true;update(undefined);axis({}).then(r=>{if(live&&r.fixtureKey===key)update(r.records)}).catch(e=>notify(e.message,true));return()=>{live=false}},[key,state.connectionId,notify,state.calibrating]);
  const card=kind==='dynamic'?evidence?.dynamicResult:evidence?.motor;
  const selected=card?.selected, result=card?.candidate;
  const disabled=pending||busy;
  const titles={brake:'制动器特性',motor:'电机与传动',dynamic:'动态响应'};
  const status=[params?params.feedforward.length+' 点 · RAM':'未读板卡',num(t?.effectiveKt)+' N·m/A · '+(t?.origin||'未测'),
    evidence?.dynamicResult.selected?'已选辨识记录':evidence?.dynamicResult.candidate?'有候选记录':'尚未辨识'];
  async function task(action:()=>Promise<void>){
    wait(true);try{await action()}catch(e:any){notify(e.message,true)}finally{wait(false)}
  }
  function adopt(clear=false){
    void task(async()=>{
      const r=await axis({fixtureKey:key,kind,select:true,at:result?.at,clear,simulation:evidence?.simulated});
      update(r.records);await refresh();notify(clear?'已解除选用':r.records.simulated?'虚拟结果已单独保存，不用于实机':'已选用本装夹辨识结果');
    });
  }
  return <div className="mw-mount">
    <div className="mw-benchbar">{tools}
      <button className="studio-btn px-3 py-1.5" disabled={disabled} onClick={skip}>未知工装 · 跳过选型</button>
      <button className="studio-btn-primary px-3 py-1.5 ml-auto" disabled={disabled||!b} onClick={prepare}>一键准备复测</button>
    </div>
    <div className="mw-mountgrid">
      <aside className="mw-chain">
        <div className="mw-row"><h2>物理装夹</h2><span className="mw-tag">{t?.mode==='direct'?'直连':'串联'}</span></div>
        <article><small>01　动力模组</small><h3>{b?.jointModule.model||'未指定'}</h3>
          <p>额定堵转　{num(b?.jointModule.ratedTorqueNm)} N·m</p><p>额定转动　{num(b?.jointModule.catalog?.rotationNm)} N·m</p></article>
        <article><small>02　传动</small><h3>{t?.mode==='direct'?'模组输出轴':t?.dut?.model||c?.gearboxName||'自定义减速箱'}</h3>
          <p>外部倍率　{num(t?.externalRatio)}　效率 {t?.mode==='direct'?'1':num(c?.efficiency)}</p></article>
        <article><small>03　传感与负载</small><h3>{c?.sensorName||'扭矩传感器'} · {c?.torqueSensorLocation==='before_dut'&&c.mode!=='direct'?'输入端':'输出端'}</h3>
          <p>量程　{num(c?.sensorRangeNm)} N·m</p><p>{c?.brakeName||'制动器'}　{num(c?.brakeRatedNm)} N·m</p></article>
        <div className="mw-note">传感器轴端 Kt<br/><b>{num(t?.effectiveKt)} N·m/A</b><p>{t?.origin} · 换算倍率 {num(t?.gain)}</p></div>
      </aside>
      <div className="mw-benchbody">
        <div className="mw-cards">{(['brake','motor','dynamic'] as Kind[]).map((v,i)=>
          <button key={v} aria-pressed={kind===v} onClick={()=>{open(v);workspace.set('axisTab',v)}}>
            <b>0{i+1}　{titles[v]}</b><span>{status[i]}</span></button>)}</div>
        {kind==='brake'?<div className="flex-1 min-h-0">{children}</div>:
          <div className="mw-axis"><section className="mw-panel">
          <div className="mw-row"><h2>{titles[kind]} · 双向阶梯辨识</h2><span className="mw-tag">{evidence?.simulated?'仿真隔离':'本机 · '+(preset?.name||'当前装夹')}</span></div>
          <p>{kind==='motor'?'分方向拟合实测相电流与外部扭矩。截距差的一半作为摩擦等效扭矩。':'拟合动力端角度与轴端扭矩，报告整链刚度、正反向截距差和响应时间。无输出端角度时无法分离工装柔度。'}</p>
          <SweepForm key={kind+key+state.transport} state={state} disabled={disabled||!params||!state.connected} fixture={key} kind={kind} run={settings=>task(async()=>{
            await req('/api/calibrate/verify',{method:'POST',body:JSON.stringify({...settings,connectionId:state.connectionId,bootId:state.bootId,identify:kind,fixtureKey:key})});
            update((await axis({})).records);notify('本次记录已保存，请核对后选择是否采用');
          })}/>
          <div className="mw-row"><h3>独立记录</h3>{selected&&<button className="studio-btn p-2" disabled={disabled} onClick={()=>adopt(true)}>解除选用</button>}</div>
          {selected&&<p>已选用　{selected.at}　{kind==='motor'?num(selected.kt)+' N·m/A':num(selected.stiffness)+' N·m/°'}</p>}
          {result?<><p>{result.at}　正 / 反 R²　{num(result.plus?.r2)} / {num(result.minus?.r2)}</p>
            <b>{kind==='motor'?'Kt '+num(result.kt)+' N·m/A · 摩擦等效 '+num(result.frictionNm)+' N·m':
              '整链 '+num(result.stiffness)+' N·m/° · 空程估计 '+num(result.clearanceDeg)+'° · t50 '+num(result.t50)+' s'}</b>
            <table><thead><tr><th>请求 A</th><th>实测 A</th><th>扭矩 N·m</th><th>角度 °</th></tr></thead>
              <tbody>{result.rows.map((r,i)=><tr key={i}><td>{num(r.requested)}</td><td>{num(r.amps)}</td><td>{num(r.nm)}</td><td>{num(r.angle)}</td></tr>)}</tbody></table>
            {(kind==='motor'?result.kt:result.stiffness)?<button disabled={disabled} className="studio-btn-primary p-2" onClick={()=>adopt()}>选用此记录</button>:<p>双向有效点或响应跨度不足，未生成可复用值。</p>}
          </>:<p>暂无候选结果。此项不会改变制动表。</p>}
          </section></div>}
      </div>
    </div>
  </div>
}
