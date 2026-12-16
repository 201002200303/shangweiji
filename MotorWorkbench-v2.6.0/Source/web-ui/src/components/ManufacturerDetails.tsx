import React from 'react';
import type {FactoryReference} from '../utils/catalog';

const muted={color:'var(--muted)'};
export function ManufacturerDetails({info:s}:{info:FactoryReference}){
  const dimensions=[
    ['额定电压',s.voltageV+' V'],['额定母线电流',s.busCurrentA+' A'],['额定输入功率',s.inputW+' W'],
    ['峰值转速',s.peakRpm+' rpm'],['外径',s.diameterMm+' mm'],
    ...(s.boreMm!=null?[['中空孔直径',s.boreMm+' mm']]:[]),
    ...(s.thicknessMm!=null?[[s.withoutConnectorMm!=null?'厚度 · 带接口':'厚度',s.thicknessMm+' mm']]:[]),
    ...(s.withoutConnectorMm!=null?[['厚度 · 不带接口',s.withoutConnectorMm+' mm']]:[]),
    ...(s.weightG?[['质量',s.weightG.replace(' 估算','')+' g'+(s.weightG.includes('估算')?'（估算）':'')]]:[]),
    ['手册背隙',s.backlash+(s.backlash.endsWith('″')?'（角秒）':'（角分）')]
  ];
  return <div className="space-y-3 leading-5" data-reference={s.productId}>
    <details>
      <summary className="font-medium cursor-pointer">电气与机械参数</summary>
      <dl className="mt-2 space-y-1.5 tabular-nums">
        {dimensions.map(([k,v])=><div key={k} className="flex justify-between gap-2"><dt style={muted}>{k}</dt><dd>{v}</dd></div>)}
      </dl>
      {!s.weightG&&<p className="mt-2" style={muted}>选择安装款后查看对应厚度与质量。</p>}
    </details>
    <details>
      <summary className="font-medium cursor-pointer">资料核对{s.review&&!s.discontinued?' · 存在差异':''}</summary>
      <p className="mt-2" style={muted}>官网核对{s.siteCompared?'型号、堵转扭矩、峰值、转速与外形':'型号，参数取手册性能表'}。温升表见 PDF 第 {s.thermalPage} 页。</p>
      {s.variant&&<p style={muted}>各安装款共用基础型号的性能表。</p>}
      {s.review&&<p className="mt-2 text-amber-600">{s.review}。保留性能表原值。</p>}
      <p className="mt-2 break-all select-text" style={muted}>www.encos.cn/productinfo/{s.productId}.html</p>
    </details>
  </div>
}
