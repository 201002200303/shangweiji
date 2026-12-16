import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import test from 'node:test';
import ts from 'typescript';

async function load(name) {
  const source=readFileSync(new URL('../src/'+name+'.ts',import.meta.url),'utf8');
  const compiled=ts.transpileModule(source,{compilerOptions:{module:ts.ModuleKind.ESNext,target:ts.ScriptTarget.ES2020}});
  return import('data:text/javascript;base64,'+Buffer.from(compiled.outputText).toString('base64'));
}
const {selectedCurve,presetPatch,currentCheck,ffKey,flashError,freshName,thermalSuggestions}=await load('utils/bench');
const {makeStep,makeGroup,restoreStep,serializeGroupsForRun}=await load('types');
const {scopeData,lastMeasuredIndex}=await load('utils/scopeData');
const {filterModels,familyOf,productName,fixtureOptions}=await load('utils/catalog');
const products=JSON.parse(readFileSync(new URL('../../Profiles/joint-modules.json',import.meta.url),'utf8'))
  .filter(p=>p.id!=='custom').map(p=>({kind:'module',...p}));
test('full catalog retains distinct base models, installation options and discontinued products',()=>{
  const byModel=name=>products.find(x=>x.model===name);
  assert.equal(filterModels(products,'module','二代行星',[],'').length,39);
  assert.deepEqual(familyOf(products,byModel('EC-A5016-P2-17H-C')).map(x=>x.catalog.variant),['','A','B','C']);
  assert.deepEqual(familyOf(products,byModel('EC-A10825-P2-24H')).map(x=>x.catalog.variant),['','A','B']);
  const old=filterModels(products,'all','',[],'已停产');
  assert.deepEqual(old.map(productName),['EC-A10020-P2-24 · 已停产']);
  assert.equal(productName(byModel('EC-A10020-P2-24H')),'EC-A10020-P2-24H');
});
test('catalog combines model, source, series, variant and favorite filters without selecting the wrong suffix',()=>{
  const a='ec-a5016-p2-17h-a', c='ec-a5016-p2-17h-c';
  const match=(series,q)=>filterModels(products,'favorites',series,[a,c],q).map(x=>x.id);
  assert.deepEqual(match('','  ENCos  5016   C款 '),[c]);
  assert.deepEqual(match('一代行星','5016'),[]);
  assert.deepEqual(match('二代行星','5016 B款'),[]);
  assert.deepEqual(match('二代行星','5016'),[a,c]);
  const box={id:'local',kind:'gearbox',model:'独立箱',dataSource:'登记'};
  assert.deepEqual(filterModels([...products,box],'gearbox','',[],'登记'),[box]);
  assert.deepEqual(familyOf(products,box),[]);
});
const curve=[{mv:0,torqueMnm:0},{mv:3200,torqueMnm:1140}];
const scan=[{mv:0,torqueMnm:0},{mv:2600,torqueMnm:3200}];
const state={connected:true,bootId:3,connectionId:4,scanCurve:scan,calVerify:{
  bootId:3,connectionId:4,targetNm:1,speedRpm:20,currentA:2.3,feedforwardKey:ffKey(curve)
}};
const board={feedforward:curve};

