import {useEffect,useState} from 'react';
import type {ProductSelection, Session} from './session';
import {req} from '../api';

import {productName,type FactoryReference} from '../utils/catalog';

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


export function FixtureForm({session,bench,product,fresh,next}:{
  session:Session;bench:Bench;product?:ProductSelection;fresh:boolean;next:()=>void
}) {
  const [modules,list]=useState<Module[]>([]);
  const [custom,setCustom]=useState(product?.id==='custom'||(!fresh&&bench.context.moduleId==='custom'));
  const [d,edit]=useState<Context>(()=>{
    if(!fresh)return bench.context;
    const empty=blankFixture(bench.context);
    if(product?.kind==='gearbox')return {...empty,mode:'series_gearbox',dutId:product.id};
    return {...empty,moduleId:product?.id||'custom'};
  });
  const [preview,show]=useState<Bench>();
  const [err,error]=useState('');
  const [saving,wait]=useState(false);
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
  const options=(all:boolean)=>modules.filter(x=>x.id!=='custom'&&(all||x.kind!=='gearbox')).map(x=><option key={x.id} value={x.id}>{productName(x)+(modules.some(p=>p.id!==x.id&&p.model===x.model)?' · '+x.id:'')}</option>);
  const number=(key:'externalRatio'|'efficiency'|'dutRatedTorqueNm'|'customRatio'|'customRated'|'customKtNmPerA'|'sensorRangeNm'|'brakeRatedNm',name:string)=>
    <label>{name}<input aria-label={name} type="number" step="any" placeholder="可留空" value={d?.[key]??''} onChange={e=>edit({...d!,[key]:e.target.value===''?null:+e.target.value})}/></label>;

  async function save(){
    wait(true);
    try {
      await resolve({context:d,save:true,newFixture:fresh});
      await session.refresh();
      next();
    } catch(e:any){error(e.message)} finally {wait(false)}
  }
  function changeMode(unknown:boolean){
    setCustom(unknown);
    edit({...d,moduleId:'custom',moduleName:'',customRatio:null,customKtNmPerA:null,customRated:null,divided:null});
  }
  return <>
    <div className="mw-cards fixture-modes">
      <button aria-pressed={!custom} onClick={()=>custom&&changeMode(false)}><b>从产品库选择模组</b><span>支持直连或串联齿轮箱</span></button>
      <button aria-pressed={custom} onClick={()=>!custom&&changeMode(true)}><b>未知新产品 · 跳过选型直接标定</b><span>没有铭牌数据时可留空</span></button>
    </div>
    <div className="setup-columns bench-panel">
      <section className="mw-panel">
        <h2>动力与传动</h2>
      {!custom&&<label>动力模组<select aria-label="动力模组" value={d.moduleId} onChange={e=>edit({...d,moduleId:e.target.value,divided:null})}>
        <option value="custom" disabled>请选择模组</option>{options(false)}</select></label>}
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
          <p>型号实测值只对应动力端，双向辨识结果可在下一步按装夹采用。</p>
        </details>}
      <label>传动方式<select aria-label="传动方式" value={d.mode} onChange={e=>edit({...d,mode:e.target.value,torqueSensorLocation:e.target.value==='direct'?'after_dut':d.torqueSensorLocation})}>
        <option value="direct">A · 模组直连传感器</option>
        <option value="series_gearbox">B · 模组串联减速箱</option></select></label>
      {d.mode!=='direct'&&<>
        <label>外接减速箱或待测模组<select aria-label="外接减速箱" value={d.dutId} onChange={e=>edit({...d,dutId:e.target.value})}>
          <option value="">未指定 / 自定义减速箱</option>{options(true)}</select></label>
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
        <h2>传感器与制动器</h2>
        {d.mode==='direct'&&<p>扭矩传感器位于模组输出端。</p>}
        <div className="grid grid-cols-2 gap-2">
        <label>扭矩传感器<input placeholder="型号或编号" value={d.sensorName??''} onChange={e=>edit({...d,sensorName:e.target.value})}/></label>
        {number('sensorRangeNm','传感器量程 N·m')}
        <label>磁粉制动器<input placeholder="型号或编号" value={d.brakeName??''} onChange={e=>edit({...d,brakeName:e.target.value})}/></label>
        {number('brakeRatedNm','制动器额定 N·m')}
      </div>
      <p style={{color:'var(--muted)'}}>量程与额定值用于识别装夹，保护参数由「设备与保护」管理。</p>
      {preview&&t&&<div className="rounded-lg p-3 leading-6 tabular-nums" style={{background:'var(--elevated)'}} data-bench-preview>
        待测额定 {fmt(t.effectiveRatedTorqueNm)} N·m · 总速比 {fmt(t.totalRatio)} · 角度倍率 {fmt(preview.suggested.scale)}<br/>
        传感器端 · {t.origin} · {fmt(t.effectiveKt)} N·m/A · 前馈 {fmt(preview.suggested.ff)} A/(N·m)
      </div>}
      {err&&<p className="text-orange-500">{err}</p>}
      </section>
    </div>
    <div className="setup-actions">
      <p>下一步将保存本机装夹草稿，保留原方案。不会写入板卡。</p>
      <button className="studio-btn-primary" disabled={saving||session.busy||!preview||(!custom&&d.moduleId==='custom')} onClick={save}>
        下一步：校准与验证 →
      </button>
    </div>
  </>;
}
