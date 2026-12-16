import {useState} from 'react';
import {ChevronDown, Layers3} from 'lucide-react';
import {describeCurve, ffKey, presetPatch} from '../utils/bench';
import {label} from './Bench';
import {num} from '../utils/engineering';
import type {Session} from './session';

type Props = {
  session: Session;
  wizard: boolean;
  select: (name:string) => void;
  open: boolean;
  show: (open:boolean) => void;
};

export function SchemePopover({session, wizard, select, open, show}:Props) {
  const {preset, params, state, loading, error} = session;
  const patch = preset && presetPatch(preset);
  const sameCurve = !!params && !!patch && ffKey(params.feedforward)===ffKey(patch.feedforward);
  const sameLimits = !!params && !!patch && params.motorLimitMa===patch.motorLimitMa && params.dacLimitMv===patch.dacLimitMv;
  const status = !preset?'未选定方案':!state.connected?'未连接板卡':loading?'读取中':!params?'RAM 未核对':
    !sameCurve?'待同步板卡':!sameLimits?'上限待核对':!preset.feedforward.length?'未标定':'已就绪';
  const title = preset ? preset.name+' · '+status : status;
  return <>
    <button className="scheme-pill" aria-expanded={open} onClick={()=>show(!open)} title={title} data-params-ready={!!params}>
      <Layers3 size={15}/><span>{preset?.name||status}</span>
      {preset&&<b className={status==='已就绪'?'ready-text':''}>· {status}</b>}<ChevronDown size={14}/>
    </button>
    {open&&<aside role="dialog" aria-label="当前方案" className="work-panel scheme-panel">
      <div className="mw-row"><h2>装夹方案</h2><button onClick={()=>show(false)}>关闭</button></div>
      <div className="mw-row">
        <button className="studio-btn-primary px-3 py-2" disabled={session.busy||wizard||!session.bench}
          onClick={()=>{show(false);session.setup({start:1})}}>+ 新建装夹</button>
        <button className="studio-btn px-3 py-2" disabled={session.busy||wizard||!session.bench}
          onClick={()=>{show(false);session.setup({start:2})}}>校准 / 维护当前装夹</button>
      </div>
      {session.bench&&<div className="scheme-info">
        <strong>{label(session.bench)}</strong>
        <p>{session.bench.context.sensorName||'扭矩传感器'} · {session.bench.context.torqueSensorLocation==='before_dut'?'箱前':'输出端'} · {session.bench.context.brakeName||'磁粉制动器'}</p>
        <p>有效 Kt {num(session.bench.transmission.effectiveKt)} N·m/A · {session.bench.transmission.origin}</p>
      </div>}
      {wizard&&<p>返回试验台后可切换装夹。</p>}
      <div className="scheme-list" aria-label="历史方案">
        {session.presets.map(item=><button key={item.name} aria-pressed={preset===item}
          disabled={session.busy||wizard||preset===item} onClick={()=>{show(false);select(item.name)}}>
          <strong>{item.name}</strong><span>{!item.context?'旧版 · ':''}{describeCurve(item.feedforward)}</span>
        </button>)}
        {!session.presets.length&&<p>暂无历史方案</p>}
      </div>
      <div className="mw-row hairline-t pt-3"><h2>板卡 RAM</h2><strong>{status}</strong></div>
      {!params&&<p>{error||(loading?'正在读取板卡…':'连接后可核对运行值。')}</p>}
      {params&&!preset&&<p>运行表 {describeCurve(params.feedforward)} · 相电流上限 {num(params.motorLimitMa/1000)} A</p>}
      {params&&preset&&patch&&<RamComparison key={preset.name+params.digest} session={session}
        sameCurve={sameCurve} sameLimits={sameLimits}/>}
      <div className="flex flex-wrap gap-2">
        <button disabled={!state.connected||session.busy||loading} className="studio-btn px-3 py-1.5" onClick={session.refreshBoard}>重新读取</button>
        {params?.undo&&<button disabled={session.busy} className="studio-btn px-3" onClick={()=>session.commit({},'restore')}>撤销上次应用</button>}
      </div>
    </aside>}
  </>;
}

function RamComparison({session,sameCurve,sameLimits}:{session:Session;sameCurve:boolean;sameLimits:boolean}) {
  const preset=session.preset!, params=session.params!, patch=presetPatch(preset);
  const [limits,include]=useState(false);
  const [clear,allowClear]=useState(false);
  const empty=!patch.feedforward.length&&!sameCurve;
  const volts=(v:number)=>v?v/1000+' V':'沿用量程';
  const points=(ff:typeof patch.feedforward)=>ff.map(p=>p.mv/1000+' V / '+p.torqueMnm/1000+' N·m').join('，')||'空表';
  return <>
    <table className="mw-diff"><thead><tr><th>同步项</th><th>方案</th><th>RAM</th></tr></thead>
      <tbody>
        <tr><td>制动曲线</td><td>{describeCurve(patch.feedforward)}</td><td>{describeCurve(params.feedforward)}</td></tr>
        <tr><td>相电流上限</td><td>{patch.motorLimitMa/1000} A</td><td>{params.motorLimitMa/1000} A</td></tr>
        <tr><td>OUT1 上限</td><td>{volts(patch.dacLimitMv)}</td><td>{volts(params.dacLimitMv)}</td></tr>
      </tbody></table>
    <details><summary>逐点对照</summary><p>方案　{points(patch.feedforward)}</p><p>RAM　{points(params.feedforward)}</p></details>
    {preset.calFit?.virtual&&<p className="mw-advice">虚拟标定结果，仅供演练。</p>}
    {sameCurve&&sameLimits?<p>制动曲线和两项上限与 RAM 一致。</p>:<>
      {!sameLimits&&<label><input type="checkbox" checked={limits} onChange={e=>include(e.target.checked)}/> 应用方案中的相电流和 OUT1 上限</label>}
      {empty&&<label><input type="checkbox" checked={clear} onChange={e=>allowClear(e.target.checked)}/> 确认用空表清除板卡运行曲线</label>}
      <p>{sameCurve?'仅上限尚未同步。':'同步将替换制动曲线。'}本次通电生效，不写 Flash。</p>
      <button className="studio-btn px-3 py-2 sync-action" disabled={session.busy||(empty&&!clear)||(sameCurve&&!limits)}
        onClick={()=>session.commit(limits?patch:{feedforward:patch.feedforward})}>同步到板卡 RAM</button>
    </>}
  </>;
}
