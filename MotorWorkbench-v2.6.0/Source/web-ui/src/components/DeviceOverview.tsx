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
    ['电机 CAN',(p.motorMaxAgeMs||200)+' ms','流式非休眠或有转速请求时检查失联、驱动故障'],
    ['DYN-200',(p.torqueMaxAgeMs||300)+' ms','LiveTrack 跟踪期间检查超龄'],
    ['母线供电',p.busMinV+'–'+p.busMaxV+' V / '+p.busMaxA+' A','供电有效性与 200 ms 年龄，0 值对应项不比较'],
    ['过温',p.motorTripC+' °C / NTC '+p.ntcTripC+' °C','电机与驱动共用前一阈值，0 不跳闸'],
    ['OUT1 失配',(p.dacMismatchMv||1500)+' mV','跟踪时检查故障或回采超 100 ms，填 0 回退 1500 mV'],
    ['过载扭矩',p.tripNm+' N·m','有效反馈绝对值 ≥ 正阈值，0 不跳闸']
  ]:[];
  return <section className="mw-panel mw-devices">
    <div className="mw-row"><h2>存储与生效范围</h2><span className="mw-tag">{state.connected?state.port+' · '+mode:'未连接'}</span></div>
    <div className="mw-storage">
      <div><b>电脑本机</b><strong>{preset?.name||'当前草稿'}</strong><p>{preset?preset.feedforward.length+' 点 · 选中不会写板':'装夹、标定和试验草稿'}</p></div>
      <div><b>RAM · 当前运行值</b><strong>{p?num(p.motorLimitMa/1000)+' A · '+p.feedforward.length+' 点':'未读取'}</strong><p>{p?.undo?'有临时变更，可撤销':'读回后核对，断电可能变化'}</p></div>
      <div><b>Flash · 上电默认值</b><strong>无法独立读回</strong><p>{p?.loadedFromFlash?'来源标志为真，仍可能已有临时变更':'仅在本页核对整套设置后写入'}</p></div>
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
      <p>这里显示板卡规则，独立于主机试验中止条件、驱动器和急停。热试验仍执行本次计划的温度与反馈判据。</p>
      <div className="mw-row"><h3>制动闭环 PID · 条件推算</h3>
        <label>参考目标 <input aria-label="PID 参考目标" type="number" className="studio-input w-20" value={target} step=".1" onChange={e=>setTarget(e.target.value)}/> N·m</label></div>
      {gains&&<><table><thead><tr><th>增益</th><th>RAM 配置</th><th>按表换算</th><th>卸载修正后</th></tr></thead>
        <tbody>{['Kp','Ki','Kd'].map((k,i)=><tr key={k}><td>{k}</td><td>{num(gains.configured[i])}</td><td>{num(gains.tracking[i])}</td><td>{num(gains.unloading[i])}</td></tr>)}</tbody></table>
        <details><summary>查看增益换算与卸载条件</summary><p>{gains.slope?'S = '+num(gains.slope)+' mV/(N·m)':'无有效斜率，使用配置值'} · 按随包 H723 源码推算，非内部量读回。定压时不执行此闭环。卸载修正条件为误差 &lt; −0.04 N·m。</p></details></>}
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