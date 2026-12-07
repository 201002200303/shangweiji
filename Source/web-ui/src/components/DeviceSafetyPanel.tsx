import React, { useCallback, useEffect, useRef, useState } from 'react';
import { NumericInput } from './NumericInput';
import { api,req } from '../api';
import { AppState, BoardParams, SafetyParamsPatch } from '../types';
import { RefreshCw, Zap, Check, RotateCcw, RotateCw, Crosshair, Gauge } from 'lucide-react';

interface Props {
  state: AppState;
  params: BoardParams | null;
  paramsLoading: boolean;
  paramsError: string;
  savingSafety: boolean;
  onRefreshParams: () => void;
  onSaveSafety: (patch: SafetyParamsPatch) => void;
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
  state, params, paramsLoading, paramsError, savingSafety, onRefreshParams, onSaveSafety, onToast
}) => {
  const [port,setPort]=useState(""),[mode,setMode]=useState(1);
  const aux=state.auxEncoder, channels=state.channels;
  useEffect(()=>{const poll=()=>req("/api/monitor").catch(()=>{});poll();const t=setInterval(poll,1500);return ()=>clearInterval(t)},[]);
  const act=(action:string)=>req("/api/aux-encoder/"+action,{method:"POST",body:JSON.stringify({port,vescMode:mode})}).catch(e=>onToast(e.message,true));
  const [debugTab, setDebugTab] = useState<'jog' | 'position' | 'effort' | 'continuous'>('jog');
  const [jogRpm, setJogRpm] = useState<number>(15);
  const [jogCurrentA, setJogCurrentA] = useState<number>(2.0);
  const [jogBrakeV, setJogBrakeV] = useState<number>(0);
  const [stepDeg, setStepDeg] = useState<number>(5);
  const [effortA, setEffortA] = useState<number>(1.0);
  const [debugRpm, setDebugRpm] = useState<number>(0);
  const [debugCurrentA, setDebugCurrentA] = useState<number>(1.0);
  const [debugDacV, setDebugDacV] = useState<number>(0);
  const [holdingLabel, setHoldingLabel] = useState<string>('');
  const [phaseInfo, setPhaseInfo] = useState<string>('');

  const holdingRef = useRef<boolean>(false);
  const holdTimerRef = useRef<number | null>(null);

  const stopHold = useCallback(async () => {
    if (holdTimerRef.current !== null) {
      window.clearInterval(holdTimerRef.current);
      holdTimerRef.current = null;
    }
    if (!holdingRef.current) return;
    holdingRef.current = false;
    setHoldingLabel('');
    try {
      await api.setDebug(false);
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
    label: string,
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
    holdingRef.current = true;
    setHoldingLabel(label);
    const send = (heartbeat: boolean) => {
      api.setDebug(true, payload.speedRpm, payload.currentA, payload.dacV, {
        mode: payload.mode || 'speed',
        holdMode: true,
        heartbeat,
        positionDeltaDeg: payload.positionDeltaDeg
      }).catch((e: any) => {
        onToast(e.message, true);
        void stopHold();
      });
    };
    send(false);
    holdTimerRef.current = window.setInterval(() => {
      if (holdingRef.current) send(true);
    }, 150);
  }, [state.connected, state.running, state.calibrating, onToast, stopHold]);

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
      startHold(label, getPayload());
    },
    onPointerUp: () => { void stopHold(); },
    onPointerCancel: () => { void stopHold(); },
    onLostPointerCapture: () => { void stopHold(); },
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
      <section className="mx-auto max-w-5xl mb-5 p-4 hairline rounded-lg text-sm space-y-3">
        <h2>测量通道 · 最近一秒有效更新</h2>
        <table className="w-full text-left tabular-nums"><thead><tr><th>来源</th><th>读数</th><th>Hz</th><th>数据年龄</th></tr></thead><tbody>
        {([["电机角 · CAN1","°",channels?.angle],["输出端 · "+(aux?aux.port+" 模式 "+aux.mode:"未连接"),"°",aux?.reading],
          ["扭矩 · DYN-200","N·m",channels?.torque],["相电流 · CAN1","A",channels?.current],["回采 · OUT1","V",channels?.voltage]] as const).map(([name,u,r])=>
          <tr key={name}><td>{name}</td><td>{r?.value==null?"—":r.value.toFixed(4)+" "+u}</td><td>{r?.updateHz??"—"}</td>
          <td style={{color:r?.ageMs==null?"inherit":r.ageMs>1000?"#d97706":"#099987"}}>● {r?.ageMs==null?"无有效帧":r.ageMs+" ms"}</td></tr>)}</tbody></table>
        <p className="text-xs">空闲测角按需轮询，显示上位机可见更新。超过一秒显示橙色。模式 2 为电角度，换算需核对极对数。</p>
        <div className="flex flex-wrap gap-3"><select className="studio-input" value={port} onChange={e=>setPort(e.target.value)}><option value="">辅助串口</option>{state.ports.filter(p=>p!==state.port).map(p=><option key={p}>{p}</option>)}</select>
        <select className="studio-input" value={mode} onChange={e=>setMode(+e.target.value)}><option value={1}>1 输出轴机械角</option><option value={2}>2 转子电角度</option><option value={4}>4 电机折算角</option></select>
        <button className="studio-btn" disabled={!port} onClick={()=>act("connect")}>连接辅助口 / 切换</button>
        <button disabled={!aux} onClick={()=>act("disconnect")}>断开辅助口</button>
        <button disabled={!aux?.connected} onClick={()=>act("zero")}>相对归零</button></div>
        {aux&&<p>相对角 {aux.relativeDeg?.toFixed(4)??"—"}° · 坏帧 {aux.badFrames} · 超过一秒后恢复 {aux.gaps} 次 {aux.lastError} · 断开正在使用的通道会中止试验</p>}
      </section>
      <div className="max-w-5xl mx-auto space-y-5">
        {/* Live Telemetry Readout Ribbon for Safe Debugging */}
        <div className="grid grid-cols-3 md:grid-cols-6 gap-2 text-xs tabular">
          {[
            ['DYN-200 扭矩', latest?.torque != null ? `${latest.torque.toFixed(2)} N·m` : '—', 'text-orange-400'],
            ['电机转速', latest?.speed != null ? `${latest.speed.toFixed(1)} rpm` : '—', 'text-emerald-400'],
            ['累计轴角', latest?.angle != null ? `${latest.angle.toFixed(2)}°` : '—', ''],
            ['相电流', latest?.phaseA != null ? `${latest.phaseA.toFixed(3)} A` : '—', 'text-purple-400'],
            ['OUT1 回采', latest?.outMeasV != null ? `${latest.outMeasV.toFixed(2)} V` : '—', 'text-rose-400'],
            ['母线 / 温度', latest?.busV != null ? `${latest.busV.toFixed(1)}V · ${latest.ntcC?.toFixed(0) ?? '--'}°C` : '—', '']
          ].map(([label, val, cls]) => (
            <div key={label} className="px-3 py-2 rounded-lg hairline" style={{ background: 'var(--surface)' }}>
              <div className="text-[10.5px]" style={{ color: 'var(--muted)' }}>{label}</div>
              <div className={`text-[13px] font-semibold mt-0.5 truncate ${cls}`}>{val}</div>
            </div>
          ))}
        </div>

        <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
          {/* Open-Loop Manual Debug & Press-and-Hold Jog Console */}
          <div className="rounded-lg hairline p-4 space-y-3.5" style={{ background: 'var(--surface)' }}>
            <div className="flex items-center justify-between gap-2">
              <div>
                <h3 className="text-[13.5px] font-semibold">手动调试与鼠标长按点动</h3>
                <p className="text-[11px] mt-0.5" style={{ color: 'var(--muted)' }}>
                  长按运行、松开即停（心跳超时 450 ms）。电流受板卡读回和协议共同限制。速度限流最高 6553.5 A，位置最高 409.5 A，直接电流 −327.684 至 +327.674 A。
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
                    <NumericInput step={5} min={1} max={300} value={jogRpm} onChange={(v) => setJogRpm(Math.max(1, Math.abs(v)))}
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
                <div className="grid grid-cols-3 gap-2">
                  <label className="space-y-1">
                    <span style={{ color: 'var(--muted)' }}>自定义步距 (°)</span>
                    <NumericInput step={1} min={0.1} max={360} value={stepDeg} onChange={(v) => setStepDeg(Math.max(0.1, Math.abs(v)))}
                      className="w-full h-[30px] px-2 studio-input tabular" />
                  </label>
                  <label className="space-y-1">
                    <span style={{ color: 'var(--muted)' }}>定位限速 (rpm)</span>
                    <NumericInput step={2} min={1} max={100} value={jogRpm} onChange={(v) => setJogRpm(Math.max(1, Math.abs(v)))}
                      className="w-full h-[30px] px-2 studio-input tabular" />
                  </label>
                  <label className="space-y-1">
                    <span style={{ color: 'var(--muted)' }}>抱闸 OUT1 (V)</span>
                    <NumericInput step={0.5} min={0} max={10} value={jogBrakeV} onChange={(v) => setJogBrakeV(Math.max(0, Math.min(10, v)))}
                      className="w-full h-[30px] px-2 studio-input tabular" />
                  </label>
                </div>
                <div className="text-[11px]" style={{ color: 'var(--muted)' }}>
                  按住按钮相对当前轴角微步定位并保持，松开即释放（适合找齿面、测背隙）：
                </div>
                <div className="grid grid-cols-3 gap-2 select-none">
                  {([-10, -2, -0.5, 0.5, 2, 10] as const).map((deg) => (
                    <button
                      key={deg}
                      type="button"
                      disabled={debugDisabled}
                      {...bindHold(`微步 ${deg > 0 ? '+' : ''}${deg}°`, () => ({
                        mode: 'position', speedRpm: jogRpm, currentA: jogCurrentA, dacV: jogBrakeV, positionDeltaDeg: deg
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
                    disabled={debugDisabled}
                    {...bindHold(`微步 -${stepDeg}°`, () => ({
                      mode: 'position', speedRpm: jogRpm, currentA: jogCurrentA, dacV: jogBrakeV, positionDeltaDeg: -stepDeg
                    }))}
                    className="h-[34px] rounded-md text-xs font-semibold studio-btn flex items-center justify-center gap-1.5 touch-none disabled:opacity-35"
                  >
                    <Crosshair className="w-3.5 h-3.5" /> 按住转 -{stepDeg}°
                  </button>
                  <button
                    type="button"
                    disabled={debugDisabled}
                    {...bindHold(`微步 +${stepDeg}°`, () => ({
                      mode: 'position', speedRpm: jogRpm, currentA: jogCurrentA, dacV: jogBrakeV, positionDeltaDeg: stepDeg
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
                ['Flash 前馈表', params ? `${params.loadedFromFlash ? 'Flash' : 'RAM'} · ${params.feedforward.length} 点` : '—']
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
              <p className="text-[11.5px] mt-0.5" style={{ color: 'var(--muted)' }}>保存后写入 STM32H723 内部 Flash 持久生效</p>
            </div>
            <button onClick={() => onSaveSafety(patch)} disabled={safetyLocked || !hasChanges}
              className="h-[32px] px-4 studio-btn-primary text-xs flex items-center gap-1.5">
              <Check className="w-3.5 h-3.5" /> {savingSafety ? '正在写入…' : '写入板卡 Flash'}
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
                选择后点击写入板卡 Flash 生效。堵转前核对正电流对应正扭矩。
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
      </div>
    </div>
  );
};
