import type {Module} from '../components/Bench';

// Published data that is not used as a control gain or a device limit.
export interface FactoryReference {
  baseModel:string; series:string; variant:string; edition:string; productId:string;
  pdfPage:number; thermalPage:number; siteCompared:boolean; discontinued:boolean; review:string;
  thermalStallNm:number; thermalRotationNm:number;
  voltageV:number; busCurrentA:number; inputW:number; ratedRpm:number; rotationNm:number; peakRpm:number;
  diameterMm:number; boreMm:number|null; thicknessMm:number|null; withoutConnectorMm:number|null;
  weightG:string|null; backlash:string;
}

export function filterModels(rows:Module[],type:string,series:string,stars:string[],search:string){
  const tokens=search.trim().toLowerCase().split(/\s+/);
  return rows.filter(p=>{
    if(type!=='all'&&type!==p.kind&&!(type==='favorites'&&stars.includes(p.id)))return false;
    const c=p.catalog;
    if(series&&series!==c?.series)return false;
    const text=[p.id,p.model,p.dataSource,c?.series,c?.variant&&c.variant+'款',c?.discontinued?'已停产':''].join(' ').toLowerCase();
    return tokens.every(q=>text.includes(q));
  });
}
export function familyOf(rows:Module[],model:Module){
  return model.catalog?rows.filter(x=>x.catalog?.baseModel===model.catalog?.baseModel):[];
}
export function productName(p:Module){
  return p.model + (p.catalog?.discontinued?' · 已停产':'');
}
