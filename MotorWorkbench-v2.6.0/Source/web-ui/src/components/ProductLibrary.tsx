import React,{useEffect,useState} from 'react';
import {Database,Search,Plus,Star} from 'lucide-react';
import type {Module} from './Bench';
import {req} from '../api';
import {workspace} from '../utils/workspace';

const fmt=(x?:number|null)=>x==null?'—':String(x);
const hint={color:'var(--muted)'};
const control="studio-btn px-3 py-2";
const primary="studio-btn-primary px-4 py-2";
const input="studio-input w-full px-3 py-2 mt-1";
const names={module:'关节模组',gearbox:'齿轮箱'};
type Kind=keyof typeof names;
const fields=[['gearRatio','减速比'],['ratedTorqueNm','额定扭矩 N·m'],['peakTorqueNm','峰值扭矩 N·m'],['ktNmPerA','标称系数 N·m/A'],['ratedCurrentA','额定相电流 A'],['peakCurrentA','峰值相电流 A']];
type Props={disabled:boolean;refresh:()=>Promise<void>;select:(item:{id:string;kind:string})=>void};
const submit=(items:unknown,commit:boolean)=>req<{items:Module[]}>('/api/modules',{method:'POST',body:JSON.stringify({items,commit})});

export function ProductLibrary({disabled,refresh,select}:Props){
  const [rows,setRows]=useState<Module[]>([]);
  const [id,setId]=useState(workspace.get('lastProduct',''));
  const [filter,change]=useState(workspace.get<string>('productFilter','all'));
  const [stars,setStars]=useState(workspace.get<string[]>('favorites',[]));
  const [query,search]=useState('');
  const [mode,edit]=useState<Kind>();
  const [preview,stage]=useState<Module[]>([]);
  const [error,fail]=useState('');
  const [waiting,wait]=useState(false);
  const load=async()=>{
    const r=await req<{modules:Module[]}>('/api/modules');
    setRows(r.modules.filter(x=>x.id!=='custom'));
  };
  useEffect(()=>{load().catch(e=>fail(e.message))},[]);
  const filtered=rows.filter(p=>(filter==='all'||filter===p.kind||filter==='favorites'&&stars.includes(p.id))&&
    (p.id+' '+p.model+' '+p.dataSource).toLowerCase().includes(query.toLowerCase().trim()));
  const item=filtered.find(p=>p.id===id)||filtered[0];
  function choose(key:string){setId(key);workspace.set('lastProduct',key)}
  function narrow(key:string){change(key);workspace.set('productFilter',key)}
  async function task(action:()=>Promise<void>){
    wait(true);fail('');
    try{await action()}catch(e:any){fail(e.message)}
    finally{wait(false)}
  }
  const confirm=()=>task(async()=>{
    const batch=await submit(preview,true);
    stage([]); edit(undefined); choose(batch.items[0].id);narrow('all');search('');
    await Promise.all([load(),refresh()]);
  });
  function inspect(event:React.FormEvent<HTMLFormElement>){
    event.preventDefault();
    const values=new FormData(event.currentTarget);
    const data:Record<string,unknown>={kind:mode};
    values.forEach((v,key)=>{const value=String(v).trim();if(value)data[key]=fields.some(([name])=>name===key)?Number(value):value});
    data.canAngleAlreadyDivided=values.has('divided');
    delete data.divided;
    void task(async()=>stage((await submit([data],false)).items));
  }
  return <section className="h-full overflow-auto text-xs" data-products>
    <div className="max-w-[1300px] px-5 md:px-8 py-6 space-y-5 mx-auto">
      <header className="flex items-center flex-wrap gap-2">
        <Database size={20}/><h2 className="font-semibold text-lg">产品库</h2>
        <span style={hint}>{rows.length} 个规格</span>
        <button className={control+' ml-auto'} disabled={disabled} onClick={()=>select({id:'custom',kind:'module'})}>跳过型号，直接标定</button>
        <label className={control+' cursor-pointer'}>导入 JSON<input type="file" className="hidden" accept=".json" disabled={waiting||disabled}
          onChange={e=>{const f=e.target.files?.[0];e.target.value='';if(f)void task(async()=>stage((await submit(JSON.parse(await f.text()),false)).items))}}/></label>
        <button className={primary+' inline-flex gap-1 items-center'} disabled={disabled} onClick={()=>{fail('');edit('module')}}><Plus size={14}/>登记产品</button>
      </header>
      {error&&<p role="alert" className="text-orange-500">{error}</p>}
      {mode&&<form className="rounded-xl hairline p-5 space-y-4" hidden={!!preview.length} style={{background:'var(--surface)'}} onSubmit={inspect}>
        <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
          <label>类别<select className={input} value={mode} onChange={e=>edit(e.target.value as Kind)}><option value="module">关节模组</option><option value="gearbox">齿轮箱</option></select></label>
          <label>完整型号<input className={input} name="model" required/></label>
          <label>规格编号（含版次）<input className={input} name="id" required/></label>
          <label>资料来源与工况<input className={input} name="dataSource" required/></label>
          {fields.slice(0,mode==='gearbox'?3:6).map(([key,title])=><label key={key}>{title}
            <input className={input} name={key} type="number" step="any" required={key==='gearRatio'} placeholder={key==='gearRatio'?'必填':'可留空'}/></label>)}
        </div>
        {mode==='module'&&<label className="block"><input type="checkbox" name="divided" defaultChecked/> CAN 角度已折算至模组输出轴</label>}
        <div className="flex gap-2"><button className={primary} disabled={waiting||disabled}>核对规格</button><button type="button" className={control} onClick={()=>{edit(undefined);fail('')}}>取消</button></div>
      </form>}
      {!!preview.length&&<section className="rounded-xl hairline p-5 space-y-3" style={{background:'var(--surface)'}}>
        <b>待登记 {preview.length} 项 · 核对后仅写入本机</b>
        <div className="max-h-52 overflow-y-auto">{preview.map(p=><p className="py-2" key={p.id}>{names[p.kind as Kind]}　{p.model}　{p.id}　{fields.map(([k,n])=>p[k as keyof Module]!=null?n+' '+p[k as keyof Module]+'　':'')} {p.dataSource} {p.kind==='module'&&(p.canAngleAlreadyDivided?' · 已折算角度':' · 转子角度')}</p>)}</div>
        <button disabled={waiting||disabled} className={primary} onClick={confirm}>确认登记</button>
        <button className={control+' ml-2'} onClick={()=>{stage([]);fail('')}}>返回</button>
      </section>}
      <div className="grid gap-5 lg:grid-cols-[minmax(0,1fr)_310px]">
        <div className="rounded-xl hairline overflow-hidden" style={{background:'var(--surface)'}}>
          <div className="flex gap-1 items-center p-3 flex-wrap">
            {Object.entries({all:'全部',...names,favorites:'常用'}).map(([k,t])=><button key={k}
              style={{background:filter===k?'var(--accent-soft)':'transparent',color:filter===k?'var(--ink)':'var(--muted)'}}
              className="px-3 py-2 rounded-md font-medium" onClick={()=>narrow(k)}>{t}</button>)}
            <label className="studio-input ml-auto flex gap-2 items-center px-2 py-1.5"><Search size={14}/><input aria-label="查找产品" value={query} onChange={e=>search(e.target.value)} className="bg-transparent outline-none w-40" placeholder="型号、编号或来源"/></label>
          </div>
          <div className="overflow-x-auto">
            <table className="w-full text-right tabular-nums whitespace-nowrap"><thead style={{...hint,background:'var(--surface-2)'}}><tr>{['','型号','减速比','额定 N·m','标称 N·m/A','实测 N·m/A'].map((x,i)=><th key={i} className={'font-medium p-3 '+(i===1?'text-left':'')}>{x}</th>)}</tr></thead>
              <tbody>{filtered.map(p=><tr key={p.id} className="hairline-b cursor-pointer" onClick={()=>choose(p.id)} style={{background:p===item?'var(--accent-soft)':'transparent'}}>
                <td className="pl-4"><button aria-label={'常用 '+p.model} onClick={e=>{e.stopPropagation();const next=stars.includes(p.id)?stars.filter(k=>k!==p.id):stars.concat(p.id);setStars(next);workspace.set('favorites',next)}}><Star size={14} fill={stars.includes(p.id)?'currentColor':'none'}/></button></td>
                <td className="text-left py-4 px-3"><button className="font-semibold">{p.model}</button></td>
                {[p.gearRatio,p.ratedTorqueNm,p.ktNmPerA,p.measuredKtNmPerA].map((n,i)=><td key={i} className="p-3">{fmt(n)}</td>)}
              </tr>)}</tbody></table>
          </div>
          {!item&&<div className="py-12 text-center" style={hint}>未找到产品，请切换分类或清空搜索。</div>}
        </div>
        {item&&<aside className="rounded-xl hairline p-5 space-y-5 self-start break-words" style={{background:'var(--surface)'}}>
          <div><p style={hint}>{names[item.kind as Kind]} · {item.id}</p><h3 className="text-base font-semibold pt-1">{item.model}</h3></div>
          <dl className="space-y-3 tabular-nums">{fields.slice(0,item.kind==='gearbox'?3:6).map(([k,title])=>
            <div key={k} className="flex justify-between"><dt style={hint}>{title}</dt><dd>{fmt(item[k as keyof Module] as number)}</dd></div>)}</dl>
          <div className="leading-5 hairline-t pt-3" style={hint}>{item.dataSource}{item.measuredSource&&<p>{item.measuredSource}</p>}</div>
          <button className={primary+' w-full'} disabled={disabled} onClick={()=>select(item)}>带入装夹草稿</button>
        </aside>}
      </div>
    </div>
  </section>
}
