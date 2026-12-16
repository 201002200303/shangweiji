import {TraceViewer} from './TraceViewer';
import {useCallback, useEffect, useMemo, useRef, useState} from 'react';
import {Bench,resolve,label} from './Bench';
import {AppState, CHANNELS, Sample} from '../types';
import {req} from '../api';
import {workspace} from '../utils/workspace';
import {mergeSuggestions,rememberTrial,repeatKey,type ReusableTrial} from '../utils/trialDraft';
import {thermalSuggestions} from '../utils/bench';
import {defaultScopePrefs, ScopePrefs, UPlotOscilloscope} from './UPlotOscilloscope';
import {currentThermalFitSamples, fitThermalChannels, thermalFitPhase, type ThermalFitPhase, type ThermalFitPrediction} from '../utils/thermalFit';

type Section={title:string;keys:string[];summary:string;help?:string;save?:boolean;serial?:string};
type ExperimentScope = {
  layout?: string | null;
  windowS?: number | null;
  channels?: string[] | null;
};
type Definition = {
  ratedFraction?:number; analysis:string; previewText?:string;runText?:string;sections?:Section[];hasPrecheck:boolean;canReanalyze:boolean;
  id:string; name:string; description:string; version:string; digest:string; operation:string;
  parameters:[string,string,string,number|string][]; stages:string[];
  scope?: ExperimentScope | null;
};
type Review = {allowed:boolean; errors:string[]; details:string[]};
type LibraryView = 'scope'|'compare'|'report';
type FitDisplay = {fit?: ThermalFitPrediction; message?: string; phase?: ThermalFitPhase; fittedAt?: number};
const noThermalSamples: Sample[] = [];
const liveFitIntervalS=4;
const post = <T,>(path:string,body:unknown) => req<T>('/api/experiments/'+path,{method:'POST',body:JSON.stringify(body)});
const button='studio-btn px-2.5 py-1 text-xs whitespace-nowrap';
const defaultSource='当前来源：试验包默认';
const thermalOptions:Record<string,[string,string][]>= {
  workMode:[['stall','堵转（0 rpm）'],['rotary','恒速转动带载']],
  mode:[['fixed-current','恒流测热平衡'],['target-temp','按目标温度寻优']],
  ntcRole:[['ignore','仅记录'],['monitor','监测外部测点'],['ambient','测量实时室温']],
};
const rotaryThermalOptions:[string,string][] = [['fixed-current','固定负载测热平衡'], thermalOptions.mode[1]];
const stallThermalKeys = ['currentA','startCurrentA','maxCurrentA','volts','slipRpm','slipDeg','slewAps','derateHoldS'];
const rotaryThermalKeys = ['speedRpm','loadTorqueNm','startTorqueNm','maxTorqueNm','rotaryCurrentLimitA'];
const fixedThermalKeys = ['currentA','loadTorqueNm'];
const targetThermalKeys = ['targetTempC','mosLimitC','startCurrentA','maxCurrentA','startTorqueNm','maxTorqueNm',
  'verifyS','preheatFactor','approachMarginC'];
const thermalPhaseLabels:Record<string,[string,string]> = {
  FixedCurrent:['恒流升温与判稳','恒速转动与判稳'],
  PreHeat:['快速预热','快速预热'],
  SeekCurrent:['控温寻流','控温寻载'],
  VerifyHold:['开环恒流复核','开环恒载复核'],
};

function packageScopePrefs(scope?: ExperimentScope | null, rotary=false): ScopePrefs {
  const prefs = defaultScopePrefs();
  if (scope?.layout === 'single' || scope?.layout === 'dual' || scope?.layout === 'triple') {
    prefs.layout = scope.layout;
  }
  if (scope?.windowS != null && scope.windowS >= 0) prefs.windowS = scope.windowS;
  if (scope?.channels) {
    const channels = new Set(scope.channels);
    prefs.enabled = Object.fromEntries(CHANNELS.map(c => [c.key, channels.has(c.key)]));
  }
  if (rotary) prefs.enabled.speed = true;
  return prefs;
}

function reading(value: number | null | undefined, digits: number, unit: string) {
  return value == null ? '—' : `${value.toFixed(digits)} ${unit}`;
}

type Props = {
  revision: number;
  fixtureKey:string;
  refreshBoard:()=>void;
  state: AppState;
  samples: Sample[];
  dark: boolean;
  visible: boolean;
  stop: () => void;
};

