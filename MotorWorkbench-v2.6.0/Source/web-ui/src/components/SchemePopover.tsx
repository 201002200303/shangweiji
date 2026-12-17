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
  const hasCurve = !!patch?.feedforward.length;
  const sameCurve = !!params && !!patch && ffKey(params.feedforward)===ffKey(patch.feedforward);
  const status = !preset?'未选定方案':!state.connected?'未连接台架':loading?'读取中':!params?'台架未核对':
    !hasCurve?'未标定':!sameCurve?'待载入台架':'已就绪';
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
      <div className="mw-row hairline-t pt-3"><h2>磁粉制动器标定曲线</h2><strong>{status}</strong></div>
      {!params&&<p>{error||(loading?'正在读取台架…':'连接台架后可查看和载入曲线。')}</p>}
      {params&&!preset&&<p>台架当前曲线：{describeCurve(params.feedforward)}</p>}
      {params&&preset&&patch&&<CurveSync session={session} sameCurve={sameCurve} hasCurve={hasCurve}/>}
      <div className="flex flex-wrap gap-2">
        <button disabled={!state.connected||session.busy||loading} className="studio-btn px-3 py-1.5" onClick={session.refreshBoard}>刷新读取</button>
        {params?.undo&&<button disabled={session.busy} className="studio-btn px-3" onClick={()=>session.commit({},'restore')}>撤销上次载入</button>}
      </div>
    </aside>}
  </>;
}

function CurveSync({session,sameCurve,hasCurve}:{session:Session;sameCurve:boolean;hasCurve:boolean}) {
  const preset=session.preset!, params=session.params!, patch=presetPatch(preset);
  const points=(ff:typeof patch.feedforward)=>ff.map(p=>p.mv/1000+' V / '+p.torqueMnm/1000+' N·m').join('，')||'空表';
  return <>
    {preset.calFit?.virtual&&<p className="mw-advice">虚拟标定结果，仅供演练。</p>}
    {!hasCurve?<p>该方案尚未标定制动器曲线，台架保持原有曲线不变。</p>:
      sameCurve?<p className="ready-text">✓ 已载入台架并生效（{describeCurve(params.feedforward)}）。</p>:<>
        <p>方案曲线（{describeCurve(patch.feedforward)}）尚未覆盖到台架（当前 {describeCurve(params.feedforward)}）。</p>
        <button className="studio-btn-primary px-3 py-2 sync-action" disabled={session.busy}
          onClick={()=>session.commit({feedforward:patch.feedforward})}>载入此方案曲线到台架</button>
      </>}
    <p className="text-[11px]" style={{color:'var(--muted)'}}>仅同步制动器曲线（本次通电有效），安全限流与保护统一以「设备与管理」为准。</p>
    <details><summary>逐点对照</summary><p>本方案　{points(patch.feedforward)}</p><p>台架当前　{points(params.feedforward)}</p></details>
  </>;
}
