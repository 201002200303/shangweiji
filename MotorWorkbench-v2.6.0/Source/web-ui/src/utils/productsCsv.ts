// CSV is a transport for the same nominal-specification schema as JSON.
const columns=['id','kind','model','gearRatio','ratedTorqueNm','peakTorqueNm','ktNmPerA','ratedCurrentA','peakCurrentA','canAngleAlreadyDivided','dataSource'];
const aliases:Record<string,string>={'规格编号':'id','类别':'kind','型号':'model','减速比':'gearRatio','额定扭矩 N·m':'ratedTorqueNm','额定堵转 N·m':'ratedTorqueNm','峰值扭矩 N·m':'peakTorqueNm','标称系数 N·m/A':'ktNmPerA','额定相电流 A':'ratedCurrentA','峰值相电流 A':'peakCurrentA','角度已折算':'canAngleAlreadyDivided','资料来源':'dataSource'};
export const template='data:text/csv;charset=utf-8,'+encodeURIComponent('\uFEFF'+columns.join(',')+'\r\n');
export function productsCsv(text:string){
  const rows:string[][]=[];
  let row:string[]=[],field='',quoted=false;
  text=text.replace(/^\uFEFF/,'').replace(/\r\n?/g,'\n')+'\n';
  for(let i=0;i<text.length;i++){
    const c=text[i];
    if(c==='"'){
      if(quoted&&text[i+1]==='"'){field+='"';i++}else quoted=!quoted;
    }else if(!quoted&&(c===','||c==='\n')){
      row.push(field.trim());field='';
      if(c==='\n'){if(row.some(Boolean))rows.push(row);row=[]}
    }else field+=c;
  }
  if(quoted)throw Error('CSV 引号未闭合');
  const header=(rows.shift()||[]).map(k=>Object.prototype.hasOwnProperty.call(aliases,k)?aliases[k]:k);
  if(header.some(k=>!columns.includes(k))||new Set(header).size!==header.length)throw Error('存在未知或重复列，请下载模板核对字段和单位。');
  return rows.map((cells,i)=>{
    if(cells.length!==header.length)throw Error('CSV 第 '+(i+2)+' 行列数不符');
    const item:Record<string,string|boolean|number>={};
    cells.forEach((v,j)=>{
      if(!v)return;
      const k=header[j];
      if(k==='kind')item[k]=v==='关节模组'?'module':v==='齿轮箱'?'gearbox':v;
      else if(k==='canAngleAlreadyDivided'){
        if(!/^(true|false|1|0|是|否)$/i.test(v))throw Error('请核对角度已折算列');
        item[k]=/^(true|1|是)$/i.test(v);
      }else if(['id','model','dataSource'].includes(k))item[k]=v;
      else{
        if(!Number.isFinite(Number(v)))throw Error('CSV 第 '+(i+2)+' 行 '+k+' 需为数值');
        item[k]=Number(v);
      }
    });
    return item;
  });
}
