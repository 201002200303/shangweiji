"""Render the controller's recorded verdict and thermal traces with the Python standard library."""
import argparse
import csv
from html import escape
import json
import math
from pathlib import Path


CONCLUSIONS = {
    "measured_equilibrium": "国标热平衡达标",
    "predicted_equilibrium": "指数拟合提前预估",
    "target_temp_equilibrium": "目标温度热平衡达标",
    "unsustainable_overtemp": "达到线圈温限，给定电流不可持续",
    "unsustainable_mos_overtemp": "达到驱动 MOS 温限，给定电流不可持续",
    "unsustainable_derating": "检测到驱动降额，给定电流不可持续",
    "aborted_overtemp": "线圈过温中止",
    "aborted_mos_overtemp": "驱动 MOS 过温中止",
    "aborted_derating": "驱动降额中止",
    "aborted_ntc_overtemp": "外部测点过温中止",
    "aborted_slip": "夹具打滑中止",
    "aborted_stale_motor": "线圈反馈超龄中止",
    "aborted_stale_ntc": "外部测温反馈超龄中止",
    "aborted_stale_angle": "轴角反馈超龄中止",
    "aborted_stale_torque": "扭矩反馈超龄中止",
    "aborted_rate": "温升过快中止",
    "aborted_frozen_sensor": "线圈温度反馈冻结中止",
    "aborted_timeout": "达到试验总时限",
    "verification_failed": "恒流复核未达标",
    "aborted_cancelled": "操作者中途停止 · 已输出当前阶段报告",
    "aborted_runtime": "试验运行中止",
    "aborted": "试验中止",
}

PHASES = {
    "FixedCurrent": "恒流测温",
    "PreHeat": "快速预热",
    "RatedProbe": "额定采集与拟合",
    "SeekCurrent": "控温寻流",
    "VerifyHold": "开环恒流复核",
}

MEASUREMENTS = (
    "time_s", "coil_c", "mos_c", "ntc_c", "ambient_c", "delta_t_c", "cmd_current_a",
    "actual_current_a", "torque_nm", "cmd_load_nm", "slope_k_per_h", "pred_eq_c", "pred_r2",
)
GB755_SLOPE = 2.0


def number(value):
    try:
        value = float(value)
    except (TypeError, ValueError):
        return None
    return value if math.isfinite(value) else None


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8-sig")) if path.exists() else {}


def read_points(path):
    points = []
    with path.open(encoding="utf-8-sig", newline="") as stream:
        for source in csv.DictReader(stream):
            row = {key: number(source.get(key)) for key in MEASUREMENTS}
            if row["time_s"] is not None:
                row["phase"] = source.get("phase", "")
                row["derated"] = str(source.get("derated", "")).lower() in {"1", "true"}
                points.append(row)
    return points


def fmt(value, unit="", precision=2):
    if value is None:
        return "—"
    if round(value, precision) == 0:
        value = 0.0
    return f"{value:.{precision}f}{(' ' + unit) if unit else ''}"


