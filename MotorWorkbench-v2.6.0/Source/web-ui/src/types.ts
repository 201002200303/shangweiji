import type { Bench } from './components/Bench';

export interface Sample {
  gapBefore?: boolean;
  t: number;
  angle: number | null;
  speed: number | null;
  targetTorque: number;
  torque: number | null;
  phaseA: number | null;
  outCmdV: number | null;
  outMeasV: number | null;
  busV: number | null;
  busA: number | null;
  busW: number | null;
  ntcC: number | null;
  motorC: number | null;
  mosC: number | null;
  slopeCPerH?: number | null;
  motorCmd: number;
  controlTarget?:number|null;
  sentMode?:string|null;
  sentMotor?:number|null;
  sentBrakeV?:number|null;
  sentBrakeNm?:number|null;
  sentLimitA?:number|null;
  sentZeroCurrent?:boolean;
  angleOrigin?:number|null;
  lockedBrakeV?:number|null;
  stage: string;
  thermalPhase?: string | null;
  fitSinceS?: number | null;
  fault: string;
  stepIndex: number;
  round: number;
}

export interface CalPoint {
  valid?: boolean;
  dir: string;
  mv: number;
  v: number;
  torqueNm: number;
  torqueMnm: number;
  speedRpm: number;
  phaseA: number;
}

export interface FitSide {
  ktNmPerA: number;
  idleA: number;
  r2: number;
  points: number;
  maxNm: number;
}

export interface CalibrationFit {
  ktNmPerA: number | null;
  forward: FitSide | null;
  reverse: FitSide | null;
  virtual: boolean;
  reason: string;
  conditions?: string;
}

export interface StopConditions {
  slipRpm?: number;
  slipDeg?: number;
  tripNm?: number;
  stopCurrentRatio?: number;
}

export interface SampleWindow extends StopConditions {
  settleMs?: number;
  sampleMs?: number;
  minSamples?: number;
}

interface BrakeWindow extends SampleWindow {
  maxGapMs?: number;
  speedTolerancePct?: number;
}

export interface ScanOptions extends BrakeWindow {
  pointTimeoutMs?: number;
  overshootPct?: number;
}

export interface VerificationOptions extends BrakeWindow {
  toleranceNm?: number;
  tolerancePct?: number;
  timeoutS?: number;
}

export interface Out1Options {
  out1StableMs?: number;
  out1ToleranceMv?: number;
  out1TimeoutS?: number;
  out1MaxAgeMs?: number;
}

export interface LockOptions {
  lockTimeoutS?: number;
  lockSpeedTolerancePct?: number;
  lockStableMs?: number;
  lockAverageMs?: number;
  lockMaxGapMs?: number;
  lockMinRpm?: number;
  lockMinimumS?: number;
  lockToleranceNm?: number;
  lockTolerancePct?: number;
}

export interface CalibrationBoard extends Pick<AppState,'connectionId'|'bootId'> {
  dynSign: number;
  dynDecimals: number;
  speedRpm: number;
  currentA: number;
}
export interface ScanRequest extends CalibrationBoard, ScanOptions {
  maxTorqueNm: number;
  maxMv: number;
  stepMv: number;
  bidirectional: boolean;
}
export interface VerifyRequest extends CalibrationBoard, VerificationOptions {
  targetNm: number;
  threeLoads: boolean;
  lowNm: number;
  middleNm: number;
}
export interface AxisRequest extends SampleWindow, Out1Options, Pick<AppState,'connectionId'|'bootId'> {
  identify: 'motor'|'dynamic';
  fixtureKey: string;
  maxA: number;
  volts: number;
  slew: number;
}

export interface CalVerifyResult {
  timeoutS?:number;
  status?:string;
  levels?:{targetNm:number;settledS?:number;samples:number;Status:string;avgErrorNm:number}[];
  dynSign: number;
  dynDecimals: number;
  dynZeroMilliNm: number;
  speedRpm: number;
  currentA: number;
  connectionId: number;
  passed: boolean;
  targetNm: number;
  avgMeasuredNm: number;
  avgErrorNm: number;
  maxErrorNm: number;
  samples: number;
  bootId?: number;
  feedforwardKey?: string;
  verifiedAt?: string;
}

export interface StopOutcome {
  stopResult: 'NotStarted' | 'Confirmed' | 'Unconfirmed';
  stopConfirmed: boolean;
  stopMessage: string;
}

