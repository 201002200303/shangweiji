import {useLayoutEffect,useRef,useState} from 'react';
import {ArrowLeft} from 'lucide-react';
import {api} from '../api';
import {ffKey, freshName} from '../utils/bench';
import {num} from '../utils/engineering';
import {FixtureForm,label,type Bench} from './Bench';
import {AxisIdentification,useEvidence,type AxisKind} from './AxisIdentification';
import {BrakeCalibration,sources} from './BrakeCalibration';
import {useCalibrationDraft,type CalibrationDraft} from './useCalibrationDraft';
import type {Session,WizardMode} from './session';

type Props={session:Session;bench:Bench;mode:WizardMode;dark:boolean;exit:()=>void};
const steps=['装了什么？','校准与验证','命名、保存并同步板卡'];

export function SetupWizard({session,bench,mode,dark,exit}:Props) {
  const [step,go]=useState<1|2|3>(mode.start);
  const [fresh,setFresh]=useState(mode.start===1);
  const page=useRef<HTMLDivElement>(null);
  useLayoutEffect(()=>{page.current?.scrollTo(0,0)},[step]);
  return <div className="setup-page" ref={page}>
    <div className="setup-inner">
      <div className="mw-row">
        <button className="flex items-center gap-2" onClick={exit}><ArrowLeft size={15}/> 返回试验台</button>
        <ol aria-label="装夹进度">{steps.map((name,i)=>
          <li key={name} aria-current={step===i+1?'step':undefined}><b>{i+1}</b>{name}</li>)}</ol>
      </div>
      <div className="mw-row"><h1>{steps[step-1]}</h1>{step===2&&<span>{label(bench)} · 有效 Kt {num(bench.transmission.effectiveKt)} N·m/A</span>}</div>
      {step===1?<FixtureForm session={session} bench={bench} fresh={fresh} product={mode.product}
        next={()=>{setFresh(false);go(2)}}/>:
        <CalibrationSteps key={bench.fixtureKey} session={session} bench={bench} dark={dark} step={step} go={go} exit={exit}/>}
    </div>
  </div>;
}

