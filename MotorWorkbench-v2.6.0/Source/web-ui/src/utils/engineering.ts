import type {TrialStep,BoardParams, MotorMode,BrakeMode,FeedforwardPt} from '../types';

const motorKeys=['motorStart','motorEnd','motorAmp','motorShape','motorDuty','motorFreqHz','motorSpeedLimitRpm','motorCurrentA','mitKp','mitKd'] as const;
const brakeKeys=['brakeStart','brakeEnd','brakeAmp','brakeShape','brakeFreqHz','brakeDuty','lockCurrentA','lockSpeedRpm',
  'lockTimeoutS','lockSpeedTolerancePct','lockStableMs','lockToleranceNm','lockTolerancePct','lockAverageMs','lockMaxGapMs',
  'lockMinRpm','lockMinimumS','waitForOut1','out1StableMs','out1ToleranceMv','out1TimeoutS','out1MaxAgeMs'] as const;
const pick=(s:TrialStep,keys:readonly (keyof TrialStep)[])=>Object.fromEntries(keys.map(k=>[k,s[k]]));
export function changeMotor(s:TrialStep,mode:MotorMode):Partial<TrialStep> {
  if(mode===s.motorMode)return {};
  const motorSlots={...s.motorSlots,[s.motorMode]:pick(s,motorKeys)};
  const safeStart={motorStart:0,motorEnd:0,motorAmp:0,motorShape:'const' as const,motorDuty:.5,motorFreqHz:.5,
    motorSpeedLimitRpm:60,motorCurrentA:1,mitKp:10,mitKd:.5};
  return {...safeStart,...motorSlots[mode],motorSlots,motorMode:mode};
}
export function changeBrake(s:TrialStep,mode:BrakeMode):Partial<TrialStep> {
  if(mode===s.brakeMode)return {};
  const brakeSlots={...s.brakeSlots,[s.brakeMode]:pick(s,brakeKeys)};
  const cleared=Object.fromEntries(brakeKeys.map(key=>[key,undefined]));
  return {...cleared,brakeStart:mode==='lock_nm'?1:0,brakeEnd:0,brakeAmp:0,brakeShape:'const',brakeFreqHz:.5,
    brakeDuty:.5,lockSpeedRpm:s.lockSpeedRpm,lockCurrentA:s.lockCurrentA,...brakeSlots[mode],brakeSlots,brakeMode:mode};
}
export function slopeAt(table:FeedforwardPt[],nm:number) {
  if(table.length<2)return 0;
  const clip=(v:number)=>Math.min(4000,Math.max(5,v));
  let last=0;
  for(let i=1;i<table.length;i++){
    const dt=(table[i].torqueMnm-table[i-1].torqueMnm)/1000, dv=table[i].mv-table[i-1].mv;
    if(dt<.05||dv<=0)continue;
    last=clip(dv/dt);
    if(Math.round(nm*1000)<=table[i].torqueMnm)return last;
  }
  if(last)return last;
  const end=table[table.length-1],dt=(end.torqueMnm-table[0].torqueMnm)/1000,dv=end.mv-table[0].mv;
  return dt>.005&&dv>0?clip(dv/dt):0;
}
export function effectiveGains(p:BoardParams,nm:number) {
  const slope=slopeAt(p.feedforward,nm);
  const configured=[p.kpX100,p.kiX100,p.kdX100].map(n=>n/100);
  const tracking=configured.map((v,i)=>v&&slope?[.45,3.2,.08][i]*slope:v);
  return {slope,configured,tracking,unloading:tracking.map((v,i)=>i<2?v*1.35:v)};
}
export const num=(n?:number|null,d=3)=>n==null||!Number.isFinite(n)?'—':String(+n.toFixed(d));
const names={current:'相电流',position:'相对位置',speed:'速度',mit:'MIT',rest:'休眠',torque:'电机扭矩'};
export function advice(s:TrialStep,kt?:number|null){
  const notes:string[]=[];
  const seek=s.mode==='dual'&&s.brakeMode==='lock_nm'&&s.motorMode!=='rest';
  const wait=s.mode==='dual'&&s.motorMode!=='rest'&&s.brakeMode==='direct_v'&&s.brakeShape==='const'&&s.waitForOut1;
  const prepare=seek?'寻压 '+s.brakeStart+' N·m · '+s.lockCurrentA+' A':wait?'等待 OUT1 稳定':s.mode==='dual'?'无需寻压':'抱闸 '+s.stallLockV+' V';
  const brake={off:'制动关闭',lock_nm:'保持寻得电压',closed_nm:'持续扭矩闭环',direct_v:'直接电压'}[s.brakeMode];
  const path={auto:'自动选择控制路径',current:'电流主导',position:'位置级联'}[s.stallServo??'auto'];
  const run=s.mode!=='dual'?path:s.motorMode==='rest'?'电机与制动均关闭':names[s.motorMode]+' · '+brake;
  let match:number|undefined;
  if(s.mode==='dual'){
    if(s.motorMode==='position'&&s.motorShape==='sine'){
      const rpm=Math.abs(s.motorAmp*s.motorFreqHz)*Math.PI/3;
      notes.push('理论峰速 '+num(rpm,2)+' rpm '+(rpm>s.motorSpeedLimitRpm?'高于':'≤')+' 期望 '+s.motorSpeedLimitRpm+' rpm');
      if(rpm>s.motorSpeedLimitRpm&&Math.ceil(rpm)<=3276)match=Math.ceil(rpm);
    }
    if(s.motorMode==='current'&&s.motorShape==='sine'&&kt&&(seek||s.brakeMode==='closed_nm')){
      const peak=(Math.abs(s.motorStart)+Math.abs(s.motorAmp))*kt;
      if(peak<s.brakeStart)notes.push('估计峰值 '+num(peak,2)+' N·m < '+s.brakeStart+' N·m，可能无法起转');
    }
    if(s.motorMode==='rest'&&s.brakeMode!=='off')notes.push('休眠段不执行制动曲线');
    if(s.motorMode==='speed'&&s.motorStart===0)notes.push('零速帧由固件改发零电流');
    if(s.brakeMode==='closed_nm'&&['sine','triangle'].includes(s.brakeShape)&&s.brakeStart<Math.abs(s.brakeAmp))notes.push('制动负半波按 0 执行');
  }
  return {notes,prepare,run,match};
}
