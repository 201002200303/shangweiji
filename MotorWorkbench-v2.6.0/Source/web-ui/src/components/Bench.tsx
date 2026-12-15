import React,{useEffect,useState} from 'react';
import {req} from '../api';

type Module={id:string;model:string;gearRatio:number|null;ratedTorqueNm:number|null;ratedCurrentA:number|null;ktNmPerA:number|null;measuredKtNmPerA:number|null;dataSource:string;measuredSource?:string;canAngleAlreadyDivided:boolean};
type Context={
 moduleName:string;gearboxName:string;sensorName:string;sensorRangeNm:number|null;brakeName:string;brakeRatedNm:number|null;customKtNmPerA:number|null;
 moduleId:string;mode:string;dutId:string;externalRatio:number|null;efficiency:number|null;dutRatedTorqueNm:number|null;torqueSensorLocation:string;customRatio:number|null;customRated:number|null;divided:boolean|null};
export type Bench={context:Context;jointModule:Module;transmission:{dut?:Module;mode:string;externalRatio:number|null;effectiveRatedTorqueNm:number|null;effectiveKt:number|null;calibratedKtNmPerA:number|null;nominalFF:number|null;ratedReference:number|null;totalRatio:number|null;outputFactor:number|null};suggested:{scale:number|null;ff:number|null;loads:string|null;[key:string]:number|string|null}};
export const resolve=(args?:object)=>req<{bench:Bench}>('/api/bench',args?{method:'POST',body:JSON.stringify(args)}:undefined).then(r=>r.bench);
const fmt=(n:number|null)=>n==null?'未知':Number(n.toPrecision(6));
export function label(b:Bench){const t=b.transmission;return b.jointModule.model+' · '+(t.mode==='direct'?'直连':'→ '+(t.dut?.model||'减速箱')+(t.externalRatio==null?'':' ×'+t.externalRatio))}

type BenchProps = {
  revision: number;
  busy: boolean;
  onSaved: () => void;
  onError: (message: string) => void;
};

