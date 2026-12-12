import type { Sample } from '../types';

export interface ThermalFitOverlay {
  model: 'single' | 'double';
  equilibriumC: number;
  tEq: number;
  xEnd: number;
  r2: number;
  points: { t: number; c: number }[];
}

export interface ThermalFitPrediction {
  coil?: ThermalFitOverlay;
  mos?: ThermalFitOverlay;
  tEq: number;
  xEnd: number;
}

export type ThermalFitPhase = 'RatedProbe' | 'SeekCurrent';

type ThermalSample = Pick<Sample, 't' | 'motorC'> & Partial<Pick<Sample, 'mosC'>>;
type StagedThermalSample = ThermalSample & Pick<Sample, 'thermalPhase' | 'fitSinceS' | 'stage'>;

export function thermalFitPhase(sample?: StagedThermalSample): ThermalFitPhase | undefined {
  const stage = sample?.thermalPhase ?? sample?.stage;
  if (stage === 'RatedProbe' || stage === '额定采集与拟合') return 'RatedProbe';
  if (stage === 'SeekCurrent' || stage === '控温寻流' || stage === '控温寻载' || stage === '预测刹车与控温寻优' ||
      stage === '拟合调流与控温' || stage === '拟合调载与控温') return 'SeekCurrent';
}

export function currentThermalFitSamples(samples: StagedThermalSample[], phase: ThermalFitPhase) {
  const since = samples[samples.length - 1]?.fitSinceS ?? -Infinity;
  let start = samples.length;
  while (start > 0 && samples[start - 1].t >= since && thermalFitPhase(samples[start - 1]) === phase) {
    start--;
  }
  return samples.slice(start);
}

type Point = { t: number; c: number };
type Term = { amplitude: number; tau: number };
type Model = { t0: number; equilibriumC: number; terms: Term[]; error: number };
type Dataset = {
  t0: number;
  time: number[];
  centered: number[];
  weights: number[];
  weightSum: number;
  mean: number;
  variance: number;
};
type Basis = { tau: number; centered: number[]; mean: number; variance: number; covariance: number };
type ChannelFit = { model: Model; latest: Point; tEq: number; r2: number; direction: number };
type FitResult<T> = { fit: T } | { message: string };

function dot(a: number[], b: number[], weights: number[]) {
  let sum = 0;
  for (let i = 0; i < a.length; i++) sum += a[i] * b[i] * weights[i];
  return sum;
}

function dataset(points: Point[]): Dataset {
  const t0 = points[0].t;
  const time = points.map(p => p.t - t0);
  const span = time[time.length - 1];
  const weights = time.map(t => 0.35 + 0.65 * (t / span));
  const weightSum = weights.reduce((sum, w) => sum + w, 0);
  const baseline = points[0].c;
  const meanOffset = points.reduce((sum, p, i) => sum + (p.c - baseline) * weights[i], 0) / weightSum;
  const centered = points.map(p => p.c - baseline - meanOffset);
  return { t0, time, centered, weights, weightSum, mean: baseline + meanOffset,
    variance: dot(centered, centered, weights) };
}

function exponential(data: Dataset, tau: number): Basis {
  const values = data.time.map(t => Math.exp(-t / tau));
  const average = values.reduce((sum, value, i) => sum + value * data.weights[i], 0) / data.weightSum;
  const centered = values.map(v => v - average);
  return { tau, centered, mean: average, variance: dot(centered, centered, data.weights),
    covariance: dot(centered, data.centered, data.weights) };
}

function solve(data: Dataset, first: Basis, second?: Basis): Model | undefined {
  let a1 = -first.covariance / first.variance;
  let a2 = 0;
  if (second) {
    const cross = dot(first.centered, second.centered, data.weights);
    const determinant = first.variance * second.variance - cross * cross;
    if (determinant <= 1e-9 * first.variance * second.variance) return;
    a1 = (cross * second.covariance - second.variance * first.covariance) / determinant;
    a2 = (cross * first.covariance - first.variance * second.covariance) / determinant;
  }
  if (!(a1 > 0) || (second && !(a2 > 0))) return;
  const equilibriumC = data.mean + a1 * first.mean + (second ? a2 * second.mean : 0);
  const terms = [{ amplitude: a1, tau: first.tau }];
  if (second) terms.push({ amplitude: a2, tau: second.tau });
  const error = Math.max(0, data.variance + a1 * first.covariance + (second ? a2 * second.covariance : 0));
  return { t0: data.t0, equilibriumC, terms, error };
}

