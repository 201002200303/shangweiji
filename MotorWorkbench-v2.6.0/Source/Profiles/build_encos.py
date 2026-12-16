"""Rebuild the ENCOS v2.8.0 catalog offline from the two pinned manuals and web facts.
Usage: python build_encos.py MANUAL_DIRECTORY OUTPUT_DIRECTORY [--individual DIRECTORY]
Requires pypdfium2 and pdfplumber. No device access. Use a staging directory and review the diff.
"""
import argparse
import csv
import hashlib
import json
import re
from collections import Counter
from pathlib import Path

import pdfplumber
import pypdfium2 as pdfium

SOURCES = [
    ("第一代", "V3.19EAP", "a49e5fad6efa38d23644a62521b0aa8422a40bf5165c0067f5dcb82912df9081", 29),
    ("第二代", "V1.7EAP", "81b4e95b3eb40327b136c36377c21bd243a474c11def964f6fcf6c505cfbe0a6", 11),
]
CATEGORIES = {"3203095":"一代行星", "3203096":"一代行星中空", "3203097":"一代谐波", "3261033":"二代行星"}
# Match labels and units, never infer torque from current or the digits in the name.
FIELDS = {
    "gearRatio": ("减速比", ""),
    "ratedTorqueNm": ("额定堵转扭矩(0RPM)", "Nm"),
    "peakTorqueNm": ("峰值扭矩(", "Nm"),
    "ratedCurrentA": ("额定相电流", "A"),
    "peakCurrentA": ("峰值相电流", "A"),
    "ktNmPerA": ("扭矩常数", "Nm/A"),
    "voltageV": ("额定电压", "V"),
    "busCurrentA": ("额定母线电流", "A"),
    "inputW": ("额定输入功率", "W"),
    "ratedRpm": ("额定转速", "RPM"),
    "rotationNm": ("额定转动扭矩", "Nm"),
    "peakRpm": ("峰值转速", "RPM"),
}
MODEL = r"EC-A[0-9A-Z.-]+"

def require(test, *detail):
    if not test:
        raise ValueError(detail)

def number(s):
    v = float(s)
    require(0 < v < float("inf"), s)
    return int(v) if v.is_integer() else v

def parse_fields(text, model):
    lines = [re.sub(r"\s", "", line) for line in text.splitlines()]
    require(model+"性能参数" in lines, model, "table header")
    out = {}
    for key,(label,unit) in FIELDS.items():
        rows = [line for line in lines if line.startswith(label)]
        require(len(rows)==1, model, label, rows)
        m = re.search(r"\)"+re.escape(unit)+r"([0-9.]+)$",rows[0])
        require(m,model,rows)
        out[key]=number(m[1])
    require("额定转动扭矩("+str(out["ratedRpm"])+"RPM)" in "".join(lines),model,"speed")
    require(out["peakTorqueNm"] >= max(out["ratedTorqueNm"],out["rotationNm"]) and
            out["peakCurrentA"] >= out["ratedCurrentA"] and out["peakRpm"] >= out["ratedRpm"],model,"range")
    require(number(re.search(r"-([0-9.]+)[HB]*$",model)[1])==out["gearRatio"],model,"ratio")
    return out

def load_pages(file):
    with pdfium.PdfDocument(file) as pdf:
        return [page.get_textpage().get_text_bounded().replace("\r","") for page in pdf]

