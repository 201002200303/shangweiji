import React, { useState } from 'react';
import { NumericInput } from './NumericInput';
import {
  AppState, BenchPreset, BoardParams, BrakeMode, formatDuration, GlobalPlanConfig, LOCK_LOAD_DEFAULTS, makeGroup, makeStep, MotorMode,
  REPEAT_POLICY_LABELS, RepeatPolicy, Sample, TIME_UNIT_LABELS, TimeUnit, toSeconds,
  TRIAL_TEMPLATES, TrialGroup, TrialStep, WaveShape
} from '../types';
import { DualPreviewChart } from './DualPreviewChart';
import { ScopePrefs, UPlotOscilloscope } from './UPlotOscilloscope';
import {
  Play, Square, Plus, FolderPlus, Trash2, Copy, ArrowUp, ArrowDown,
  Undo2, ChevronRight, ChevronDown, Download, FileText, Eye, Cpu, RefreshCw, Compass, Check
} from 'lucide-react';

interface Props {
  state: AppState;
  samples: Sample[];
  groups: TrialGroup[];
  setGroups: (next: TrialGroup[], recordUndo?: boolean) => void;
  globalPlan: GlobalPlanConfig;
  setGlobalPlan: (next: GlobalPlanConfig) => void;
  canUndo: boolean;
  onUndo: () => void;
  dark: boolean;
  scopePrefs: ScopePrefs;
  onChangeScopePrefs: (next: ScopePrefs) => void;
  onStart: (onlyChecked: boolean, previewOnly: boolean) => void;
  onStop: () => void;
  presets: BenchPreset[];
  params: BoardParams | null;
  onApplyPreset: (name: string) => Promise<void> | void;
  onRefreshParams: () => void;
  onOpenCalibration: () => void;
}

const MOTOR_MODE_LABELS: Record<MotorMode, { label: string; unit: string }> = {
  speed: { label: '速度', unit: 'rpm' },
  position: { label: '位置角度', unit: '°' },
  current: { label: '电流', unit: 'A' },
  mit: { label: '混合 MIT', unit: '°' },
  torque: { label: '电机扭矩', unit: 'N·m' },
  rest: { label: '休眠 / 自由', unit: '' }
};

const SHAPE_LABELS: Record<WaveShape, string> = {
  const: '恒值',
  ramp: '线性斜坡',
  quarter_sine: '四分之一正弦弧',
  sine: '正弦波',
  triangle: '三角波',
  pulse: '方波 / 脉冲'
};

const BRAKE_MODE_LABELS: Record<BrakeMode, string> = {
  off: '不加载 (0 V)',
  lock_nm: '目标扭矩自动定压 (N·m)',
  closed_nm: '动态扭矩曲线闭环 (N·m)',
  direct_v: '手动固定电压 / 电压曲线 (V)'
};

const isPeriodic = (shape: WaveShape) => shape === 'sine' || shape === 'triangle' || shape === 'pulse';
const isTwoPoint = (shape: WaveShape) => shape === 'ramp' || shape === 'quarter_sine' || shape === 'pulse';

function maySlowOrReverse(s: TrialStep): boolean {
  if (s.motorMode !== 'speed') return true;
  const amp = s.motorShape === 'sine' || s.motorShape === 'triangle' ? Math.abs(s.motorAmp) : 0;
  const other = isTwoPoint(s.motorShape) ? s.motorEnd : s.motorStart;
  return Math.min(s.motorStart, other) - amp <= 1.5 && Math.max(s.motorStart, other) + amp >= -1.5;
}

function fmtNum(v: number | null | undefined, digits = 2, fallback = '—'): string {
  return typeof v === 'number' && Number.isFinite(v) ? v.toFixed(digits) : fallback;
}

function groupBadge(g: TrialGroup): string {
  if (g.repeatPolicy === 'once') return '1 次';
  if (g.repeatPolicy === 'count') return `×${g.repeatCount} 轮`;
  if (g.repeatPolicy === 'duration') return formatDuration(g.repeatDurationVal, g.repeatDurationUnit);
  return '无限循环';
}

function groupStepsSeconds(g: TrialGroup): number {
  return g.steps.filter((s) => s.enabled).reduce((acc, s) => acc + toSeconds(s.durationVal, s.durationUnit), 0);
}

function isGroupTruncated(g: TrialGroup): boolean {
  if (g.repeatPolicy !== 'duration') return false;
  return groupStepsSeconds(g) > toSeconds(g.repeatDurationVal, g.repeatDurationUnit) + 0.005;
}

const Field: React.FC<{ label: string; unit?: string; children: React.ReactNode }> = ({ label, unit, children }) => (
  <label className="block space-y-1">
    <div className="flex items-center justify-between text-[11px]" style={{ color: 'var(--muted)' }}>
      <span>{label}</span>
      {unit && <span className="tabular opacity-75">{unit}</span>}
    </div>
    {children}
  </label>
);

type Selection = { kind: 'group'; groupId: string } | { kind: 'step'; groupId: string; stepId: string };

