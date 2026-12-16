import React,{useEffect,useState,useMemo,useRef} from 'react';
import uPlot from 'uplot';
import {api} from '../api';
import type {Sample,AppState} from '../types';
import {num} from '../utils/engineering';

const units={torque:'负载 / 堵转 N·m',current:'相电流 A',speed:'速度 rpm',position:'轴角 °',volts:'制动电压 V',effort:'电机力矩 N·m'};
type Track=keyof typeof units;
type Value=number|null|undefined;
function series(s:Sample,k:Track):Value[]{
  const m=s.sentMode;
  const stall=m==='StallTorque';
  const cmd=s.sentMotor;
  if(k==='current')return [m==='Current'?s.motorCmd:null,m==='Current'?cmd:null,s.phaseA];
  if(k==='speed')return [m==='Speed'?s.motorCmd:null,m==='Speed'?cmd:null,s.speed];
  if(k==='position'){
    const anchor=s.angleOrigin||0;
    return [m==='Position'&&s.angleOrigin!=null||m==='Mit'?s.motorCmd:null,
      (m==='Position'||m==='Mit')&&cmd!=null?cmd-anchor:null,s.angle!=null?s.angle-anchor:null];
  }
  if(k==='volts')return [s.sentBrakeV,s.outCmdV,s.outMeasV];
  if(k==='effort')return [m==='Torque'?s.motorCmd:null,m==='Torque'?cmd:null,null];
  return [s.controlTarget,
    stall?cmd:s.sentBrakeNm,s.torque];
}