function search(data: Dataset, double: boolean, tauMin: number, tauMax: number,
  accept: (candidate: Model) => boolean): Model | undefined {
  const gridSize = 32;
  const logMin = Math.log(tauMin);
  const logMax = Math.log(tauMax);
  const step = (logMax - logMin) / (gridSize - 1);
  const bases = Array.from({ length: gridSize }, (_, i) => exponential(data, Math.exp(logMin + step * i)));
  let best: Model | undefined;
  const consider = (candidate: Model | undefined) => {
    if (candidate && (!best || candidate.error < best.error) && accept(candidate)) best = candidate;
  };
  for (let i = 0; i < bases.length; i++) {
    if (!double) consider(solve(data, bases[i]));
    else for (let j = i + 1; j < bases.length; j++) consider(solve(data, bases[i], bases[j]));
  }

  for (let refinement = 0; refinement < 18 && best; refinement++) {
    const spacing = step * Math.pow(0.68, refinement);
    const taus = best.terms.map(term => Math.log(term.tau));
    for (let axis = 0; axis < taus.length; axis++) {
      for (const direction of [-1, 1]) {
        const refined = taus.slice();
        refined[axis] = Math.max(logMin, Math.min(logMax, refined[axis] + direction * spacing));
        if (double && refined[0] >= refined[1]) continue;
        const [first, second] = refined.map(tau => exponential(data, Math.exp(tau)));
        consider(solve(data, first, second));
      }
    }
  }
  return best;
}

function predict(model: Model, t: number) {
  return model.terms.reduce((c, term) => c - term.amplitude * Math.exp(-(t - model.t0) / term.tau),
    model.equilibriumC);
}

function anchor(model: Model, latest: Point, riseScale: number, upperLimit: number): Model {
  const terms = model.terms.map(({ amplitude, tau }) => ({
    amplitude: amplitude * Math.exp(-(latest.t - model.t0) / tau), tau
  }));
  const total = terms.reduce((sum, term) => sum + term.amplitude, 0);
  const remaining = Math.min(upperLimit - latest.c, Math.max(model.equilibriumC - latest.c, total * riseScale, 0.25));
  const scale = total > 1e-9 ? remaining / total : 1;
  return { ...model, t0: latest.t, equilibriumC: latest.c + remaining,
    terms: terms.map(({ amplitude, tau }) => ({ amplitude: amplitude * scale, tau })) };
}

function equilibriumTime(model: Model, now: number, slopeLimitCPerH: number) {
  const limit = slopeLimitCPerH / 3600;
  const derivative = (t: number) => model.terms.reduce((slope, term) =>
    slope + term.amplitude / term.tau * Math.exp(-(t - model.t0) / term.tau), 0);
  const slowTau = model.terms[model.terms.length - 1].tau;
  let lo = now;
  // The slowest exponential bounds the decay of the sum.
  let hi = now + Math.max(0.001, slowTau * Math.log(derivative(now) / limit));
  for (let i = 0; i < 32; i++) {
    const mid = (lo + hi) / 2;
    if (derivative(mid) > limit) lo = mid;
    else hi = mid;
  }
  return Math.max(now + 0.001, hi);
}

const tooLittle = '当前温升数据太少，请稍后再试';
const unavailable = '当前温升曲线还无法预测平衡，请稍后再试';

