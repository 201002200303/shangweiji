import React, { useEffect, useMemo, useRef, useState } from 'react';
import { NumericInput } from './NumericInput';
import uPlot from 'uplot';
import {workspace} from '../utils/workspace';
import {CommitSettings} from './BoardSettings';
import {PlanHistory} from './PlanHistory';
import { api } from '../api';
import { AppState, BenchPreset, BoardParams, CurveSource } from '../types';
import { CheckCircle2, Play, Square, Save, ChevronDown, ChevronUp } from 'lucide-react';

interface Props {
  state: AppState;
  fixtureKey:string;
  fixtureName:string;
  commit:CommitSettings;
  applying:boolean;
  presets: BenchPreset[];
  params: BoardParams | null;
  dark: boolean;
  onRefreshPresets: () => void;
  onRefreshParams: () => void;
  onToast: (msg: string, isError?: boolean) => void;
}

import { currentCheck, describeCurve, ffKey, freshName, selectedCurve } from '../utils/bench';

export const CalibrationWizard: React.FC<Props> = ({
  state, presets, params, dark, fixtureKey, fixtureName, commit, applying, onRefreshPresets, onRefreshParams, onToast
}) => {
  const local = presets.find(p => p.name === state.activePreset);
  const [action, setAction] = useState<'new'|'copy'|'delete'>();
  const [newName, setNewName] = useState('');
  const [saving, setSaving] = useState(false);
  const memoryKey='cal:'+JSON.stringify([local?.name||'',fixtureKey]);
  const [previous]=useState(()=>workspace.get<Record<string,any>>(memoryKey,{}));
  const recalled=previous.version===(local?.updatedAt||'')?previous:{};
  const [step, setStep] = useState<1 | 2 | 3>(state.calibrating?2:workspace.get('calStep',1));
  const [zeroDone, setZeroDone] = useState(false);
  const [dynDecimals, setDynDecimals] = useState(params?.dynDecimals ?? local?.dynDecimals ?? 3);
  const [dynSign, setDynSign] = useState(params?.dynSign ?? local?.dynSign ?? 1);
  const [maxTorqueNm,setMaxTorqueNm]=useState<number>(recalled.maxTorqueNm??local?.maxTorqueNm??2.8);
  const [currentA,setCurrentA]=useState<number>(recalled.currentA??local?.maxCurrentA??1);
  const [showAdvanced,setShowAdvanced]=useState<boolean>(workspace.get('calAdvanced',false));
  const [speedRpm,setSpeedRpm]=useState<number>(recalled.speedRpm??local?.speedRpm??20);
  const [maxMv,setMaxMv]=useState<number>(recalled.maxMv??local?.maxMv??6000);
  const [stepMv,setStepMv]=useState<number>(recalled.stepMv??local?.stepMv??500);
  const [bidirectional,setBidirectional]=useState<boolean>(recalled.bidirectional??local?.bidirectional??false);
  const presetName = local?.name || freshName(presets, '台架方案');
  const [presetNote, setPresetNote] = useState(local?.note ?? '');
  const [verifying, setVerifying] = useState<boolean>(false);
  const [verifyTargetNm,setVerifyTargetNm]=useState<number>(recalled.verifyTargetNm??local?.verifyTargetNm??1.5);
  const [test,setTest]=useState(()=>workspace.get('verification:'+fixtureKey,{threeLoads:false,lowNm:.5,middleNm:1,timeoutS:15}));
  useEffect(()=>{workspace.set('verification:'+fixtureKey,test)},[test,fixtureKey]);
  useEffect(()=>{
    workspace.set('calStep',step);
    workspace.set('calAdvanced',showAdvanced);
  },[step,showAdvanced]);
  useEffect(()=>{
    if(fixtureKey)workspace.set(memoryKey,{version:local?.updatedAt||'',maxTorqueNm,currentA,speedRpm,maxMv,stepMv,bidirectional,verifyTargetNm});
  },[memoryKey,fixtureKey,local?.updatedAt,maxTorqueNm,currentA,speedRpm,maxMv,stepMv,bidirectional,verifyTargetNm]);
  const restoreInputs=()=>{
    setMaxTorqueNm(local?.maxTorqueNm??2.8);setCurrentA(local?.maxCurrentA??1);
    setSpeedRpm(local?.speedRpm??20);setMaxMv(local?.maxMv??6000);setStepMv(local?.stepMv??500);
    setBidirectional(local?.bidirectional??false);setVerifyTargetNm(local?.verifyTargetNm??1.5);
  };

  const boardLimitA = params ? params.motorLimitMa / 1000 : null;
  const exceedsBoardLimit = boardLimitA !== null && currentA > boardLimitA + 1e-6;

  const handleRaiseBoardLimit=()=>commit({motorLimitMa:Math.round(currentA*1000)});

  const busy=state.running||state.calibrating||state.debugging||saving||applying;
  const chartRef = useRef<HTMLDivElement>(null);

  useEffect(()=>{sensorEdited.current=false;setZeroDone(false)},[state.connectionId,state.bootId]);
  const sensorChanged=Boolean(params&&(dynSign!==params.dynSign||dynDecimals!==params.dynDecimals));
  const sensorEdited=useRef(false);
  useEffect(()=>{
    if(params&&!sensorEdited.current){setDynDecimals(params.dynDecimals);setDynSign(params.dynSign)}
  },[params,local,state.connectionId,state.bootId]);
  const sensor = {dynDecimals,dynSign,bootId:state.bootId,connectionId:state.connectionId};
  const useReadback = () => {
    if (!params) return;
    sensorEdited.current=false;
    setDynDecimals(params.dynDecimals);
    setDynSign(params.dynSign);
    setZeroDone(false);
  };
  const [effectiveSource,setSelectedSource]=useState<CurveSource>(state.scanCurve?.length||state.calibrating?'scan':'local');
  const lastScanId=useRef(state.scanId);
  useEffect(()=>{
    if (state.scanId && state.scanId!==lastScanId.current) setSelectedSource('scan');
    lastScanId.current=state.scanId;
  },[state.scanId]);

  const draft=selectedCurve(effectiveSource,state,params,local);
  const fit=effectiveSource==='scan'?state.calFit:effectiveSource==='local'?local?.calFit:null;
  const sourceLabel=effectiveSource==='scan'?'本次扫描':effectiveSource==='board'?'板卡运行表':'本机方案';
  const fitLabel=fit?.ktNmPerA!=null?Number(fit.ktNmPerA.toFixed(3))+' N·m/A':'未辨识';
  const activeCurve = useMemo(() => {
    if (effectiveSource === 'scan' && !draft?.length) {
      const dir = state.calPoints[state.calPoints.length - 1]?.dir;
      return state.calPoints.filter(p => p.dir === dir && p.valid !== false).map(p => ({v:p.v,t:p.torqueNm}));
    }
    return (draft || []).map(p=>({v:p.mv/1000,t:p.torqueMnm/1000}));
  }, [effectiveSource, state.calPoints, draft]);

  const slopeInfo = useMemo(() => {
    const valid = activeCurve.filter((p) => p.t > 0.05);
    if (valid.length < 2) return null;
    const dt = valid[valid.length - 1].t - valid[0].t;
    const dv = (valid[valid.length - 1].v - valid[0].v) * 1000;
    return dt > 0.02 && dv > 0 ? Math.round(dv / dt) : null;
  }, [activeCurve]);

  useEffect(() => {
    const el = chartRef.current;
    if (!el||!activeCurve.length) return;
    const xs = activeCurve.map(p=>p.v);
    const ys = activeCurve.map(p=>p.t);
    const axisStroke = dark ? '#707a8d' : '#64748b';
    const gridStroke = dark ? 'rgba(255,255,255,0.06)' : 'rgba(15,23,42,0.07)';
    const u = new uPlot(
      {
        width: Math.max(240, el.clientWidth),
        height: Math.max(185, el.clientHeight - 42),
        scales: { x: { time: false }, y: { auto: true } },
        axes: [
          { stroke: axisStroke, grid: { stroke: gridStroke, dash: [2, 3] }, label: 'OUT1 励磁电压 (V)', font: '10.5px "JetBrains Mono", Consolas, monospace' },
          { stroke: axisStroke, grid: { stroke: gridStroke, dash: [2, 3] }, label: 'DYN-200 扭矩 (N·m)', font: '10.5px "JetBrains Mono", Consolas, monospace', size: 54 }
        ],
        series: [
          { label: 'OUT1', value: (_u, v) => (v == null ? '--' : `${v.toFixed(2)} V`) },
          {
            label: '实测扭矩 (N·m)',
            stroke: '#f97316',
            width: 2.2,
            fill: 'rgba(249,115,22,0.09)',
            points: { show: true, size: 6, fill: '#f97316', stroke: dark ? '#0b0d12' : '#ffffff', width: 1.5 },
            value: (_u, v) => (v == null ? '--' : `${v.toFixed(3)} N·m`)
          }
        ]
      },
      [xs, ys],
      el
    );
    const ro = new ResizeObserver(() => {
      if (chartRef.current) u.setSize({ width: Math.max(240, chartRef.current.clientWidth), height: Math.max(185, chartRef.current.clientHeight - 42) });
    });
    ro.observe(el);
    return () => { ro.disconnect(); u.destroy(); };
  }, [activeCurve, dark]);

  const handleApplyDecimals = (dec:number) => {sensorEdited.current=true;setDynDecimals(dec);setZeroDone(false)};
  const handleApplySign = (sign:1|-1) => {sensorEdited.current=true;setDynSign(sign);setZeroDone(false)};
  const verified=state.calVerify;
  const methodMatches=verified?.timeoutS===test.timeoutS && (test.threeLoads?
    verified?.levels?.length===3&&verified.levels[0].targetNm===test.lowNm&&verified.levels[1].targetNm===test.middleNm:
    verified?.levels?.length===1);
  const verifyCurrentMatch = methodMatches && !sensorChanged && currentCheck(state,params,draft,verifyTargetNm,currentA,speedRpm);
  const applySensor=async()=>{
    if(await commit({dynDecimals,dynSign}))sensorEdited.current=false;
  };
  const handleZero = async () => {
    try {
      const r = await api.zeroTorque();
      setZeroDone(true);
      onRefreshParams();
      onToast(`调零完成 · 零偏 ${r.dynZeroMilliNm} mN·m`);
    } catch (e: any) { onToast(e.message, true); }
  };

  const handleStartScan = async () => {
    try {
      await api.startCalibration({ ...sensor, maxTorqueNm, currentA, speedRpm, maxMv, stepMv, bidirectional });
      setSelectedSource("scan");
      onToast('已启动自动扫描，正在绘制特征曲线…');
    } catch (e: any) { onToast(e.message, true); }
  };

  const handleStopScan = async () => {
    try {
      const result = await api.stopCalibration();
      if (result.stopMessage) onToast(result.stopMessage, result.stopResult === 'Unconfirmed');
    } catch (e: any) { onToast(e.message, true); }
  };

  const handleVerify = async () => {
    setVerifying(true);
    try {
      const r=await api.verifyCalibration(verifyTargetNm,currentA,speedRpm,{...sensor,...test});
      const v = r.verify;
      onToast(
        v.passed
          ? `闭环自检通过 · 目标 ${v.targetNm} N·m，实测 ${v.avgMeasuredNm} N·m（误差 ±${v.avgErrorNm} N·m）`
        : v.status||'未通过独立验证',
        !v.passed
      );
    } catch (e: any) { onToast(e.message, true); }
    finally { setVerifying(false); }
  };

  async function handleSavePreset(kind: 'save'|'new'|'copy'){
    const name=kind==='save'?presetName:newName.trim();
    if (!name) return onToast('请填写方案名称',true);
    if (kind!=='save' && presets.some(p=>p.name.toLowerCase()===name.toLowerCase())) return onToast('已有同名方案，请改名或使用保存到本机',true);
    const source=kind==='new'||(effectiveSource==='local'&&!local)?'empty':effectiveSource;
    if (source==='scan'&&(!draft?.length||!state.scanId)) return onToast('请等待本次扫描完成，或选择其他来源',true);
    if (source==='board'&&(!params||!draft)) return onToast('请先读取当前板卡',true);
    const config=(source==='local'?local:params)??local??params;
    setSaving(true);
    try{
      await api.savePreset({
        name,source,sourceName:source==='local'?local?.name:undefined,
        scanId:source==='scan'?state.scanId:undefined,
        ...(source==='board'?{bootId:state.bootId!,connectionId:state.connectionId!}:{}),
        note:kind==='new'?'':presetNote,
        dynDecimals,dynSign,maxTorqueNm,maxCurrentA:currentA,speedRpm,maxMv,stepMv,bidirectional,verifyTargetNm,
        dacLimitMv:config?.dacLimitMv,kpX100:config?.kpX100,kiX100:config?.kiX100,kdX100:config?.kdX100,
        feedforward:source==='empty'?[]:draft,calibrationSource:source==='empty'?'空白方案':sourceLabel,
        calibratedAt:source==='scan'?state.scannedAt:source==='local'?local?.calibratedAt:''
      });
      await onRefreshPresets();
      onToast('已保存到本机 · '+name+' · 板卡未改动');
    }catch(e:any){onToast(e.message,true)}
    finally{setSaving(false)}
  }

  async function remove(){
    if(!local)return;
    setSaving(true);
    try{
      await api.deletePreset(local.name);
      await onRefreshPresets();
      onToast('已删除「'+local.name+'」 · 板卡未改动');
    }catch(e:any){onToast(e.message,true)}
    finally{setSaving(false)}
  }

  return (
    <div className="flex flex-col h-full min-h-0">
      <div className="flex flex-wrap items-center gap-2 px-4 py-2 hairline-b text-xs" style={{background:'var(--surface)'}}>
        <strong className="truncate max-w-[36%]">{local?.name||'未保存的装夹'}</strong>
        {local&&!local.context&&<span className="text-amber-600">旧版方案 · 未绑定装夹</span>}
        <button disabled={busy} className="studio-btn px-2 py-1" onClick={()=>{setAction('new');setNewName(freshName(presets,'台架方案'))}}>新建</button>
        <button disabled={busy} className="studio-btn px-2 py-1" onClick={()=>{setAction('copy');setNewName(freshName(presets,presetName+' 副本'))}}>另存为</button>
        <button disabled={!local||busy} className="studio-btn px-2 py-1" onClick={()=>setAction('delete')}>删除</button>
        <PlanHistory presets={presets} disabled={busy} refresh={onRefreshPresets} notify={onToast}/>
        <button className="studio-btn px-2 py-1" disabled={busy} onClick={restoreInputs}>{local?'恢复方案设置':'恢复默认设置'}</button>
        <span className="ml-auto truncate" style={{color:'var(--muted)'}}>{fixtureName}</span>
      </div>
      {action&&<div className="flex items-center flex-wrap gap-2 px-4 py-2 hairline-b text-xs" style={{background:'var(--elevated)'}}>
        {action==='delete'?<>
          <span>删除「{local?.name}」？可从历史版本恢复。</span>
          <button disabled={busy} className="bg-red-600 px-2 py-1 text-white rounded" onClick={remove}>确认删除</button>
        </>:<>
          <span>{action==='new'?'使用当前装夹和设置，清空曲线和实测值':'另存当前装夹、参数和'+sourceLabel}</span>
          <input aria-label="新方案名称" className="studio-input px-2 py-1" value={newName} onChange={e=>setNewName(e.target.value)}/>
          <button disabled={busy} className="studio-btn-primary px-2 py-1" onClick={()=>handleSavePreset(action)}>保存新方案</button>
        </>}
        <button className="studio-btn px-2 py-1" onClick={()=>setAction(undefined)}>取消</button>
      </div>}

      {/* Edge-to-Edge Split: Left 3-Step Guide + Right Live Curve & Table */}
      <div className="flex-1 min-h-0 flex">
        <aside className="w-[390px] max-w-[51%] shrink-0 hairline-r flex flex-col overflow-y-auto p-4 gap-4" style={{ background: 'var(--chrome)' }}>
          {/* Quiet Stepper */}
          <div className="grid grid-cols-3 p-0.5 rounded-md hairline text-[11.5px]" style={{ background: 'var(--surface-2)' }}>
            {[
              { id: 1, title: '1 · 空载调零' },
              { id: 2, title: '2 · 自动扫点' },
              { id: 3, title: '3 · 自检保存' }
            ].map((s) => (
              <button
                key={s.id}
                onClick={() => setStep(s.id as 1 | 2 | 3)}
                className="py-1.5 rounded transition-colors duration-75"
                style={{
                  background: step === s.id ? 'var(--elevated)' : 'transparent',
                  color: step === s.id ? 'var(--ink)' : 'var(--muted)',
                  fontWeight: step === s.id ? 600 : 400
                }}
              >
                {s.title}
              </button>
            ))}
          </div>

          {step === 1 && (
            <div className="space-y-4">
              <div>
                <h3 className="text-[14px] font-semibold">空载核对与 DYN-200 调零</h3>
                <p className="text-[12px] mt-1 leading-relaxed" style={{ color: 'var(--muted)' }}>
                  对照表头选择小数位和方向，修改后先写板再调零。确认制动器无励磁且联轴器静止。
                </p>
              </div>

              <div className="p-3.5 rounded-lg hairline flex items-center justify-between" style={{ background: 'var(--surface)' }}>
                <div>
                  <div className="text-[11px]" style={{ color: 'var(--muted)' }}>DYN-200 实时示数</div>
                  <div className="text-2xl font-semibold tabular mt-0.5">
                    {state.latest?.torque != null ? state.latest.torque.toFixed(3) : '—'}
                    <span className="text-xs font-normal ml-1.5" style={{ color: 'var(--muted)' }}>N·m</span>
                  </div>
                </div>
                {zeroDone && (
                  <span className="inline-flex items-center gap-1 text-xs font-medium text-emerald-500">
                    <CheckCircle2 className="w-4 h-4" /> 已归零
                  </span>
                )}
              </div>

              <div className="space-y-1.5">
                <div className="text-[11.5px]" style={{ color: 'var(--muted)' }}>DYN-200 表头小数位（Modbus 协议倍率，须与传感器红字表头一致）</div>
                <div className="flex items-center gap-2 text-xs">
                  <button className="studio-btn" disabled={busy || dynDecimals===3}
                    onClick={() => handleApplyDecimals(3)}>3 位 (0.001)</button>
                  <span>草稿 {dynDecimals} 位</span>
                  {sensorChanged && <button className="studio-btn" onClick={useReadback}>采用板卡读值</button>}
                </div>
              </div>

              <div className="space-y-1.5">
                <div className="text-[11.5px]" style={{ color: 'var(--muted)' }}>DYN-200 扭矩方向（堵转前须与电机正电流同号）</div>
                <div className="grid grid-cols-2 gap-1.5">
                  {([{ s: 1, label: '正向 (+1)' }, { s: -1, label: '反向 (-1)' }] as const).map((item) => (
                    <button
                      key={item.s}
                      onClick={() => handleApplySign(item.s)}
                      disabled={state.running || state.calibrating || state.debugging || (state.connected && !params)}
                      className="h-[32px] rounded-md text-xs hairline transition-colors duration-75"
                      style={{
                        background: dynSign === item.s ? 'var(--elevated)' : 'var(--surface)',
                        color: dynSign === item.s ? 'var(--ink)' : 'var(--muted)',
                        fontWeight: dynSign === item.s ? 600 : 400
                      }}
                    >
                      {item.label}
                    </button>
                  ))}
                </div>
              </div>

              <button className="studio-btn" disabled={!params||busy||!sensorChanged} onClick={applySensor}>临时应用小数位与方向</button><p>板卡实读 · {params?params.dynDecimals+" 位，方向 "+params.dynSign:"未读取"}</p><div className="flex gap-2 pt-2">
                <button onClick={handleZero} disabled={!params || sensorChanged || !state.connected || state.running || state.calibrating || state.debugging} className="flex-1 h-[34px] studio-btn-primary text-xs">
                  执行 DYN-200 调零
                </button>
                <button onClick={() => setStep(2)} className="px-4 h-[34px] studio-btn text-xs">
                  下一步 →
                </button>
              </div>
            </div>
          )}

          {step === 2 && (
            <div className="space-y-4">
              <div>
                <h3 className="text-[14px] font-semibold">一次扫点 · 制动器曲线与整机 N·m/A</h3>
                <p className="text-[12px] mt-1 leading-relaxed" style={{ color: 'var(--muted)' }}>
                  同步采集转速、扭矩与相电流。每个方向的实测电流达到设定上限的 95% 时结束该方向扫点。只在实测覆盖范围内生成曲线。
                </p>
              </div>

              <div className="grid grid-cols-2 gap-3 text-xs">
                <label className="space-y-1">
                  <span style={{ color: 'var(--muted)' }}>目标最大扭矩 (N·m)</span>
                  <NumericInput step={0.2} min={0.2} max={500} value={maxTorqueNm}
                    onChange={setMaxTorqueNm}
                    className="w-full h-[34px] px-2.5 studio-input tabular text-sm" />
                </label>
                <label className="space-y-1">
                  <span style={{ color: 'var(--muted)' }}>
                    安全相电流上限 (A){boardLimitA !== null ? ` · 板卡 ${boardLimitA} A` : ''}
                  </span>
                  <NumericInput step={0.2} min={0.2} max={400} value={currentA}
                    onChange={setCurrentA}
                    className="w-full h-[34px] px-2.5 studio-input tabular text-sm" />
                </label>
              </div>

              {exceedsBoardLimit && (
                <div className="rounded-lg p-2.5 text-[11.5px] space-y-2 bg-amber-500/10 text-amber-700 dark:text-amber-300" style={{ border: '1px solid rgba(245,158,11,0.35)' }}>
                  <div>
                    当前设定电流 ({currentA} A) 高于板卡运行相电流上限 ({boardLimitA!} A)，扫描或自检前请核对两项设定。
                  </div>
                  <button
                    type="button"
                    disabled={applying || state.running || state.calibrating || state.debugging}
                    onClick={handleRaiseBoardLimit}
                    className="px-2.5 h-[26px] rounded bg-amber-500 hover:bg-amber-600 text-white text-[11px] font-semibold disabled:opacity-40"
                  >
                    {applying ? '应用中…' : `临时提高上限至 ${Math.round(currentA*1000)/1000} A`}
                  </button>
                </div>
              )}

              <button
                onClick={() => setShowAdvanced((v) => !v)}
                className="inline-flex items-center gap-1 text-[11.5px]"
                style={{ color: 'var(--muted)' }}
              >
                {showAdvanced ? <ChevronUp className="w-3.5 h-3.5" /> : <ChevronDown className="w-3.5 h-3.5" />}
                高级扫点参数
              </button>

              {showAdvanced && (
                <div className="grid grid-cols-2 gap-2.5 p-3 rounded-lg hairline text-xs" style={{ background: 'var(--surface)' }}>
                  <label className="space-y-1">
                    <span style={{ color: 'var(--muted)' }}>扫描转速 (1–300 rpm)</span>
                    <NumericInput value={speedRpm} onChange={setSpeedRpm} className="w-full h-[28px] px-2 studio-input tabular" />
                  </label>
                  <label className="space-y-1">
                    <span style={{ color: 'var(--muted)' }}>电压上限 (1000–10000 mV)</span>
                    <NumericInput step={500} value={maxMv} onChange={setMaxMv} className="w-full h-[28px] px-2 studio-input tabular" />
                  </label>
                  <label className="space-y-1">
                    <span style={{ color: 'var(--muted)' }}>最大步长 (200–2000 mV)</span>
                    <NumericInput step={100} value={stepMv} onChange={setStepMv} className="w-full h-[28px] px-2 studio-input tabular" />
                  </label>
                  <label className="flex items-center gap-2 pt-4 cursor-pointer" style={{ color: 'var(--ink-2)' }}>
                    <input type="checkbox" checked={bidirectional} onChange={(e) => setBidirectional(e.target.checked)} />
                    <span>正反转分别辨识，合并制动器曲线</span>
                  </label>
                </div>
              )}

              {state.calibrating && (
                <div className="space-y-1.5 text-xs">
                  <div className="flex justify-between">
                    <span style={{ color: 'var(--ink-2)' }}>{state.calMessage}</span>
                    <span className="tabular" style={{ color: 'var(--muted)' }}>{Math.round(state.calProgress * 100)}%</span>
                  </div>
                  <div className="h-1.5 rounded-full overflow-hidden" style={{ background: 'var(--elevated)' }}>
                    <div className="h-full bg-orange-500 transition-all duration-150" style={{ width: `${Math.round(state.calProgress * 100)}%` }} />
                  </div>
                </div>
              )}

              {!state.calibrating && state.calMessage && (
                <div className="text-xs p-2.5 rounded-lg hairline" style={{ background: 'var(--surface)', color: 'var(--ink-2)' }}>
                  {state.calMessage}
                </div>
              )}

              <div className="flex gap-2">
                {!state.calibrating ? (
                  <button onClick={handleStartScan} disabled={!params || sensorChanged || !state.connected || state.running || state.debugging}
                    className="flex-1 h-[34px] rounded-md bg-emerald-600 hover:bg-emerald-500 text-white text-xs font-semibold flex items-center justify-center gap-1.5 disabled:opacity-35">
                    <Play className="w-3.5 h-3.5" /> 开始自动扫描
                  </button>
                ) : (
                  <button onClick={handleStopScan}
                    className="flex-1 h-[34px] rounded-md bg-red-600 hover:bg-red-500 text-white text-xs font-semibold flex items-center justify-center gap-1.5">
                    <Square className="w-3.5 h-3.5" /> 停止扫描
                  </button>
                )}
                <button onClick={() => setStep(3)} className="px-4 h-[34px] studio-btn text-xs">下一步 →</button>
              </div>
            </div>
          )}

          {step === 3 && (
            <div className="space-y-4">
              <div>
                <h3 className="text-[14px] font-semibold">核对运行表与保存方案</h3>
                <p className="text-[12px] mt-1 leading-relaxed" style={{ color: 'var(--muted)' }}>
                  自检只验证当前运行表。切换保存来源不会改变板卡。
                </p>
              </div>

              <div className="p-3.5 rounded-lg hairline space-y-3 text-xs" style={{ background: 'var(--surface)' }}>
              <label className="flex gap-2"><input type="checkbox" checked={test.threeLoads} onChange={e=>setTest({...test,threeLoads:e.target.checked})}/>低、中、高三档连续验证</label>
              <div className="grid grid-cols-3 gap-2">{(['lowNm','middleNm','timeoutS'] as const).map((k,i)=>(test.threeLoads||i===2)&&<label key={k}>{['低载 N·m','中载 N·m','每档等待 s'][i]}<NumericInput step={i===2?1:.1} className="studio-input w-full p-1" value={test[k]} onChange={n=>setTest({...test,[k]:n})}/></label>)}</div>
              <p>转速 ±10%，扭矩 ±max(0.05 N·m, 4%) 稳定 0.5 s，再独立取 1 s，至少 10 个新样本。等待上限 0.5–3600 s。</p>
              {state.calVerify?.levels?.map(level=><p key={level.targetNm}>{level.targetNm} N·m　{level.Status} · {level.samples} 点 · {level.samples?'误差 '+level.avgErrorNm.toFixed(3)+' N·m':'无有效统计'}</p>)}
                <div className="flex items-center justify-between">
                <span>{test.threeLoads?'高载':'自检目标扭矩'} (N·m)</span>
                  <NumericInput step={0.1} min={0.2} max={500} value={verifyTargetNm}
                    onChange={setVerifyTargetNm}
                    className="w-20 h-[28px] px-2 studio-input tabular text-right" />
                </div>
                {exceedsBoardLimit && (
                  <div className="rounded-md p-2 text-[11px] space-y-1.5 bg-amber-500/10 text-amber-700 dark:text-amber-300" style={{ border: '1px solid rgba(245,158,11,0.35)' }}>
                    <div>
                      自检电流 ({currentA} A) 超出板卡运行上限 ({boardLimitA!} A)，请核对电流设定或调整板卡上限。
                    </div>
                    <button
                      type="button"
                      disabled={applying || state.running || state.calibrating || state.debugging}
                      onClick={handleRaiseBoardLimit}
                      className="px-2.5 h-[24px] rounded bg-amber-500 hover:bg-amber-600 text-white text-[11px] font-semibold disabled:opacity-40"
                    >
                      {applying ? '应用中…' : `临时提高上限至 ${Math.round(currentA*1000)/1000} A`}
                    </button>
                  </div>
                )}
                <p>自检用板卡运行表 · {describeCurve(params?.feedforward)} · {speedRpm} rpm · 限流 {currentA} A</p>
                {params&&draft&&ffKey(draft)!==ffKey(params.feedforward)&&<p className="text-orange-500">运行表与所选曲线不同。要自检所选曲线，请先临时应用。</p>}
                <button onClick={handleVerify} disabled={!params||sensorChanged||!state.connected||verifying||busy}
                  className="w-full h-[32px] studio-btn text-xs font-medium">
                {verifying?state.calMessage||'等待稳定…':'运行稳态验证'}
                </button>
                {state.calVerify && (
                  <div className="p-2.5 rounded-md hairline text-[11.5px]" style={{ borderColor: !verifyCurrentMatch ? 'rgba(245,158,11,0.45)' : state.calVerify.passed ? 'rgba(16,185,129,0.4)' : 'rgba(245,158,11,0.4)' }}>
                    <div className="font-semibold" style={{ color: !verifyCurrentMatch ? '#f59e0b' : state.calVerify.passed ? '#10b981' : '#f59e0b' }}>
                      {!verifyCurrentMatch
                        ? '历史自检 · 来源、参数或连接已变'
                        : state.calVerify.passed
                          ? 'PASS · 当前板卡表闭环精度达标'
                          : state.calVerify.status||'未通过'}
                    </div>
                    <div className="tabular mt-0.5" style={{ color: 'var(--ink-2)' }}>
                      {state.calVerify.status} · 最后一档 {state.calVerify.samples} 个独立样本
                    </div>
                  </div>
                )}
              </div>

              <div className="space-y-2.5 text-xs">
                <p>本机方案 · {presetName}</p>
                <label className="block space-y-1">
                  <span style={{ color: 'var(--muted)' }}>台架备注（电机 / 减速比 / 制动器）</span>
                  <input value={presetNote} onChange={(e) => setPresetNote(e.target.value)} className="w-full h-[32px] px-2.5 studio-input" />
                </label>
                {state.calPoints.some(p=>p.v===0&&Math.abs(p.torqueNm)>0.5)&&<p>0 V 残余扭矩超过 0.5 N·m，请检查剩磁、摩擦或零偏。</p>}
                <p>将保存 {sourceLabel} · {describeCurve(draft)}，含当前装夹和扫描参数。</p>
                {effectiveSource==='board'&&local?.calFit&&<p className="text-orange-500">板卡运行表不含实测 N·m/A，覆盖保存将替换原有拟合结果。可另存为新方案。</p>}
                <div className="flex gap-2">
                  <button className="studio-btn flex-1 py-2" disabled={!state.connected||busy} onClick={onRefreshParams}>刷新板卡读值</button>
                  <button className="studio-btn flex-1 py-2" disabled={!params||sensorChanged||!draft?.length||busy} onClick={()=>commit({feedforward:draft})}>临时应用曲线</button>
                </div>
                <button disabled={busy} onClick={()=>handleSavePreset("save")} className="w-full h-[34px] studio-btn-primary text-xs flex items-center justify-center gap-1.5">
                  <Save className="w-3.5 h-3.5" /> 保存到本机（{sourceLabel}，不改板卡）
                </button>
              </div>
            </div>
          )}
        </aside>

        {/* Right: Edge-to-Edge Live Curve & Data Table */}
        <section className="flex-1 min-w-0 flex flex-col overflow-y-auto" style={{ background: 'var(--scope-bg)' }} data-curve-source={effectiveSource}>
          <div className="shrink-0 hairline-b px-4 py-3 text-xs space-y-1.5" style={{background:'var(--surface-2)'}}>
            <div className="flex flex-wrap items-center gap-x-4 gap-y-1">
              <span className="font-medium">保存来源 · {sourceLabel}</span>
              <strong data-kt-result>{fit?.virtual?'虚拟台架':'传感器端'} · {fitLabel}</strong>
              <span>曲线覆盖 · {describeCurve(draft)}</span>
              {params&&draft&&<span className={ffKey(params.feedforward)===ffKey(draft)?'text-emerald-500':'text-amber-600'}>{ffKey(params.feedforward)===ffKey(draft)?'与板卡一致':'与板卡不同'}</span>}
              {fit?.virtual&&<span className="text-amber-600">仿真值不用于实测建议，曲线只用于演练</span>}
            </div>
            {params&&<p className="tabular-nums" style={{color:'var(--muted)'}}>板卡运行 · {describeCurve(params.feedforward)}　相电流上限 {params.motorLimitMa/1000} A　零偏 {params.dynZeroMilliNm} mN·m</p>}
            {local && params && (local.dynDecimals!==params.dynDecimals || local.dynSign!==params.dynSign) &&
              <p className="text-orange-500">本机方案为 {local.dynDecimals} 位、方向 {local.dynSign}。板卡实读为 {params.dynDecimals} 位、方向 {params.dynSign}。</p>}
            {sensorChanged&&<p className="text-orange-500">草稿与板卡不一致。请在第 1 步选择“采用板卡读值”，或将草稿写入板卡后再调零、扫描和自检。</p>}
            {fit&&<details className="leading-5 tabular-nums" style={{color:'var(--ink-2)'}}>
              <summary className="cursor-pointer">拟合详情与电流分辨率</summary>
              {[fit.forward,fit.reverse].map((f,i)=>f&&<p key={i}>{i?'反向':'正向'} · {Number(f.ktNmPerA.toFixed(3))} N·m/A · 空载拟合 {f.idleA.toFixed(3)} A · R² {f.r2.toFixed(3)} · {f.points} 点 · 至 {Number(f.maxNm.toFixed(3))} N·m</p>)}
              <p>{fit.reason}</p>
              {fit.ktNmPerA!=null&&<p>直接电流指令每 0.01 A 约对应 {Number((fit.ktNmPerA*.01).toFixed(3))} N·m。小扭矩波形可能受指令分辨率影响。</p>}
              {fit.conditions&&<p>{fit.conditions}</p>}
            </details>}
            {effectiveSource==='scan'&&!fit?.conditions&&state.calStopReason&&<p>{state.calStopReason}</p>}
            {effectiveSource==='local'&&!draft?.length&&<p>此方案没有曲线。可先核对装夹，再自动扫点。</p>}
            {effectiveSource==='board'&&<p>显示板卡运行参数，Flash 持久化副本无法单独读回。板卡表不含装夹辨识值。</p>}
          </div>
          <div className="flex-1 min-h-[270px] flex flex-col hairline-b">
            <div className="px-4 py-2 hairline-b flex flex-wrap items-center justify-between gap-2 text-xs" style={{ background: 'var(--chrome)' }}>
              <div className="flex items-center gap-1.5">
                {(['scan', 'board', 'local'] as CurveSource[]).map((src) => {
                  const has = src === 'scan' ? Boolean(state.scanCurve?.length || state.calPoints.length) : src === 'board' ? Boolean(params) : Boolean(local);
                  const lbl = src === 'scan' ? '本次扫描' : src === 'board' ? '板卡运行表' : '本机方案';
                  return (
                    <button key={src} type="button" disabled={!has} onClick={() => setSelectedSource(src)}
                      className="px-2 py-0.5 rounded text-[11px] hairline disabled:opacity-35"
                      style={{ background: effectiveSource === src ? 'var(--elevated)' : 'transparent', color: effectiveSource === src ? 'var(--ink)' : 'var(--muted)', fontWeight: effectiveSource === src ? 600 : 400 }}>
                      {lbl}
                    </button>
                  );
                })}
                <span className="ml-1.5 tabular text-[11px]" style={{ color: 'var(--muted)' }}>{activeCurve.length} 点</span>
              </div>
              {slopeInfo && (
                <span className="tabular text-[11px]" style={{ color: 'var(--muted)' }}>
                  斜率 ≈ <strong style={{ color: 'var(--ink)' }}>{slopeInfo} mV / N·m</strong> · 固件自动归一化
                </span>
              )}
            </div>
            <div ref={chartRef} className="flex-1 min-w-0 min-h-0 mx-3 mt-2 overflow-hidden">
              {!activeCurve.length&&<p className="h-full grid place-items-center text-xs" style={{color:'var(--muted)'}}>暂无曲线</p>}
            </div>
          </div>

          <div className="h-[180px] shrink-0 flex flex-col" style={{ background: 'var(--surface)' }}>
            <div className="px-4 py-1.5 hairline-b text-[11px] font-medium" style={{ color: 'var(--muted)' }}>标定明细</div>
            <div className="flex-1 overflow-y-auto">
              <table className="w-full text-xs tabular">
                <thead className="sticky top-0 hairline-b" style={{ background: 'var(--surface-2)', color: 'var(--muted)' }}>
                  <tr>
                    <th className="py-1.5 px-4 text-left font-medium">#</th>
                    <th className="py-1.5 px-4 text-right font-medium">OUT1 (V)</th>
                    <th className="py-1.5 px-4 text-right font-medium">OUT1 (mV)</th>
                    <th className="py-1.5 px-4 text-right font-medium">实测扭矩 (N·m)</th>
                    <th className="py-1.5 px-4 text-right font-medium">实测扭矩 (mN·m)</th>
                  </tr>
                </thead>
                <tbody className="divide-y" style={{ borderColor: 'var(--hairline)' }}>
                  {activeCurve.map((pt, i) => (
                    <tr key={i} className="hover:bg-[var(--accent-soft)]">
                      <td className="py-1.5 px-4" style={{ color: 'var(--muted)' }}>{i + 1}</td>
                      <td className="py-1.5 px-4 text-right">{pt.v.toFixed(3)}</td>
                      <td className="py-1.5 px-4 text-right" style={{ color: 'var(--muted)' }}>{Math.round(pt.v * 1000)}</td>
                      <td className="py-1.5 px-4 text-right font-semibold text-orange-400">{pt.t.toFixed(3)}</td>
                      <td className="py-1.5 px-4 text-right" style={{ color: 'var(--muted)' }}>{Math.round(pt.t * 1000)}</td>
                    </tr>
                  ))}
                  {activeCurve.length === 0 && (
                    <tr><td colSpan={5} className="py-8 text-center font-sans" style={{ color: 'var(--muted)' }}>暂无标定点</td></tr>
                  )}
                </tbody>
              </table>
            </div>
          </div>
        </section>
      </div>
    </div>
  );
};
