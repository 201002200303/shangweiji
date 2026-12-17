# 本机自动化

Python 3.9 以上，仅标准库。桌面端口见「标准试验库 → Agent 自动化 → 授权与接入」，重启后重新核对。以下示例从发布包根目录运行，端口按现场替换。没有桌面时，可在另一个终端运行第一条命令启动只支持离线工作的宿主，结束试验后回车退出。

```powershell
python Automation/mwb.py --port 49152 host .\MotorWorkbench.exe
python Automation/mwb.py --port 49152 status
python Automation/mwb.py --port 49152 packages
python Automation/mwb.py --port 49152 review plan.json
python Automation/mwb.py --port 49152 simulate plan.json
python Automation/mwb.py --port 49152 analyze measurement.csv --peak 12 --period 120
```

生成演练输入的 PowerShell 示例（先运行这段再执行 review）。参数数组依次给出键、名称、单位和示例值。

```powershell
$d = (python -X utf8 Automation/mwb.py --port 49152 packages | Out-String | ConvertFrom-Json).packages | Where-Object id -eq stiffness
$v = @{}
foreach ($p in $d.parameters) { $v[$p[0]] = $p[3] }
@{id=$d.id;digest=$d.digest;values=$v;simulate=$true;checkOnly=$true} | ConvertTo-Json -Depth 8 | Set-Content plan.json -Encoding UTF8
```

MCP 客户端选择 stdio，命令 python，参数依次为脚本绝对路径、--port、实际端口、mcp。支持 [2025-06-18 初始化](https://modelcontextprotocol.io/specification/2025-06-18/basic/lifecycle) 和 [工具列举与调用](https://modelcontextprotocol.io/specification/2025-06-18/server/tools)。将 encos-bench 目录交给支持 Skill 的客户端。未安装外部服务。目录中的 test_adapter.py 接受 EXE 路径，测试无窗口宿主和本机 stdio。

桌面在试验库开启托管。无窗口默认离线。下例显式允许实机，启动本身不会打开串口。请按现场修改上限。示例连接 virtual，实机时替换为指定 COM 口。

```powershell
.\MotorWorkbench.exe --headless --port=49152 --allow-physical --max-torque=20 --max-current=15 --max-voltage=10 --ttl-minutes=60
# 在另一个终端运行
python Automation/mwb.py --port 49152 connect virtual
python Automation/mwb.py --port 49152 start plan.json
python Automation/mwb.py --port 49152 stop $runId
```

start 在当前连接执行，忽略计划中的 simulate 标志。离线请调用 simulate。review 时将 simulate 设为 false 可核对当前板卡与生效包络。checkOnly 控制低载或正式流程。status 返回 envelope、runId、stopResult、analysisStatus 和 archivePath。报告由 GET /api/experiments/report 下载。analyze 用于历史刚度 CSV，脚本包在采集封存后自动分析。

无头启用实机授权后，未指定的扭矩、电流、电压和时效不加会话限制。板卡读回上限及协议范围仍然有效。托管绑定连接，断连、撤销、到期或急停后失效，无头重新授权需重启。保持宿主标准输入打开，结束试验后回车关闭。POST /api/estop 可急停并撤销。包络在下发时复核，撤销后停止后续给定。现场仍需核对 Idle 与机械状态。电流、电压同时受板卡读回限制。无法独立设置输出的板端闭环按板卡上限核对，动态寻压在发送前核对实际电压。

仅供可信本机使用。桌面原生 HTTP 接口信任本地进程，包络约束 automation/start，桌面操作接口仍由工程师使用。不要转发端口。Python 脚本具有本机用户权限。

## 原始帧回放

在发布包根目录执行以下命令，替换运行目录和新输出文件路径。脚本加载同版本 EXE 解码器，逐条导出板卡遥测，不打开串口。源码目录运行可用 -Exe 指定成品。年龄 65535 表示未知。缺少封存标记或遇到坏行时仅作部分记录使用。按 tick_ms 检查间隔、回绕和缺口。刚度复算使用配对的 measurement.csv。

    powershell -ExecutionPolicy Bypass -File Automation/replay.ps1 -Run D:/Runs/example -Output D:/Runs/decoded.csv

CLI 与 MCP 的 modules 查询模组及来源，bench 查询装夹、默认 120 秒建议、辅助状态。实测 Kt 优先。自动化按需将返回的 bench 对象作为计划同名字段留档，实际执行仍取 values。
