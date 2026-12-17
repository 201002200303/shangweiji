import {useEffect,useLayoutEffect,useRef,useState} from 'react';
import {ArrowLeft} from 'lucide-react';
import {api} from '../api';
import {ffKey, freshName} from '../utils/bench';
import {describeFixtureStrategy, num} from '../utils/engineering';
import {listBrakeProfiles, saveBrakeProfile, setLastBrakeProfileId, type BrakeProfile} from '../utils/brakeLibrary';
import {clearSetupDraft, loadSetupDraft, saveSetupDraft} from '../utils/setupDraft';
import {FixtureForm,label,resolve,type Bench,type FixtureStepResult} from './Bench';
import {AxisIdentification,useEvidence} from './AxisIdentification';
import {BrakeCalibration} from './BrakeCalibration';
import {useCalibrationDraft,type CalibrationDraft} from './useCalibrationDraft';
import type {Session,WizardMode} from './session';

type Props={session:Session;bench:Bench;mode:WizardMode;dark:boolean;exit:()=>void};
const steps=['装夹选型','校准与验证','确认并保存'];

export function SetupWizard({session,bench,mode,dark,exit}:Props) {
  const [step,go]=useState<1|2|3>(mode.start);
  const [fresh,setFresh]=useState(mode.start===1);
  const [exitPrompt,setExitPrompt]=useState(false);
  const [rollingBack,setRollingBack]=useState(false);

  const [fixtureStep,setFixtureStep]=useState<FixtureStepResult>(()=>{
    const d=loadSetupDraft();
    const profiles=listBrakeProfiles();
    const bp=d?.brakeChoice==='new'
      ? (d.pendingBrake ?? null)
      : d?.brakeChoice==='library'
        ? (profiles.find(p=>p.id===d.brakeProfileId)||profiles[0])
        : null;
    return {
      brakeChoice: d?.brakeChoice ?? 'library',
      brakeProfile: bp,
      isUnknownProduct: d?.custom ?? (bench.context.moduleId==='custom'),
      previousContext: d?.previousContext ?? bench.context,
      previousPresetName: d?.previousPresetName ?? session.preset?.name ?? ''
    };
  });

  const page=useRef<HTMLDivElement>(null);
  useLayoutEffect(()=>{page.current?.scrollTo(0,0)},[step]);

  useEffect(()=>{
    const d=loadSetupDraft();
    if(d && d.step!==step) saveSetupDraft({...d, step});
  },[step]);

  async function abandonDraft() {
    if (session.busy) {
      session.notify('台架活动进行中，请先停止后再放弃草稿', true);
      return;
    }
    setRollingBack(true);
    try {
      const prev = fixtureStep.previousContext;
      const prevPreset = fixtureStep.previousPresetName;
      if (prevPreset && session.presets.some(p => p.name === prevPreset)) {
        await api.applyPreset(prevPreset);
        await session.refresh();
      } else if (prev) {
        await resolve({ context: prev, save: true });
        await session.refresh();
      }
      clearSetupDraft();
      setExitPrompt(false);
      exit();
      session.notify('已放弃草稿并恢复原装夹');
    } catch (e: any) {
      session.notify('恢复原装夹失败（草稿已保留）：' + e.message, true);
    } finally {
      setRollingBack(false);
    }
  }

  return <div className="setup-page" ref={page}>
    <div className="setup-inner">
      <div className="mw-row">
        <button className="flex items-center gap-2" disabled={rollingBack} onClick={()=>setExitPrompt(v=>!v)}><ArrowLeft size={15}/> 返回试验台</button>
        <ol aria-label="装夹进度">{steps.map((name,i)=>
          <li key={name} aria-current={step===i+1?'step':undefined}><b>{i+1}</b>{name}</li>)}</ol>
      </div>
      {exitPrompt && <div className="rounded-lg p-3 flex flex-wrap items-center justify-between gap-2 text-xs hairline" style={{background:'var(--elevated)'}}>
        <span>当前装夹尚未保存，请选择退出方式：</span>
        <div className="flex flex-wrap items-center gap-2">
          <button className="studio-btn-primary px-3 py-1.5 text-xs" disabled={rollingBack} onClick={()=>{setExitPrompt(false);exit();session.notify('已暂存草稿，可随时从顶栏继续')}}>暂存草稿并返回</button>
          <button className="studio-btn px-3 py-1.5 text-xs" disabled={rollingBack} onClick={abandonDraft}>{rollingBack?'恢复中…':'放弃并恢复原装夹'}</button>
          <button className="px-2 py-1.5 text-xs underline" style={{color:'var(--muted)'}} disabled={rollingBack} onClick={()=>setExitPrompt(false)}>留在此页</button>
        </div>
      </div>}
      <div className="mw-row"><h1>{steps[step-1]}</h1>{step>1&&<span>{label(bench)} · 有效 Kt {num(bench.transmission.effectiveKt)} N·m/A</span>}</div>
      {step===1?<FixtureForm session={session} bench={bench} fresh={fresh} product={mode.product}
        next={(res)=>{
          setFixtureStep(res);
          setFresh(false);
          // 90% daily path: existing brake + known product -> go straight to Step 3 (Confirm & Save)!
          if (res.brakeChoice !== 'new' && !res.isUnknownProduct) go(3);
          else go(2);
        }}/>:
        <CalibrationSteps key={bench.fixtureKey} session={session} bench={bench} dark={dark} step={step} go={go} exit={exit} fixtureStep={fixtureStep}/>}
    </div>
  </div>;
}

