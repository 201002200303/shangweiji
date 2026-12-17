import type {AppState, BenchPreset, BoardParams} from '../types';
import type {Bench} from './Bench';
import type {CommitSettings} from './BoardSettings';

export type MainTab = 'trial' | 'experiments' | 'device';
export type DeviceTab = 'device' | 'products' | 'plans';
export type ProductSelection = {id:string; kind:string};
export type WizardMode = {start:1 | 2 | 3; product?:ProductSelection};

export interface Session {
  state: AppState;
  bench?: Bench;
  preset?: BenchPreset;
  presets: BenchPreset[];
  params: BoardParams | null;
  applying: boolean;
  loading: boolean;
  error?: string;
  busy: boolean;
  commit: CommitSettings;
  refreshBoard: () => Promise<BoardParams | undefined>;
  refresh: () => Promise<void>;
  notify: (message:string, error?:boolean) => void;
  setup: (mode:WizardMode) => void;
}
