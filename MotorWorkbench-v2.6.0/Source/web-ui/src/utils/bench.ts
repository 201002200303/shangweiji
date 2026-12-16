import type { Bench } from '../components/Bench';
import type { AppState, BenchPreset, BoardParams, CurveSource, FeedforwardPt } from '../types';

export function ffKey(ff?: FeedforwardPt[] | null) {
  return ff?.map(p => p.mv + ':' + p.torqueMnm).join(';') ?? '';
}

// Never substitute another curve for a deliberately selected empty source.
export function selectedCurve(source: CurveSource, state: AppState, params: BoardParams | null, local?: BenchPreset) {
  switch (source) {
    case 'scan': return state.scanCurve;
    case 'board': return params?.feedforward;
    case 'local': return local?.feedforward;
    case 'empty': return [];
  }
}

export function currentCheck(state: AppState, params: BoardParams | null, draft: FeedforwardPt[] | undefined,
  targetNm: number, currentA: number, speedRpm: number) {
  const result = state.calVerify;
  return Boolean(result && state.connected && params && draft &&
    result.bootId === state.bootId && result.connectionId === state.connectionId &&
    result.dynDecimals === params.dynDecimals && result.dynSign === params.dynSign &&
    result.dynZeroMilliNm === params.dynZeroMilliNm &&
    result.targetNm === targetNm && result.currentA === currentA && result.speedRpm === speedRpm &&
    result.feedforwardKey === ffKey(params.feedforward) && result.feedforwardKey === ffKey(draft));
}

// Build a RAM proposal. Persistence is a separate device operation.
export function presetPatch(preset: BenchPreset) {
  return {
    feedforward: preset.feedforward,
    motorLimitMa: Math.round(preset.maxCurrentA * 1000),
    dacLimitMv: preset.dacLimitMv
  };
}

export function flashError(error: unknown) {
  const msg = error instanceof Error ? error.message : String(error);
  if (/板卡拒绝|未写入|请读取当前板卡|板卡连接已变化/.test(msg)) return '本次写入未执行或被拒绝 · ' + msg;
  return '写入结果未确认，请重新读回核对 · ' + msg;
}

export function describeCurve(ff?: FeedforwardPt[] | null) {
  return ff?.length ? ff.length + ' 点 · ' + (ff[ff.length - 1].torqueMnm / 1000) + ' N·m' : '空表';
}

export function freshName(presets: BenchPreset[], base: string) {
  for (let i = 1; ; i++) {
    const candidate = base + ' ' + i;
    if (!presets.some(p => p.name.toLowerCase() === candidate.toLowerCase())) return candidate;
  }
}

// Both values are referred to the sensor shaft. A series gearbox must be counted once.
export function thermalSuggestions(bench: Bench, rotary: boolean) {
  const ref=bench.transmission.mode==='series_gearbox'?bench.transmission.dut:bench.jointModule;
  const factor=bench.transmission.outputFactor;
  const rotation=ref?.catalog?.rotationNm;
  const rated = bench.suggested.rated;
  const torque = rotary && rotation!=null ? (factor ? rotation/factor : null) : typeof rated==='number'?rated:null;
  const kt = bench.transmission.effectiveKt;
  const current = bench.jointModule.ratedCurrentA ?? (torque && kt ? torque / kt : null);
  return rotary
    ? {loadTorqueNm:torque, startTorqueNm:torque, maxTorqueNm:torque, rotaryCurrentLimitA:current}
    : {currentA:current, startCurrentA:current, maxCurrentA:current};
}
