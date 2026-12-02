import uPlot from 'uplot';

export interface PlotInteractionOptions {
  onZoomStateChange?: (zoomed: boolean) => void;
}

/**
 * Attach oscilloscope-grade mouse interactions to a uPlot instance:
 * - Wheel: zoom X centered at cursor (or zoom Y when cursor is over left Y-axis or Shift is held)
 * - Right/Middle drag (or Alt + Left drag): pan X (and Y if zoomed)
 * - Double click: reset zoom to auto
 */
export function attachPlotInteractions(
  u: uPlot,
  opts?: PlotInteractionOptions
): () => void {
  const over = u.over;
  const root = u.root;
  let isZoomed = false;

  const setZoomed = (next: boolean) => {
    if (isZoomed !== next) {
      isZoomed = next;
      opts?.onZoomStateChange?.(next);
    }
  };

  const resetZoom = () => {
    setZoomed(false);
    u.setData(u.data, true);
  };

  const onWheel = (e: WheelEvent) => {
    e.preventDefault();
    const rect = over.getBoundingClientRect();
    const cssX = e.clientX - rect.left;
    const cssY = e.clientY - rect.top;
    const factor = e.deltaY < 0 ? 0.78 : 1.28;

    const overYAxis = e.clientX < rect.left || e.shiftKey;
    if (overYAxis) {
      const yMin = u.scales.y.min;
      const yMax = u.scales.y.max;
      if (yMin == null || yMax == null || !Number.isFinite(yMin) || !Number.isFinite(yMax)) return;
      const anchor = u.posToVal(Math.max(0, Math.min(rect.height, cssY)), 'y');
      const newMin = anchor - (anchor - yMin) * factor;
      const newMax = anchor + (yMax - anchor) * factor;
      if (newMax - newMin > 1e-6) {
        setZoomed(true);
        u.setScale('y', { min: newMin, max: newMax });
      }
      return;
    }

    const xs = u.data[0];
    if (!xs || xs.length < 2) return;
    const dataMin = xs[0];
    const dataMax = xs[xs.length - 1];
    const xMin = u.scales.x.min ?? dataMin;
    const xMax = u.scales.x.max ?? dataMax;
    const span = xMax - xMin;
    if (!(span > 0)) return;

    const anchor = u.posToVal(Math.max(0, Math.min(rect.width, cssX)), 'x');
    let newMin = anchor - (anchor - xMin) * factor;
    let newMax = anchor + (xMax - anchor) * factor;
    const minSpan = Math.max(0.02, (dataMax - dataMin) * 0.002);

    if (newMax - newMin < minSpan) return;
    if (newMax - newMin >= dataMax - dataMin) {
      newMin = dataMin;
      newMax = dataMax;
      setZoomed(false);
    } else {
      if (newMin < dataMin) {
        newMax = Math.min(dataMax, newMax + (dataMin - newMin));
        newMin = dataMin;
      }
      if (newMax > dataMax) {
        newMin = Math.max(dataMin, newMin - (newMax - dataMax));
        newMax = dataMax;
      }
      setZoomed(true);
    }
    u.setScale('x', { min: newMin, max: newMax });
  };

  let panStartX = 0;
  let panStartY = 0;
  let panXMin = 0;
  let panXMax = 0;
  let panYMin = 0;
  let panYMax = 0;
  let panning = false;

  const onMouseDown = (e: MouseEvent) => {
    const isPan = e.button === 1 || e.button === 2 || (e.button === 0 && e.altKey);
    if (!isPan) return;
    e.preventDefault();
    e.stopPropagation();
    const xMin = u.scales.x.min;
    const xMax = u.scales.x.max;
    const yMin = u.scales.y.min;
    const yMax = u.scales.y.max;
    if (xMin == null || xMax == null) return;
    panning = true;
    panStartX = e.clientX;
    panStartY = e.clientY;
    panXMin = xMin;
    panXMax = xMax;
    panYMin = yMin ?? 0;
    panYMax = yMax ?? 1;
    over.style.cursor = 'grabbing';
  };

  const onMouseMove = (e: MouseEvent) => {
    if (!panning) return;
    const rect = over.getBoundingClientRect();
    const dx = e.clientX - panStartX;
    const dy = e.clientY - panStartY;
    const xSpan = panXMax - panXMin;
    const ySpan = panYMax - panYMin;
    if (rect.width > 0 && xSpan > 0) {
      const shiftX = -(dx / rect.width) * xSpan;
      setZoomed(true);
      u.setScale('x', { min: panXMin + shiftX, max: panXMax + shiftX });
    }
    if (rect.height > 0 && ySpan > 0 && e.shiftKey) {
      const shiftY = (dy / rect.height) * ySpan;
      u.setScale('y', { min: panYMin + shiftY, max: panYMax + shiftY });
    }
  };

  const onMouseUp = () => {
    if (!panning) return;
    panning = false;
    over.style.cursor = '';
  };

  const onContextMenu = (e: MouseEvent) => {
    e.preventDefault();
  };

  const onDblClick = (e: MouseEvent) => {
    e.preventDefault();
    resetZoom();
  };

  root.addEventListener('wheel', onWheel, { passive: false });
  over.addEventListener('mousedown', onMouseDown, { capture: true });
  window.addEventListener('mousemove', onMouseMove);
  window.addEventListener('mouseup', onMouseUp);
  over.addEventListener('contextmenu', onContextMenu);
  over.addEventListener('dblclick', onDblClick);

  return () => {
    root.removeEventListener('wheel', onWheel);
    over.removeEventListener('mousedown', onMouseDown, { capture: true });
    window.removeEventListener('mousemove', onMouseMove);
    window.removeEventListener('mouseup', onMouseUp);
    over.removeEventListener('contextmenu', onContextMenu);
    over.removeEventListener('dblclick', onDblClick);
  };
}
