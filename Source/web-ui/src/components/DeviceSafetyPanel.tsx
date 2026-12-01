import React, { useState } from 'react';
import { NumericInput } from './NumericInput';
import { api } from '../api';
import { AppState, BoardParams, SafetyParamsPatch } from '../types';
import { RefreshCw, Zap, Check } from 'lucide-react';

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

type SafetyValues = Record<typeof SAFETY_FIELDS[number]['key'] | 'protectMask', number>;

export const DeviceSafetyPanel: React.FC<Props> = ({
  state, params, paramsLoading, paramsError, savingSafety, onRefreshParams, onSaveSafety, onToast
}) => {
  const [debugRpm, setDebugRpm] = useState<number>(0);
  const [debugCurrentA, setDebugCurrentA] = useState<number>(1.0);
  const [debugDacV, setDebugDacV] = useState<number>(0);
  const [phaseInfo, setPhaseInfo] = useState<string>('');

  const [edits, setEdits] = useState<{ source: BoardParams; values: Partial<SafetyValues> }>();
  const safetyValues = params && {
    protectMask: params.protectMask,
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
      protectMask: safetyValues.protectMask,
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
      <div className="max-w-5xl mx-auto space-y-6">
        <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
          {/* Open-Loop Manual Debug */}
          <div className="rounded-lg hairline p-4 space-y-4" style={{ background: 'var(--surface)' }}>
            <div className="flex items-center justify-between">
              <div>
                <h3 className="text-[13.5px] font-semibold">开环手动调试</h3>
                <p className="text-[11.5px] mt-0.5" style={{ color: 'var(--muted)' }}>实时拉动 OUT1 励磁电压或点动电机排查接线</p>
              </div>
              <span className="tabular text-[11px] px-2 py-0.5 rounded hairline" style={{ color: state.debugging ? '#f59e0b' : 'var(--muted)' }}>
                {state.debugging ? '输出中' : '待机'}
              </span>
            </div>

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
                  <span style={{ color: 'var(--muted)' }}>电机转速 (rpm)</span>
                  <NumericInput step={5} value={debugRpm}
                    onChange={(v) => { setDebugRpm(v); if (state.debugging) sendDebug(true, v, debugCurrentA, debugDacV); }}
                    className="w-full h-[30px] px-2.5 studio-input tabular" />
                </label>
                <label className="space-y-1">
                  <span style={{ color: 'var(--muted)' }}>相电流上限 (A)</span>
                  <NumericInput step={0.2} min={0.1} max={30} value={debugCurrentA}
                    onChange={(v) => { setDebugCurrentA(v); if (state.debugging) sendDebug(true, debugRpm, v, debugDacV); }}
                    className="w-full h-[30px] px-2.5 studio-input tabular" />
                </label>
              </div>

              <div className="flex gap-2 pt-1">
                <button
                  onClick={() => sendDebug(!state.debugging)}
                  disabled={!state.connected || state.running || state.calibrating}
                  className={`flex-1 h-[32px] text-xs font-semibold flex items-center justify-center gap-1.5 rounded-md ${
                    state.debugging ? 'bg-red-600 hover:bg-red-500 text-white' : 'studio-btn-primary'
                  }`}
                >
                  <Zap className="w-3.5 h-3.5" /> {state.debugging ? '停止输出' : '开始手动输出'}
                </button>
                <button onClick={queryPhase} disabled={!state.connected || state.running || state.debugging || state.calibrating} className="px-3 h-[32px] studio-btn text-xs">
                  查 E0 1C
                </button>
                <button
                  onClick={async () => { try { await api.clearFault(); onToast('故障已清除'); } catch (e: any) { onToast(e.message, true); } }}
                  disabled={!state.connected}
                  className="px-3 h-[32px] studio-btn text-xs"
                >
                  清故障
                </button>
              </div>
              {phaseInfo && <div className="p-2 rounded hairline tabular text-[11.5px]" style={{ background: 'var(--surface-2)' }}>{phaseInfo}</div>}
            </div>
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
              <Check className="w-3.5 h-3.5" /> {savingSafety ? '正在写入…' : '写入 Flash'}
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
        </div>
      </div>
    </div>
  );
};
