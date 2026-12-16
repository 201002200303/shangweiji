import {useState} from 'react';
import {api} from '../api';
import {freshName, describeCurve} from '../utils/bench';
import type {BoardParams} from '../types';
import {DeviceOverview} from './DeviceOverview';
import {DeviceSafetyPanel} from './DeviceSafetyPanel';
import {ProductLibrary} from './ProductLibrary';
import {PlanHistory} from './PlanHistory';
import type {DeviceTab, Session} from './session';

type Props = {
  session:Session;
  tab:DeviceTab;
  navigate:(tab:DeviceTab)=>void;
  reference?:{p:BoardParams;title:string};
};

export function DeviceHub({session,tab,navigate,reference}:Props) {
  const {state, params, preset, busy, refresh, setup, notify} = session;
  return <div className="h-full flex flex-col">
    <nav className="device-tabs" aria-label="设备与管理">
      {([['device','设备与保护'],['products','产品库'],['plans','方案管理']] as const).map(([key,name])=>
        <button key={key} aria-current={tab===key?'page':undefined} onClick={()=>navigate(key)}>{name}</button>)}
    </nav>
    <div className="flex-1 min-h-0">
      {tab==='products'?<ProductLibrary disabled={busy||!session.bench} refresh={refresh} select={product=>setup({start:1,product})}/>:
        tab==='plans'?<SchemeManager session={session} key={preset?.name}/>:<DeviceSafetyPanel
          state={state} params={params} reference={reference?.p} paramsLoading={session.loading}
          paramsError={session.error||''} onRefreshParams={session.refreshBoard} savingSafety={session.applying}
          onSaveSafety={session.commit} onToast={notify}
          overview={<DeviceOverview state={state} params={params} preset={preset}
            reference={reference?.p} referenceName={reference?.title||'首次读回 RAM'}/>}/>}
    </div>
  </div>;
}

function SchemeManager({session}:{session:Session}) {
  const {preset, presets, refresh, notify} = session;
  const [action, choose]=useState<'copy'|'delete'>();
  const [name, rename]=useState('');
  const [waiting, wait]=useState(false);
  const disabled=session.busy||waiting;
  const duplicate=presets.some(p=>p.name.toLowerCase()===name.trim().toLowerCase());
  async function confirm() {
    if (!preset||!action) return;
    wait(true);
    try {
      if (action==='delete') await api.deletePreset(preset.name);
      else await api.savePreset({...preset,source:'local',sourceName:preset.name,name:name.trim()});
      choose(undefined);
      await refresh();
      notify(action==='delete'?'方案已删除，可从历史版本恢复':'已另存并启用，板卡未改动');
    } catch(e:any) {notify(e.message,true)} finally {wait(false)}
  }
  return <div className="h-full overflow-auto p-6">
    <section className="mw-panel max-w-3xl mx-auto">
      <div className="mw-row"><h2>本机方案 · {presets.length}</h2>
        <button disabled={disabled||!session.bench} className="studio-btn-primary px-4 py-2"
          onClick={()=>session.setup({start:1})}>+ 新建装夹</button></div>
      <p>点击顶栏方案名切换装夹。另存和恢复都会建立独立方案，保留原记录。</p>
      {preset&&<div className="mw-row hairline-t pt-4">
        <div><h3>{preset.name}</h3><p>{describeCurve(preset.feedforward)} · {preset.updatedAt}</p><p>{preset.note}</p></div>
        <div className="flex gap-2">
          <button disabled={disabled} className="studio-btn px-3 py-2" onClick={()=>{rename(freshName(presets,preset.name+' 副本'));choose('copy')}}>另存为</button>
          <button disabled={disabled} className="studio-btn px-3 py-2" onClick={()=>choose('delete')}>删除</button>
        </div>
      </div>}
      {action&&<div className="flex gap-3 items-center flex-wrap">
        {action==='copy'?<><input aria-label="副本名称" className="studio-input p-2" value={name} onChange={e=>rename(e.target.value)}/>
          {duplicate&&<span>名称已存在</span>}</>:<span>删除「{preset?.name}」？</span>}
        <button className="studio-btn p-2" disabled={disabled||action==='copy'&&(!name.trim()||duplicate)} onClick={confirm}>
          {action==='copy'?'保存副本':'确认删除'}</button>
        <button disabled={waiting} onClick={()=>choose(undefined)}>取消</button>
      </div>}
      <div className="flex flex-wrap hairline-t pt-4"><PlanHistory presets={presets} disabled={disabled} refresh={refresh} notify={notify}/></div>
    </section>
  </div>;
}
