"""Peak-to-peak angular lost motion at the two target extrema, including compliance."""
import argparse
import csv
import json
import statistics
from pathlib import Path

parser = argparse.ArgumentParser()
for name in ("csv", "meta", "out"):
    parser.add_argument("--" + name, required=True, type=Path)
args = parser.parse_args()
meta = json.loads(args.meta.read_text(encoding="utf-8-sig"))
offsets=[]
cycles = {}
with args.csv.open(encoding="utf-8-sig", newline="") as stream:
    for row in csv.DictReader(stream):
        if row.get("pair_delta_ms"): offsets.append(float(row["pair_delta_ms"]))
        if int(row["is_formal"]):
            cycles.setdefault(int(row["cycle"]), []).append(tuple(float(row[k]) for k in
                ("target_nm", "corrected_nm", "theta_g_arcmin")))
results = []
for cycle, rows in cycles.items():
    hi, lo = max(rows), min(rows)
    if lo[0] >= 0 or hi[0] <= 0:
        raise ValueError(f"Incomplete reversal in cycle {cycle}")
    results.append(dict(cycle=cycle, positiveNm=hi[1], negativeNm=lo[1],
                        spanArcmin=abs(hi[2]-lo[2])))
mean = statistics.mean(r["spanArcmin"] for r in results)
source = "合成演练，不能用于验收" if meta["simulated"] else "台架测量"
import math
mode = {"simulated": "仿真测角", "dual": "双端直接测角", "single": "单端测角（假定输出固定）"}.get(
    "simulated" if meta["simulated"] else meta.get("angleSource"), "历史测角方式未确认")
timing = (f"板卡减辅助接收时差中位数 {statistics.median(offsets):.3f} ms · P95 {sorted(offsets)[math.ceil(.95*len(offsets))-1]:.3f} ms"
          if offsets else "无配对时间")
summary = f"{source} · {mode} · {len(results)} 圈平均峰间角差 {mean:.4f} 角分"
args.out.mkdir(exist_ok=True)
(args.out/"metrics.json").write_text(json.dumps(dict(summary=summary, meanArcmin=mean,
    cycles=results), ensure_ascii=False, indent=2), encoding="utf-8")
height = 36*len(results)+24
scale = 320/(max(r["spanArcmin"] for r in results) or 1)
bars = []
for i, r in enumerate(results):
    y, value = 36*i+8, r["spanArcmin"]
    bars.append(f'<text x="0" y="{y+15}">#{r["cycle"]}</text>'
                f'<rect x="44" y="{y}" width="{scale*value}" height="18" fill="#087f85"/>'
                f'<text x="375" y="{y+15}">{value:.4f}</text>'
                f'<text x="470" y="{y+15}">{r["positiveNm"]:.3f} / {r["negativeNm"]:.3f}</text>')
(args.out/"report.html").write_text(f"""<!doctype html><meta charset="utf-8">
<style>body{{font:16px/1.6 system-ui;color:#183342;margin:5%}}svg{{width:100%}}</style>
<body><h1>低扭矩背隙</h1><p>{summary}</p><p>{timing}</p><p>实测扭矩按传感器端记录。串联时请核对归档中的测量位置。</p>
<p>取每圈指令正负峰时的角差绝对值，包含弹性变形。右列为对应反馈扭矩（N·m），请核对跟踪情况。此值不能直接当作纯几何齿隙。</p>
<h3>逐圈角差（角分）与实测扭矩</h3>
<svg viewBox="0 0 625 {height}">{"".join(bars)}</svg></body>""", encoding="utf-8")
