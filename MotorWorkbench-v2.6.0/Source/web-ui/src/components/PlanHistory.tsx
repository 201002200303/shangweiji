import React,{useState} from 'react';
import {req} from '../api';
import {freshName} from '../utils/bench';
import type {BenchPreset} from '../types';

type Entry={revision:string;name:string;saved:string};
export function PlanHistory({presets,disabled,refresh,notify}:{presets:BenchPreset[];disabled:boolean;refresh:()=>void;notify:(m:string,bad?:boolean)=>void}){
  const [rows,set]=useState<Entry[]>(),[index,choose]=useState(0),[name,rename]=useState(''),[waiting,wait]=useState(false);
  function pick(items:Entry[],i:number){
    choose(i);rename(items.length?freshName(presets,items[i].name+' 恢复'):'');
  }
  async function toggle(){
    if(rows){set(undefined);return}
    wait(true);
    try{
      const r=await req<{revisions:Entry[]}>('/api/revisions');
      set(r.revisions);pick(r.revisions,0);
    }catch(e:any){notify(e.message,true)}
    finally{wait(false)}
  }
  async function restore(){
    if(!rows?.length)return;
    wait(true);
    try{
      await req('/api/revisions',{method:'POST',body:JSON.stringify({revision:rows[index].revision,name})});
      set(undefined);await refresh();notify('已恢复为新方案 · 板卡未变');
    }catch(e:any){notify(e.message,true)}
    finally{wait(false)}
  }
  return <>
    <button className="studio-btn px-2 py-1" disabled={waiting} onClick={toggle}>历史版本</button>
    {rows&&<div className="basis-full flex items-center gap-2 flex-wrap py-1">
      {rows.length?<>
        <select aria-label="历史方案" className="studio-input px-2 py-1 max-w-[45%]" value={index} onChange={e=>pick(rows,+e.target.value)}>{rows.map((r,i)=><option key={r.revision} value={i}>{r.name} · {r.saved} · #{r.revision}</option>)}</select>
        <input className="studio-input px-2 py-1" aria-label="恢复名称" value={name} onChange={e=>rename(e.target.value)}/>
        <button className="studio-btn-primary py-1 px-3" disabled={disabled||waiting||!name.trim()} onClick={restore}>恢复为新方案</button>
      </>:<p>覆盖或删除本机方案时，旧版本会保留在这里。</p>}
      <button className="studio-btn px-2 py-1" onClick={toggle}>收起</button>
    </div>}
  </>
}
