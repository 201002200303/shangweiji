import {SettingsDiff} from './DeviceOverview';
import React,{useState} from 'react';
import type {BoardParams,SafetyParamsPatch} from '../types';

export type SettingsPatch=SafetyParamsPatch & Partial<Pick<BoardParams,'feedforward'|'dynDecimals'>>;
export type CommitSettings=(patch:SettingsPatch,operation?:'apply'|'defaults'|'restore')=>Promise<boolean>;
type Props={params:BoardParams|null;busy:boolean;commit:CommitSettings};
const V=(v:number)=>v?v/1000+' V':'沿用量程';
const curve=(p:BoardParams['feedforward'])=>p.map(pt=>pt.mv/1000+' V / '+pt.torqueMnm/1000+' N·m').join('　')||'空表';

export function StartupDefaults({params:p,busy,commit,edited,reference}:Props & {edited:boolean;reference?:BoardParams}){
  const [review,setReview]=useState('');
  const isOpen=!!p&&review===p.digest;
  const details=p?[
    ['扭矩传感器',p.dynDecimals+' 位　方向 '+p.dynSign+'　零偏 '+p.dynZeroMilliNm+' mN·m'],
    ['相电流 / OUT1',p.motorLimitMa/1000+' A　'+V(p.dacLimitMv)+'　量程 '+V(p.dacRangeMv)],
    ['制动曲线',curve(p.feedforward)],
    ['保护掩码 / 过载','0x'+p.protectMask.toString(16)+'　'+p.tripNm+' N·m'],
    ['电机 / NTC',p.motorTripC+' °C　'+p.ntcTripC+' °C'],
    ['母线',p.busMinV+'–'+p.busMaxV+' V　'+p.busMaxA+' A'],
    ['DYN 通信','地址 '+p.dynAddress+'　'+p.dynBaud+' Bd　停止位 '+p.dynStopBits+'　'+p.dynPollMs+' ms'],
    ['CAN / 回包',p.canId+' / '+p.canReplyType+'　'+p.type1SpeedRangeMradS+' mrad/s　'+p.type1PhaseRangeMilliA+' mA'],
    ['有效期 · 电机 / 扭矩',p.motorMaxAgeMs+' / '+p.torqueMaxAgeMs+' ms'],
    ['OUT1 斜率 / 偏置 / 回采',p.dacSlewMvPerS+' mV/s　'+p.dacBiasMv+' / '+p.dacMismatchMv+' mV'],
    ['PID ×100',[p.kpX100,p.kiX100,p.kdX100].join(' / ')]
  ]:[];
  return <section className="hairline rounded-lg px-4 py-3 space-y-3 text-xs" style={{background:'var(--surface)'}}>
    <div className="flex items-center justify-between gap-3 flex-wrap">
      <div><b>上电默认值</b><p className="mt-1" style={{color:'var(--muted)'}}>{edited?'当前有未应用的保护设置，请先应用或恢复板卡读值。':'仅在需要断电保留时保存至 Flash。'}</p></div>
      <button className="studio-btn px-3 py-1.5" disabled={!p||busy||edited} onClick={()=>setReview(isOpen?'':p!.digest)}>{isOpen?'取消保存':'核对上电默认值'}</button>
    </div>
    {isOpen&&<div className="space-y-3">
      <p className="text-amber-600">将整套运行参数写入 Flash，包含临时零偏、曲线和保护设置。旧默认值无法单独读回。写入后需重启板卡复核。</p>
      <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-2 tabular-nums">{details.map(([k,v])=><React.Fragment key={k}><dt style={{color:'var(--muted)'}}>{k}</dt><dd>{v}</dd></React.Fragment>)}</dl>
      <details open><summary>完整差异 · 本连接首次读回或上次提交 → 待写入 RAM 快照（旧 Flash 未知）</summary>
        {p&&<SettingsDiff before={reference} after={p}/>}</details>
      <button className="studio-btn-primary px-3 py-2" disabled={busy||edited} onClick={async()=>{setReview('');await commit({},'defaults')}}>确认整套写入 Flash</button>
    </div>}
  </section>
}
