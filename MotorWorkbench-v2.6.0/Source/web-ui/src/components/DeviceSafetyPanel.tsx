import React, { useCallback, useEffect, useRef, useState } from 'react';
import {CommitSettings, StartupDefaults} from './BoardSettings';
import {workspace} from '../utils/workspace';
import { NumericInput } from './NumericInput';
import { api,req } from '../api';
import { AppState, BoardParams, SafetyParamsPatch } from '../types';
import { RefreshCw, Zap, Check, RotateCcw, RotateCw, Crosshair, Gauge } from 'lucide-react';

interface Props {
  overview:React.ReactNode;
  reference?:BoardParams;
  state: AppState;
  params: BoardParams | null;
  paramsLoading: boolean;
  paramsError: string;
  savingSafety: boolean;
  onRefreshParams: () => void;
  onSaveSafety: CommitSettings;
  onToast: (msg: string, isError?: boolean) => void;
}

const PROT_BITS = [
  { bit: 1, name: '电机 CAN 失联保护', desc: '反馈超时或驱动报错时立即停机' },
  { bit: 2, name: 'DYN-200 失联保护', desc: '扭矩传感器超时未刷新时停机' },
  { bit: 4, name: '48V 母线供电保护', desc: '欠压 / 过压 / 过流跳闸保护' },
  { bit: 8, name: '过温保护', desc: '板载 NTC 或电机超温立即停机' },
  { bit: 16, name: 'OUT1 回采失配保护', desc: 'DAC 指令与 ADC 回采偏差超限' },
  { bit: 32, name: '过载扭矩保护', desc: '超过过载跳闸阈值立即卸荷' }
];

const SAFETY_FIELDS = [
  { key: 'tripNm', label: '过载跳闸 (N·m)', step: 0.5 },
  { key: 'motorLimitA', label: '相电流上限 (A)', step: 0.5 },
  { key: 'dacLimitV', label: 'OUT1 上限 (V, 0=满)', step: 0.5 },
  { key: 'dacMismatchMv', label: 'OUT1 回采差 (mV)', step: 100 },
  { key: 'ntcTripC', label: 'NTC 过温 (°C)', step: 5 }
] as const;

type SafetyValues = Record<typeof SAFETY_FIELDS[number]['key'] | 'protectMask' | 'dynSign', number>;

