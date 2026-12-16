import {SettingsDiff} from './DeviceOverview';
import React,{useState} from 'react';
import {Cpu} from 'lucide-react';
import type {BoardParams,BenchPreset,SafetyParamsPatch} from '../types';
import {describeCurve,ffKey,presetPatch} from '../utils/bench';

export type SettingsPatch=SafetyParamsPatch & Partial<Pick<BoardParams,'feedforward'|'dynDecimals'>>;
export type CommitSettings=(patch:SettingsPatch,operation?:'apply'|'defaults'|'restore')=>Promise<boolean>;
type Props={params:BoardParams|null;busy:boolean;commit:CommitSettings};
const V=(v:number)=>v?v/1000+' V':'沿用量程';
const curve=(p:BoardParams['feedforward'])=>p.map(pt=>pt.mv/1000+' V / '+pt.torqueMnm/1000+' N·m').join('　')||'空表';

export function RunningSettings({params,preset,busy,commit,refresh,error,open,show}:Props & {
  preset?:BenchPreset;refresh:()=>void;error?:string;open:boolean;show:(open:boolean)=>void
}){
  const [limits,include]=useState(false);
  const [clear,allowClear]=useState(false);
  const patch=preset?presetPatch(preset):null;
  const same=!!params&&!!preset&&ffKey(params.feedforward)===ffKey(preset.feedforward);
  return <>
    <button className="studio-btn flex gap-1 items-center px-2 py-1 text-[11px]" data-params-ready={!!params}
      title="对照本机方案和板卡 RAM 运行参数" onClick={()=>{include(false);allowClear(false);show(!open)}}>
      <Cpu size={13}/>{!params||!preset?'运行值':same?'曲线一致':'曲线不同'}
    </button>
    {open&&<aside role="dialog" aria-label="运行参数" className="work-panel space-y-3">
      <div className="flex justify-between items-center"><b className="text-sm">板卡运行参数</b><button className="studio-btn px-2 py-1" onClick={()=>show(false)}>关闭</button></div>
      <p>本机方案　{preset?.name||'未选用'}</p>
      {params?<>
        <table className="w-full text-right tabular-nums leading-7"><thead><tr><th/><th>当前 RAM</th><th>本机方案</th></tr></thead><tbody>
          <tr><td className="text-left">制动曲线</td><td>{describeCurve(params.feedforward)}</td><td>{preset?describeCurve(preset.feedforward):'—'}</td></tr>
          <tr><td className="text-left">相电流上限</td><td>{params.motorLimitMa/1000} A</td><td>{patch?patch.motorLimitMa/1000+' A':'—'}</td></tr>
          <tr><td className="text-left">OUT1 上限</td><td>{V(params.dacLimitMv)}</td><td>{patch?V(patch.dacLimitMv):'—'}</td></tr>
        </tbody></table>
        <details><summary className="cursor-pointer">逐点对照</summary>
          <p>板卡　{curve(params.feedforward)}</p><p>方案　{preset?curve(preset.feedforward):'—'}</p>
        </details>
        {preset?.calFit?.virtual&&<p className="text-amber-600">此方案来自虚拟台架，仅供演练。</p>}
        {preset&&<>
          <label className="flex items-center gap-2"><input type="checkbox" checked={limits} onChange={e=>include(e.target.checked)}/>同时应用方案的两项上限</label>
          {!preset.feedforward.length&&<label className="flex items-center gap-2"><input type="checkbox" checked={clear} onChange={e=>allowClear(e.target.checked)}/>用空表清除运行曲线</label>}
        </>}
        <p className="text-[11px]" style={{color:'var(--muted)'}}>仅本次通电有效。上电默认值在「设备与安全」中单独保存。</p>
      </>:<p>{error||'连接后读取板卡运行值'}</p>}
      <div className="flex flex-wrap gap-2">
        <button className="studio-btn-primary px-3 py-2" disabled={!params||!preset||busy||(!preset.feedforward.length&&!clear)}
          onClick={()=>patch&&commit(limits?patch:{feedforward:patch.feedforward})}>{limits?'临时应用曲线和上限':'临时应用曲线'}</button>
        <button disabled={busy} className="studio-btn px-3" onClick={refresh}>刷新读值</button>
        {params?.undo&&<button className="studio-btn px-2" disabled={busy} title={'撤销后 · '+describeCurve(params.undo.feedforward)+' · '+params.undo.motorLimitMa/1000+' A · '+V(params.undo.dacLimitMv)}
            onClick={()=>commit({},'restore')}>撤销上次应用</button>}
      </div>
    </aside>}
  </>
}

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