test('an empty local template never borrows the last scan or the running table',()=>{
  assert.deepEqual(selectedCurve('local',state,board,{feedforward:[]}),[]);
  assert.equal(selectedCurve('local',state,board,undefined),undefined);
  assert.deepEqual(selectedCurve('empty',state,board,{feedforward:curve}),[]);
});
const {mergeSuggestions,repeatKey,rememberTrial}=await load('utils/trialDraft');
test('explicit values survive import while blanks, unknowns and gain-only updates remain distinct',()=>{
  const values={ff:'2',currentA:'1',maxCurrentA:'',ki:'4'};
  const r=mergeSuggestions(values,{ff:1,currentA:null,maxCurrentA:7,ki:1.7},['ff','maxCurrentA']);
  assert.deepEqual(r.next,{ff:'2',currentA:'1',maxCurrentA:'7',ki:'1.7'});
  assert.deepEqual(r.kept,['ff']);
  assert.deepEqual(r.missing,['currentA']);
  assert.deepEqual(mergeSuggestions(values,{currentA:9,ff:0.1},[],true).next,{...values,ff:'0.1'});
});
test('repeat isolates hardware, mode, package, profile and simulation; specimen is never reused',()=>{
  const scope=['version','bench','fixture','rotary','demo'];
  scope.forEach((_,i)=>assert.notEqual(repeatKey(...scope),repeatKey(...scope.map((v,k)=>i===k?v+'2':v))));
  const before={sample:'sample 1',period:'6'};
  const repeat=rememberTrial(before,undefined,['period','sample'],'01');
  assert.deepEqual(repeat.values,{sample:'',period:'6'});
  assert.deepEqual(repeat.manual,['period']);
  assert.equal(before.sample,'sample 1');
});
test('each source is independent and an empty board stays empty',()=>{
  assert.equal(selectedCurve('scan',state,board),scan);
  assert.equal(selectedCurve('board',state,board),curve);
  assert.equal(selectedCurve('board',state,null,{feedforward:curve}),undefined);
  assert.deepEqual(selectedCurve('board',state,{feedforward:[]},{feedforward:curve}),[]);
});
test('one RAM proposal contains the selected table and both limits, preserving other parameters',()=>{
  const preset={feedforward:curve,maxCurrentA:7.25,dacLimitMv:5000,dynSign:-1,kpX100:100};
  assert.deepEqual(presetPatch(preset),{feedforward:curve,motorLimitMa:7250,dacLimitMv:5000});
});
test('missing acknowledgements are not reported as success or rejection',()=>{
  assert.match(flashError(new Error('超时')),/未确认/);
  assert.match(flashError(new Error('板卡拒绝 SetParams · FlashFull')),/拒绝/);
});
test('only the verified board, curve, connection and command can show a current result',()=>{
  const matches=(s=state,p=board,d=curve,t=1,i=2.3,v=20)=>currentCheck(s,p,d,t,i,v);
  assert.equal(matches(),true);
  assert.equal(matches({...state,connectionId:5}),false);
  assert.equal(matches({...state,bootId:5}),false);
  assert.equal(matches({...state,calVerify:null}),false);
  assert.equal(matches({...state,connected:false}),false);
  assert.equal(matches(state,{...board,dynSign:-1}),false);
  assert.equal(matches(state,{...board,dynDecimals:2}),false);
  assert.equal(matches(state,{...board,dynZeroMilliNm:10}),false);
  assert.equal(matches(state,{feedforward:scan}),false);
  assert.equal(matches(state,board,scan),false);
  assert.equal(matches(state,board,curve,2),false);
  assert.equal(matches(state,board,curve,1,2.4),false);
  assert.equal(matches(state,board,curve,1,2.3,30),false);
});
test('new plan defaults avoid case-insensitive name collisions',()=>{
  assert.equal(freshName([{name:'AX 1'},{name:'Ax 2'}],'ax'),'ax 3');
});
test('duplicating a group or step generates a separate edit target',()=>{
  for(const make of [makeGroup,makeStep]){
    const first=make();
    const copies=[first,make({...first,id:undefined}),make({...first,id:undefined})];
    assert.equal(new Set(copies.map(c=>c.id)).size,3);
    assert.ok(copies.every(c=>!!c.id));
  }
});
test('a missing sample ends the trace and a fit extension preserves the last actual reading',()=>{
  const rows=[0,null,4,null].map((torque,t)=>({t,torque}));
  const [,values]=scopeData(rows,[{key:'torque'}]);
  assert.deepEqual(values,[0,null,4,null]);
  assert.equal(values[lastMeasuredIndex(values.length,false)],null);
  const [,extended]=scopeData(rows.slice(0,3),[{key:'torque'}],10);
  assert.equal(extended[lastMeasuredIndex(extended.length,true)],4);
});
test('a stream interruption inserts a plotting gap without creating a measured sample',()=>{
  const rows=[{t:3,torque:0,phaseA:4},{t:9,torque:6,phaseA:2,gapBefore:true}];
  assert.deepEqual(scopeData(rows,[{key:'torque'},{key:'phaseA'}]),[[3,6,9],[0,null,6],[4,null,2]]);
  assert.equal(rows.length,2);
});

test('rotary thermal recommendations use sensor torque and prefer the rated actuator current',()=>{
  const series={suggested:{rated:90},jointModule:{ratedTorqueNm:10,ratedCurrentA:7},transmission:{effectiveKt:18}};
  assert.deepEqual(thermalSuggestions(series,true),{loadTorqueNm:90,startTorqueNm:90,maxTorqueNm:90,rotaryCurrentLimitA:7});
  series.jointModule.ratedCurrentA=null;
  assert.equal(thermalSuggestions(series,true).rotaryCurrentLimitA,5);
  assert.equal(thermalSuggestions(series,false).maxCurrentA,5);
  series.transmission.effectiveKt=null;
  assert.equal(thermalSuggestions(series,true).rotaryCurrentLimitA,null);
});