function fitChannel(readings: Map<number, number>, now: number, slopeLimitCPerH: number, live: boolean): FitResult<ChannelFit> {
  const points = Array.from(readings, ([t, c]) => ({ t, c })).sort((a, b) => a.t - b.t);
  if (points.length < 10) return { message: tooLittle };
  const direction = live && points[points.length - 1].c < points[0].c ? -1 : 1;
  if (direction < 0) for (const point of points) point.c = -point.c;
  const latest = points[points.length - 1];
  const start = points[0];
  const span = latest.t - start.t;
  const rise = latest.c - start.c;
  const minimumSpan = live ? 5 : 20;
  if (span < minimumSpan) return { message: tooLittle };
  if (live && points.every(p => Math.abs(p.c - latest.c) <= 0.25)) {
    const model = { t0: start.t, equilibriumC: latest.c, terms: [{ amplitude: 0, tau: 1 }], error: 0 };
    return { fit: { model, latest, tEq: now, r2: 0, direction } };
  }
  if (rise < 0.5) return { message: tooLittle };
  const warming = points.findIndex(p => p.c >= start.c + Math.max(0.1, rise * 0.05));
  if (latest.t - points[warming - 1].t < minimumSpan) return { message: tooLittle };
  if (slopeLimitCPerH === 0) return { message: '斜率限值为 0 °C/h，无法预计有限达标时间' };

  // Bin-average into <=120 uniform time buckets so 0.5°C quantization steps do not jitter on every click.
  const bucketCount = Math.min(points.length, 120);
  const reduced: Point[] = [];
  if (points.length <= bucketCount) {
    reduced.push(...points);
  } else {
    for (let b = 0; b < bucketCount; b++) {
      const lo = start.t + span * b / bucketCount;
      const hi = b === bucketCount - 1 ? latest.t + 1 : start.t + span * (b + 1) / bucketCount;
      let tSum = 0, cSum = 0, cnt = 0;
      for (const p of points) {
        if (p.t >= lo && p.t < hi) { tSum += p.t; cSum += p.c; cnt++; }
      }
      if (cnt > 0) reduced.push({ t: tSum / cnt, c: cSum / cnt });
    }
    if (reduced.length === 0 || reduced[reduced.length - 1].t < latest.t) reduced.push(latest);
  }
  const postTransient = reduced.filter(p => p.t >= start.t + span * 0.15);
  const late = reduced.filter(p => p.t >= start.t + span * 0.45);
  const evaluation = postTransient.length >= 6 ? postTransient : reduced;
  const compared = dataset(evaluation);
  const lateVariance = late.length >= 3 ? dataset(late).variance : compared.variance;
  const error = (model: Model) => evaluation.reduce((sum, p, i) =>
    sum + compared.weights[i] * (p.c - predict(model, p.t)) ** 2, 0);

  const tailStart = latest.t - Math.min(180, Math.max(live ? 20 : 0, span * 0.25));
  const recent = points.filter(p => p.t >= tailStart);
  const tail = recent.length >= 2 ? recent : points.slice(-2);
  const tailSpan = latest.t - tail[0].t;
  const meanTime = tail.reduce((sum, p) => sum + (p.t - latest.t), 0) / tail.length;
  const centeredTime = tail.map(p => p.t - latest.t - meanTime);
  const timeVariance = centeredTime.reduce((sum, t) => sum + t * t, 0);
  const slope = (temperature: (p: Point) => number) =>
    tail.reduce((sum, p, i) => sum + centeredTime[i] * (temperature(p) - latest.c), 0) / timeVariance;
  const measuredSlope = slope(p => p.c);
  const upperLimit = direction > 0 ? 250 : 25;
  const accept = (model: Model) => {
    const slowTau = model.terms[model.terms.length - 1].tau;
    const margin = measuredSlope > 0 ? Math.max(0.01, measuredSlope * Math.min(slowTau, tailSpan) / 6) : 0;
    return model.equilibriumC < upperLimit && model.equilibriumC >= latest.c + margin;
  };
  const score = (model: Model) => {
    const rmse = Math.sqrt(error(model) / compared.weightSum);
    // Prefer double-exponential consistently on longer runs so 0.5°C quantization steps do not flip models.
    const bias = span >= 120 && model.terms.length === 2 ? -0.02 : 0;
    return rmse + bias;
  };
  const tauMin = Math.max(0.1, span / 200);
  const tauMax = Math.min(4800, Math.max(live ? 600 : 1800, span * 5));
  const candidates = [
    postTransient.length >= 3 ? search(dataset(postTransient), false, tauMin, tauMax, accept) : undefined,
    search(dataset(reduced), true, tauMin, tauMax, accept)
  ];
  let selected: Model | undefined;
  let bestScore = Infinity;
  for (const candidate of candidates) {
    if (!candidate) continue;
    const value = score(candidate);
    if (value < bestScore) {
      selected = candidate;
      bestScore = value;
    }
  }
  if (!selected) return { message: unavailable };

  const derivativeAtNow = selected.terms.reduce((sum, term) =>
    sum + term.amplitude / term.tau * Math.exp(-(latest.t - selected.t0) / term.tau), 0);
  const remainingBase = selected.terms.reduce((sum, term) =>
    sum + term.amplitude * Math.exp(-(latest.t - selected.t0) / term.tau), 0);
  // Only carry forward gentle copper-resistance creep when already near equilibrium (remainingBase < 2°C).
  // During active warming, do not scale the whole remaining rise by a noisy quantized tail slope.
  let riseScale = 1;
  if (remainingBase < 2 && derivativeAtNow > 1e-6 && measuredSlope > derivativeAtNow) {
    riseScale = Math.min(measuredSlope / derivativeAtNow, 1 + 1.5 / Math.max(0.05, remainingBase));
  }
  const model = anchor(selected, latest, riseScale, upperLimit);
  const tEq = equilibriumTime(model, now, slopeLimitCPerH > 0 ? slopeLimitCPerH : 2);
  const r2 = lateVariance > 0 && compared.variance > 0 ? 1 - error(selected) / compared.variance : 0;
  return { fit: { model, latest, tEq, r2, direction } };
}

