# MotorWorkbench 本机自动化（Python SDK / CLI / MCP）

Python 3.9 以上，仅用标准库。桌面端 `MotorWorkbench.exe` 负责独占串口、5 ms 通信、实时示波、硬件急停与自动存盘；外部脚本和 Agent 通过 `Automation/mwb.py` 直接操控。

- **Agent 1 页纸工具卡与示例模板**：[encos-bench/SKILL.md](encos-bench/SKILL.md)
- **外部 Agent 启动提示词**：[AGENT_PROMPT.md](AGENT_PROMPT.md)

## 1. 推荐用法：Python `Bench` SDK（自动发现本机端口）

```python
from Automation.mwb import Bench

b = Bench()                                        # 自动连上桌面端，无需传端口
print(b.info())                                    # 串口、固件、当前角度/扭矩/温度、Kt、限流
b.zero()                                           # 空载归零
b.verify(5.0, current=10, speed=20)                # 稳态验证（不准再调 b.calibrate(8.0)）
res = b.stall(peak=6, period=7, duration=14, lock_v=2.5)
print(res["stopResult"], res["torqueRmsErrNm"], res["archivePath"])
```

复杂自定义流程（多段波形、10° 偏角保护、同步采集外接串口传感器、临时调高 RAM 限流并自动恢复）直接用 `b.run_steps(steps, repeat_count=..., on_tick=...)` 与 `b.set_current_limit(...)`，完整范本见 [encos-bench/SKILL.md](encos-bench/SKILL.md)。

## 2. 一行命令行（同样自动发现端口）

```powershell
python Automation/mwb.py info
python Automation/mwb.py connect COM13
python Automation/mwb.py zero
python Automation/mwb.py verify 5 --current 10 --speed 20
python Automation/mwb.py calibrate 8 --current 10 --speed 20
python Automation/mwb.py openloop current 5 0.5 6 --brake-v 0.9
python Automation/mwb.py stall 6 7 14 --shape sine --lock-v 2.5 --current-limit 10
python Automation/mwb.py estop
python Automation/mwb.py clear
```

## 3. 原始帧回放与可选 MCP / 无头模式

- **原始帧解码为 CSV**（不占串口）：
  ```powershell
  powershell -ExecutionPolicy Bypass -File Automation/replay.ps1 -Run <archivePath> -Output decoded.csv
  ```
- **MCP stdio（可选）**：命令 `python`，参数 `<路径>/Automation/mwb.py mcp`（可附加 `--port <端口>`）。
- **无头离线验收**：`python Automation/test_adapter.py MotorWorkbench.exe`。
- 每次运行自动归档至 `%LocalAppData%\MotorWorkbench\Runs\<UTC时间戳>-<runId>\`，仅供可信本机使用。