export const TrialWorkspace: React.FC<Props> = ({
  state, samples, groups, setGroups, globalPlan, setGlobalPlan, canUndo, onUndo, dark, scopePrefs, onChangeScopePrefs,
  onStart, onStop, presets, params, onApplyPreset, onRefreshParams, onOpenCalibration
}) => {
  const [sel, setSel] = useState<Selection>(() =>
    groups[0]?.steps[0]
      ? { kind: 'step', groupId: groups[0].id, stepId: groups[0].steps[0].id }
      : { kind: 'group', groupId: groups[0]?.id || '' }
  );
  const [sideTab, setSideTab] = useState<'tree' | 'templates' | 'flash'>('tree');
  const [applyingPreset, setApplyingPreset] = useState<string>('');
  const [viewMode, setViewMode] = useState<'auto' | 'preview' | 'scope'>('auto');
  const [scopeFullscreen, setScopeFullscreen] = useState<boolean>(false);

  const selectedGroup = groups.find((g) => g.id === sel.groupId) || groups[0];
  const selectedStep = sel.kind === 'step'
    ? selectedGroup?.steps.find((s) => s.id === sel.stepId) || selectedGroup?.steps[0]
    : null;
  const showScope = viewMode === 'scope' || (viewMode === 'auto' && (state.running || samples.length > 0));

  const mutateGroup = (gid: string, patch: Partial<TrialGroup>, recordUndo = false) => {
    setGroups(groups.map((g) => (g.id === gid ? { ...g, ...patch } : g)), recordUndo);
  };

  const mutateStep = (gid: string, sid: string, patch: Partial<TrialStep>, recordUndo = false) => {
    setGroups(
      groups.map((g) =>
        g.id === gid ? { ...g, steps: g.steps.map((s) => (s.id === sid ? { ...s, ...patch } : s)) } : g
      ),
      recordUndo
    );
  };

  const addGroup = () => {
    const ng = makeGroup({ name: `组合 ${groups.length + 1}` });
    setGroups([...groups, ng], true);
    setSel({ kind: 'group', groupId: ng.id });
  };

  const addStep = () => {
    if (!selectedGroup) return;
    const base = selectedStep || selectedGroup.steps[selectedGroup.steps.length - 1];
    const nextStallStart = base && isTwoPoint(base.stallShape) ? base.stallEndNm : (base?.stallStartNm ?? 0);
    const nextMotorStart = base && isTwoPoint(base.motorShape) ? base.motorEnd : (base?.motorStart ?? 20);
    const nextBrakeStart = base && isTwoPoint(base.brakeShape) ? base.brakeEnd : (base?.brakeStart ?? 1.0);
    const ns = makeStep(base ? {
      name: `段 ${selectedGroup.steps.length + 1}`,
      mode: base.mode,
      durationVal: base.durationVal,
      durationUnit: base.durationUnit,
      motorMode: base.motorMode,
      motorShape: base.motorShape,
      motorStart: nextMotorStart,
      motorEnd: nextMotorStart,
      motorAmp: base.motorAmp,
      motorFreqHz: base.motorFreqHz,
      motorDuty: base.motorDuty,
      motorCurrentA: base.motorCurrentA,
      motorSpeedLimitRpm: base.motorSpeedLimitRpm,
      mitKp: base.mitKp,
      mitKd: base.mitKd,
      brakeMode: base.brakeMode,
      brakeShape: base.brakeShape,
      brakeStart: nextBrakeStart,
      brakeEnd: nextBrakeStart,
      brakeAmp: base.brakeAmp,
      brakeFreqHz: base.brakeFreqHz,
      brakeDuty: base.brakeDuty,
      lockSpeedRpm: base.lockSpeedRpm,
      lockCurrentA: base.lockCurrentA,
      lockTimeoutS: base.lockTimeoutS,
      stallLockV: base.stallLockV,
      stallMaxCurrentA: base.stallMaxCurrentA,
      stallShape: base.stallShape,
      stallStartNm: nextStallStart,
      stallEndNm: nextStallStart,
      stallAmpNm: base.stallAmpNm,
      stallFreqHz: base.stallFreqHz,
      stallDuty: base.stallDuty
    } : { name: `段 ${selectedGroup.steps.length + 1}` });
    setGroups(
      groups.map((g) => (g.id === selectedGroup.id ? { ...g, collapsed: false, steps: [...g.steps, ns] } : g)),
      true
    );
    setSel({ kind: 'step', groupId: selectedGroup.id, stepId: ns.id });
  };

  const duplicateSelected = () => {
    if (!selectedGroup) return;
    if (sel.kind === 'group') {
      const ng = makeGroup({
        ...selectedGroup,
        id: undefined,
        name: selectedGroup.name + ' 副本',
        steps: selectedGroup.steps.map((s) => makeStep({ ...s, id: undefined }))
      });
      const idx = groups.findIndex((g) => g.id === selectedGroup.id);
      const next = [...groups];
      next.splice(idx + 1, 0, ng);
      setGroups(next, true);
      setSel({ kind: 'group', groupId: ng.id });
    } else if (selectedStep) {
      const ns = makeStep({ ...selectedStep, id: undefined, name: selectedStep.name + ' 副本' });
      setGroups(
        groups.map((g) => {
          if (g.id !== selectedGroup.id) return g;
          const idx = g.steps.findIndex((s) => s.id === selectedStep.id);
          const sts = [...g.steps];
          sts.splice(idx + 1, 0, ns);
          return { ...g, steps: sts };
        }),
        true
      );
      setSel({ kind: 'step', groupId: selectedGroup.id, stepId: ns.id });
    }
  };

  const moveSelected = (dir: -1 | 1) => {
    if (!selectedGroup) return;
    if (sel.kind === 'group') {
      const idx = groups.findIndex((g) => g.id === selectedGroup.id);
      const t = idx + dir;
      if (t < 0 || t >= groups.length) return;
      const copy = [...groups];
      const [item] = copy.splice(idx, 1);
      copy.splice(t, 0, item);
      setGroups(copy, true);
    } else if (selectedStep) {
      const idx = selectedGroup.steps.findIndex((s) => s.id === selectedStep.id);
      const t = idx + dir;
      if (t < 0 || t >= selectedGroup.steps.length) return;
      const sts = [...selectedGroup.steps];
      const [item] = sts.splice(idx, 1);
      sts.splice(t, 0, item);
      mutateGroup(selectedGroup.id, { steps: sts }, true);
    }
  };

  const deleteSelected = () => {
    if (!selectedGroup) return;
    if (sel.kind === 'group') {
      if (groups.length <= 1) return;
      const next = groups.filter((g) => g.id !== selectedGroup.id);
      setGroups(next, true);
      setSel({ kind: 'group', groupId: next[0].id });
    } else if (selectedStep) {
      if (selectedGroup.steps.length <= 1) return;
      const sts = selectedGroup.steps.filter((s) => s.id !== selectedStep.id);
      mutateGroup(selectedGroup.id, { steps: sts }, true);
      setSel({ kind: 'step', groupId: selectedGroup.id, stepId: sts[0].id });
    }
  };

  const toggleAllChecked = () => {
    const allOn = groups.every((g) => g.enabled && g.steps.every((s) => s.enabled));
    setGroups(
      groups.map((g) => ({ ...g, enabled: !allOn, steps: g.steps.map((s) => ({ ...s, enabled: !allOn })) })),
      false
    );
  };

  const loadTemplate = (idx: number) => {
    const next = TRIAL_TEMPLATES[idx].groups();
    setGroups(next, true);
    if (next[0]?.steps[0]) setSel({ kind: 'step', groupId: next[0].id, stepId: next[0].steps[0].id });
    setSideTab('tree');
    setViewMode('preview');
  };

  const latest = state.latest;
  const torqueErr = latest && latest.torque != null && latest.targetTorque > 0
    ? (state.lockStage ? Math.abs(latest.torque) : latest.torque) - latest.targetTorque
    : null;
  const errColor = torqueErr == null
    ? 'var(--muted)'
    : Math.abs(torqueErr) <= 0.04 ? '#10b981' : Math.abs(torqueErr) <= 0.12 ? '#f59e0b' : '#ef4444';

  const motorUnit = selectedStep ? MOTOR_MODE_LABELS[selectedStep.motorMode].unit : '';
  const stageLabel = state.lockStage === 'CalibratingLoad' ? '自动定载'
    : state.lockStage === 'Executing' ? '锁压执行'
    : latest?.stage === 'AutoLoad' ? '自动定载' : latest?.stage || 'Idle';

  return (
    <div className="flex flex-col h-full min-h-0">
      {/* Seamless 50px Edge-to-Edge Telemetry Ribbon */}
      <div
        className="kpi-strip h-[50px] shrink-0 hairline-b grid grid-cols-6 divide-x"
        style={{ background: 'var(--surface)', borderColor: 'var(--hairline)' }}
      >
        <div className="px-3.5 flex flex-col justify-center min-w-0" style={{ borderColor: 'var(--hairline)' }}>
          <div className="flex items-center justify-between text-[10.5px] whitespace-nowrap" style={{ color: 'var(--muted)' }}>
            <span className="flex items-center gap-1.5"><span className="w-1.5 h-1.5 rounded-full bg-orange-400" /> DYN-200 扭矩</span>
            <span className="tabular font-medium" style={{ color: errColor }}>
              {torqueErr == null ? '—' : `Δ${torqueErr >= 0 ? '+' : ''}${torqueErr.toFixed(3)}`}
            </span>
          </div>
          <div className="flex items-baseline gap-1.5 tabular whitespace-nowrap">
            <span className="text-[16px] font-semibold">{fmtNum(latest?.torque, 3)}</span>
            <span className="text-[11px]" style={{ color: 'var(--muted)' }}>N·m</span>
            <span className="ml-auto text-[11px] text-sky-400">目标 {fmtNum(latest?.targetTorque, 2, '0.00')}</span>
          </div>
        </div>

        <div className="px-3.5 flex flex-col justify-center min-w-0" style={{ borderColor: 'var(--hairline)' }}>
          <div className="flex items-center justify-between text-[10.5px] whitespace-nowrap" style={{ color: 'var(--muted)' }}>
            <span className="flex items-center gap-1.5"><span className="w-1.5 h-1.5 rounded-full bg-emerald-400" /> 转速 / 角度</span>
            <span className="tabular">{fmtNum(latest?.angle, 1)}°</span>
          </div>
          <div className="flex items-baseline gap-1 tabular whitespace-nowrap">
            <span className="text-[16px] font-semibold">{fmtNum(latest?.speed, 1)}</span>
            <span className="text-[11px]" style={{ color: 'var(--muted)' }}>rpm</span>
          </div>
        </div>

        <div className="px-3.5 flex flex-col justify-center min-w-0" style={{ borderColor: 'var(--hairline)' }}>
          <div className="flex items-center justify-between text-[10.5px] whitespace-nowrap" style={{ color: 'var(--muted)' }}>
            <span className="flex items-center gap-1.5"><span className="w-1.5 h-1.5 rounded-full bg-purple-400" /> 电机相电流</span>
            <span className="tabular">给定 {fmtNum(latest?.motorCmd, 1, '0')}</span>
          </div>
          <div className="flex items-baseline gap-1 tabular whitespace-nowrap">
            <span className="text-[16px] font-semibold">{fmtNum(latest?.phaseA, 3)}</span>
            <span className="text-[11px]" style={{ color: 'var(--muted)' }}>A</span>
          </div>
        </div>

        <div className="px-3.5 flex flex-col justify-center min-w-0" style={{ borderColor: 'var(--hairline)' }}>
          <div className="flex items-center justify-between text-[10.5px] whitespace-nowrap" style={{ color: 'var(--muted)' }}>
            <span className="flex items-center gap-1.5"><span className="w-1.5 h-1.5 rounded-full bg-rose-400" /> OUT1 制动器</span>
            <span className="tabular">指 {fmtNum(latest?.outCmdV, 2)} V</span>
          </div>
          <div className="flex items-baseline gap-1 tabular whitespace-nowrap">
            <span className="text-[16px] font-semibold">{fmtNum(latest?.outMeasV, 2)}</span>
            <span className="text-[11px]" style={{ color: 'var(--muted)' }}>V 回采</span>
          </div>
        </div>

        <div className="px-3.5 flex flex-col justify-center min-w-0" style={{ borderColor: 'var(--hairline)' }}>
          <div className="flex items-center justify-between text-[10.5px] whitespace-nowrap" style={{ color: 'var(--muted)' }}>
            <span>48V 母线</span>
            <span className="tabular">{fmtNum(latest?.busW, 1)} W</span>
          </div>
          <div className="flex items-baseline gap-1.5 tabular whitespace-nowrap">
            <span className="text-[16px] font-semibold">{fmtNum(latest?.busV, 1)}</span>
            <span className="text-[11px]" style={{ color: 'var(--muted)' }}>V</span>
            <span className="ml-auto text-[11px]" style={{ color: 'var(--muted)' }}>{fmtNum(latest?.busA, 2)} A</span>
          </div>
        </div>

        <div className="px-3.5 flex flex-col justify-center min-w-0" style={{ borderColor: 'var(--hairline)' }}>
          <div className="flex items-center justify-between text-[10.5px] whitespace-nowrap" style={{ color: 'var(--muted)' }}>
            <span>温度 / 状态</span>
            <span className="tabular font-medium" style={{ color: latest?.fault && latest.fault !== 'None' ? '#ef4444' : '#10b981' }}>
              {latest?.fault && latest.fault !== 'None' ? latest.fault : stageLabel}
            </span>
          </div>
          <div className="flex items-baseline gap-2 tabular text-[13px] font-semibold whitespace-nowrap">
            <span>NTC {fmtNum(latest?.ntcC, 1)}°</span>
            <span className="ml-auto text-[11px] font-normal" style={{ color: 'var(--muted)' }}>电机 {fmtNum(latest?.motorC, 1)}°</span>
          </div>
        </div>
      </div>

      {/* Main Split: Left v1.8 Group+Segment Composer + Right Scope */}
      <div className="flex-1 min-h-0 flex">
        {!scopeFullscreen && (
          <aside className="w-[348px] shrink-0 hairline-r flex flex-col min-h-0" style={{ background: 'var(--chrome)' }}>
            {/* Always-Visible Active Flash Strategy Banner */}
            <div
              className="shrink-0 px-3 py-1.5 hairline-b flex items-center justify-between gap-2 text-[11px]"
              style={{ background: 'var(--surface)' }}
            >
              <button
                onClick={() => setSideTab(sideTab === 'flash' ? 'tree' : 'flash')}
                className="flex items-center gap-1.5 min-w-0 text-left hover:opacity-90"
                title="点击在首页直接切换或查看当前板卡 Flash 标定策略"
              >
                <Cpu className="w-3.5 h-3.5 shrink-0 text-sky-400" />
                <span className="truncate font-semibold" style={{ color: 'var(--ink)' }}>
                  {state.activePreset || '默认策略'}
                </span>
                {params && (
                  <span
                    className="tabular text-[10px] px-1 py-0.2 rounded hairline shrink-0"
                    style={{
                      color: params.loadedFromFlash ? '#10b981' : '#f59e0b',
                      borderColor: params.loadedFromFlash ? 'rgba(16,185,129,0.4)' : 'rgba(245,158,11,0.4)'
                    }}
                  >
                    {params.loadedFromFlash ? 'Flash' : 'RAM'} · {params.dynDecimals}位 · {params.dynSign < 0 ? '-1' : '+1'}
                  </span>
                )}
              </button>
              <button
                onClick={() => setSideTab(sideTab === 'flash' ? 'tree' : 'flash')}
                className="shrink-0 px-1.5 py-0.5 rounded text-[10.5px] studio-btn"
              >
                {sideTab === 'flash' ? '返回编排' : '切换策略'}
              </button>
            </div>

            {/* Top Tab Switcher: 组合编排 | 快捷模板 | Flash 策略 */}
            <div className="h-[36px] shrink-0 px-3 hairline-b flex items-center justify-between gap-1.5 text-xs">
              <div className="inline-flex rounded-md p-0.5 hairline" style={{ background: 'var(--surface-2)' }}>
                <button
                  onClick={() => setSideTab('tree')}
                  className="px-2 py-0.5 rounded text-[11px]"
                  style={{
                    background: sideTab === 'tree' ? 'var(--elevated)' : 'transparent',
                    color: sideTab === 'tree' ? 'var(--ink)' : 'var(--muted)',
                    fontWeight: sideTab === 'tree' ? 600 : 400
                  }}
                >
                  组合 ({groups.length})
                </button>
                <button
                  onClick={() => setSideTab('templates')}
                  className="px-2 py-0.5 rounded text-[11px]"
                  style={{
                    background: sideTab === 'templates' ? 'var(--elevated)' : 'transparent',
                    color: sideTab === 'templates' ? 'var(--ink)' : 'var(--muted)',
                    fontWeight: sideTab === 'templates' ? 600 : 400
                  }}
                >
                  快捷模板
                </button>
                <button
                  onClick={() => setSideTab('flash')}
                  className="px-2 py-0.5 rounded text-[11px]"
                  style={{
                    background: sideTab === 'flash' ? 'var(--elevated)' : 'transparent',
                    color: sideTab === 'flash' ? 'var(--ink)' : 'var(--muted)',
                    fontWeight: sideTab === 'flash' ? 600 : 400
                  }}
                >
                  Flash 策略
                </button>
              </div>
              <button
                onClick={onUndo}
                disabled={!canUndo || state.running}
                className="h-[24px] px-2 studio-btn text-[11px] flex items-center gap-1"
                title="撤销上一步编排改动"
              >
                <Undo2 className="w-3 h-3" /> 撤销
              </button>
            </div>

            {sideTab === 'flash' ? (
              <div className="flex-1 overflow-y-auto p-3 space-y-3 text-xs">
                {/* Live Board Flash Summary */}
                <div className="p-2.5 rounded-lg hairline space-y-2" style={{ background: 'var(--surface)' }}>
                  <div className="flex items-center justify-between">
                    <span className="text-[11.5px] font-semibold flex items-center gap-1.5">
                      <Cpu className="w-3.5 h-3.5 text-sky-400" /> 当前板卡 Flash 实读
                    </span>
                    <button
                      onClick={onRefreshParams}
                      disabled={!state.connected || state.running}
                      className="h-[22px] px-1.5 studio-btn text-[10.5px] flex items-center gap-1"
                    >
                      <RefreshCw className="w-3 h-3" /> 刷新
                    </button>
                  </div>
                  {params ? (
                    <div className="grid grid-cols-2 gap-1.5 text-[11px] tabular">
                      <div className="p-1.5 rounded hairline" style={{ background: 'var(--surface-2)' }}>
                        <div style={{ color: 'var(--muted)' }}>存储来源</div>
                        <div className="font-semibold" style={{ color: params.loadedFromFlash ? '#10b981' : '#f59e0b' }}>
                          {params.loadedFromFlash ? 'Flash 持久生效' : 'RAM 临时参数'}
                        </div>
                      </div>
                      <div className="p-1.5 rounded hairline" style={{ background: 'var(--surface-2)' }}>
                        <div style={{ color: 'var(--muted)' }}>DYN-200 协议</div>
                        <div className="font-semibold">
                          {params.dynDecimals} 位小数 · {params.dynSign < 0 ? '反向 (-1)' : '正向 (+1)'}
                        </div>
                      </div>
                      <div className="p-1.5 rounded hairline" style={{ background: 'var(--surface-2)' }}>
                        <div style={{ color: 'var(--muted)' }}>制动器前馈表</div>
                        <div className="font-semibold">
                          {params.feedforward.length} 点
                          {params.feedforward.length > 0 && ` · ${(params.feedforward[params.feedforward.length - 1].torqueMnm / 1000).toFixed(1)} N·m`}
                        </div>
                      </div>
                      <div className="p-1.5 rounded hairline" style={{ background: 'var(--surface-2)' }}>
                        <div style={{ color: 'var(--muted)' }}>相电流 / OUT1 上限</div>
                        <div className="font-semibold">
                          {(params.motorLimitMa / 1000).toFixed(1)} A · {params.dacLimitMv > 0 ? `${(params.dacLimitMv / 1000).toFixed(1)} V` : '10.0 V'}
                        </div>
                      </div>
                    </div>
                  ) : (
                    <div className="text-[11px]" style={{ color: 'var(--muted)' }}>
                      {state.connected ? '正在读取板卡 Flash 参数…' : '未连接板卡：切换策略将预设保存，连机后点击即可写入 Flash。'}
                    </div>
                  )}
                </div>

                {/* Saved Flash Strategy List */}
                <div className="space-y-2">
                  <div className="flex items-center justify-between">
                    <span className="text-[11px] font-semibold" style={{ color: 'var(--ink-2)' }}>
                      可选台架 Flash 策略 ({presets.length})
                    </span>
                    <button
                      onClick={onOpenCalibration}
                      className="text-[11px] text-sky-400 hover:underline flex items-center gap-1"
                    >
                      <Compass className="w-3 h-3" /> 新建/标定 →
                    </button>
                  </div>
                  {state.connected&&<p className="text-xs leading-5">写入会更新制动参数和标定表。若预设电流更高，板卡相电流上限也会提高至该值。</p>}
                  {presets.map((p) => {
                    const isActive = state.activePreset === p.name;
                    const busy = applyingPreset === p.name;
                    const maxFfNm = p.feedforward.length > 0 ? p.feedforward[p.feedforward.length - 1].torqueMnm / 1000 : p.maxTorqueNm;
                    return (
                      <div
                        key={p.name}
                        className="p-2.5 rounded-lg hairline space-y-1.5"
                        style={{
                          background: isActive ? 'var(--elevated)' : 'var(--surface)',
                          borderColor: isActive ? 'rgba(56,189,248,0.55)' : 'var(--hairline)'
                        }}
                      >
                        <div className="flex items-center justify-between gap-2">
                          <div className="min-w-0">
                            <div className="text-[12px] font-semibold truncate flex items-center gap-1.5">
                              <span>{p.name}</span>
                              {isActive && (
                                <span className="text-[10px] px-1.5 py-0.2 rounded bg-sky-500/20 text-sky-400 font-medium shrink-0">
                                  当前
                                </span>
                              )}
                            </div>
                            {p.note && <div className="text-[10.5px] truncate mt-0.5" style={{ color: 'var(--muted)' }}>{p.note}</div>}
                          </div>
                          <button
                            disabled={state.running || state.calibrating || state.debugging || busy}
                            onClick={async () => {
                              setApplyingPreset(p.name);
                              try { await onApplyPreset(p.name); } finally { setApplyingPreset(''); }
                            }}
                            className={`shrink-0 h-[26px] px-2.5 text-[11px] rounded-md flex items-center gap-1 ${
                              isActive ? 'studio-btn' : 'studio-btn-primary'
                            }`}
                          >
                            <Check className="w-3 h-3" />
                            {busy ? '写入中…' : (state.connected ? (isActive ? '重写 Flash' : '写入 Flash') : '选用')}
                          </button>
                        </div>
                        <div className="flex flex-wrap gap-x-3 gap-y-0.5 text-[10.5px] tabular" style={{ color: 'var(--muted)' }}>
                          <span>DYN {p.dynDecimals} 位</span>
                          <span>前馈 {p.feedforward.length} 点 ({maxFfNm.toFixed(1)} N·m)</span>
                          <span>OUT1 {p.dacLimitMv > 0 ? `${(p.dacLimitMv / 1000).toFixed(1)} V` : '10 V'}</span>
                        </div>
                      </div>
                    );
                  })}
                  {presets.length === 0 && (
                    <div className="p-4 text-center rounded-lg hairline text-[11.5px]" style={{ color: 'var(--muted)' }}>
                      暂无已保存策略，请前往「标定向导」新建。
                    </div>
                  )}
                </div>
              </div>
            ) : sideTab === 'templates' ? (
              <div className="flex-1 overflow-y-auto p-3 space-y-2">
                {TRIAL_TEMPLATES.map((tpl, idx) => (
                  <button
                    key={tpl.name}
                    onClick={() => loadTemplate(idx)}
                    disabled={state.running}
                    className="w-full text-left p-3 rounded-lg hairline hover:bg-[var(--surface-2)] disabled:opacity-40"
                    style={{ background: 'var(--surface)' }}
                  >
                    <div className="text-[12.5px] font-semibold">{tpl.name}</div>
                    <div className="text-[11px] mt-1 leading-relaxed" style={{ color: 'var(--muted)' }}>{tpl.desc}</div>
                  </button>
                ))}
              </div>
            ) : (
              <div className="flex-1 min-h-0 flex flex-col">
                {/* Group + Segment Tree Toolbar (v1.8 style) */}
                <div className="px-2.5 py-1.5 hairline-b flex items-center justify-between text-[11px]" style={{ color: 'var(--muted)' }}>
                  <div className="flex items-center gap-1">
                    <button onClick={addGroup} disabled={state.running} className="h-[22px] px-1.5 studio-btn text-[11px] flex items-center gap-1" title="新建组合">
                      <FolderPlus className="w-3 h-3" /> 组合
                    </button>
                    <button onClick={addStep} disabled={state.running} className="h-[22px] px-1.5 studio-btn text-[11px] flex items-center gap-1" title="在当前组合内添加段">
                      <Plus className="w-3 h-3" /> 段
                    </button>
                    <button onClick={toggleAllChecked} disabled={state.running} className="h-[22px] px-1.5 studio-btn text-[11px]">
                      全选
                    </button>
                  </div>
                  <div className="flex items-center gap-0.5">
                    <button onClick={duplicateSelected} disabled={state.running} className="p-1 rounded hover:bg-[var(--accent-soft)]" title="复制"><Copy className="w-3 h-3" /></button>
                    <button onClick={() => moveSelected(-1)} disabled={state.running} className="p-1 rounded hover:bg-[var(--accent-soft)]" title="上移"><ArrowUp className="w-3 h-3" /></button>
                    <button onClick={() => moveSelected(1)} disabled={state.running} className="p-1 rounded hover:bg-[var(--accent-soft)]" title="下移"><ArrowDown className="w-3 h-3" /></button>
                    <button onClick={deleteSelected} disabled={state.running} className="p-1 rounded hover:bg-[var(--accent-soft)] hover:text-red-500" title="删除"><Trash2 className="w-3 h-3" /></button>
                  </div>
                </div>

                {/* Compact Global Execution Policy Strip */}
                <div className="px-2.5 py-1.5 hairline-b space-y-1.5 text-[11px]" style={{ background: 'var(--surface)' }}>
                  <div className="flex items-center gap-1.5">
                    <span className="shrink-0 font-medium" style={{ color: 'var(--muted)' }}>全局</span>
                    <select
                      value={globalPlan.repeatPolicy}
                      onChange={(e) => setGlobalPlan({ ...globalPlan, repeatPolicy: e.target.value as RepeatPolicy })}
                      disabled={state.running}
                      className="flex-1 h-[24px] px-1.5 studio-input text-[11px]"
                    >
                      <option value="once">按各组顺序运行 1 遍</option>
                      <option value="count">整体重复指定轮数</option>
                      <option value="duration">整体循环指定时长</option>
                      <option value="infinite">整体无限循环</option>
                    </select>
                    {globalPlan.repeatPolicy === 'count' && (
                      <div className="flex items-center gap-1 shrink-0">
                        <NumericInput
                          min={1} max={999999}
                          value={globalPlan.repeatCount}
                          onChange={(v) => setGlobalPlan({ ...globalPlan, repeatCount: v })}
                          disabled={state.running}
                          className="w-14 h-[24px] px-1.5 studio-input tabular text-right text-[11px]"
                        />
                        <span style={{ color: 'var(--muted)' }}>轮</span>
                      </div>
                    )}
                    {globalPlan.repeatPolicy === 'duration' && (
                      <div className="flex items-center gap-1 shrink-0">
                        <NumericInput
                          min={0.1} step={1}
                          value={globalPlan.repeatDurationVal}
                          onChange={(v) => setGlobalPlan({ ...globalPlan, repeatDurationVal: v })}
                          disabled={state.running}
                          className="w-14 h-[24px] px-1.5 studio-input tabular text-right text-[11px]"
                        />
                        <select
                          value={globalPlan.repeatDurationUnit}
                          onChange={(e) => setGlobalPlan({ ...globalPlan, repeatDurationUnit: e.target.value as TimeUnit })}
                          disabled={state.running}
                          className="h-[24px] px-1 studio-input text-[11px]"
                        >
                          {Object.entries(TIME_UNIT_LABELS).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
                        </select>
                      </div>
                    )}
                  </div>
                </div>

                {/* Group + Segment Tree List */}
                <div className="max-h-[190px] shrink-0 overflow-y-auto px-2 py-1.5 hairline-b space-y-1 text-xs">
                  {groups.map((grp) => {
                    const gSelected = sel.kind === 'group' && sel.groupId === grp.id;
                    const truncated = isGroupTruncated(grp);
                    return (
                      <div key={grp.id} className="space-y-0.5">
                        {/* Group Row */}
                        <div
                          onClick={() => setSel({ kind: 'group', groupId: grp.id })}
                          className="relative flex items-center gap-1.5 px-1.5 py-1 rounded cursor-pointer transition-colors duration-75"
                          style={{ background: gSelected ? 'var(--accent-soft)' : 'transparent' }}
                        >
                          {gSelected && <span className="absolute left-0 top-1 bottom-1 w-[2px] rounded-full" style={{ background: 'var(--ink)' }} />}
                          <input
                            type="checkbox"
                            checked={grp.enabled}
                            onClick={(e) => e.stopPropagation()}
                            onChange={(e) => mutateGroup(grp.id, { enabled: e.target.checked })}
                            className="shrink-0"
                          />
                          <button
                            onClick={(e) => { e.stopPropagation(); mutateGroup(grp.id, { collapsed: !grp.collapsed }); }}
                            className="p-0.5 opacity-60 hover:opacity-100"
                          >
                            {grp.collapsed ? <ChevronRight className="w-3 h-3" /> : <ChevronDown className="w-3 h-3" />}
                          </button>
                          <span className="font-semibold text-[12px] truncate" style={{ opacity: grp.enabled ? 1 : 0.45 }}>{grp.name}</span>
                          <span
                            className="ml-auto tabular text-[10.5px] px-1.5 py-0.5 rounded shrink-0"
                            style={{
                              background: truncated ? 'rgba(245,158,11,0.16)' : 'var(--surface-2)',
                              color: truncated ? '#f59e0b' : 'var(--muted)'
                            }}
                            title={truncated ? '已勾选段时长总和超过组循环时长，将在到期时截断' : undefined}
                          >
                            {truncated ? `⚠ ${groupBadge(grp)}` : groupBadge(grp)}
                          </span>
                        </div>

                        {/* Nested Step Rows */}
                        {!grp.collapsed && grp.steps.map((st, sIdx) => {
                          const sSelected = sel.kind === 'step' && sel.groupId === grp.id && sel.stepId === st.id;
                          const tag = st.mode === 'sine_stall'
                            ? `正弦堵转 · ±${st.sineStallPeakNm ?? 50} N·m`
                            : st.mode === 'stall'
                              ? `堵转 · ${SHAPE_LABELS[st.stallShape]}`
                              : `${MOTOR_MODE_LABELS[st.motorMode].label} · ${BRAKE_MODE_LABELS[st.brakeMode].split(' ')[0]}`;
                          return (
                            <div
                              key={st.id}
                              onClick={() => setSel({ kind: 'step', groupId: grp.id, stepId: st.id })}
                              className="relative flex items-center gap-1.5 pl-6 pr-2 py-1 rounded cursor-pointer transition-colors duration-75"
                              style={{ background: sSelected ? 'var(--accent-soft)' : 'transparent', opacity: grp.enabled && st.enabled ? 1 : 0.45 }}
                            >
                              {sSelected && <span className="absolute left-4 top-1 bottom-1 w-[2px] rounded-full" style={{ background: 'var(--ink)' }} />}
                              <input
                                type="checkbox"
                                checked={st.enabled}
                                onClick={(e) => e.stopPropagation()}
                                onChange={(e) => mutateStep(grp.id, st.id, { enabled: e.target.checked })}
                                className="shrink-0"
                              />
                              <div className="min-w-0 flex-1">
                                <div className="flex items-center gap-1.5 text-[11.5px]">
                                  <span className="tabular text-[10px]" style={{ color: 'var(--muted)' }}>{sIdx + 1}</span>
                                  <span className="truncate font-medium">{st.name}</span>
                                  <span className="ml-auto tabular text-[10.5px] shrink-0" style={{ color: 'var(--muted)' }}>
                                    {formatDuration(st.durationVal, st.durationUnit)}
                                  </span>
                                </div>
                                <div className="text-[10.5px] truncate" style={{ color: 'var(--muted)' }}>{tag}</div>
                              </div>
                            </div>
                          );
                        })}
                      </div>
                    );
                  })}
                </div>

                {/* Contextual Property Inspector: Group OR Step */}
                <div className="flex-1 min-h-0 overflow-y-auto px-3 py-3 space-y-3 text-xs">
                  {sel.kind === 'group' && selectedGroup ? (
                    <div key={selectedGroup.id} className="space-y-3">
                      <div className="text-[11px] font-semibold" style={{ color: 'var(--ink-2)' }}>组合与循环设置</div>
                      <Field label="组合名称">
                        <input
                          value={selectedGroup.name}
                          onChange={(e) => mutateGroup(selectedGroup.id, { name: e.target.value })}
                          className="w-full h-[28px] px-2 studio-input text-[12px]"
                        />
                      </Field>
                      <Field label="执行 / 循环方式">
                        <select
                          value={selectedGroup.repeatPolicy}
                          onChange={(e) => mutateGroup(selectedGroup.id, { repeatPolicy: e.target.value as RepeatPolicy })}
                          className="w-full h-[28px] px-2 studio-input text-[12px]"
                        >
                          {Object.entries(REPEAT_POLICY_LABELS).map(([k, v]) => (
                            <option key={k} value={k}>{v}</option>
                          ))}
                        </select>
                      </Field>

                      {selectedGroup.repeatPolicy === 'count' && (
                        <Field label="重复次数" unit="轮">
                          <NumericInput
                            min={1} max={999999}
                            value={selectedGroup.repeatCount}
                            onChange={(v) => mutateGroup(selectedGroup.id, { repeatCount: v })}
                            className="w-full h-[28px] px-2 studio-input tabular"
                          />
                        </Field>
                      )}

                      {selectedGroup.repeatPolicy === 'duration' && (
                        <div className="grid grid-cols-3 gap-2">
                          <div className="col-span-2">
                            <Field label="总循环时长">
                              <NumericInput
                                step={1} min={0.1}
                                value={selectedGroup.repeatDurationVal}
                                onChange={(v) => mutateGroup(selectedGroup.id, { repeatDurationVal: v })}
                                className="w-full h-[28px] px-2 studio-input tabular"
                              />
                            </Field>
                          </div>
                          <Field label="单位">
                            <select
                              value={selectedGroup.repeatDurationUnit}
                              onChange={(e) => mutateGroup(selectedGroup.id, { repeatDurationUnit: e.target.value as TimeUnit })}
                              className="w-full h-[28px] px-1.5 studio-input text-[12px]"
                            >
                              {Object.entries(TIME_UNIT_LABELS).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
                            </select>
                          </Field>
                        </div>
                      )}

                      {isGroupTruncated(selectedGroup) && (
                        <div className="p-2.5 rounded-md hairline space-y-2 text-[11px] text-amber-600 dark:text-amber-300" style={{ background: 'rgba(245,158,11,0.08)', borderColor: 'rgba(245,158,11,0.35)' }}>
                          <div>
                            提示：组内已勾选段总长 <strong>{groupStepsSeconds(selectedGroup).toFixed(1)} 秒</strong>，当前组总时长仅设 <strong>{formatDuration(selectedGroup.repeatDurationVal, selectedGroup.repeatDurationUnit)}</strong>，运行到时将自动截断（保留为软提示，可按需运行）。
                          </div>
                          <div className="flex items-center gap-1.5">
                            <button
                              type="button"
                              onClick={() => mutateGroup(selectedGroup.id, { repeatPolicy: 'once' })}
                              className="px-2 py-0.5 rounded hairline text-[10.5px] font-medium"
                              style={{ background: 'var(--surface)', color: 'var(--ink)' }}
                            >
                              改为运行一次
                            </button>
                            <button
                              type="button"
                              onClick={() => mutateGroup(selectedGroup.id, {
                                repeatDurationVal: Number(groupStepsSeconds(selectedGroup).toFixed(1)),
                                repeatDurationUnit: 's'
                              })}
                              className="px-2 py-0.5 rounded hairline text-[10.5px] font-medium"
                              style={{ background: 'var(--surface)', color: 'var(--ink)' }}
                            >
                              同步为 {groupStepsSeconds(selectedGroup).toFixed(1)} 秒
                            </button>
                          </div>
                        </div>
                      )}

                      <p className="text-[11px] leading-relaxed p-2.5 rounded-md hairline" style={{ background: 'var(--surface)', color: 'var(--muted)' }}>
                        组合内的所有勾选段按顺序执行。可将准备、耐久循环与收尾拆成多个组合；选择「无限循环」时会持续执行直到点击停止并安全归零。
                      </p>
                    </div>
                  ) : selectedGroup && selectedStep ? (
                    <div key={selectedStep.id} className="space-y-3">
                      {selectedGroup && isGroupTruncated(selectedGroup) && (
                        <div className="p-2 rounded-md hairline text-[10.5px] text-amber-600 dark:text-amber-300 flex items-center justify-between gap-2" style={{ background: 'rgba(245,158,11,0.08)', borderColor: 'rgba(245,158,11,0.35)' }}>
                          <span>当前组限 {formatDuration(selectedGroup.repeatDurationVal, selectedGroup.repeatDurationUnit)}，段总长 {groupStepsSeconds(selectedGroup).toFixed(1)} 秒将被截断</span>
                          <button
                            type="button"
                            onClick={() => mutateGroup(selectedGroup.id, { repeatPolicy: 'once' })}
                            className="shrink-0 px-1.5 py-0.5 rounded hairline font-medium"
                            style={{ background: 'var(--surface)', color: 'var(--ink)' }}
                          >
                            改为一次
                          </button>
                        </div>
                      )}

                      {/* Step Name + Duration with ms/s/min/h unit */}
                      <Field label="段名称">
                        <input
                          value={selectedStep.name}
                          onChange={(e) => mutateStep(selectedGroup.id, selectedStep.id, { name: e.target.value })}
                          className="w-full h-[28px] px-2 studio-input text-[12px] font-medium"
                        />
                      </Field>
                      <div className="grid grid-cols-3 gap-2">
                        <div className="col-span-2">
                          <Field label="本段时长">
                            <NumericInput
                              step={0.5} min={0.1}
                              value={selectedStep.durationVal}
                              onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { durationVal: v })}
                              className="w-full h-[28px] px-2 studio-input tabular"
                            />
                          </Field>
                        </div>
                        <Field label="单位">
                          <select
                            value={selectedStep.durationUnit}
                            onChange={(e) => mutateStep(selectedGroup.id, selectedStep.id, { durationUnit: e.target.value as TimeUnit })}
                            className="w-full h-[28px] px-1.5 studio-input text-[12px]"
                          >
                            {Object.entries(TIME_UNIT_LABELS).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
                          </select>
                        </Field>
                      </div>

                      {/* Intuitive Mode Toggle: 转动带载 | 堵转 | 正弦堵转 */}
                      <div className="grid grid-cols-3 p-0.5 rounded-md hairline" style={{ background: 'var(--surface-2)' }}>
                        <button
                          onClick={() => mutateStep(selectedGroup.id, selectedStep.id, { mode: 'dual' })}
                          className="py-1 rounded text-[11.5px]"
                          style={{
                            background: selectedStep.mode === 'dual' ? 'var(--elevated)' : 'transparent',
                            color: selectedStep.mode === 'dual' ? 'var(--ink)' : 'var(--muted)',
                            fontWeight: selectedStep.mode === 'dual' ? 600 : 400
                          }}
                        >
                          转动带载
                        </button>
                        <button
                          onClick={() => mutateStep(selectedGroup.id, selectedStep.id, { mode: 'stall' })}
                          className="py-1 rounded text-[11.5px]"
                          style={{
                            background: selectedStep.mode === 'stall' ? 'var(--elevated)' : 'transparent',
                            color: selectedStep.mode === 'stall' ? 'var(--ink)' : 'var(--muted)',
                            fontWeight: selectedStep.mode === 'stall' ? 600 : 400
                          }}
                        >
                          堵转
                        </button>
                        <button
                          onClick={() => mutateStep(selectedGroup.id, selectedStep.id, {
                            mode: 'sine_stall',
                            sineStallPeakNm: selectedStep.sineStallPeakNm ?? 50,
                            sineStallPeriodS: selectedStep.sineStallPeriodS ?? 10,
                            sineStallRampAps: selectedStep.sineStallRampAps ?? 1.0
                          })}
                          className="py-1 rounded text-[11.5px]"
                          style={{
                            background: selectedStep.mode === 'sine_stall' ? 'var(--elevated)' : 'transparent',
                            color: selectedStep.mode === 'sine_stall' ? 'var(--ink)' : 'var(--muted)',
                            fontWeight: selectedStep.mode === 'sine_stall' ? 600 : 400
                          }}
                        >
                          正弦堵转
                        </button>
                      </div>

                      {selectedStep.mode === 'sine_stall' ? (
                        <div className="space-y-2.5 pt-2 hairline-t">
                          <div className="text-[11px] leading-relaxed" style={{ color: 'var(--muted)' }}>
                            先抱闸稳压 0.6s 锁死输出端 → 慢速自动辨识轴系扭转刚度并校验正峰 → 平滑回零后采用 20 kHz 位置伺服内环 + 200 Hz 扭矩外环串级跟踪，彻底消除静摩擦平顶与阶梯跳变（反接/过载自动中止）。
                          </div>
                          <div className="grid grid-cols-2 gap-2">
                            <Field label="抱死电压" unit="V">
                              <NumericInput step={0.5} min={0} max={10} value={selectedStep.stallLockV}
                                onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { stallLockV: v })}
                                className="w-full h-[28px] px-2 studio-input tabular" />
                            </Field>
                            <Field label="目标峰值扭矩" unit="N·m">
                              <NumericInput step={5} min={0.5} max={1000} value={selectedStep.sineStallPeakNm ?? 50}
                                onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { sineStallPeakNm: v })}
                                className="w-full h-[28px] px-2 studio-input tabular" />
                            </Field>
                          </div>
                          <div className="grid grid-cols-2 gap-2">
                            <Field label="相电流上限" unit="A">
                              <NumericInput step={1} min={0.5} max={400} value={selectedStep.stallMaxCurrentA}
                                onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { stallMaxCurrentA: v })}
                                className="w-full h-[28px] px-2 studio-input tabular" />
                            </Field>
                            <Field label="正弦周期" unit="s">
                              <NumericInput step={1} min={0.5} max={300} value={selectedStep.sineStallPeriodS ?? 10}
                                onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { sineStallPeriodS: v })}
                                className="w-full h-[28px] px-2 studio-input tabular" />
                            </Field>
                          </div>
                          <div className="grid grid-cols-2 gap-2 items-end">
                            <Field label="寻峰斜率" unit="A/s">
                              <NumericInput step={0.2} min={0.1} max={50} value={selectedStep.sineStallRampAps ?? 1.0}
                                onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { sineStallRampAps: v })}
                                className="w-full h-[28px] px-2 studio-input tabular" />
                            </Field>
                            <div className="h-[28px] flex items-center text-[11px] tabular" style={{ color: 'var(--muted)' }}>
                              ≈ {(toSeconds(selectedStep.durationVal, selectedStep.durationUnit) / Math.max(0.1, selectedStep.sineStallPeriodS ?? 10)).toFixed(1)} 个正弦循环
                            </div>
                          </div>
                        </div>
                      ) : selectedStep.mode === 'stall' ? (
                        <div className="space-y-2.5 pt-2 hairline-t">
                          <div className="text-[11px] leading-relaxed" style={{ color: 'var(--muted)' }}>
                            制动器抱死轴，固件在线辨识电机力矩常数并闭环调节相电流跟踪 DYN-200（同向防反转）。
                          </div>
                          <div className="grid grid-cols-2 gap-2">
                            <Field label="抱死电压" unit="V">
                              <NumericInput step={0.5} min={0} max={10} value={selectedStep.stallLockV}
                                onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { stallLockV: v })}
                                className="w-full h-[28px] px-2 studio-input tabular" />
                            </Field>
                            <Field label="相电流上限" unit="A">
                              <NumericInput step={0.2} min={0.1} max={400} value={selectedStep.stallMaxCurrentA}
                                onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { stallMaxCurrentA: v })}
                                className="w-full h-[28px] px-2 studio-input tabular" />
                            </Field>
                          </div>
                          <Field label="目标堵转扭矩波形">
                            <select value={selectedStep.stallShape}
                              onChange={(e) => mutateStep(selectedGroup.id, selectedStep.id, { stallShape: e.target.value as WaveShape })}
                              className="w-full h-[28px] px-2 studio-input text-[12px]">
                              {Object.entries(SHAPE_LABELS).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
                            </select>
                          </Field>
                          <div className="grid grid-cols-2 gap-2">
                            <Field label={selectedStep.stallShape === 'sine' || selectedStep.stallShape === 'triangle' ? '中心值' : '起始扭矩'} unit="N·m">
                              <NumericInput step={0.1} value={selectedStep.stallStartNm}
                                onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { stallStartNm: v })}
                                className="w-full h-[28px] px-2 studio-input tabular" />
                            </Field>
                            {selectedStep.stallShape !== 'const' && (
                              <Field label={isTwoPoint(selectedStep.stallShape) ? '终点 / 高值' : '幅值'} unit="N·m">
                                <NumericInput step={0.1}
                                  value={isTwoPoint(selectedStep.stallShape) ? selectedStep.stallEndNm : selectedStep.stallAmpNm}
                                  onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, isTwoPoint(selectedStep.stallShape) ? { stallEndNm: v } : { stallAmpNm: v })}
                                  className="w-full h-[28px] px-2 studio-input tabular" />
                              </Field>
                            )}
                          </div>
                          {isPeriodic(selectedStep.stallShape) && (
                            <div className="grid grid-cols-2 gap-2">
                              <Field label="频率" unit="Hz">
                                <NumericInput step={0.1} min={0.01} value={selectedStep.stallFreqHz}
                                  onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { stallFreqHz: v })}
                                  className="w-full h-[28px] px-2 studio-input tabular" />
                              </Field>
                              {selectedStep.stallShape === 'pulse' && (
                                <Field label="占空比" unit="0~1">
                                  <NumericInput step={0.1} min={0.05} max={0.95} value={selectedStep.stallDuty}
                                    onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { stallDuty: v })}
                                    className="w-full h-[28px] px-2 studio-input tabular" />
                                </Field>
                              )}
                            </div>
                          )}
                        </div>
                      ) : (
                        <>
                          {/* Motor Control */}
                          <div className="space-y-2 pt-2 hairline-t">
                            <div className="flex items-center justify-between text-[11px] font-semibold" style={{ color: 'var(--ink-2)' }}>
                              <span className="flex items-center gap-1.5"><span className="w-1.5 h-1.5 rounded-full bg-emerald-400" /> 电机控制</span>
                            </div>
                            <div className="grid grid-cols-2 gap-2">
                              <select value={selectedStep.motorMode}
                                onChange={(e) => {
                                  const motorMode = e.target.value as MotorMode;
                                  let brakeMode = selectedStep.brakeMode;
                                  if (brakeMode === 'closed_nm' && motorMode !== 'speed' && motorMode !== 'rest') brakeMode = 'lock_nm';
                                  if (brakeMode === 'lock_nm' && motorMode === 'rest') brakeMode = 'off';
                                  mutateStep(selectedGroup.id, selectedStep.id, { motorMode, brakeMode });
                                }}
                                className="h-[28px] px-2 studio-input text-[12px]">
                                {Object.entries(MOTOR_MODE_LABELS).map(([k, v]) => <option key={k} value={k}>{v.label}</option>)}
                              </select>
                              <select value={selectedStep.motorShape}
                                onChange={(e) => mutateStep(selectedGroup.id, selectedStep.id, { motorShape: e.target.value as WaveShape })}
                                disabled={selectedStep.motorMode === 'rest'}
                                className="h-[28px] px-2 studio-input text-[12px]">
                                {Object.entries(SHAPE_LABELS).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
                              </select>
                            </div>
                            {selectedStep.motorMode !== 'rest' && (
                              <>
                                <div className="grid grid-cols-2 gap-2">
                                  <Field label={selectedStep.motorShape === 'sine' || selectedStep.motorShape === 'triangle' ? '中心值' : '起始值'} unit={motorUnit}>
                                    <NumericInput step={0.5} value={selectedStep.motorStart}
                                      onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { motorStart: v })}
                                      className="w-full h-[28px] px-2 studio-input tabular" />
                                  </Field>
                                  {selectedStep.motorShape !== 'const' ? (
                                    <Field label={isTwoPoint(selectedStep.motorShape) ? '终点 / 高值' : '幅值'} unit={motorUnit}>
                                      <NumericInput step={0.5}
                                        value={isTwoPoint(selectedStep.motorShape) ? selectedStep.motorEnd : selectedStep.motorAmp}
                                        onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, isTwoPoint(selectedStep.motorShape) ? { motorEnd: v } : { motorAmp: v })}
                                        className="w-full h-[28px] px-2 studio-input tabular" />
                                    </Field>
                                  ) : (
                                    (selectedStep.motorMode === 'speed' || selectedStep.motorMode === 'position') && (
                                      <Field label="限流" unit="A">
                                        <NumericInput step={0.2} min={0.1} value={selectedStep.motorCurrentA}
                                          onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { motorCurrentA: v })}
                                          className="w-full h-[28px] px-2 studio-input tabular" />
                                      </Field>
                                    )
                                  )}
                                </div>
                                {(isPeriodic(selectedStep.motorShape) || (selectedStep.motorShape !== 'const' && (selectedStep.motorMode === 'speed' || selectedStep.motorMode === 'position'))) && (
                                  <div className="grid grid-cols-2 gap-2">
                                    {isPeriodic(selectedStep.motorShape) && (
                                      <Field label="频率" unit="Hz">
                                        <NumericInput step={0.1} min={0.01} value={selectedStep.motorFreqHz}
                                          onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { motorFreqHz: v })}
                                          className="w-full h-[28px] px-2 studio-input tabular" />
                                      </Field>
                                    )}
                                    {(selectedStep.motorMode === 'speed' || selectedStep.motorMode === 'position') && (
                                      <Field label="限流" unit="A">
                                        <NumericInput step={0.2} min={0.1} value={selectedStep.motorCurrentA}
                                          onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { motorCurrentA: v })}
                                          className="w-full h-[28px] px-2 studio-input tabular" />
                                      </Field>
                                    )}
                                  </div>
                                )}
                              </>
                            )}
                          </div>

                          {/* Magnetic Powder Brake */}
                          <div className="space-y-2 pt-2 hairline-t">
                            <div className="flex items-center justify-between text-[11px] font-semibold" style={{ color: 'var(--ink-2)' }}>
                              <span className="flex items-center gap-1.5"><span className="w-1.5 h-1.5 rounded-full bg-sky-400" /> 磁粉制动器</span>
                            </div>
                            <Field label="加载方式">
                              <select value={selectedStep.brakeMode}
                                onChange={(e) => mutateStep(selectedGroup.id, selectedStep.id, { brakeMode: e.target.value as BrakeMode })}
                                className="w-full h-[28px] px-2 studio-input text-[12px]">
                                {Object.entries(BRAKE_MODE_LABELS).map(([k, v]) => (
                                  <option key={k} value={k} disabled={k === 'lock_nm' && selectedStep.motorMode === 'rest'}>{v}</option>
                                ))}
                              </select>
                            </Field>
                            {selectedStep.brakeMode === 'closed_nm' && maySlowOrReverse(selectedStep) && (
                              <p role="alert" className="rounded-md px-2 py-1.5 text-[11px] leading-relaxed text-amber-700 dark:text-amber-300 bg-amber-500/10">
                                当前电机模式存在过零/停转，实时扭矩闭环可能导致制动器过励磁。建议改用「目标扭矩自动定压」。
                              </p>
                            )}
                            {selectedStep.brakeMode === 'lock_nm' && (
                              <>
                                <Field label="目标定载扭矩" unit="N·m">
                                  <NumericInput step={0.1} min={0.001} max={500} value={selectedStep.brakeStart}
                                    onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { brakeStart: v })}
                                    className="w-full h-[28px] px-2 studio-input tabular" />
                                </Field>
                                <details className="rounded-md hairline p-2 space-y-2">
                                  <summary className="cursor-pointer text-[11.5px]" style={{ color: 'var(--ink-2)' }}>定载参数</summary>
                                  <div className="grid grid-cols-3 gap-2">
                                    <Field label="寻压转速" unit="rpm">
                                      <NumericInput step={1} min={3} max={3276.7}
                                        value={selectedStep.lockSpeedRpm ?? LOCK_LOAD_DEFAULTS.lockSpeedRpm}
                                        fallbackOnBlur={LOCK_LOAD_DEFAULTS.lockSpeedRpm}
                                        onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { lockSpeedRpm: v })}
                                        className="min-w-0 w-full h-[28px] px-2 studio-input tabular" />
                                    </Field>
                                    <Field label="寻压限流" unit="A">
                                      <NumericInput step={0.1} min={0.1} max={400}
                                        value={selectedStep.lockCurrentA ?? LOCK_LOAD_DEFAULTS.lockCurrentA}
                                        fallbackOnBlur={LOCK_LOAD_DEFAULTS.lockCurrentA}
                                        onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { lockCurrentA: v })}
                                        className="min-w-0 w-full h-[28px] px-2 studio-input tabular" />
                                    </Field>
                                    <Field label="超时" unit="s">
                                      <NumericInput step={0.1} min={0.8}
                                        value={selectedStep.lockTimeoutS ?? LOCK_LOAD_DEFAULTS.lockTimeoutS}
                                        fallbackOnBlur={LOCK_LOAD_DEFAULTS.lockTimeoutS}
                                        onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { lockTimeoutS: v })}
                                        className="min-w-0 w-full h-[28px] px-2 studio-input tabular" />
                                    </Field>
                                  </div>
                                  <p className="text-[11px]" style={{ color: 'var(--muted)' }}>寻压限流受板端相电流上限约束。</p>
                                </details>
                              </>
                            )}
                            {(selectedStep.brakeMode === 'closed_nm' || selectedStep.brakeMode === 'direct_v') && (
                              <>
                                <Field label="加载波形">
                                  <select value={selectedStep.brakeShape}
                                    onChange={(e) => mutateStep(selectedGroup.id, selectedStep.id, { brakeShape: e.target.value as WaveShape })}
                                    className="w-full h-[28px] px-2 studio-input text-[12px]">
                                    {Object.entries(SHAPE_LABELS).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
                                  </select>
                                </Field>
                                <div className="grid grid-cols-2 gap-2">
                                  <Field label={selectedStep.brakeShape === 'sine' || selectedStep.brakeShape === 'triangle' ? '中心值' : '起始值'} unit={selectedStep.brakeMode === 'direct_v' ? 'V' : 'N·m'}>
                                    <NumericInput step={0.1} min={0} max={selectedStep.brakeMode === 'direct_v' ? 10 : 100}
                                      value={selectedStep.brakeStart}
                                      onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { brakeStart: v })}
                                      className="w-full h-[28px] px-2 studio-input tabular" />
                                  </Field>
                                  {selectedStep.brakeShape !== 'const' && (
                                    <Field label={isTwoPoint(selectedStep.brakeShape) ? '终点 / 高值' : '幅值'} unit={selectedStep.brakeMode === 'direct_v' ? 'V' : 'N·m'}>
                                      <NumericInput step={0.1} min={0}
                                        value={isTwoPoint(selectedStep.brakeShape) ? selectedStep.brakeEnd : selectedStep.brakeAmp}
                                        onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, isTwoPoint(selectedStep.brakeShape) ? { brakeEnd: v } : { brakeAmp: v })}
                                        className="w-full h-[28px] px-2 studio-input tabular" />
                                    </Field>
                                  )}
                                </div>
                                {isPeriodic(selectedStep.brakeShape) && (
                                  <div className="grid grid-cols-2 gap-2">
                                    <Field label="频率" unit="Hz">
                                      <NumericInput step={0.1} min={0.01} value={selectedStep.brakeFreqHz}
                                        onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { brakeFreqHz: v })}
                                        className="w-full h-[28px] px-2 studio-input tabular" />
                                    </Field>
                                    {selectedStep.brakeShape === 'pulse' && (
                                      <Field label="占空比" unit="0~1">
                                        <NumericInput step={0.1} min={0.05} max={0.95} value={selectedStep.brakeDuty}
                                          onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { brakeDuty: v })}
                                          className="w-full h-[28px] px-2 studio-input tabular" />
                                      </Field>
                                    )}
                                  </div>
                                )}
                              </>
                            )}
                          </div>
                        </>
                      )}
                    </div>
                  ) : null}
                </div>
              </div>
            )}

            {/* Sticky Bottom Execution Bar: 演练 / 运行勾选 / 运行全部 / 停止 */}
            <div className="p-2.5 hairline-t space-y-2 shrink-0" style={{ background: 'var(--surface)' }}>
              <div className="grid grid-cols-4 gap-1">
                <button
                  onClick={() => { setViewMode('scope'); onStart(true, true); }}
                  disabled={state.running || state.calibrating || state.debugging}
                  className="h-[30px] studio-btn text-[11.5px] font-medium flex items-center justify-center gap-1"
                  title="离线演练勾选的组合与段"
                >
                  <Eye className="w-3 h-3" /> 演练
                </button>
                <button
                  onClick={() => { setViewMode('scope'); onStart(true, false); }}
                  disabled={!state.connected || state.running || state.calibrating || state.debugging}
                  className="h-[30px] rounded-md bg-emerald-600 hover:bg-emerald-500 text-white text-[11.5px] font-semibold flex items-center justify-center gap-1 disabled:opacity-35"
                  title="实机运行已勾选的组合与段"
                >
                  <Play className="w-3 h-3" /> 运行勾选
                </button>
                <button
                  onClick={() => { setViewMode('scope'); onStart(false, false); }}
                  disabled={!state.connected || state.running || state.calibrating || state.debugging}
                  className="h-[30px] studio-btn text-[11.5px] font-medium"
                  title="实机运行全部组合"
                >
                  运行全部
                </button>
                <button
                  onClick={onStop}
                  disabled={!state.running}
                  className="h-[30px] studio-btn text-[11.5px] font-medium flex items-center justify-center gap-1"
                  style={state.running ? { borderColor: '#ef4444', color: '#ef4444' } : undefined}
                >
                  <Square className="w-3 h-3" /> 停止
                </button>
              </div>
              <div className="flex items-center justify-between text-[11px] px-0.5" style={{ color: 'var(--muted)' }}>
                <span>Space 冻结 · F 全屏</span>
                <div className="flex items-center gap-2.5">
                  <a href="/api/export/csv" download className="inline-flex items-center gap-1 hover:text-[var(--ink)]"><Download className="w-3 h-3" /> CSV</a>
                  <a href="/api/export/html" download onClick={(e) => { (e.currentTarget as HTMLAnchorElement).href = `/api/export/html?t=${Date.now()}`; }} className="inline-flex items-center gap-1 hover:text-[var(--ink)]"><FileText className="w-3 h-3" /> 报告</a>
                </div>
              </div>
            </div>
          </aside>
        )}

        {/* Right: Expansive Plan Preview or Zero-Jitter uPlot Oscilloscope */}
        <section className="flex-1 min-w-0 min-h-0 flex flex-col">
          {showScope ? (
            <UPlotOscilloscope
              samples={samples}
              dark={dark}
              fullscreen={scopeFullscreen}
              prefs={scopePrefs}
              onChangePrefs={onChangeScopePrefs}
              onToggleFullscreen={() => setScopeFullscreen((v) => !v)}
              onSwitchPreview={() => setViewMode('preview')}
            />
          ) : (
            <DualPreviewChart
              groups={groups}
              globalPlan={globalPlan}
              selectedGroupId={selectedGroup?.id}
              dark={dark}
              onSwitchScope={() => setViewMode('scope')}
            />
          )}
        </section>
      </div>
    </div>
  );
};