export function ExperimentLibrary({revision,state,samples,dark,visible,stop,fixtureKey,refreshBoard}:Props) {
  const [list,setList]=useState<Definition[]>([]);
  const [folder,setFolder]=useState('');
  const [pkg,setPkg]=useState<Definition>();
  const [values,setValues]=useState<Record<string,string>>({});
  const [simulate,setSimulate]=useState(!state.connected||state.transport==='h723-virtual');
  const [review,setReview]=useState<Review>();
  const [error,setError]=useState('');
  const [busy,setBusy]=useState(false);
  const [history,setHistory]=useState<{folder:string;html:string}>();
  const [report,setReport]=useState<{runKey?:string;html:string}>();
  const [reportError,setReportError]=useState('');
  const [source,setSource]=useState(defaultSource);
  const [limits,setLimits]=useState({maxTorqueNm:'',maxCurrentA:'',maxVoltageV:'10',ttlMinutes:'60'});
  const [parametersOpen,setParametersOpen]=useState(true);
  const [view,setView]=useState<LibraryView>('scope');
  const [scopeFull,setScopeFull]=useState(false);
  const [fitDisplay,setFitDisplay]=useState<FitDisplay>({});
  const fitSuppressed=useRef(false);
  const lastFitAttempt=useRef<{phase:ThermalFitPhase; since?:number|null; t:number}>();
  const [activeScopePrefs,updateScopePrefs]=useState(defaultScopePrefs);
  const toggleScopeFull=useCallback(()=>setScopeFull(full=>!full),[]);
  const previousRunning=useRef(state.running);
  const reportRunKey=state.runId;
  const reportUrl='/api/experiments/report?runId='+encodeURIComponent(reportRunKey || '');
  const active=state.running||state.debugging||state.calibrating;
  const checkRequest=useRef(0);
  const edited=()=>{checkRequest.current++;setReview(undefined);setError('');};
  const drafts=useRef<Record<string,{values:Record<string,string>,bench?:Bench,source:string,manual:string[],revision?:number}>>({});
  const [importedAt,setImportedAt]=useState<number>();
  const [historyUrl,setHistoryUrl]=useState<string>();
  useEffect(()=>{
    if(!history){setHistoryUrl(undefined);return}
    const url=URL.createObjectURL(new Blob([history.html],{type:'text/html;charset=utf-8'}));
    setHistoryUrl(url);
    return ()=>URL.revokeObjectURL(url);
  },[history]);
  const [bench,bind]=useState<Bench>();
  const thermal=pkg?.operation==='thermal-equilibrium';
  const rotary=thermal && values.workMode==='rotary';
  const [manual,protect]=useState<string[]>([]);
  const [undo,offerUndo]=useState<{values:Record<string,string>;bench?:Bench;source:string;manual:string[];revision?:number}>();
  const [pending,record]=useState<{key:string;plan:ReusableTrial}>();
  const [recent,remember]=useState(0);
  const canReuse=!!pkg&&pkg.id!=='stiffness'&&!!fixtureKey;
  const mode=thermal?values.workMode+'/'+values.mode:'';
  const repeat=repeatKey(pkg?.digest||'',state.activePreset,fixtureKey,mode,simulate?'demo':state.transport);
  const last=useMemo(()=>workspace.get<Partial<ReusableTrial>>(repeat,{}),[repeat,recent]);
  useEffect(()=>{
    if(!pending||state.runId!==pending.plan.runId||state.running)return;
    if(state.completedTrialId===pending.plan.runId && !state.lastError&&state.hasReport&&state.stopResult==='Confirmed'){
      workspace.set(pending.key,pending.plan);
      remember(n=>n+1);
      record(undefined);
    }
  },[state.runId,state.completedTrialId,state.running,state.hasReport,state.lastError,state.stopResult,pending]);
  const rememberBeforeEdit=()=>offerUndo({values,bench,source,manual,revision:importedAt});
  const prepareRepeat=()=>{
    if(!canReuse||!last.values||!last.runId)return;
    rememberBeforeEdit();edited();setHistory(undefined);
    setValues({...last.values});protect(last.manual||[]);bind(last.bench);
    setImportedAt(last.bench?revision:undefined);
    setSource('复测草稿 · '+last.timestamp+' · 核对本次样品和运行参数');
    setView('scope');setParametersOpen(true);
    refreshBoard();
  };
  const undoChanges=()=>{
    if(!undo)return;
    edited();setValues(undo.values);protect(undo.manual);bind(undo.bench);setSource(undo.source);
    setImportedAt(undo.revision);offerUndo(undefined);
  };
  const targetMode=thermal && values.mode==='target-temp';
  const thermalSamples = thermal && pkg.name === state.runGroupName && state.historyCount > 0 ? samples : noThermalSamples;
  const lastThermalSample = thermalSamples[thermalSamples.length - 1];
  const fitPhase=targetMode ? thermalFitPhase(lastThermalSample) : undefined;
  const slopeLimit=Number(values.slopeLimitKPerH);
  const maxRun=Number(values.maxRunS);
  const thermalTargets=useMemo(() => targetMode && fitDisplay.phase ? {
    coil:Number(values.targetTempC), mos:Number(values.mosLimitC),
  } : undefined, [targetMode,fitDisplay.phase,values.targetTempC,values.mosLimitC]);
  const showFitChannels=useCallback((coil:boolean,mos:boolean) => {
    updateScopePrefs(prefs => ({
      ...prefs, enabled: {
        ...prefs.enabled,
        motorC: coil || prefs.enabled.motorC,
        mosC: mos || prefs.enabled.mosC,
      },
    }));
  }, []);
  const runLiveFit=useCallback((phase:ThermalFitPhase, force=false) => {
    const {t,fitSinceS}=thermalSamples[thermalSamples.length-1];
    const previous=lastFitAttempt.current;
    const sameSegment=previous?.phase===phase && previous.since===fitSinceS;
    if (!force && sameSegment && t-previous.t<liveFitIntervalS) return false;
    lastFitAttempt.current={phase,since:fitSinceS,t};
    if (!previous || force) showFitChannels(true,true);
    const segment=currentThermalFitSamples(thermalSamples,phase);
    const result=fitThermalChannels(segment,slopeLimit,maxRun,true);
    setFitDisplay('message' in result
      ? {phase, message:result.message}
      : {phase, fittedAt:segment[segment.length-1]?.t, fit:result.fit});
    return 'fit' in result;
  }, [thermalSamples,slopeLimit,maxRun,showFitChannels]);
  const cancelThermalFit = () => {
    fitSuppressed.current=true;
    lastFitAttempt.current=undefined;
    setFitDisplay({});
  };
  const runThermalFit = () => {
    fitSuppressed.current=false;
    if (fitPhase) return runLiveFit(fitPhase,true);
    const segment=targetMode ? thermalSamples.filter(sample => sample.stage===lastThermalSample?.stage) : thermalSamples;
    const result=fitThermalChannels(segment,slopeLimit,maxRun,targetMode);
    if ('message' in result) {
      setFitDisplay({message:result.message});
      return false;
    }
    setFitDisplay({fit:result.fit});
    showFitChannels(Boolean(result.fit.coil),Boolean(result.fit.mos));
    return true;
  };
  const suggest=async(keep=false)=>{
    if(!pkg)return;
    const generation=checkRequest.current;
    const b=await resolve({period:Number(values.period||120),fraction:pkg.ratedFraction||1,...(keep?{context:bench?.context,frozen:bench,peak:Number(values.peak??Number(values.rated)*Number(pkg.ratedFraction))}:{})});
    if(generation!==checkRequest.current)return;
    const suggested=thermal?thermalSuggestions(b,rotary):b.suggested;
    const {next,filled,kept,missing}=mergeSuggestions(values,suggested,canReuse?manual:[],keep);
    if(canReuse)rememberBeforeEdit();
    if(!keep)setImportedAt(revision);
    edited();bind(b);setValues(next);
    const status=missing.length?'装夹信息不全 · 无法估算的参数保留原值':'已按装夹填入';
    setSource(canReuse?status+' · 更新 '+filled.length+' 项，保留 '+kept.length+' 项手填':status);
  };
  const choose=(d:Definition)=>{
    if(pkg)drafts.current[pkg.digest]={values,bench,source,manual,revision:importedAt};
    const old=drafts.current[d.digest];
    const next=old?.values??Object.fromEntries(d.parameters.map(([key,,,v])=>[key,String(v)]));
    protect(old?.manual||[]);offerUndo(undefined);
    setPkg(d);bind(old?.bench);setImportedAt(old?.revision);setValues(next);
    if(d.id!==pkg?.id || d.digest!==pkg?.digest) updateScopePrefs(packageScopePrefs(d.scope,d.operation==='thermal-equilibrium'&&next.workMode==='rotary'));
    setHistory(undefined);setSource(old?.source??defaultSource);edited();
  };
  const load=()=>perform(async()=>{
    const r=await req<{packages:Definition[];folder:string}>('/api/experiments');
    setList(r.packages);setFolder(r.folder);if(r.packages.length) choose(r.packages.find(d=>d.id===(pkg?.id??'stiffness'))??r.packages[0]);
  });
  useEffect(()=>{void load();},[]);
  useEffect(()=>{
    fitSuppressed.current=false;
    lastFitAttempt.current=undefined;
    setFitDisplay({});
  },[pkg?.digest,state.runId]);
  useEffect(()=>{
    if (state.running && !fitSuppressed.current && fitPhase==='SeekCurrent') runLiveFit(fitPhase);
  },[state.running,fitPhase,runLiveFit]);
  useEffect(()=>{edited();setSimulate(!state.connected||state.transport==='h723-virtual');},[state.connectionId,state.bootId]);
  useEffect(()=>{checkRequest.current++;setReview(undefined)},[revision,state.auxEncoder?.port,state.auxEncoder?.mode,state.auxEncoder?.connected]);
  useEffect(()=>{
    if(state.running && !previousRunning.current) setView('scope');
    previousRunning.current=state.running;
  },[state.running]);
  useEffect(()=>{
    let current=true;
    setReport(undefined);
    setReportError('');
    if(!state.hasReport || !reportRunKey) return;
    setHistory(undefined);
    setScopeFull(false);
    setView('report');
    fetch(reportUrl).then(async res=>{
      if(!res.ok)throw Error(await res.text());
      const html=await res.text();
      if(current)setReport({runKey:reportRunKey,html});
    }).catch(e=>{if(current)setReportError(e.message);});
    return ()=>{current=false;};
  },[state.hasReport,reportRunKey]);
  const demand=Number(values.peak??Number(values.rated)*Number(pkg?.ratedFraction));
  const payload={id:pkg?.id,digest:pkg?.digest,bench,values,simulate,checkOnly:false,connectionId:state.connectionId};
  async function perform(action:()=>Promise<void>){
    setBusy(true);setError('');
    try{await action();}catch(e){setError(e instanceof Error ? e.message : String(e));}finally{setBusy(false);}
  }
  const check=()=>perform(async()=>{
    setParametersOpen(true);
    edited();
    const id=checkRequest.current;
    const result=await post<{review:Review}>('review',payload);
    if(id===checkRequest.current)setReview(result.review);
  });
  const start=(checkOnly=false)=>perform(async()=>{
    setView('scope');
    setFitDisplay({});
    setReview(undefined);
    const started=await post<{runId:string}>('start',{...payload,checkOnly});
    if(canReuse&&!checkOnly&&(!bench||revision===importedAt)){
      record({key:repeat,plan:rememberTrial(values,bench,manual,started.runId)});
    }
  });
  const sections=pkg?.sections??[];
  const savedKeys=sections.filter(s=>s.save).flatMap(s=>s.keys);
  const setup=(save:boolean)=>perform(async()=>{
    const selected=Object.fromEntries(savedKeys.map(k=>[k,values[k]]));
    const data=await post<{values:Record<string,string>}>('setup',{digest:pkg!.digest,values:save?selected:undefined});
    if(!savedKeys.every(k=>typeof data.values[k]==='string'))throw Error('本机还没有这版试验包的台架设置。');
    edited();
    if (!save) {
      if(canReuse){rememberBeforeEdit();protect(prev=>Array.from(new Set([...prev,...savedKeys])))}
      bind(undefined);setImportedAt(undefined);
    }
    setValues({...values,...Object.fromEntries(savedKeys.map(k=>[k,data.values[k]]))});
    setSource(save?'已保存到本机':'已载入参数 · 装夹待重新导入');
  });
  const summary=(s:string)=>s.replace(/\{(\w+)\}/g,(_,k)=>k==='peak'&&pkg?.ratedFraction?String(Number((Number(values.rated)*pkg.ratedFraction).toPrecision(6))):values[k]||'待填');
  const sectionSummary=(s:Section)=>summary(rotary&&s.keys.includes('volts')?'室温 {ambientC}°C':
    rotary&&s.keys.includes('slewAps')?'通信超时 {age} ms':s.summary);
  const runText=summary(rotary?'恒速 {speedRpm} rpm · 线圈 {coilTripC}°C / MOS {mosTripC}°C 中止':pkg?.runText||'');
  const editField=(key:string,value:string)=>{
    if(canReuse){
      offerUndo(undefined);
      protect(prev=>value.trim()?Array.from(new Set([...prev,key])):prev.filter(k=>k!==key));
    }
    edited();setSource('已手动修改');setValues({...values,[key]:value});
    if(thermal&&key==='workMode'&&value!==values.workMode) updateScopePrefs(packageScopePrefs(pkg?.scope,value==='rotary'));
  };
  const field=([key,label,unit,v]:Definition['parameters'][number])=>{
    const serial=sections.some(s=>s.serial===key);
    if(serial&&simulate)return null;
    if(thermal){
      if((rotary?stallThermalKeys:rotaryThermalKeys).includes(key))return null;
      if((targetMode?fixedThermalKeys:targetThermalKeys).includes(key))return null;
      if(key==='ntcTripC'&&values.ntcRole!=='monitor')return null;
      if(rotary&&key==='settle')label='空载起速等待';
    }
    const options=key==='vescMode'?[['1','输出轴机械角'],['2','转子电角度'],['4','电机折算角']]:
      key==='zeroOffsetMode'?[['none','使用原始扭矩'],['subtractLockedZero','扣除锁紧后零点']]:
      rotary&&key==='mode'?rotaryThermalOptions:thermal?thermalOptions[key]:null;
    if(options)return <label key={key} className="min-w-0">{label}<select aria-label={label} data-param={key} className="studio-input block w-full mt-1 px-2 py-1.5"
      value={values[key]} onChange={e=>editField(key,e.target.value)}>
      {options.map(([v,t])=><option key={v} value={v}>{t}</option>)}</select></label>;
    return <label key={key} className="block text-sm min-w-0">{label}
      <span className="ml-1 text-xs opacity-70">{unit}</span>
      <input aria-label={label} data-param={key} list={serial?'encoder-ports':undefined} placeholder={serial?'留空使用单端测角':typeof v==='string'?(simulate?'演练可留空':'请输入'):undefined}
        className="studio-input block mt-1 w-full px-2 py-1.5 tabular-nums" value={values[key]??''}
        inputMode={typeof v==='number'?'decimal':'text'} onChange={e=>editField(key,e.target.value)}/>
    </label>;
  };
  const unavailable=active||busy||!pkg;
  const latest = thermal && !state.running ? lastThermalSample ?? state.latest : state.latest;
  const phase=state.runStepName??'';
  const stage=(thermal && thermalPhaseLabels[phase]?.[rotary ? 1 : 0])||phase||state.status||'就绪';
  const telemetry = [
    ['阶段',stage],
    ['用时',reading(state.runElapsedS,1,'s')],
    ['相电流',reading(latest?.phaseA,2,'A')],
    ['线圈温度',reading(latest?.motorC,1,'°C')],
    ['驱动 MOS',reading(latest?.mosC,1,'°C')],
    thermal
      ? ['温升斜率',reading(latest?.slopeCPerH,1,'°C/h')]
      : ['扭矩',reading(latest?.torque,2,'N·m')],
  ];
  const errorCard=error&&<p role="alert" className="whitespace-pre-wrap break-words rounded-md border-l-2 border-orange-500 bg-orange-500/10 px-3 py-2 text-xs">{error}</p>;
  const renderedReport=history?.html ?? (state.hasReport&&report?.runKey===reportRunKey ? report?.html : undefined);
  const reportMessage=state.hasReport?'正在加载报告…':state.runId&&!state.running&&state.historyCount===0
    ? '本次试验未记录样本，无法生成分析报告。'
    : '分析完成后会在这里显示报告。';
  return <div className="h-full flex flex-col overflow-hidden text-sm" style={{userSelect:'text'}}>
    <div className="shrink-0 flex items-center justify-between gap-3 px-3 py-2 hairline-b" style={{background:'var(--chrome)'}}>
      <div className="flex min-w-0 items-center gap-2">
        <h2 className="shrink-0 text-base font-semibold">试验库</h2>
        <select aria-label="试验包" className="studio-input min-w-0 px-2 py-1 text-xs" disabled={busy||active} value={pkg?.id||''}
          onChange={e=>choose(list.find(d=>d.id===e.target.value)!)}>
          {list.map(d=><option key={d.id} value={d.id}>{d.name} · v{d.version}</option>)}
        </select>
        <button className={button+' shrink-0'} disabled={busy||active} onClick={load}>刷新</button>
        <button className={button+' shrink-0'} aria-expanded={parametersOpen} aria-controls="experiment-parameters"
          onClick={()=>setParametersOpen(open=>!open)}>{parametersOpen?'收起参数':'展开参数'}</button>
      </div>
      <div className="flex shrink-0 items-center gap-2">
        <select aria-label="运行设备" className="studio-input px-2 py-1 text-xs" disabled={unavailable} value={simulate?'demo':'board'}
          onChange={e=>{edited();setSimulate(e.target.value==='demo');}}>
          <option value="demo">离线演练（不发实机指令）</option>
          <option value="board">实机执行</option>
        </select>
        <button className={button} disabled={unavailable} onClick={check}>预检参数</button>
        {pkg?.hasPrecheck&&<button className={button} disabled={unavailable} title={summary(pkg.previewText||'')}
          onClick={()=>start(true)}>低载预检</button>}
        {state.running
          ? <button className="rounded-md bg-red-600 hover:bg-red-500 text-white font-semibold px-3 py-1 text-xs" onClick={stop}>停止试验</button>
          : <button className="studio-btn-primary px-3 py-1 text-xs" title={runText}
              disabled={unavailable} onClick={()=>start()}>{simulate?'开始演练':'开始试验'}</button>}
      </div>
    </div>

    <div className="flex-1 min-h-0 flex overflow-hidden">
      <section id="experiment-parameters" aria-label="试验参数" hidden={!parametersOpen}
        className="w-[400px] xl:w-[430px] shrink-0 overflow-y-auto hairline-r p-4 space-y-4" style={{background:'var(--chrome)'}}>
        {errorCard}
        {pkg&&<>
          <div className="space-y-2 rounded-lg hairline p-3" style={{background:'var(--surface-2)'}}>
            <h3 className="font-semibold">{pkg.name}</h3>
            <p className="text-xs leading-5" style={{color:'var(--muted)'}}>{pkg.description}</p>
            <button className={button} disabled={unavailable} onClick={()=>perform(()=>suggest())}>按当前装夹填入建议值</button>
            {canReuse&&<div className="flex flex-wrap gap-2">
              {last.runId&&<button disabled={unavailable} className={button} title={last.timestamp} onClick={prepareRepeat}>准备复测</button>}
              {undo&&<button disabled={unavailable} className={button} onClick={undoChanges}>撤销填入</button>}
              {!!manual.length&&<button disabled={unavailable} className={button} onClick={()=>{protect([]);offerUndo(undefined);setSource('已解除手填保留，再次填入时可覆盖')}}>允许更新手填项</button>}
            </div>}
            <p className="text-xs" style={{color:'var(--muted)'}}>{source}{bench&&source.startsWith('已按装夹填入')?' · '+label(bench):''}</p>
            {canReuse&&bench&&<details className="text-xs leading-5" style={{color:'var(--muted)'}}>
              <summary className="cursor-pointer">装夹来源 · {bench.presetName||'草稿'} · {bench.transmission.origin}</summary>
              {label(bench)}　传感器端 {bench.transmission.effectiveKt??'未知'} N·m/A
              <p>手填保留　{pkg.parameters.filter(([key])=>manual.includes(key)).map(([,title])=>title).join('、')||'无'}</p>
            </details>}
            {bench&&importedAt!==revision&&<p className="text-xs text-orange-500">台架方案已更改。这份试验草稿保留旧参数，可重新填入建议值。</p>}
            {bench&&!thermal&&values.ff!=null&&
              <button className={button} disabled={unavailable} onClick={()=>perform(()=>suggest(true))}>按草稿峰值与周期重算增益</button>}
          </div>
          <fieldset key={pkg.digest} disabled={unavailable} className="min-w-0 space-y-3">
            <div data-primary className="grid grid-cols-2 gap-3">
              {pkg.parameters.filter(([k])=>!sections.some(s=>s.keys.includes(k))).map(field)}
            </div>
            <datalist id="encoder-ports">{state.ports.filter(p=>p!==state.port).map(p=><option key={p}>{p}</option>)}</datalist>
            {review&&<div role="status" className={'rounded-md border-l-2 p-2.5 space-y-1.5 text-xs '+(review.allowed?'border-emerald-500 bg-emerald-500/10':'border-orange-500 bg-orange-500/10')}>
              {review.allowed
                ? <p className="font-semibold text-emerald-700 dark:text-emerald-400">预检通过</p>
                : <ul className="list-disc space-y-1 pl-4">{review.errors.map((s,i)=><li key={i}>{s}</li>)}</ul>}
              {review.details.length>0&&<details>
                <summary className="cursor-pointer">查看预检详情</summary>
                {review.details.map((line,i)=><p key={i} className="mt-1">{line}</p>)}
              </details>}
            </div>}
            {sections.map(s=><details key={s.title+(s.serial?String(simulate):'')} open={!!s.serial&&!simulate} className="hairline-t pt-2">
              <summary className="cursor-pointer text-xs leading-5">
                <strong>{s.title}</strong>
                <span className="ml-2" style={{color:'var(--muted)'}}>{sectionSummary(s)}</span>
                {s.serial&&!simulate&&<span className="ml-2">{state.auxEncoder?.port||values[s.serial]||'单端测角'}</span>}
              </summary>
              {s.help&&<p className="my-2 text-xs leading-5" style={{color:'var(--muted)'}}>{s.help}</p>}
              {s.keys.includes('ff')&&Number.isFinite(demand)&&values.ff!=null&&<p className="my-2 text-xs">
                峰值前馈 {Number((demand*Number(values.ff)).toPrecision(5))} A · 限流 {values.current} A
                {demand*Number(values.ff)>Number(values.current)&&' · 预计触及限流'}
              </p>}
              <div className="grid grid-cols-2 gap-3 mt-2">{pkg.parameters.filter(([k])=>s.keys.includes(k)).map(field)}</div>
            </details>)}
            {savedKeys.length>0&&!simulate&&<div className="hairline-t pt-3 flex flex-wrap gap-2">
              <button className={button} onClick={()=>setup(true)}>保存台架设置</button>
              <button className={button} onClick={()=>setup(false)}>载入已存设置</button>
              <button className={button} onClick={()=>{
                edited();bind(undefined);setImportedAt(undefined);setSource(defaultSource);
                setValues({...values,...Object.fromEntries(pkg.parameters.filter(([k])=>savedKeys.includes(k)).map(([k,,,v])=>[k,String(v)]))});
              }}>恢复示例</button>
            </div>}
          </fieldset>
        </>}
        <details className="hairline-t pt-3 text-xs space-y-3">
          <summary className="cursor-pointer font-semibold">高级工具（历史复算 · 自动化授权 · 目录）</summary>
          {pkg?.canReanalyze&&<div className="space-y-2">
            <h4 className="font-semibold">历史 CSV 复算</h4>
            <p style={{color:'var(--muted)'}}>按当前峰值与周期重新拟合扭矩数据。</p>
            <input type="file" aria-label="历史 CSV" accept=".csv" className="w-full" disabled={busy} onChange={e=>{
              const file=e.target.files?.[0];
              e.target.value='';
              if(!file)return;
              void perform(async()=>{
                setHistory(await post<{folder:string;html:string}>('analyze',{name:file.name,csv:await file.text(),peak:values.peak,period:values.period}));
                setView('report');
              });
            }}/>
          </div>}
          <div className="space-y-2">
            <h4 className="font-semibold">本机自动化授权</h4>
            {state.envelope&&<div className="flex items-center gap-2">
              <span>已授权 · {state.envelope.maxTorqueNm} N·m / {state.envelope.maxCurrentA} A / {state.envelope.maxVoltageV} V</span>
              <button className={button} disabled={busy} onClick={()=>perform(async()=>{await post('grant',{revoke:true});})}>撤销授权</button>
            </div>}
            <div className="grid grid-cols-2 gap-2">{(Object.keys(limits) as (keyof typeof limits)[]).map(k=>
              <label key={k}>{{maxTorqueNm:'扭矩上限 N·m',maxCurrentA:'电流上限 A',maxVoltageV:'电压上限 V',ttlMinutes:'有效时间 min'}[k]}
                <input className="studio-input mt-1 w-full p-1.5" value={limits[k]} onChange={e=>setLimits({...limits,[k]:e.target.value})}/></label>)}</div>
            <button className={button} disabled={!state.connected||busy||active} onClick={()=>perform(async()=>{await post('grant',limits);})}>开启自动化授权</button>
          </div>
          <div className="hairline-t pt-2 space-y-1 break-all" style={{color:'var(--muted)'}}>
            <p>本地服务地址：{state.url}</p><p>试验包目录：{folder}</p>
          </div>
        </details>
      </section>

      <div className="flex-1 min-w-0 flex flex-col overflow-hidden">
        <dl aria-label="实时遥测" className="shrink-0 grid grid-cols-[minmax(0,1.6fr)_repeat(5,minmax(0,1fr))] hairline-b py-1.5"
          style={{background:'var(--surface-2)'}}>
          {telemetry.map(([name,value])=><div key={name} className="min-w-0 px-2 first:pl-3 border-r last:border-r-0" style={{borderColor:'var(--hairline)'}}>
            <dt className="truncate text-[11px]" style={{color:'var(--muted)'}}>{name}</dt>
            <dd className="truncate tabular-nums text-xs font-semibold" title={value}
              data-thermal-mos={name==='驱动 MOS' ? '' : undefined}
              data-thermal-slope={name==='温升斜率' ? '' : undefined}>{value}</dd>
          </div>)}
        </dl>

        <div className="shrink-0 flex items-center justify-between gap-2 px-3 py-1 hairline-b" style={{background:'var(--chrome)'}}>
          <div role="tablist" aria-label="试验视图" className="flex items-center gap-1">
            {([['scope','实时波形'],['compare','三曲线对照'],['report','分析报告']] as const).map(([tab,label])=>
              <button key={tab} type="button" id={'experiment-tab-'+tab} role="tab" aria-selected={view===tab} aria-controls="experiment-view"
                className="rounded-md px-2.5 py-1 text-xs whitespace-nowrap flex items-center gap-1.5"
                style={{background:view===tab?'var(--elevated)':'transparent',color:view===tab?'var(--ink)':'var(--muted)',fontWeight:view===tab?600:400}}
                onClick={()=>setView(tab)}>
                {label}{tab==='report'&&state.hasReport&&<span className="w-1.5 h-1.5 rounded-full bg-emerald-500" aria-hidden="true"/>}
              </button>)}
          </div>
          {view==='scope'
            ? <button className={button} onClick={()=>updateScopePrefs(packageScopePrefs(pkg?.scope,rotary))}>恢复包默认通道</button>
            : history ? historyUrl&&<a className={button} href={historyUrl} download="历史复算报告.html">下载复算报告</a>
            : state.hasReport&&<a className={button} href={reportUrl} download>下载报告</a>}
        </div>

        {!parametersOpen&&error&&<div className="shrink-0 px-3 pt-2">{errorCard}</div>}
        <div id="experiment-view" role="tabpanel" aria-labelledby={'experiment-tab-'+view} className="flex-1 min-h-0 flex flex-col overflow-hidden">
        {view==='compare'?<TraceViewer state={state} samples={samples}/>:view==='scope'
            ? visible&&<div data-experiment-scope className={scopeFull?'fixed inset-x-0 top-[var(--toolbar-height)] bottom-0 z-50':'flex-1 min-h-0'}>
                <UPlotOscilloscope key={pkg?.id} samples={samples} dark={dark} fullscreen={scopeFull} prefs={activeScopePrefs}
                  onChangePrefs={updateScopePrefs} onToggleFullscreen={toggleScopeFull}
                  thermalFit={fitDisplay.fit} thermalFitMessage={fitDisplay.message} thermalFitPhase={fitDisplay.phase}
                  thermalFitAnchor={fitDisplay.fittedAt} thermalTargets={thermalTargets} preserveThermalFitZoom={targetMode}
                  onRunThermalFit={thermal ? runThermalFit : undefined}
                  onClearThermalFit={thermal ? cancelThermalFit : undefined}/>
              </div>
            : <>
                <div className="shrink-0 flex items-center min-w-0 gap-2 px-3 py-1.5 hairline-b text-xs">
                  {history
                    ? <><span className="min-w-0 truncate" title={history.folder}>复算结果 · {history.folder}</span>
                        {state.hasReport&&<button className={button+' ml-auto shrink-0'} onClick={()=>setHistory(undefined)}>查看运行报告</button>}</>
                    : <>
                        <span className="min-w-0 truncate font-medium" title={state.status}>{state.status}</span>
                        {state.analysisStatus&&<span className="min-w-0 truncate" title={state.analysisStatus}>{state.analysisStatus}</span>}
                        {state.lastError&&<span className="min-w-0 truncate text-orange-500" title={state.lastError}>{state.lastError}</span>}
                        {state.archivePath&&<span className="min-w-0 flex-1 truncate" title={state.archivePath} style={{color:'var(--muted)'}}>{state.archivePath}</span>}
                      </>}
                </div>
                <div className="flex-1 min-h-0">
                  {renderedReport
                    ? <iframe key={history?.folder??report?.runKey} title={history?'历史复算报告':'运行报告'} sandbox="" className="w-full h-full bg-white" srcDoc={renderedReport}/>
                    : <p role={reportError?'alert':undefined} className="h-full grid place-items-center px-6 text-center text-xs" style={{color:'var(--muted)'}}>
                        {reportError||reportMessage}
                      </p>}
                </div>
              </>}
        </div>
      </div>
    </div>
  </div>;
}