def geometry(text,second):
    backlash=re.search(r"减速器背隙.*?\) (Arcmin|Arcsec) (≤?)([0-9.]+)",text,re.I)
    require(backlash, "backlash", text[:70])
    unit=backlash[1].lower()
    back=backlash[2]+backlash[3]+("″" if unit=="arcsec" else "′")
    bore=re.search(r"中空孔直径.*?\) mm ([0-9.]+)",text)
    specs={"backlash":back,"boreMm":number(bore[1]) if bore else None}
    if not second:
        diam,thick=re.search(r"电机尺寸.*?\) mm ([0-9.]+)×([0-9.]+)",text).groups()
        mass=re.search(r"电机重量.*? g ([0-9.~]+)",text)[1]
        return {**specs,"diameterMm":number(diam)},{"":(mass,number(thick),None)}
    weights={code:value+(" 估算" if est else "") for value,code,est in
             re.findall(r"([0-9.]+)（([ABC]) 款(估算值)?）",text)}
    dims=re.findall(r"([0-9.]+)×([0-9.]+)（带电源接口）/\s*([0-9.]+)×([0-9.]+)（不带电源接口）（([ABC]) 款）",text)
    require(len(dims)==len(weights) and list(weights) in [list("AB"),list("ABC")],text[:70],dims,weights)
    variants={}
    for diameter,thick,diameter2,short,code in dims:
        require(diameter==diameter2==dims[0][0] and code not in variants,code,dims)
        variants[code]=(weights[code],number(thick),number(short))
    return {**specs,"diameterMm":number(dims[0][0])},variants

def compare_site(facts, spec, sizes):
    diffs=[]
    if 'stall' in facts:
        for key,value in [('stall',spec['ratedTorqueNm']),('peak',spec['peakTorqueNm']),
                          ('maxRpm',spec['peakRpm']),('diameter',spec['diameterMm']),
                          ('width',[v[1] for v in sizes.values()]),('mass',[v[0].split()[0] for v in sizes.values()])]:
            raw=facts[key]
            if key=='width':
                raw=[number(x) for x in raw]
            if raw!=value:
                diffs.append(f'{key} 官网 {raw} / 手册 {value}')
    return diffs

def make(manual_dir, individual=None):
    site=json.loads(Path(__file__).with_name('encos-web.json').read_text(encoding='utf8'))
    details=site['details']
    catalog,seen,notes=[],set(),[]
    series_count=Counter()
    for gen,version,sha,count in SOURCES:
        second=gen=="第二代"
        path=manual_dir/f"ENCOS{gen}关节数据手册-{version}.pdf"
        require(hashlib.sha256(path.read_bytes()).hexdigest()==sha,"review new manual first",path)
        pages=load_pages(path)
        toc=set(re.findall(MODEL,''.join(pages[1:3])))
        tables=[(i,t) for i,t in enumerate(pages,1) if "性能参数" in t and "额定电压" in t]
        require(len(toc)==len(tables)==count,gen,len(toc),len(tables))
        with pdfplumber.open(path) as independent:
            for i,text in tables:
                model=re.search(MODEL,text)[0]
                require(model in toc and model not in seen and model in details,model)
                seen.add(model)
                spec=parse_fields(text,model)
                check=parse_fields(independent.pages[i-1].extract_text(),model)
                require(spec==check,model,spec,check)
                if individual and (individual/(model+"数据手册.pdf")).exists():
                    single=load_pages(individual/(model+"数据手册.pdf"))
                    matches=[p for p in single if '额定电压' in p]
                    require(len(matches)==1 and parse_fields(matches[0],model)==spec,model,'standalone manual')
                    print('standalone OK',model)
                series='3261033' if second else '3203095' if i<63 else '3203096' if i<139 else '3203097'
                series_count[series]+=1
                facts=details[model]
                require(facts.get("categoryId",series)==series,model,'category')
                extra,sizes=geometry(text,second)
                issues=compare_site(facts,{**spec,**extra},sizes)
                # Compare both temperature tables within the same chapter, at the specified speed.
                j,heating=next((j,t) for j,t in enumerate(pages[i:i+5],i+1) if '可持续' in t)
                require(model in heating,model,j)
                levels=[number(x) for x in re.findall(r"([0-9.]+)\s*可持续使\s*用",heating)]
                require(len(levels)==2,model,levels)
                for label,declared,trial in [('堵转',spec['ratedTorqueNm'],levels[0]),('转动',spec['rotationNm'],levels[1])]:
                    if declared!=trial:
                        issues.append(f"{label}性能表 {declared}、温升表 {trial} N·m（PDF 第 {j} 页）")
                calc=round(spec['voltageV']*spec['busCurrentA'],6)
                if abs(calc-spec['inputW'])>0.05:
                    issues.append(f"手册输入功率 {spec['inputW']} W，电压乘母线电流为 {calc:g} W")
                if facts.get('discontinued'):
                    issues.append('官网标注已停产，保留历史选型')
                if issues:notes.append((model,issues))
                common={k:spec.pop(k) for k in list(FIELDS)[:6]}
                additional={**spec,**extra,'baseModel':model,'series':CATEGORIES[series],
                    'edition':version,'pdfPage':i,'thermalPage':j,'thermalStallNm':levels[0],
                    'thermalRotationNm':levels[1],'productId':facts['productId'],
                    'siteCompared':'stall' in facts,'discontinued':facts.get('discontinued',False),
                    'review':'。'.join(issues)}
                for variant,(mass,thick,short) in ({'':(None,None,None),**sizes} if second else sizes).items():
                    display=model+('-'+variant if variant else '')
                    data={**additional,'variant':variant,'weightG':mass,'thicknessMm':thick,'withoutConnectorMm':short}
                    origin=f"ENCOS {gen} {version} · PDF 第 {i} 页"
                    catalog.append(dict(id=display.lower(),model=display,**common,measuredKtNmPerA=None,
                                        canAngleAlreadyDivided=True,dataSource=origin,catalog=data))
    require(series_count==Counter(site['categories']) and seen==set(details),series_count,seen^set(details))
    require(len({p['id'] for p in catalog})==len(catalog)==68,'check model/variant list')
    for m,d in notes:print(m,' / '.join(d))
    print('models',len(seen),'rows',len(catalog),'website numeric',sum('stall'in f for f in details.values()))
    return catalog

