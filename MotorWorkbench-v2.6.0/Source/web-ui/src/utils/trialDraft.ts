import type {Bench} from '../components/Bench';
export type InputValues=Record<string,string>;
export interface ReusableTrial {values:InputValues;bench?:Bench;manual:string[];runId:string;timestamp:string}
export const repeatKey=(digest:string,preset:string,fixture:string,mode:string,source:string)=>
  'repeat:'+JSON.stringify([digest,preset,fixture,mode,source]);

export function rememberTrial(values:InputValues,bench:Bench|undefined,manual:string[],runId:string):ReusableTrial{
  const copy={...values};
  // Do not persist the next specimen or any action state.
  if('sample' in copy)copy.sample='';
  return {values:copy,bench,manual:manual.filter(k=>k!=='sample'),runId,timestamp:new Date().toLocaleString()};
}

export function mergeSuggestions(values:InputValues,suggested:Record<string,number|string|null|undefined>,protectedFields:string[],onlyGains=false){
  const next={...values},filled:string[]=[],kept:string[]=[],missing:string[]=[];
  for(const [key,n] of Object.entries(suggested)){
    if(!(key in values)||onlyGains&&!['ff','kp','ki','integral','slew'].includes(key))continue;
    if(protectedFields.includes(key)&&values[key].trim()){kept.push(key);continue}
    if(n==null){missing.push(key);continue}
    const value=typeof n==='string'?n:String(Number(n.toPrecision(10)));
    if(value!==next[key])filled.push(key);
    next[key]=value;
  }
  return {next,filled,kept,missing};
}