function csvSamples(text:string){
  const [first,...lines]=text.trim().split(/\r?\n/);
  const head=first.replace(/^\uFEFF/,'').split(',');
  if(!['time_s','stage','dyn200_torque_nm','phase_a','speed_rpm'].every(k=>head.includes(k)))throw Error('请选上位机导出的 measurement.csv。');
  if(!head.includes('sent_mode'))throw Error('旧文件没有下发列，无法核对三曲线。');
  return lines.filter(Boolean).map(line=>{
    const v=line.split(','),field=(name:string)=>v[head.indexOf(name)];
    const n=(name:string)=>field(name)&&Number.isFinite(+field(name))?+field(name):null;
    if(n('time_s')===null)throw Error('文件存在无效时间');
    return {t:n('time_s'),stage:field('stage'),sentMode:field('sent_mode'),sentMotor:n('sent_motor'),sentBrakeNm:n('sent_brake_nm'),
      sentBrakeV:n('sent_brake_v'),angleOrigin:n('angle_origin_deg'),motorCmd:n('motor_cmd'),sentLimitA:n('sent_limit_a'),
      torque:n('dyn200_torque_nm'),targetTorque:n('target_torque_nm'),speed:n('speed_rpm'),angle:n('angle_deg'),phaseA:n('phase_a'),
      outCmdV:n('out_cmd_v'),outMeasV:n('out_meas_v'),lockedBrakeV:n('locked_brake_v'),sentZeroCurrent:n('zero_speed_release')===1,
      controlTarget:n('control_target_nm'),stepIndex:n('step')} as Sample;
  });
}
export function TraceViewer({state,samples,report=false}:{state:AppState;samples:Sample[];report?:boolean}){
  const [track,change]=useState<Track>('torque'),[index,pick]=useState(-1);
  const [history,setHistory]=useState<Sample[]>(),[imported,load]=useState<Sample[]>(),[error,fail]=useState('');
  const [html,documentText]=useState('');
  const host=useRef<HTMLDivElement>(null),chart=useRef<uPlot>();
  useEffect(()=>{
    let live=true;
    documentText('');setHistory(undefined);load(undefined);pick(-1);fail('');
    if(state.running||!state.historyCount)return;
    if(report)fetch('/api/export/html?runId='+encodeURIComponent(state.runId||'')).then(r=>{
      if(!r.ok)throw Error('报告读取失败');return r.text()
    }).then(s=>{if(live)documentText(s)}).catch(e=>{if(live)fail(e.message)});
    else api.getHistory().then(r=>{if(live)setHistory(r.samples)}).catch(e=>{if(live)fail(e.message)});
    return ()=>{live=false}
  },[state.runId,state.running,report]);
  const rows=imported||history||samples;
  const data=useMemo(()=>{
    const out:[number[],Value[],Value[],Value[]]=[[],[],[],[]];
    rows.forEach(s=>{out[0].push(s.t);series(s,track).forEach((v,i)=>(out[i+1] as Value[]).push(s.gapBefore?null:v??null))});
    return out;
  },[rows,track]);
  const available=!!rows.length;
  useEffect(()=>{
    const el=host.current;
    if(!el||!available||report)return;
    const plot=new uPlot({width:el.clientWidth,height:el.clientHeight,legend:{show:false},cursor:{drag:{x:false,y:false}},
      scales:{x:{time:false}},axes:[0,1].map(()=>({stroke:'#a4bad5',grid:{stroke:'#213a54'},ticks:{stroke:'#29435d'}})),
      hooks:{setCursor:[u=>{if(u.cursor.idx!=null)pick(u.cursor.idx)}]},
      series:[{},...['#79baff','#ffc36b','#35d8b3'].map((stroke,i)=>({stroke,width:i===2?1.8:2.2,dash:i===0?[8,5]:i===1?[7,3,2,3]:undefined}))]},data,el);
    chart.current=plot;
    const observer=new ResizeObserver(()=>{if(el.clientWidth>0&&el.clientHeight>0)plot.setSize({width:el.clientWidth,height:el.clientHeight})});
    observer.observe(el);
    return ()=>{observer.disconnect();plot.destroy();chart.current=undefined}
  },[available,report,track]);
  useEffect(()=>{if(available)chart.current?.setData(data)},[data,available]);
  const j=index<0?rows.length-1:Math.min(index,rows.length-1),selected=rows[j];
  if(report)return html?<iframe className="flex-1 w-full bg-white" sandbox="" title="本次试验报告" srcDoc={html}/>:<p className="m-6 text-xs">{error||'结束试验后显示本次报告。'}</p>;
  return <div className="mw-trace">
    <div className="mw-row"><select aria-label="对照物理量" value={track} onChange={e=>change(e.target.value as Track)}>
      {Object.entries(units).map(([k,v])=><option key={k} value={k}>{v}</option>)}</select>
      <span>{imported?'导入回放':state.running?'实时':history?'本次回放 · 最多约 6000 帧':'当前缓存'}</span>
      {!state.running&&<label className="cursor-pointer">导入 CSV<input type="file" accept=".csv" hidden onChange={async e=>{
        const file=e.target.files?.[0];e.target.value='';if(!file)return;
        try{load(csvSamples(await file.text()));pick(-1);fail('')}catch(err:any){fail(err.message)}
      }}/></label>}{imported&&<button onClick={()=>{load(undefined);pick(-1)}}>返回本次</button>}</div>
    {error&&<p className="text-orange-300">{error}</p>}
    {selected?<><div className="mw-readings">{(track==='volts'?['主机定压','板端指令','OUT1 回采']:['目标','主机下发','实测']).map((k,i)=>
      <span key={k}>{k}　<b>{num(data[i+1][j])}</b></span>)}</div>
      <div ref={host} className="flex-1 min-h-[130px]"/>
      <input aria-label="时间游标" type="range" min={0} max={rows.length-1} value={j} onChange={e=>{
        const i=Number(e.target.value);pick(i);const u=chart.current;if(u)u.setCursor({left:u.valToPos(rows[i].t,'x'),top:10},false)
      }}/>
      <div className="mw-row"><b>{num(selected.t)} s · {selected.stage}</b><span>{selected.sentMode} {selected.sentZeroCurrent?'· 零速释放':''}　OUT1 {num(selected.outCmdV)} V</span></div>
      <div>位置段按入口角换算。下发为主机写帧，非驱动器应答。缺少同量纲信号时留空。定压时请切换至制动电压。</div></>:<div>开始试验或导入新版测量 CSV，即可对照给定、下发与反馈。</div>}
  </div>
}