const {changeMotor,changeBrake,slopeAt,effectiveGains,advice}=await load('utils/engineering');
test('v3 motor and brake drafts are orthogonal and unit-specific',()=>{
 const s=makeStep({motorMode:'current',motorStart:5,brakeMode:'closed_nm',brakeStart:151});
 const pos={...s,...changeMotor(s,'position')};
 assert.equal(pos.brakeMode,'closed_nm');assert.equal(pos.motorStart,0);
 const volt={...pos,...changeBrake(pos,'direct_v')};
 assert.equal(volt.brakeStart,0);
 assert.equal(changeBrake(volt,'closed_nm').brakeStart,151);
 assert.equal(changeMotor(volt,'current').motorStart,5);
});
test('v3 advisory leaves 60 rpm intact until matching is selected',()=>{
 const s=makeStep({motorMode:'position',motorShape:'sine',motorAmp:180,motorFreqHz:.5});
 assert.equal(advice(s).match,95);assert.equal(s.motorSpeedLimitRpm,60);
 assert.equal(advice({...s,motorFreqHz:.1}).match,undefined);
 const c=makeStep({motorMode:'current',motorShape:'sine',motorStart:0,motorAmp:5,brakeStart:8});
 assert.match(advice(c,1.354).notes[0],/6.77/);
});
test('v3 slope changes enabled gains only, including last valid segment',()=>{
 const feedforward=[{mv:925,torqueMnm:6407},{mv:995,torqueMnm:8400}];
 const gains=effectiveGains({feedforward,kpX100:4000,kiX100:20000,kdX100:0},8);
 assert.ok(Math.abs(gains.tracking[0]-15.805)<.01);
 assert.equal(gains.tracking[2],0);assert.equal(gains.unloading[1],1.35*gains.tracking[1]);
 assert.equal(slopeAt(feedforward,100),gains.slope);assert.equal(slopeAt([],1),0);
});
test('v3 rotary thermal settings use manufacturer rotation rating, not stall rating',()=>{
 const b={suggested:{rated:15},jointModule:{catalog:{rotationNm:11.8},ratedCurrentA:5.7},transmission:{mode:'direct',outputFactor:1,effectiveKt:2.8}};
 assert.equal(thermalSuggestions(b,true).loadTorqueNm,11.8);
 b.transmission={mode:'series_gearbox',outputFactor:4,dut:{catalog:{rotationNm:28}}};
 assert.equal(thermalSuggestions(b,true).loadTorqueNm,7);
});

const {productsCsv}=await load('utils/productsCsv');
test('nominal CSV separates gearbox specifications from measurements and validates units',()=>{
 const [row]=productsCsv('\uFEFF规格编号,类别,型号,减速比,资料来源\r\nbox-1,齿轮箱,B,17,"测试组,第 2 版"');
 assert.deepEqual(row,{kind:'gearbox',id:'box-1',model:'B',gearRatio:17,dataSource:'测试组,第 2 版'});
 assert.throws(()=>productsCsv('id,measuredKtNmPerA\nbox,1.1'),/未知/);
 assert.throws(()=>productsCsv('id,gearRatio\nbox,x'),/数值/);
});
test('draft storage does not serialize inactive motor or brake slots into commands',async()=>{
 const s=makeStep({motorSlots:{current:{motorStart:7}},brakeSlots:{off:{brakeStart:9}}});
 const emitted=serializeGroupsForRun([makeGroup({steps:[s]})],true)[0].steps[0];
 assert.equal('motorSlots' in emitted,false);assert.equal('brakeSlots' in emitted,false);
 assert.equal(emitted.motorSpeedLimitRpm,60);
});

test('fixture options expose the full catalog, ratio and distinct local gearbox IDs',()=>{
  const boxes=['gear-a','gear-b'].map(id=>({id,model:'G',kind:'gearbox',gearRatio:12.5}));
  const rows=fixtureOptions([...products,...boxes,{id:'custom'}]);
  assert.equal(rows.filter(o=>o.kind!=='gearbox').length,68);
  assert.match(rows.find(o=>o.value==='ec-a5016-p2-17h-c').detail,/二代行星.*17:1/);
  assert.deepEqual(rows.slice(-2).map(o=>o.label),['G · gear-a','G · gear-b']);
  assert.match(rows.at(-1).detail,/12.5:1/);
});

