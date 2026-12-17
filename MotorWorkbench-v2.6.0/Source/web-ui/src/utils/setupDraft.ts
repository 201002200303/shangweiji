import type {Bench} from '../components/Bench';
import type {BrakeProfile} from './brakeLibrary';
import {workspace} from './workspace';

export type BrakeChoice = 'library' | 'new' | 'none';

export interface SetupDraft {
  step: 1 | 2 | 3;
  custom: boolean;
  brakeChoice: BrakeChoice;
  brakeProfileId: string;
  newBrakeName: string;
  newBrakeRatedNm: number | null;
  pendingBrake?: BrakeProfile | null;
  previousContext?: Bench['context'] | null;
  previousPresetName?: string;
  context: Bench['context'];
  name: string;
  note: string;
  updatedAt: string;
}

const KEY = 'setup_wizard_draft_v1';

export function loadSetupDraft(): SetupDraft | null {
  const raw = workspace.get<SetupDraft | null>(KEY, null);
  if (!raw || typeof raw !== 'object' || !raw.context) return null;
  return raw;
}

export function saveSetupDraft(draft: Omit<SetupDraft, 'updatedAt'>) {
  workspace.set(KEY, { ...draft, updatedAt: new Date().toISOString() });
}

export function clearSetupDraft() {
  workspace.set(KEY, null);
}
