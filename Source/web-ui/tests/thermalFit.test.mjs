import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';
import ts from 'typescript';

function importSource(path) {
  const source = readFileSync(new URL(path, import.meta.url), 'utf8');
  const compiled = ts.transpileModule(source, {
    compilerOptions: { module: ts.ModuleKind.ESNext, target: ts.ScriptTarget.ES2020 }
  }).outputText;
  return import(`data:text/javascript;base64,${Buffer.from(compiled).toString('base64')}`);
}
const { currentThermalFitSamples, fitThermalChannels, fitThermalRise, thermalFitPhase } = await importSource('../src/utils/thermalFit.ts');

test('the standard scope has 14 channels with MOS on and external NTC off by default', async () => {
  const { CHANNELS } = await importSource('../src/types.ts');
  assert.equal(CHANNELS.length, 14);
  assert.equal(CHANNELS.find(channel => channel.key === 'mosC').defaultOn, true);
  assert.equal(CHANNELS.find(channel => channel.key === 'ntcC').defaultOn, false);
});

const series = (length, interval, temperature) => Array.from({ length }, (_, i) => ({
  t: i * interval,
  motorC: temperature(i * interval)
}));

test('requires ten readings and twenty seconds of usable warming', () => {
  const expected = { message: '当前温升数据太少，请稍后再试' };
  assert.deepEqual(fitThermalRise(series(9, 5, t => 25 + t / 4)), expected);
  assert.deepEqual(fitThermalRise(series(11, 1, t => 25 + t / 4)), expected);
  assert.deepEqual(fitThermalRise(series(40, 1, t => 25 + Math.max(0, t - 30))), expected);
});

test('discards the early transient when the remaining rise is a single exponential', () => {
  const samples = series(181, 3, t => 65 - 40 * Math.exp(-t / 500) + Math.max(0, 1 - t / 60) * 3);
  const { fit } = fitThermalRise(samples);
  assert.equal(fit.model, 'single');
  assert.ok(Math.abs(fit.equilibriumC - 65) < 0.2);
  assert.ok(Math.abs(fit.tEq - 500 * Math.log((40 / 500) / (2 / 3600))) < 5);
  assert.ok(fit.r2 > 0.999);
});

test('selects two time constants for fast and slow warming', () => {
  const samples = series(181, 3, t => 70 - 10 * Math.exp(-t / 35) - 35 * Math.exp(-t / 650));
  const { fit } = fitThermalRise(samples);
  assert.equal(fit.model, 'double');
  assert.ok(Math.abs(fit.equilibriumC - 70) < 0.25);
  assert.ok(fit.r2 > 0.999);
  assert.equal(fit.points.length, 201);
  assert.ok(Math.abs(fit.points[200].t - fit.xEnd) < 1e-9);
  assert.ok(fit.points.every((p, i) => i === 0 || p.c >= fit.points[i - 1].c));
});

test('continues the late rise with two heat capacities and copper-resistance feedback', () => {
  const duration = 1800;
  const temperature = t => 49.6 - 8 * Math.exp(-t / 55) - 14 * Math.exp(-t / 350) + 0.5 * (t / duration) ** 6;
  const samples = series(181, 10, temperature);
  const { fit } = fitThermalRise(samples);
  const last = samples.at(-1);
  assert.ok(fit.equilibriumC > last.motorC, 'positive late slope requires an equilibrium above the reading');
  assert.ok(fit.r2 > 0.99, 'the model should follow the late observations');
  const [anchor, next] = fit.points;
  assert.deepEqual(anchor, { t: last.t, c: last.motorC });
  const tailSlope = (last.motorC - temperature(last.t - 180)) / 180;
  const forecastSlope = (next.c - anchor.c) / (next.t - anchor.t);
  assert.ok(forecastSlope >= 0.9 * tailSlope, 'the continuation should carry the measured late rise');
});

test('predicts above both latest temperatures from an ENCOS 8 A bench run', () => {
  // Downsampled time, coil, and MOS readings from the Dec 9, 2026 fixed-current run.
  const samples = [
    [0, 21.5, 34], [20.3, 27.5, 36], [40.6, 32, 38.5], [60.8, 34.5, 41],
    [81.1, 36.5, 42.5], [101.3, 37.5, 44], [121.6, 39, 45.5], [141.8, 40, 47],
    [162.1, 40.5, 48], [182.4, 41.5, 49], [202.6, 42, 50], [222.9, 42.5, 51],
    [243.2, 43, 52], [263.5, 43.5, 52.5], [283.8, 44, 53], [304.1, 44.5, 54],
    [324.4, 45, 54.5], [344.7, 45, 55], [365, 45.5, 55.5], [385.3, 46, 56],
    [405.6, 46, 56.5], [425.8, 46.5, 57], [446.1, 47, 57], [466.3, 47, 57.5],
    [486.6, 47.5, 58], [506.9, 47.5, 58], [527.2, 48, 58.5], [547.5, 48, 59],
    [567.8, 48.5, 59], [588, 48.5, 59.5], [608.4, 49, 59.5], [628.6, 49, 60],
    [648.9, 49.5, 60], [669.1, 49.5, 60.5], [689.4, 49.5, 60.5], [709.7, 50, 61],
    [729.9, 50, 61], [750.2, 50.5, 61.5], [770.5, 50.5, 61.5], [790.8, 50.5, 61.5],
  ].map(([t, motorC, mosC]) => ({ t, motorC, mosC }));
  const { fit } = fitThermalChannels(samples);
  const latest = samples.at(-1);
  assert.ok(fit.coil.equilibriumC > latest.motorC && fit.mos.equilibriumC > latest.mosC);
  assert.ok(fit.coil.r2 > 0.98 && fit.mos.r2 > 0.98);
  assert.deepEqual(fit.coil.points[0], { t: latest.t, c: latest.motorC });
  assert.deepEqual(fit.mos.points[0], { t: latest.t, c: latest.mosC });
});

