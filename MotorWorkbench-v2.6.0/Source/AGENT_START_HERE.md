# MotorWorkbench v3.0.0 · Agent 从这里开始

先读 [台架 Skill](Automation/encos-bench/SKILL.md)，再把实验文档、工况和可选的外部传感器协议附到 [通用启动提示词](Automation/AGENT_PROMPT.md)。适配器为 [Automation/mwb.py](Automation/mwb.py)，支持 Python 3.9+ CLI 和 MCP stdio。[命令与回放示例](Automation/README.md) 可直接从发布包根目录运行。

## 连接现有桌面

打开「标准试验库 → Agent 自动化 → 授权与接入」，复制本机地址。端口以当前窗口为准，避免重复启动和争用串口。以下以 49152 为例。默认只读，未连接时先核对目标设备，连接后重新执行四步。

| 顺序 | HTTP GET | 核对内容 |
| --- | --- | --- |
| 1 | `/api/capabilities` | 可用模式、字段范围、固件能力与授权 |
| 2 | `/api/state` | 端口、版本、5 ms 周期、故障、活动状态、`connectionId` 和 `bootId` |
| 3 | `/api/bench` | 模组、传动、传感器位置、`fixtureKey` 和有效 Kt |
| 4 | `/api/params` | 当前板卡 RAM 的制动曲线、限流、OUT1 上限和保护开关 |

```powershell
$port = 49152
foreach ($api in 'capabilities','state','bench','params') {
    Invoke-RestMethod "http://127.0.0.1:$port/api/$api"
}
python Automation/mwb.py --port $port packages
```

MCP 客户端以 `python` 为命令，依次传入 `Automation/mwb.py` 的绝对路径、`--port`、实际端口、`mcp`。CLI 的 `status` 对应 state，第四步直接读 HTTP。只在可信本机使用。

## 从实验文档到交付

1. 列出动作、单位、工况、停机条件与采集计划。「设备与管理」统一管理安全上限。未取得有效读回、身份不符、故障未解除或缺少实机授权时，停止下发并说明原因。
2. 从 `packages` 获取当前 `id` 和 `digest`，按参数定义生成 `values`，先 `review`、再 `simulate`。实机 `start` 会作用于当前连接，须经授权并携带本次连接和启动标识。换板、重连或重启后重新初始化。
3. 跟踪 `runId`，核对停止确认、Idle、故障与机械状态。每次运行自动归档到 `%LocalAppData%\MotorWorkbench\Runs\`。以 `archivePath` 定位本次目录，检查 `manifest.json`、`events.jsonl`、`result.json` 及实际生成的 CSV 和报告。外部传感器须对时并记录缺测。
4. 内置包示例在 `Source/Experiments/`。外部包放入运行数据目录 `Experiments/<唯一 id>/`，默认是 `%LocalAppData%\MotorWorkbench\Experiments\`。按 Skill 第 3 节准备 `manifest.json` 及所需分析脚本，在「标准试验库」点击「刷新试验包目录」。只加载可信脚本。

开发或修改源码前，阅读 [项目规则](AGENTS.md)、[项目概览](README.md) 和三份 v3.0.0 交接文档。
