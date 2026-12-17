---
name: encos-bench
description: 用 Python Bench 核对 MotorWorkbench 装夹、确认实机试验、监控停机并读取全量归档。
---

# ENCOS 台架 · MotorWorkbench v3.0.0

**先分析意图、≤3行确认再跑实机。** 在项目根目录运行以下只读检查。核对串口、模组、传动、Kt 来源、板卡限流和故障。用三行以内说明模式与波形、峰值与周期/时长、限流与停机条件，等实验者明确确认。仅在明确要求时仿真或创建试验包。

```python
from Automation.mwb import Bench
b = Bench()                         # 自动发现本机上位机
info = b.info()
print(info)
```

| 核心调用 | 用途 |
|---|---|
| `info()` | 查看装夹、`effective_kt`、`current_limit_a`、串口与托管状态 |
| `connect(device)` | 未连接时接入已核对的串口，随后重读 `info()` |
| `zero()` | 静止、空载时调零 DYN-200 |
| `calibrate(max_nm)` | 扫描制动曲线，默认应用到 RAM |
| `verify(target)` | 稳态验证，检查 `passed` |
| `run(steps, repeat_count=1, on_tick=None)` | 执行多段序列，兼容 `run_steps` |
| `status()` | 查看 `running`、`latest`、`lastError`、`stopConfirmed` |
| `stop()` | 请求正常停止，核对停机确认 |
| `estop()` | 紧急情况锁存急停，排险后才可 `clear()` |
| `data(run_dir=None)` | 读取全量 5 ms 记录，兼容 `samples()`，`csv_path()` 返回文件路径 |

**保护边界**　`on_tick(state)` 约每 50–100 ms 轮询一次主机，可能延迟，仅做软监控。硬实时保护由 H723 板卡设置承担。回调异常或 Ctrl+C 会请求停止，失败则急停并重抛原异常。进程被强杀时退出钩子可能无法执行。临时修改 RAM 限流须经确认，用 `finally` 恢复原值。

## 三个独立模板（仅在确认后选用，按装夹核定参数）

**1 · 空载调零与稳态验证**　仅在已确认允许标定时执行扫点，复验失败立即结束。

```python
b.zero()
if not b.verify(5)["passed"]:
    cal = b.calibrate(8)
    if not cal["appliedToRam"] or not b.verify(5)["passed"]:
        raise RuntimeError("标定或复验失败")
```

**2 · 正弦堵转或开环电流**　只选一种。结束后检查停机与错误，再读取数据。

```python
res = b.stall(peak=6, period=7, duration=14, lock_v=2.5, current_limit=10)
# 或改用 res = b.openloop("current", amp=7, freq=0.25, duration=8, brake_v=0.9)
if res["stopResult"] != "Confirmed" or res["lastError"]:
    raise RuntimeError(res)
rows = b.data(res["archivePath"])
```

**3 · A7216 / A10825 直连锁止刚度**　先确认机械锁盘、输出侧 CAN 角度和已核定的峰值电流。120 s 三角波，首圈预载，后两圈正式。10° 偏角是软监控示例。

```python
def stiffness(peak_a):
    cfg = b.info()
    origin = cfg["angleDeg"]
    if (not cfg["connected"] or cfg["fault"] != "None" or origin is None
            or not 0 < peak_a <= (cfg["current_limit_a"] or 0)):
        raise RuntimeError(cfg)
    def monitor(state):
        angle = (state.get("latest") or {}).get("angle")
        if angle is None or abs(angle - origin) >= 10:
            raise RuntimeError("角度缺失或偏角达到 10°")
    step = dict(id="tri", name="锁止刚度", enabled=True, mode="dual", durationS=120,
                motorMode="current", motorShape="triangle", motorStart=0, motorEnd=0,
                motorAmp=peak_a, motorFreqHz=1/120, motorDuty=0.5, motorCurrentA=peak_a,
                brakeMode="off", brakeShape="const", brakeStart=0, brakeEnd=0)
    res = b.run([step], repeat_count=3, on_tick=monitor)
    if res["stopResult"] != "Confirmed" or res["lastError"]:
        raise RuntimeError(res)
    return b.data()
```

无独立扭矩传感器时，按已核实的电流–扭矩曲线或 Kt 换算。输出侧角度不再除减速比。报告注明表观刚度、测角来源和未扣除的锁盘柔度。
