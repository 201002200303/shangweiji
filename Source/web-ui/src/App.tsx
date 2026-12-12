import React, { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react';
import { api, subscribeStream } from './api';
import {
  AppState, BenchPreset, BoardIdentity, BoardParams, defaultGlobalPlan, GlobalPlanConfig, SafetyParamsPatch, Sample,
  TRIAL_TEMPLATES, TrialGroup
} from './types';
import { TrialWorkspace } from './components/TrialWorkspace';
import {BenchButton} from './components/Bench';
import { ExperimentLibrary } from './components/ExperimentLibrary';
import { defaultScopePrefs, ScopePrefs } from './components/UPlotOscilloscope';
import { CalibrationWizard } from './components/CalibrationWizard';
import { DeviceSafetyPanel } from './components/DeviceSafetyPanel';
import { Activity, Compass, Shield, OctagonAlert, Sun, Moon, RefreshCw, Cpu } from 'lucide-react';

type TabKey = 'trial' | 'calibration' | 'device' | 'experiments';

const INITIAL_STATE: AppState = {
  version: '2.5.0',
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
  activePreset: '小电机+小磁粉制动器',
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
  useEffect(() => setLimitReport(null), [groups, globalPlan, state.connectionId, paramsLookup]);
  const [undoStack, setUndoStack] = useState<TrialGroup[][]>([]);
  const [toast, setToast] = useState<{ msg: string; err?: boolean } | null>(null);
  const [connecting, setConnecting] = useState<boolean>(false);
  const [flashOpen, setFlashOpen] = useState(false);
  const [flashPresetName, setFlashPresetName] = useState('');
  const [flashBusy, setFlashBusy] = useState(false);
  const [flashMsg, setFlashMsg] = useState('');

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
    try { setPresets((await api.getPresets()).presets); } catch { }
  }, []);

  useEffect(() => {
    if (!flashPresetName || !presets.some((p) => p.name === flashPresetName)) {
      setFlashPresetName(presets.find((p) => p.name === state.activePreset)?.name || presets[0]?.name || '');
    }
  }, [presets, state.activePreset, flashPresetName]);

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
      if (board === boardRef.current) showToast(error instanceof Error ? error.message : '安全参数写入失败', true);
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

    return subscribeStream(
      (s) => setState(s),
      (batch) => {
        if (!batch.length) return;
        setSamples((prev) => {
          // 各轮试验从零计时，首批新数据替换上一轮。
          if (prev.length && batch[0].t < prev[prev.length - 1].t) return batch;
          return prev.length > 15000 ? prev.slice(-12000).concat(batch) : prev.concat(batch);
        });
      }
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
    const preset = presets.find((p) => p.name === flashPresetName);
    if (!preset || !board) return;
    setFlashBusy(true);
    setFlashMsg('');
    try {
      await api.applyPreset(preset.name);
      await api.writeParams(board, { feedforward: preset.feedforward });
      await api.writeParams(board, {
        motorLimitMa: Math.round(preset.maxCurrentA * 1000),
        dacLimitMv: preset.dacLimitMv
      });
      await refreshParams();
      setFlashMsg(`已写入板卡 Flash：${preset.name}`);
      showToast(`已将「${preset.name}」写入板卡 Flash`);
    } catch (e: any) {
      setFlashMsg(`写入失败：${e.message}`);
    } finally {
      setFlashBusy(false);
    }
  };

  const inspectLimits = async (onlyChecked:boolean) => {
    try {
      const {review} = await api.limits(groups, globalPlan, onlyChecked);
      setLimitReport({...review,details:[(onlyChecked ? '勾选段' : '全部段') + ' · ' + new Date().toLocaleString(), ...review.details]});
    } catch (e:any) { setLimitReport({errors:[e.message],details:[]}); }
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
      {/* Slim 44px Studio Header */}
      <header className="h-[44px] shrink-0 px-3.5 hairline-b flex items-center justify-between gap-4" style={{ background: 'var(--chrome)' }}>
        <div className="flex items-center gap-3 min-[1440px]:gap-5 h-full">
          <div className="flex items-center gap-2 whitespace-nowrap">
            <svg width="18" height="18" viewBox="0 0 24 24" fill="none" className="shrink-0">
              <rect x="2.5" y="2.5" width="19" height="19" rx="4.5" stroke="currentColor" strokeWidth="1.7" opacity="0.85" />
              <path d="M5.5 14.5L9 10L12.5 14L16 8.5L18.5 11.5" stroke="#38bdf8" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" />
            </svg>
            <span className="text-[13px] font-semibold tracking-tight">MotorWorkbench</span>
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

        <div className="flex items-center gap-2 text-xs whitespace-nowrap shrink-0">
          {state.firmware && (
            <span className="hidden lg:inline-flex items-center gap-1.5 tabular text-[11px] px-2 py-1 rounded-md hairline" style={{ color: 'var(--muted)' }}>
              <span className="w-1.5 h-1.5 rounded-full bg-emerald-500" />
              FW {state.firmware} · {state.periodMs}ms
            </span>
          )}

          <div className="flex items-center gap-1.5 h-[28px] px-2 rounded-md hairline" style={{ background: 'var(--surface-2)' }}>
            <span className={`w-1.5 h-1.5 rounded-full shrink-0 ${state.connected ? 'bg-emerald-500' : 'bg-zinc-500'}`} />
            <select
              value={state.connected ? (state.transport === 'h723-virtual' ? 'h723-virtual' : state.port) : selectedTarget}
              disabled={state.connected}
              onChange={(e) => setSelectedTarget(e.target.value)}
              className="bg-transparent tabular text-[11.5px] outline-none cursor-pointer disabled:opacity-75"
              style={{ color: 'var(--ink)' }}
            >
              <option value="h723-virtual" style={{ background: 'var(--chrome)', color: 'var(--ink)' }}>虚拟 H723 (v2.4.3)</option>
              {state.ports.map((p) => (
                <option key={p} value={p} style={{ background: 'var(--chrome)', color: 'var(--ink)' }}>{p} · 实机 H723</option>
              ))}
            </select><BenchButton/>
            <div className="relative">
              <button
                type="button"
                onClick={() => { setFlashOpen((v) => !v); setFlashMsg(''); }}
                className="h-[24px] px-2 rounded hairline text-[11px] font-medium flex items-center gap-1 whitespace-nowrap"
                style={{ background: 'var(--surface)', color: 'var(--ink)' }}
                title="查看板卡当前 Flash 参数，或将本机标定方案写入板卡 Flash"
              >
                <Cpu className="w-3 h-3 shrink-0" />
                <span>Flash<span className="hidden min-[1440px]:inline"> · {params
                  ? `${(params.motorLimitMa / 1000).toFixed(1)}A / ${params.feedforward.length}点`
                  : (state.connected ? '读取中' : '未连接')}</span></span>
              </button>
              {flashOpen && (
                <div className="absolute right-0 top-[30px] z-50 w-[330px] p-3 rounded-lg hairline shadow-xl text-xs space-y-2.5" style={{ background: 'var(--surface)' }}>
                  <div className="flex items-center justify-between font-semibold">
                    <span>板卡 Flash 当前生效参数</span>
                    <button type="button" onClick={() => setFlashOpen(false)} className="studio-btn px-1.5 py-0.5 text-[11px]">关闭</button>
                  </div>
                  {params ? (
                    <div className="grid grid-cols-2 gap-1.5 p-2 rounded text-[11px] tabular-nums" style={{ background: 'var(--surface-2)' }}>
                      <div>相电流上限: {(params.motorLimitMa / 1000).toFixed(1)} A</div>
                      <div>前馈表: {params.feedforward.length} 点</div>
                      <div>扭矩上限: {params.tripNm.toFixed(1)} N·m</div>
                      <div>DYN 小数位: {params.dynDecimals}</div>
                    </div>
                  ) : (
                    <div className="text-[11px]" style={{ color: 'var(--muted)' }}>请先连接 H723 板卡以读取当前 Flash 参数。</div>
                  )}
                  <div className="space-y-1.5 pt-1 hairline-t">
                    <div className="font-medium">将本机标定方案写入板卡 Flash</div>
                    <select
                      value={flashPresetName}
                      onChange={(e) => setFlashPresetName(e.target.value)}
                      className="studio-input w-full h-[28px] text-xs"
                      disabled={presets.length === 0}
                    >
                      {presets.length === 0 && <option value="">暂无本机标定方案</option>}
                      {presets.map((p) => (
                        <option key={p.name} value={p.name}>
                          {p.name} ({p.feedforward.length}点 · {p.maxCurrentA.toFixed(1)}A)
                        </option>
                      ))}
                    </select>
                    <div className="flex items-center gap-1.5">
                      <button
                        type="button"
                        disabled={!state.connected || state.running || state.calibrating || flashBusy || !flashPresetName}
                        onClick={handleWritePresetToFlash}
                        className="flex-1 h-[28px] rounded-md bg-emerald-600 hover:bg-emerald-500 text-white font-medium disabled:opacity-35"
                      >
                        {flashBusy ? '写入中...' : '写入板卡 Flash'}
                      </button>
                      <button
                        type="button"
                        onClick={() => { setFlashOpen(false); setTab('calibration'); }}
                        className="h-[28px] studio-btn px-2.5"
                      >
                        去标定
                      </button>
                    </div>
                    {flashMsg && <div className="text-[11px]" style={{ color: flashMsg.startsWith('写入失败') ? '#ef4444' : '#10b981' }}>{flashMsg}</div>}
                  </div>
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

          <button
            onClick={toggleDark}
            className="h-[28px] w-[28px] studio-btn flex items-center justify-center"
            title={dark ? '切换浅色外观' : '切换深色示波器外观'}
          >
            {dark ? <Sun className="w-3.5 h-3.5" /> : <Moon className="w-3.5 h-3.5" />}
          </button>

          <button
            onClick={handleEstop}
            className="h-[28px] px-3 rounded-md bg-red-600 hover:bg-red-500 text-white text-[12px] font-semibold flex items-center gap-1.5 transition-colors duration-75"
          >
            <OctagonAlert className="w-3.5 h-3.5 shrink-0" /> 急停
          </button>
        </div>
      </header>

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
      <main className="flex-1 min-h-0 overflow-hidden">
        <div className={tab === 'experiments' ? 'h-full' : 'hidden'}>
          <ExperimentLibrary state={state} samples={samples} dark={dark} visible={tab === 'experiments'} stop={handleStopRun}/>
        </div>
        {tab === 'trial' && (
          <TrialWorkspace
            state={state}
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
            onClearLimitReport={() => setLimitReport(null)}
          />
        )}
        {tab === 'calibration' && (
          <CalibrationWizard
            state={state}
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
            state={state}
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
          <span>本机存档 · {state.activePreset}</span>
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
