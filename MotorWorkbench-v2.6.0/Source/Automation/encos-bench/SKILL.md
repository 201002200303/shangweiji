---
name: encos-bench
description: 用极简 Python SDK（Bench）直接操控本地运行中的 MotorWorkbench 测功台架：自动找端口、零样板代码直跑实机标定/开环/堵转/刚度与自定义传感器同步实验，实时示波、硬件急停与 5 ms 自动归档全由桌面端托管。
---

# ENCOS 测功台架工具卡（第一性原理 · Python 直调）

> **核心定位**：MotorWorkbench 桌面端负责占串口、5 ms 通信、实时示波、硬件急停和自动存盘；**你直接写短 Python 调 `Bench` 完成实验与分析**，比走 MCP 快、比自己重写串口协议安全十倍。

## 五条硬规矩
1. **先分析意图、1 句话确认再开机（防跑错）**：收到要求后，先调 `b.info()` 看一眼当前串口、模组、限流，再把你的理解浓缩成 3 行人话问实验者：“准备跑 **[模式 / 波形 / 峰值 / 周期与圈数 / 保护条件]**，确认按这个直接上实机吗？”——**得到肯定回答后立刻跑实机**。
2. **直接写 Python 调 `Bench()`**：自动发现本机端口与设备标识，不要问端口、不要手写串口协议。
3. **绝不擅自虚拟演练**：得到确认后直接跑实机；只有用户明确说“仿真/演练”时才用虚拟板。
4. **绝不擅自打包成试验包**：平时跑完脚本、算好数据、画好图就结束；只有用户明确说“做成软件里的固定试验包”时才写 `Experiments/<id>/manifest.json`。
5. **安全与日志**：板卡保护以桌面端为准（如需临时调高限流用 `set_current_limit`，跑完在 `finally` 恢复原值，不写 Flash）；每次运行全量 5 ms 日志自动保存在 `res["archivePath"]`（`%LocalAppData%\MotorWorkbench\Runs\`）。

---

## 一、核心原语一览（`from Automation.mwb import Bench`）

| 调用 | 作用 |
| --- | --- |
| `b = Bench()` | 自动连上运行中的 MotorWorkbench（如未连串口则 `b.connect("COM13")`） |
| `b.info()` | 1 次拿到串口、固件、当前角度/扭矩/温度、装夹 `Kt`、板卡限流 |
| `b.zero()` | 空载静止归零 DYN-200 |
| `b.verify(target, current=10, speed=20)` | 稳态验证（不准再调 `b.calibrate(max_nm)` 自动扫点并载入） |
| `b.identify("motor" \| "dynamic", max_a=6, lock_v=2.5)` | 双向阶梯辨识电机 `Kt` 或轴系刚度 |
| `b.openloop(mode, amp, freq, duration, brake_v=0, ...)` | 开环正弦/三角/方波（`current`/`position`/`speed`，`brake_v=0` 即关制动） |
| `b.stall(peak, period, duration, shape="sine", lock_v=2.5)` | 电流主导自适应堵转 / 正弦堵转 |
| `b.run_steps(steps, repeat_count=1, on_tick=fn)` | 跑任意多段自定义序列，并可挂 `on_tick(state)` 做实时监控/保护/同步读外部串口 |
| `prev = b.set_current_limit(50)` | 临时调整板卡 RAM 限流（不写 Flash，结束调回 `prev`） |
| `b.samples()` / `b.estop()` / `b.clear()` | 拉取全量 5 ms 采样点 / 硬件锁存急停 / 清故障 |

---

## 二、3 个可直接改写的 Python 示例模板

### 示例 1：常规标定 + 正弦堵转（5 行跑完）
```python
from Automation.mwb import Bench

b = Bench()
print(b.info())
b.zero()
v = b.verify(5.0, current=10, speed=20)
if not v["passed"]:
    b.calibrate(8.0, current=10, speed=20)
res = b.stall(peak=6.0, period=7.0, duration=14.0, shape="sine", lock_v=2.5, current_limit=10)
print(res)  # 含 torqueRmsErrNm 与自动保存目录 archivePath
```

### 示例 2：先调制动电压 + 开环正弦电流（或纯开环位置/速度）
```python
from Automation.mwb import Bench

b = Bench()
# 固定制动电压 0.9 V（自动等电压稳住）+ 正弦电流 ±7 A / 0.25 Hz / 8 s
print(b.openloop("current", amp=7.0, freq=0.25, duration=8.0, brake_v=0.9, current_limit=10))
# 纯开环位置正弦 ±90° / 0.5 Hz / 显式 120 rpm 期望速度（制动关闭）
print(b.openloop("position", amp=90.0, freq=0.5, duration=6.0, speed_limit=120, current_limit=10))
```

### 示例 3（高级模板）：无扭矩传感器直连锁止刚度测试（1 圈预载 + 2 圈正式 + 10° 偏角保护 + 临时调高限流）
> 适用于 A7216 / A10825 等锁盘直连工况：无 DYN-200 扭矩传感器时，按力矩常数或手册实测电流-扭矩曲线分段插值折算扭矩；CAN 角度已折算至输出侧，无需再除减速比；桌面示波器全程实时可见。

```python
from Automation.mwb import Bench

b = Bench()
info = b.info()
assert info["connected"] and info["fault"] == "None", info
origin_deg = info["angleDeg"]  # 加载前位置作为零点

# 参数：以 A10825 ±100 N·m（Kt=2.0 → ±50 A），120 s/圈，1 圈预载 + 2 圈正式为例
kt = 2.0
peak_a = 50.0
period_s = 120.0
max_deg = 10.0  # 任一时刻偏角超 10° 立即急停

def guard(st):
    ang = (st.get("latest") or {}).get("angle")
    if ang is not None and abs(ang - origin_deg) >= max_deg:
        b.estop()
        raise RuntimeError(f"偏角超 {max_deg}°（当前 {ang - origin_deg:.2f}°），已触发急停")

prev_lim = b.set_current_limit(max(peak_a, info["boardCurrentLimitA"] or 30.0))
try:
    tri = {
        "id": "tri", "name": "锁止刚度三角波", "enabled": True,
        "mode": "dual", "durationS": period_s,
        "motorMode": "current", "motorShape": "triangle",
        "motorStart": 0.0, "motorEnd": 0.0, "motorAmp": peak_a,
        "motorFreqHz": 1.0 / period_s, "motorDuty": 0.5, "motorCurrentA": peak_a,
        "brakeMode": "off", "brakeShape": "const", "brakeStart": 0.0, "brakeEnd": 0.0,
    }
    res = b.run_steps([tri], name="直连锁止刚度", repeat_count=3, on_tick=guard)
    samples = b.samples()  # 全量 5 ms 采样点：[t, angle, phaseA, motorC, ...]
    print("停机确认:", res["stopResult"], "采样数:", len(samples), "自动归档:", res["archivePath"])
    # 后续直接用 Python 按周期切分（第 1 圈预载，第 2/3 圈正式），
    # 用手册堵转电流-扭矩曲线分段线性插值算扭矩，拟合正反向刚度（N·m/arcmin）、重复性（≤5%）并画 1:1 滞回图；
    # 报告中如实说明：无独立扭矩传感器/法兰角时为输入侧表观刚度，未扣除锁盘柔度。
finally:
    b.set_current_limit(prev_lim)  # 恢复板卡原 RAM 限流，不写 Flash
```
