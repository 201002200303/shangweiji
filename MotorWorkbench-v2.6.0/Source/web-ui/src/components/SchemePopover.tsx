import {ChevronDown, Layers3} from 'lucide-react';
import {api} from '../api';
import {describeCurve, ffKey, presetPatch} from '../utils/bench';
import {label, resolve} from './Bench';
import {num} from '../utils/engineering';
import {clearSetupDraft, loadSetupDraft} from '../utils/setupDraft';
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
    !hasCurve?'仅开环':!sameCurve?'待同步':'已就绪';
  const draft = !wizard ? loadSetupDraft() : null;
  const wizardLabel = wizard && session.bench ? `正在配置 · ${label(session.bench)}` : null;
  const title = wizardLabel || (preset ? preset.name+' · '+status : status);
  return <>
    <button className="scheme-pill" aria-expanded={open} onClick={()=>show(!open)} title={title} data-params-ready={!!params}>
      <Layers3 size={15}/><span>{wizardLabel || preset?.name || status}</span>
      {!wizardLabel && preset && <b className={status==='已就绪'?'ready-text':''}>· {status}</b>}
      {!wizard && draft && <b className="text-amber-500">· 有草稿</b>}
      <ChevronDown size={14}/>
    </button>
    {open&&<aside role="dialog" aria-label="当前方案" className="work-panel scheme-panel">
      <div className="mw-row"><h2>装夹方案</h2><button onClick={()=>show(false)}>关闭</button></div>
      {draft && <div className="rounded-lg p-2.5 space-y-2 hairline" style={{background:'var(--elevated)'}}>
        <div className="mw-row text-xs">
          <strong>未完成装夹（配置中 · 第 {draft.step} 步）</strong>
          <button className="text-xs underline" disabled={session.busy} style={{color:'var(--muted)'}} onClick={async()=>{
            if(session.busy)return;
            try{
              if(draft.previousPresetName && session.presets.some(p=>p.name===draft.previousPresetName)){
                await api.applyPreset(draft.previousPresetName);
                await session.refresh();
              } else if(draft.previousContext){
                await resolve({context:draft.previousContext,save:true});
                await session.refresh();
              }
              clearSetupDraft();
              show(false);
              session.notify('已放弃草稿并恢复原装夹');
            }catch(e:any){
              session.notify('恢复原装夹失败（草稿已保留）：'+e.message,true);
            }
          }}>放弃</button>
        </div>
        <button className="studio-btn-primary w-full py-1.5 text-xs" disabled={session.busy||!session.bench}
          onClick={()=>{show(false);session.setup({start:draft.step})}}>继续上次配置 →</button>
      </div>}
      <div className="mw-row">
        <button className="studio-btn-primary px-3 py-2" disabled={session.busy||wizard||!session.bench}
          onClick={()=>{clearSetupDraft();show(false);session.setup({start:1})}}>+ 新建装夹</button>
        <button className="studio-btn px-3 py-2" disabled={session.busy||wizard||!session.bench}
          onClick={()=>{clearSetupDraft();show(false);session.setup({start:2})}}>校准 / 维护当前</button>
      </div>
      {session.bench&&<div className="scheme-info">
        <strong>{label(session.bench)}</strong>
        <p>{session.bench.context.brakeName||'默认制动器'} · {session.bench.context.sensorName||'扭矩传感器'}（{session.bench.context.torqueSensorLocation==='before_dut'?'箱前':'输出端'}）</p>
        <p>有效 Kt {num(session.bench.transmission.effectiveKt)} N·m/A · {session.bench.transmission.origin}</p>
        {params && preset && patch && hasCurve && !sameCurve && <div className="pt-2">
          <button className="studio-btn-primary px-3 py-1.5 text-xs sync-action" disabled={session.busy}
            onClick={()=>session.commit({feedforward:patch.feedforward})}>同步此方案制动曲线至台架</button>
        </div>}
      </div>}
      {wizard&&<p className="text-xs" style={{color:'var(--muted)'}}>返回试验台后可切换其他方案。</p>}
      <div className="scheme-list" aria-label="已保存方案">
        {session.presets.map(item=><button key={item.name} aria-pressed={preset===item}
          disabled={session.busy||wizard||preset===item} onClick={()=>{show(false);select(item.name)}}>
          <strong>{item.name}</strong><span>{!item.context?'旧版 · ':''}{describeCurve(item.feedforward)}</span>
        </button>)}
        {!session.presets.length&&<p>暂无已保存方案</p>}
      </div>
      <div className="hairline-t pt-2.5 flex items-center justify-between gap-2 text-xs" style={{color:'var(--muted)'}}>
        <span className="truncate">
          {error ? error : loading ? '读取台架中…' : params ? `台架当前：${describeCurve(params.feedforward)}` : '未连接台架'}
        </span>
        <div className="flex items-center gap-1.5 shrink-0">
          <button disabled={!state.connected||session.busy||loading} className="studio-btn px-2.5 py-1 text-xs" onClick={session.refreshBoard}>刷新</button>
          {params?.undo&&<button disabled={session.busy} className="studio-btn px-2.5 py-1 text-xs" onClick={()=>session.commit({},'restore')}>撤销</button>}
        </div>
      </div>
    </aside>}
  </>;
}
