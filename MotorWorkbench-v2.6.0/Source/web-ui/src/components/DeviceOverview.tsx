import React,{useState} from 'react';
import type {AppState,BoardParams,BenchPreset} from '../types';
import {effectiveGains,num} from '../utils/engineering';

export function DeviceOverview({state,params:p,preset,reference,referenceName}:{
  state:AppState;params:BoardParams|null;preset?:BenchPreset;reference?:BoardParams;referenceName:string
}){
  const [target,setTarget]=useState('8');
  const gains=p&&target!==''&&+target>=0?effectiveGains(p,+target):null;
  const motor=state.latest?.sentMode;
  const mode=state.running?state.previewMode?'离线演练':motor||'等候反馈':state.calibrating?'标定':state.debugging?'手动调试':'空闲';
  const rows=p?[
    ['电机 CAN',(p.motorMaxAgeMs||200)+' ms','非休眠或有转速请求'],
    ['DYN-200',(p.torqueMaxAgeMs||300)+' ms','LiveTrack 超龄'],
    ['母线供电',p.busMinV+'–'+p.busMaxV+' V / '+p.busMaxA+' A','有效期 200 ms'],
    ['过温',p.motorTripC+' °C / NTC '+p.ntcTripC+' °C','电机 / 驱动、NTC'],
    ['OUT1 失配',(p.dacMismatchMv||1500)+' mV','跟踪时回采超时或失配'],
    ['过载扭矩',p.tripNm+' N·m','扭矩绝对值达阈值']
  ]:[];
  return <section className="mw-panel mw-devices">
    <div className="mw-row"><h2>存储与生效范围</h2><span className="mw-tag">{state.connected?state.port+' · '+mode:'未连接'}</span></div>
    <div className="mw-storage">
      <div><b>电脑本机</b><strong>{preset?.name||'当前草稿'}</strong><p>{preset?preset.feedforward.length+' 点':'装夹、标定和试验草稿'}</p></div>
      <div><b>RAM · 当前运行值</b><strong>{p?num(p.motorLimitMa/1000)+' A · '+p.feedforward.length+' 点':'未读取'}</strong><p>{p?.undo?'有临时变更，可撤销':'本次通电有效'}</p></div>
      <div><b>Flash · 上电默认值</b><strong>无法独立读回</strong><p>{p?.loadedFromFlash?'Flash 来源标志已置位':'整套保存'}</p></div>
    </div>
    {p&&<>
      <div className="mw-row"><h3>可选保护　{rows.filter((_,i)=>p.protectMask&(1<<i)).length} / 6 开启</h3>
        <span>RAM 读回 · 0x{p.protectMask.toString(16).toUpperCase()} · {mode}</span></div>
      <table><thead><tr><th>保护</th><th>阈值</th><th>开关</th><th>执行层</th><th>生效条件</th></tr></thead>
      <tbody>{rows.map(([name,limit,when],i)=>{
        const enabled=!!(p.protectMask&(1<<i));
        const reason=!enabled?'本位未启用':state.previewMode&&state.running?'使用演练板配置':
          i===0&&motor==='Rest'&&state.running?'休眠段不检查电机':
          i===5&&!p.tripNm||i===3&&!p.motorTripC&&!p.ntcTripC?'阈值为零':when;
        return <tr key={name}><td>{name}</td><td>{limit}</td><td className={enabled?'text-emerald-600':'text-amber-600'}>{enabled?'启用':'关闭'}</td><td>H723</td><td title={when}>{reason}</td></tr>
      })}</tbody></table>
      <div className="mw-row"><h3>制动闭环 PID · 条件推算</h3>
        <label>参考目标 <input aria-label="PID 参考目标" type="number" className="studio-input w-20" value={target} step=".1" onChange={e=>setTarget(e.target.value)}/> N·m</label></div>
      {gains&&<><table><thead><tr><th>增益</th><th>RAM 配置</th><th>按表换算</th><th>卸载修正后</th></tr></thead>
        <tbody>{['Kp','Ki','Kd'].map((k,i)=><tr key={k}><td>{k}</td><td>{num(gains.configured[i])}</td><td>{num(gains.tracking[i])}</td><td>{num(gains.unloading[i])}</td></tr>)}</tbody></table>
        <p>{gains.slope?'S = '+num(gains.slope)+' mV/(N·m)':'无有效斜率，使用配置值'}</p></>}
      <details><summary>查看 {referenceName} 与当前 RAM 的差异</summary><SettingsDiff before={reference} after={p}/></details>
    </>}
  </section>
}
export function SettingsDiff({before,after}:{before?:BoardParams;after:BoardParams}){
  const keys=(Object.keys(after) as (keyof BoardParams)[]).filter(k=>!['digest','undo','loadedFromFlash','k2StopPressed'].includes(k));
  return <table className="mw-diff"><thead><tr><th>字段</th><th>对照值</th><th>本次值</th></tr></thead>
    <tbody>{keys.map(k=><tr key={k} className={before&&JSON.stringify(before[k])!==JSON.stringify(after[k])?'text-amber-600':''}>
      <td>{k}</td><td>{before?JSON.stringify(before[k]):'未知'}</td><td>{JSON.stringify(after[k])}</td></tr>)}</tbody></table>
}