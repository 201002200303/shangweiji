import {req} from '../api';

// WebView's local origin port changes each start. Keep user choices in the desktop profile.
let data:Record<string,unknown>={};
let loaded=false, pending=false, writing=false;
let lastError='';
const listeners=new Set<()=>void>();
function status(message:string){
  lastError=message;
  listeners.forEach(notify=>notify());
}
export const workspace={
  async open(){
    try{
      const saved=await req<{values:Record<string,unknown>}>('/api/workspace');
      data=saved.values||{};
      loaded=true;
      status('');
    }catch{status('偏好读取失败，保留原设置')}
  },
  get<T>(key:string,fallback:T):T{
    const value=data[key];
    return value!=null&&typeof value===typeof fallback?value as T:fallback;
  },
  set(key:string,value:unknown){
    if(JSON.stringify(data[key])===JSON.stringify(value))return;
    data[key]=value;
    pending=true;
    void flush();
  },
  subscribe(fn:()=>void){listeners.add(fn);return ()=>{listeners.delete(fn)}},
  error:()=>lastError,
  retry:async()=>{if(!loaded){const edits=data;await workspace.open();data={...data,...edits}}await flush()}
};
async function flush(){
  if(!loaded||writing)return;
  writing=true;
  try{
    while(pending){
      pending=false;
      await req('/api/workspace',{method:'POST',body:JSON.stringify(data)});
    }
    status('');
  }catch{pending=true;status('偏好未保存')}
  finally{writing=false}
}