def measure(meta, run, result, points):
    values = meta.get("plan", {}).get("Values", {})
    work_mode = result.get("workMode") or values.get("workMode", "stall")
    rotary = work_mode == "rotary"
    speed = number(result.get("speedRpm", values.get("speedRpm"))) if rotary else 0
    condition = "堵转 0 rpm"
    if rotary:
        load = "空载" if values.get("mode") == "fixed-current" and number(values.get("loadTorqueNm")) == 0 else "带载"
        condition = f"恒速 {speed:.12g} rpm {load}" if speed is not None else f"恒速转动{load}"
    conclusion = result.get("conclusion") or "aborted"
    unconfirmed = run.get("stop") not in {None, "Confirmed"}
    equilibrium = conclusion in {"measured_equilibrium", "target_temp_equilibrium"} and not unconfirmed
    simulated = bool(meta.get("simulated"))
    source = "合成演练" if simulated else "台架实测"
    last = points[-1] if points else {}
    slope = number(result.get("slopeKPerH"))
    if slope is None:
        slope = last.get("slope_k_per_h")
    mos_slope = number(result.get("mosSlopeKPerH"))
    gb755 = (equilibrium and slope is not None and abs(slope) <= GB755_SLOPE
             and (mos_slope is None or abs(mos_slope) <= GB755_SLOPE))
    label = CONCLUSIONS.get(conclusion, "试验中止")
    if rotary:
        label = label.replace("恒流复核", "恒载复核").replace("给定电流", "给定负载")
    if conclusion == "measured_equilibrium" and not gb755:
        label = "达到设定热平衡条件"
    initial = number(result.get("initialCoilC"))
    if initial is None and points:
        initial = points[0]["coil_c"]
    heat_time = number(result.get("heatTimeS", result.get("warmupS"))) if conclusion.startswith("unsustainable_") else None
    if heat_time is None and conclusion.startswith("unsustainable_"):
        heat_time = last.get("time_s")
    fit = result.get("fit") or {}
    predicted = number(result.get("predictedEquilibriumC"))
    if predicted is None:
        predicted = last.get("pred_eq_c")
    r2 = number(fit.get("r2"))
    if r2 is None:
        r2 = last.get("pred_r2")
    summary = f"{source} · {condition} · {label}"
    if unconfirmed:
        summary += " · 停机未确认"
    measured_torque = number(result.get("equilibriumTorqueNm")) if equilibrium else None
    target_rotary = rotary and values.get("mode") == "target-temp"
    return dict(
        summary=summary, conclusion=conclusion, conclusionText=label,
        reason=result.get("reason") or run.get("error") or "", stop=run.get("stop"),
        stopMessage=run.get("stopMessage"), simulated=simulated,
        mode=values.get("mode"), workMode=work_mode, speedRpm=speed, workCondition=condition,
        sample=values.get("sample") or "未填写",
        equilibriumPassed=equilibrium, gb755Passed=gb755, slopeLimitKPerH=number(values.get("slopeLimitKPerH")),
        equilibriumCoilC=number(result.get("equilibriumCoilC")) if equilibrium else None,
        equilibriumMosC=number(result.get("equilibriumMosC")) if equilibrium else None,
        equilibriumDeltaC=number(result.get("equilibriumDeltaC")) if equilibrium else None,
        equilibriumCurrentA=number(result.get("equilibriumCurrentA")) if equilibrium else None,
        equilibriumTorqueNm=measured_torque,
        equilibriumLoadNm=number(result.get("equilibriumLoadNm")) if equilibrium else None,
        maxContinuousRotaryTorqueNm=abs(measured_torque) if target_rotary and measured_torque is not None else None,
        slopeKPerH=slope, mosSlopeKPerH=mos_slope, predictedEquilibriumC=predicted, tauS=number(fit.get("tauS")), r2=r2,
        derated=bool(result.get("derated")) or any(row["derated"] for row in points),
        initialCoilC=initial, lastCoilC=last.get("coil_c"), lastMosC=last.get("mos_c"), lastDeltaC=last.get("delta_t_c"),
        lastCommandA=last.get("cmd_current_a"), lastCommandLoadNm=last.get("cmd_load_nm"), lastActualCurrentA=last.get("actual_current_a"),
        lastTorqueNm=last.get("torque_nm"), elapsedS=last.get("time_s"), heatTimeS=heat_time,
        stableFromS=number(result.get("stableFromS")), stableToS=number(result.get("stableToS")),
        windowStartS=number(result.get("windowStartS")), windowStartDeltaC=number(result.get("windowStartDeltaC")),
        sampleCount=len(points),
    )


def segments(points, key):
    start = 0
    for i, row in enumerate(points):
        if row[key] is None:
            if start < i:
                yield list(downsample(points[start:i], key))
            start = i + 1
    if start < len(points):
        yield list(downsample(points[start:], key))


def downsample(points, key):
    stride = max(1, math.ceil(len(points) / 800))
    for start in range(0, len(points), stride):
        bucket = [row for row in points[start:start + stride] if row[key] is not None]
        if bucket:
            extremes = (bucket[0], min(bucket, key=lambda row: row[key]),
                        max(bucket, key=lambda row: row[key]), bucket[-1])
            for time in sorted({row["time_s"]: row[key] for row in extremes}.items()):
                yield time


