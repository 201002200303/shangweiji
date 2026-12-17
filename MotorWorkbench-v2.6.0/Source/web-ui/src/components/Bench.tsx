import {useEffect,useMemo,useRef,useState} from 'react';
import type {ProductSelection, Session} from './session';
import {req} from '../api';
import {SearchableSelect} from './SearchableSelect';
import {fixtureOptions,type FactoryReference} from '../utils/catalog';
import {describeFixtureStrategy} from '../utils/engineering';
import {
  DEFAULT_BRAKE_ID, describeBrakeProfile, getLastBrakeProfileId,
  listBrakeProfiles, type BrakeProfile
} from '../utils/brakeLibrary';
import {loadSetupDraft, saveSetupDraft, clearSetupDraft, type BrakeChoice} from '../utils/setupDraft';

export type Module={catalog?:FactoryReference|null;kind:string;peakTorqueNm?:number;peakCurrentA?:number;id:string;model:string;gearRatio:number|null;ratedTorqueNm:number|null;ratedCurrentA:number|null;ktNmPerA:number|null;measuredKtNmPerA:number|null;dataSource:string;measuredSource?:string;canAngleAlreadyDivided:boolean};
type Context={
 fixtureId?:string|null;
 moduleName:string;gearboxName:string;sensorName:string;sensorRangeNm:number|null;brakeName:string;brakeRatedNm:number|null;customKtNmPerA:number|null;
 moduleId:string;mode:string;dutId:string;externalRatio:number|null;efficiency:number|null;dutRatedTorqueNm:number|null;torqueSensorLocation:string;customRatio:number|null;customRated:number|null;divided:boolean|null};
export type Bench={fixtureKey:string;presetName?:string;context:Context;jointModule:Module;transmission:{measurement?:unknown;origin?:string;gain?:number|null;dut?:Module;mode:string;externalRatio:number|null;effectiveRatedTorqueNm:number|null;effectiveKt:number|null;calibratedKtNmPerA:number|null;nominalFF:number|null;ratedReference:number|null;totalRatio:number|null;outputFactor:number|null};suggested:{scale:number|null;ff:number|null;loads:string|null;[key:string]:number|string|null}};
export const resolve=(args?:object)=>req<{bench:Bench}>('/api/bench',args?{method:'POST',body:JSON.stringify(args)}:undefined).then(r=>r.bench);
const fmt=(n:number|null)=>n==null?'未知':Number(n.toPrecision(6));
function blankFixture(d:Context):Context {
  return {...d,fixtureId:null,moduleId:'custom',moduleName:'',customKtNmPerA:null,customRatio:null,customRated:null,divided:null,
    mode:'direct',dutId:'',gearboxName:'',externalRatio:null,efficiency:null,dutRatedTorqueNm:null,torqueSensorLocation:'after_dut'};
}
export function label(b:Bench){const t=b.transmission;return (b.jointModule.model||'未知模组')+' · '+(t.mode==='direct'?'直连':'→ '+(t.dut?.model||b.context.gearboxName||'减速箱')+(t.externalRatio==null?'':' ×'+t.externalRatio))}

export type FixtureStepResult = {
  brakeChoice: BrakeChoice;
  brakeProfile: BrakeProfile | null;
  isUnknownProduct: boolean;
  previousContext: Context | null;
  previousPresetName?: string;
};