function CalibrationSteps({session,bench,dark,step,go,exit}:Omit<Props,'mode'>&{step:2|3;go:(step:1|2|3)=>void}) {
  const [kind,select]=useState<'brake'|AxisKind>('brake');
  const [pending,wait]=useState(false);
  const {state,notify}=session;
  const data=useCalibrationDraft(session,bench.fixtureKey);
  const records=useEvidence(bench.fixtureKey,state,notify);
  const busy=session.busy||pending;
  async function run(action:()=>Promise<void>){
    wait(true);
    try {await action()} catch(e:any){notify(e.message,true)} finally {wait(false)}
  }
  const ready='已就绪（可复用）';
  const usableFit=data.fit?.ktNmPerA&&!data.fit.virtual;
  const motorReady=records.evidence?.motor.selected||bench.transmission.calibratedKtNmPerA||usableFit;
  const cards=[
    ['brake','① 磁粉制动器特性 (V → N·m)',data.curve?.length?ready:'建议标定'],
    ['motor','② 电机与传动 Kt (A → N·m)',motorReady?ready:'建议标定'],
    ['dynamic','③ 动态响应辨识',records.evidence?.dynamicResult.selected?ready:'可选']
  ] as const;
  const [name,rename]=useState(()=>{
    const base=label(bench).replace(' · ',' ');
    return session.preset?.name||(session.presets.some(p=>p.name.toLowerCase()===base.toLowerCase())?freshName(session.presets,base):base);
  });
  const [note,annotate]=useState(session.preset?.note||'');
  const [sync,toggle]=useState(true);
  const {source,curve,fit,fields,sensor}=data;
  const local=session.preset;
  const {params}=session;
  const duplicate=session.presets.some(p=>p!==local&&p.name.toLowerCase()===name.trim().toLowerCase());
  const unavailable=(source==='scan'&&(!state.scanId||!curve?.length))||(source==='board'&&(!params||!curve?.length))||(source==='local'&&!local);
  async function finish() {
    if(!name.trim()||duplicate||unavailable||busy)return;
    await run(async()=>{
      const config=source==='local'?local:params??local;
      const {currentA,...scan}=fields;
      const result=await api.savePreset({
        name:name.trim(),note,source,sourceName:source==='local'?local?.name:undefined,
        scanId:source==='scan'?state.scanId:undefined,
        ...(source==='board'?{bootId:state.bootId!,connectionId:state.connectionId!}:{}),
        ...sensor,...scan,maxCurrentA:currentA,feedforward:curve,
        dacLimitMv:config?.dacLimitMv,kpX100:config?.kpX100,kiX100:config?.kiX100,kdX100:config?.kdX100
      });
      const saved=result.presets.find(p=>p.name===result.activePreset);
      const table=saved?.feedforward;
      let message='已保存并启用「'+result.activePreset+'」';
      let warning=false;
      if(sync&&table?.length){
        if(!params||!state.connected)message+=' · 待连接后从顶栏同步';
        else if(ffKey(params.feedforward)===ffKey(table))message+=' · 制动曲线已一致';
        else if(await session.commit({feedforward:table}))message+=' · 已同步制动曲线至 RAM';
        else {message+=' · RAM 同步未确认，请从顶栏重新读取并核对';warning=true}
      } else message+=' · 板卡未改动';
      try {await session.refresh()}
      catch(e:any) {
        notify('已保存「'+result.activePreset+'」，重新读取方案失败 · '+e.message,true);
        exit();
        return;
      }
      exit();
      notify(message,warning);
    });
  }
  if(step===3) {
    const kt=effectiveKt(bench,data);
    return <div className="setup-save">
      <section className="mw-panel bench-panel">
        <label>方案名称<input value={name} onChange={e=>rename(e.target.value)} disabled={busy}/></label>
        {duplicate&&<p role="alert">已有同名方案，请换一个名称。</p>}
        {local&&name.trim().toLowerCase()===local.name.toLowerCase()&&<p>将更新当前方案，原版本可在方案管理中恢复。</p>}
        <label>备注（可选）<input value={note} onChange={e=>annotate(e.target.value)} disabled={busy}/></label>
        <dl className="scheme-summary">
          <dt>物理装夹</dt><dd>{label(bench)} · {bench.context.sensorName||'扭矩传感器'} · {bench.context.brakeName||'磁粉制动器'}</dd>
          <dt>有效 Kt</dt><dd>{kt==null?'尚未确定':num(kt)+' N·m/A'}</dd>
          <dt>制动曲线</dt><dd>{curve?.length||0} 点 · {sources[source]} {fit?.virtual&&' · 虚拟扫描，仅供演练'}</dd>
        </dl>
        {unavailable&&<p role="alert">所选曲线不可用，请返回上一步选择来源或「暂不标定」。</p>}
        <label><input type="checkbox" checked={sync} disabled={busy} onChange={e=>toggle(e.target.checked)}/> 保存后立即应用到板卡 RAM（本次通电生效，不写 Flash）</label>
        <p>{!sync?'只保存至本机。':!curve?.length?'没有制动曲线，将保留板卡原值。':!params?'当前未读取板卡，将先保存在本机，连接后可从顶栏同步。':'仅应用制动曲线。相电流与 OUT1 上限可在顶栏另行核对。'}</p>
      </section>
      <div className="setup-actions">
        <button disabled={busy} onClick={()=>go(2)}>← 上一步</button>
        <button className="studio-btn-primary" disabled={busy||!name.trim()||duplicate||unavailable} onClick={finish}>完成并进入试验台</button>
      </div>
    </div>;
  }
  return <>
    <div className="mw-cards">{cards.map(([id,title,status])=>
      <button key={id} aria-pressed={kind===id} onClick={()=>select(id)} disabled={busy}><b>{title}</b><span>{status}</span></button>)}</div>
    {!params&&<p className="mw-advice">{session.error||'从顶栏连接板卡后可操作。也可以跳过校准，先保存方案。'}</p>}
    {kind==='brake'?<BrakeCalibration session={{...session,busy}} data={data} dark={dark} run={run}/>:
      <AxisIdentification session={{...session,busy}} kind={kind} records={records} run={run}/>}
    <div className="setup-actions">
      <button disabled={busy} onClick={()=>go(1)}>← 上一步</button>
      <p>分项校准均可跳过，直接进入下一步。</p>
      <button className="studio-btn-primary" disabled={busy} onClick={()=>go(3)}>下一步：保存并启用 →</button>
    </div>
  </>;
}

// The backend gives adopted axis measurements priority over scan fits.
function effectiveKt(bench:Bench,data:CalibrationDraft) {
  const t=bench.transmission;
  if(t.measurement||data.source==='local')return t.effectiveKt;
  if(data.fit?.ktNmPerA&&!data.fit.virtual)return data.fit.ktNmPerA;
  const k=bench.jointModule.measuredKtNmPerA??bench.jointModule.ktNmPerA;
  return k!=null&&t.gain!=null?k*t.gain:null;
}