export interface AgentGrant {
  maxTorqueNm?: number;
  maxCurrentA?: number;
  maxVoltageV?: number;
  ttlMinutes?: number;
}

export interface AppState extends StopOutcome {
  version: string;
  url: string;
  connected: boolean;
  bootId: number | null;
  connectionId: number | null;
  transport: string;
  port: string;
  ports: string[];
  channels?:Record<string,Reading>;
  auxEncoder?:{port:string;mode:number;connected:boolean;reading:Reading;relativeDeg:number|null;badFrames:number;gaps:number;lastError:string};
  firmware: string;
  modeMask: number;
  periodMs: number;
  supportsStall: boolean;
  activePreset: string;
  running: boolean;
  previewMode: boolean;
  calibrating: boolean;
  debugging: boolean;
  debugSpeedRpm: number;
  debugCurrentA: number;
  debugDacMv: number;
  status: string;
  lastError: string;
  motionBlock?: string;
  archivePath?: string;
  envelope?: {maxTorqueNm:number|null;maxCurrentA:number|null;maxVoltageV:number|null;expiresUtc:string|null}|null;
  analysisStatus?: string;
  hasReport?: boolean;
  runId?: string;
  completedTrialId?: string;
  latest: Sample | null;
  runElapsedS: number;
  runTotalS: number;
  runStepIndex: number;
  runRound: number;
  globalRound?: number;
  groupRound?: number;
  runGroupName?: string;
  runStepName?: string;
  lockStage: 'CalibratingLoad' | 'Executing' | null;
  lockedBrakeV: number | null;
  lockedTargetNm: number | null;
  lockElapsedS: number;
  lockTimeoutS: number | null;
  historyCount: number;
  calMessage: string;
  calProgress: number;
  scannedAt?:string; scanId?:string; calStopReason?:string; scanCurve?:FeedforwardPt[]; calPoints: CalPoint[];
  calVerify: CalVerifyResult | null;
  calFit?: CalibrationFit | null;
}

export interface FeedforwardPt {
  torqueMnm: number;
  mv: number;
}

export type CurveSource = 'local' | 'board' | 'scan' | 'library' | 'empty';

export interface BenchPreset {
  context?: Bench['context'] | null;
  dynSign?: number;
  speedRpm?: number;
  maxMv?: number;
  stepMv?: number;
  bidirectional?: boolean;
  verifyTargetNm?: number;
  calFit?: CalibrationFit | null;
  calibratedAt?:string; calibrationSource?:string;
  name: string;
  note: string;
  dynDecimals: number;
  maxTorqueNm: number;
  maxCurrentA: number;
  dacLimitMv: number;
  kpX100: number;
  kiX100: number;
  kdX100: number;
  updatedAt: string;
  feedforward: FeedforwardPt[];
}

export interface BoardParams {
  digest: string;
  undo?: BoardParams | null;
  dynBaud: number;
  dynStopBits: number;
  dynPollMs: number;
  canId: number;
  canReplyType: number;
  type1SpeedRangeMradS: number;
  type1PhaseRangeMilliA: number;
  dacSlewMvPerS: number;
  dacBiasMv: number;
  motorMaxAgeMs: number;
  torqueMaxAgeMs: number;
  loadedFromFlash: boolean;
  k2StopPressed: boolean;
  dynAddress: number;
  dynDecimals: number;
  dynSign: number;
  dynZeroMilliNm: number;
  motorLimitMa: number;
  dacRangeMv: number;
  dacLimitMv: number;
  dacMismatchMv: number;
  kpX100: number;
  kiX100: number;
  kdX100: number;
  protectMask: number;
  tripNm: number;
  motorTripC: number;
  ntcTripC: number;
  busMinV: number;
  busMaxV: number;
  busMaxA: number;
  feedforward: FeedforwardPt[];
}

export interface BoardIdentity {
  bootId: number;
  connectionId: number;
}

export type SafetyParamsPatch = Partial<Pick<
  BoardParams, 'dynSign' | 'protectMask' | 'tripNm' | 'motorLimitMa' | 'dacLimitMv' | 'dacMismatchMv' | 'ntcTripC'
>>;

export interface PreviewGroupSummary {
  id: string;
  name: string;
  oneCycleS: number;
  previewCycleS: number;
  plannedS: number;
  repeatPolicy: RepeatPolicy;
  repeatCount: number;
  truncated: boolean;
}

