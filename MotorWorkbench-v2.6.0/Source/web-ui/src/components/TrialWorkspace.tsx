import type {Bench} from './Bench';
import {changeMotor,changeBrake,advice} from '../utils/engineering';
import {TraceViewer} from './TraceViewer';
import React, { useState } from 'react';
import { NumericInput } from './NumericInput';
import {
  AppState, BrakeMode, formatDuration, GlobalPlanConfig, LOCK_LOAD_DEFAULTS, makeGroup, makeStep, MotorMode,
  REPEAT_POLICY_LABELS, RepeatPolicy, Sample, TIME_UNIT_LABELS, TimeUnit, toSeconds,
  TRIAL_TEMPLATES, TrialGroup, TrialStep, WaveShape
} from '../types';
import { DualPreviewChart } from './DualPreviewChart';
import { ScopePrefs, UPlotOscilloscope } from './UPlotOscilloscope';
import {
  Play, Square, Plus, FolderPlus, Trash2, Copy, ArrowUp, ArrowDown,
  Undo2, ChevronRight, ChevronDown, Download, FileText, Eye, Cpu, RefreshCw, Compass, Check, Shield, X
} from 'lucide-react';

interface Props {
  bench?:Bench;
  onSetup?:()=>void;
  setupBusy:boolean;
  chosen:string;
  choose:(id:string)=>void;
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
  limitReport?: { errors: string[]; details: string[] } | null;
  onInspectLimits?: (onlyChecked: boolean) => void;
  onClearLimitReport?: () => void;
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

// Edits made before switching modes belong to that mode's existing draft.
function MotorProtocolFields({step,change}:{step:TrialStep;change:(patch:Partial<TrialStep>)=>void}) {
  type Key='motorSpeedLimitRpm'|'mitKp'|'mitKd';
  const input=(mode:'position'|'mit',key:Key,title:string)=>{
    const active=step.motorMode===mode;
    const slot=step.motorSlots?.[mode];
    const speed=key==='motorSpeedLimitRpm';
    const value=(!active?slot?.[key]:undefined)??step[key]??(speed?60:key==='mitKp'?10:0.5);
    const edit=(n:number)=>change(active?{[key]:n}:{
      [key]:n,motorSlots:{...step.motorSlots,[mode]:{...slot,[key]:n}}
    });
    return <Field label={title} unit={speed?'rpm':undefined}>
      <NumericInput min={speed ? 0.1 : 0} max={speed?3276.7:undefined} step={speed?1:.1} value={value}
        onChange={edit} className="studio-input p-1.5 w-full"/>
    </Field>;
  };
  return <>
    <div className="grid grid-cols-2 gap-2">
      {input('position','motorSpeedLimitRpm','位置 · 期望速度')}
      <Field label="脉冲 · 高电平占空比" unit="%">
        <NumericInput min={0} max={100} step={1} value={(step.motorDuty??0.5)*100}
          onChange={n=>change({motorDuty:n/100})} className="studio-input p-1.5 w-full"/>
      </Field>
      {input('mit','mitKp','MIT Kp')}{input('mit','mitKd','MIT Kd')}
    </div>
    <p className="text-[11px] text-[var(--muted)]">仅对应模式或波形生效。{step.motorMode==='mit'?'MIT 帧无相电流限幅字段。':''}</p>
  </>;
}

type Selection = { kind: 'group'; groupId: string } | { kind: 'step'; groupId: string; stepId: string };

export const TrialWorkspace: React.FC<Props> = ({
  state, samples, groups, setGroups, globalPlan, setGlobalPlan, canUndo, onUndo, dark, scopePrefs, onChangeScopePrefs,
  onStart, onStop, limitReport, onInspectLimits, onClearLimitReport, bench,chosen,choose,onSetup,setupBusy
}) => {
  const [sel, setSel]=useState<Selection>(()=>{
    const g=groups.find(g=>g.steps.some(s=>s.id===chosen))||groups[0];
    const step=g?.steps.find(s=>s.id===chosen)||g?.steps[0];
    return step?{kind:'step',groupId:g.id,stepId:step.id}:{kind:'group',groupId:g?.id||''}
  });
  const [sideTab, setSideTab] = useState<'tree' | 'templates' >('tree');
  const [viewMode, setViewMode] = useState<'auto' | 'preview' | 'scope'|'compare'|'report'>('auto');
  const [scopeFullscreen, setScopeFullscreen] = useState<boolean>(false);

  const selectedGroup = groups.find((g) => g.id === sel.groupId) || groups[0];
  const selectedStep = sel.kind === 'step'
    ? selectedGroup?.steps.find((s) => s.id === sel.stepId) || selectedGroup?.steps[0]
    : null;
  const showScope = viewMode === 'scope' || (viewMode === 'auto' && (state.running || samples.length > 0));
  React.useEffect(()=>choose(selectedStep?.id||''),[selectedStep?.id,choose]);
  const hint=selectedStep&&advice(selectedStep,bench?.transmission.effectiveKt);
  const setField=(patch:Partial<TrialStep>)=>selectedStep&&mutateStep(selectedGroup.id,selectedStep.id,patch,true);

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
      ...base,id:undefined,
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
      lockSpeedTolerancePct: base.lockSpeedTolerancePct,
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
  const torqueErr=latest?.torque!=null&&latest.controlTarget!=null
    ? (latest.sentBrakeNm!=null?Math.abs(latest.torque):latest.torque)-latest.controlTarget:null;
  const errColor = torqueErr == null
    ? 'var(--muted)'
    : Math.abs(torqueErr) <= 0.04 ? '#10b981' : Math.abs(torqueErr) <= 0.12 ? '#f59e0b' : '#ef4444';

  const motorUnit = selectedStep ? MOTOR_MODE_LABELS[selectedStep.motorMode].unit : '';
  const stageLabel = state.lockStage === 'CalibratingLoad' ? '自动定载'
    : state.lockStage === 'Executing' ? '锁压执行'
    : latest?.stage === 'AutoLoad' ? '自动定载' : latest?.stage || 'Idle';

  return (
    <div className="flex flex-col h-full min-h-0">
      {onSetup&&!scopeFullscreen&&<div className="setup-banner">
        <span>尚未选定装夹方案 · 首次使用请点击「新建装夹」完成引导配置</span>
        <button className="studio-btn-primary px-3 py-2" disabled={setupBusy} onClick={onSetup}>+ 新建装夹</button>
      </div>}
      <div
        className="kpi-strip min-h-[50px] shrink-0 hairline-b grid grid-cols-6 divide-x"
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
            <span className="ml-auto text-[11px] text-sky-400">{latest?.controlTarget!=null?'目标 '+fmtNum(latest.controlTarget,2):latest?.sentBrakeV!=null?'定压 '+fmtNum(latest.sentBrakeV,3)+' V':'观测'}</span>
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
            <span>NTC {fmtNum(latest?.ntcC, 1)}°</span>
            <span className="tabular font-medium" style={{ color: latest?.fault && latest.fault !== 'None' ? '#ef4444' : '#10b981' }}>
              {latest?.fault && latest.fault !== 'None' ? latest.fault : stageLabel}
            </span>
          </div>
          <div className="flex items-baseline justify-between gap-1 tabular text-[11px] font-semibold whitespace-nowrap">
            <span>线圈 {fmtNum(latest?.motorC, 1)}°</span>
            <span>MOS {fmtNum(latest?.mosC, 1)}°</span>
          </div>
        </div>
      </div>


      <div className="trial-split flex-1 min-h-0 flex">
        {!scopeFullscreen && (
          <aside className="w-[348px] shrink-0 hairline-r flex flex-col min-h-0" style={{ background: 'var(--chrome)' }}>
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
                onClick={onUndo}
                disabled={!canUndo || state.running}
                className="h-[24px] px-2 studio-btn text-[11px] flex items-center gap-1"
                title="撤销上一步编排改动"
              >
                <Undo2 className="w-3 h-3" /> 撤销
              </button>
            </div>

              </div>
            {sideTab === 'templates' ? (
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
                  <div className="flex items-center flex-wrap gap-1.5">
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
                            抱闸稳压 → 双向寻峰 → 位置跟踪。<details><summary className="cursor-pointer">查看速度、相位和复用条件</summary>抱闸稳压 0.6 秒后双向寻峰。空行程按实测位移加速，接触后按局部刚度加载，再按实测加载与卸载曲线跟踪正弦扭矩。峰值、抱闸电压、有效限流或寻峰倍率改变时重新寻峰。只改周期不重寻。首周期后根据实测相位修正提前量，范围为 0 至周期的 10%，最多 160 ms。按次数执行无独立寻峰超时，制动力不足时可能持续寻找。执行速度字段为 6–80 rpm，过空程为 12–90 rpm。</details>
                          </div>
                          <div className="grid grid-cols-2 gap-2">
                            <Field label="抱死电压" unit="V">
                              <NumericInput step={0.5} min={0} max={10} value={selectedStep.stallLockV}
                                onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { stallLockV: v })}
                                className="w-full h-[28px] px-2 studio-input tabular" />
                            </Field>
                            <Field label="目标峰值扭矩" unit="N·m">
                              <NumericInput step={5} min={0.1} max={2000} value={selectedStep.sineStallPeakNm ?? 50}
                                onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { sineStallPeakNm: v })}
                                className="w-full h-[28px] px-2 studio-input tabular" />
                            </Field>
                          </div>
                          <div className="grid grid-cols-2 gap-2">
                            <Field label="相电流上限" unit="A">
                              <NumericInput step={1} min={0.2} max={409.5} value={selectedStep.stallMaxCurrentA}
                                onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { stallMaxCurrentA: v })}
                                className="w-full h-[28px] px-2 studio-input tabular" />
                            </Field>
                            <Field label="正弦周期" unit="s">
                              <NumericInput step={1} min={0.2} max={3600} value={selectedStep.sineStallPeriodS ?? 10}
                                onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { sineStallPeriodS: v })}
                                className="w-full h-[28px] px-2 studio-input tabular" />
                            </Field>
                          </div>
                          <div className="grid grid-cols-2 gap-2 items-end">
                            <Field label="寻峰速度倍率" unit="×">
                              <NumericInput step={0.1} min={0.5} max={4} value={Number(((selectedStep.sineStallRampAps ?? 1.5) / 1.5).toPrecision(6))}
                                onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { sineStallRampAps: v * 1.5 })}
                                className="w-full h-[28px] px-2 studio-input tabular" />
                            </Field>
                            <div className="h-[28px] flex items-center text-[11px] tabular" style={{ color: 'var(--muted)' }}>
                              ≈ {(toSeconds(selectedStep.durationVal, selectedStep.durationUnit) / (selectedStep.sineStallPeriodS ?? 10)).toFixed(1)} 个正弦循环
                            </div>
                          </div>
                        </div>
                      ) : selectedStep.mode === 'stall' ? (
                        <div className="space-y-2.5 pt-2 hairline-t">
                <Field label="堵转控制策略">
                  <select aria-label="堵转控制策略" className="studio-input w-full p-2" value={selectedStep.stallServo||'position'}
                    onChange={e=>setField({stallServo:e.target.value as 'current'|'position'})}>
                    <option value="position">板端位置跟踪</option><option value="current">轴端电流前馈 + 扭矩反馈</option>
                  </select>
                </Field>
                {selectedStep.stallServo==='current'?<>
                  <button type="button" className="studio-btn p-1" disabled={!bench?.transmission.effectiveKt}
                    onClick={()=>setField({servoKt:bench?.transmission.effectiveKt??undefined})}>从装夹填入 Kt</button>
                  <div className="grid grid-cols-2 gap-2">{(['servoKt','servoSlew','servoSlipRpm','servoTripNm'] as const).map((k,i)=>
                    <Field key={k} label={['轴端 Kt','电流斜率','滑移中止','过矩中止'][i]} unit={['N·m/A','A/s','rpm','N·m'][i]}>
                      <NumericInput step={.1} value={selectedStep[k]??0} onChange={n=>setField({[k]:n})} className="studio-input w-full p-1"/>
                    </Field>)}</div>
                  <p>触及滑移或过矩、反馈中断时停机。控制原理见 F1。</p>
                </>:<p>板端通过位置闭环跟踪目标扭矩。</p>}
                          <div className="grid grid-cols-2 gap-2">
                            <Field label="抱死电压" unit="V">
                              <NumericInput step={0.5} min={0} max={10} value={selectedStep.stallLockV}
                                onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { stallLockV: v })}
                                className="w-full h-[28px] px-2 studio-input tabular" />
                            </Field>
                            <Field label="相电流上限" unit="A">
                              <NumericInput step={0.2} min={0.1} max={selectedStep.stallServo==="current"?327.67:409.5} value={selectedStep.stallMaxCurrentA}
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
                                <NumericInput step={0.1} min={0} value={selectedStep.stallFreqHz}
                                  onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { stallFreqHz: v })}
                                  className="w-full h-[28px] px-2 studio-input tabular" />
                              </Field>
                              {selectedStep.stallShape === 'pulse' && (
                                <Field label="占空比" unit="0~1">
                                  <NumericInput step={0.1} min={0} max={1} value={selectedStep.stallDuty}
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
                    aria-label="电机模式" onChange={e=>setField(changeMotor(selectedStep,e.target.value as MotorMode))}
                                className="h-[28px] px-2 studio-input text-[12px]">
                                {Object.entries(MOTOR_MODE_LABELS).map(([k, v]) => <option key={k} value={k}>{v.label}</option>)}
                              </select>
                              <select value={selectedStep.motorShape}
                    aria-label="电机波形" onChange={(e) => mutateStep(selectedGroup.id, selectedStep.id, { motorShape: e.target.value as WaveShape })}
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
                                        <NumericInput step={0.1} min={0} value={selectedStep.motorFreqHz}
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
                            <MotorProtocolFields step={selectedStep} change={setField}/>
                          </div>

                          {/* Magnetic Powder Brake */}
                          <div className="space-y-2 pt-2 hairline-t">
                            <div className="flex items-center justify-between text-[11px] font-semibold" style={{ color: 'var(--ink-2)' }}>
                              <span className="flex items-center gap-1.5"><span className="w-1.5 h-1.5 rounded-full bg-sky-400" /> 磁粉制动器</span>
                            </div>
                            <Field label="加载方式">
                              <select value={selectedStep.brakeMode}
                      aria-label="制动模式" onChange={e=>setField(changeBrake(selectedStep,e.target.value as BrakeMode))}
                                className="w-full h-[28px] px-2 studio-input text-[12px]">
                                {Object.entries(BRAKE_MODE_LABELS).map(([k, v]) => (
                                  <option key={k} value={k}>{v}</option>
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
                                  <NumericInput step={0.1} min={0.001} max={2147483.647} value={selectedStep.brakeStart}
                                    onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { brakeStart: v })}
                                    className="w-full h-[28px] px-2 studio-input tabular" />
                                </Field>
                                <div className="space-y-2">
                                  <div className="grid grid-cols-3 gap-2">
                                    <Field label="寻压转速" unit="rpm">
                                      <NumericInput step={1} min={3} max={3276.7}
                                        value={selectedStep.lockSpeedRpm ?? LOCK_LOAD_DEFAULTS.lockSpeedRpm}
                                        fallbackOnBlur={LOCK_LOAD_DEFAULTS.lockSpeedRpm}
                                        onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { lockSpeedRpm: v })}
                                        className="min-w-0 w-full h-[28px] px-2 studio-input tabular" />
                                    </Field>
                                    <Field label="寻压限流" unit="A">
                                      <NumericInput step={0.1} min={0.1} max={6553.5}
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
                                  <Field label="寻压稳速容差 · 0 仅检查滑移" unit="%">
                        <NumericInput min={0} max={100} step={1} value={selectedStep.lockSpeedTolerancePct??0} onChange={lockSpeedTolerancePct=>setField({lockSpeedTolerancePct})} className="studio-input w-full p-1"/>
                      </Field>
                      <details><summary className="cursor-pointer">查看定载判据</summary>
                      <p className="text-[11px]" style={{color:'var(--muted)'}}>转速至少 3 rpm，扭矩误差 ≤max(0.03 N·m, 3%)。连续稳定 500 ms 后锁最近 150 ms 的平均电压。相邻同目标、转速、容差及限流可复用。全程跟踪请选择动态扭矩闭环。</p></details>
                                </div>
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
                                    <NumericInput step={0.1} min={0} max={selectedStep.brakeMode === 'direct_v' ? 10 : 2147483.647}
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
                                      <NumericInput step={0.1} min={0} value={selectedStep.brakeFreqHz}
                                        onChange={(v) => mutateStep(selectedGroup.id, selectedStep.id, { brakeFreqHz: v })}
                                        className="w-full h-[28px] px-2 studio-input tabular" />
                                    </Field>
                                    {selectedStep.brakeShape === 'pulse' && (
                                      <Field label="占空比" unit="0~1">
                                        <NumericInput step={0.1} min={0} max={1} value={selectedStep.brakeDuty}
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
                  onClick={() => { if(viewMode!=='compare')setViewMode('scope'); onStart(true, true); }}
                  disabled={state.running || state.calibrating || state.debugging}
                  className="h-[30px] studio-btn text-[11.5px] font-medium flex items-center justify-center gap-1"
                  title="离线演练勾选的组合与段"
                >
                  <Eye className="w-3 h-3" /> 演练
                </button>
                <button
                  onClick={() => { if(viewMode!=='compare')setViewMode('scope'); onStart(true, false); }}
                  disabled={!state.connected || state.running || state.calibrating || state.debugging}
                  className="h-[30px] rounded-md bg-emerald-600 hover:bg-emerald-500 text-white text-[11.5px] font-semibold flex items-center justify-center gap-1 disabled:opacity-35"
                  title="实机运行已勾选的组合与段"
                >
                  <Play className="w-3 h-3" /> 运行勾选
                </button>
                <button
                  onClick={() => { if(viewMode!=='compare')setViewMode('scope'); onStart(false, false); }}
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
                  {onInspectLimits && (
                    <button
                      type="button"
                      onClick={() => onInspectLimits(false)}
                      className="inline-flex items-center gap-1 hover:text-[var(--ink)]"
                      title="按当前板卡参数校验组合与段限值"
                    >
                      <Shield className="w-3 h-3" /> 检查限值
                    </button>
                  )}
                  <a href={`/api/export/csv?runId=${state.runId || ''}`} download className="inline-flex items-center gap-1 hover:text-[var(--ink)]"><Download className="w-3 h-3" /> CSV</a>
                  <a href={`/api/export/html?runId=${state.runId || ''}`} download className="inline-flex items-center gap-1 hover:text-[var(--ink)]"><FileText className="w-3 h-3" /> 报告</a>
                </div>
              </div>
            </div>
          </aside>
        )}

        {/* Right: Expansive Plan Preview or Zero-Jitter uPlot Oscilloscope */}
        <section className="flex-1 min-w-0 min-h-0 flex flex-col">
          {!scopeFullscreen&&<div className="mw-preview">
            <div className="mw-switch">{(['preview','scope','compare','report'] as const).map((v,i)=>
              <button key={v} aria-pressed={viewMode===v||viewMode==='auto'&&(showScope?'scope':'preview')===v}
                onClick={()=>setViewMode(v)}>{['计划预览','实时示波','三曲线对照','本次报告'][i]}</button>)}</div>
            {hint&&<>
              <div className="mw-summary"><span>01　{hint.prepare}</span><span>02　{hint.run}</span></div>
              {hint.notes.length>0&&<div className="mw-advice">{hint.notes.join(' · ')}
              {hint.match&&<button className="studio-btn px-2 ml-2" onClick={()=>setField({motorSpeedLimitRpm:hint.match})}>匹配 {hint.match} rpm</button>}</div>}
            </>}
          </div>}
          {limitReport && (
            <div className="mx-3 mt-2.5 mb-1 p-3 rounded-lg hairline text-xs space-y-1.5 overflow-auto max-h-[45%] shrink-0" style={{ background: 'var(--surface)' }}>
              <div className="flex items-center justify-between gap-2">
                <div className="flex items-center gap-2 font-medium">
                  <Shield className="w-3.5 h-3.5" style={{ color: limitReport.errors.length === 0 ? '#10b981' : '#ef4444' }} />
                  <span>{limitReport.errors.length === 0 ? '限值预检通过' : `限值预检发现 ${limitReport.errors.length} 项问题`}</span>
                </div>
                <div className="flex items-center gap-1.5">
                  {onInspectLimits && (
                    <>
                      <button type="button" onClick={() => onInspectLimits(true)} className="studio-btn px-2 py-0.5 text-[11px]">仅查勾选</button>
                      <button type="button" onClick={() => onInspectLimits(false)} className="studio-btn px-2 py-0.5 text-[11px]">查全部</button>
                    </>
                  )}
                  {onClearLimitReport && (
                    <button type="button" onClick={onClearLimitReport} className="studio-btn p-1" aria-label="关闭限值预检"><X className="w-3 h-3" /></button>
                  )}
                </div>
              </div>
              {limitReport.errors.map((e, i) => (
                <div key={i} className="px-2 py-1 rounded text-red-500" style={{ background: 'rgba(239,68,68,0.08)' }}>{e}</div>
              ))}
              {limitReport.details.length > 0 && (
                <div className="text-[11px] space-y-0.5" style={{ color: 'var(--muted)' }}>
                  {limitReport.details.map((d, i) => <div key={i}>{d}</div>)}
                </div>
              )}
            </div>
          )}
          {viewMode==='compare'?<TraceViewer state={state} samples={samples}/>:viewMode==='report'?
            <TraceViewer state={state} samples={samples} report/>:showScope ? (
            <UPlotOscilloscope
              samples={samples}
              dark={dark}
              fullscreen={scopeFullscreen}
              prefs={scopePrefs}
              onChangePrefs={onChangeScopePrefs}
              onToggleFullscreen={() => setScopeFullscreen((v) => !v)}
            />
          ) : (
            <DualPreviewChart
              groups={groups}
              globalPlan={globalPlan}
              selectedGroupId={selectedGroup?.id}
              dark={dark}
            />
          )}
        </section>
      </div>
    </div>
  );
};