export function BenchButton({revision,busy,onSaved,onError}:BenchProps){
  const [saved,setSaved]=useState<Bench>();
  const [d,edit]=useState<Context>();
  const [modules,list]=useState<Module[]>([]);
  const [preview,show]=useState<Bench>();
  const [err,error]=useState('');
  const [kt,measure]=useState('');
  const [saving,setSaving]=useState(false);
  useEffect(()=>{
    let live=true;
    edit(undefined);
    setSaved(undefined);
    Promise.all([req<{modules:Module[]}>('/api/modules'),resolve()]).then(([result,bench])=>{
      if(live){list(result.modules);setSaved(bench)}
    }).catch(e=>{if(live)onError(e.message)});
    return ()=>{live=false};
  },[revision,onError]);
  useEffect(()=>{
    if(!d)return;
    let live=true;
    show(undefined);
    resolve({context:d}).then(b=>{if(live){show(b);error('')}}).catch(e=>{if(live)error(e.message)});
    return()=>{live=false};
  },[d]);
  const p=modules.find(x=>x.id===d?.moduleId),t=preview?.transmission;
  const options=modules.map(x=><option key={x.id} value={x.id}>{x.id==='custom'?'未指定 / 自定义（可留空）':x.model}</option>);
  const number=(key:'externalRatio'|'efficiency'|'dutRatedTorqueNm'|'customRatio'|'customRated'|'customKtNmPerA'|'sensorRangeNm'|'brakeRatedNm',name:string)=>
    <label>{name}<input aria-label={name} type="number" step="any" placeholder="可留空" value={d?.[key]??''} onChange={e=>edit({...d!,[key]:e.target.value===''?null:+e.target.value})}/></label>;
  async function save(moduleOnly=false){
    if(!d||!saved)return;
    setSaving(true);
    try{
      if(moduleOnly){
        await resolve({context:saved.context,measure:true,measureId:d.moduleId,measured:kt.trim()?Number(kt):null});
        list((await req<{modules:Module[]}>('/api/modules')).modules);
        edit({...d});
        measure('');
      }else{
        setSaved(await resolve({context:d,save:true}));
        edit(undefined);
        onSaved();
      }
    }catch(e){error(e instanceof Error?e.message:String(e))}
    finally{setSaving(false)}
  }
  return <>
    <button className="studio-btn h-[28px] px-2" title={saved?label(saved):'载入装夹'} disabled={!saved||saving}
      onClick={()=>{edit(saved?.context);measure('')}}>台架装夹</button>
    {d&&<aside role="dialog" aria-label="台架装夹" className="bench-panel fixed bottom-0 right-0 hairline-l z-50 w-[460px] max-w-full overflow-auto shadow-xl px-5 py-4 space-y-4 text-xs whitespace-normal"
      style={{top:'var(--toolbar-height)',background:'var(--surface)',color:'var(--ink)'}}>
      <div className="flex justify-between items-center">
        <h2 className="text-sm font-semibold">台架方案 · 装夹信息</h2>
        <button className="studio-btn px-2 py-1" onClick={()=>edit(undefined)}>关闭</button>
      </div>
      <p style={{color:'var(--muted)'}}>型号和规格可留空。用传感器扭矩与模组反馈相电流即可标定。未知项不参与理论换算。</p>
      <label>动力模组<select aria-label="动力模组" value={d.moduleId} onChange={e=>{measure('');edit({...d,moduleId:e.target.value,divided:null})}}>{options}</select></label>
      {d.moduleId==='custom'
        ? <div className="grid grid-cols-2 gap-2">
          <label className="col-span-2">模组型号或编号<input placeholder="可不填" value={d.moduleName??''} onChange={e=>edit({...d,moduleName:e.target.value})}/></label>
          {number('customRatio','内置减速比')}{number('customRated','动力额定 N·m')}
          {number('customKtNmPerA','模组输出 N·m/A（可选）')}
        </div>
        : <details className="rounded-md p-2 hairline">
          <summary className="cursor-pointer">模组库 · 标称 {fmt(p?.ktNmPerA??null)} N·m/A · 实测 {fmt(p?.measuredKtNmPerA??null)}</summary>
          <p className="my-2" style={{color:'var(--muted)'}}>{p?.dataSource} {p?.measuredSource}</p>
          <label>全局实测值 · 仅动力模组输出端，不含外接减速箱
            <input type="number" step="any" placeholder="N·m/A，留空恢复标称" value={kt} onChange={e=>measure(e.target.value)}/>
          </label>
          <button className="studio-btn px-2 py-1 mt-2" disabled={busy||saving} onClick={()=>save(true)}>单独保存此型号实测值</button>
        </details>}
      <label>传动方式<select aria-label="传动方式" value={d.mode} onChange={e=>edit({...d,mode:e.target.value})}>
        <option value="direct">A · 模组直连传感器</option>
        <option value="series_gearbox">B · 模组串联减速箱</option></select></label>
      {d.mode!=='direct'&&<>
        <label>外接减速箱或待测模组<select aria-label="外接减速箱" value={d.dutId} onChange={e=>edit({...d,dutId:e.target.value})}>
          <option value="">未指定 / 自定义减速箱</option>{options.filter(x=>x.key!=='custom')}</select></label>
        {!d.dutId&&<label>减速箱型号或编号<input placeholder="可不填" value={d.gearboxName??''} onChange={e=>edit({...d,gearboxName:e.target.value})}/></label>}
        <div className="grid grid-cols-2 gap-2">
          {!d.dutId&&<>{number('externalRatio','外接减速比')}{number('dutRatedTorqueNm','待测额定 N·m')}</>}
          {number('efficiency','估计效率 (0, 1]')}
          <label>扭矩传感器位置<select value={d.torqueSensorLocation} onChange={e=>edit({...d,torqueSensorLocation:e.target.value})}>
            <option value="after_dut">减速箱输出端</option><option value="before_dut">减速箱输入端</option></select></label>
        </div>
      </>}
      <label><input type="checkbox" checked={d.divided??p?.canAngleAlreadyDivided??true} onChange={e=>edit({...d,divided:e.target.checked})}/> CAN 角已折算至动力模组输出轴</label>
      <div className="grid grid-cols-2 gap-2">
        <label>扭矩传感器<input placeholder="型号或编号" value={d.sensorName??''} onChange={e=>edit({...d,sensorName:e.target.value})}/></label>
        {number('sensorRangeNm','传感器量程 N·m')}
        <label>磁粉制动器<input placeholder="型号或编号" value={d.brakeName??''} onChange={e=>edit({...d,brakeName:e.target.value})}/></label>
        {number('brakeRatedNm','制动器额定 N·m')}
      </div>
      <p style={{color:'var(--muted)'}}>量程与额定值用于识别装夹，保护参数由「设备与安全」管理。</p>
      {preview&&t&&<div className="rounded-lg p-3 leading-6 tabular-nums" style={{background:'var(--elevated)'}} data-bench-preview>
        待测额定 {fmt(t.effectiveRatedTorqueNm)} N·m · 总速比 {fmt(t.totalRatio)} · 角度倍率 {fmt(preview.suggested.scale)}<br/>
        传感器端{t.calibratedKtNmPerA!=null?'实测':'估算'} {fmt(t.effectiveKt)} N·m/A · 前馈 {fmt(preview.suggested.ff)} A/(N·m)
      </div>}
      {err&&<p className="text-orange-500">{err}</p>}
      <button className="studio-btn-primary py-2 w-full" disabled={!preview||busy||saving} onClick={()=>save()}>保存装夹</button>
      <p className="leading-5" style={{color:'var(--muted)'}}>变更装夹会建立未标定草稿，原方案保留。请在标定向导中保存新方案。试验包参数需手动导入，板卡参数保持原值。</p>
    </aside>}
  </>
}