def plot(points, metrics, result):
    if not points:
        return "<p>停机前未取得测量点。</p>"
    rotary = metrics["workMode"] == "rotary"
    setpoint = ("cmd_load_nm", "给定负载", "#175eae", False, ' stroke-dasharray="5 3"') if rotary else (
        "cmd_current_a", "给定电流", "#175eae", False, ' stroke-dasharray="5 3"')
    curves = (
        ("coil_c", "线圈温度", "#b4313d", True, ""),
        ("mos_c", "驱动 MOS", "#c77c09", True, ""),
        ("delta_t_c", "净温升", "#9b4c13", True, ""),
        ("ntc_c", "外接 NTC", "#425b2c", True, ' stroke-dasharray="2 4"'),
        ("ambient_c", "环境温度", "#53616f", True, ' stroke-dasharray="4 4"'),
        setpoint,
        ("actual_current_a", "实测相电流", "#007287", False, ""),
        ("torque_nm", "实测扭矩", "#764ca4", False, ""),
    )
    traces = {key: list(segments(points, key)) for key, _, _, _, _ in curves}
    start, end = points[0]["time_s"], points[-1]["time_s"]
    time_span = max(1, end - start)
    x0, y0, width, height = 72, 40, 776, 348

    def x(t):
        return x0 + width * (t - start) / time_span

    axes = [[0], [0]]
    for key, _, _, left, _ in curves:
        axes[0 if left else 1].extend(v for part in traces[key] for _, v in part)
    fit = result.get("fit") or {}
    origin, amplitude, offset, tau = (number(fit.get(k)) for k in ("originS", "amplitudeC", "offsetC", "tauS"))
    fitted = []
    if None not in (origin, amplitude, offset, tau) and tau > 0 and origin <= end:
        fit_start = max(start, origin)
        for index in range(121):
            t = fit_start + (end - fit_start) * index / 120
            fitted.append((t, offset - amplitude * math.expm1(-(t - origin) / tau)))
        axes[0].extend(v for _, v in fitted)
    window_start, window_delta = metrics["windowStartS"], metrics["windowStartDeltaC"]
    slope_limit = []
    if None not in (window_start, window_delta) and window_start < end:
        slope_limit = [(window_start, window_delta), (end, window_delta + GB755_SLOPE * (end - window_start) / 3600)]
        axes[0].extend(v for _, v in slope_limit)

    ranges = []
    for axis in axes:
        lo, hi = min(axis), max(axis)
        gap = max(1, (hi - lo) * 0.05)
        ranges.append((lo - gap, hi + gap))

    def y(value, axis):
        lo, hi = ranges[axis]
        return y0 + height * (hi - value) / (hi - lo)

    grid, marks, data = [], [], []
    for i in range(6):
        pos = y0 + height * (1 - i / 5)
        grid.append(f'<path d="M{x0} {pos:.1f}h{width}" stroke="#e0e6eb"/>')
        for axis, label_x, anchor in ((0, x0 - 8, "end"), (1, x0 + width + 8, "start")):
            lo, hi = ranges[axis]
            tick = lo + (hi - lo) * i / 5
            grid.append(f'<text x="{label_x}" y="{pos + 4:.1f}" text-anchor="{anchor}">{tick:.1f}</text>')
        t = start + time_span * i / 5
        grid.append(f'<text x="{x(t):.1f}" y="{y0 + height + 25}" text-anchor="middle">{t:.0f}</text>')
    band_start = metrics["stableFromS"]
    if band_start is not None:
        a, b = max(start, band_start), min(end, metrics["stableToS"] or end)
        if b > a:
            marks.append(f'<rect x="{x(a):.1f}" y="{y0}" width="{x(b) - x(a):.1f}" height="{height}" fill="#d2ede3"><title>热平衡判定区 {a:.0f}–{b:.0f} s</title></rect>')
    phases = []
    previous = None
    for row in points:
        if row["phase"] == previous:
            continue
        previous = row["phase"]
        name = PHASES.get(previous, previous)
        if rotary:
            name = {"FixedCurrent": "恒载测温", "SeekCurrent": "控温寻载", "VerifyHold": "开环恒载复核"}.get(previous, name)
        t = row["time_s"]
        phases.append(f"{escape(name)} {t:.0f} s")
        if len(phases) > 1:
            marks.append(f'<path d="M{x(t):.1f} {y0}v{height}" stroke="#798490" stroke-dasharray="4 4"><title>{escape(name)} · {t:.0f} s</title></path>')

    def line(samples, name, color, axis, style):
        if len(samples) == 1:
            t, v = samples[0]
            data.append(f'<circle cx="{x(t):.1f}" cy="{y(v, axis):.1f}" r="2.5" fill="{color}"><title>{name}</title></circle>')
        elif samples:
            coords = " ".join(f"{x(t):.1f},{y(v, axis):.1f}" for t, v in samples)
            data.append(f'<polyline points="{coords}" stroke="{color}"{style}><title>{name}</title></polyline>')

    legend = []
    for key, name, color, left, style in curves:
        for part in traces[key]:
            line(part, name, color, 0 if left else 1, style)
        if traces[key]:
            legend.append(f'<span style="color:{color}">{name}</span>')
    if slope_limit:
        name = f"GB/T 755 参考线 +{GB755_SLOPE:g} K/h"
        line(slope_limit, name, "#465523", 0, ' stroke-dasharray="8 4"')
        legend.append(f'<span style="color:#465523">{name}</span>')
    if fitted:
        line(fitted, "净温升指数拟合", "#b02d82", 0, ' stroke-dasharray="2 4"')
        legend.append('<span style="color:#b02d82">净温升指数拟合</span>')
    if band_start is not None:
        legend.append('<span class="band">热平衡判定区</span>')
    return f"""<div class="legend">{"".join(legend)}</div>
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 930 445" role="img" aria-label="温度、温升、电流和扭矩随时间变化">
<defs><clipPath id="plot"><rect x="{x0}" y="{y0}" width="{width}" height="{height}"/></clipPath></defs>
<text x="{x0}" y="22">温度 °C / 温升 K</text><text x="{x0 + width}" y="22" text-anchor="end">相电流 A / 扭矩 N·m</text>
{"".join(marks)}{"".join(grid)}<rect x="{x0}" y="{y0}" width="{width}" height="{height}" stroke="#9eabb5" fill="none"/>
<g clip-path="url(#plot)" fill="none" stroke-width="2">{"".join(data)}</g>
<text x="460" y="440" text-anchor="middle">试验时间 (s)</text></svg>
<p>阶段分界 · {" → ".join(phases)}</p>"""


