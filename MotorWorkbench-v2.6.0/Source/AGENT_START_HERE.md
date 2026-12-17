# MotorWorkbench v3.0.0 · Agent 从这里开始

- **1 页纸工具卡（含 3 个直接可改的 Python 模板）**：[Automation/encos-bench/SKILL.md](Automation/encos-bench/SKILL.md)
- **发给外部 Agent 的启动提示词**：[Automation/AGENT_PROMPT.md](Automation/AGENT_PROMPT.md)
- **Python SDK / CLI**：[Automation/mwb.py](Automation/mwb.py)（自动找端口、自动带设备标识）

## 第一性原理用法：直接写几行 Python 调 `Bench`

```python
from Automation.mwb import Bench

b = Bench()                                                    # 自动连上桌面端
print(b.info())                                                # 1 步看状态、Kt 与限流
b.zero()                                                       # 归零
res = b.stall(peak=6, period=7, duration=14, lock_v=2.5)       # 直接跑实机
print(res["stopResult"], res["torqueRmsErrNm"], res["archivePath"])
```

- **先确认意图再开机**：收到试验需求后先用 ≤3 行确认模式、关键参数和限流/保护，等实验者确认后直接跑实机。
- 桌面端自动负责 5 ms 通信、实时示波、硬件急停与自动归档（`%LocalAppData%\MotorWorkbench\Runs\`）。
- 平时直接写短 Python 跑完分析画图即可，**不要擅自跑虚拟演练，也不要擅自打包成试验包**。
- 命令行一行模式同样可用：`python Automation/mwb.py info | zero | verify | calibrate | openloop | stall | estop`。