def write(catalog,out):
    out.mkdir(parents=True,exist_ok=True)
    custom=dict(id='custom',model='自定义模组',gearRatio=1,ratedTorqueNm=None,peakTorqueNm=None,
                ratedCurrentA=None,peakCurrentA=None,ktNmPerA=None,measuredKtNmPerA=None,
                canAngleAlreadyDivided=True,dataSource='手动填写，缺项请实测')
    (out/'joint-modules.json').write_text(json.dumps(catalog+[custom],ensure_ascii=False,indent=2)+'\n',encoding='utf8')
    with (out/'ENCOS-catalog.csv').open('w',encoding='utf-8-sig',newline='') as f:
        csvout=csv.writer(f)
        csvout.writerow(['系列','型号','基础型号','款型','减速比','额定堵转 N·m','转动转速 rpm','额定转动 N·m','峰值 N·m',
                         '额定相电流 A','峰值相电流 A','扭矩常数 N·m/A','额定电压 V','额定母线 A','输入 W','峰值转速 rpm',
                         '外径 mm','厚度 mm（二代带接口）','不带接口厚度 mm','中空孔 mm','质量 g','手册背隙（′角分 ″角秒）',
                         '温升表堵转 N·m','温升表转动 N·m','手册版次','PDF性能页','PDF温升页','官网产品页','官网对照范围','核对说明'])
        for p in catalog:
            s=p['catalog']
            csvout.writerow([s['series'],p['model'],s['baseModel'],s['variant'],p['gearRatio'],p['ratedTorqueNm'],s['ratedRpm'],
                             s['rotationNm'],p['peakTorqueNm'],p['ratedCurrentA'],p['peakCurrentA'],p['ktNmPerA'],s['voltageV'],
                             s['busCurrentA'],s['inputW'],s['peakRpm'],s['diameterMm'],s['thicknessMm'],s['withoutConnectorMm'],
                             s['boreMm'],s['weightG'],s['backlash'],s['thermalStallNm'],s['thermalRotationNm'],s['edition'],
                             s['pdfPage'],s['thermalPage'],'https://www.encos.cn/productinfo/'+s['productId']+'.html',
                             '基础型号及分类参数' if s['siteCompared'] else '仅基础型号','。'.join(filter(None,[s['review'],
                             '电气参数沿用系列共用表' if s['variant'] else '']))])
if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('manuals',type=Path)
    parser.add_argument('out',type=Path)
    parser.add_argument('--individual',type=Path)
    args=parser.parse_args()
    write(make(args.manuals,args.individual),args.out)
