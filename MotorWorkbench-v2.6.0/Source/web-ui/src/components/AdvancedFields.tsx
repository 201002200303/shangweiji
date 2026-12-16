import type {ReactNode} from 'react';
import type {LockOptions,Out1Options,ScanOptions,TrialStep,VerificationOptions} from '../types';

type Options=ScanOptions & VerificationOptions & LockOptions & Out1Options &
  Pick<TrialStep,'servoKt'|'frictionA'|'servoSlew'|'servoResolutionNm'|'preLockS'|'holdConfirmS'>;
export type OptionField=readonly [keyof Options,string,string?,number?];

export const stopFields:OptionField[]=[
  ['slipRpm','滑移转速 rpm','关闭'],['slipDeg','滑移角度 °','关闭'],
  ['tripNm','过矩中止 N·m','关闭'],['stopCurrentRatio','电流早停比例 ×','关闭']
];
export const out1Fields:OptionField[]=[
  ['out1StableMs','OUT1 判稳 ms'],['out1ToleranceMv','回采容差 mV'],
  ['out1TimeoutS','回采超时 s','自动'],['out1MaxAgeMs','回采有效期 ms','默认 100',1]
];
const brakeWindow:OptionField[]=[
  ['settleMs','判稳 ms','默认 500',1],['maxGapMs','最大间隔 ms','默认 300',1]
];
export const scanFields:OptionField[]=[
  ...stopFields,...brakeWindow,['sampleMs','采样 ms','默认 350',1],['minSamples','最少样本','默认 2',1],
  ['speedTolerancePct','转速容差 %','默认 25'],['pointTimeoutMs','单点超时 ms','自动'],
  ['overshootPct','超调余量 %','默认 1.5']
];
export const verificationFields:OptionField[]=[
  ...stopFields,...brakeWindow,['sampleMs','采样 ms','默认 1000',1],['minSamples','最少样本','默认 10',1],
  ['speedTolerancePct','转速容差 %','默认 10'],['toleranceNm','绝对容差 N·m','默认 0.05'],
  ['tolerancePct','相对容差 %','默认 4'],['timeoutS','每档超时 s','默认 15']
];
export const axisFields:OptionField[]=[
  ...stopFields,['settleMs','判稳 ms','默认 500'],['sampleMs','采样 ms','默认 300'],
  ['minSamples','最少样本','默认 3',1],...out1Fields
];

export function OptionInputs({fields,values,change}:{
  fields:OptionField[];values:Options;change:(patch:Options)=>void;
}) {
  return <div className="option-grid">{fields.map(([key,label,hint,step])=>
    <label key={key}>{label}
      <input className="studio-input" type="number" min={0} step={step??'any'}
        data-option={key} placeholder={hint??'默认'} value={values[key]??''}
        onChange={({currentTarget:input})=>{
          if(input.validity.valid)change({[key]:input.value===''?undefined:input.valueAsNumber});
        }}/>
    </label>)}</div>;
}

export function AdvancedFields({children,...props}:Parameters<typeof OptionInputs>[0]&{children?:ReactNode}) {
  return <details className="advanced-fields">
    <summary>高级与中止条件</summary>
    <OptionInputs {...props}/>
    {children}
  </details>;
}
