# 本机自动化

Python 3.9 以上，仅标准库。桌面端口见试验库底部，重启后重新核对。以下示例从发布包根目录运行，端口按现场替换。没有桌面时，可在另一个终端运行第一条命令启动只支持离线工作的宿主，结束试验后回车退出。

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

桌面实机须由工程师核对、签发一次凭据，5 分钟内使用 start_approved。低载和正式运行分别授权。不要把凭据放到外部模型、共享日志或命令行历史。可由本地操作者直接运行命令输入。超时先查 status，停止用 stop 加本次 runId，确认 stopResult 和现场机械状态。桌面也可直接停止。

仅在可信本机使用。回环地址、浏览器来源检查、一次性计划授权可以减少误操作。桌面原生 HTTP 接口信任本机进程，不能隔离恶意本地程序。不要转发端口或给不可信工具通用 HTTP、Shell 或串口权限。无窗口宿主拒绝连接实机与签发授权。

## 原始帧回放

在发布包根目录执行以下命令，替换运行目录和新输出文件路径。脚本加载同版本 EXE 解码器，逐条导出板卡遥测，不打开串口。源码目录运行可用 -Exe 指定成品。年龄 65535 表示未知。缺少封存标记或遇到坏行时仅作部分记录使用。按 tick_ms 检查间隔、回绕和缺口。刚度复算使用配对的 measurement.csv。

    powershell -ExecutionPolicy Bypass -File Automation/replay.ps1 -Run D:/Runs/example -Output D:/Runs/decoded.csv
