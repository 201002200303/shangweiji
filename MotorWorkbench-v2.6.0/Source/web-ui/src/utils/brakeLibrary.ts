import type {FeedforwardPt} from '../types';
import {workspace} from './workspace';

export interface BrakeProfile {
  id: string;
  name: string;
  ratedNm: number | null;
  feedforward: FeedforwardPt[];
  updatedAt: string;
  isDefault?: boolean;
}

const KEY = 'brake_library_v1';
const LAST_KEY = 'brake_library_last_v1';

export const DEFAULT_BRAKE_ID = 'default-400';

function defaultProfiles(): BrakeProfile[] {
  return [
    {
      id: DEFAULT_BRAKE_ID,
      name: '400 N·m 磁粉制动器（默认）',
      ratedNm: 400,
      feedforward: [],
      updatedAt: '',
      isDefault: true
    }
  ];
}

export function listBrakeProfiles(): BrakeProfile[] {
  const saved = workspace.get<BrakeProfile[]>(KEY, []);
  if (!Array.isArray(saved) || !saved.length) return defaultProfiles();
  if (!saved.some(p => p.id === DEFAULT_BRAKE_ID)) return [...defaultProfiles(), ...saved];
  return saved;
}

export function saveBrakeProfile(profile: BrakeProfile): BrakeProfile[] {
  const list = listBrakeProfiles();
  const idx = list.findIndex(p => p.id === profile.id);
  const next = idx >= 0
    ? list.map((p, i) => (i === idx ? profile : p))
    : [...list, profile];
  workspace.set(KEY, next);
  workspace.set(LAST_KEY, profile.id);
  return next;
}

export function getLastBrakeProfileId(): string {
  return workspace.get<string>(LAST_KEY, DEFAULT_BRAKE_ID) || DEFAULT_BRAKE_ID;
}

export function setLastBrakeProfileId(id: string) {
  workspace.set(LAST_KEY, id);
}

export function describeBrakeProfile(p: BrakeProfile, boardCurve?: FeedforwardPt[]): string {
  const ff = p.feedforward.length ? p.feedforward : (p.isDefault && boardCurve?.length ? boardCurve : []);
  if (!ff.length) return p.ratedNm ? `额定 ${p.ratedNm} N·m · 待标定` : '待标定';
  const maxNm = Math.max(...ff.map(pt => pt.torqueMnm / 1000));
  const tag = p.feedforward.length ? '已保存' : '复用台架';
  return `${tag} · ${ff.length} 点 · 0–${Number(maxNm.toFixed(1))} N·m`;
}