export function FixtureForm({session,bench,product,fresh,next}:{
  session:Session;bench:Bench;product?:ProductSelection;fresh:boolean;next:(res:FixtureStepResult)=>void
}) {
  const cached = useRef(loadSetupDraft()).current;
  const previousContext = useRef<Context>(cached?.previousContext ?? bench.context).current;
  const previousPresetName = useRef<string>(cached?.previousPresetName ?? session.preset?.name ?? '').current;
  const brakeList = useMemo(() => listBrakeProfiles(), []);

  const [brakeChoice, setBrakeChoice] = useState<BrakeChoice>(() => cached?.brakeChoice ?? 'library');
  const [brakeProfileId, setBrakeProfileId] = useState<string>(() => cached?.brakeProfileId || getLastBrakeProfileId() || DEFAULT_BRAKE_ID);
  const [newBrakeName, setNewBrakeName] = useState<string>(() => cached?.newBrakeName || '');
  const [newBrakeRatedNm, setNewBrakeRatedNm] = useState<number|null>(() => cached?.newBrakeRatedNm ?? 400);

  const [modules,list]=useState<Module[]>([]);
  const [custom,setCustom]=useState(() => cached ? cached.custom : (product?.id==='custom'||(!fresh&&bench.context.moduleId==='custom')));
  const [d,edit]=useState<Context>(()=>{
    if(cached?.context) return cached.context;
    if(!fresh) return bench.context;
    const empty=blankFixture(bench.context);
    if(product?.kind==='gearbox') return {...empty,mode:'series_gearbox',dutId:product.id};
    return {...empty,moduleId:product?.id||'custom'};
  });
  const [preview,show]=useState<Bench>();
  const [err,error]=useState('');
  const [saving,wait]=useState(false);

  const selectedBrake = brakeList.find(b => b.id === brakeProfileId) || brakeList[0];

  // Auto-cache wizard draft ONLY (never mutates brakeLibrary or backend until final commit)
  useEffect(() => {
    const pendingBrake: BrakeProfile | null = brakeChoice === 'new'
      ? {
          id: cached?.pendingBrake?.id || ('brake-' + Date.now()),
          name: newBrakeName.trim() || `${newBrakeRatedNm || 400} N·m 磁粉制动器`,
          ratedNm: newBrakeRatedNm,
          feedforward: [],
          updatedAt: ''
        }
      : null;
    saveSetupDraft({
      step: 1,
      custom,
      brakeChoice,
      brakeProfileId,
      newBrakeName,
      newBrakeRatedNm,
      pendingBrake,
      previousContext,
      previousPresetName,
      context: d,
      name: cached?.name || '',
      note: cached?.note || ''
    });
  }, [custom, brakeChoice, brakeProfileId, newBrakeName, newBrakeRatedNm, d, cached, previousContext]);

  useEffect(()=>{
    let live=true;
    req<{modules:Module[]}>('/api/modules').then(r=>{if(live)list(r.modules)}).catch(e=>session.notify(e.message,true));
    return ()=>{live=false};
  },[session.notify]);

  useEffect(()=>{
    let live=true;
    show(undefined);
    resolve({context:d,newFixture:fresh}).then(b=>{if(live){show(b);error('')}}).catch(e=>{if(live)error(e.message)});
    return ()=>{live=false};
  },[d,fresh]);

  const p=modules.find(x=>x.id===d?.moduleId),t=preview?.transmission;
  const options=useMemo(()=>fixtureOptions(modules),[modules]);
  const number=(key:'externalRatio'|'efficiency'|'dutRatedTorqueNm'|'customRatio'|'customRated'|'customKtNmPerA'|'sensorRangeNm'|'brakeRatedNm',name:string)=>
    <label>{name}<input aria-label={name} type="number" step="any" placeholder="可留空" value={d?.[key]??''} onChange={e=>edit({...d!,[key]:e.target.value===''?null:+e.target.value})}/></label>;

  function resetForm() {
    clearSetupDraft();
    setCustom(false);
    setBrakeChoice('library');
    setBrakeProfileId(DEFAULT_BRAKE_ID);
    setNewBrakeName('');
    setNewBrakeRatedNm(400);
    edit(blankFixture(previousContext));
    session.notify('已重置装夹表单');
  }

  async function save(){
    wait(true);
    try {
      let chosenProfile: BrakeProfile | null = null;
      let brakeName = d.brakeName;
      let brakeRatedNm = d.brakeRatedNm;
      if (brakeChoice === 'library' && selectedBrake) {
        chosenProfile = selectedBrake;
        brakeName = selectedBrake.name;
        brakeRatedNm = selectedBrake.ratedNm;
      } else if (brakeChoice === 'new') {
        const cleanName = newBrakeName.trim() || `${newBrakeRatedNm || 400} N·m 磁粉制动器`;
        // Keep new brake purely in memory/draft until Step 3 Finish (zero residue if abandoned!)
        chosenProfile = {
          id: cached?.pendingBrake?.id || ('brake-' + Date.now()),
          name: cleanName,
          ratedNm: newBrakeRatedNm,
          feedforward: [],
          updatedAt: ''
        };
        brakeName = chosenProfile.name;
        brakeRatedNm = chosenProfile.ratedNm;
      } else {
        brakeName = '无制动器（仅开环）';
        brakeRatedNm = null;
      }
      const finalCtx: Context = { ...d, brakeName, brakeRatedNm };
      await resolve({context:finalCtx,save:true,newFixture:fresh});
      await session.refresh();
      next({ brakeChoice, brakeProfile: chosenProfile, isUnknownProduct: custom, previousContext, previousPresetName });
    } catch(e:any){error(e.message)} finally {wait(false)}
  }

  function changeMode(unknown:boolean){
    setCustom(unknown);
    edit({...d,moduleId:'custom',moduleName:'',customRatio:null,customKtNmPerA:null,customRated:null,divided:null});
  }

  const brakeCurveCount = brakeChoice === 'library'
    ? (selectedBrake?.feedforward.length || (selectedBrake?.isDefault ? (session.params?.feedforward.length ?? 0) : 0))
    : 0;
  const strategy = preview && t
    ? describeFixtureStrategy(t.effectiveKt, t.origin, brakeCurveCount, t.mode, t.totalRatio)
    : null;

  return <>
    <div className="mw-cards fixture-modes">
      <button aria-pressed={!custom} onClick={()=>custom&&changeMode(false)}><b>从产品库选择模组</b><span>支持直连或串联减速箱</span></button>
      <button aria-pressed={custom} onClick={()=>!custom&&changeMode(true)}><b>未知新产品 · 跳过选型直接标定</b><span>没有铭牌数据时可留空，下一步先标定电机 Kt</span></button>
    </div>
    <div className="setup-columns bench-panel">
      <section className="mw-panel">
        <div className="mw-row">
          <h2>1. 磁粉制动器（台架硬件）</h2>
          <button type="button" className="text-xs underline" style={{color:'var(--muted)'}} onClick={resetForm}>重置表单</button>
        </div>
        <label>选择磁粉制动器
          <select aria-label="选择磁粉制动器" value={brakeChoice==='library'?brakeProfileId:brakeChoice}
            onChange={e=>{
              const v=e.target.value;
              if(v==='new'||v==='none'){setBrakeChoice(v)}
              else{setBrakeChoice('library');setBrakeProfileId(v)}
            }}>
            {brakeList.map(b=><option key={b.id} value={b.id}>
              {b.name}（{describeBrakeProfile(b, session.params?.feedforward)}）
            </option>)}
            <option value="new">+ 新建 / 更换磁粉制动器（下一步扫点标定）</option>
            <option value="none">无制动器（仅开环电流/位置控制）</option>
          </select>
        </label>
        {brakeChoice==='new' && <div className="grid grid-cols-2 gap-2">
          <label>新制动器名称<input placeholder="例如：200 N·m 磁粉制动器" value={newBrakeName} onChange={e=>setNewBrakeName(e.target.value)}/></label>
          <label>制动器额定 N·m<input type="number" step="any" placeholder="例如 200" value={newBrakeRatedNm??''} onChange={e=>setNewBrakeRatedNm(e.target.value===''?null:+e.target.value)}/></label>
        </div>}

        <h2 className="hairline-t pt-3">2. 动力模组与传动</h2>
      {!custom&&<SearchableSelect label="动力模组" value={d.moduleId}
        options={options.filter(x=>x.kind!=='gearbox')} onSelect={moduleId=>edit({...d,moduleId,divided:null})}/>}
      {custom
        ? <div className="grid grid-cols-2 gap-2">
          <label className="col-span-2">模组型号或编号<input placeholder="可不填" value={d.moduleName??''} onChange={e=>edit({...d,moduleName:e.target.value})}/></label>
          {number('customRatio','内置减速比')}{number('customRated','动力额定 N·m')}
          {number('customKtNmPerA','模组输出 N·m/A（可选）')}
        </div>
        : <details className="rounded-md p-2 hairline">
          <summary className="cursor-pointer">模组库 · 标称 {fmt(p?.ktNmPerA??null)} N·m/A · 实测 {fmt(p?.measuredKtNmPerA??null)}</summary>
          <p className="my-2" style={{color:'var(--muted)'}}>{p?.dataSource} {p?.measuredSource}</p>
          {p?.catalog&&<p className="my-2">额定堵转 {p.ratedTorqueNm} N·m　{p.catalog.ratedRpm} rpm 转动 {p.catalog.rotationNm} N·m</p>}
        </details>}
      <label>传动方式<select aria-label="传动方式" value={d.mode} onChange={e=>edit({...d,mode:e.target.value,torqueSensorLocation:e.target.value==='direct'?'after_dut':d.torqueSensorLocation})}>
        <option value="direct">A · 模组直连传感器</option>
        <option value="series_gearbox">B · 模组串联减速箱</option></select></label>
      {d.mode!=='direct'&&<>
        <SearchableSelect label="外接减速箱或待测模组" value={d.dutId}
          options={[{value:'',label:'未指定 / 自定义减速箱'},...options]} onSelect={dutId=>edit({...d,dutId})}/>
        {!d.dutId&&<label>减速箱型号或编号<input placeholder="可不填" value={d.gearboxName??''} onChange={e=>edit({...d,gearboxName:e.target.value})}/></label>}
        <div className="grid grid-cols-2 gap-2">
          {!d.dutId&&<>{number('externalRatio','外接减速比')}{number('dutRatedTorqueNm','待测额定 N·m')}</>}
          {number('efficiency','估计效率 (0, 1]')}
          <label>扭矩传感器位置<select value={d.torqueSensorLocation} onChange={e=>edit({...d,torqueSensorLocation:e.target.value})}>
            <option value="after_dut">减速箱输出端</option><option value="before_dut">减速箱输入端</option></select></label>
        </div>
      </>}
      <label><input type="checkbox" checked={d.divided??p?.canAngleAlreadyDivided??true} onChange={e=>edit({...d,divided:e.target.checked})}/> CAN 角已折算至动力模组输出轴</label>
      </section>

      <section className="mw-panel">
        <h2>3. 扭矩传感器与策略预览</h2>
        {d.mode==='direct'&&<p>扭矩传感器位于模组输出端。</p>}
        <div className="grid grid-cols-2 gap-2">
          <label>扭矩传感器<input placeholder="型号或编号" value={d.sensorName??''} onChange={e=>edit({...d,sensorName:e.target.value})}/></label>
          {number('sensorRangeNm','传感器量程 N·m')}
        </div>
        {preview&&t&&strategy&&<div className="rounded-lg p-3 leading-6 tabular-nums space-y-1.5" style={{background:'var(--elevated)'}} data-bench-preview>
          <div>待测额定 <strong>{fmt(t.effectiveRatedTorqueNm)} N·m</strong> · 总速比 <strong>{fmt(t.totalRatio)}</strong> · 角度倍率 {fmt(preview.suggested.scale)}</div>
          <div>传感器端 · {t.origin} · <strong>{fmt(t.effectiveKt)} N·m/A</strong> · 前馈 {fmt(preview.suggested.ff)} A/(N·m)</div>
          <div className="hairline-t pt-1.5 text-xs space-y-1">
            <div><span style={{color:'var(--muted)'}}>堵转策略：</span>{strategy.stall}</div>
            <div><span style={{color:'var(--muted)'}}>带载转动：</span>{strategy.brake}</div>
          </div>
        </div>}
        {err&&<p className="text-orange-500">{err}</p>}
      </section>
    </div>
    <div className="setup-actions">
      <p>放弃时自动恢复原装夹，不会留下脏数据。</p>
      <button className="studio-btn-primary" disabled={saving||session.busy||!preview||(!custom&&d.moduleId==='custom')} onClick={save}>
        {brakeChoice==='new' ? '下一步：标定新磁粉制动器 →' : custom ? '下一步：标定电机 Kt →' : '下一步：确认并保存 →'}
      </button>
    </div>
  </>;
}
