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

export function fixtureOptions(modules:Module[]){
  const products=modules.filter(p=>p.id!=='custom');
  const names=new Set<string>(),duplicates=new Set<string>();
  for(const p of products){
    if(names.has(p.model))duplicates.add(p.model);
    names.add(p.model);
  }
  return products.map(p=>{
    const ratio=p.gearRatio;
    const series=p.catalog?.series||(p.kind==='gearbox'?'齿轮箱':'模组');
    return {
      value:p.id,kind:p.kind,
      label:productName(p)+(duplicates.has(p.model)?' · '+p.id:''),
      detail:series+(ratio!=null?' · '+ratio+':1':''),
      keywords:[p.catalog?.baseModel,p.catalog?.variant&&p.catalog.variant+'款',
        p.catalog&&'ENCOS',ratio!=null?'减速比'+ratio+' ×'+ratio:''].join(' ')
    };
  });
}
