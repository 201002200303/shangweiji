import {stallPath} from '../utils/engineering';
import type {TrialStep} from '../types';
import {AdvancedFields,OptionInputs,out1Fields,stopFields,type OptionField} from './AdvancedFields';

type Props={step:TrialStep;change:(patch:Partial<TrialStep>)=>void};

const servoFields:OptionField[]=[
  ['servoKt','轴端 Kt N·m/A','取装夹值'],['frictionA','摩擦电流 A','自动'],
  ['servoSlew','电流斜率 A/s','自动'],['servoResolutionNm','选路分辨率 N·m','峰值的 5%']
];
const sineFields:OptionField[]=[
  ['preLockS','预抱闸 s','默认 0.6'],['holdConfirmS','保持确认 s','默认 0.25']
];
const lockFields:OptionField[]=[
  ['lockStableMs','寻压判稳 ms','默认 500',1],['lockAverageMs','均值窗口 ms','默认 150',1],
  ['lockMaxGapMs','最大间隔 ms','默认 100',1],['lockMinimumS','最短寻压 s','默认 0.8'],
  ['lockToleranceNm','绝对容差 N·m','默认 0.03'],['lockTolerancePct','相对容差 %','默认 3'],
  ['lockMinRpm','最低转速 rpm','0 关闭'],['lockSpeedTolerancePct','转速容差 %','关闭'],
  ['lockTimeoutS','寻压超时 s','默认 5'],...out1Fields
];

export function StallOptions({step,change,kt,txMode,totalRatio}:Props & {kt?:number|null;txMode?:string;totalRatio?:number|null}) {
  const path=step.stallServo??'auto';
  const resolved=stallPath(step,kt,txMode,totalRatio);
  const current=resolved==='current';
  const sinePosition=step.mode==='sine_stall' && resolved==='position';
  return <>
    <div className="grid grid-cols-2 gap-2 text-xs">
      <label>控制路径
        <select className="studio-input w-full p-1.5 mt-1" value={path}
          onChange={e=>change({stallServo:e.target.value as TrialStep['stallServo']})}>
          <option value="auto">自动</option><option value="current">电流主导</option><option value="position">位置级联</option>
        </select>
      </label>
      <label>响应灵敏度
        <select className="studio-input w-full p-1.5 mt-1 disabled:opacity-50" value={step.sensitivity??'balanced'}
          disabled={!current} title={current?'电流主导时生效':'位置级联不使用灵敏度'}
          onChange={e=>change({sensitivity:e.target.value as TrialStep['sensitivity']})}>
          <option value="smooth">平稳</option><option value="balanced">均衡</option><option value="fast">快速</option>
        </select>
      </label>
    </div>
    <p className="text-xs">生效策略 · {resolved==='current'?'电流主导':step.mode==='sine_stall'?'正弦位置寻峰':'位置级联'}
      {' · 滑移中止 '}{step.slipRpm?step.slipRpm+' rpm':'转速关闭'} / {step.slipDeg?step.slipDeg+'°':'角度关闭'}</p>
    <AdvancedFields fields={stopFields} values={step} change={change}>
      {current&&<>
        <div className="flex items-center justify-between">电流主导
          <button type="button" className="studio-btn px-2 py-1" disabled={!kt} onClick={()=>change({servoKt:kt??undefined})}>填入装夹 Kt</button>
        </div>
        <OptionInputs fields={servoFields.filter(([k])=>path==='auto'||k!=='servoResolutionNm')} values={step} change={change}/>
        <OptionInputs fields={out1Fields} values={step.stallOut1??{}}
          change={patch=>change({stallOut1:{...step.stallOut1,...patch}})}/>
      </>}
      {sinePosition&&<><h4>正弦位置级联</h4><OptionInputs fields={sineFields} values={step} change={change}/></>}
    </AdvancedFields>
  </>;
}

export function BrakeOptions({step,change}:Props) {
  if(step.motorMode==='rest')return null;
  if(step.brakeMode==='lock_nm')return <>
    <label className="flex items-center gap-2 text-xs">
      <input type="checkbox" checked={!!step.waitForOut1} onChange={e=>change({waitForOut1:e.target.checked})}/>
      锁压后等待制动器电压稳定再播波
    </label>
    <AdvancedFields fields={lockFields} values={step} change={change}/>
  </>;
  if(step.brakeMode!=='direct_v'||step.brakeShape!=='const')return null;
  return <>
    <label className="flex items-center gap-2 text-xs">
      <input type="checkbox" checked={!!step.waitForOut1} onChange={e=>change({waitForOut1:e.target.checked})}/>
      等待制动器电压稳定后播波
    </label>
    {step.waitForOut1&&<AdvancedFields fields={out1Fields} values={step} change={change}/>}
  </>;
}
