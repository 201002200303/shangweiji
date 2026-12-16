import {useState} from 'react';
import {Bot,ChevronDown,RefreshCw} from 'lucide-react';
import {req} from '../api';
import type {AppState} from '../types';

const names={maxTorqueNm:'扭矩上限 N·m',maxCurrentA:'电流上限 A',maxVoltageV:'电压上限 V',ttlMinutes:'有效时间 min'};
type Props={state:AppState;folder:string;busy:boolean;active:boolean;reload:()=>void};

export function AgentHubBar({state,folder,busy,active,reload}:Props) {
  const [open,show]=useState(false);
  const [limits,setLimits]=useState({maxTorqueNm:'',maxCurrentA:'',maxVoltageV:'10',ttlMinutes:'60'});
  const [waiting,wait]=useState(false);
  const [error,fail]=useState('');
  const envelope=state.envelope;
  const port=state.url.match(/:(\d+)(?:\/|$)/)?.[1]||'<实际端口>';
  const command='python Automation/mwb.py --port '+port;
  async function grant(revoke:boolean){
    wait(true);fail('');
    try {
      await req('/api/experiments/grant',{method:'POST',body:JSON.stringify(revoke?{revoke:true}:limits)});
    } catch(e:any){fail(e.message)} finally{wait(false)}
  }
  return <section className="agent-hub">
    <div className="agent-bar">
      <Bot size={19}/><strong>Agent 自动化接口 (CLI / MCP)</strong>
      <span className={envelope?'ready-text':'mw-tag'}>{envelope?'托管中':'待接入'}</span>
      {envelope&&<button className="studio-btn px-2 py-1" disabled={waiting} onClick={()=>grant(true)}>撤销授权</button>}
      <button className="studio-btn px-3 py-1.5 ml-auto" disabled={active||busy} onClick={reload}><RefreshCw size={13}/>刷新试验包目录</button>
      <button aria-expanded={open} onClick={()=>show(!open)}>接入与插件说明 <ChevronDown size={14}/></button>
    </div>
    {error&&<p role="alert" className="mw-advice px-4">{error}</p>}
    {open&&<div className="agent-info">
      <section>
        <h3>SessionEnvelope · 本次连接授权</h3>
        {envelope?<p>已授权 {envelope.maxTorqueNm} N·m / {envelope.maxCurrentA} A / {envelope.maxVoltageV} V，
          {new Date(envelope.expiresUtc).toLocaleString()} 到期。</p>:<p>连接板卡后设置正数上限。断开、急停、撤销或到期后失效。</p>}
        <div className="grid grid-cols-2 gap-2">{(Object.keys(names) as (keyof typeof names)[]).map(k=>
          <label key={k}>{names[k]}<input className="studio-input w-full p-1.5" inputMode="decimal"
            value={limits[k]} onChange={e=>setLimits({...limits,[k]:e.target.value})}/></label>)}</div>
        <button className="studio-btn py-1.5 px-3" disabled={!state.connected||active||busy||waiting}
          onClick={()=>grant(false)}>{envelope?'更新授权':'开启自动化授权'}</button>
      </section>
      <section>
        <h3>连接本机服务</h3>
        <p>{state.url||'等待本机服务地址'} · 重启后请核对端口。</p>
        <p>CLI 在发布目录执行</p>
        <code>{command} status</code><code>{command} packages</code>
        <p>MCP 客户端选择 stdio，命令为 python，参数依次为 mwb.py 绝对路径、--port、{port}、mcp。</p>
        <p>先用 review 检查计划，再用 simulate 离线演练。start 在当前连接执行。</p>
      </section>
      <section>
        <h3>从探索记录到试验包</h3>
        <p>将工况、参数单位和默认值、运行阶段与通过判据量化，参考已有清单创建唯一 ID。</p>
        <code>Experiments/&lt;id&gt;/manifest.json</code>
        <p>使用 schema 1。编排型试验使用 operation 为 plan 的 recipe，将 analysis 设为 script:analyze.py，分析脚本与清单放在同一目录。</p>
        <p>只加载可信 Python 脚本。保存后点击「刷新试验包目录」即可上架。</p>
        <p>目录　{folder||'等待读取'}</p>
      </section>
    </div>}
  </section>;
}
