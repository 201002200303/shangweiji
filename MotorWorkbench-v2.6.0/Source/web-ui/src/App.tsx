import {useCallback,useEffect,useLayoutEffect,useMemo,useRef,useState} from 'react';
import {api,subscribeStream} from './api';
import type {AppState,BenchPreset,BoardIdentity,BoardParams,Sample} from './types';
import {resolve,type Bench} from './components/Bench';
import {flashError, ffKey} from './utils/bench';
import {workspace} from './utils/workspace';
import type {CommitSettings} from './components/BoardSettings';
import {ExperimentLibrary} from './components/ExperimentLibrary';
import {defaultScopePrefs,ScopePrefs,StreamInterrupted} from './components/UPlotOscilloscope';
import {SessionAlerts,SessionFooter} from './components/SessionStatus';
import {RunArchiveBar} from './components/RunArchiveBar';
import {TopNav} from './components/TopNav';
import {TrialSession} from './components/TrialSession';
import {SetupWizard} from './components/SetupWizard';
import {DeviceHub} from './components/DeviceHub';
import type {DeviceTab,MainTab,Session,WizardMode} from './components/session';
import './workbench.css';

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
  const [tab,setTab]=useState<MainTab>('trial');
  const [deviceTab,setDeviceTab]=useState<DeviceTab>('device');
  const [wizardMode,setWizardMode]=useState<WizardMode>();
  const [bench,setBench]=useState<Bench>();
  const [benchError,setBenchError]=useState('');
  const [reference,compare]=useState<{board:BoardIdentity;p:BoardParams;title:string}>();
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
  const [toast, setToast] = useState<{ msg: string; err?: boolean } | null>(null);
  const [connecting, setConnecting] = useState<boolean>(false);
  const [presetBusy, setPresetBusy] = useState(false);

  const [streamBroken, setStreamBroken] = useState(false);

  const activePreset = presets.find(p => p.name === state.activePreset);
  const occupied = state.running || state.calibrating || state.debugging;
  const [applying,setApplying]=useState(false);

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
      setDark(!dark);
      persistPrefs(scopePrefs,!dark);
    });
  }, [dark, scopePrefs, persistPrefs]);

  const showToast = useCallback((msg: string, err = false) => setToast({ msg, err }), []);

  useEffect(() => {
    if (!toast) return;
    const t = setTimeout(() => setToast(null), 4000);
    return () => clearTimeout(t);
  }, [toast]);

  useEffect(() => {
    document.documentElement.classList.toggle('dark', dark);
  }, [dark]);

  const refreshId=useRef(0);
  const refreshPresets = useCallback(async () => {
    const id=++refreshId.current;
    try {
      const [data, snapshot, fixture] = await Promise.all([api.getPresets(),api.getState(),resolve()]);
      if(id!==refreshId.current)return;
      if((fixture.presetName||'')!==data.activePreset)throw Error('装夹选择已变化，请重新载入方案');
      setBenchError('');
      setBench(fixture);
      setPresets(data.presets);
      setState(s => ({...s, activePreset:data.activePreset, scanId:snapshot.scanId, scanCurve:snapshot.scanCurve,
        calFit:snapshot.calFit,calVerify:snapshot.calVerify,calMessage:snapshot.calMessage,calPoints:snapshot.calPoints,
        scannedAt:snapshot.scannedAt,calStopReason:snapshot.calStopReason,calProgress:snapshot.calProgress}));
      setRevision(n=>n+1);
    } catch(e:any) {
      if(id!==refreshId.current)return;
      setBenchError(e.message);
      throw e;
    }
  }, []);

  const selectPreset = async (name: string) => {
    setPresetBusy(true);
    try {
      const result = await api.applyPreset(name);
      await refreshPresets();
      const ff = result.preset.feedforward;
      if (ff?.length && board && params && ffKey(params.feedforward) !== ffKey(ff)) {
        const synced = await commit({ feedforward: ff });
        showToast(synced ? `已切换至「${name}」并同步制动曲线至台架` : `已切换至「${name}」，制动曲线同步未确认`, !synced);
      } else {
        showToast(result.preset.context ? `已切换至「${name}」` : `已载入旧版方案「${name}」（保留当前装夹）`);
      }
    } catch(e:any) { showToast(e.message,true); }
    finally { setPresetBusy(false); }
  };
  const displayState=streamBroken?{...state,latest:null}:state;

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
    void refreshPresets().catch(()=>{});

    let interrupted=false, gap=false;
    return subscribeStream(
      (s) => {
        setState(s);
        if(interrupted){
          interrupted=false;
          setStreamBroken(false);
          void refreshParams();
        }
      },
      (batch) => {
        if (!batch.length) return;
        if(gap){
          batch[0]={...batch[0],gapBefore:true};
          gap=false;
        }
        setSamples((prev) => {
          // 各轮试验从零计时，首批新数据替换上一轮。
          if (prev.length && batch[0].t < prev[prev.length - 1].t) return batch;
          return prev.length > 15000 ? prev.slice(-12000).concat(batch) : prev.concat(batch);
        });
      },
      ()=>{ interrupted=gap=true;setStreamBroken(true); }
    );
  }, [refreshPresets,refreshParams]);

  const handleConnectToggle = async () => {
    setConnecting(true);
    if (state.connected) {
      try {
        const result = await api.disconnect();
        setState(result);
        const unconfirmed = result.stopResult === 'Unconfirmed';
        showToast(unconfirmed ? result.stopMessage : '已断开板卡连接', unconfirmed);
      } catch (e: any) { showToast(e.message, true); }
      finally { setConnecting(false); }
      return;
    }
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

  const handleClearFault = async () => {
    try {
      const result = await api.clearFault();
      setState(result);
      await refreshParams();
      showToast('故障已清除，台架恢复待机');
    } catch (e: any) { showToast(e.message, true); }
  };

  const handleStopRun = async () => {
    try {
      const result = await api.stopRun();
      if (result.stopMessage) showToast(result.stopMessage, result.stopResult === 'Unconfirmed');
    } catch (e: any) { showToast(e.message, true); }
  };

  const navigate = (next:MainTab) => {
    setWizardMode(undefined);
    setTab(next);
  };
  const stop = async () => {
    try {
      if (state.calibrating) {
        const result=await api.stopCalibration();
        if(result.stopMessage)showToast(result.stopMessage,result.stopResult==='Unconfirmed');
      } else if (state.debugging) {
        const result=await api.setDebug(false);
        showToast(result.stopMessage||'已请求停止调试',result.stopResult==='Unconfirmed');
      } else await handleStopRun();
    } catch(e:any) {showToast(e.message,true)}
  };
  const session:Session = {
    state:displayState, bench, preset:activePreset, presets, params:streamBroken?null:params,
    busy:occupied||applying||presetBusy||connecting, applying, loading:!!board&&(currentLookup?.loading??true),
    error:streamBroken?'数据流中断，等待重新读取':currentLookup?.error, commit, refreshBoard:refreshParams, refresh:refreshPresets,
    notify:showToast, setup:setWizardMode
  };
  const libraryVisible=!wizardMode&&tab==='experiments';
  return (
    <div className="h-screen w-screen flex flex-col overflow-hidden">
      <TopNav session={session} tab={tab} deviceTab={deviceTab} wizard={!!wizardMode} navigate={navigate}
        selectPreset={selectPreset} target={selectedTarget} setTarget={port=>{setSelectedTarget(port);workspace.set('target',port)}}
        connecting={connecting} connect={handleConnectToggle} ports={handleRefreshPorts}
        dark={dark} toggleDark={toggleDark} stop={stop} estop={handleEstop} clearFault={handleClearFault}/>
      {benchError&&<p role="alert" className="mw-advice px-4 text-xs">
        {benchError} <button className="underline" onClick={()=>refreshPresets().catch(()=>{})}>重新载入装夹</button>
      </p>}
      <SessionAlerts state={state} streamBroken={streamBroken} inputNotice={inputNotice} setInputNotice={setInputNotice}/>
      <RunArchiveBar state={state} sampleCount={state.historyCount || samples.length} notify={showToast}
        onPathChanged={(nextPath)=>setState(prev=>({...prev, archivePath: nextPath}))}/>
      <StreamInterrupted.Provider value={streamBroken}>
        <main className="flex-1 min-h-0 overflow-hidden">
          <div className={libraryVisible?'h-full':'hidden'}>
            <ExperimentLibrary fixtureKey={bench?.fixtureKey||''} refreshBoard={refreshParams} revision={revision}
              state={displayState} samples={samples} dark={dark} visible={libraryVisible} stop={handleStopRun}/>
          </div>
          {wizardMode&&bench?<SetupWizard mode={wizardMode} session={session} bench={bench} dark={dark} exit={()=>navigate('trial')}/>:
            tab==='trial'?<TrialSession session={session} samples={samples} dark={dark} scopePrefs={scopePrefs}
              setScopePrefs={setScopePrefs} handleStopRun={handleStopRun} clearSamples={()=>setSamples([])}
              board={board} revision={revision}/>:
            tab==='device'&&<DeviceHub session={session} tab={deviceTab} navigate={setDeviceTab}
              reference={reference?.board===board?reference:undefined}/>}
        </main>
      </StreamInterrupted.Provider>
      <SessionFooter state={state} count={samples.length} notify={showToast}/>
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
