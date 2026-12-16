import {useState} from 'react';
import {Bot,ChevronDown,RefreshCw} from 'lucide-react';
import {api} from '../api';
import type {AppState,AgentGrant} from '../types';

const names={maxTorqueNm:'扭矩上限 N·m',maxCurrentA:'电流上限 A',maxVoltageV:'电压上限 V',ttlMinutes:'有效时间 min'};
const limit=(n:number|null,unit:string)=>n==null?'不限':n+' '+unit;
type Props={state:AppState;folder:string;busy:boolean;active:boolean;reload:()=>void};

export function AgentHubBar({state,folder,busy,active,reload}:Props) {
  const [open,show]=useState(false);
  const [waiting,wait]=useState(false);
  const [error,fail]=useState('');
  const envelope=state.envelope;
  const port=state.url.match(/:(\d+)(?:\/|$)/)?.[1]||'<实际端口>';
  const command='python Automation/mwb.py --port '+port;
  async function grant(form?:HTMLFormElement){
    wait(true);fail('');
    try {
      if(!form){await api.grant({revoke:true});return}
      const data=new FormData(form);
      const limits:AgentGrant={};
      for(const key of Object.keys(names) as (keyof AgentGrant)[]){
        const value=data.get(key);
        if(value)limits[key]=Number(value);
      }
      await api.grant({...limits,connectionId:state.connectionId,bootId:state.bootId});
    } catch(e:any){fail(e.message)} finally{wait(false)}
  }
  return <section className="agent-hub">
    <div className="agent-bar">
      <Bot size={19}/><strong>Agent 自动化</strong>
      <span className={envelope?'ready-text':'mw-tag'}>{envelope?'托管中':'待接入'}</span>
      {envelope&&<button className="studio-btn px-2 py-1" disabled={waiting} onClick={()=>grant()}>撤销授权</button>}
      <button className="studio-btn px-3 py-1.5 ml-auto" disabled={active||busy} onClick={reload}><RefreshCw size={13}/>刷新试验包目录</button>
      <button aria-expanded={open} onClick={()=>show(!open)}>授权与接入 <ChevronDown size={14}/></button>
    </div>
    {error&&<p role="alert" className="mw-advice px-4">{error}</p>}
    {open&&<div className="agent-info">
      <section>
        <h3>本次连接授权</h3>
        <p>留空不加会话上限。{envelope?.expiresUtc?new Date(envelope.expiresUtc).toLocaleString()+' 到期':envelope?'有效至撤销或断开':''}</p>
        {envelope&&<p>当前上限 · 扭矩 {limit(envelope.maxTorqueNm,'N·m')} · 电流 {limit(envelope.maxCurrentA,'A')} · 电压 {limit(envelope.maxVoltageV,'V')}</p>}
        <form key={JSON.stringify([state.connectionId,envelope])} className="grid grid-cols-2 gap-2"
          onSubmit={e=>{e.preventDefault();void grant(e.currentTarget)}}>
          {(Object.keys(names) as (keyof AgentGrant)[]).map(k=>
            <label key={k}>{names[k]}<input className="studio-input w-full p-1.5" type="number" min="0" step="any" name={k}
              defaultValue={k==='ttlMinutes'?'':envelope?.[k]??''} placeholder={k==='ttlMinutes'?'至撤销或断开':'不限'}/></label>)}
          <button className="studio-btn py-1.5 px-3" disabled={!state.connected||active||busy||waiting}>
            {envelope?'更新授权':'开启自动化授权'}</button>
        </form>
      </section>
      <section>
        <h3>本机接口</h3>
        <code>GET {state.url.replace(/\/$/,'')}/api/capabilities</code>
        <h3>CLI</h3><code>{command} capabilities</code>
        <h3>MCP · stdio</h3><code>{command} mcp</code>
      </section>
      <section>
        <h3>试验包目录</h3>
        <code>{folder||'等待读取'}</code>
        <code>&lt;id&gt;/manifest.json</code>
      </section>
    </div>}
  </section>;
}