export const DeviceSafetyPanel: React.FC<Props> = ({
  state, params, paramsLoading, paramsError, savingSafety, onRefreshParams, onSaveSafety, onToast,overview,reference
}) => {
  const [port,setPort]=useState(()=>workspace.get<string>('auxPort','')),[mode,setMode]=useState(()=>workspace.get<number>('auxMode',1));
  useEffect(()=>{workspace.set('auxPort',port);workspace.set('auxMode',mode)},[port,mode]);
  const aux=state.auxEncoder, channels=state.channels;
  useEffect(()=>{const poll=()=>req("/api/monitor").catch(()=>{});poll();const t=setInterval(poll,1500);return ()=>clearInterval(t)},[]);
  const act=(action:string)=>req("/api/aux-encoder/"+action,{method:"POST",body:JSON.stringify({port,vescMode:mode})}).catch(e=>onToast(e.message,true));
  const [debugTab, setDebugTab] = useState<'jog' | 'position' | 'effort' | 'continuous'>(()=>workspace.get('debugTab','jog'));
  useEffect(()=>workspace.set('debugTab',debugTab),[debugTab]);
  const [positionRpm,setPositionRpm]=useState(()=>workspace.get<number>('positionRpm',15));
  const [positionCurrent,setPositionCurrent]=useState(()=>workspace.get<number>('positionCurrent',2));
  const [positionBrake,setPositionBrake]=useState(()=>workspace.get<number>('positionBrake',0));
  const [jogRpm, setJogRpm] = useState<number>(()=>workspace.get<number>('jogRpm',15));
  const [jogCurrentA,setJogCurrentA]=useState(()=>workspace.get<number>("jogCurrentA",2));
  const [jogBrakeV,setJogBrakeV]=useState(()=>workspace.get<number>("jogBrakeV",0));
  const [stepDeg,setStepDeg]=useState(()=>workspace.get<number>('stepDeg',5));
  const positionInvalid=stepDeg<.1||stepDeg>3600||positionRpm<1||positionRpm>500||positionCurrent<.2||positionCurrent>409.5||positionBrake<0||positionBrake>10;
  useEffect(()=>{
    for(const [key,value] of Object.entries({stepDeg,positionRpm,positionCurrent,positionBrake,jogRpm,jogCurrentA,jogBrakeV}))workspace.set(key,value);
  },[stepDeg,positionRpm,positionCurrent,positionBrake,jogRpm,jogCurrentA,jogBrakeV]);
  const [effortA, setEffortA] = useState<number>(1.0);
  const [debugRpm, setDebugRpm] = useState<number>(0);
  const [debugCurrentA, setDebugCurrentA] = useState<number>(1.0);
  const [debugDacV, setDebugDacV] = useState<number>(0);
  const [holdingLabel, setHoldingLabel] = useState<string>('');
  const [phaseInfo, setPhaseInfo] = useState<string>('');

  const holdingRef = useRef<{pressId:number; pointerId:number; bootId:number; connectionId:number}>();
  const lastPress = useRef(0);
  const holdTimerRef = useRef<number | null>(null);

  const stopHold = useCallback(async (pointerId?: number) => {
    const press = holdingRef.current;
    if (!press || (pointerId !== undefined && press.pointerId !== pointerId)) return;
    if (holdTimerRef.current !== null) {
      window.clearInterval(holdTimerRef.current);
      holdTimerRef.current = null;
    }
    holdingRef.current = undefined;
    setHoldingLabel('');
    try {
      await api.setDebug(false, 0, 1, 0, { ...press, holdMode: true });
    } catch { }
  }, []);

  useEffect(() => {
    const onBlur = () => { void stopHold(); };
    const onVis = () => { if (document.hidden) void stopHold(); };
    window.addEventListener('blur', onBlur);
    document.addEventListener('visibilitychange', onVis);
    return () => {
      window.removeEventListener('blur', onBlur);
      document.removeEventListener('visibilitychange', onVis);
      void stopHold();
    };
  }, [stopHold]);

  const startHold = useCallback((
    pointerId: number, label: string,
    payload: {
      speedRpm: number;
      currentA: number;
      dacV: number;
      mode?: 'speed' | 'current' | 'position';
      positionDeltaDeg?: number;
    }
  ) => {
    if (!state.connected || state.running || state.calibrating) return;
    if (holdTimerRef.current !== null) {
      window.clearInterval(holdTimerRef.current);
      holdTimerRef.current = null;
    }
    if (state.bootId == null || state.connectionId == null) return;
    const pressId = Math.max(lastPress.current + 1, Math.floor((performance.timeOrigin + performance.now()) * 1000));
    lastPress.current = pressId;
    const press = {pressId, pointerId, bootId:state.bootId, connectionId:state.connectionId};
    holdingRef.current = press;
    setHoldingLabel(label);
    const send = (heartbeat: boolean) => {
      api.setDebug(true, payload.speedRpm, payload.currentA, payload.dacV, {
        mode: payload.mode || 'speed',
        ...press, holdMode: true,
        heartbeat,
        positionDeltaDeg: payload.positionDeltaDeg
      }).catch((e: any) => {
        if (holdingRef.current !== press) return;
        onToast(e.message, true);
        void stopHold();
      });
    };
    send(false);
    holdTimerRef.current = window.setInterval(() => {
      if (holdingRef.current === press) send(true);
    }, 150);
  }, [state.connected, state.running, state.calibrating, state.bootId, state.connectionId, onToast, stopHold]);

  const bindHold = (
    label: string,
    getPayload: () => {
      speedRpm: number;
      currentA: number;
      dacV: number;
      mode?: 'speed' | 'current' | 'position';
      positionDeltaDeg?: number;
    }
  ) => ({
    onPointerDown: (e: React.PointerEvent<HTMLButtonElement>) => {
      if (e.button !== 0) return;
      e.preventDefault();
      try { e.currentTarget.setPointerCapture(e.pointerId); } catch { }
      startHold(e.pointerId, label, getPayload());
    },
    onPointerUp: (e: React.PointerEvent<HTMLButtonElement>) => { void stopHold(e.pointerId); },
    onPointerCancel: (e: React.PointerEvent<HTMLButtonElement>) => { void stopHold(e.pointerId); },
    onLostPointerCapture: (e: React.PointerEvent<HTMLButtonElement>) => { void stopHold(e.pointerId); },
    onContextMenu: (e: React.MouseEvent) => e.preventDefault()
  });

  const handleZeroTorque = async () => {
    try {
      const r = await api.zeroTorque();
      onRefreshParams();
      onToast(`DYN-200 调零完成 · 零偏 ${r.dynZeroMilliNm} mN·m`);
    } catch (e: any) { onToast(e.message, true); }
  };

  const latest = state.latest;
  const debugDisabled = !state.connected || state.running || state.calibrating;

  const [edits, setEdits] = useState<{ source: BoardParams; values: Partial<SafetyValues> }>();
  const safetyValues = params && {
    dynSign:params.dynSign,protectMask: params.protectMask,
    tripNm: params.tripNm,
    dacLimitV: params.dacLimitMv / 1000,
    dacMismatchMv: params.dacMismatchMv,
    motorLimitA: params.motorLimitMa / 1000,
    ntcTripC: params.ntcTripC,
    ...(edits?.source === params ? edits.values : {})
  };
  const safetyLocked = !safetyValues || paramsLoading || savingSafety || state.running || state.calibrating || state.debugging;
  const patch: SafetyParamsPatch = {};
  if (params && safetyValues) {
    const proposed: Required<SafetyParamsPatch> = {
      dynSign:safetyValues.dynSign,protectMask: safetyValues.protectMask,
      tripNm: safetyValues.tripNm,
      motorLimitMa: Math.round(safetyValues.motorLimitA * 1000),
      dacLimitMv: Math.round(safetyValues.dacLimitV * 1000),
      dacMismatchMv: Math.round(safetyValues.dacMismatchMv),
      ntcTripC: safetyValues.ntcTripC
    };
    for (const key of Object.keys(proposed) as (keyof SafetyParamsPatch)[]) {
      if (proposed[key] !== params[key]) patch[key] = proposed[key];
    }
  }
  const hasChanges = Object.keys(patch).length > 0;

  const editSafety = (key: keyof SafetyValues, value: number) => {
    if (!params || safetyLocked) return;
    setEdits((previous) => ({
      source: params, values: { ...(previous?.source === params ? previous.values : {}), [key]: value }
    }));
  };

  const sendDebug = async (active: boolean, rpm = debugRpm, cur = debugCurrentA, dac = debugDacV) => {
    try {
      const result = await api.setDebug(active, rpm, cur, dac);
      if (!active && result.stopMessage) onToast(result.stopMessage, result.stopResult === 'Unconfirmed');
    } catch (e: any) { onToast(e.message, true); }
  };

  const queryPhase = async () => {
    try {
      const r = await api.phaseRange();
      setPhaseInfo(`E0 1C 相电流量程：${r.minA} A ~ +${r.maxA} A（刷新 ${r.ageMs} ms）`);
      onToast(`E0 1C：${r.minA} ~ +${r.maxA} A`);
    } catch (e: any) { onToast(e.message, true); }
  };

  return (
    <div className="h-full overflow-y-auto p-6">
      <div className="max-w-5xl mx-auto space-y-5">
        {overview}
        {/* Unified Live Telemetry & Measurement Channel Strip */}
        <section className="rounded-lg hairline p-3.5 space-y-3" style={{ background: 'var(--surface)' }}>
          <div className="flex items-center justify-between gap-2 text-xs">
            <h2 className="font-semibold text-[13px]">测量通道</h2>
            <span style={{ color: 'var(--muted)' }}>显示当前实时读数、刷新频率与延迟（超过 1 秒标橙）</span>
          </div>
          <div className="grid grid-cols-2 sm:grid-cols-3 md:grid-cols-6 gap-2 text-xs tabular">
            {([
              { label: '扭矩 · DYN-200', unit: 'N·m', digits: 3, ch: channels?.torque, fallback: latest?.torque, cls: 'text-orange-400' },
              { label: '电机角 · CAN1', unit: '°', digits: 2, ch: channels?.angle, fallback: latest?.angle, cls: '' },
              { label: '相电流 · CAN1', unit: 'A', digits: 3, ch: channels?.current, fallback: latest?.phaseA, cls: 'text-purple-400' },
              { label: '回采 · OUT1', unit: 'V', digits: 2, ch: channels?.voltage, fallback: latest?.outMeasV, cls: 'text-rose-400' },
              { label: `输出端 · ${aux ? `${aux.port} 模式${aux.mode}` : '未连接'}`, unit: '°', digits: 3, ch: aux?.reading, fallback: undefined, cls: '' }
            ] as const).map((item) => {
              const val = item.ch?.value ?? item.fallback;
              const ageMs = item.ch?.ageMs;
              const ageColor = ageMs == null ? 'var(--muted)' : ageMs > 1000 ? '#d97706' : '#10b981';
              return (
                <div key={item.label} className="px-2.5 py-2 rounded-md hairline" style={{ background: 'var(--surface-2)' }}>
                  <div className="text-[10.5px] truncate" style={{ color: 'var(--muted)' }} title={item.label}>{item.label}</div>
                  <div className={`text-[13px] font-semibold mt-0.5 truncate ${item.cls}`}>
                    {val == null ? '—' : `${val.toFixed(item.digits)} ${item.unit}`}
                  </div>
                  <div className="text-[10px] mt-0.5 flex items-center justify-between" style={{ color: ageColor }}>
                    <span>{item.ch?.updateHz != null ? `${item.ch.updateHz} Hz` : '—'}</span>
                    <span>● {ageMs == null ? '无信号' : `${ageMs} ms`}</span>
                  </div>
                </div>
              );
            })}
            <div className="px-2.5 py-2 rounded-md hairline" style={{ background: 'var(--surface-2)' }}>
              <div className="text-[10.5px] truncate" style={{ color: 'var(--muted)' }}>转速 · 母线 / 温度</div>
              <div className="text-[13px] font-semibold mt-0.5 truncate text-emerald-400">
                {latest?.speed != null ? `${latest.speed.toFixed(1)} rpm` : '—'}
              </div>
              <div className="text-[10px] mt-0.5 truncate" style={{ color: 'var(--muted)' }}>
                {latest?.busV != null ? `${latest.busV.toFixed(1)}V · ${latest.ntcC?.toFixed(0) ?? '--'}°C` : '母线 / NTC —'}
              </div>
            </div>
          </div>
          <div className="flex flex-wrap items-center gap-2 pt-1 hairline-t text-xs">
            <span className="text-[11px]" style={{ color: 'var(--muted)' }}>外接编码器（可选）：</span>
            <select className="studio-input h-[26px] text-xs" value={port} onChange={e => setPort(e.target.value)}>
              <option value="">选择串口</option>
              {state.ports.filter(p => p !== state.port).map(p => <option key={p}>{p}</option>)}
            </select>
            <select className="studio-input h-[26px] text-xs" value={mode} onChange={e => setMode(+e.target.value)} title="模式 2 为电角度，换算需核对电机极对数">
              <option value={1}>输出轴机械角</option>
              <option value={2}>转子电角度</option>
              <option value={4}>电机折算角</option>
            </select>
            <button className="studio-btn h-[26px] px-2.5 text-xs" disabled={!port} onClick={() => act('connect')}>连接 / 切换</button>
            {aux && (
              <>
                <button className="studio-btn h-[26px] px-2.5 text-xs" onClick={() => act('disconnect')}>断开</button>
                <button className="studio-btn h-[26px] px-2.5 text-xs" disabled={!aux.connected} onClick={() => act('zero')}>相对归零</button>
                <span className="text-[11px] tabular" style={{ color: 'var(--muted)' }}>
                  相对角 {aux.relativeDeg?.toFixed(3) ?? '—'}° · 坏帧 {aux.badFrames} · 超时恢复 {aux.gaps} 次{aux.lastError ? ` · ${aux.lastError}` : ''}
                </span>
              </>
            )}
          </div>
        </section>

        <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
          {/* Open-Loop Manual Debug & Press-and-Hold Jog Console */}
          <div className="rounded-lg hairline p-4 space-y-3.5" style={{ background: 'var(--surface)' }}>
            <div className="flex items-center justify-between gap-2">
              <div>
                <h3 className="text-[13.5px] font-semibold">手动调试与鼠标长按点动</h3>
                <p className="text-[11px] mt-0.5" style={{ color: 'var(--muted)' }}>
                  长按运行、松开即停（心跳超时 450 ms）。电流受板卡读回和协议共同限制。速度限流最高 6553.5 A，位置最高 409.5 A，两者按 0.1 A 向下量化。直接电流 −327.684 至 +327.674 A，分辨率 0.01 A。
                </p>
                <p className="text-[11px] mt-1" style={{ color: 'var(--muted)' }}>
                  仅制动器扫点时，实测相电流达到扫描设定上限的 95% 会结束该方向采样。板卡相电流上限保持不变。
                </p>
              </div>
              <span
                className="tabular text-[11px] px-2 py-0.5 rounded hairline shrink-0"
                style={{ color: (state.debugging || holdingLabel) ? '#f59e0b' : 'var(--muted)' }}
              >
                {holdingLabel || (state.debugging ? '持续输出中' : '待机')}
              </span>
            </div>

            {/* 4-Mode Debug Switcher */}
            <div className="grid grid-cols-4 p-0.5 rounded-md hairline text-[11px]" style={{ background: 'var(--surface-2)' }}>
              {([
                ['jog', '长按点动'],
                ['position', '微步定位'],
                ['effort', '恒流/抱闸'],
                ['continuous', '持续输出']
              ] as const).map(([key, label]) => (
                <button
                  key={key}
                  type="button"
                  onClick={() => { void stopHold(); setDebugTab(key); }}
                  className="py-1 rounded transition-colors"
                  style={{
                    background: debugTab === key ? 'var(--elevated)' : 'transparent',
                    color: debugTab === key ? 'var(--ink)' : 'var(--muted)',
                    fontWeight: debugTab === key ? 600 : 400
                  }}
                >
                  {label}
                </button>
              ))}
            </div>

            {/* Tab 1: Press-and-Hold Forward / Reverse Speed Jog */}
            {debugTab === 'jog' && (
              <div className="space-y-3 text-xs">
                <div className="grid grid-cols-3 gap-2">
                  <label className="space-y-1">
                    <span style={{ color: 'var(--muted)' }}>点动转速 (rpm)</span>
                    <NumericInput step={5} min={1} max={500} value={jogRpm} onChange={(v) => setJogRpm(Math.max(1, Math.abs(v)))}
                      className="w-full h-[30px] px-2 studio-input tabular" />
                  </label>
                  <label className="space-y-1">
                    <span style={{ color: 'var(--muted)' }}>限流上限 (A)</span>
                    <NumericInput step={0.5} min={0.2} value={jogCurrentA} onChange={(v) => setJogCurrentA(Math.max(0.2, v))}
                      className="w-full h-[30px] px-2 studio-input tabular" />
                  </label>
                  <label className="space-y-1">
                    <span style={{ color: 'var(--muted)' }}>联动 OUT1 (V)</span>
                    <NumericInput step={0.5} min={0} max={10} value={jogBrakeV} onChange={(v) => setJogBrakeV(Math.max(0, Math.min(10, v)))}
                      className="w-full h-[30px] px-2 studio-input tabular" />
                  </label>
                </div>

                <div className="flex items-center gap-1.5 flex-wrap">
                  <span className="text-[11px]" style={{ color: 'var(--muted)' }}>快捷转速：</span>
                  {[3, 10, 20, 40, 60].map((v) => (
                    <button
                      key={v}
                      type="button"
                      onClick={() => setJogRpm(v)}
                      className="px-2 py-0.5 rounded text-[11px] tabular studio-btn"
                      style={jogRpm === v ? { borderColor: 'rgba(56,189,248,0.6)', color: 'var(--ink)' } : undefined}
                    >
                      {v} rpm
                    </button>
                  ))}
                </div>

                <div className="grid grid-cols-2 gap-2.5 pt-1 select-none">
                  <button
                    type="button"
                    disabled={debugDisabled}
                    {...bindHold(`反转 -${jogRpm} rpm`, () => ({
                      mode: 'speed', speedRpm: -Math.abs(jogRpm), currentA: jogCurrentA, dacV: jogBrakeV
                    }))}
                    className={`h-[44px] rounded-lg text-xs font-semibold flex items-center justify-center gap-2 transition-all touch-none disabled:opacity-35 ${
                      holdingLabel.startsWith('反转')
                        ? 'bg-amber-500 text-black shadow-inner scale-[0.98]'
                        : 'studio-btn hover:border-amber-400/60'
                    }`}
                  >
                    <RotateCcw className="w-4 h-4" /> 按住反转 (-{jogRpm} rpm)
                  </button>
                  <button
                    type="button"
                    disabled={debugDisabled}
                    {...bindHold(`正转 +${jogRpm} rpm`, () => ({
                      mode: 'speed', speedRpm: Math.abs(jogRpm), currentA: jogCurrentA, dacV: jogBrakeV
                    }))}
                    className={`h-[44px] rounded-lg text-xs font-semibold flex items-center justify-center gap-2 transition-all touch-none disabled:opacity-35 ${
                      holdingLabel.startsWith('正转')
                        ? 'bg-emerald-500 text-black shadow-inner scale-[0.98]'
                        : 'studio-btn-primary'
                    }`}
                  >
                    <RotateCw className="w-4 h-4" /> 按住正转 (+{jogRpm} rpm)
                  </button>
                </div>
              </div>
            )}

            {/* Tab 2: Relative Position Micro-Step Jog */}
            {debugTab === 'position' && (
              <div className="space-y-3 text-xs">
                <div className="grid grid-cols-2 gap-2">
                  <label className="space-y-1"><span>定位电流 0.2–409.5 A</span>
                    <NumericInput step={0.1} min={.2} max={409.5} value={positionCurrent} onChange={setPositionCurrent} className="w-full h-[30px] px-2 studio-input tabular"/>
                  </label>
                  <label className="space-y-1">
                    <span style={{ color: 'var(--muted)' }}>相对步距 0.1–3600°</span>
                    <NumericInput step={1} min={0.1} max={3600} value={stepDeg} onChange={(v) => setStepDeg(v)}
                      className="w-full h-[30px] px-2 studio-input tabular" />
                  </label>
                  <label className="space-y-1">
                    <span style={{ color: 'var(--muted)' }}>期望速度 1–500 rpm</span>
                    <NumericInput step={2} min={1} max={500} value={positionRpm} onChange={(v) => setPositionRpm(v)}
                      className="w-full h-[30px] px-2 studio-input tabular" />
                  </label>
                  <label className="space-y-1">
                    <span style={{ color: 'var(--muted)' }}>抱闸 OUT1 (V)</span>
                    <NumericInput step={0.5} min={0} max={10} value={positionBrake} onChange={(v) => setPositionBrake(v)}
                      className="w-full h-[30px] px-2 studio-input tabular" />
                  </label>
                </div>
                <div className="text-[11px]" style={{ color: 'var(--muted)' }}>
                  {positionInvalid?'请核对步距、速度、电流及 OUT1 0–10 V 范围。':'按住相对定位，松开即释放。'}
                </div>
                <div className="grid grid-cols-3 gap-2 select-none">
                  {([-10, -2, -0.5, 0.5, 2, 10] as const).map((deg) => (
                    <button
                      key={deg}
                      type="button"
                      disabled={debugDisabled||positionInvalid}
                      {...bindHold(`微步 ${deg > 0 ? '+' : ''}${deg}°`, () => ({
                        mode: 'position', speedRpm: positionRpm, currentA: positionCurrent, dacV: positionBrake, positionDeltaDeg: deg
                      }))}
                      className={`h-[34px] rounded-md text-xs font-semibold tabular touch-none disabled:opacity-35 ${
                        holdingLabel === `微步 ${deg > 0 ? '+' : ''}${deg}°`
                          ? 'bg-sky-500 text-black'
                          : 'studio-btn'
                      }`}
                    >
                      {deg > 0 ? `+${deg}°` : `${deg}°`}
                    </button>
                  ))}
                </div>
                <div className="grid grid-cols-2 gap-2 select-none">
                  <button
                    type="button"
                    disabled={debugDisabled||positionInvalid}
                    {...bindHold(`微步 -${stepDeg}°`, () => ({
                      mode: 'position', speedRpm: positionRpm, currentA: positionCurrent, dacV: positionBrake, positionDeltaDeg: -stepDeg
                    }))}
                    className="h-[34px] rounded-md text-xs font-semibold studio-btn flex items-center justify-center gap-1.5 touch-none disabled:opacity-35"
                  >
                    <Crosshair className="w-3.5 h-3.5" /> 按住转 -{stepDeg}°
                  </button>
                  <button
                    type="button"
                    disabled={debugDisabled||positionInvalid}
                    {...bindHold(`微步 +${stepDeg}°`, () => ({
                      mode: 'position', speedRpm: positionRpm, currentA: positionCurrent, dacV: positionBrake, positionDeltaDeg: stepDeg
                    }))}
                    className="h-[34px] rounded-md text-xs font-semibold studio-btn-primary flex items-center justify-center gap-1.5 touch-none disabled:opacity-35"
                  >
                    <Crosshair className="w-3.5 h-3.5" /> 按住转 +{stepDeg}°
                  </button>
                </div>
              </div>
            )}

            {/* Tab 3: Signed Current & Standalone Brake Hold Test */}
            {debugTab === 'effort' && (
              <div className="space-y-3 text-xs">
                <div className="space-y-1.5">
                  <div className="flex justify-between">
                    <span style={{ color: 'var(--muted)' }}>OUT1 制动器励磁电压</span>
                    <span className="tabular font-semibold">{debugDacV.toFixed(2)} V</span>
                  </div>
                  <input
                    type="range" min={0} max={10} step={0.1} value={debugDacV}
                    onChange={(e) => setDebugDacV(Number(e.target.value))}
                    className="w-full"
                    style={{ accentColor: 'var(--ink)' }}
                  />
                </div>
                <div className="grid grid-cols-2 gap-2 items-end">
                  <label className="space-y-1">
                    <span style={{ color: 'var(--muted)' }}>试探相电流幅值 (A)</span>
                    <NumericInput step={0.2} min={0.1} value={effortA} onChange={(v) => setEffortA(Math.max(0.1, Math.abs(v)))}
                      className="w-full h-[30px] px-2 studio-input tabular" />
                  </label>
                  <button
                    type="button"
                    disabled={debugDisabled}
                    {...bindHold(`抱闸 ${debugDacV.toFixed(1)} V`, () => ({
                      mode: 'current', speedRpm: 0, currentA: 0, dacV: debugDacV
                    }))}
                    className={`h-[30px] rounded-md text-xs font-semibold touch-none disabled:opacity-35 ${
                      holdingLabel.startsWith('抱闸') ? 'bg-rose-500 text-white' : 'studio-btn'
                    }`}
                  >
                    按住单独加载 OUT1 ({debugDacV.toFixed(1)}V)
                  </button>
                </div>
                <div className="grid grid-cols-2 gap-2.5 select-none">
                  <button
                    type="button"
                    disabled={debugDisabled}
                    {...bindHold(`负电流 -${effortA} A`, () => ({
                      mode: 'current', speedRpm: 0, currentA: -Math.abs(effortA), dacV: debugDacV
                    }))}
                    className={`h-[38px] rounded-md text-xs font-semibold touch-none disabled:opacity-35 ${
                      holdingLabel.startsWith('负电流') ? 'bg-amber-500 text-black' : 'studio-btn'
                    }`}
                  >
                    按住负电流 (-{effortA} A)
                  </button>
                  <button
                    type="button"
                    disabled={debugDisabled}
                    {...bindHold(`正电流 +${effortA} A`, () => ({
                      mode: 'current', speedRpm: 0, currentA: Math.abs(effortA), dacV: debugDacV
                    }))}
                    className={`h-[38px] rounded-md text-xs font-semibold touch-none disabled:opacity-35 ${
                      holdingLabel.startsWith('正电流') ? 'bg-emerald-500 text-black' : 'studio-btn-primary'
                    }`}
                  >
                    按住正电流 (+{effortA} A)
                  </button>
                </div>
              </div>
            )}

            {/* Tab 4: Original Continuous Open-Loop Output */}
            {debugTab === 'continuous' && (
              <div className="space-y-3 text-xs">
                <div className="space-y-1.5">
                  <div className="flex justify-between">
                    <span style={{ color: 'var(--muted)' }}>OUT1 励磁电压</span>
                    <span className="tabular font-semibold">{debugDacV.toFixed(2)} V</span>
                  </div>
                  <input
                    type="range" min={0} max={10} step={0.1} value={debugDacV}
                    onChange={(e) => {
                      const v = Number(e.target.value);
                      setDebugDacV(v);
                      if (state.debugging) sendDebug(true, debugRpm, debugCurrentA, v);
                    }}
                    className="w-full"
                    style={{ accentColor: 'var(--ink)' }}
                  />
                </div>

                <div className="grid grid-cols-2 gap-3">
                  <label className="space-y-1">
                    <span style={{ color: 'var(--muted)' }}>电机转速 (rpm，负为反转)</span>
                    <NumericInput step={5} value={debugRpm}
                      onChange={(v) => { setDebugRpm(v); if (state.debugging) sendDebug(true, v, debugCurrentA, debugDacV); }}
                      className="w-full h-[30px] px-2.5 studio-input tabular" />
                  </label>
                  <label className="space-y-1">
                    <span style={{ color: 'var(--muted)' }}>相电流上限 (A)</span>
                    <NumericInput step={0.2} min={0.1} value={debugCurrentA}
                      onChange={(v) => { setDebugCurrentA(v); if (state.debugging) sendDebug(true, debugRpm, v, debugDacV); }}
                      className="w-full h-[30px] px-2.5 studio-input tabular" />
                  </label>
                </div>

                <button
                  onClick={() => sendDebug(!state.debugging)}
                  disabled={debugDisabled}
                  className={`w-full h-[34px] text-xs font-semibold flex items-center justify-center gap-1.5 rounded-md ${
                    state.debugging ? 'bg-red-600 hover:bg-red-500 text-white' : 'studio-btn-primary'
                  }`}
                >
                  <Zap className="w-3.5 h-3.5" /> {state.debugging ? '停止持续输出' : '开始持续手动输出'}
                </button>
              </div>
            )}

            {/* Always-Available Quick Diagnostics Footer */}
            <div className="flex flex-wrap gap-2 pt-2 hairline-t">
              <button
                onClick={handleZeroTorque}
                disabled={!state.connected || state.running || state.debugging || state.calibrating}
                className="px-2.5 h-[28px] studio-btn text-[11.5px] flex items-center gap-1"
              >
                <Gauge className="w-3 h-3" /> DYN-200 调零
              </button>
              <button
                onClick={queryPhase}
                disabled={!state.connected || state.running || state.debugging || state.calibrating}
                className="px-2.5 h-[28px] studio-btn text-[11.5px]"
              >
                查 E0 1C
              </button>
              <button
                onClick={async () => { try { await api.clearFault(); onToast('故障已清除'); } catch (e: any) { onToast(e.message, true); } }}
                disabled={!state.connected}
                className="px-2.5 h-[28px] studio-btn text-[11.5px]"
              >
                清故障
              </button>
              {state.debugging && (
                <button
                  onClick={() => sendDebug(false)}
                  className="ml-auto px-3 h-[28px] rounded-md bg-red-600 hover:bg-red-500 text-white text-[11.5px] font-semibold"
                >
                  立即停机
                </button>
              )}
            </div>
            {phaseInfo && <div className="p-2 rounded hairline tabular text-[11.5px]" style={{ background: 'var(--surface-2)' }}>{phaseInfo}</div>}
          </div>

          {/* Board Capabilities */}
          <div className="rounded-lg hairline p-4 space-y-3" style={{ background: 'var(--surface)' }}>
            <div className="flex items-center justify-between">
              <h3 className="text-[13.5px] font-semibold">板卡固件与通道信息</h3>
              <button onClick={onRefreshParams} disabled={!state.connected || paramsLoading || savingSafety} className="h-[26px] px-2 studio-btn text-[11px] flex items-center gap-1">
                <RefreshCw className="w-3 h-3" /> 刷新
              </button>
            </div>
            <div className="grid grid-cols-2 gap-2.5 text-xs">
              {[
                ['固件版本', state.firmware ? `v${state.firmware}` : '未连接'],
                ['能力掩码 / 周期', `0x${state.modeMask.toString(16).toUpperCase().padStart(2, '0')} · ${state.periodMs} ms`],
                ['堵转扭矩闭环', state.supportsStall ? '支持 (v2.4.0+)' : '未启用'],
                ['当前运行前馈表', params ? `${params.feedforward.length} 点 · Flash 副本无法单独读回` : '—']
              ].map(([k, v]) => (
                <div key={k} className="p-2.5 rounded-md hairline" style={{ background: 'var(--surface-2)' }}>
                  <div className="text-[11px]" style={{ color: 'var(--muted)' }}>{k}</div>
                  <div className="tabular font-semibold mt-0.5">{v}</div>
                </div>
              ))}
            </div>
            <div className="text-[11.5px] p-2.5 rounded-md hairline" style={{ background: 'var(--surface-2)', color: 'var(--muted)' }}>
              本地 Web 示波器地址：<span className="tabular select-text" style={{ color: 'var(--ink)' }}>{state.url}</span>
            </div>
          </div>
        </div>

        {/* Hardware Safety Interlocks */}
        <div className="rounded-lg hairline p-4 space-y-4" style={{ background: 'var(--surface)' }}>
          <div className="flex items-center justify-between">
            <div>
              <h3 className="text-[13.5px] font-semibold">硬件安全联锁与保护阈值</h3>
              <p className="text-[11.5px] mt-0.5" style={{ color: 'var(--muted)' }}>临时应用到 RAM，重启后恢复上电默认值</p>
            </div>
            {hasChanges&&<button className="studio-btn px-2 py-1" disabled={safetyLocked} onClick={()=>setEdits(undefined)}>恢复读值</button>}
            <button onClick={() => onSaveSafety(patch)} disabled={safetyLocked || !hasChanges}
              className="h-[32px] px-4 studio-btn-primary text-xs flex items-center gap-1.5">
              <Check className="w-3.5 h-3.5" /> {savingSafety ? '正在写入…' : '临时应用保护设置'}
            </button>
          </div>

          {!params && (
            <p role="status" className="text-xs" style={{ color: paramsError ? 'var(--danger, #ef4444)' : 'var(--muted)' }}>
              {paramsError ? `安全参数读取失败。请刷新重试。 ${paramsError}`
                : paramsLoading ? '正在读取安全参数…'
                : state.connected ? '等待确认当前板卡身份。' : '连接板卡后读取安全参数。'}
            </p>
          )}

          <div className="grid grid-cols-2 md:grid-cols-3 gap-2.5 text-xs">
            {PROT_BITS.map((b) => {
              const mask = safetyValues?.protectMask;
              const on = mask !== undefined && (mask & b.bit) !== 0;
              return (
                <button
                  key={b.bit}
                  disabled={safetyLocked}
                  aria-pressed={mask === undefined ? undefined : on}
                  onClick={() => { if (mask !== undefined) editSafety('protectMask', (mask ^ b.bit) >>> 0); }}
                  className="text-left p-3 rounded-md hairline transition-colors duration-75"
                  style={{
                    background: on ? 'var(--elevated)' : 'var(--surface-2)',
                    borderColor: on ? 'rgba(16,185,129,0.5)' : 'var(--hairline)'
                  }}
                >
                  <div className="flex items-center justify-between font-medium">
                    <span>{b.name}</span>
                    <span className="text-[10.5px] tabular" style={{ color: on ? '#10b981' : 'var(--muted)' }}>
                      {mask === undefined ? '—' : on ? 'ON' : 'OFF'}
                    </span>
                  </div>
                  <div className="text-[11px] mt-1" style={{ color: 'var(--muted)' }}>{b.desc}</div>
                </button>
              );
            })}
          </div>

          <div className="grid grid-cols-2 md:grid-cols-5 gap-3 text-xs pt-1">
            {SAFETY_FIELDS.map(({ key, label, step }) => (
              <label key={key} className="space-y-1">
                <span style={{ color: 'var(--muted)' }}>{label}</span>
                {safetyValues ? (
                  <NumericInput step={step} value={safetyValues[key]} onChange={(n) => editSafety(key, n)}
                    disabled={safetyLocked} className="w-full h-[30px] px-2.5 studio-input tabular" />
                ) : (
                  <input type="text" inputMode="decimal" disabled placeholder="—"
                    className="w-full h-[30px] px-2.5 studio-input tabular" />
                )}
              </label>
            ))}
          </div>

          <div className="flex flex-wrap items-center justify-between gap-2 pt-2 hairline-t text-xs">
            <div>
              <span className="font-medium">DYN-200 扭矩方向</span>
              <span className="ml-2 text-[11px]" style={{ color: 'var(--muted)' }}>
                点击临时应用后生效。堵转前核对正电流对应正扭矩。
              </span>
            </div>
            <div className="inline-flex rounded-md p-0.5 hairline" style={{ background: 'var(--surface-2)' }}>
              {([{ s: 1, label: '正向 (+1)' }, { s: -1, label: '反向 (-1)' }] as const).map((item) => {
                const cur = safetyValues?.dynSign;
                const active = !!params && cur === item.s;
                return (
                  <button
                    key={item.s}
                    type="button"
                    disabled={safetyLocked || state.bootId == null || state.connectionId == null}
                    onClick={()=>editSafety('dynSign',item.s)}
                    className="px-2.5 py-1 rounded text-[11.5px]"
                    style={{
                      background: active ? 'var(--elevated)' : 'transparent',
                      color: active ? 'var(--ink)' : 'var(--muted)',
                      fontWeight: active ? 600 : 400
                    }}
                  >
                    {item.label}
                  </button>
                );
              })}
            </div>
          </div>
        </div>
        <StartupDefaults reference={reference} params={params} busy={safetyLocked} commit={onSaveSafety} edited={hasChanges}/>
      </div>
    </div>
  );
};
