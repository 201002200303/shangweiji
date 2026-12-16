import {useState,useEffect,useRef,useLayoutEffect} from 'react';
import {api} from '../api';
import {workspace} from '../utils/workspace';
import {defaultGlobalPlan,restoreStep,TRIAL_TEMPLATES,type TrialGroup,type GlobalPlanConfig,type Sample,type BoardIdentity} from '../types';
import type {ScopePrefs} from './UPlotOscilloscope';
import {TrialWorkspace} from './TrialWorkspace';
import type {Session} from './session';

type Props = {
  session: Session; samples:Sample[]; dark:boolean; scopePrefs:ScopePrefs;
  setScopePrefs:(next:ScopePrefs)=>void; handleStopRun:()=>void;
  clearSamples:()=>void; board:BoardIdentity|null; revision:number;
};

export function TrialSession(props:Props) {
  const b=props.session.bench;
  if(!b||(b.presetName||'')!==props.session.state.activePreset)return <div role="status" className="h-full grid place-items-center text-sm">正在载入装夹和编排草稿…</div>;
  const draftKey='composer3:'+JSON.stringify([b.fixtureKey,b.presetName||'']);
  return <Composer key={draftKey} {...props} draftKey={draftKey}/>;
}

function Composer({session,samples,dark,scopePrefs,setScopePrefs,handleStopRun,clearSamples,board,revision,draftKey}:Props & {draftKey:string}) {
  const {state:displayState,bench,notify:showToast,params}=session;
  const fixtureKey=bench?.fixtureKey;
  const c=bench?.context;
  const mounted=c&&(c.fixtureId||c.moduleId!=='custom'||c.moduleName||c.sensorName||c.brakeName||c.dutId||c.customRatio||c.customKtNmPerA||c.customRated||c.sensorRangeNm||c.brakeRatedNm||c.mode!=='direct');
  const [stored]=useState(()=>workspace.get<{groups:TrialGroup[];globalPlan:GlobalPlanConfig;chosen:string}|null>(draftKey,null));
  const [groups, setGroupsState] = useState<TrialGroup[]>(() => stored?.groups.map(g=>({...g,steps:g.steps.map(restoreStep)}))??TRIAL_TEMPLATES[0].groups());
  const [globalPlan, setGlobalPlan] = useState<GlobalPlanConfig>(() => stored?.globalPlan||defaultGlobalPlan());

  const [undoStack,setUndoStack]=useState<TrialGroup[][]>([]);
  const [chosen,choose]=useState(stored?.chosen||'');
  useEffect(()=>{
    if(draftKey)workspace.set(draftKey,{groups,globalPlan,chosen});
  },[groups,globalPlan,chosen,draftKey]);
  const setGroups = (next:TrialGroup[], recordUndo=false) => {
    if (recordUndo) setUndoStack(stack=>[...stack.slice(-19),groups]);
    setGroupsState(next);
  };
  const handleUndo = () => {
    if (!undoStack.length) return;
    setGroupsState(undoStack[undoStack.length-1]);
    setUndoStack(stack=>stack.slice(0,-1));
  };

  const [limitReport, setLimitReport] = useState<{errors:string[]; details:string[]}|null>(null);
  const limitRequest = useRef(0);

  useLayoutEffect(()=>{
    limitRequest.current++;
    setLimitReport(null);
  }, [groups, globalPlan, board, params, revision]);

  const inspectLimits = async (onlyChecked:boolean) => {
    const requestId=++limitRequest.current;
    setLimitReport(null);
    try {
      const {review,connectionId} = await api.limits(groups, globalPlan, onlyChecked);
      if(requestId!==limitRequest.current || (board&&connectionId!==board.connectionId))return;
      setLimitReport({...review,details:[(onlyChecked ? '勾选段' : '全部段') + ' · ' + new Date().toLocaleString(), ...review.details]});
    } catch (e:any) { if(requestId===limitRequest.current)setLimitReport({errors:[e.message],details:[]}); }
  };
  const handleStartRun = async (onlyChecked: boolean, previewOnly: boolean) => {
    try {
      clearSamples();
      await api.startRunGroups(groups,globalPlan,onlyChecked,previewOnly,board,fixtureKey);
    } catch (e: any) { showToast(e.message, true); }
  };

  return <TrialWorkspace onSetup={bench&&!displayState.activePreset&&!mounted?()=>session.setup({start:1}):undefined}
            setupBusy={session.busy||!bench} bench={bench} chosen={chosen} choose={choose}
            state={displayState}
            samples={samples}
            groups={groups}
            setGroups={setGroups}
            globalPlan={globalPlan}
            setGlobalPlan={setGlobalPlan}
            canUndo={undoStack.length > 0}
            onUndo={handleUndo}
            dark={dark}
            scopePrefs={scopePrefs}
            onChangeScopePrefs={setScopePrefs}
            onStart={handleStartRun}
            onStop={handleStopRun}
            limitReport={limitReport}
            onInspectLimits={inspectLimits}
            onClearLimitReport={() => {limitRequest.current++;setLimitReport(null)}}
          />;
}