def report(metrics, run, points, result):
    m = metrics
    rotary = m["workMode"] == "rotary"
    target_rotary = rotary and m["mode"] == "target-temp"
    fixed_mode = "恒载测热平衡" if rotary else "恒流测热平衡"
    mode = {"fixed-current": fixed_mode, "target-temp": "按目标温度寻优"}.get(m["mode"], "—")
    title = m["conclusionText"] if m["conclusion"] == "aborted_cancelled" else f"{m['workCondition']} · 热平衡自动寻优"
    if m["gb755Passed"]:
        criterion = f"按 GB/T 755 斜率判据达标（≤ {GB755_SLOPE:g} K/h）"
    elif m["equilibriumPassed"]:
        criterion = f"实测达到设定的斜率限值（≤ {fmt(m['slopeLimitKPerH'], 'K/h')}），超过 GB/T 755 的 2 K/h 判据"
    else:
        criterion = "未取得达到 GB/T 755 斜率判据的实测结论"
    items = [
        ("实测平衡线圈温度", fmt(m["equilibriumCoilC"], "°C")),
        ("实测平衡 MOS 温度", fmt(m["equilibriumMosC"], "°C")),
        ("实测平衡净温升", fmt(m["equilibriumDeltaC"], "K")),
        ("最终线圈斜率", fmt(m["slopeKPerH"], "°C/h")),
        ("最终 MOS 斜率", fmt(m["mosSlopeKPerH"], "°C/h")),
        ("对应实测相电流" if target_rotary else "平衡相电流", fmt(m["equilibriumCurrentA"], "A", 3)),
        ("最大持续转动扭矩" if target_rotary else "实测持续扭矩",
         fmt(m["maxContinuousRotaryTorqueNm"] if target_rotary else m["equilibriumTorqueNm"], "N·m", 3)),
        ("驱动降额", "已触发" if m["derated"] else "未触发"),
    ]
    if rotary:
        items.append(("恒载复核扭矩给定" if target_rotary else "恒载扭矩给定", fmt(m["equilibriumLoadNm"], "N·m", 3)))
    if m["predictedEquilibriumC"] is not None:
        items.extend([("预估平衡线圈温度", fmt(m["predictedEquilibriumC"], "°C")),
                      ("指数拟合 R²", fmt(m["r2"], precision=4)), ("时间常数 τ", fmt(m["tauS"], "s"))])
    if m["heatTimeS"] is not None:
        items.append(("升温至保护触发耗时", fmt(m["heatTimeS"], "s")))
    if not m["equilibriumPassed"]:
        command = ("终点给定负载", fmt(m["lastCommandLoadNm"], "N·m", 3)) if rotary else (
            "终点给定电流", fmt(m["lastCommandA"], "A", 3))
        items.extend([("采样点数", str(m["sampleCount"])), ("已记录时间", fmt(m["elapsedS"], "s")),
                      ("初始线圈温度", fmt(m["initialCoilC"], "°C")),
                      ("终点线圈温度", fmt(m["lastCoilC"], "°C")),
                      ("终点 MOS 温度", fmt(m["lastMosC"], "°C")),
                      ("终点净温升", fmt(m["lastDeltaC"], "K")),
                      command,
                      ("终点实测相电流", fmt(m["lastActualCurrentA"], "A", 3)),
                      ("终点实测扭矩", fmt(m["lastTorqueNm"], "N·m", 3))])
    cards = "".join(f"<div><dt>{name}</dt><dd>{value}</dd></div>" for name, value in items)
    reason = f"<p>{escape(str(m['reason']))}</p>" if m["reason"] else ""
    stop = f"<p>{escape(str(run['stopMessage']))}</p>" if run.get("stopMessage") else ""
    return f"""<!doctype html><html lang="zh-CN"><meta charset="utf-8">
<title>{escape(title)}</title>
<style>
body{{font:15px/1.55 system-ui,sans-serif;color:#173446;margin:24px auto;padding:0 18px;max-width:1050px}}
h1{{font-size:1.6rem;margin:.4em 0}}h2{{font-size:1.25rem}}
dl{{display:grid;grid-template-columns:repeat(auto-fit,minmax(145px,1fr));gap:8px}}
dl div{{background:#f0f5f7;border-radius:5px;padding:8px}}dt{{font-size:.88rem}}dd{{margin:0;font-weight:600}}
.legend{{display:flex;flex-wrap:wrap;gap:6px 14px;font-size:.82rem}}.band{{padding:0 4px;background:#d2ede3}}
svg{{display:block;width:100%;height:auto;margin:8px 0;font-size:13px}}
</style>
<body><main data-conclusion="{escape(m['conclusion'])}">
<h1>{escape(title)}</h1><p>{escape(m['summary'])} · {mode} · 样品 {escape(str(m['sample']))}</p>
<p>{criterion}。扭矩为传感器端实测值。</p>{reason}{stop}
<dl>{cards}</dl><h2>热平衡过程</h2>{plot(points, m, result)}</main></body></html>"""


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("csv", "meta", "out"):
        parser.add_argument("--" + name, required=True, type=Path)
    args = parser.parse_args()
    meta = read_json(args.meta)
    result = read_json(args.meta.with_name("thermal-result.json"))
    run = read_json(args.meta.with_name("result.json"))
    points = read_points(args.csv)
    metrics = measure(meta, run, result, points)
    args.out.mkdir(parents=True, exist_ok=True)
    (args.out / "metrics.json").write_text(json.dumps(metrics, ensure_ascii=False, indent=2, allow_nan=False), encoding="utf-8")
    (args.out / "report.html").write_text(report(metrics, run, points, result), encoding="utf-8")


if __name__ == "__main__":
    main()