export interface TrialPlanPreview {
  time: number[];
  motor: (number | null)[];
  brakeNm: (number | null)[];
  brakeV: (number | null)[];
  totalS: number;
  cycleTotalS: number;
  activeStepCount: number;
  hasInfinite: boolean;
  hasAutoLoad: boolean;
  focusGroupName?: string;
  groupSummaries?: PreviewGroupSummary[];
}

export interface GlobalPlanConfig {
  repeatPolicy: RepeatPolicy;
  repeatCount: number;
  repeatDurationVal: number;
  repeatDurationUnit: TimeUnit;
}

export function defaultGlobalPlan(): GlobalPlanConfig {
  return { repeatPolicy: 'once', repeatCount: 2, repeatDurationVal: 5, repeatDurationUnit: 'min' };
}

export type TimeUnit = 'ms' | 's' | 'min' | 'h';
export type RepeatPolicy = 'once' | 'count' | 'duration' | 'infinite';
export type WaveShape = 'const' | 'ramp' | 'quarter_sine' | 'sine' | 'triangle' | 'pulse';
export type MotorMode = 'speed' | 'position' | 'current' | 'mit' | 'torque' | 'rest';
export type BrakeMode = 'off' | 'lock_nm' | 'closed_nm' | 'direct_v';

export const LOCK_LOAD_DEFAULTS = { lockSpeedRpm: 20, lockCurrentA: 1.5 };

export const TIME_UNIT_LABELS: Record<TimeUnit, string> = {
  ms: '毫秒',
  s: '秒',
  min: '分钟',
  h: '小时'
};

export const REPEAT_POLICY_LABELS: Record<RepeatPolicy, string> = {
  once: '运行一次',
  count: '重复指定次数',
  duration: '循环指定时长',
  infinite: '无限循环'
};

export function toSeconds(value: number, unit: TimeUnit): number {
  const v = Number.isFinite(value) && value > 0 ? value : 1;
  switch (unit) {
    case 'ms': return Math.max(0.01, v / 1000);
    case 'min': return v * 60;
    case 'h': return v * 3600;
    default: return Math.max(0.01, v);
  }
}

export function formatDuration(value: number, unit: TimeUnit): string {
  return `${value} ${TIME_UNIT_LABELS[unit]}`;
}

export interface TrialStep extends StopConditions, LockOptions, Out1Options {
  id: string;
  name: string;
  enabled: boolean;
  mode: 'dual' | 'stall' | 'sine_stall'; // dual = 转动带载, stall = 堵转, sine_stall = 正弦堵转
  durationVal: number;
  durationUnit: TimeUnit;
  motorSlots?:Partial<Record<MotorMode,Partial<TrialStep>>>;
  brakeSlots?:Partial<Record<BrakeMode,Partial<TrialStep>>>;
  stallSlots?:Partial<Record<'stall'|'sine_stall',Partial<TrialStep>>>;
  stallServo?: 'auto'|'position'|'current';
  sensitivity?: 'smooth'|'balanced'|'fast';
  frictionA?: number;
  servoResolutionNm?: number;
  preLockS?: number;
  holdConfirmS?: number;
  stallOut1?: Out1Options;
  waitForOut1?: boolean;
  servoKt?:number;
  servoSlew?:number;

  // 电机控制
  motorMode: MotorMode;
  motorShape: WaveShape;
  motorStart: number;
  motorEnd: number;
  motorAmp: number;
  motorFreqHz: number;
  motorDuty: number;
  motorCurrentA: number;
  motorSpeedLimitRpm: number;
  mitKp: number;
  mitKd: number;
  // 磁粉制动器
  brakeMode: BrakeMode;
  brakeShape: WaveShape;
  brakeStart: number;
  brakeEnd: number;
  brakeAmp: number;
  brakeFreqHz: number;
  brakeDuty: number;
  lockSpeedRpm?: number;
  lockCurrentA?: number;
  // 堵转
  stallLockV: number;
  stallMaxCurrentA: number;
  stallShape: WaveShape;
  stallStartNm: number;
  stallEndNm: number;
  stallAmpNm: number;
  stallFreqHz: number;
  stallDuty: number;
  // 正弦堵转
  sineStallPeakNm?: number;
  sineStallPeriodS?: number;
  sineStallRampAps?: number;
}

