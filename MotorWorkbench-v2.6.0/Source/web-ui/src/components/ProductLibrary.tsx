import React,{useEffect,useLayoutEffect,useRef,useState} from 'react';
import {Database,Search,Plus,Star} from 'lucide-react';
import {productsCsv,template} from '../utils/productsCsv';
import {resolve,type Module} from './Bench';
import {req} from '../api';
import {ManufacturerDetails} from './ManufacturerDetails';
import {filterModels,familyOf} from '../utils/catalog';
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
  const [series,setSeries]=useState(workspace.get<string>('productSeries',''));
  const categories=Array.from(new Set(rows.map(p=>p.catalog?.series).filter(Boolean)));
  const families=new Set(rows.flatMap(p=>p.catalog?[p.catalog.baseModel]:[])).size;
  const variants=rows.filter(p=>p.catalog?.variant).length;
  function selectSeries(next:string){setSeries(next);workspace.set('productSeries',next)}
  const [mode,edit]=useState<Kind>();
  const [preview,stage]=useState<Module[]>([]);
  const [error,fail]=useState('');
  const [waiting,wait]=useState(false);
  const load=async()=>{
    const r=await req<{modules:Module[]}>('/api/modules');
    setRows(r.modules.filter(x=>x.id!=='custom'));
  };
  useEffect(()=>{load().catch(e=>fail(e.message))},[]);
  const filtered=filterModels(rows,filter,series,stars,query);
  const item=filtered.find(p=>p.id===id)||filtered[0];
  const selection=useRef<HTMLTableRowElement>(null);
  useLayoutEffect(()=>{
    const row=selection.current;
    const table=row?.closest('table');
    const pane=table?.parentElement;
    if(!row||!pane)return;
    const rect=row.getBoundingClientRect();
    const view=pane.getBoundingClientRect();
    const top=view.top+(table.tHead?.offsetHeight||0);
    if(rect.top<top)pane.scrollTop+=rect.top-top;
    else if(rect.bottom>view.bottom)pane.scrollTop+=rect.bottom-view.bottom;
  },[item,filter,series,query,stars]);
  function choose(key:string){setId(key);workspace.set('lastProduct',key)}
  function narrow(key:string){change(key);workspace.set('productFilter',key);selectSeries('')}
  const family=item?familyOf(rows,item):[];
  const info=item?.catalog;
  function switchVariant(target:Module){
    if(!filtered.includes(target)){search('');narrow('all')}
    choose(target.id);
  }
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
        <a className="studio-btn px-2 py-2" href={template} download="产品规格模板.csv">CSV 模板</a><Database size={20}/><h2 className="font-semibold text-lg">产品库</h2>
        <span style={hint}>{families} 个原厂型号 · {variants} 个安装款{rows.length>families+variants?' · '+(rows.length-families-variants)+' 项本机资料':''}</span>
        <button className={control+' ml-auto'} disabled={disabled} onClick={()=>select({id:'custom',kind:'module'})}>跳过型号，直接标定</button>
        <label className={control+' cursor-pointer'}>导入 JSON / CSV<input type="file" className="hidden" accept=".json,.csv" disabled={waiting||disabled}
          onChange={e=>{const f=e.target.files?.[0];e.target.value='';if(f)void task(async()=>stage((await submit(/\.csv$/i.test(f.name)?productsCsv(await f.text()):JSON.parse(await f.text()),false)).items))}}/></label>
        <button className={control+' inline-flex gap-1 items-center'} disabled={disabled} onClick={()=>{fail('');edit('module')}}><Plus size={14}/>登记产品</button>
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
      <div className="grid gap-5 lg:grid-cols-[minmax(0,1fr)_320px] items-start">
        <div className="rounded-xl hairline overflow-hidden" style={{background:'var(--surface)'}}>
          <div className="flex gap-1 items-center p-3 flex-wrap">
            {Object.entries({all:'全部',...names,favorites:'常用'}).map(([k,t])=><button key={k}
              style={{background:filter===k?'var(--accent-soft)':'transparent',color:filter===k?'var(--ink)':'var(--muted)'}}
              className="px-3 py-2 rounded-md font-medium" onClick={()=>narrow(k)}>{t}</button>)}
            {filter!=='gearbox'&&<select value={series} onChange={e=>selectSeries(e.target.value)} aria-label="筛选系列" className="studio-input ml-1 py-1.5 px-2">
              <option value="">全部系列</option>{categories.map(c=><option key={c} value={c}>{c}</option>)}
            </select>}
            <label className="studio-input ml-auto flex gap-2 items-center px-2 py-1.5"><Search size={14}/><input aria-label="查找产品" value={query} onChange={e=>search(e.target.value)} className="bg-transparent outline-none w-40" placeholder="型号、编号或来源"/></label>
          </div>
          <div className="overflow-auto max-h-[max(260px,calc(100vh-260px))]">
            <table className="w-full text-right tabular-nums whitespace-nowrap"><thead className="sticky top-0 z-10" style={{...hint,background:'var(--surface-2)'}}><tr>{['','型号','减速比','额定扭矩 N·m','标称 N·m/A','实测 N·m/A'].map((x,i)=><th key={i} className={'font-medium p-3 '+(i===1?'text-left':'')}>{x}</th>)}</tr></thead>
              <tbody>{filtered.map(p=><tr key={p.id} ref={p===item?selection:undefined} aria-selected={p===item} className="hairline-b cursor-pointer" onClick={()=>choose(p.id)} style={{background:p===item?'var(--accent-soft)':'transparent'}}>
                <td className="pl-4"><button aria-label={'常用 '+p.model} onClick={e=>{e.stopPropagation();const next=stars.includes(p.id)?stars.filter(k=>k!==p.id):stars.concat(p.id);setStars(next);workspace.set('favorites',next)}}><Star size={14} fill={stars.includes(p.id)?'currentColor':'none'}/></button></td>
                <td className="text-left py-3 px-3"><button className="font-semibold">{p.model}</button>
                  {p.catalog?.discontinued&&<span className="ml-2 text-amber-600">已停产</span>}</td>
                {[p.gearRatio,p.ratedTorqueNm,p.ktNmPerA,p.measuredKtNmPerA].map((n,i)=><td key={i} className="p-3">{fmt(n)}</td>)}
              </tr>)}</tbody></table>
          </div>
          {!item&&<div className="py-12 text-center" style={hint}>未找到产品，请切换分类或清空搜索。</div>}
        </div>
        {item&&<aside data-catalog-item={item.id} className="rounded-xl hairline p-5 space-y-4 self-start break-words lg:sticky lg:top-3" style={{background:'var(--surface)'}}>
          <div><p style={hint}>{info?.series||names[item.kind as Kind]} · {item.id}</p><h3 className="text-base font-semibold pt-1">{item.model}</h3>
            {info?.discontinued&&<p className="text-amber-600">官网标注已停产 · 保留历史规格</p>}
          </div>
          {family.length>1&&<div className="flex gap-1.5 flex-wrap">{family.map(p=>
            <button key={p.id} aria-pressed={p.id===item.id} className="px-2.5 py-1.5 rounded-md hairline"
              style={{background:p.id===item.id?'var(--accent-soft)':'transparent'}} onClick={()=>switchVariant(p)}>
              {p.catalog!.variant?p.catalog!.variant+' 款':'基础型'}
            </button>)}</div>}
          <dl className="space-y-2.5 tabular-nums">
            {fields.slice(0,item.kind==='gearbox'?3:6).map(([k,title])=><React.Fragment key={k}>
              <div className="flex justify-between"><dt style={hint}>{info&&k==='ratedTorqueNm'?'额定堵转 N·m':title}</dt><dd>{fmt(item[k as keyof Module] as number)}</dd></div>
              {info&&k==='ratedTorqueNm'&&<div className="flex justify-between"><dt style={hint}>额定转动 · {info.ratedRpm} rpm　N·m</dt><dd>{info.rotationNm}</dd></div>}
            </React.Fragment>)}
          </dl>
          <button className={(mode||preview.length?control:primary)+' w-full'} disabled={disabled} onClick={()=>select(item)}>带入装夹草稿</button>
          <div className="leading-5 hairline-t pt-3" style={hint}>{item.dataSource}{item.measuredSource&&<p>{item.measuredSource}</p>}</div>
          {item.kind==='module'&&<details key={item.id} className="space-y-2">
            <summary className="cursor-pointer">本机型号实测 Kt</summary>
            <p style={hint}>填写动力模组输出端数据，不含外接齿轮箱。该值对本机相同型号生效，留空可恢复标称值。</p>
            <form className="flex gap-2" onSubmit={e=>{
              e.preventDefault();
              const value=String(new FormData(e.currentTarget).get('kt')??'').trim();
              void task(async()=>{
                await resolve({measure:true,measureId:item.id,measured:value?Number(value):null});
                await Promise.all([load(),refresh()]);
              });
            }}>
              <input aria-label="本机型号实测 Kt" name="kt" type="number" step="any" placeholder="N·m/A"
                className="studio-input min-w-0 flex-1 px-2" defaultValue={item.measuredKtNmPerA??''}/>
              <button className={control} disabled={disabled||waiting}>保存实测值</button>
            </form>
          </details>}
          {info&&<ManufacturerDetails key={item.id} info={info}/>}
        </aside>}
      </div>
    </div>
  </section>
}
