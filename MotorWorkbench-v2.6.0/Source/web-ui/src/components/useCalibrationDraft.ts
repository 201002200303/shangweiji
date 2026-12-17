import {useEffect,useState} from 'react';
import type {BenchPreset,CurveSource,ScanOptions,VerificationOptions,CalVerifyResult} from '../types';
import {currentCheck,selectedCurve} from '../utils/bench';
import {workspace} from '../utils/workspace';
import type {Session} from './session';

function defaults(p?:BenchPreset) {
  return {
    maxTorqueNm:p?.maxTorqueNm??2.8, currentA:p?.maxCurrentA??1, speedRpm:p?.speedRpm??20,
    maxMv:p?.maxMv??6000, stepMv:p?.stepMv??500, bidirectional:p?.bidirectional??false,
    verifyTargetNm:p?.verifyTargetNm??1.5
  };
}
export function useCalibrationDraft({preset,state,params}:Session, fixtureKey:string) {
  const memory='cal:'+JSON.stringify([preset?.name||'',fixtureKey]);
  const [fields,setFields]=useState(()=>{
    const prev=workspace.get<Partial<ReturnType<typeof defaults>>&{version?:string}>(memory,{});
    const {version,...saved}=prev;
    return {...defaults(preset),...(version===(preset?.updatedAt||'')?saved:{})};
  });
  const [scanOptions,setScanOptions]=useState(()=>workspace.get<ScanOptions>(memory+':options',{}));
  useEffect(()=>workspace.set(memory+':options',scanOptions),[memory,scanOptions]);
  type Test=VerificationOptions & {threeLoads:boolean;lowNm:number;middleNm:number};
  const [test,setTest]=useState(()=>workspace.get<Test>('verification:'+fixtureKey,{threeLoads:false,lowNm:.5,middleNm:1}));
  // The response identifies the run but does not echo every optional criterion.
  const stampKey='verified:'+fixtureKey;
  const [stamp,setStamp]=useState(()=>workspace.get(stampKey,{at:'',criteria:''}));
  const criteria=JSON.stringify(test,Object.keys(test).sort());
  function recordVerification(result:CalVerifyResult) {
    const next={at:result.verifiedAt||'',criteria};
    setStamp(next);
    workspace.set(stampKey,next);
  }
  useEffect(()=>{workspace.set(memory,{...fields,version:preset?.updatedAt||''})},[memory,preset?.updatedAt,fields]);
  useEffect(()=>{workspace.set('verification:'+fixtureKey,test)},[test,fixtureKey]);
  const [source,setSource]=useState<CurveSource>(
    state.scanId?'scan':preset?.feedforward?.length?'local':params?.feedforward?.length?'board':'empty'
  );
  const [manualSource,setManualSource]=useState(false);
  const choose=(next:CurveSource)=>{setManualSource(true);setSource(next)};
  useEffect(()=>{if(state.scanId)setSource('scan')},[state.scanId]);
  useEffect(()=>{
    if(!manualSource && source==='empty' && params?.feedforward?.length) setSource('board');
  },[manualSource,source,params?.feedforward?.length]);
  const [sensorEdit,editSensor]=useState<{dynSign:number;dynDecimals:number}>();
  useEffect(()=>editSensor(undefined),[state.connectionId,state.bootId]);
  const sensor={
    dynSign:sensorEdit?.dynSign??params?.dynSign??preset?.dynSign??1,
    dynDecimals:sensorEdit?.dynDecimals??params?.dynDecimals??preset?.dynDecimals??3
  };
  const changed=!!params&&(params.dynSign!==sensor.dynSign||params.dynDecimals!==sensor.dynDecimals);
  const curve=selectedCurve(source,state,params,preset);
  const fit=source==='scan'?state.calFit:source==='local'?preset?.calFit:null;
  const result=state.calVerify;
  const matches=!!result && stamp.at===result.verifiedAt && stamp.criteria===criteria && (test.threeLoads?
    result.levels?.length===3&&result.levels[0].targetNm===test.lowNm&&result.levels[1].targetNm===test.middleNm:
    result.levels?.length===1);
  const verified=matches&&!changed&&currentCheck(state,params,curve,fields.verifyTargetNm,fields.currentA,fields.speedRpm);
  return {fields,setFields,reset:()=>{setFields(defaults(preset));setScanOptions({})},
    scanOptions,setScanOptions,test,setTest,recordVerification,source,choose,
    sensor,editSensor,changed,curve,fit,verified};
}
export type CalibrationDraft=ReturnType<typeof useCalibrationDraft>;