test('uses a zero fit score for a constant quantized plateau', () => {
  const samples = series(401, 10, t => Math.round((65 - 40 * Math.exp(-t / 230)) * 2) / 2);
  const { fit } = fitThermalRise(samples);
  assert.equal(fit.r2, 0);
});

test('fits coil and intermittent MOS readings independently to the shared later equilibrium', () => {
  const samples = series(181, 3, t => 59 - 24 * Math.exp(-t / 450))
    .map((sample, i) => ({ ...sample, mosC: i % 4 === 0 ? null : 87 - 62 * Math.exp(-sample.t / 530) }));
  const { fit } = fitThermalChannels(samples);
  assert.ok(Math.abs(fit.coil.equilibriumC - 59) < 0.1);
  assert.ok(Math.abs(fit.mos.equilibriumC - 87) < 0.1);
  assert.ok(fit.coil.r2 > 0.999 && fit.mos.r2 > 0.999);
  assert.ok(fit.mos.tEq > fit.coil.tEq);
  assert.equal(fit.tEq, fit.mos.tEq);
  assert.equal(fit.xEnd, fit.tEq * 1.1);
  assert.equal(fit.coil.points[0].t, samples.at(-1).t);
  assert.deepEqual(fit.mos.points[0], { t: samples.at(-2).t, c: samples.at(-2).mosC });
  assert.equal(fit.coil.points.at(-1).t, fit.xEnd);
  assert.equal(fit.mos.points.at(-1).t, fit.xEnd);
});

test('keeps the available channel when the other channel has no usable warming data', () => {
  const samples = series(181, 3, t => 65 - 40 * Math.exp(-t / 500));
  const coil = fitThermalChannels(samples).fit;
  assert.equal(coil.mos, undefined);
  assert.equal(coil.coil.tEq, coil.tEq);
  const mos = fitThermalChannels(samples.map(sample => ({ t: sample.t, motorC: null, mosC: sample.motorC }))).fit;
  assert.equal(mos.coil, undefined);
  assert.equal(mos.mos.tEq, coil.coil.tEq);
});

test('caps extension by both the view and trial limits', () => {
  const samples = series(51, 4, t => 100 - 75 * Math.exp(-t / 6000));
  const bounded = fitThermalRise(samples, 2, 750).fit;
  const auto = fitThermalRise(samples, 2, 14400).fit;
  assert.ok(auto.tEq > 3600);
  assert.equal(auto.xEnd, 3600);
  assert.equal(bounded.xEnd, 750);
  assert.equal(bounded.tEq, auto.tEq);
});

test('uses the last sample time even if the temperature reading is unavailable', () => {
  const samples = series(181, 3, t => 65 - 40 * Math.exp(-t / 500));
  samples.push({ t: 3000, motorC: null });
  const { fit } = fitThermalRise(samples, 2, 2900);
  assert.ok(fit.tEq > 3000);
  assert.equal(fit.xEnd, 3000);
});

test('reports when exactly zero slope has no finite solution', () => {
  const samples = series(181, 3, t => 65 - 40 * Math.exp(-t / 500));
  assert.deepEqual(fitThermalRise(samples, 0), { message: '斜率限值为 0 °C/h，无法预计有限达标时间' });
});

