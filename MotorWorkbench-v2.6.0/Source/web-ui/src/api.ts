import {
  AgentGrant, AppState, AxisRequest, CalVerifyResult, ScanRequest, VerifyRequest, BenchPreset, CurveSource, BoardIdentity, BoardParams, GlobalPlanConfig, SafetyParamsPatch, Sample,
  serializePlanPayload, StopOutcome, TrialGroup, TrialPlanPreview
} from './types';

export async function req<T>(url: string, init?: RequestInit): Promise<T> {
  const res = await fetch(url, {
    ...init,
    headers: { 'Content-Type': 'application/json', ...(init?.headers || {}) }
  });
  const data = await res.json();
  if (!res.ok || data?.ok === false) {
    throw new Error(data?.error || `HTTP ${res.status}`);
  }
  return data as T;
}

export const api = {
  limits: (groups: TrialGroup[], globalPlan: GlobalPlanConfig, onlyChecked: boolean) =>
    req<{connectionId:number; review:{allowed:boolean; errors:string[]; details:string[]}}>('/api/plan/limits', {
      method:'POST', body:JSON.stringify(serializePlanPayload(groups, globalPlan, onlyChecked))
    }),
  grant: (settings:(AgentGrant & Pick<AppState,'connectionId'|'bootId'>)|{revoke:true}) =>
    req<{ok:boolean;envelope:AppState['envelope']}>('/api/experiments/grant',{method:'POST',body:JSON.stringify(settings)}),
  getState: () => req<AppState>('/api/state'),
  getPrefs: () => req<{ ok: boolean; prefs: Record<string, any> }>('/api/prefs'),
  setPrefs: (prefs: Record<string, any>) =>
    req<{ ok: boolean; prefs: Record<string, any> }>('/api/prefs', { method: 'POST', body: JSON.stringify(prefs) }),
  getHistory: () => req<{ ok: boolean; samples: Sample[] }>('/api/history'),
  getPorts: () => req<{ ports: string[] }>('/api/ports'),
  connect: (transport: string, port: string) =>
    req<AppState>('/api/connect', { method: 'POST', body: JSON.stringify({ transport, port }) }),
  disconnect: () => req<AppState>('/api/disconnect', { method: 'POST', body: '{}' }),
  estop: () => req<AppState>('/api/estop', { method: 'POST', body: '{}' }),
  clearFault: () => req<AppState>('/api/clear-fault', { method: 'POST', body: '{}' }),
  zeroTorque: () => req<{ ok: boolean; dynZeroMilliNm: number; dynDecimals: number; state: AppState }>('/api/zero-torque', { method: 'POST', body: '{}' }),
  phaseRange: () => req<{ ok: boolean; minA: number; maxA: number; ageMs: number }>('/api/phase-range', { method: 'POST', body: '{}' }),
  getParams: (signal?: AbortSignal) =>
    req<BoardIdentity & { ok: boolean; params: BoardParams }>('/api/params', { signal }),
  commitSettings: (board: BoardIdentity, expectedDigest: string, changes: SafetyParamsPatch & Partial<Pick<BoardParams,'feedforward'|'dynDecimals'>>,
      operation: 'apply' | 'restore' | 'defaults') =>
    req<BoardIdentity & { ok: boolean; params: BoardParams }>('/api/params', {
      method: 'POST', body: JSON.stringify({ ...(operation==='apply'?changes:{}), ...board, expectedDigest,
        ...(operation==='restore'?{restore:true}:{}), ...(operation==='defaults'?{saveDefaults:true}:{}), persist:operation==='defaults' })
    }),
  setDebug: (
    active: boolean,
    speedRpm = 0,
    currentA = 1.0,
    dacV = 0,
    opts?: { mode?: 'speed' | 'current' | 'position'; holdMode?: boolean; heartbeat?: boolean; pressId?: number; bootId?: number; connectionId?: number; positionDeltaDeg?: number }
  ) =>
    req<AppState>('/api/debug', {
      method: 'POST',
      body: JSON.stringify({ active, speedRpm, currentA, dacV, ...(opts || {}) })
    }),
  getPresets: () => req<{ presets: BenchPreset[]; activePreset: string }>('/api/presets'),
  savePreset: (preset: Partial<BenchPreset & BoardIdentity> & { source: CurveSource; scanId?: string; sourceName?: string }) =>
    req<{ ok: boolean; presets: BenchPreset[]; activePreset: string }>('/api/presets', { method: 'POST', body: JSON.stringify(preset) }),
  applyPreset: (name: string) =>
    req<{ ok: boolean; activePreset: string; preset: BenchPreset }>('/api/presets/apply', { method: 'POST', body: JSON.stringify({ name }) }),
  deletePreset: (name: string) =>
    req<{ ok: boolean; presets: BenchPreset[]; activePreset: string }>('/api/presets', { method: 'DELETE', body:JSON.stringify({ name }) }),
  startCalibration: (cfg: ScanRequest) =>
    req<{ ok: boolean }>('/api/calibrate/start', { method: 'POST', body: JSON.stringify(cfg) }),
  stopCalibration: () => req<StopOutcome & { ok: boolean }>('/api/calibrate/stop', { method: 'POST', body: '{}' }),
  verifyCalibration: (cfg: VerifyRequest) =>
    req<{ ok: boolean; verify: CalVerifyResult }>('/api/calibrate/verify', { method: 'POST', body: JSON.stringify(cfg) }),
  identifyAxis: (cfg: AxisRequest) =>
    req('/api/calibrate/verify', { method: 'POST', body: JSON.stringify(cfg) }),
  previewTrialGroups: (groups: TrialGroup[], globalPlan: GlobalPlanConfig, focusGroupId: string | undefined, signal: AbortSignal) =>
    req<TrialPlanPreview>('/api/plan/preview', {
      method: 'POST', body: JSON.stringify(serializePlanPayload(groups, globalPlan, true, focusGroupId)), signal
    }),
  startRunGroups: (groups: TrialGroup[], globalPlan: GlobalPlanConfig, onlyChecked: boolean, previewOnly: boolean,board:Pick<AppState,'connectionId'|'bootId'>|null,fixtureKey?:string) =>
    req<{ ok: boolean; totalS: number }>('/api/run/start', {
      method: 'POST',
      body: JSON.stringify({ ...serializePlanPayload(groups, globalPlan, onlyChecked), previewOnly,...board,fixtureKey:fixtureKey||undefined })
    }),
  stopRun: () => req<StopOutcome & { ok: boolean }>('/api/run/stop', { method: 'POST', body: '{}' }),
  getArchiveConfig: () => req<{ rootDir: string; defaultRoot: string; lastExportDir: string }>('/api/archive/config'),
  setArchiveConfig: (opts: { rootDir?: string; browse?: boolean; reset?: boolean }) =>
    req<{ ok: boolean; cancelled?: boolean; rootDir: string; defaultRoot: string; lastExportDir: string }>('/api/archive/config', {
      method: 'POST', body: JSON.stringify(opts)
    }),
  openArchiveFolder: (path?: string) =>
    req<{ ok: boolean; path: string }>('/api/archive/open', { method: 'POST', body: JSON.stringify({ path: path || '' }) }),
  saveArchiveAs: (path: string) =>
    req<{ ok: boolean; cancelled?: boolean; savedPath?: string }>('/api/archive/save-as', { method: 'POST', body: JSON.stringify({ path }) }),
  renameArchiveFolder: (path: string, name: string) =>
    req<{ ok: boolean; path: string }>('/api/archive/rename', { method: 'POST', body: JSON.stringify({ path, name }) }),
  discardArchiveFolder: (path: string) =>
    req<{ ok: boolean }>('/api/archive/discard', { method: 'POST', body: JSON.stringify({ path }) })
};

export function subscribeStream(
  onState: (s: AppState) => void,
  onSamples: (batch: Sample[]) => void,
  onBreak: () => void
): () => void {
  const es = new EventSource('/api/stream');
  es.addEventListener('error', onBreak);
  es.addEventListener('state', (ev) => {
    try { onState(JSON.parse((ev as MessageEvent).data)); } catch { }
  });
  es.addEventListener('samples', (ev) => {
    try { onSamples(JSON.parse((ev as MessageEvent).data)); } catch { }
  });
  return () => es.close();
}