function CalibrationSteps({session,bench,dark,step,go,exit,fixtureStep}:Omit<Props,'mode'>&{
  step:2|3;go:(step:1|2|3)=>void;fixtureStep:FixtureStepResult
}) {
  const {state,notify,params}=session;
  const data=useCalibrationDraft(session,bench.fixtureKey);
  const records=useEvidence(bench.fixtureKey,state,notify);
  const usableFit=data.fit?.ktNmPerA&&!data.fit.virtual;
  const motorReady=records.evidence?.motor.selected||bench.transmission.calibratedKtNmPerA||usableFit;
  const needNewBrake=fixtureStep.brakeChoice==='new';
  const needMotorCal=fixtureStep.isUnknownProduct && !motorReady && !bench.transmission.effectiveKt;

  // Single source of truth for the brake curve: fresh scan -> maintenance active preset -> Brake Library profile -> default board curve
  const scanActive = !!state.scanId && !!(state.scanCurve?.length);
  const preserveLocalPreset = !scanActive && fixtureStep.brakeChoice === 'library' && !!session.preset?.feedforward?.length &&
    (!fixtureStep.brakeProfile?.feedforward?.length || fixtureStep.brakeProfile.isDefault);
  const brakeCurve = (() => {
    if (fixtureStep.brakeChoice === 'none') return [];
    if (scanActive) return state.scanCurve!;
    if (fixtureStep.brakeChoice === 'new') return [];
    if (preserveLocalPreset) return session.preset!.feedforward;
    const bp = fixtureStep.brakeProfile;
    if (bp?.feedforward?.length) return bp.feedforward;
    if (bp?.isDefault && params?.feedforward?.length) return params.feedforward;
    return [];
  })();

  const brakeCurveSourceLabel = fixtureStep.brakeChoice === 'none'
    ? '无制动器（仅开环）'
    : scanActive
      ? '本次自动扫点'
      : preserveLocalPreset
        ? `当前方案 · ${session.preset!.name}`
        : fixtureStep.brakeProfile?.feedforward?.length
          ? `制动器库 · ${fixtureStep.brakeProfile.name}`
          : fixtureStep.brakeProfile?.isDefault && params?.feedforward?.length
            ? `默认制动器（复用台架 ${params.feedforward.length} 点）`
            : '待扫点标定';

  const [kind,select]=useState<'brake'|'motor'>(()=>(needNewBrake ? 'brake' : needMotorCal ? 'motor' : 'brake'));
  const [pending,wait]=useState(false);
  const busy=session.busy||pending;

  async function run(action:()=>Promise<void>){
    wait(true);
    try {await action()} catch(e:any){notify(e.message,true)} finally {wait(false)}
  }

  const cards=[
    ['brake','① 磁粉制动器特性 (V → N·m)',
      fixtureStep.brakeChoice==='none' ? '已选无制动器' :
      needNewBrake && !scanActive ? '待扫点标定' :
      brakeCurve.length ? `已就绪（${brakeCurve.length} 点）` : '待标定'],
    ['motor','② 电机与传动 Kt (A → N·m)',
      motorReady ? '已实测' :
      bench.transmission.effectiveKt ? '已用产品标称' : '待标定（未知产品）']
  ] as const;

  const [name,rename]=useState(()=>{
    const base=label(bench).replace(' · ',' ');
    return session.preset?.name||(session.presets.some(p=>p.name.toLowerCase()===base.toLowerCase())?freshName(session.presets,base):base);
  });
  const [note,annotate]=useState(session.preset?.note||'');
  const [sync,toggle]=useState(true);
  const {fit,fields,sensor}=data;
  const local=session.preset;
  const duplicate=session.presets.some(p=>p!==local&&p.name.toLowerCase()===name.trim().toLowerCase());

  async function finish() {
    if(!name.trim()||duplicate||busy)return;
    await run(async()=>{
      const config=params??local;
      const {currentA,...scan}=fields;
      const saveSource = fixtureStep.brakeChoice==='none'
        ? 'empty'
        : scanActive
          ? 'scan'
          : preserveLocalPreset && local
            ? 'local'
            : brakeCurve.length
              ? (params && ffKey(params.feedforward)===ffKey(brakeCurve) ? 'board' : 'library')
              : 'empty';
      const result=await api.savePreset({
        name:name.trim(),note,source:saveSource,sourceName:saveSource==='local'?local?.name:undefined,
        scanId:saveSource==='scan'?state.scanId:undefined,
        ...(saveSource==='board'?{bootId:state.bootId!,connectionId:state.connectionId!}:{}),
        ...sensor,...scan,maxCurrentA:currentA,feedforward:brakeCurve,
        dacLimitMv:config?.dacLimitMv,kpX100:config?.kpX100,kiX100:config?.kiX100,kdX100:config?.kdX100
      });
      // Atomic commit to Brake Library ONLY upon final Save!
      if (fixtureStep.brakeChoice !== 'none' && fixtureStep.brakeProfile) {
        if (fixtureStep.brakeChoice === 'new' || scanActive) {
          saveBrakeProfile({
            ...fixtureStep.brakeProfile,
            feedforward: brakeCurve,
            updatedAt: new Date().toISOString()
          });
        } else {
          setLastBrakeProfileId(fixtureStep.brakeProfile.id);
        }
      }
      const saved=result.presets.find(p=>p.name===result.activePreset);
      const table=saved?.feedforward;
      let message='已保存并启用「'+result.activePreset+'」';
      let warning=false;
      if(sync&&table?.length){
        if(!params||!state.connected)message+=' · 待连接后自动同步';
        else if(ffKey(params.feedforward)===ffKey(table))message+=' · 制动曲线已一致';
        else if(await session.commit({feedforward:table}))message+=' · 已同步制动曲线至台架 RAM';
        else {message+=' · RAM 同步未确认，请从顶栏重新读取并核对';warning=true}
      }
      clearSetupDraft();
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
    const strat=describeFixtureStrategy(kt, bench.transmission.origin, brakeCurve.length, bench.transmission.mode, bench.transmission.totalRatio);
    return <div className="setup-save">
      <section className="mw-panel bench-panel">
        <label>方案名称<input value={name} onChange={e=>rename(e.target.value)} disabled={busy}/></label>
        {duplicate&&<p role="alert">已有同名方案，请换一个名称。</p>}
        {local&&name.trim().toLowerCase()===local.name.toLowerCase()&&<p>将更新当前方案。</p>}
        <label>备注（可选）<input value={note} onChange={e=>annotate(e.target.value)} disabled={busy}/></label>
        <dl className="scheme-summary">
          <dt>物理装夹</dt><dd>{label(bench)} · 总速比 {bench.transmission.totalRatio ? num(bench.transmission.totalRatio,2)+':1' : '未指定'}</dd>
          <dt>磁粉制动器</dt><dd>{bench.context.brakeName||'默认制动器'} · {brakeCurveSourceLabel}{fit?.virtual&&'（虚拟扫描）'}</dd>
          <dt>有效 Kt</dt><dd>{kt==null?'尚未标定（仅开环）':num(kt,2)+' N·m/A · '+(bench.transmission.origin||'产品标称')}</dd>
          <dt>堵转策略</dt><dd>{strat.stall}</dd>
          <dt>带载转动</dt><dd>{strat.brake}</dd>
        </dl>
        {fixtureStep.brakeChoice!=='none'&&<>
          <label><input type="checkbox" checked={sync} disabled={busy} onChange={e=>toggle(e.target.checked)}/> 保存后将制动器曲线同步至台架 RAM</label>
          {sync&&(!brakeCurve.length||!params)&&<p className="text-xs" style={{color:'var(--muted)'}}>{!brakeCurve.length?'当前无制动曲线，保留板卡原值。':'未连接板卡，仅保存到本机。'}</p>}
        </>}
        <div className="hairline-t pt-2.5 flex justify-between items-center text-xs">
          <span style={{color:'var(--muted)'}}>需要抽检精度、重标制动器或实测电机 Kt？</span>
          <button type="button" className="underline" disabled={busy} onClick={()=>go(2)}>进入校准与验证 ›</button>
        </div>
      </section>
      <div className="setup-actions">
        <button disabled={busy} onClick={()=>go(1)}>← 修改装夹</button>
        <button className="studio-btn-primary" disabled={busy||!name.trim()||duplicate} onClick={finish}>完成并进入试验台</button>
      </div>
    </div>;
  }

  const ktNow=effectiveKt(bench,data);
  const nextLabel = needNewBrake && !brakeCurve.length
    ? '跳过制动器标定，保存方案 →'
    : fixtureStep.isUnknownProduct && !ktNow
      ? '跳过标定，仅保存空白草稿 →'
      : '下一步：确认并保存 →';

  return <>
    <div className="mw-cards" style={{gridTemplateColumns:'repeat(2,minmax(0,1fr))'}}>{cards.map(([id,title,status])=>
      <button key={id} aria-pressed={kind===id} onClick={()=>select(id)} disabled={busy}><b>{title}</b><span>{status}</span></button>)}</div>
    {!params&&<p className="mw-advice">{session.error||'连接板卡后可校准。'}</p>}
    {kind==='brake'
      ? <BrakeCalibration session={{...session,busy}} bench={bench} data={data} dark={dark} run={run}
          brakeCurve={brakeCurve} brakeCurveSourceLabel={brakeCurveSourceLabel} isFreshScan={scanActive}
          needNewBrake={needNewBrake} brakeChoice={fixtureStep.brakeChoice} isUnknownProduct={fixtureStep.isUnknownProduct}/>
      : <AxisIdentification session={{...session,busy}} kind="motor" records={records} run={run}/>}
    <details className="mw-panel mt-3">
      <summary className="cursor-pointer text-xs font-medium" style={{color:'var(--muted)'}}>
        高级：动态响应辨识（可选 · 仅高频正弦堵转需要相位补偿时使用）
      </summary>
      <div className="pt-3">
        <AxisIdentification session={{...session,busy}} kind="dynamic" records={records} run={run}/>
      </div>
    </details>
    <div className="setup-actions">
      <button disabled={busy} onClick={()=>go(1)}>← 上一步</button>
      <p>{needNewBrake && !brakeCurve.length ? '请先完成新制动器扫点标定。' : fixtureStep.isUnknownProduct && !ktNow ? '未知产品请先测出电机 Kt。' : '校准完成，可直接保存。'}</p>
      <button className="studio-btn-primary" disabled={busy} onClick={()=>go(3)}>{nextLabel}</button>
    </div>
  </>;
}

// The backend gives adopted axis measurements priority over scan fits.
function effectiveKt(bench:Bench,data:CalibrationDraft) {
  const t=bench.transmission;
  if(t.measurement)return t.effectiveKt;
  if(data.fit?.ktNmPerA&&!data.fit.virtual)return data.fit.ktNmPerA;
  const k=bench.jointModule.measuredKtNmPerA??bench.jointModule.ktNmPerA;
  return k!=null&&t.gain!=null?k*t.gain:null;
}