test('selects the latest fitting phase and skips rated-current settling and later trims', () => {
  const samples = [
    { t: 30, stage: '快速预热' },
    { t: 31, stage: '额定采集与拟合', fitSinceS: 36 },
    { t: 36, stage: '额定采集与拟合', fitSinceS: 36 },
    { t: 41, stage: '额定采集与拟合', fitSinceS: 36 },
    { t: 42, stage: '拟合调流与控温', fitSinceS: 47 },
    { t: 47, stage: '拟合调流与控温', fitSinceS: 47 },
    { t: 65, stage: '拟合调流与控温', fitSinceS: 71 },
    { t: 72, stage: '拟合调流与控温', fitSinceS: 71 },
  ];
  assert.equal(thermalFitPhase(samples[0]), undefined);
  assert.equal(thermalFitPhase({ ...samples[0], thermalPhase: 'RatedProbe' }), 'RatedProbe');
  assert.deepEqual(currentThermalFitSamples(samples.slice(0, 2), 'RatedProbe'), []);
  assert.deepEqual(currentThermalFitSamples(samples.slice(0, 4), 'RatedProbe').map(s => s.t), [36, 41]);
  assert.deepEqual(currentThermalFitSamples(samples.slice(0, 6), 'SeekCurrent').map(s => s.t), [47]);
  assert.deepEqual(currentThermalFitSamples(samples, 'SeekCurrent').map(s => s.t), [72]);
});

test('starts the current prediction with the first control segment after preheat', () => {
  const samples = [
    { t: 29, stage: '快速预热' },
    { t: 30, stage: '预测刹车与控温寻优', fitSinceS: 30 },
    { t: 31, stage: '预测刹车与控温寻优', thermalPhase: 'SeekCurrent', fitSinceS: 30 },
  ];
  assert.equal(thermalFitPhase(samples[1]), 'SeekCurrent');
  assert.deepEqual(currentThermalFitSamples(samples, 'SeekCurrent').map(s => s.t), [30, 31]);
});

test('fits the current seek segment for stall and rotary and ends it at open-loop verification', () => {
  const samples = [
    { t: 29, thermalPhase: 'PreHeat' },
    { t: 30, stage: '控温寻流', fitSinceS: 30 },
    { t: 90, thermalPhase: 'SeekCurrent', fitSinceS: 30 },
    { t: 92, stage: '控温寻载', fitSinceS: 92 },
    { t: 151, thermalPhase: 'SeekCurrent', fitSinceS: 92 },
    { t: 180, stage: '开环恒载复核', thermalPhase: 'VerifyHold', fitSinceS: null },
  ];
  assert.equal(thermalFitPhase(samples[0]), undefined);
  assert.equal(thermalFitPhase(samples[1]), 'SeekCurrent');
  assert.equal(thermalFitPhase(samples[3]), 'SeekCurrent');
  assert.equal(thermalFitPhase(samples[5]), undefined);
  assert.deepEqual(currentThermalFitSamples(samples.slice(0, 3), 'SeekCurrent').map(s => s.t), [30, 90]);
  assert.deepEqual(currentThermalFitSamples(samples.slice(0, 5), 'SeekCurrent').map(s => s.t), [92, 151]);
  assert.deepEqual(currentThermalFitSamples(samples, 'SeekCurrent'), []);
});

test('shows both live prediction curves for a flat constant-command segment', () => {
  const samples = series(61, 1, () => 80).map(sample => ({ ...sample, mosC: 71 }));
  const { fit } = fitThermalChannels(samples, 2, Infinity, true);
  assert.equal(fit.coil.equilibriumC, 80);
  assert.equal(fit.mos.equilibriumC, 71);
  assert.ok(fit.coil.points.every(({ c }) => c === 80));
  assert.ok(fit.mos.points.every(({ c }) => c === 71));
});

test('mode B fits a short clean segment with coil cooling and MOS warming at the same time', () => {
  const samples = series(14, 1, t => 58 + 15 * Math.exp(-t / 70))
    .map(sample => ({ ...sample, mosC: 73 - 28 * Math.exp(-sample.t / 100) }));
  assert.ok('message' in fitThermalChannels(samples), 'mode A retains its longer warming requirement');
  const { fit } = fitThermalChannels(samples, 2, Infinity, true);
  assert.ok(Math.abs(fit.coil.equilibriumC - 58) < 0.15);
  assert.ok(Math.abs(fit.mos.equilibriumC - 73) < 0.15);
  assert.deepEqual(fit.coil.points[0], { t: samples.at(-1).t, c: samples.at(-1).motorC });
  assert.ok(fit.coil.points.at(-1).c < fit.coil.points[0].c);
  assert.ok(fit.mos.points.at(-1).c > fit.mos.points[0].c);
});

test('bounds a short quantized mode B extrapolation without forcing its equilibrium below the target', () => {
  const samples = series(12, 2, t => t < 18 ? 73 : 73.5)
    .map(sample => ({ ...sample, mosC: Math.round((77.15 + 0.04 * sample.t) * 2) / 2 }));
  const { fit } = fitThermalChannels(samples, 2, Infinity, true);
  assert.ok(fit.coil.equilibriumC > 95 && fit.coil.equilibriumC < 125);
  assert.ok(fit.mos.equilibriumC >= samples.at(-1).mosC);
});

test('mode B admits high equilibrium temperatures when sustained data support them', () => {
  const samples = series(101, 3, t => 168 - 110 * Math.exp(-t / 450));
  const { fit } = fitThermalChannels(samples, 2, Infinity, true);
  assert.ok(Math.abs(fit.coil.equilibriumC - 168) < 0.5);
});
