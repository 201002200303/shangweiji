import React, {useEffect, useState} from 'react';
import {AppState} from '../types';
import {req} from '../api';

type Definition = {
  id:string; name:string; description:string; version:string; digest:string; operation:string;
  parameters:[string,string,string,number|string][]; stages:string[];
};
type Review = {allowed:boolean; errors:string[]; details:string[]};
const post = <T,>(path:string,body:unknown) => req<T>('/api/experiments/'+path,{method:'POST',body:JSON.stringify(body)});
const button='studio-btn px-3 py-1.5 rounded-md disabled:opacity-40';
const panel={background:'var(--surface)',border:'1px solid var(--hairline, #8884)',borderRadius:10,padding:18};

export function ExperimentLibrary({state,stop}:{state:AppState;stop:()=>void}) {
  const [list,setList]=useState<Definition[]>([]);
  const [folder,setFolder]=useState('');
  const [pkg,setPkg]=useState<Definition>();
  const [values,setValues]=useState<Record<string,string>>({});
  const [simulate,setSimulate]=useState(true);
  const [checkOnly,setCheck]=useState(true);
  const [confirmed,setConfirmed]=useState(false);
  const [review,setReview]=useState<Review>();
  const [error,setError]=useState('');
  const [busy,setBusy]=useState(false);
  const [history,setHistory]=useState<{folder:string;html:string}>();
  const active=state.running||state.debugging||state.calibrating;
  const invalidate=()=>{setReview(undefined);setConfirmed(false);setError('');};
  const choose=(d:Definition)=>{
    setPkg(d);setValues(Object.fromEntries(d.parameters.map(([key,,,v])=>[key,String(v)])));
    setCheck(d.operation==='signed-triangle');setSimulate(true);invalidate();
  };
  const load=()=>req<{packages:Definition[];folder:string}>('/api/experiments').then(r=>{
    setList(r.packages);setFolder(r.folder);if(r.packages.length) choose(r.packages[0]);
  }).catch(e=>setError(e.message));
  useEffect(()=>{void load();},[]);
  useEffect(()=>{invalidate();},[state.connectionId,state.bootId]);
  const payload={id:pkg?.id,digest:pkg?.digest,values,simulate,checkOnly,connectionId:state.connectionId,engineerConfirmed:confirmed};
  async function perform(action:()=>Promise<void>){
    setBusy(true);setError('');
    try{await action();}catch(e){setError(String(e));}finally{setBusy(false);}
  }
  const check=()=>perform(async()=>{invalidate();setReview((await post<{review:Review}>('review',payload)).review);});
  const start=()=>perform(async()=>{await post('start',payload);invalidate();});
  const stiffness=pkg?.operation==='signed-triangle';
  return <div className="h-full overflow-y-auto text-sm" style={{userSelect:'text'}}>
    <div className="mx-auto max-w-6xl p-5 space-y-4">
      <div className="flex items-center gap-3 flex-wrap">
        <h2 className="text-lg font-semibold">标准试验库</h2>
        <select aria-label="试验包" className="studio-input p-2" disabled={busy||active} value={pkg?.id||''}
          onChange={e=>choose(list.find(d=>d.id===e.target.value)!)}>
          {list.map(d=><option key={d.id} value={d.id}>{d.name} · v{d.version}</option>)}
        </select>
        <button className={button} disabled={busy||active} onClick={load} title={folder}>重新加载试验包</button>
        {state.running&&<button className="bg-red-700 text-white rounded px-4 py-2" onClick={stop}>停止当前试验</button>}
      </div>
      {error&&<p role="alert" className="whitespace-pre-wrap border-l-4 border-orange-500 pl-3">{error}</p>}
      {pkg&&<div className="grid gap-4 lg:grid-cols-[1.3fr_1fr] items-start">
        <section style={panel}>
          <h3 className="font-semibold mb-2">{pkg.name}</h3>
          <p>{pkg.description}</p>
          <p className="my-3 text-xs" style={{color:'var(--muted)'}}>{pkg.stages.join(' → ')}</p>
          <fieldset disabled={active||busy} className="grid grid-cols-2 gap-3">
            {pkg.parameters.map(([key,label,unit,v])=><label key={key} className="text-xs">
              {label} <span style={{color:'var(--muted)'}}>{unit}</span>
              <input className="studio-input block mt-1 w-full px-2 py-1.5" value={values[key]??''}
                inputMode={typeof v==='number'?'decimal':'text'} onChange={e=>{invalidate();setValues({...values,[key]:e.target.value});}}/>
            </label>)}
          </fieldset>
        </section>
        <div className="space-y-4">
          <section style={panel} className="space-y-3">
            <h3 className="font-semibold">运行与限制</h3>
            <fieldset disabled={active||busy} className="space-y-3">
              <select aria-label="运行设备" className="studio-input p-2 w-full" value={simulate?'demo':'board'}
                onChange={e=>{invalidate();setSimulate(e.target.value==='demo');}}>
                <option value="demo">离线演练 · 不向实机发送指令</option>
                <option value="board">实机 · {state.connected?state.port:'尚未连接'}</option>
              </select>
              {stiffness&&<select aria-label="试验阶段" className="studio-input p-2 w-full" value={checkOnly?'check':'full'}
                onChange={e=>{invalidate();setCheck(e.target.value==='check');}}>
                <option value="check">低载预检 · 单圈</option><option value="full">完整试验 · 预加载与正式记录</option>
              </select>}
              <button className={button} onClick={check}>核对参数与限制</button>
              {review&&<div className="space-y-2 text-xs">
                {review.errors.map((s,i)=><p className="border-l-4 border-orange-500 pl-2" key={i}>{s}</p>)}
                {review.details.map((s,i)=><p key={i}>{s}</p>)}
              </div>}
              {!simulate&&<label className="block"><input type="checkbox" checked={confirmed} onChange={e=>setConfirmed(e.target.checked)}/> 我已核对当前样品、通道方向、工程限值、工装及停止条件。正式加载前已确认低载结果。当前版本的新增实机流程仍待台架验证。</label>}
              <button className="rounded-md bg-teal-700 text-white px-4 py-2 disabled:opacity-40"
                disabled={!review?.allowed||(!simulate&&!confirmed)} onClick={start}>{simulate?'启动演练':'启动实机试验'}</button>
            </fieldset>
          </section>
          <section style={panel} className="space-y-2 break-all">
            <h3 className="font-semibold">最近一次运行</h3>
            <p>{state.status}</p>
            {state.running&&<p>{state.runElapsedS.toFixed(1)} / {state.runTotalS.toFixed(1)} s · 实测 {state.latest?.torque??'—'} N·m</p>}
            <p>{state.analysisStatus}</p><p className="text-xs">{state.archivePath}</p>
            {state.hasReport&&<a className="underline" href="/api/experiments/report" download>保存最近一次运行报告</a>}
          </section>
          {stiffness&&<section style={panel} className="space-y-2">
            <h3 className="font-semibold">历史 CSV 复算</h3>
            <p className="text-xs">使用左侧正式峰值和周期。按实测扭矩加载区间拟合，保留原始文件。5% 是重复性研发建议值。</p>
            <input type="file" accept=".csv" disabled={busy} onChange={e=>{
              const file=e.target.files?.[0];e.target.value='';if(!file)return;
              void perform(async()=>{setHistory(undefined);setHistory(await post('analyze',{name:file.name,csv:await file.text(),peak:values.peak,period:values.period}));});
            }}/>
          </section>}
        </div>
      </div>}
      {history&&<section style={panel}><p>复算结果 · {history.folder}</p>
        <iframe title="历史复算报告" sandbox="" className="w-full h-[650px] bg-white" srcDoc={history.html}/>
      </section>}
      <p className="text-xs break-all">本地试验包目录 · {folder} · 每个子目录放一份 manifest.json，加载时只解析已支持的声明。</p>
    </div>
  </div>;
}
