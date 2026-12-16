import React,{useState} from 'react';
import type {Bench} from './Bench';
import type {AppState,BenchPreset,BoardParams} from '../types';
import {num} from '../utils/engineering';
import {ffKey} from '../utils/bench';

export function ContextStrip({bench:b,params:p,state:s,preset,trial,children}:{
  bench?:Bench;params:BoardParams|null;state:AppState;preset?:BenchPreset;trial:string;children:React.ReactNode
}){
  const [open,toggle]=useState('');
  const t=b?.transmission,c=b?.context;
  const matched=p&&preset&&p.feedforward.length&&ffKey(p.feedforward)===ffKey(preset.feedforward);
  const latest=s.latest;
  const limit=s.running?(latest?.sentLimitA!=null?num(latest.sentLimitA)+' A':latest?.sentMode==='Current'?'相电流给定':'无独立限流'):trial;
  const virtual=s.running&&s.previewMode;
  const items=[
    ['装夹',b?b.jointModule.model+(t?.mode==='direct'?' · 直连':' → '+(t?.dut?.model||c?.gearboxName||'齿轮箱')):'待解析',
      [preset?.name||'本机装夹',c?.sensorName||'扭矩传感器',c?.torqueSensorLocation==='before_dut'?'箱前':'输出侧',c?.brakeName||'制动器',num(c?.brakeRatedNm)+' N·m'].join(' · ')],
    ['Kt',num(t?.effectiveKt)+' N·m/A · '+(t?.origin||'缺少依据'),
      '当前装夹的传感器轴端系数。倍率 '+num(t?.gain)+'。给定电流直接下发，仅估算可达扭矩。闭环堵转使用段内确认的 K，标准试验按已导入快照。'],
    ['制动表',virtual?'演练板':p?p.feedforward.length+' 点 · RAM'+(matched?' 一致':''):'未读取',
      virtual?'离线演练使用独立虚拟板，详见本次报告。':p?'本机 '+(preset?.feedforward.length??0)+' 点 · RAM '+p.feedforward.length+' 点。'+(matched?'逐点一致。':'未证实一致。')+'只在扭矩闭环路径作为前馈，锁压后不继续闭环。':'未取得实时参数。'],
    ['板卡限流',virtual?'独立演练':p?num(p.motorLimitMa/1000)+' A · RAM':'未读取',
      '运行参数以读回为准。纯力矩、MIT 没有同等的逐帧相电流限幅。'+(p?.loadedFromFlash?'Flash 来源标志为真，无法证明运行值仍等同于 Flash。':'')],
    [s.running?'下发限流':'试验草稿',limit,'准备段与正式段限流分开设置。显示当前选段或运行中最近下发的限流字段。直接电流给定不是限流。']
  ];
  const active=items.find(v=>v[0]===open);
  return <div className="mw-context">
    <strong>当前生效</strong>
    {items.map(([k,v])=><button type="button" key={k} title={k+' · '+v} aria-expanded={open===k}
      onClick={()=>toggle(open===k?'':k)}><span>{k}</span> {v}</button>)}
    <div className="shrink-0">{children}</div>
    {active&&<aside className="mw-pop" role="dialog" aria-label="参数溯源">
      <div className="mw-row"><b>{active[0]}　{active[1]}</b><button className="studio-btn" onClick={()=>toggle('')}>关闭</button></div>
      <p>{active[2]}</p></aside>}
  </div>
}