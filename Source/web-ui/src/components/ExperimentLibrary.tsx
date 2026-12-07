import React, {useEffect, useState} from 'react';
import {Bench,resolve,label} from './Bench';
import {AppState} from '../types';
import {req} from '../api';

type Section={title:string;keys:string[];summary:string;help?:string;save?:boolean;serial?:string};
type Definition = {
  ratedFraction?:number; analysis:string; previewText?:string;runText?:string;sections?:Section[];hasPrecheck:boolean;canReanalyze:boolean;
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
  const [simulate,setSimulate]=useState(!state.connected||state.transport==='h723-virtual');
  const [review,setReview]=useState<Review>();
  const [error,setError]=useState('');
  const [busy,setBusy]=useState(false);
  const [history,setHistory]=useState<{folder:string;html:string}>();
  const [report,setReport]=useState<{path?:string;html:string}>();
  const [source,setSource]=useState('试验包示例');
  const [limits,setLimits]=useState({maxTorqueNm:'',maxCurrentA:'',maxVoltageV:'10',ttlMinutes:'60'});
  const active=state.running||state.debugging||state.calibrating;
  const edited=()=>{setReview(undefined);setError('');};
  const drafts=React.useRef<Record<string,{values:Record<string,string>,bench?:Bench,source:string}>>({});
  const [bench,bind]=useState<Bench>();
  const suggest=async(keep=false)=>{
    if(!pkg)return;
    const b=await resolve({period:Number(values.period||120),fraction:pkg.ratedFraction||1,...(keep?{context:bench?.context,frozen:bench,peak:Number(values.peak??Number(values.rated)*Number(pkg.ratedFraction))}:{})});
    const next={...values};
    for(const [key,n] of Object.entries(b.suggested))if(n!=null&&key in next&&(!keep||['kp','ki','ff','integral','slew'].includes(key)))next[key]=typeof n==="string"?n:String(Number(n.toPrecision(10)));
    edited();bind(b);setValues(next);setSource(label(b));
  };
  const choose=(d:Definition)=>{
    if(pkg)drafts.current[pkg.digest]={values,bench,source};
    const old=drafts.current[d.digest];
    setPkg(d);bind(old?.bench);setValues(old?.values??Object.fromEntries(d.parameters.map(([key,,,v])=>[key,String(v)])));
    setHistory(undefined);setSource(old?.source??'试验包示例');edited();
  };
  const load=()=>req<{packages:Definition[];folder:string}>('/api/experiments').then(r=>{
    setList(r.packages);setFolder(r.folder);if(r.packages.length) choose(r.packages.find(d=>d.id===(pkg?.id??'stiffness'))??r.packages[0]);
  }).catch(e=>setError(e.message));
  useEffect(()=>{void load();},[]);
  useEffect(()=>{edited();setSimulate(!state.connected||state.transport==='h723-virtual');},[state.connectionId,state.bootId]);
  useEffect(()=>{setReview(undefined)},[state.auxEncoder?.port,state.auxEncoder?.mode,state.auxEncoder?.connected]);
  useEffect(()=>{
    let current=true;
    setReport(undefined);
    if(state.hasReport) fetch('/api/experiments/report').then(async res=>{
      if(!res.ok)throw Error(await res.text());
      const html=await res.text();
      if(current)setReport({path:state.archivePath,html});
    }).catch(e=>{if(current)setError(e.message);});
    return ()=>{current=false;};
  },[state.hasReport,state.archivePath]);
  const demand=Number(values.peak??Number(values.rated)*Number(pkg?.ratedFraction));
  const payload={id:pkg?.id,digest:pkg?.digest,bench,values,simulate,checkOnly:false,connectionId:state.connectionId};
  async function perform(action:()=>Promise<void>){
    setBusy(true);setError('');
    try{await action();}catch(e){setError(String(e));}finally{setBusy(false);}
  }
  const check=()=>perform(async()=>{edited();setReview((await post<{review:Review}>('review',payload)).review);});
  const start=(checkOnly=false)=>perform(async()=>{setReview(undefined);await post('start',{...payload,checkOnly});});
  const sections=pkg?.sections??[];
  const savedKeys=sections.filter(s=>s.save).flatMap(s=>s.keys);
  const setup=(save:boolean)=>perform(async()=>{
    const selected=Object.fromEntries(savedKeys.map(k=>[k,values[k]]));
    const data=await post<{values:Record<string,string>}>('setup',{digest:pkg!.digest,values:save?selected:undefined});
    if(!savedKeys.every(k=>typeof data.values[k]==='string'))throw Error('本机还没有保存这版试验包的台架设置。');
    edited();
    setValues({...values,...Object.fromEntries(savedKeys.map(k=>[k,data.values[k]]))});
    setSource(save?'已保存到本机':'已载入本机设置');
  });
  const summary=(s:string)=>s.replace(/\{(\w+)\}/g,(_,k)=>k==='peak'&&pkg?.ratedFraction?String(Number((Number(values.rated)*pkg.ratedFraction).toPrecision(6))):values[k]||'待填');
  const field=([key,label,unit,v]:Definition['parameters'][number])=>{
    const serial=sections.some(s=>s.serial===key);
    if(serial&&simulate)return null;
    const options=key==='vescMode'?[['1','输出轴机械角'],['2','转子电角度'],['4','电机折算角']]:
      key==='zeroOffsetMode'?[['none','使用原始扭矩'],['subtractLockedZero','扣除锁紧后零点']]:null;
    if(options)return <label key={key}>{label}<select data-param={key} className="studio-input block w-full mt-2 p-2"
      value={values[key]} onChange={e=>{edited();setSource('已手动修改');setValues({...values,[key]:e.target.value});}}>
      {options.map(([v,t])=><option key={v} value={v}>{t}</option>)}</select></label>;
    return <label key={key} className="block text-sm min-w-0">{label}
      <span className="ml-1 text-xs opacity-70">{unit}</span>
      <input aria-label={label} data-param={key} list={serial?'encoder-ports':undefined} placeholder={serial?'留空使用单端测角':typeof v==='string'?(simulate?'演练可留空':'请输入'):undefined}
        className="studio-input block mt-2 w-full px-3 py-2 text-base tabular-nums" value={values[key]??''}
        inputMode={typeof v==='number'?'decimal':'text'} onChange={e=>{
          edited();if(savedKeys.includes(key))setSource('已手动修改');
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
          <button className={button} disabled={active||busy} onClick={()=>perform(()=>suggest())}>按当前台架填入建议参数</button>
          {bench&&<div className="text-xs space-y-2">导入自 {label(bench)} · 扭矩按传感器端填写，折算至待测输出乘 {bench.transmission.outputFactor}。{values.loads!=null?"扫点按传感器端额定的 10%、20%、30% 填入，可修改。":""}仅填同名参数，电流、跳闸和电压保持原值。
          {values.ff!=null&&<p>{bench.suggested.ff==null?"缺少扭矩常数，控制参数保留原值。":"修改峰值或周期后可重新计算。"}<button disabled={active||busy} className={button} onClick={()=>perform(()=>suggest(true))}>按草稿峰值与周期重算增益</button></p>}</div>}
          {Number.isFinite(demand)&&values.ff!=null&&<p className="text-xs">
            正式峰值前馈约 {Number((demand*Number(values.ff)).toPrecision(5))} A · 电流限幅 {values.current} A · 实测中止 {values.trip} N·m
            {demand*Number(values.ff)>Number(values.current)&&" · 预计触及限流，请核对"}
            {demand>=Number(values.trip)&&" · 目标达到中止值，请核对"}
          </p>}
          {!simulate&&state.auxEncoder&&<p>优先使用常驻 {state.auxEncoder.port} · 模式 {state.auxEncoder.mode}</p>}
          <fieldset disabled={active||busy} className="space-y-4">
            <div data-primary className="grid sm:grid-cols-3 gap-4">
              {pkg.parameters.filter(([k])=>!sections.some(s=>s.keys.includes(k))).map(field)}
            </div>
            <datalist id="encoder-ports">{state.ports.filter(p=>p!==state.port).map(p=><option key={p}>{p}</option>)}</datalist>
            {sections.map(s=><details key={s.title+(s.serial?String(simulate):"")} open={!!s.serial&&!simulate} className="border-t pt-3" style={{borderColor:'var(--hairline, #8884)'}}>
              <summary className="cursor-pointer leading-7"><strong className="inline-block min-w-[6em]">{s.title}</strong>
                <span className="text-[13px] opacity-80">{summary(s.summary)}</span>
                {s.serial&&!simulate&&<span className="ml-2 font-medium">{(!simulate&&state.auxEncoder?.port)||values[s.serial]||'单端 · 假定输出固定'}</span>}
              </summary>
              {s.help&&<p className="my-3 text-xs leading-5 opacity-80">{s.help}</p>}
              <div className="grid sm:grid-cols-2 gap-4 mt-3">{pkg.parameters.filter(([k])=>s.keys.includes(k)).map(field)}</div>
            </details>)}
            {savedKeys.length>0&&!simulate&&<div className="border-t pt-4 space-y-2" style={{borderColor:'var(--hairline, #8884)'}}>
              <p className="text-xs">台架设置 · {source}　仅保存接线、保护和整定值。载入后请核对。</p>
              <div className="flex flex-wrap gap-2">
                <button className={button} onClick={()=>setup(false)}>载入本机设置</button>
                <button className={button} title="切换实机模式后可保存接线、保护与整定值，不写板卡" onClick={()=>setup(true)}>保存台架设置</button>
                <button className={button} onClick={()=>{edited();bind(undefined);setSource('试验包示例');setValues({...values,...Object.fromEntries(pkg.parameters.filter(([k])=>savedKeys.includes(k)).map(([k,,,v])=>[k,String(v)]))});}}>恢复示例</button>
              </div>
            </div>}
          </fieldset>
        </section>
        <div className="space-y-4">
          <section style={panel} className="space-y-3">
            <h3 className="font-semibold">运行与限制</h3>
          <fieldset disabled={active||busy} className="space-y-3">
              <select aria-label="运行设备" className="studio-input p-2 w-full" value={simulate?'demo':'board'}
                onChange={e=>{edited();setSimulate(e.target.value==='demo');}}>
                <option value="demo">离线演练 · 不向实机发送指令</option>
                <option value="board">台架设置与实机运行 · {state.connected?state.port:'尚未连接'}</option>
              </select>
              <p className="rounded-md border-l-4 border-teal-600 bg-teal-500/10 p-3 font-medium">{summary(pkg.runText||pkg.name)}</p>
              {pkg.hasPrecheck&&<p className="text-xs">{(!simulate&&state.auxEncoder)||values.port?.trim()?'双端测角 · 请核对辅助角的方向和倍率':'单端测角 · 假定输出端固定，无法检测滑移或执行辅助角偏转限制'}</p>}
              <p className="text-xs">{simulate?'使用虚拟板和合成数据，不占用实机。':'请核对当前样品、台架设置和板卡读回。'}</p>
              <button className={button+' w-full py-2 font-medium'} onClick={check}>预检参数</button>
              {review&&<div className="space-y-2 text-xs">
                {review.errors.map((s,i)=><p className="border-l-4 border-orange-500 pl-2" key={i}>{s}</p>)}
                <p className="font-medium">{review.allowed?"已核对，见下方生效值":"请修改以上参数"}</p>
                {review.details.slice(0,2).map(line=><p key={line}>{line}</p>)}
                <details open={!simulate}><summary className="cursor-pointer">全部保护及控制条件</summary>{review.details.slice(2).map((s,i)=><p key={i} className="my-2">{s}</p>)}</details>
              </div>}
              {pkg.analysis.startsWith('script:')&&<p className="text-xs">停机后运行本机 Python · {pkg.analysis.slice(7)}。请使用可信来源的试验包。</p>}
              <button className="w-full rounded-md bg-teal-700 text-white px-4 py-2" onClick={()=>start()}>{simulate?'启动演练':'启动实机试验'}</button>
              {pkg.hasPrecheck&&<div className="text-xs space-y-2">
                <p>首次装夹建议检查方向和滑移。{summary(pkg.previewText||'')}</p>
                <button className={button} onClick={()=>start(true)}>先跑低载预检</button>
              </div>}
            </fieldset>
            {state.envelope&&<div>托管中 · {state.envelope.maxTorqueNm} N·m / {state.envelope.maxCurrentA} A / {state.envelope.maxVoltageV} V · {new Date(state.envelope.expiresUtc).toLocaleString()} 到期
              <button className={button} onClick={()=>perform(async()=>{await post('grant',{revoke:true});})}>撤销托管</button></div>}
            <details><summary className="cursor-pointer">本机自动化托管</summary>
              <p className="my-2 text-xs">允许本机工具连续启动包络内的试验。电流和电压取托管上限与板卡读回中的较小值。撤销或到期将停止正在托管的加载。</p>
              <div className="grid grid-cols-2 gap-2">{(Object.keys(limits) as (keyof typeof limits)[]).map(k=>
                <label key={k}>{{maxTorqueNm:'扭矩上限 N·m',maxCurrentA:'电流上限 A',maxVoltageV:'电压上限 V',ttlMinutes:'有效时间 min'}[k]}
                  <input className="studio-input w-full p-2" value={limits[k]} onChange={e=>setLimits({...limits,[k]:e.target.value})}/></label>)}</div>
              <button className={button} disabled={!state.connected||busy||active} onClick={()=>perform(async()=>{await post('grant',limits);})}>开启自动化托管</button>
            </details>
          </section>
          <section style={panel} className="space-y-2 break-all">
            <h3 className="font-semibold">最近一次运行</h3>
            <p>{state.status}</p>
            {state.lastError&&<p role="alert" className="text-orange-500">{state.lastError}</p>}
            <p>{state.analysisStatus}</p><p className="text-xs opacity-70">{state.archivePath}</p>
            {state.hasReport&&report?.path===state.archivePath&&report&&<iframe title="运行报告" sandbox="" className="w-full h-[520px] bg-white" srcDoc={report.html}/>}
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
      {history&&<section style={panel}><p>复算结果 · {history.folder}</p>
        <iframe onLoad={e=>e.currentTarget.scrollIntoView({block:"nearest"})} title="历史复算报告" sandbox="" className="w-full h-[650px] bg-white" srcDoc={history.html}/>
      </section>}
      <details className="text-xs break-all opacity-80"><summary className="cursor-pointer">自动化连接与试验包目录</summary>本机宿主 · {state.url}　试验包目录 · {folder} · 每个子目录放一份 manifest.json，脚本以本机用户权限运行。</details>
    </div>
  </div>;
}