export interface TrialGroup {
  id: string;
  name: string;
  enabled: boolean;
  collapsed: boolean;
  repeatPolicy: RepeatPolicy;
  repeatCount: number;
  repeatDurationVal: number;
  repeatDurationUnit: TimeUnit;
  steps: TrialStep[];
}

export interface ChannelMeta {
  key: keyof Sample;
  label: string;
  unit: string;
  color: string;
  pane: 0 | 1 | 2;
  dashed?: boolean;
  defaultOn: boolean;
}

export const CHANNELS: ChannelMeta[] = [
  { key: 'targetTorque', label: '目标扭矩', unit: 'N·m', color: '#38bdf8', pane: 0, dashed: true, defaultOn: true },
  { key: 'torque', label: 'DYN-200 实测', unit: 'N·m', color: '#f97316', pane: 0, defaultOn: true },
  { key: 'speed', label: '电机转速', unit: 'rpm', color: '#34d399', pane: 1, defaultOn: true },
  { key: 'phaseA', label: '相电流', unit: 'A', color: '#c084fc', pane: 1, defaultOn: true },
  { key: 'angle', label: '累计角度', unit: '°', color: '#eab308', pane: 1, defaultOn: false },
  { key: 'motorCmd', label: '主控给定', unit: '', color: '#06b6d4', pane: 1, dashed: true, defaultOn: false },
  { key: 'outCmdV', label: 'OUT1 指令', unit: 'V', color: '#60a5fa', pane: 2, dashed: true, defaultOn: true },
  { key: 'outMeasV', label: 'OUT1 回采', unit: 'V', color: '#fb7185', pane: 2, defaultOn: true },
  { key: 'busV', label: '母线电压', unit: 'V', color: '#2dd4bf', pane: 2, defaultOn: false },
  { key: 'busA', label: '母线电流', unit: 'A', color: '#facc15', pane: 2, defaultOn: false },
  { key: 'busW', label: '母线功率', unit: 'W', color: '#fb923c', pane: 2, defaultOn: false },
  { key: 'motorC', label: '线圈温度', unit: '°C', color: '#ec4899', pane: 2, defaultOn: false },
  { key: 'mosC', label: '驱动 MOS', unit: '°C', color: '#f59e0b', pane: 2, defaultOn: true },
  { key: 'ntcC', label: '板载 NTC', unit: '°C', color: '#f43f5e', pane: 2, defaultOn: false }
];

function uid() { return Math.random().toString(36).slice(2, 9); }

export function makeStep(partial?: Partial<TrialStep>): TrialStep {
  return {
    name: '新波形段',
    enabled: true,
    mode: 'dual',
    durationVal: 3,
    durationUnit: 's',
    motorMode: 'speed',
    motorShape: 'const',
    motorStart: 20,
    motorEnd: 20,
    motorAmp: 5,
    motorFreqHz: 0.5,
    motorDuty: 0.5,
    motorCurrentA: 1.0,
    motorSpeedLimitRpm: 60,
    mitKp: 10,
    mitKd: 0.5,
    brakeMode: 'closed_nm',
    brakeShape: 'ramp',
    brakeStart: 1.0,
    brakeEnd: 2.5,
    brakeAmp: 0.5,
    brakeFreqHz: 0.5,
    brakeDuty: 0.5,
    ...LOCK_LOAD_DEFAULTS,
    stallServo: 'auto',
    sensitivity: 'balanced',
    stallLockV: 6.0,
    stallMaxCurrentA: 1.0,
    stallShape: 'ramp',
    stallStartNm: 0.0,
    stallEndNm: 2.0,
    stallAmpNm: 0.5,
    stallFreqHz: 0.5,
    stallDuty: 0.5,
    sineStallPeakNm: 50.0,
    sineStallPeriodS: 10.0,
    sineStallRampAps: 1.0,
    ...partial,
    id: partial?.id || uid()
  };
}

export function makeGroup(partial?: Partial<TrialGroup>): TrialGroup {
  return {
    name: '新组合',
    enabled: true,
    collapsed: false,
    repeatPolicy: 'once',
    repeatCount: 3,
    repeatDurationVal: 1,
    repeatDurationUnit: 'min',
    steps: [makeStep()],
    ...partial,
    id: partial?.id || uid()
  };
}

