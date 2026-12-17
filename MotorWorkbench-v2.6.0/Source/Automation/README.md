# MotorWorkbench 本机自动化

在含 `Automation/` 的目录运行 Python 3.9+，仅需标准库。先启动 MotorWorkbench。桌面端负责串口、5 ms 采集、示波和归档。

[Bench 工具卡与三个模板](encos-bench/SKILL.md) · [外部 Agent 提示词](AGENT_PROMPT.md) · [SDK 源码](mwb.py)

## 接入与授权

```python
from Automation.mwb import Bench
b = Bench()
print(b.info())
```

`Bench()` 自动发现本机 HTTP 端口，也可传 `port=` 指定实例。`b.info()["port"]` 是板卡串口，`http_port` 是本机 HTTP 端口。CLI 和 MCP 保留原有的 `port` 与 `device` 字段含义。

上位机启用托管时，SDK 通过 `/api/capabilities` 获取当前会话，自动附带 `X-MWB-Agent-Session`。无单独授权要求时可直接使用桌面接口。无头宿主仍按原有权限限制运行。先分析意图，用 ≤3 行确认方案，获得明确答复后再跑实机。

## 数据与停机

- `b.data()` 优先读取本实例最近一次试验的 `archivePath/measurement.csv`，也可传入目录或文件。无本次路径时查找上位机当前归档或最新记录。无法读取当前归档时请求 `/api/samples?full=1`。显式指定历史文件时只读取该文件。
- `b.samples()` 与 `b.data()` 等价。CSV 保留原列名并提供 `t`、`angle`、`phaseA`、`torque` 等 SDK 字段。空值为 `None`。`b.csv_path()` 返回路径。图表的 `/api/history` 会抽点，分析请用全量接口。
- 回调按约 50–100 ms 轮询主机。H723 设置承担硬实时保护。异常或 Ctrl+C 会触发停止，未确认时升级为急停。核对 `stopResult == "Confirmed"`、`lastError` 和现场状态后再继续。
- 兼容 `openloop()`、`stall()`、`run_steps()`、`identify()`、`set_current_limit()` 和 `clear()`。限流只改 RAM，临时变更须在 `finally` 中恢复。

## CLI、MCP 与离线工具

```powershell
python Automation/mwb.py info
python Automation/mwb.py status
python Automation/mwb.py capabilities
python Automation/mwb.py --help
python Automation/mwb.py mcp
python Automation/test_adapter.py
```

MCP 使用 stdio，工作目录设为项目根目录。手动指定 HTTP 端口时将 `--port <端口>` 放在子命令前。离线解码使用 `powershell -ExecutionPolicy Bypass -File Automation/replay.ps1 -Run <archivePath> -Output decoded.csv`。
