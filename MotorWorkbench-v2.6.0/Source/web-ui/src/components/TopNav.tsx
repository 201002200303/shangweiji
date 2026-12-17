import {useEffect, useRef, useState} from 'react';
import {Activity, Moon, OctagonAlert, RefreshCw, RotateCcw, Sun} from 'lucide-react';
import {HelpPanel} from './HelpPanel';
import {SchemePopover} from './SchemePopover';
import type {DeviceTab, MainTab, Session} from './session';

type Props = {
  session: Session;
  tab: MainTab;
  deviceTab: DeviceTab;
  wizard: boolean;
  navigate: (tab:MainTab) => void;
  selectPreset: (name:string) => void;
  target: string;
  setTarget: (port:string) => void;
  connecting: boolean;
  connect: () => void;
  ports: () => void;
  dark: boolean;
  toggleDark: () => void;
  stop: () => void;
  estop: () => void;
  clearFault: () => void;
};

const tabs = [['trial','试验台'],['experiments','标准试验库'],['device','设备与管理']] as const;

export function TopNav(p:Props) {
  const {state:s} = p.session;
  const [panel, show] = useState<'help'|'scheme'>();
  const header = useRef<HTMLElement>(null);
  useEffect(() => {
    const key = (e:KeyboardEvent) => {
      if (e.key === 'F1') { e.preventDefault(); show(v=>v==='help'?undefined:'help'); }
      if (e.key === 'Escape') show(undefined);
    };
    const outside = (e:PointerEvent) => {
      if (!header.current?.contains(e.target as Node)) show(undefined);
    };
    window.addEventListener('keydown',key);
    window.addEventListener('pointerdown',outside);
    return () => {
      window.removeEventListener('keydown',key);
      window.removeEventListener('pointerdown',outside);
    };
  },[]);
  useEffect(()=>show(undefined),[p.tab,p.wizard,s.connectionId]);
  const current = s.connected ? s.transport==='h723-virtual'?'h723-virtual':s.port : p.target;
  const topic = p.wizard?'calibration':p.tab==='device'?p.deviceTab:p.tab;
  const hasFault = s.connected && (
    (!!s.latest?.fault && s.latest.fault !== 'None' && s.latest.fault !== '无故障' && s.latest.fault !== '0') ||
    /故障|急停|ESTOP|FAULT/i.test(s.status || '') ||
    /故障|急停|ESTOP|FAULT/i.test(s.motionBlock || '')
  );
  return <header className="workbench-toolbar" ref={header}>
    <div className="nav-track">
      <strong className="mw-brand" title={'MotorWorkbench v'+s.version}><Activity size={21}/> MotorWorkbench</strong>
      <nav aria-label="主导航">{tabs.map(([key,name])=>
        <button key={key} aria-current={!p.wizard&&p.tab===key?'page':undefined}
          onClick={()=>{show(undefined);p.navigate(key)}}>{name}</button>)}</nav>
      <SchemePopover session={p.session} wizard={p.wizard} select={p.selectPreset}
        open={panel==='scheme'} show={v=>show(v?'scheme':undefined)}/>
      <div className="connection-pill" title={s.connected?s.port+' · FW '+s.firmware+' · '+s.periodMs+' ms':'未连接'}>
        <i className={s.connected?'is-ready':''}/>
        <select aria-label="连接目标" disabled={s.connected||p.connecting} value={current}
          onChange={e=>p.setTarget(e.target.value)}>
          <option value="h723-virtual">虚拟 H723</option>
          {Array.from(new Set([...s.ports,...(current&&current!=='h723-virtual'?[current]:[])])).map(port=>
            <option key={port}>{port}</option>)}
        </select>
        {!s.connected&&<button title="刷新串口" onClick={p.ports}><RefreshCw size={13}/></button>}
        <button disabled={p.connecting} onClick={p.connect}>{p.connecting?'连接中…':s.connected?'断开':'连接'}</button>
      </div>
      <button className="nav-icon" title="帮助 (F1)" aria-label="帮助" onClick={()=>show(panel==='help'?undefined:'help')}>?</button>
      <button className="nav-icon" onClick={p.toggleDark} title={p.dark?'切换浅色外观':'切换深色示波器外观'}>
        {p.dark?<Sun size={16}/>:<Moon size={16}/>}
      </button>
    </div>
    {panel==='help'&&<HelpPanel topic={topic} close={()=>show(undefined)}/>}
    {(s.running||s.calibrating||s.debugging)&&<button className="studio-btn px-3 py-2" onClick={p.stop}>停止</button>}
    {hasFault&&<button className="px-3 py-2 rounded-lg text-xs font-semibold flex items-center gap-1.5 shrink-0"
      style={{background:'#f59e0b',color:'#111827'}} title="清除板卡急停/故障锁存（不离开当前页面）"
      onClick={p.clearFault}><RotateCcw size={14}/> 清除故障</button>}
    <button className="emergency" onClick={p.estop}><OctagonAlert size={16}/> 急停</button>
  </header>;
}