export const TRIAL_TEMPLATES: { name: string; desc: string; groups: () => TrialGroup[] }[] = [
  {
    name: '正弦堵转 50 N·m × 10 循环 (周期 10s)',
    desc: '10 V 抱闸，目标峰值 50 N·m，共 10 个正弦周期',
    groups: () => [
      makeGroup({
        name: '正弦堵转试验',
        repeatPolicy: 'once',
        steps: [
          makeStep({
            name: '正弦堵转 50 N·m',
            mode: 'sine_stall',
            durationVal: 100,
            durationUnit: 's',
            stallLockV: 10.0,
            stallMaxCurrentA: 15.0,
            sineStallPeakNm: 50.0,
            sineStallPeriodS: 10.0,
            sineStallRampAps: 1.0
          })
        ]
      })
    ]
  },
  {
    name: '堵转斜坡验证 (0→2→1 N·m)',
    desc: '抱死制动器 6 V，斜坡升降与恒矩保持',
    groups: () => [
      makeGroup({
        name: '堵转组合',
        repeatPolicy: 'once',
        steps: [
          makeStep({ name: '斜坡升矩', mode: 'stall', durationVal: 3, durationUnit: 's', stallLockV: 6.0, stallMaxCurrentA: 1.0, stallShape: 'ramp', stallStartNm: 0.0, stallEndNm: 2.0 }),
          makeStep({ name: '斜坡降矩', mode: 'stall', durationVal: 3, durationUnit: 's', stallLockV: 6.0, stallMaxCurrentA: 1.0, stallShape: 'ramp', stallStartNm: 2.0, stallEndNm: 1.0 }),
          makeStep({ name: '恒矩保持', mode: 'stall', durationVal: 3, durationUnit: 's', stallLockV: 6.0, stallMaxCurrentA: 1.0, stallShape: 'const', stallStartNm: 1.0, stallEndNm: 1.0 })
        ]
      })
    ]
  },
  {
    name: '转动带载 + 多组合耐久循环',
    desc: '准备组合（运行一次）+ 耐久加载组合（重复 5 次）',
    groups: () => [
      makeGroup({
        name: '准备组合',
        repeatPolicy: 'once',
        steps: [
          makeStep({ name: '起转建载', durationVal: 2, durationUnit: 's', motorMode: 'speed', motorShape: 'const', motorStart: 20, brakeMode: 'closed_nm', brakeShape: 'quarter_sine', brakeStart: 0.5, brakeEnd: 1.0 })
        ]
      }),
      makeGroup({
        name: '耐久循环组合',
        repeatPolicy: 'count',
        repeatCount: 3,
        steps: [
          makeStep({ name: '斜坡升载', durationVal: 3, durationUnit: 's', motorMode: 'speed', motorShape: 'const', motorStart: 20, brakeMode: 'closed_nm', brakeShape: 'ramp', brakeStart: 1.0, brakeEnd: 2.5 }),
          makeStep({ name: '稳态保持', durationVal: 2, durationUnit: 's', motorMode: 'speed', motorShape: 'const', motorStart: 20, brakeMode: 'closed_nm', brakeShape: 'const', brakeStart: 2.5, brakeEnd: 2.5 })
        ]
      })
    ]
  },
  {
    name: '自动定载 1.5 N·m + 正弦电流正反转',
    desc: '恒速寻压至 1.5 N·m 后锁定 OUT1，以 0.5 Hz ±2.0 A 正弦电流执行',
    groups: () => [
      makeGroup({
        name: '正反转组合',
        repeatPolicy: 'duration',
        repeatDurationVal: 10,
        repeatDurationUnit: 's',
        steps: [
          makeStep({ name: '正弦电流', durationVal: 6, durationUnit: 's', motorMode: 'current', motorShape: 'sine', motorStart: 0, motorAmp: 2.0, motorFreqHz: 0.5, brakeMode: 'lock_nm', brakeShape: 'const', brakeStart: 1.5, brakeEnd: 1.5 })
        ]
      })
    ]
  },
  {
    name: '三档阶梯精度验收 (0.5→1.5→2.5)',
    desc: '转动带载三档恒值阶梯，检验归一化闭环稳态误差',
    groups: () => [
      makeGroup({
        name: '阶梯验收',
        repeatPolicy: 'once',
        steps: [
          makeStep({ name: '0.5 N·m 档', durationVal: 2.5, durationUnit: 's', brakeMode: 'closed_nm', brakeShape: 'const', brakeStart: 0.5, brakeEnd: 0.5 }),
          makeStep({ name: '1.5 N·m 档', durationVal: 2.5, durationUnit: 's', brakeMode: 'closed_nm', brakeShape: 'const', brakeStart: 1.5, brakeEnd: 1.5 }),
          makeStep({ name: '2.5 N·m 档', durationVal: 2.5, durationUnit: 's', brakeMode: 'closed_nm', brakeShape: 'const', brakeStart: 2.5, brakeEnd: 2.5 })
        ]
      })
    ]
  }
];