function projection(channel: ChannelFit, xEnd: number): ThermalFitOverlay {
  const { model, latest, tEq, r2, direction } = channel;
  return {
    model: model.terms.length === 2 ? 'double' : 'single',
    equilibriumC: direction * model.equilibriumC, tEq, xEnd, r2,
    points: Array.from({ length: 201 }, (_, i) => {
      if (i === 0) return { t: latest.t, c: direction * latest.c };
      const t = latest.t + (xEnd - latest.t) * i / 200;
      return { t, c: direction * predict(model, t) };
    })
  };
}

export function fitThermalChannels(
  samples: ThermalSample[], slopeLimitCPerH = 2, maxRunS = Infinity, live = false
): FitResult<ThermalFitPrediction> {
  const coil = new Map<number, number>();
  const mos = new Map<number, number>();
  let now = -Infinity;
  for (const { t, motorC, mosC } of samples) {
    if (!Number.isFinite(t)) continue;
    now = Math.max(now, t);
    if (motorC !== null && Number.isFinite(motorC)) coil.set(t, motorC);
    if (mosC != null && Number.isFinite(mosC)) mos.set(t, mosC);
  }
  const coilFit = fitChannel(coil, now, slopeLimitCPerH, live);
  const mosFit = fitChannel(mos, now, slopeLimitCPerH, live);
  if ('message' in coilFit && 'message' in mosFit) {
    return coilFit.message === tooLittle ? mosFit : coilFit;
  }
  const tEq = Math.max('fit' in coilFit ? coilFit.fit.tEq : now, 'fit' in mosFit ? mosFit.fit.tEq : now);
  const xEnd = Math.max(now, Math.min(tEq * 1.1, Math.max(now * 5, 3600), maxRunS > 0 ? maxRunS : Infinity));
  return { fit: {
    coil: 'fit' in coilFit ? projection(coilFit.fit, xEnd) : undefined,
    mos: 'fit' in mosFit ? projection(mosFit.fit, xEnd) : undefined,
    tEq, xEnd
  } };
}

export function fitThermalRise(
  samples: Pick<Sample, 't' | 'motorC'>[], slopeLimitCPerH = 2, maxRunS = Infinity
): FitResult<ThermalFitOverlay> {
  const result = fitThermalChannels(samples, slopeLimitCPerH, maxRunS);
  if ('message' in result) return result;
  return result.fit.coil ? { fit: result.fit.coil } : { message: tooLittle };
}
