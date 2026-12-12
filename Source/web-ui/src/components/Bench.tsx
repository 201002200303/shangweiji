import React,{useEffect,useState} from 'react';
import {req} from '../api';

type Module={id:string;model:string;gearRatio:number;ratedTorqueNm:number|null;ratedCurrentA:number|null;ktNmPerA:number|null;measuredKtNmPerA:number|null;dataSource:string;measuredSource?:string;canAngleAlreadyDivided:boolean};
type Context={moduleId:string;mode:string;dutId:string;externalRatio:number;efficiency:number;dutRatedTorqueNm:number;torqueSensorLocation:string;customRatio:number;customRated:number;divided:boolean|null};
export type Bench={context:Context;jointModule:Module;transmission:{dut?:Module;mode:string;externalRatio:number;effectiveRatedTorqueNm:number;effectiveKt:number|null;nominalFF:number;ratedReference:number;totalRatio:number;outputFactor:number};suggested:{scale:number;ff:number|null;loads:string;[key:string]:number|string|null}};
export const resolve=(args?:object)=>req<{bench:Bench}>('/api/bench',args?{method:'POST',body:JSON.stringify(args)}:undefined).then(r=>r.bench);
const fmt=(n:number|null)=>n==null?'待补':Number(n.toPrecision(6));
export function label(b:Bench){const t=b.transmission;return b.jointModule.model+' · '+(t.mode==='direct'?'直连':'→ '+(t.dut?.model||'减速箱')+' ×'+t.externalRatio)}
export function BenchButton(){
 const [saved,set]=useState<Bench>(),[d,edit]=useState<Context>(),[modules,list]=useState<Module[]>([]),[preview,show]=useState<Bench>(),[err,error]=useState(''),[kt,measure]=useState('');
 function load(){req<{modules:Module[]}>('/api/modules').then(r=>list(r.modules)).catch(e=>error(e.message));resolve().then(set).catch(e=>error(e.message))}
 useEffect(load,[]);
 useEffect(()=>{if(!d)return;let live=true;show(undefined);resolve({context:d}).then(b=>{if(live){show(b);error('')}}).catch(e=>{if(live)error(e.message)});return()=>{live=false}},[d]);
 const p=modules.find(x=>x.id===d?.moduleId),t=preview?.transmission;
 const options=modules.map(x=><option key={x.id} value={x.id}>{x.model}</option>);
 const number=(k:'externalRatio'|'efficiency'|'dutRatedTorqueNm'|'customRatio'|'customRated',name:string)=><label>{name} <input type="number" step="any" value={d?.[k]??''} onChange={e=>edit({...d!,[k]:+e.target.value})}/></label>;
 return <><button className="studio-btn rounded-full px-3 truncate max-w-[240px]" title={saved?label(saved):err} onClick={()=>{edit(saved?.context??{moduleId:modules[0]?.id,mode:'direct',dutId:'',externalRatio:1,efficiency:.9,dutRatedTorqueNm:10,torqueSensorLocation:'after_dut',divided:null,customRatio:1,customRated:1});measure('')}}>台架装夹<span className="hidden min-[1440px]:inline"> · {saved?label(saved):'设置'}</span></button>
 {d&&<aside role="dialog" aria-label="台架装夹" className="fixed top-[44px] bottom-0 right-0 border-l border-gray-500/30 z-50 w-[440px] max-w-full overflow-auto shadow-xl p-6 space-y-4 text-sm whitespace-normal [&_button]:px-3 [&_button]:py-1.5 [&_select]:rounded-md [&_select]:border [&_select]:border-gray-500/40 [&_option]:bg-[var(--surface)] [&_select]:p-2 [&_select]:bg-transparent [&_input]:bg-transparent [&_input]:rounded-md [&_input]:border-gray-500/40 [&_input]:border [&_input]:p-1 [&_label]:block" style={{background:'var(--surface)',color:'var(--ink)'}}>
 <button className="float-right studio-btn" onClick={()=>edit(undefined)}>关闭</button><h2 className="text-lg font-semibold">台架装夹</h2>
 <label>动力模组 <select value={d.moduleId} onChange={e=>{measure('');edit({...d,moduleId:e.target.value,divided:null})}}>{options}</select></label>
 {d.moduleId==='custom'&&<>{number('customRatio','内置减速比')}{number('customRated','动力额定 N·m')}</>}
 <p>动力额定 {preview?.jointModule.ratedTorqueNm??p?.ratedTorqueNm??'待补'} N·m · 输出扭矩常数 {p?.ktNmPerA??'未知'} N·m/A<br/>{p?.dataSource}</p>
 <label>实测覆盖 {p?.measuredKtNmPerA??'未设置'} {p?.measuredSource}<br/><input placeholder="N·m/A，留空恢复标称" value={kt} onChange={e=>measure(e.target.value)}/></label>
 <button className="studio-btn" onClick={()=>resolve({context:saved?.context,measure:true,measureId:d.moduleId,measured:kt.trim()?Number(kt):null}).then(()=>{load();edit({...d})}).catch(e=>error(e.message))}>单独保存此型号实测值</button>
 <label>连接 <select value={d.mode} onChange={e=>edit({...d,mode:e.target.value})}><option value="direct">直连</option><option value="series_gearbox">串联待测件</option></select></label>
 {d.mode!=='direct'&&<>
 <label>待测件 <select value={d.dutId} onChange={e=>edit({...d,dutId:e.target.value})}><option value="">手填减速箱</option>{options.filter(x=>x.key!=='custom')}</select></label>
 {!d.dutId&&<>{number('externalRatio','外接减速比')}{number('dutRatedTorqueNm','待测额定 N·m')}</>}
 {number('efficiency','估计效率 (0, 1]')}
 <label>扭矩测量位置 <select value={d.torqueSensorLocation} onChange={e=>edit({...d,torqueSensorLocation:e.target.value})}><option value="after_dut">待测件输出端</option><option value="before_dut">输入端，目标折算到传感器端</option></select></label></>}
 <label><input type="checkbox" checked={d.divided??p?.canAngleAlreadyDivided??true} onChange={e=>edit({...d,divided:e.target.checked})}/> CAN 角已折算至动力模组输出轴</label>
 {preview&&t&&<div className="rounded-lg p-4 leading-7 tabular-nums" style={{background:"var(--elevated)"}} data-bench-preview>待测额定 {t.effectiveRatedTorqueNm} N·m · 外接比 {t.externalRatio} · 总速比 {fmt(t.totalRatio)} · 角度倍率 {fmt(preview.suggested.scale)}<br/>传感器端 {fmt(t.effectiveKt)} N·m/A · 前馈 {fmt(preview.suggested.ff)} A/(N·m)<br/>标称估算 {fmt(t.nominalFF)} · 额定电流比折算 {fmt(t.ratedReference)}</div>}
 <p>{err}</p><button className="studio-btn-primary p-2" disabled={!preview} onClick={()=>resolve({context:d,save:true}).then(b=>{set(b);edit(undefined)}).catch(e=>error(e.message))}>保存装夹</button>
 <p>各试验单独导入，已编辑的参数保持原值。不会写板。</p></aside>}</>
}