// Import older composer drafts once, so clearing a renamed limit cannot revive its old alias.
export function restoreStep(saved:TrialStep & {servoSlipRpm?:number;servoTripNm?:number}):TrialStep {
  const {servoSlipRpm,servoTripNm,...step}=saved;
  return {...step,stallServo:step.stallServo??'auto',sensitivity:step.sensitivity??'balanced',
    slipRpm:step.slipRpm??(step.mode==='stall'?servoSlipRpm:undefined),
    tripNm:step.tripNm??(step.mode==='stall'?servoTripNm:undefined)};
}

function wireStep(step:TrialStep) {
  const {motorSlots,brakeSlots,stallSlots,stallOut1,waitForOut1,
    out1StableMs,out1ToleranceMv,out1TimeoutS,out1MaxAgeMs,
    lockStableMs,lockAverageMs,lockMaxGapMs,lockMinimumS,lockMinRpm,
    lockToleranceNm,lockTolerancePct,lockSpeedTolerancePct,lockTimeoutS,
    stallServo,sensitivity,servoKt,servoSlew,frictionA,servoResolutionNm,
    slipRpm,slipDeg,tripNm,stopCurrentRatio,preLockS,holdConfirmS,...settings}=step;
  if (step.mode !== 'dual') {
    // Current stall uses lockStableMs as an alias. Keep the two windows independent.
    const current=stallServo!=='position';
    const sinePosition=step.mode==='sine_stall' && stallServo!=='current';
    return {...settings,stallOptionsMode:step.mode,stallServo,slipRpm,slipDeg,tripNm,stopCurrentRatio,
      ...(current ? {sensitivity,servoKt,servoSlew,frictionA,...stallOut1} : {}),
      ...(stallServo==='auto' ? {servoResolutionNm} : {}),
      ...(sinePosition ? {preLockS,holdConfirmS} : {})};
  }
  if (step.motorMode==='rest')return settings;
  const out1={out1StableMs,out1ToleranceMv,out1TimeoutS,out1MaxAgeMs};
  if (step.brakeMode==='lock_nm')return {...settings,...out1,waitForOut1:!!waitForOut1,
    lockStableMs,lockAverageMs,lockMaxGapMs,lockMinimumS,lockMinRpm,
    lockToleranceNm,lockTolerancePct,lockSpeedTolerancePct,lockTimeoutS};
  if (step.brakeMode==='direct_v' && step.brakeShape==='const')
    return {...settings,waitForOut1:!!waitForOut1,...(waitForOut1?out1:{})};
  return settings;
}
export function serializeGroupsForRun(groups: TrialGroup[], onlyChecked: boolean) {
  return groups
    .filter((g) => !onlyChecked || g.enabled)
    .map((g) => ({
      id: g.id,
      name: g.name,
      enabled: true,
      repeatPolicy: g.repeatPolicy,
      repeatCount: g.repeatCount,
      repeatDurationS: toSeconds(g.repeatDurationVal, g.repeatDurationUnit),
      steps: g.steps
        .filter((s) => !onlyChecked || s.enabled)
        .map((s) => ({
        ...wireStep(s),
          enabled: true,
          durationS: toSeconds(s.durationVal, s.durationUnit)
        }))
    }))
    .filter((g) => g.steps.length > 0);
}

export function serializePlanPayload(
  groups: TrialGroup[],
  globalPlan: GlobalPlanConfig,
  onlyChecked: boolean,
  focusGroupId?: string
) {
  return {
    groups: serializeGroupsForRun(groups, onlyChecked),
    globalRepeatPolicy: globalPlan.repeatPolicy,
    globalRepeatCount: globalPlan.repeatCount,
    globalRepeatDurationS: toSeconds(globalPlan.repeatDurationVal, globalPlan.repeatDurationUnit),
    ...(focusGroupId ? { focusGroupId } : {})
  };
}

export type Reading={value:number|null;updateHz:number;ageMs:number|null};
