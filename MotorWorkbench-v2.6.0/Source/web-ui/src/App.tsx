import React, { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react';
import { api, subscribeStream } from './api';
import {
  AppState, BenchPreset, BoardIdentity, BoardParams, defaultGlobalPlan, GlobalPlanConfig, SafetyParamsPatch, Sample,
  TRIAL_TEMPLATES, TrialGroup
} from './types';
import { TrialWorkspace } from './components/TrialWorkspace';
import {BenchButton} from './components/Bench';
import {describeCurve, ffKey, flashError, flashPatch} from './utils/bench';
import { ExperimentLibrary } from './components/ExperimentLibrary';
import { defaultScopePrefs, ScopePrefs, StreamInterrupted } from './components/UPlotOscilloscope';
import { CalibrationWizard } from './components/CalibrationWizard';
import { DeviceSafetyPanel } from './components/DeviceSafetyPanel';
import { Activity, Compass, Shield, OctagonAlert, Sun, Moon, RefreshCw, Cpu } from 'lucide-react';

type TabKey = 'trial' | 'calibration' | 'device' | 'experiments';

const INITIAL_STATE: AppState = {
  version: '2.6.1',
  url: '',
  connected: false,
  bootId: null,
  connectionId: null,
  transport: 'none',
  port: '',
  ports: [],
  firmware: '',
  modeMask: 0,
  periodMs: 5,
  supportsStall: false,
  activePreset: '',
  running: false,
  previewMode: false,
  calibrating: false,
  debugging: false,
  debugSpeedRpm: 0,
  debugCurrentA: 1.0,
  debugDacMv: 0,
  status: '就绪',
  lastError: '',
  stopResult: 'NotStarted',
  stopConfirmed: false,
  stopMessage: '',
  latest: null,
  runElapsedS: 0,
  runTotalS: 0,
  runStepIndex: 0,
  runRound: 1,
  runGroupName: '',
  runStepName: '',
  lockStage: null,
  lockedBrakeV: null,
  lockedTargetNm: null,
  lockElapsedS: 0,
  lockTimeoutS: null,
  historyCount: 0,
  calMessage: '',
  calProgress: 0,
  calPoints: [],
  calVerify: null
};

interface ParamsLookup {
  board: BoardIdentity;
  params: BoardParams | null;
  loading: boolean;
  error: string;
}

function withTransition(fn: () => void) {
  const doc = document as Document & { startViewTransition?: (cb: () => void) => void };
  if (doc.startViewTransition && !window.matchMedia('(prefers-reduced-motion: reduce)').matches) {
    doc.startViewTransition(fn);
  } else {
    fn();
  }
}

export default function App() {
  const [tab, setTab] = useState<TabKey>('trial');
  const [limitReport, setLimitReport] = useState<{errors:string[]; details:string[]}|null>(null);
  const [inputNotice, setInputNotice] = useState('');
  useEffect(() => {
    const notify = (event: Event) => setInputNotice((event as CustomEvent<string>).detail);
    window.addEventListener('mwb-input-limit', notify);
    return () => window.removeEventListener('mwb-input-limit', notify);
  }, []);
  const [dark, setDark] = useState<boolean>(true);
  const [scopePrefs, setScopePrefsState] = useState<ScopePrefs>(() => {
    try {
      const raw = window.localStorage.getItem('mwb_scope_prefs_v2');
      if (raw) {
        const parsed = JSON.parse(raw);
        const def = defaultScopePrefs();
        return {
          layout: parsed.layout === 'single' || parsed.layout === 'dual' || parsed.layout === 'triple' ? parsed.layout : def.layout,
          windowS: typeof parsed.windowS === 'number' ? parsed.windowS : def.windowS,
          enabled: parsed.enabled && typeof parsed.enabled === 'object' ? { ...def.enabled, ...parsed.enabled } : def.enabled
        };
      }
    } catch { }
    return defaultScopePrefs();
  });
  const [state, setState] = useState<AppState>(INITIAL_STATE);
  const [samples, setSamples] = useState<Sample[]>([]);
  const [presets, setPresets] = useState<BenchPreset[]>([]);
  const [paramsLookup, setParamsLookup] = useState<ParamsLookup | null>(null);
  const [savingSafetyFor, setSavingSafetyFor] = useState<BoardIdentity | null>(null);
  const [selectedTarget, setSelectedTarget] = useState<string>('h723-virtual');
  const [groups, setGroupsState] = useState<TrialGroup[]>(() => TRIAL_TEMPLATES[0].groups());
  const [globalPlan, setGlobalPlan] = useState<GlobalPlanConfig>(() => defaultGlobalPlan());

  const [undoStack, setUndoStack] = useState<TrialGroup[][]>([]);
  const [toast, setToast] = useState<{ msg: string; err?: boolean } | null>(null);
  const [connecting, setConnecting] = useState<boolean>(false);
  const [flashOpen, setFlashOpen] = useState(false);
  const [presetBusy, setPresetBusy] = useState(false);
  const [revision, setRevision] = useState(0);
  const [streamBroken, setStreamBroken] = useState(false);
  const [clearTable, setClearTable] = useState(false);
  const activePreset = presets.find(p => p.name === state.activePreset);
  const occupied = state.running || state.calibrating || state.debugging;
  const [flashBusy, setFlashBusy] = useState(false);
  const [flashMsg, setFlashMsg] = useState('');
  const limitRequest = useRef(0);

  const board = useMemo<BoardIdentity | null>(() => (
    state.connected && state.bootId != null && state.connectionId != null
      ? { bootId: state.bootId, connectionId: state.connectionId }
      : null
  ), [state.connected, state.bootId, state.connectionId]);
  const boardRef = useRef<BoardIdentity | null>(null);
  const readRequest = useRef<AbortController | null>(null);
  const currentLookup = paramsLookup?.board === board ? paramsLookup : null;
  const params = currentLookup?.params ?? null;

  const persistPrefs = useCallback((nextScope: ScopePrefs, nextDark: boolean) => {
    try { window.localStorage.setItem('mwb_scope_prefs_v2', JSON.stringify(nextScope)); } catch { }
    api.setPrefs({ scope: nextScope, dark: nextDark }).catch(() => { });
  }, []);

  const setScopePrefs = useCallback((next: ScopePrefs) => {
    setScopePrefsState(next);
    persistPrefs(next, dark);
  }, [dark, persistPrefs]);

  const toggleDark = useCallback(() => {
    withTransition(() => {
      setDark((prev) => {
        const next = !prev;
        persistPrefs(scopePrefs, next);
        return next;
      });
    });
  }, [scopePrefs, persistPrefs]);

  const setGroups = useCallback((next: TrialGroup[], recordUndo = false) => {
    setGroupsState((prev) => {
      if (recordUndo) {
        setUndoStack((st) => [...st.slice(-19), prev]);
      }
      return next;
    });
  }, []);

  const handleUndo = useCallback(() => {
    setUndoStack((st) => {
      if (st.length === 0) return st;
      const last = st[st.length - 1];
      setGroupsState(last);
      return st.slice(0, -1);
    });
  }, []);

  const showToast = useCallback((msg: string, err = false) => setToast({ msg, err }), []);

  useEffect(() => {
    if (!toast) return;
    const t = setTimeout(() => setToast(null), 4000);
    return () => clearTimeout(t);
  }, [toast]);

  useEffect(() => {
    document.documentElement.classList.toggle('dark', dark);
  }, [dark]);

  const refreshPresets = useCallback(async () => {
    try {
      const [data, snapshot] = await Promise.all([api.getPresets(),api.getState()]);
      setPresets(data.presets);
      setState(s => ({...s, activePreset:data.activePreset, scanId:snapshot.scanId, scanCurve:snapshot.scanCurve,
        calFit:snapshot.calFit,calVerify:snapshot.calVerify,calMessage:snapshot.calMessage,calPoints:snapshot.calPoints,
        scannedAt:snapshot.scannedAt,calStopReason:snapshot.calStopReason,calProgress:snapshot.calProgress}));
      setRevision(n=>n+1);
    } catch (e:any) { showToast(e.message,true); }
  }, [showToast]);

  useEffect(() => {
    setFlashOpen(false);
    setFlashMsg('');
    setClearTable(false);
  }, [activePreset, board]);

  const selectPreset = async (name: string) => {
    setPresetBusy(true);
    try {
      const result = await api.applyPreset(name);
      await refreshPresets();
      showToast(result.preset.context ? '已载入装夹与标定 · 板卡和试验草稿未改动' : '已载入旧版方案 · 不含装夹，保留当前装夹，板卡未改动');
    } catch(e:any) { showToast(e.message,true); }
    finally { setPresetBusy(false); }
  };
  const displayState=streamBroken?{...state,latest:null}:state;
  const flashPreset = activePreset;
  useLayoutEffect(()=>{
    limitRequest.current++;
    setLimitReport(null);
  }, [groups, globalPlan, board, paramsLookup, revision]);

  const refreshParams = useCallback(async () => {
    const currentBoard = boardRef.current;
    if (!currentBoard) return;
    readRequest.current?.abort();
    const request = new AbortController();
    readRequest.current = request;
    setParamsLookup({ board: currentBoard, params: null, loading: true, error: '' });
    try {
      const snapshot = await api.getParams(request.signal);
      if (request.signal.aborted || currentBoard !== boardRef.current) return;
      if (snapshot.bootId !== currentBoard.bootId || snapshot.connectionId !== currentBoard.connectionId) {
        throw new Error('板卡连接已变化，请刷新参数');
      }
      setParamsLookup({ board: currentBoard, params: snapshot.params, loading: false, error: '' });
    } catch (error) {
      if (request.signal.aborted || currentBoard !== boardRef.current) return;
      setParamsLookup({
        board: currentBoard, params: null, loading: false,
        error: error instanceof Error ? error.message : '板卡参数读取失败'
      });
    }
  }, []);

  useLayoutEffect(() => {
    boardRef.current = board;
    return () => {
      boardRef.current = null;
      readRequest.current?.abort();
    };
  }, [board]);

  const completedScan=state.calibrating?undefined:state.scannedAt;
  useEffect(()=>{void refreshParams()},[board,refreshParams]);
  useEffect(()=>{if(completedScan)void refreshParams()},[completedScan,refreshParams]);
  useEffect(()=>{if(!state.running&&!state.calibrating&&!state.debugging&&currentLookup?.error?.includes("板卡活动进行中"))void refreshParams()},[state.running,state.calibrating,state.debugging,currentLookup?.error,refreshParams]);

  const saveSafety = async (patch: SafetyParamsPatch) => {
    if (!board || !params || board !== boardRef.current || savingSafetyFor === board) return;
    setSavingSafetyFor(board);
    try {
      await api.writeParams(board, patch);
      if (board === boardRef.current) {
        await refreshParams();
        if (board === boardRef.current) showToast('安全参数已写入 Flash 并校验通过');
      }
    } catch (error) {
      if (board === boardRef.current) showToast(flashError(error), true);
    } finally {
      setSavingSafetyFor((current) => current === board ? null : current);
    }
  };

  useEffect(() => {
    api.getState().then((s) => {
      setState(s);
      if (s.ports.length > 0 && !s.connected) {
        setSelectedTarget(s.ports.includes('COM13') ? 'COM13' : s.ports[0]);
      }
    }).catch(() => { });
    api.getPrefs().then((r) => {
      const p = r?.prefs;
      if (!p) return;
      if (typeof p.dark === 'boolean') setDark(p.dark);
      if (p.scope && typeof p.scope === 'object') {
        const def = defaultScopePrefs();
        const sc = p.scope;
        const merged: ScopePrefs = {
          layout: sc.layout === 'single' || sc.layout === 'dual' || sc.layout === 'triple' ? sc.layout : def.layout,
          windowS: typeof sc.windowS === 'number' ? sc.windowS : def.windowS,
          enabled: sc.enabled && typeof sc.enabled === 'object' ? { ...def.enabled, ...sc.enabled } : def.enabled
        };
        setScopePrefsState(merged);
        try { window.localStorage.setItem('mwb_scope_prefs_v2', JSON.stringify(merged)); } catch { }
      }
    }).catch(() => { });
    refreshPresets();

    let interrupted=false;
    return subscribeStream(
      (s) => setState(s),
      (batch) => {
        if (!batch.length) return;
        if(interrupted){
          batch[0]={...batch[0],gapBefore:true};
          setStreamBroken(false);
          interrupted=false;
        }
        setSamples((prev) => {
          // 各轮试验从零计时，首批新数据替换上一轮。
          if (prev.length && batch[0].t < prev[prev.length - 1].t) return batch;
          return prev.length > 15000 ? prev.slice(-12000).concat(batch) : prev.concat(batch);
        });
      },
      ()=>{ interrupted=true;setStreamBroken(true); }
    );
  }, [refreshPresets]);

  const handleConnectToggle = async () => {
    if (state.connected) {
      try {
        const result = await api.disconnect();
        setState(result);
        const unconfirmed = result.stopResult === 'Unconfirmed';
        showToast(unconfirmed ? result.stopMessage : '已断开板卡连接', unconfirmed);
      } catch (e: any) { showToast(e.message, true); }
      return;
    }
    setConnecting(true);
    try {
      const isVirtual = selectedTarget === 'h723-virtual';
      const s = await api.connect(isVirtual ? 'h723-virtual' : 'h723-serial', selectedTarget);
      setState(s);
      showToast(`已连接 ${s.port} · FW v${s.firmware}`);
    } catch (e: any) { showToast(e.message, true); }
    finally { setConnecting(false); }
  };

  const handleRefreshPorts = async () => {
    try {
      const r = await api.getPorts();
      setState((prev) => ({ ...prev, ports: r.ports }));
      showToast(r.ports.length ? `已发现串口：${r.ports.join(', ')}` : '未检测到物理串口');
    } catch (e: any) { showToast(e.message, true); }
  };

  const handleEstop = async () => {
    try {
      const result = await api.estop();
      showToast(result.stopMessage || '急停请求已处理', result.stopResult === 'Unconfirmed');
    } catch (e: any) { showToast(e.message, true); }
  };

  const handleWritePresetToFlash = async () => {
    if (!flashPreset || !board || !params || flashBusy || (!flashPreset.feedforward.length&&!clearTable)) return;
    setFlashBusy(true);
    setFlashMsg('');
    try {
      await api.writeParams(board,flashPatch(flashPreset));
      if (board !== boardRef.current) return;
      setFlashMsg('已写入并核对运行参数 · '+flashPreset.name);
      showToast('已将「'+flashPreset.name+'」写入板卡 Flash');
    } catch (e: any) {
      if (board === boardRef.current) setFlashMsg(flashError(e));
    } finally {
      if (board === boardRef.current) await refreshParams();
      setFlashBusy(false);
      setClearTable(false);
    }
  };

  const inspectLimits = async (onlyChecked:boolean) => {
    const requestId=++limitRequest.current;
    setLimitReport(null);
    try {
      const {review,connectionId} = await api.limits(groups, globalPlan, onlyChecked);
      if(requestId!==limitRequest.current || (board&&connectionId!==board.connectionId))return;
      setLimitReport({...review,details:[(onlyChecked ? '勾选段' : '全部段') + ' · ' + new Date().toLocaleString(), ...review.details]});
    } catch (e:any) { if(requestId===limitRequest.current)setLimitReport({errors:[e.message],details:[]}); }
  };
  const handleStartRun = async (onlyChecked: boolean, previewOnly: boolean) => {
    try {
      setSamples([]);
      await api.startRunGroups(groups, globalPlan, onlyChecked, previewOnly);
    } catch (e: any) { showToast(e.message, true); }
  };

  const handleStopRun = async () => {
    try {
      const result = await api.stopRun();
      if (result.stopMessage) showToast(result.stopMessage, result.stopResult === 'Unconfirmed');
    } catch (e: any) { showToast(e.message, true); }
  };

  const switchTab = (next: TabKey) => {
    setFlashOpen(false);
    if (next === tab) return;
    withTransition(() => setTab(next));
  };

  const seekingLoad = state.running && state.lockStage === 'CalibratingLoad';
  const loadTarget = state.lockedTargetNm?.toFixed(2);
  const loadVoltage = state.lockedBrakeV?.toFixed(2);
  const lockedLoad = state.running && state.lockStage === 'Executing' && loadVoltage !== undefined;
  const loadStatus = seekingLoad
    ? `自动定载中（目标 ${loadTarget} N·m · 正在恒速寻压…）`
    : lockedLoad ? `已锁定 ${loadTarget} N·m @ ${loadVoltage} V · 正在运行${state.runStepName || '试验波形'}` : '';

  return (
    <div className="h-screen w-screen flex flex-col overflow-hidden" style={{ background: 'var(--floor)', color: 'var(--ink)' }}>

      <header className="workbench-toolbar shrink-0 px-2 hairline-b text-xs" style={{ background: 'var(--chrome)' }}>
        <div className="flex min-w-0 items-center gap-2 h-full overflow-x-auto">
          <div className="hidden min-[760px]:flex items-center gap-2">
            <svg width="18" height="18" viewBox="0 0 24 24" fill="none" className="shrink-0">
              <rect x="2.5" y="2.5" width="19" height="19" rx="4.5" stroke="currentColor" strokeWidth="1.7" opacity="0.85" />
              <path d="M5.5 14.5L9 10L12.5 14L16 8.5L18.5 11.5" stroke="#38bdf8" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" />
            </svg>
            <span className="hidden min-[1360px]:inline text-[13px] font-semibold tracking-tight">MotorWorkbench</span>
            <span className="tabular text-[11px] px-1.5 py-0.5 rounded" style={{ background: 'var(--accent-soft)', color: 'var(--muted)' }}>
              {state.version}
            </span>
          </div>

          <nav className="flex items-center gap-1 h-full text-[12.5px] whitespace-nowrap">
            {[
              { id: 'trial', label: '试验示波台', icon: Activity },
              { id: 'experiments', label: '试验库', icon: Compass },
              { id: 'calibration', label: '标定向导', icon: Compass },
              { id: 'device', label: '设备与安全', icon: Shield }
            ].map((item) => {
              const Icon = item.icon;
              const active = tab === item.id;
              return (
                <button
                  key={item.id}
                  onClick={() => switchTab(item.id as TabKey)}
                  className="relative h-full px-2 min-[1440px]:px-3 flex items-center gap-1.5 transition-colors duration-75"
                  style={{ color: active ? 'var(--ink)' : 'var(--muted)', fontWeight: active ? 600 : 500 }}
                >
                  <Icon className="w-3.5 h-3.5 shrink-0" style={{ opacity: active ? 1 : 0.7 }} />
                  <span>{item.label}</span>
                  {active && <span className="absolute bottom-0 left-2 right-2 h-[2px] rounded-full" style={{ background: 'var(--ink)' }} />}
                </button>
              );
            })}
          </nav>
        </div>

        <div className="devices flex gap-1.5 items-center text-xs">
          {state.firmware && (
            <span className="hidden min-[1560px]:inline-flex items-center gap-1.5 tabular text-[11px] px-2 py-1 rounded-md hairline" style={{ color: 'var(--muted)' }}>
              <span className="w-1.5 h-1.5 rounded-full bg-emerald-500" />
              FW {state.firmware} · {state.periodMs}ms
            </span>
          )}

          <label className="flex items-center gap-1.5">
            <span className="text-[11px]">台架方案</span>
            <select aria-label="台架方案" className="studio-input h-[28px] w-[145px] min-[1450px]:w-[180px] px-1.5" title={activePreset?.name||'当前装夹草稿'}
              disabled={presetBusy||flashBusy||occupied} value={activePreset?.name||''}
              onChange={e=>{if(e.target.selectedOptions[0].dataset.manage)switchTab('calibration');else void selectPreset(e.target.value)}}>
              {!activePreset&&<option value="" disabled>未保存的装夹</option>}
              {presets.map(p=><option value={p.name} key={p.name}>{p.name}</option>)}
              <option data-manage="1" value="">管理方案 / 新建…</option>
            </select>
          </label>
          <BenchButton revision={revision} busy={occupied||flashBusy||presetBusy} onSaved={()=>{void refreshPresets();showToast('装夹已保存 · 如有变更，原方案保留，请在标定向导另存新方案')}} onError={showToast}/>
          <div className="flex items-center gap-1.5 h-[28px] px-2 rounded-md hairline" style={{ background: 'var(--surface-2)' }}>
            <span className={`w-1.5 h-1.5 rounded-full shrink-0 ${state.connected ? 'bg-emerald-500' : 'bg-zinc-500'}`} />
            <select
              value={state.connected ? (state.transport === 'h723-virtual' ? 'h723-virtual' : state.port) : selectedTarget}
              disabled={state.connected}
              onChange={(e) => setSelectedTarget(e.target.value)}
              className="max-w-[130px] bg-transparent tabular text-[11.5px] outline-none cursor-pointer disabled:opacity-75"
              style={{ color: 'var(--ink)' }}
            >
              <option value="h723-virtual" style={{ background: 'var(--chrome)', color: 'var(--ink)' }}>虚拟 H723 (v2.4.3)</option>
              {state.ports.map((p) => (
                <option key={p} value={p} style={{ background: 'var(--chrome)', color: 'var(--ink)' }}>{p} · 实机 H723</option>
              ))}
            </select>
            <div className="relative">
              <button
                type="button"
                onClick={() => { setFlashOpen((v) => !v); setFlashMsg(''); setClearTable(false); }}
                className="h-[24px] px-2 rounded hairline text-[11px] font-medium flex items-center gap-1 whitespace-nowrap"
                style={{ background: 'var(--surface)', color: 'var(--ink)' }}
                data-params-ready={Boolean(params)}
                title="核对板卡运行参数，或将当前台架方案写入 Flash"
              >
                <Cpu className="w-3 h-3 shrink-0" />
                <span>Flash</span>
              </button>
              {flashOpen && (
                <div className="fixed right-2 z-50 w-[390px] max-w-[96vw] overflow-auto p-3 rounded-lg hairline shadow-xl text-xs space-y-2.5 whitespace-normal"
                  style={{top:'var(--toolbar-height)',maxHeight:'calc(100vh - var(--toolbar-height))',background:'var(--surface)'}}>
                  <div className="flex items-center justify-between font-semibold">
                    <span>运行参数与 Flash 写入</span>
                    <button onClick={()=>setFlashOpen(false)} className="studio-btn px-2 py-1">关闭</button>
                  </div>
                  <p>本机方案 · {flashPreset?.name || '未保存'}</p>
                  {params ? <>
                    <table className="w-full text-left tabular-nums leading-6">
                      <thead><tr><th>写入项</th><th>当前运行</th><th>将写入</th></tr></thead>
                      <tbody>
                        <tr><td>相电流上限</td><td>{params.motorLimitMa/1000} A</td><td>{flashPreset?flashPatch(flashPreset).motorLimitMa/1000+' A':'—'}</td></tr>
                        <tr><td>OUT1 上限</td><td>{params.dacLimitMv? params.dacLimitMv/1000+' V':'沿用量程'}</td><td>{flashPreset?(flashPreset.dacLimitMv?flashPreset.dacLimitMv/1000+' V':'沿用量程'):'—'}</td></tr>
                        <tr><td>前馈表</td><td>{describeCurve(params.feedforward)}</td><td>{flashPreset?describeCurve(flashPreset.feedforward):'—'}</td></tr>
                      </tbody>
                    </table>
                    <p>OUT1 量程 {params.dacRangeMv/1000} V · 运行表为当前读值，无法单独读回 Flash 副本。</p>
                    {flashPreset?.calFit?.virtual&&<p className="text-amber-600">此方案来自虚拟台架，曲线只用于演练。</p>}
                    {flashPreset&&<details>
                      <summary className="cursor-pointer">{ffKey(params.feedforward)===ffKey(flashPreset.feedforward)?'曲线一致':'曲线不同'} · 对照各点（V / N·m）</summary>
                      <div className="grid grid-cols-2 gap-2 mt-2 tabular">
                        {[params.feedforward,flashPreset.feedforward].map((ff,i)=><div key={i}>{i?'将写入':'当前运行'}{ff.map(p=><p key={p.mv}>{p.mv/1000} / {p.torqueMnm/1000}</p>)}</div>)}
                      </div>
                    </details>}
                    {flashPreset && flashPreset.feedforward.length===0 && <label className="flex gap-2 text-amber-600">
                      <input type="checkbox" checked={clearTable} onChange={e=>setClearTable(e.target.checked)}/>
                      此方案为空表，我确认清空板卡曲线并写入以上两项上限
                    </label>}
                    <p style={{color:'var(--muted)'}}>其余参数保留板卡运行值。传感器小数位及方向在标定向导单独核对。</p>
                  </> : <p>{currentLookup?.error||(board?'正在读取板卡参数…':'请先连接板卡。')}</p>}
                  <div className="flex gap-2">
                    <button disabled={!board||!params||occupied||flashBusy||!flashPreset||(!flashPreset.feedforward.length&&!clearTable)}
                      className="studio-btn-primary px-3 py-1.5" onClick={handleWritePresetToFlash}>{flashBusy?'写入中…':'写入板卡 Flash'}</button>
                    <button className="studio-btn px-2" onClick={()=>switchTab('calibration')}>去标定</button>
                    <button disabled={!board||occupied||flashBusy} className="studio-btn px-2" onClick={refreshParams}>重新读回</button>
                  </div>
                  {flashMsg&&<p role="status" className={flashMsg.startsWith('已写入')?'text-emerald-500':'text-orange-500'}>{flashMsg}</p>}
                </div>
              )}
            </div>
            {!state.connected && (
              <button onClick={handleRefreshPorts} className="p-0.5 opacity-60 hover:opacity-100" title="刷新串口">
                <RefreshCw className="w-3 h-3" />
              </button>
            )}
          </div>

          <button
            onClick={handleConnectToggle}
            disabled={connecting}
            className={`h-[28px] px-3 text-[12px] ${state.connected ? 'studio-btn' : 'studio-btn-primary'}`}
          >
            {connecting ? '连接中…' : state.connected ? '断开' : '连接'}
          </button>

        </div>
        <div className="flex items-center gap-1.5">
          <button
            onClick={toggleDark}
            className="h-[28px] w-[28px] studio-btn flex items-center justify-center"
            title={dark ? '切换浅色外观' : '切换深色示波器外观'}
          >
            {dark ? <Sun className="w-3.5 h-3.5" /> : <Moon className="w-3.5 h-3.5" />}
          </button>

          {(state.running||state.calibrating)&&<button className="studio-btn h-[28px] px-2"
            onClick={state.calibrating?()=>api.stopCalibration().catch(e=>showToast(e.message,true)):handleStopRun}>
            停止
          </button>}
          <button
            onClick={handleEstop}
            className="h-[28px] px-3 rounded-md bg-red-600 hover:bg-red-500 text-white text-[12px] font-semibold flex items-center gap-1.5 transition-colors duration-75"
          >
            <OctagonAlert className="w-3.5 h-3.5 shrink-0" /> 急停
          </button>
        </div>
      </header>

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
      <StreamInterrupted.Provider value={streamBroken}>
      <main className="flex-1 min-h-0 overflow-hidden">
        <div className={tab === 'experiments' ? 'h-full' : 'hidden'}>
          <ExperimentLibrary revision={revision} state={displayState} samples={samples} dark={dark} visible={tab === 'experiments'} stop={handleStopRun}/>
        </div>
        {tab === 'trial' && (
          <TrialWorkspace
            state={displayState}
            samples={samples}
            groups={groups}
            setGroups={setGroups}
            globalPlan={globalPlan}
            setGlobalPlan={setGlobalPlan}
            canUndo={undoStack.length > 0}
            onUndo={handleUndo}
            dark={dark}
            scopePrefs={scopePrefs}
            onChangeScopePrefs={setScopePrefs}
            onStart={handleStartRun}
            onStop={handleStopRun}
            limitReport={limitReport}
            onInspectLimits={inspectLimits}
            onClearLimitReport={() => {limitRequest.current++;setLimitReport(null)}}
          />
        )}
        {tab === 'calibration' && (
          <CalibrationWizard key={revision}
            state={displayState}
            presets={presets}
            params={params}
            dark={dark}
            onRefreshPresets={refreshPresets}
            onRefreshParams={refreshParams}
            onToast={showToast}
          />
        )}
        {tab === 'device' && (
          <DeviceSafetyPanel
            state={displayState}
            params={params}
            paramsLoading={board !== null && (currentLookup?.loading ?? true)}
            paramsError={currentLookup?.error ?? ''}
            savingSafety={board !== null && savingSafetyFor === board}
            onRefreshParams={refreshParams}
            onSaveSafety={saveSafety}
            onToast={showToast}
          />
        )}
      </main>
      </StreamInterrupted.Provider>

      <footer className="h-[24px] shrink-0 px-3.5 hairline-t flex items-center justify-between text-[11px]" style={{ background: 'var(--chrome)', color: 'var(--muted)' }}>
        <div className="flex items-center gap-3 truncate">
          <span style={{ color: 'var(--ink-2)' }} className="truncate">{state.status}</span>
          {state.running && (
            <span className="tabular text-emerald-500 truncate">
              {state.runGroupName} · {state.runStepName} · 全局 {state.globalRound ?? 1} · 组内 {state.groupRound ?? state.runRound}
              {seekingLoad ? ' · 恒速寻压' : lockedLoad ? ' · 锁压执行' : ''}
              {' · '}{state.runElapsedS.toFixed(1)}
              {state.runTotalS > 0 ? ` / ${state.runTotalS.toFixed(1)} s` : ' s (无限)'}
            </span>
          )}
        </div>
        <div className="flex items-center gap-4 shrink-0 tabular">
          {state.archivePath && <button title={state.archivePath} onClick={() => window.prompt('本次试验原始记录目录（可复制）', state.archivePath)}>记录目录</button>}
          <span>本机方案 · {state.activePreset||'未保存'}{params&&activePreset&&(ffKey(activePreset.feedforward)===ffKey(params.feedforward)?' · 运行表一致':' · 运行表不同')}</span>
          <span>样本：{samples.length}</span>
        </div>
      </footer>

      {toast && (
        <div
          className="fixed bottom-8 right-4 z-50 px-3.5 py-2 rounded-lg text-xs font-medium shadow-lg hairline backdrop-blur-md"
          style={{
            background: toast.err ? 'rgba(220,38,38,0.92)' : 'var(--elevated)',
            color: toast.err ? '#ffffff' : 'var(--ink)'
          }}
        >
          {toast.msg}
        </div>
      )}
    </div>
  );
}
