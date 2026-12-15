import type { ChannelMeta, Sample } from '../types';
import type uPlot from 'uplot';

// A gap is a drawing break only. It must never become an extra frame in the fit or the export.
export function scopeData(samples: Sample[], channels: ChannelMeta[], fitEnd?: number): uPlot.AlignedData {
  if (!samples.length) return [[0, 1], ...channels.map(() => [null, null])];
  const time: number[] = [];
  const columns: (number|null)[][] = channels.map(() => []);
  function gap(t: number) {
    time.push(t);
    for (const col of columns) col.push(null);
  }
  for (const s of samples) {
    if (s.gapBefore && time.length) gap((time[time.length-1]+s.t)/2);
    time.push(s.t);
    for (let j=0; j<channels.length; j++) {
      const value=s[channels[j].key];
      columns[j].push(typeof value==='number' && Number.isFinite(value) ? value : null);
    }
  }
  if (fitEnd!==undefined) gap(fitEnd);
  return [time, ...columns];
}

export function lastMeasuredIndex(length:number, fitExtended:boolean) {
  return length - (fitExtended ? 2 : 1);
}