const {changeTrialMode,stallPath}=await load('utils/engineering');
test('stall strategies and slip limits survive switching independently',()=>{
  const a=makeStep({mode:'stall',stallServo:'current',slipRpm:4,slipDeg:3,servoKt:2,stallMaxCurrentA:30});
  const sine={...a,...changeTrialMode(a,'sine_stall')};
  assert.equal(stallPath(sine),'position');
  assert.equal(wire(sine).stallOptionsMode,'sine_stall');
  for(const k of ['stallSlots','slipDeg','slipRpm','servoKt'])assert.ok(!(k in wire(sine)));
  const b={...sine,stallServo:'position',slipRpm:12};
  const dual={...b,...changeTrialMode(b,'dual')};
  const back={...dual,...changeTrialMode(dual,'stall')};
  assert.equal(wire(back).slipRpm,4);
  assert.equal(wire(back).stallServo,'current');
  assert.equal(wire({...back,...changeTrialMode(back,'sine_stall')}).slipRpm,12);
  assert.equal(wire(restoreStep({...sine,servoSlipRpm:77})).slipRpm,undefined);
});
test('lock reuse carries OUT1 wait and the explicit low speed override',()=>{
  const s=wire(makeStep({mode:'dual',brakeMode:'lock_nm',lockMinRpm:0,waitForOut1:true,out1StableMs:200}));
  assert.equal(s.lockMinRpm,0);assert.equal(s.waitForOut1,true);assert.equal(s.out1StableMs,200);
});
const wire=s=>JSON.parse(JSON.stringify(serializeGroupsForRun([makeGroup({steps:[s]})],true)[0].steps[0]));
test('stall limits are optional and clearing a migrated value removes it from the request',()=>{
  const s=makeStep({mode:'stall'});
  assert.equal(wire(s).stallServo,'auto');
  assert.equal(wire(s).sensitivity,'balanced');
  for(const key of ['slipRpm','slipDeg','tripNm','stopCurrentRatio'])assert.ok(!(key in wire(s)));
  const old=restoreStep({...s,servoSlipRpm:6,servoTripNm:9});
  assert.equal(wire(old).slipRpm,6);
  const cleared=wire({...old,slipRpm:undefined,tripNm:0});
  assert.equal(cleared.tripNm,0);
  for(const key of ['slipRpm','servoSlipRpm','servoTripNm'])assert.ok(!(key in cleared));
});
test('sine stall sends only applicable windows and keeps the current path independent of seek values',()=>{
  const s=makeStep({mode:'sine_stall',sensitivity:'smooth',servoResolutionNm:0,servoKt:1.2,frictionA:0,
    servoSlew:4,preLockS:0,holdConfirmS:.3,slipDeg:2,stopCurrentRatio:.82,lockStableMs:540,out1StableMs:80});
  const auto=wire(s);
  for(const key of ['servoResolutionNm','servoKt','frictionA','servoSlew','slipDeg','stopCurrentRatio','preLockS','holdConfirmS','sensitivity'])
    assert.equal(auto[key],s[key]);
  assert.ok(!('lockStableMs' in auto)&&!('out1StableMs' in auto));
  const current=wire({...s,stallServo:'current',stallOut1:{out1StableMs:0}});
  assert.equal(current.out1StableMs,0);
  assert.ok(!('preLockS' in current)&&!('stallOut1' in current));
  assert.ok(!('servoSlew' in wire({...s,stallServo:'position'})));
});
test('OUT1 waits follow fixed voltage only and do not bleed across brake modes',()=>{
  const fixed=makeStep({brakeMode:'direct_v',brakeShape:'const',waitForOut1:true,out1ToleranceMv:45,out1TimeoutS:0});
  assert.equal(wire(fixed).waitForOut1,true);
  assert.equal(wire(fixed).out1TimeoutS,0);
  for(const patch of [{brakeShape:'sine'},{motorMode:'rest'},{waitForOut1:false}]){
    const output=wire({...fixed,...patch});
    assert.ok(!output.waitForOut1&&!('out1ToleranceMv' in output));
  }
  const lock={...fixed,...changeBrake(fixed,'lock_nm'),lockStableMs:350,lockToleranceNm:.09,lockTimeoutS:0};
  assert.ok(!('out1ToleranceMv' in wire(lock)));
  assert.equal(wire(lock).lockTimeoutS,0);
  const restored={...lock,...changeBrake(lock,'direct_v')};
  assert.equal(wire(restored).out1ToleranceMv,45);
  assert.ok(!('lockStableMs' in wire(restored)));
  assert.equal(wire({...restored,...changeBrake(restored,'lock_nm')}).lockToleranceNm,.09);
});
