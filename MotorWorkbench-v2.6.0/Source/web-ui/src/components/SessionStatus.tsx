import {useSyncExternalStore} from 'react';
import {api} from '../api';
import type {AppState} from '../types';
import {workspace} from '../utils/workspace';

export function SessionAlerts({state,streamBroken,inputNotice,setInputNotice}:{
  state:AppState;streamBroken:boolean;inputNotice:string;setInputNotice:(v:string)=>void
}) {
  const seekingLoad = state.running && state.lockStage === 'CalibratingLoad';
  const loadTarget = state.lockedTargetNm?.toFixed(2);
  const loadVoltage = state.lockedBrakeV?.toFixed(2);
  const lockedLoad = state.running && state.lockStage === 'Executing' && loadVoltage !== undefined;
  const loadStatus = state.status?.includes('欠滑移') || state.status?.includes('等待 OUT1') ? state.status : seekingLoad
    ? `自动定载中（目标 ${loadTarget} N·m · 正在恒速寻压…）`
    : lockedLoad ? `已锁定 ${loadTarget} N·m @ ${loadVoltage} V · 正在运行${state.runStepName || '试验波形'}` : '';

  return <>
      {streamBroken&&<p role="status" className="px-3 py-1 shrink-0 bg-orange-500/10 text-orange-500 text-xs">示波器数据流中断 · 等待新采样，板卡状态待核对</p>}
      {loadStatus && (
        <div className={`shrink-0 px-3.5 py-1 hairline-b text-[12px] tabular flex flex-wrap items-center gap-x-3 ${seekingLoad ? 'text-amber-700 dark:text-amber-300' : 'text-emerald-700 dark:text-emerald-300'}`}
          style={{ background: 'var(--surface)' }}>
          <span role="status">{loadStatus}</span>
          {seekingLoad && state.lockTimeoutS != null && (
            <span style={{ color: 'var(--muted)' }}>
              寻压 {state.lockElapsedS.toFixed(1)} / {state.lockTimeoutS.toFixed(1)} s
            </span>
          )}
        </div>
      )}

      {(state.motionBlock || state.lastError || state.stopResult === 'Unconfirmed') && (
        <section role="alert" className="shrink-0 max-h-32 overflow-auto px-4 py-2 text-xs whitespace-pre-wrap break-words"
          style={{background:'var(--chrome)',borderLeft:'4px solid #dc7827',userSelect:'text'}}>
          {state.motionBlock && <div>{state.motionBlock}</div>}
          {state.lastError && <div>最近异常 · {state.lastError}</div>}
          {state.stopResult === 'Unconfirmed' && !state.motionBlock && <div>{state.stopMessage}</div>}
        </section>
      )}
      {inputNotice && <div role="status" className="px-4 py-1 text-xs" style={{background:'var(--chrome)'}}>
        {inputNotice} <button className="underline ml-2" onClick={()=>setInputNotice('')}>知道了</button>
      </div>}
  </>;
}

export function SessionFooter({state,count,notify}:{state:AppState;count:number;notify:(msg:string,err?:boolean)=>void}) {
  const preferenceError=useSyncExternalStore(workspace.subscribe,workspace.error);
  return (
      <footer className="h-[24px] shrink-0 px-3.5 hairline-t flex items-center justify-between text-[11px]" style={{ background: 'var(--chrome)', color: 'var(--muted)' }}>
        <div className="flex items-center gap-3 truncate">
          {preferenceError&&<button className="text-orange-500" onClick={workspace.retry}>{preferenceError} · 重试</button>}
          <span style={{ color: 'var(--ink-2)' }} className="truncate">{state.status}</span>
          {state.running && (
            <span className="tabular text-emerald-500 truncate">
              {state.runGroupName} · {state.runStepName} · 全局 {state.globalRound ?? 1} · 组内 {state.groupRound ?? state.runRound}

              {' · '}{state.runElapsedS.toFixed(1)}
              {state.runTotalS > 0 ? ` / ${state.runTotalS.toFixed(1)} s` : ' s (无限)'}
            </span>
          )}
        </div>
        <div className="flex items-center gap-3 shrink-0 tabular">
          <button title="更改默认试验数据自动保存根目录" onClick={async()=>{
            try{
              const r=await api.setArchiveConfig({browse:true});
              if(!r.cancelled) notify('默认存盘目录已改为：'+r.rootDir);
            }catch(e:any){notify(e.message||'更改目录失败',true)}
          }}>存盘目录</button>
          <button title={state.archivePath||'打开试验记录根目录'} onClick={async()=>{
            try{await api.openArchiveFolder(state.archivePath||'')}
            catch(e:any){notify(e.message||'打开目录失败',true)}
          }}>记录目录</button>
          <span>v{state.version}</span>
          <span>样本：{count}</span>
        </div>
      </footer>

  );
}
