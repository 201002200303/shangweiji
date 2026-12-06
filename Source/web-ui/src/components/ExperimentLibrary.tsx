import React, {useEffect, useState} from 'react';
import {AppState} from '../types';
import {req} from '../api';

type Section={title:string;keys:string[];summary:string;help?:string;save?:boolean;serial?:string};
type Definition = {
  previewText?:string;runText?:string;sections?:Section[];hasPrecheck:boolean;canReanalyze:boolean;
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
  const [previous,setPrevious]=useState<string[]>();
  const [review,setReview]=useState<Review>();
  const [error,setError]=useState('');
  const [busy,setBusy]=useState(false);
  const [history,setHistory]=useState<{folder:string;html:string}>();
  const [report,setReport]=useState<{path?:string;html:string}>();
  const [source,setSource]=useState('试验包示例');
  const [permit,setPermit]=useState('');
  const revoke=async()=>{await post('grant',{revoke:true});setPermit('');};
  const active=state.running||state.debugging||state.calibrating;
  const invalidate=()=>{
    if(permit) void revoke().catch(e=>setError('撤销失败，请核对连接 · '+e.message));
    setReview(undefined);setConfirmed(false);setError('');
  };
  const choose=(d:Definition)=>{
    setPkg(d);setValues(Object.fromEntries(d.parameters.map(([key,,,v])=>[key,String(v)])));
    setHistory(undefined);setSource('试验包示例');setCheck(d.hasPrecheck);setSimulate(true);invalidate();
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
  const start=()=>perform(async()=>{await post('start',payload);setPrevious(review?.details);invalidate();});
  const sections=pkg?.sections??[];
  const savedKeys=sections.filter(s=>s.save).flatMap(s=>s.keys);
  const setup=(save:boolean)=>perform(async()=>{
    const selected=Object.fromEntries(savedKeys.map(k=>[k,values[k]]));
    const data=await post<{values:Record<string,string>}>('setup',{digest:pkg!.digest,values:save?selected:undefined});
    if(!savedKeys.every(k=>typeof data.values[k]==='string'))throw Error('本机还没有保存这版试验包的台架设置。');
    invalidate();
    setValues({...values,...Object.fromEntries(savedKeys.map(k=>[k,data.values[k]]))});
    setSource(save?'已保存到本机':'已载入本机设置');
  });
  const summary=(s:string)=>s.replace(/\{(\w+)\}/g,(_,k)=>values[k]||'待填');
  const field=([key,label,unit,v]:Definition['parameters'][number])=>{
    const serial=sections.some(s=>s.serial===key);
    if(serial&&simulate)return null;
    return <label key={key} className="block text-sm min-w-0">{label}
      <span className="ml-1 text-xs opacity-70">{unit}</span>
      <input aria-label={label} data-param={key} list={serial?'encoder-ports':undefined} placeholder={serial?'选择或输入串口':typeof v==='string'?(simulate?'演练可留空':'请输入'):undefined}
        className="studio-input block mt-2 w-full px-3 py-2 text-base tabular-nums" value={values[key]??''}
        inputMode={typeof v==='number'?'decimal':'text'} onChange={e=>{
          invalidate();if(savedKeys.includes(key))setSource('已手动修改');
          setValues({...values,[key]:e.target.value});
        }}/>
    </label>;
  };
  return <div className="h-full overflow-y-auto text-sm" style={{userSelect:'text'}}>
    <div className="mx-auto max-w-6xl p-6 space-y-5">
      <div className="flex items-center gap-3 flex-wrap">
        <h2 className="text-lg font-semibold">试验库</h2>
        <select aria-label="试验包" className="studio-input p-2" disabled={busy||active} value={pkg?.id||''}
          onChange={e=>choose(list.find(d=>d.id===e.target.value)!)}>
          {list.map(d=><option key={d.id} value={d.id}>{d.name} · v{d.version}</option>)}
        </select>
        <button className={button} disabled={busy||active} onClick={load} title={folder}>重新加载试验包</button>
        {state.running&&<button className="bg-red-700 text-white rounded px-4 py-2" onClick={stop}>停止当前试验</button>}
      </div>
      {error&&<p role="alert" className="whitespace-pre-wrap border-l-4 border-orange-500 pl-3">{error}</p>}
      {pkg&&<div className="grid gap-4 lg:grid-cols-[1.3fr_1fr] items-start">
        <section key={pkg.digest} style={panel} className="space-y-5">
          <div><h3 className="text-lg font-semibold">{pkg.name}</h3>
            <p className="mt-1 leading-6 opacity-75">{pkg.description}</p></div>
          <fieldset disabled={active||busy} className="space-y-4">
            <div data-primary className="grid sm:grid-cols-3 gap-4">
              {pkg.parameters.filter(([k])=>!sections.some(s=>s.keys.includes(k))).map(field)}
            </div>
            <datalist id="encoder-ports">{state.ports.filter(p=>p!==state.port).map(p=><option key={p}>{p}</option>)}</datalist>
            {sections.map(s=><details key={s.title+(s.serial?String(simulate):"")} open={!!s.serial&&!simulate} className="border-t pt-3" style={{borderColor:'var(--hairline, #8884)'}}>
              <summary className="cursor-pointer leading-7"><strong className="inline-block min-w-[6em]">{s.title}</strong>
                <span className="text-[13px] opacity-80">{summary(s.summary)}</span>
                {s.serial&&!simulate&&<span className="ml-2 font-medium">{values[s.serial]||'请选择输出端编码器串口'}</span>}
              </summary>
              {s.help&&<p className="my-3 text-xs leading-5 opacity-80">{s.help}</p>}
              <div className="grid sm:grid-cols-2 gap-4 mt-3">{pkg.parameters.filter(([k])=>s.keys.includes(k)).map(field)}</div>
            </details>)}
            {savedKeys.length>0&&!simulate&&<div className="border-t pt-4 space-y-2" style={{borderColor:'var(--hairline, #8884)'}}>
              <p className="text-xs">台架设置 · {source}　仅保存接线、保护和整定值。载入后请核对。</p>
              <div className="flex flex-wrap gap-2">
                <button className={button} onClick={()=>setup(false)}>载入本机设置</button>
                <button className={button} title="切换实机模式后可保存接线、保护与整定值，不写板卡" onClick={()=>setup(true)}>保存台架设置</button>
                <button className={button} onClick={()=>{invalidate();setSource('试验包示例');setValues({...values,...Object.fromEntries(pkg.parameters.filter(([k])=>savedKeys.includes(k)).map(([k,,,v])=>[k,String(v)]))});}}>恢复示例</button>
              </div>
            </div>}
          </fieldset>
        </section>
        <div className="space-y-4">
          <section style={panel} className="space-y-3">
            <h3 className="font-semibold">运行与限制</h3>
            <fieldset disabled={active||busy} className="space-y-3">
              <select aria-label="运行设备" className="studio-input p-2 w-full" value={simulate?'demo':'board'}
                onChange={e=>{invalidate();setSimulate(e.target.value==='demo');}}>
                <option value="demo">离线演练 · 不向实机发送指令</option>
                <option value="board">台架设置与实机运行 · {state.connected?state.port:'尚未连接'}</option>
              </select>
              {pkg.hasPrecheck&&<select aria-label="试验阶段" className="studio-input p-2 w-full" value={checkOnly?'check':'full'}
                onChange={e=>{invalidate();setCheck(e.target.value==='check');}}>
                <option value="check">低载预检 · 单圈</option><option value="full">完整试验 · 预加载与正式记录</option>
              </select>}
              <p className="rounded-md border-l-4 border-teal-600 bg-teal-500/10 p-3 font-medium">{summary((checkOnly?pkg.previewText:pkg.runText)||pkg.name)}</p>
              <p className="text-xs">{simulate?'使用虚拟板和合成数据，不占用实机。':'请核对当前样品、台架设置和板卡读回。'}</p>
              <button className={button+' w-full py-2 font-medium'} onClick={check}>核对参数与限制</button>
              {review&&<div className="space-y-2 text-xs">
                {review.errors.map((s,i)=><p className="border-l-4 border-orange-500 pl-2" key={i}>{s}</p>)}
                <p className="font-medium">{review.allowed?"已核对，见下方生效值":"请处理以上问题后重新核对"}</p>
                {review.details.slice(0,2).map(line=><p key={line}>{line}</p>)}
                <details open={!simulate}><summary className="cursor-pointer">全部保护及控制条件</summary>{review.details.slice(2).map((s,i)=><p key={i} className="my-2">{s}</p>)}</details>
              </div>}
              {!simulate&&pkg.hasPrecheck&&<p className="text-xs">正式加载需同连接、同样品和同参数的低载预检通过，资格使用一次。更换实物请重新预检。</p>}
              {!simulate&&<label className="block"><input type="checkbox" checked={confirmed} onChange={e=>{setConfirmed(e.target.checked);if(!e.target.checked&&permit)void perform(revoke);}}/> 我已核对当前样品、通道方向、工程限值、工装及停止条件。正式加载前按本试验要求核对低载结果。当前版本的新增实机流程仍待台架验证。</label>}
              <button className="w-full rounded-md bg-teal-700 text-white px-4 py-2 disabled:opacity-40"
                disabled={!review?.allowed||(!simulate&&!confirmed)} onClick={start}>{simulate?'启动演练':'启动实机试验'}</button>
              {!simulate&&<button className={button} disabled={!review?.allowed||!confirmed}
                onClick={()=>perform(async()=>setPermit((await post<{token:string}>('grant',payload)).token))}>授权自动化执行本次计划一次</button>}
            </fieldset>
            {permit&&<div className="break-all">一次性凭据，5 分钟内有效，使用或切换连接后失效。仅交给受信任的本机工具。
              <code className="block">{permit}</code><button className={button} onClick={()=>perform(revoke)}>撤销</button></div>}
          </section>
          <section style={panel} className="space-y-2 break-all">
            <h3 className="font-semibold">最近一次运行</h3>
            <p>{state.status}</p>
            {state.lastError&&<p role="alert" className="text-orange-500">{state.lastError}</p>}
            {previous&&<details><summary className="cursor-pointer">本页上次提交前的限制快照（实际记录见对应运行目录）</summary>
              {previous.map((s,i)=><p className="text-xs my-2" key={i}>{s}</p>)}</details>}
            {state.running&&<p>{state.runElapsedS.toFixed(1)} / {state.runTotalS.toFixed(1)} s · 实测 {state.latest?.torque??'—'} N·m</p>}
            <p>{state.analysisStatus}</p><p className="text-xs opacity-70">{state.archivePath}</p>
            {state.hasReport&&<button className={button} onClick={()=>perform(async()=>{
              const res=await fetch('/api/experiments/report');
              if(!res.ok)throw Error(await res.text());
              setReport({path:state.archivePath,html:await res.text()});
            })}>查看最近一次运行报告</button>}
            {state.hasReport&&<a className="inline-block ml-3 underline" href="/api/experiments/report" download>保存最近一次运行报告</a>}
          </section>
          {pkg.canReanalyze&&<details style={panel} className="space-y-2">
            <summary className="cursor-pointer font-semibold">历史 CSV 复算</summary>
            <p className="text-xs">使用左侧正式峰值和周期。按实测扭矩加载区间拟合，保留原始文件。5% 是重复性研发建议值。</p>
            <input type="file" accept=".csv" disabled={busy} onChange={e=>{
              const file=e.target.files?.[0];e.target.value='';if(!file)return;
              void perform(async()=>{setHistory(undefined);setHistory(await post('analyze',{name:file.name,csv:await file.text(),peak:values.peak,period:values.period}));});
            }}/>
          </details>}
        </div>
      </div>}
      {state.hasReport&&report&&report.path===state.archivePath&&<iframe onLoad={e=>e.currentTarget.scrollIntoView({block:"nearest"})} title="运行报告" sandbox="" className="w-full h-[650px] bg-white" srcDoc={report.html}/>}
      {history&&<section style={panel}><p>复算结果 · {history.folder}</p>
        <iframe onLoad={e=>e.currentTarget.scrollIntoView({block:"nearest"})} title="历史复算报告" sandbox="" className="w-full h-[650px] bg-white" srcDoc={history.html}/>
      </section>}
      <details className="text-xs break-all opacity-80"><summary className="cursor-pointer">自动化连接与试验包目录</summary>本机宿主 · {state.url}　试验包目录 · {folder} · 每个子目录放一份 manifest.json，加载时只解析已支持的声明。</details>
    </div>
  </div>;
}
