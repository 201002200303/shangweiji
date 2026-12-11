import React, { useEffect, useMemo, useRef, useState } from 'react';
import { NumericInput } from './NumericInput';
import uPlot from 'uplot';
import { api } from '../api';
import { AppState, BenchPreset, BoardParams } from '../types';
import { CheckCircle2, Play, Square, Save, Trash2, ChevronDown, ChevronUp, RefreshCw } from 'lucide-react';

interface Props {
  state: AppState;
  presets: BenchPreset[];
  params: BoardParams | null;
  dark: boolean;
  onRefreshPresets: () => void;
  onRefreshParams: () => void;
  onToast: (msg: string, isError?: boolean) => void;
}

type CurveSource = 'scan' | 'board' | 'local';
const ffKey = (ff?: { mv: number; torqueMnm: number }[] | null) =>
  ff && ff.length > 0 ? ff.map((p) => `${p.mv}:${p.torqueMnm}`).join(';') : '';

export const CalibrationWizard: React.FC<Props> = ({
  state, presets, params, dark, onRefreshPresets, onRefreshParams, onToast
}) => {
  const [step, setStep] = useState<1 | 2 | 3>(1);
  const [zeroDone, setZeroDone] = useState<boolean>(false);
  const [dynDecimals, setDynDecimals] = useState<number>(3);
  const [dynSign, setDynSign] = useState<number>(1);
  const [maxTorqueNm, setMaxTorqueNm] = useState<number>(2.8);
  const [currentA, setCurrentA] = useState<number>(1.0);
  const [showAdvanced, setShowAdvanced] = useState<boolean>(false);
  const [speedRpm, setSpeedRpm] = useState<number>(20);
  const [maxMv, setMaxMv] = useState<number>(6000);
  const [stepMv, setStepMv] = useState<number>(500);
  const [bidirectional, setBidirectional] = useState<boolean>(false);
  const [presetName, setPresetName] = useState<string>('小电机+小磁粉制动器');
  const [presetNote, setPresetNote] = useState<string>('实测磁粉制动器前馈曲线');
  const [verifying, setVerifying] = useState<boolean>(false);
  const [verifyTargetNm, setVerifyTargetNm] = useState<number>(1.5);
  const [raisingLimit, setRaisingLimit] = useState<boolean>(false);

  const boardLimitA = params ? params.motorLimitMa / 1000 : null;
  const exceedsBoardLimit = boardLimitA !== null && currentA > boardLimitA + 1e-6;

  const handleRaiseBoardLimit = async () => {
    if (!state.connected || !params || state.bootId == null || state.connectionId == null) return;
    setRaisingLimit(true);
    try {
      const targetA = Math.ceil(currentA);
      await api.writeParams({ bootId: state.bootId, connectionId: state.connectionId }, { motorLimitMa: Math.round(targetA * 1000) });
      onRefreshParams();
      onToast(`板卡 Flash 相电流上限已提高至 ${targetA} A`);
    } catch (e: any) { onToast(e.message, true); }
    finally { setRaisingLimit(false); }
  };

  const chartRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (params) {
      setDynDecimals(params.dynDecimals);
      setDynSign(params.dynSign < 0 ? -1 : 1);
    }
  }, [params]);

  const local = presets.find((p) => p.name === state.activePreset) || presets[0];
  const [selectedSource, setSelectedSource] = useState<CurveSource>(() =>
    state.scanCurve?.length ? 'scan' : params?.feedforward?.length ? 'board' : 'local'
  );
  const lastScanIdRef = useRef<string | undefined>(state.scanId);

  useEffect(() => {
    if (state.scanId && state.scanId !== lastScanIdRef.current) {
      lastScanIdRef.current = state.scanId;
      setSelectedSource('scan');
    }
  }, [state.scanId]);

  const effectiveSource: CurveSource =
    selectedSource === 'scan' && (state.scanCurve?.length || state.calPoints.length) ? 'scan' :
    selectedSource === 'board' && params?.feedforward?.length ? 'board' :
    selectedSource === 'local' && local?.feedforward?.length ? 'local' :
    (state.scanCurve?.length || state.calPoints.length) ? 'scan' :
    params?.feedforward?.length ? 'board' : 'local';

  const draft = effectiveSource === 'scan'
    ? (state.scanCurve && state.scanCurve.length > 0 ? state.scanCurve : undefined)
    : effectiveSource === 'board'
      ? params?.feedforward
      : local?.feedforward;

  const sourceLabel = effectiveSource === 'scan'
    ? '本次扫描'
    : effectiveSource === 'board'
      ? '板卡当前 Flash'
      : `本机存档 (${local?.name || '未命名'})`;

  const activeCurve = useMemo(() => {
    if (effectiveSource === 'scan') {
      if (state.scanCurve?.length) return state.scanCurve.map((p) => ({ v: p.mv / 1000, t: p.torqueMnm / 1000 }));
      const dir = state.calPoints[state.calPoints.length - 1]?.dir;
      return state.calPoints.filter((p) => p.dir === dir && p.valid !== false).map((p) => ({ v: p.mv / 1000, t: p.torqueNm }));
    }
    if (effectiveSource === 'board' && params?.feedforward?.length) {
      return params.feedforward.map((p) => ({ v: p.mv / 1000, t: p.torqueMnm / 1000 }));
    }
    return (local?.feedforward || []).map((p) => ({ v: p.mv / 1000, t: p.torqueMnm / 1000 }));
  }, [effectiveSource, state.calPoints, state.scanCurve, params, local]);

  const slopeInfo = useMemo(() => {
    const valid = activeCurve.filter((p) => p.t > 0.05);
    if (valid.length < 2) return null;
    const dt = valid[valid.length - 1].t - valid[0].t;
    const dv = (valid[valid.length - 1].v - valid[0].v) * 1000;
    return dt > 0.02 && dv > 0 ? Math.round(dv / dt) : null;
  }, [activeCurve]);

  useEffect(() => {
    const el = chartRef.current;
    if (!el) return;
    const xs = activeCurve.length > 0 ? activeCurve.map((p) => p.v) : [0, 5];
    const ys = activeCurve.length > 0 ? activeCurve.map((p) => p.t) : [0, 0];
    const axisStroke = dark ? '#707a8d' : '#64748b';
    const gridStroke = dark ? 'rgba(255,255,255,0.06)' : 'rgba(15,23,42,0.07)';
    const u = new uPlot(
      {
        width: Math.max(240, el.clientWidth),
        height: Math.max(200, el.clientHeight - 28),
        scales: { x: { time: false }, y: { auto: true } },
        axes: [
          { stroke: axisStroke, grid: { stroke: gridStroke, dash: [2, 3] }, label: 'OUT1 励磁电压 (V)', font: '10.5px "JetBrains Mono", Consolas, monospace' },
          { stroke: axisStroke, grid: { stroke: gridStroke, dash: [2, 3] }, label: 'DYN-200 扭矩 (N·m)', font: '10.5px "JetBrains Mono", Consolas, monospace', size: 54 }
        ],
        series: [
          { label: 'OUT1', value: (_u, v) => (v == null ? '--' : `${v.toFixed(2)} V`) },
          {
            label: '实测扭矩 (N·m)',
            stroke: '#f97316',
            width: 2.2,
            fill: 'rgba(249,115,22,0.09)',
            points: { show: true, size: 6, fill: '#f97316', stroke: dark ? '#0b0d12' : '#ffffff', width: 1.5 },
            value: (_u, v) => (v == null ? '--' : `${v.toFixed(3)} N·m`)
          }
        ]
      },
      [xs, ys],
      el
    );
    const ro = new ResizeObserver(() => {
      if (chartRef.current) u.setSize({ width: Math.max(240, chartRef.current.clientWidth), height: Math.max(200, chartRef.current.clientHeight - 28) });
    });
    ro.observe(el);
    return () => { ro.disconnect(); u.destroy(); };
  }, [activeCurve, dark]);

  const handleApplyDecimals = (dec:number) => {setDynDecimals(dec);setZeroDone(false)};
  const handleApplySign = (sign:1|-1) => setDynSign(sign);
  const verifyCurrentMatch = Boolean(
    state.calVerify &&
    state.connected &&
    state.bootId != null &&
    state.calVerify.bootId === state.bootId &&
    state.calVerify.feedforwardKey === ffKey(params?.feedforward)
  );
  const flash=async (settings:boolean)=>{
    if(!params||state.bootId==null||state.connectionId==null)return;
    try{
      await api.writeParams({bootId:state.bootId,connectionId:state.connectionId},settings?{dynDecimals,dynSign}:{feedforward:draft!});
      onRefreshParams();onToast(settings?`DYN-200 小数位已设为 ${dynDecimals} 位并写入 Flash，方向 ${dynSign}`:`已将「${sourceLabel}」(${draft?.length||0} 点) 写入 Flash 并回读校验`);
    }catch(e:any){onToast(e.message,true)}
  };
  const handleZero = async () => {
    try {
      const r = await api.zeroTorque();
      setZeroDone(true);
      onRefreshParams();
      onToast(`调零完成 · 零偏 ${r.dynZeroMilliNm} mN·m`);
    } catch (e: any) { onToast(e.message, true); }
  };

  const handleStartScan = async () => {
    try {
      await api.startCalibration({ maxTorqueNm, currentA, speedRpm, maxMv, stepMv, bidirectional });
      onToast('已启动自动扫描，正在绘制特征曲线…');
    } catch (e: any) { onToast(e.message, true); }
  };

  const handleStopScan = async () => {
    try {
      const result = await api.stopCalibration();
      if (result.stopMessage) onToast(result.stopMessage, result.stopResult === 'Unconfirmed');
    } catch (e: any) { onToast(e.message, true); }
  };

  const handleVerify = async () => {
    setVerifying(true);
    try {
      const r = await api.verifyCalibration(verifyTargetNm, currentA, speedRpm);
      const v = r.verify;
      onToast(
        v.passed
          ? `闭环自检通过 · 目标 ${v.targetNm} N·m，实测 ${v.avgMeasuredNm} N·m（误差 ±${v.avgErrorNm} N·m）`
          : `自检偏差偏大（±${v.avgErrorNm} N·m），请确认电机已上电且转动`,
        !v.passed
      );
    } catch (e: any) { onToast(e.message, true); }
    finally { setVerifying(false); }
  };

  const handleSavePreset = async () => {
    try {
      const ff = draft;
      if (!ff?.length) throw Error("当前选中的数据源没有可保存的完整标定表");
      await api.savePreset({
        name: presetName,
        note: presetNote,
        dynDecimals,
        maxTorqueNm,
        maxCurrentA: currentA,
        kpX100: 4000,
        kiX100: 20000,
        kdX100: 50,
        feedforward: ff,
        calibrationSource: sourceLabel,
        calibratedAt: effectiveSource === 'scan' ? (state.scannedAt || '') : (effectiveSource === 'local' ? (local?.calibratedAt || '') : new Date().toISOString())
      });
      onRefreshPresets();
      onToast(`已保存到本机 ·「${sourceLabel}」(${ff.length} 点) →「${presetName}」，板卡未改变`);
    } catch (e: any) { onToast(e.message, true); }
  };

  const handleSwitchPreset = async (name: string) => {
    try {
      const r = await api.applyPreset(name);
      setSelectedSource('local');
      setPresetName(r.preset.name);
      setPresetNote(r.preset.note);
      setDynDecimals(r.preset.dynDecimals);
      setMaxTorqueNm(r.preset.maxTorqueNm);
      setCurrentA(r.preset.maxCurrentA);
      onRefreshPresets();
      onToast(`已载入本机存档「${name}」到预览与待写草稿（未写板）`);
    } catch (e: any) { onToast(e.message, true); }
  };

  return (
    <div className="flex flex-col h-full min-h-0">
      <div className="px-4 py-1.5 text-[11.5px] hairline-b flex flex-wrap items-center justify-between gap-2" style={{ background: 'var(--surface-2)', color: 'var(--muted)' }}>
        <span>
          <strong style={{ color: 'var(--ink)' }}>职责边界</strong>：顶栏「台架装夹/模组库」只管电机与减速比/Kt；本页只管<strong>磁粉制动器曲线 &amp; DYN-200</strong>，互不覆盖。
        </span>
        <span>
          当前选中工作曲线：<strong style={{ color: 'var(--ink)' }}>{sourceLabel}</strong>（右侧图/表、写板、保存均以此为准）
        </span>
      </div>
      <div
        className="h-[42px] shrink-0 px-4 hairline-b flex items-center justify-between gap-3 text-xs"
        style={{ background: 'var(--surface)' }}
      >
        <div className="flex items-center gap-2 overflow-x-auto">
          <span className="text-[11px] shrink-0" style={{ color: 'var(--muted)' }}>从本机载入</span>
          {presets.map((p) => {
            const active = p.name === state.activePreset;
            return (
              <div key={p.name} className="inline-flex items-center shrink-0">
                <button
                  onClick={() => handleSwitchPreset(p.name)}
                  className="h-[26px] px-2.5 rounded-l-md text-[11.5px] hairline transition-colors duration-75"
                  style={{
                    background: active ? 'var(--elevated)' : 'transparent',
                    color: active ? 'var(--ink)' : 'var(--muted)',
                    fontWeight: active ? 600 : 400
                  }}
                >
                  {p.name} <span className="tabular opacity-65">{p.maxCurrentA} A · {p.feedforward.length} 点</span>
                </button>
                {presets.length > 1 && (
                  <button
                    onClick={async () => { await api.deletePreset(p.name); onRefreshPresets(); }}
                    className="h-[26px] px-1.5 rounded-r-md hairline border-l-0 opacity-50 hover:opacity-100 hover:text-red-500"
                    title="删除预设"
                  >
                    <Trash2 className="w-3 h-3" />
                  </button>
                )}
              </div>
            );
          })}
        </div>
        <button
          onClick={() => { onRefreshParams(); setSelectedSource('board'); }}
          disabled={!state.connected}
          className="h-[26px] px-2.5 studio-btn text-[11.5px] flex items-center gap-1 shrink-0"
        >
          <RefreshCw className="w-3 h-3" /> 读取板卡曲线
        </button>
      </div>

      {/* Edge-to-Edge Split: Left 3-Step Guide + Right Live Curve & Table */}
      <div className="flex-1 min-h-0 flex">
        <aside className="w-[390px] shrink-0 hairline-r flex flex-col overflow-y-auto p-4 gap-4" style={{ background: 'var(--chrome)' }}>
          {/* Quiet Stepper */}
          <div className="grid grid-cols-3 p-0.5 rounded-md hairline text-[11.5px]" style={{ background: 'var(--surface-2)' }}>
            {[
              { id: 1, title: '1 · 空载调零' },
              { id: 2, title: '2 · 自动扫点' },
              { id: 3, title: '3 · 自检保存' }
            ].map((s) => (
              <button
                key={s.id}
                onClick={() => setStep(s.id as 1 | 2 | 3)}
                className="py-1.5 rounded transition-colors duration-75"
                style={{
                  background: step === s.id ? 'var(--elevated)' : 'transparent',
                  color: step === s.id ? 'var(--ink)' : 'var(--muted)',
                  fontWeight: step === s.id ? 600 : 400
                }}
              >
                {s.title}
              </button>
            ))}
          </div>

          {step === 1 && (
            <div className="space-y-4">
              <div>
                <h3 className="text-[14px] font-semibold">空载核对与 DYN-200 调零</h3>
                <p className="text-[12px] mt-1 leading-relaxed" style={{ color: 'var(--muted)' }}>
                  对照表头选择小数位和方向，修改后先写板再调零。确认制动器无励磁且联轴器静止。
                </p>
              </div>

              <div className="p-3.5 rounded-lg hairline flex items-center justify-between" style={{ background: 'var(--surface)' }}>
                <div>
                  <div className="text-[11px]" style={{ color: 'var(--muted)' }}>DYN-200 实时示数</div>
                  <div className="text-2xl font-semibold tabular mt-0.5">
                    {state.latest?.torque != null ? state.latest.torque.toFixed(3) : '—'}
                    <span className="text-xs font-normal ml-1.5" style={{ color: 'var(--muted)' }}>N·m</span>
                  </div>
                </div>
                {zeroDone && (
                  <span className="inline-flex items-center gap-1 text-xs font-medium text-emerald-500">
                    <CheckCircle2 className="w-4 h-4" /> 已归零
                  </span>
                )}
              </div>

              <div className="space-y-1.5">
                <div className="text-[11.5px]" style={{ color: 'var(--muted)' }}>DYN-200 表头小数位（Modbus 协议倍率，须与传感器红字表头一致）</div>
                <div className="grid grid-cols-3 gap-1.5">
                  {[{ d: 1, label: '1 位 (0.1)' }, { d: 2, label: '2 位 (0.01)' }, { d: 3, label: '3 位 (0.001)' }].map((item) => (
                    <button
                      key={item.d}
                      onClick={() => handleApplyDecimals(item.d)}
                      disabled={state.running || state.calibrating || state.debugging || (state.connected && !params)}
                      className="h-[32px] rounded-md text-xs hairline transition-colors duration-75"
                      style={{
                        background: dynDecimals === item.d ? 'var(--elevated)' : 'var(--surface)',
                        color: dynDecimals === item.d ? 'var(--ink)' : 'var(--muted)',
                        fontWeight: dynDecimals === item.d ? 600 : 400
                      }}
                    >
                      {item.label}
                    </button>
                  ))}
                </div>
                <p className="text-[11px] leading-snug" style={{ color: 'var(--muted)' }}>
                  DYN-200 串口只发原始整数，此项决定小数点位置而非显示格式；若与表头不一致会导致示数放大或缩小 10 倍，修改后请重新调零。
                </p>
              </div>

              <div className="space-y-1.5">
                <div className="text-[11.5px]" style={{ color: 'var(--muted)' }}>DYN-200 扭矩方向（堵转前须与电机正电流同号）</div>
                <div className="grid grid-cols-2 gap-1.5">
                  {([{ s: 1, label: '正向 (+1)' }, { s: -1, label: '反向 (-1)' }] as const).map((item) => (
                    <button
                      key={item.s}
                      onClick={() => handleApplySign(item.s)}
                      disabled={state.running || state.calibrating || state.debugging || (state.connected && !params)}
                      className="h-[32px] rounded-md text-xs hairline transition-colors duration-75"
                      style={{
                        background: dynSign === item.s ? 'var(--elevated)' : 'var(--surface)',
                        color: dynSign === item.s ? 'var(--ink)' : 'var(--muted)',
                        fontWeight: dynSign === item.s ? 600 : 400
                      }}
                    >
                      {item.label}
                    </button>
                  ))}
                </div>
              </div>

              <button className="studio-btn" disabled={!params||state.running||state.calibrating} onClick={()=>flash(true)}>将小数位与方向写入板卡 Flash</button><p>板卡实读 · {params?params.dynDecimals+" 位，方向 "+params.dynSign:"未读取"}</p><div className="flex gap-2 pt-2">
                <button onClick={handleZero} disabled={!state.connected || state.running || state.calibrating || state.debugging} className="flex-1 h-[34px] studio-btn-primary text-xs">
                  执行 DYN-200 调零
                </button>
                <button onClick={() => setStep(2)} className="px-4 h-[34px] studio-btn text-xs">
                  下一步 →
                </button>
              </div>
            </div>
          )}

          {step === 2 && (
            <div className="space-y-4">
              <div>
                <h3 className="text-[14px] font-semibold">自动扫描制动器特性曲线</h3>
                <p className="text-[12px] mt-1 leading-relaxed" style={{ color: 'var(--muted)' }}>
                  按实测扭矩调整电压步长，跨过目标时回到低档补测。有效稳速范围生成前馈表，第 3 步可手动写入 Flash。
                </p>
              </div>

              <div className="grid grid-cols-2 gap-3 text-xs">
                <label className="space-y-1">
                  <span style={{ color: 'var(--muted)' }}>目标最大扭矩 (N·m)</span>
                  <NumericInput step={0.2} min={0.3} max={500} value={maxTorqueNm}
                    onChange={setMaxTorqueNm}
                    className="w-full h-[34px] px-2.5 studio-input tabular text-sm" />
                </label>
                <label className="space-y-1">
                  <span style={{ color: 'var(--muted)' }}>
                    安全相电流上限 (A){boardLimitA !== null ? ` · 板卡 ${boardLimitA.toFixed(1)}A` : ''}
                  </span>
                  <NumericInput step={0.2} min={0.2} max={400} value={currentA}
                    onChange={setCurrentA}
                    className="w-full h-[34px] px-2.5 studio-input tabular text-sm" />
                </label>
              </div>

              {exceedsBoardLimit && (
                <div className="rounded-lg p-2.5 text-[11.5px] space-y-2 bg-amber-500/10 text-amber-700 dark:text-amber-300" style={{ border: '1px solid rgba(245,158,11,0.35)' }}>
                  <div>
                    当前设定电流 ({currentA.toFixed(1)} A) 高于板卡 Flash 相电流保护上限 ({boardLimitA!.toFixed(1)} A)，第 3 步闭环自检与试验流式指令会被板卡拒绝。
                  </div>
                  <button
                    type="button"
                    disabled={raisingLimit || state.running || state.calibrating || state.debugging}
                    onClick={handleRaiseBoardLimit}
                    className="px-2.5 h-[26px] rounded bg-amber-500 hover:bg-amber-600 text-white text-[11px] font-semibold disabled:opacity-40"
                  >
                    {raisingLimit ? '正在写入 Flash…' : `一键提高板卡上限至 ${Math.ceil(currentA)} A 并写入 Flash`}
                  </button>
                </div>
              )}

              <button
                onClick={() => setShowAdvanced((v) => !v)}
                className="inline-flex items-center gap-1 text-[11.5px]"
                style={{ color: 'var(--muted)' }}
              >
                {showAdvanced ? <ChevronUp className="w-3.5 h-3.5" /> : <ChevronDown className="w-3.5 h-3.5" />}
                高级扫点参数
              </button>

              {showAdvanced && (
                <div className="grid grid-cols-2 gap-2.5 p-3 rounded-lg hairline text-xs" style={{ background: 'var(--surface)' }}>
                  <label className="space-y-1">
                    <span style={{ color: 'var(--muted)' }}>扫描转速 (rpm)</span>
                    <NumericInput value={speedRpm} onChange={setSpeedRpm} className="w-full h-[28px] px-2 studio-input tabular" />
                  </label>
                  <label className="space-y-1">
                    <span style={{ color: 'var(--muted)' }}>电压上限 (mV)</span>
                    <NumericInput step={500} value={maxMv} onChange={setMaxMv} className="w-full h-[28px] px-2 studio-input tabular" />
                  </label>
                  <label className="space-y-1">
                    <span style={{ color: 'var(--muted)' }}>最大电压步长 (mV)</span>
                    <NumericInput step={100} value={stepMv} onChange={setStepMv} className="w-full h-[28px] px-2 studio-input tabular" />
                  </label>
                  <label className="flex items-center gap-2 pt-4 cursor-pointer" style={{ color: 'var(--ink-2)' }}>
                    <input type="checkbox" checked={bidirectional} onChange={(e) => setBidirectional(e.target.checked)} />
                    <span>正反转平均</span>
                  </label>
                </div>
              )}

              {state.calibrating && (
                <div className="space-y-1.5 text-xs">
                  <div className="flex justify-between">
                    <span style={{ color: 'var(--ink-2)' }}>{state.calMessage}</span>
                    <span className="tabular" style={{ color: 'var(--muted)' }}>{Math.round(state.calProgress * 100)}%</span>
                  </div>
                  <div className="h-1.5 rounded-full overflow-hidden" style={{ background: 'var(--elevated)' }}>
                    <div className="h-full bg-orange-500 transition-all duration-150" style={{ width: `${Math.round(state.calProgress * 100)}%` }} />
                  </div>
                </div>
              )}

              {!state.calibrating && state.calMessage && (
                <div className="text-xs p-2.5 rounded-lg hairline" style={{ background: 'var(--surface)', color: 'var(--ink-2)' }}>
                  {state.calMessage}
                </div>
              )}

              <div className="flex gap-2">
                {!state.calibrating ? (
                  <button onClick={handleStartScan} disabled={!state.connected || state.running || state.debugging}
                    className="flex-1 h-[34px] rounded-md bg-emerald-600 hover:bg-emerald-500 text-white text-xs font-semibold flex items-center justify-center gap-1.5 disabled:opacity-35">
                    <Play className="w-3.5 h-3.5" /> 开始自动扫描
                  </button>
                ) : (
                  <button onClick={handleStopScan}
                    className="flex-1 h-[34px] rounded-md bg-red-600 hover:bg-red-500 text-white text-xs font-semibold flex items-center justify-center gap-1.5">
                    <Square className="w-3.5 h-3.5" /> 停止扫描
                  </button>
                )}
                <button onClick={() => setStep(3)} className="px-4 h-[34px] studio-btn text-xs">下一步 →</button>
              </div>
            </div>
          )}

          {step === 3 && (
            <div className="space-y-4">
              <div>
                <h3 className="text-[14px] font-semibold">2 秒闭环精度自检 & 保存预设</h3>
                <p className="text-[12px] mt-1 leading-relaxed" style={{ color: 'var(--muted)' }}>
                  自检使用板卡生效表。要验证新曲线，请先在下方写入并核对读回。
                </p>
              </div>

              <div className="p-3.5 rounded-lg hairline space-y-3 text-xs" style={{ background: 'var(--surface)' }}>
                <div className="flex items-center justify-between">
                  <span style={{ color: 'var(--ink-2)' }}>自检目标扭矩 (N·m)</span>
                  <NumericInput step={0.1} min={0.2} max={500} value={verifyTargetNm}
                    onChange={setVerifyTargetNm}
                    className="w-20 h-[28px] px-2 studio-input tabular text-right" />
                </div>
                {exceedsBoardLimit && (
                  <div className="rounded-md p-2 text-[11px] space-y-1.5 bg-amber-500/10 text-amber-700 dark:text-amber-300" style={{ border: '1px solid rgba(245,158,11,0.35)' }}>
                    <div>
                      自检电流 ({currentA.toFixed(1)} A) 超出板卡 Flash 上限 ({boardLimitA!.toFixed(1)} A)，请先同步提高板卡上限。
                    </div>
                    <button
                      type="button"
                      disabled={raisingLimit || state.running || state.calibrating || state.debugging}
                      onClick={handleRaiseBoardLimit}
                      className="px-2.5 h-[24px] rounded bg-amber-500 hover:bg-amber-600 text-white text-[11px] font-semibold disabled:opacity-40"
                    >
                      {raisingLimit ? '正在写入 Flash…' : `提高板卡上限至 ${Math.ceil(currentA)} A 并写入 Flash`}
                    </button>
                  </div>
                )}
                <button onClick={handleVerify} disabled={!state.connected || verifying || state.running || state.calibrating || state.debugging}
                  className="w-full h-[32px] studio-btn text-xs font-medium">
                  {verifying ? '正在执行 2.5 秒闭环自检…' : '运行 2 秒闭环精度自检'}
                </button>
                {state.calVerify && (
                  <div className="p-2.5 rounded-md hairline text-[11.5px]" style={{ borderColor: !verifyCurrentMatch ? 'rgba(245,158,11,0.45)' : state.calVerify.passed ? 'rgba(16,185,129,0.4)' : 'rgba(245,158,11,0.4)' }}>
                    <div className="font-semibold" style={{ color: !verifyCurrentMatch ? '#f59e0b' : state.calVerify.passed ? '#10b981' : '#f59e0b' }}>
                      {!verifyCurrentMatch
                        ? '历史自检（板卡表或连接已变，请重新自检）'
                        : state.calVerify.passed
                          ? 'PASS · 当前板卡表闭环精度达标'
                          : '偏差偏大 · 请检查轴转动'}
                    </div>
                    <div className="tabular mt-0.5" style={{ color: 'var(--ink-2)' }}>
                      目标 {state.calVerify.targetNm} · 实测 {state.calVerify.avgMeasuredNm} N·m · 平均误差 ±{state.calVerify.avgErrorNm} N·m
                    </div>
                  </div>
                )}
              </div>

              <div className="space-y-2.5 text-xs">
                <label className="block space-y-1">
                  <span style={{ color: 'var(--muted)' }}>预设名称</span>
                  <input value={presetName} onChange={(e) => setPresetName(e.target.value)} className="w-full h-[32px] px-2.5 studio-input" />
                </label>
                <label className="block space-y-1">
                  <span style={{ color: 'var(--muted)' }}>台架备注（电机 / 减速比 / 制动器）</span>
                  <input value={presetNote} onChange={(e) => setPresetNote(e.target.value)} className="w-full h-[32px] px-2.5 studio-input" />
                </label>
                {state.calPoints.some(p=>p.v===0&&Math.abs(p.torqueNm)>0.5)&&<p>0 V 残余扭矩超过 0.5 N·m，请检查剩磁、摩擦或零偏。</p>}
                {[
                  { id: 'scan' as CurveSource, name: '本次扫描结果 ' + (state.scannedAt || ''), points: state.scanCurve },
                  { id: 'board' as CurveSource, name: '板卡当前生效表', points: params?.feedforward },
                  { id: 'local' as CurveSource, name: '本机存档 ' + (local?.name || ''), points: local?.feedforward }
                ].map((t) => (
                  <div key={t.id} className="p-2 rounded hairline flex items-center justify-between gap-2" style={{ background: effectiveSource === t.id ? 'var(--elevated)' : 'var(--surface)' }}>
                    <button type="button" onClick={() => setSelectedSource(t.id)} className="text-left flex-1 min-w-0">
                      <div className="font-medium truncate">{effectiveSource === t.id ? '● ' : '○ '}{t.name}</div>
                      <div className="text-[11px]" style={{ color: 'var(--muted)' }}>{t.points?.length || 0} 点{t.points?.length ? ` · 末点 ${(t.points[t.points.length - 1].torqueMnm / 1000).toFixed(2)} N·m` : ''}</div>
                    </button>
                  </div>
                ))}
                <div className="flex gap-2">
                  <button className="studio-btn flex-1" disabled={!state.connected} onClick={() => { onRefreshParams(); setSelectedSource('board'); }}>从板卡读取</button>
                  <button className="studio-btn flex-1" disabled={!params || !draft?.length || state.running || state.calibrating} onClick={() => flash(false)}>写入 Flash（{sourceLabel} · {draft?.length || 0} 点）</button>
                </div>
                <button onClick={handleSavePreset} className="w-full h-[34px] studio-btn-primary text-xs flex items-center justify-center gap-1.5">
                  <Save className="w-3.5 h-3.5" /> 保存到本机（{sourceLabel}，不改板卡）
                </button>
              </div>
            </div>
          )}
        </aside>

        {/* Right: Edge-to-Edge Live Curve & Data Table */}
        <section className="flex-1 min-w-0 flex flex-col" style={{ background: 'var(--scope-bg)' }}>
          <div className="flex-1 min-h-[240px] flex flex-col hairline-b">
            <div className="px-4 py-2 hairline-b flex items-center justify-between gap-2 text-xs" style={{ background: 'var(--chrome)' }}>
              <div className="flex items-center gap-1.5">
                {(['scan', 'board', 'local'] as CurveSource[]).map((src) => {
                  const has = src === 'scan' ? Boolean(state.scanCurve?.length || state.calPoints.length) : src === 'board' ? Boolean(params?.feedforward?.length) : Boolean(local?.feedforward?.length);
                  const lbl = src === 'scan' ? '本次扫描' : src === 'board' ? '板卡 Flash' : `本机存档`;
                  return (
                    <button key={src} type="button" disabled={!has} onClick={() => setSelectedSource(src)}
                      className="px-2 py-0.5 rounded text-[11px] hairline disabled:opacity-35"
                      style={{ background: effectiveSource === src ? 'var(--elevated)' : 'transparent', color: effectiveSource === src ? 'var(--ink)' : 'var(--muted)', fontWeight: effectiveSource === src ? 600 : 400 }}>
                      {lbl}
                    </button>
                  );
                })}
                <span className="ml-1.5 tabular text-[11px]" style={{ color: 'var(--muted)' }}>{activeCurve.length} 点</span>
              </div>
              {slopeInfo && (
                <span className="tabular text-[11px]" style={{ color: 'var(--muted)' }}>
                  斜率 ≈ <strong style={{ color: 'var(--ink)' }}>{slopeInfo} mV / N·m</strong> · 固件自动归一化
                </span>
              )}
            </div>
            <div ref={chartRef} className="flex-1 w-full min-h-0 p-2" />
          </div>

          <div className="h-[195px] flex flex-col" style={{ background: 'var(--surface)' }}>
            <div className="px-4 py-1.5 hairline-b text-[11px] font-medium" style={{ color: 'var(--muted)' }}>标定明细</div>
            <div className="flex-1 overflow-y-auto">
              <table className="w-full text-xs tabular">
                <thead className="sticky top-0 hairline-b" style={{ background: 'var(--surface-2)', color: 'var(--muted)' }}>
                  <tr>
                    <th className="py-1.5 px-4 text-left font-medium">#</th>
                    <th className="py-1.5 px-4 text-right font-medium">OUT1 (V)</th>
                    <th className="py-1.5 px-4 text-right font-medium">OUT1 (mV)</th>
                    <th className="py-1.5 px-4 text-right font-medium">实测扭矩 (N·m)</th>
                    <th className="py-1.5 px-4 text-right font-medium">实测扭矩 (mN·m)</th>
                  </tr>
                </thead>
                <tbody className="divide-y" style={{ borderColor: 'var(--hairline)' }}>
                  {activeCurve.map((pt, i) => (
                    <tr key={i} className="hover:bg-[var(--accent-soft)]">
                      <td className="py-1.5 px-4" style={{ color: 'var(--muted)' }}>{i + 1}</td>
                      <td className="py-1.5 px-4 text-right">{pt.v.toFixed(2)}</td>
                      <td className="py-1.5 px-4 text-right" style={{ color: 'var(--muted)' }}>{Math.round(pt.v * 1000)}</td>
                      <td className="py-1.5 px-4 text-right font-semibold text-orange-400">{pt.t.toFixed(3)}</td>
                      <td className="py-1.5 px-4 text-right" style={{ color: 'var(--muted)' }}>{Math.round(pt.t * 1000)}</td>
                    </tr>
                  ))}
                  {activeCurve.length === 0 && (
                    <tr><td colSpan={5} className="py-8 text-center font-sans" style={{ color: 'var(--muted)' }}>暂无标定点</td></tr>
                  )}
                </tbody>
              </table>
            </div>
          </div>
        </section>
      </div>
    </div>
  );
};
