import React, { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react';
import { api, subscribeStream } from './api';
import {
  AppState, BenchPreset, BoardIdentity, BoardParams, defaultGlobalPlan, GlobalPlanConfig, Sample,
  TRIAL_TEMPLATES, TrialGroup
} from './types';
import { TrialWorkspace } from './components/TrialWorkspace';
import {BenchButton,label,resolve} from './components/Bench';
import {ffKey, flashError} from './utils/bench';
import {workspace} from './utils/workspace';
import {CommitSettings, RunningSettings} from './components/BoardSettings';
import {ProductLibrary} from './components/ProductLibrary';
import {HelpPanel} from './components/HelpPanel';
import { ExperimentLibrary } from './components/ExperimentLibrary';
import { defaultScopePrefs, ScopePrefs, StreamInterrupted } from './components/UPlotOscilloscope';
import { CalibrationWizard } from './components/CalibrationWizard';
import { DeviceSafetyPanel } from './components/DeviceSafetyPanel';
import { Activity, Compass, Shield, OctagonAlert, Sun, Moon, RefreshCw, Database, Settings2 } from 'lucide-react';

import type {Bench} from './components/Bench';
import {ContextStrip} from './components/ContextStrip';
import {MountWorkspace} from './components/MountWorkspace';
import {DeviceOverview} from './components/DeviceOverview';
import {currentLabel} from './utils/engineering';
import './workbench.css';
type TabKey = 'trial' | 'calibration' | 'device' | 'experiments' | 'products';

const INITIAL_STATE: AppState = {
  version: '3.0.0',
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
  const [revision, setRevision] = useState(0);
  const [tab,setTab]=useState<TabKey>(()=> {
    const key=workspace.get<string>('tab','trial');
    return ['trial','experiments','device','calibration','products'].includes(key)?key as TabKey:'trial';
  });
  const preferenceError=React.useSyncExternalStore(workspace.subscribe,workspace.error);
  const [help,setHelp]=useState(false);
  const [selection,pick]=useState<{id:string;kind:string}>();
  const [fixtureKey,setFixtureKey]=useState('');
  const [fixtureName,setFixtureName]=useState('');
  const [bench,setBench]=useState<Bench>();
  const [chosen,choose]=useState('');
  const [reference,compare]=useState<{board:BoardIdentity;p:BoardParams;title:string}>();
  useEffect(()=>{
    let current=true;
    resolve().then(b=>{if(current){setBench(b);setFixtureKey(b.fixtureKey);setFixtureName(label(b))}})
      .catch(()=>{if(current){setBench(undefined);setFixtureKey('');setFixtureName('')}});
    return ()=>{current=false};
  },[revision]);
  const [limitReport, setLimitReport] = useState<{errors:string[]; details:string[]}|null>(null);
  const [inputNotice, setInputNotice] = useState('');
  useEffect(() => {
    const notify = (event: Event) => setInputNotice((event as CustomEvent<string>).detail);
    window.addEventListener('mwb-input-limit', notify);
    return () => window.removeEventListener('mwb-input-limit', notify);
  }, []);
  const [dark,setDark]=useState(false);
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
  const changesPending = useRef(false);
  const [selectedTarget, setSelectedTarget] = useState<string>('h723-virtual');
  const [groups, setGroupsState] = useState<TrialGroup[]>(() => TRIAL_TEMPLATES[0].groups());
  const [globalPlan, setGlobalPlan] = useState<GlobalPlanConfig>(() => defaultGlobalPlan());

  const [undoStack,setUndoStack]=useState<TrialGroup[][]>([]);
  const draftKey=fixtureKey?'composer3:'+JSON.stringify([fixtureKey,bench?.presetName||'']):'';
  const [opened,openDraft]=useState('');
  useLayoutEffect(()=>{
    if(!draftKey||opened===draftKey)return;
    const stored=workspace.get<{groups:TrialGroup[];globalPlan:GlobalPlanConfig;chosen:string}|null>(draftKey,null);
    setGroupsState(stored?.groups||TRIAL_TEMPLATES[0].groups());
    setGlobalPlan(stored?.globalPlan||defaultGlobalPlan());
    choose(stored?.chosen||'');
    setUndoStack([]);openDraft(draftKey);
  },[draftKey,opened]);
  useEffect(()=>{
    if(opened&&draftKey===opened)workspace.set(opened,{groups,globalPlan,chosen});
  },[groups,globalPlan,chosen,opened,draftKey]);
  const [toast, setToast] = useState<{ msg: string; err?: boolean } | null>(null);
  const [connecting, setConnecting] = useState<boolean>(false);
  const [panelOpen,setPanelOpen]=useState(false);
  const [presetBusy, setPresetBusy] = useState(false);

  const [streamBroken, setStreamBroken] = useState(false);

  const activePreset = presets.find(p => p.name === state.activePreset);
  const occupied = state.running || state.calibrating || state.debugging;
  const [applying,setApplying]=useState(false);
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

  useEffect(()=>{setPanelOpen(false)},[activePreset,board]);
  useEffect(()=>{
    const key=(e:KeyboardEvent)=>{
      if(e.key==='F1'){e.preventDefault();setPanelOpen(false);setHelp(v=>!v)}
      if(e.key==='Escape'){setHelp(false);setPanelOpen(false)}
    };
    window.addEventListener('keydown',key);
    return ()=>window.removeEventListener('keydown',key);
  },[]);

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
      compare(prev=>prev?.board===currentBoard?prev:{board:currentBoard,p:snapshot.params,title:'首次读回 RAM'});
      return snapshot.params;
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

  const commit:CommitSettings=async(patch,operation='apply')=>{
    if(!board||!params||board!==boardRef.current||changesPending.current||occupied)return false;
    changesPending.current=true;
    setApplying(true);
    readRequest.current?.abort();
    try{
      const saved=await api.commitSettings(board,params.digest,patch,operation);
      if(board!==boardRef.current)return false;
      if(saved.bootId!==board.bootId||saved.connectionId!==board.connectionId)throw Error('板卡连接已变化');
      readRequest.current?.abort();
      setParamsLookup({board,params:saved.params,loading:false,error:''});
      if(operation==='defaults')compare({board,p:saved.params,title:'最近提交值（待重启核对）'});
      showToast(operation==='defaults'?'上电默认值已提交 · 运行值已核对，待重启复核':
        operation==='restore'?'已撤销上次应用 · 运行值已核对':'临时应用成功 · RAM 已核对');
      return true;
    }catch(e){
      if(board===boardRef.current){showToast(flashError(e),true);await refreshParams()}
      return false;
    }finally{changesPending.current=false;setApplying(false)}
  };

  useEffect(() => {
    api.getState().then((s) => {
      setState(s);
      if(!s.connected){
        const wanted=workspace.get<string>('target','');
        setSelectedTarget(wanted==='h723-virtual'||s.ports.includes(wanted)?wanted:
          s.ports.includes('COM13')?'COM13':s.ports[0]||'h723-virtual');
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
      await api.startRunGroups(groups,globalPlan,onlyChecked,previewOnly,fixtureKey);
    } catch (e: any) { showToast(e.message, true); }
  };

  const handleStopRun = async () => {
    try {
      const result = await api.stopRun();
      if (result.stopMessage) showToast(result.stopMessage, result.stopResult === 'Unconfirmed');
    } catch (e: any) { showToast(e.message, true); }
  };

  const switchTab = (next: TabKey) => {
    setPanelOpen(false);
    setHelp(false);
    if(next!=='calibration')pick(undefined);
    workspace.set('tab',next);
    if (next === tab) return;
    withTransition(() => setTab(next));
  };

  const selected=groups.flatMap(g=>g.steps).find(s=>s.id===chosen)||groups[0]?.steps[0];
  const referenceValues=reference?.board===board?reference:undefined;
  const testing=tab==='trial'||tab==='experiments';
  const prepare=async()=>{
    const saved=workspace.get<{groups:TrialGroup[];globalPlan:GlobalPlanConfig}|null>(draftKey,null);
    if(saved?.groups){setGroups(JSON.parse(JSON.stringify(saved.groups)),true);setGlobalPlan({...saved.globalPlan})}
    const read=board?await refreshParams():null;
    showToast(!read?'草稿已准备 · RAM 未核对，未输出':activePreset&&ffKey(read.feedforward)===ffKey(activePreset.feedforward)?
      '复测草稿已准备 · 运行表与本机一致，未输出':'草稿已准备 · 已读取 RAM，请核对制动表，未输出');
    switchTab('trial');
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
              { id: 'calibration', label: '台架与标定', icon: Settings2 },
              { id: 'trial', label: '试验工作台', icon: Activity },
              { id: 'products', label: '产品库', icon: Database },
              { id: 'device', label: '设备与安全', icon: Shield }
            ].map((item) => {
              const Icon = item.icon;
            const active = tab === item.id || (item.id==='trial'&&tab==='experiments');
              return (
                <button
                  key={item.id}
                onClick={() => switchTab(item.id==='trial'&&workspace.get<string>('workbenchView','trial')==='experiments'?'experiments':item.id as TabKey)}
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

          <div className="flex items-center gap-1.5 h-[28px] px-2 rounded-md hairline" style={{ background: 'var(--surface-2)' }}>
            <span className={`w-1.5 h-1.5 rounded-full shrink-0 ${state.connected ? 'bg-emerald-500' : 'bg-zinc-500'}`} />
            <select
              value={state.connected ? (state.transport === 'h723-virtual' ? 'h723-virtual' : state.port) : selectedTarget}
              disabled={state.connected}
              onChange={e=>{setSelectedTarget(e.target.value);workspace.set('target',e.target.value)}}
              className="max-w-[130px] bg-transparent tabular text-[11.5px] outline-none cursor-pointer disabled:opacity-75"
              style={{ color: 'var(--ink)' }}
            >
              <option value="h723-virtual" style={{ background: 'var(--chrome)', color: 'var(--ink)' }}>虚拟 H723 (v2.4.3)</option>
              {state.ports.map((p) => (
                <option key={p} value={p} style={{ background: 'var(--chrome)', color: 'var(--ink)' }}>{p} · 实机 H723</option>
              ))}
            </select>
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
          <button title="帮助 (F1)" aria-label="帮助" onClick={()=>{setPanelOpen(false);setHelp(!help)}} className="studio-btn h-7 w-7 font-semibold">?</button>
          {help&&<HelpPanel topic={tab} close={()=>setHelp(false)}/>}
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
      <ContextStrip bench={bench} params={params} state={displayState} preset={activePreset}
        trial={tab==='experiments'?'按试验包':currentLabel(selected)}>
            <RunningSettings params={params} preset={activePreset} busy={occupied||applying||!board}
              commit={commit} refresh={refreshParams} error={currentLookup?.error} open={panelOpen}
              show={open=>{setHelp(false);setPanelOpen(open)}}/>
      </ContextStrip>
      {testing&&<div className="mw-testbar">
        <div className="mw-switch">{(['trial','experiments'] as const).map((v,i)=>
          <button key={v} aria-pressed={tab===v} onClick={()=>{workspace.set('workbenchView',v);switchTab(v)}}>{i?'标准试验库':'自由编排'}</button>)}</div>
        <span>{state.running?'正在执行 · '+(state.runStepName||state.status):tab==='trial'?'组合与波形段':'热平衡 · 刚度 · 背隙 · 恒速扫点'}</span>
      </div>}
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
          <ExperimentLibrary fixtureKey={fixtureKey} refreshBoard={refreshParams} revision={revision} state={displayState} samples={samples} dark={dark} visible={tab === 'experiments'} stop={handleStopRun}/>
        </div>
        {tab === 'trial' && (
            <TrialWorkspace key={opened} bench={bench} chosen={chosen} choose={choose}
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
        {tab==='products'&&<ProductLibrary disabled={occupied||applying||presetBusy}
          select={p=>{switchTab('calibration');pick(p)}} refresh={refreshPresets}/>}
        {tab === 'calibration' && (
            <MountWorkspace key={fixtureKey} bench={bench} state={displayState} params={params} busy={occupied||applying||presetBusy}
              preset={activePreset} prepare={prepare} refresh={refreshPresets} notify={showToast} skip={()=>pick({id:'custom',kind:'module'})}
              tools={<>
          <label className="flex items-center gap-1.5">
            <span className="text-[11px]">台架方案</span>
            <select aria-label="台架方案" className="studio-input h-[28px] w-[145px] min-[1450px]:w-[180px] px-1.5" title={activePreset?.name||'当前装夹草稿'}
              disabled={presetBusy||applying||occupied} value={activePreset?.name||''}
              onChange={e=>{if(e.target.selectedOptions[0].dataset.manage)switchTab('calibration');else void selectPreset(e.target.value)}}>
              {!activePreset&&<option value="" disabled>未保存的装夹</option>}
              {presets.map(p=><option value={p.name} key={p.name}>{p.name}</option>)}
              <option data-manage="1" value="">管理方案 / 新建…</option>
            </select>
          </label>
          <BenchButton revision={revision} busy={occupied||applying||presetBusy} selection={selection}
            onOpen={()=>{setPanelOpen(false);setHelp(false)}} onSaved={fresh=>{if(fresh){workspace.set('calStep',1);switchTab('calibration')}void refreshPresets();showToast('装夹已保存 · 原方案保留，板卡未改动')}} onError={showToast}/>
              </>}>
            <CalibrationWizard key={revision+'|'+fixtureKey} commit={commit} applying={applying}
            fixtureKey={fixtureKey} fixtureName={fixtureName}
            state={displayState}
            presets={presets}
            params={params}
            dark={dark}
            onRefreshPresets={refreshPresets}
            onRefreshParams={refreshParams}
            onToast={showToast}
            />
            </MountWorkspace>
        )}
        {tab === 'device' && (
          <DeviceSafetyPanel
              reference={referenceValues?.p}
              overview={<DeviceOverview state={displayState} params={params} preset={activePreset} reference={referenceValues?.p} referenceName={referenceValues?.title||'首次读回 RAM'}/>} 
            state={displayState}
            params={params}
            paramsLoading={board !== null && (currentLookup?.loading ?? true)}
            paramsError={currentLookup?.error ?? ''}
            savingSafety={applying}
            onRefreshParams={refreshParams}
            onSaveSafety={commit}
            onToast={showToast}
          />
        )}
      </main>
      </StreamInterrupted.Provider>

      <footer className="h-[24px] shrink-0 px-3.5 hairline-t flex items-center justify-between text-[11px]" style={{ background: 'var(--chrome)', color: 'var(--muted)' }}>
        <div className="flex items-center gap-3 truncate">
          {preferenceError&&<button className="text-orange-500" onClick={workspace.retry}>{preferenceError} · 重试</button>}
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
