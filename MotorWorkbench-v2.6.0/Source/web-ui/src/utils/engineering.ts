import type {TrialStep,BoardParams, MotorMode,BrakeMode,FeedforwardPt} from '../types';

const motorKeys=['motorStart','motorEnd','motorAmp','motorShape','motorDuty','motorFreqHz','motorSpeedLimitRpm','motorCurrentA','mitKp','mitKd'] as const;
const brakeKeys=['brakeStart','brakeEnd','brakeAmp','brakeShape','brakeFreqHz','brakeDuty','lockCurrentA','lockSpeedRpm',
  'lockTimeoutS','lockSpeedTolerancePct','lockStableMs','lockToleranceNm','lockTolerancePct','lockAverageMs','lockMaxGapMs',
  'lockMinRpm','lockMinimumS','waitForOut1','out1StableMs','out1ToleranceMv','out1TimeoutS','out1MaxAgeMs'] as const;
const pick=(s:TrialStep,keys:readonly (keyof TrialStep)[])=>Object.fromEntries(keys.map(k=>[k,s[k]]));
const stallKeys=['stallServo','sensitivity','frictionA','servoResolutionNm','servoKt','servoSlew','stallOut1',
  'slipRpm','slipDeg','tripNm','stopCurrentRatio','preLockS','holdConfirmS','stallLockV','stallMaxCurrentA'] as const;
export function changeTrialMode(s:TrialStep,mode:TrialStep['mode']):Partial<TrialStep> {
  if(mode===s.mode)return {};
  const stallSlots={...s.stallSlots};
  if(s.mode!=='dual')stallSlots[s.mode]=pick(s,stallKeys);
  const cleared=Object.fromEntries(stallKeys.map(key=>[key,undefined]));
  return {...cleared,stallServo:'auto',sensitivity:'balanced',stallLockV:6,stallMaxCurrentA:1,
    ...(mode==='dual'?{}:stallSlots[mode]),stallSlots,mode};
}

export function stallPath(s:TrialStep,fixtureKt?:number|null,txMode?:string,totalRatio?:number|null) {
  if(s.stallServo && s.stallServo!=='auto')return s.stallServo;
  const highFrictionSeries=txMode==='series_gearbox' || (typeof totalRatio==='number' && totalRatio>=60);
  if(highFrictionSeries)return 'position';
  const kt=s.servoKt||fixtureKt||0;
  const a=Math.abs(s.stallStartNm), b=Math.abs(s.stallEndNm);
  const peak=s.mode==='sine_stall'?s.sineStallPeakNm??50:
    s.stallShape==='sine'||s.stallShape==='triangle'?a+Math.abs(s.stallAmpNm):
    s.stallShape==='const'||(s.stallShape==='pulse'&&s.stallDuty===0)?a:
    s.stallShape==='pulse'&&s.stallDuty===1?b:Math.max(a,b);
  const tolerance=s.servoResolutionNm??peak/20;
  return kt>0 && s.stallLockV>0 && s.stallMaxCurrentA<=327.67 && (!tolerance||kt*.01<=tolerance)?'current':'position';
}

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
export function advice(s:TrialStep,kt?:number|null,txMode?:string,totalRatio?:number|null){
  const notes:string[]=[];
  const seek=s.mode==='dual'&&s.brakeMode==='lock_nm'&&s.motorMode!=='rest';
  const wait=s.mode==='dual'&&s.motorMode!=='rest'&&s.brakeMode==='direct_v'&&s.brakeShape==='const'&&s.waitForOut1;
  const prepare=seek?'寻压 '+s.brakeStart+' N·m · '+s.lockCurrentA+' A':wait?'等待 OUT1 稳定':s.mode==='dual'?'无需寻压':'抱闸 '+s.stallLockV+' V';
  const brake={off:'制动关闭',lock_nm:'保持寻得电压',closed_nm:'持续扭矩闭环',direct_v:'直接电压'}[s.brakeMode];
  const path=stallPath(s,kt,txMode,totalRatio)==='current'?'电流主导':s.mode==='sine_stall'?'位置级联（自动寻峰）':'位置级联';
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
    if(s.motorMode==='speed'&&s.motorStart===0&&s.motorCurrentA===0)notes.push('零速且限流 0 A 时电机自由释放');
    if(s.brakeMode==='closed_nm'&&['sine','triangle'].includes(s.brakeShape)&&s.brakeStart<Math.abs(s.brakeAmp))notes.push('制动负半波按 0 执行');
  }
  return {notes,prepare,run,match};
}

export function describeFixtureStrategy(kt?:number|null, origin?:string, curveCount=0, txMode?:string, totalRatio?:number|null) {
  const validKt = typeof kt === 'number' && Number.isFinite(kt) && kt > 0 ? kt : null;
  const stepNm = validKt ? validKt * 0.01 : null;
  const switchNm = validKt ? validKt * 0.2 : null;
  const ff = validKt ? 1 / validKt : null;
  const highFrictionSeries = txMode === 'series_gearbox' || (typeof totalRatio === 'number' && totalRatio >= 60);
  const stall = highFrictionSeries
    ? '自动路由：串联/高减速比默认走位置级联（自动寻峰，避免静摩擦粘滑台阶；可在试验台手动改电流主导）'
    : validKt
      ? `自动路由：目标 ≥ ${num(switchNm, 1)} N·m 走电流内环（前馈 ${num(ff, 4)} A/N·m），< ${num(switchNm, 1)} N·m 切位置闭环（0.01 A 步进 = ${num(stepNm, 2)} N·m）`
      : '位置级联闭环（有效 Kt 未知，标定电机 Kt 后可启用电流内环）';
  const brake = curveCount > 0
    ? `前馈查表（${curveCount} 点）+ 实时扭矩闭环`
    : '暂无制动曲线（仅开环/定压；需标定制动器后启用扭矩闭环）';
  const ktText = validKt
    ? `${num(validKt, 3)} N·m/A${origin ? ` · ${origin}` : ''}`
    : '待标定';
  return { validKt, stepNm, switchNm, ff, stall, brake, ktText, highFrictionSeries };
}
