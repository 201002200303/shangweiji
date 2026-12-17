# MotorWorkbench v3.0.0

Windows x64 单轴测功台架，连接 STM32H723、ENCOS 关节模组、DYN-200 和磁粉制动器。支持双通道编排、装夹标定、实时示波、标准试验和自动归档。运行环境为 Windows 10/11、.NET Framework 4.8 与 WebView2。背隙、热平衡脚本及完整回归需要 Python 3.9+。

**[外部 Agent 快速接入](AGENT_START_HERE.md)** · [台架 Skill](Automation/encos-bench/SKILL.md) · [实验提示词](Automation/AGENT_PROMPT.md) · [CLI / MCP](Automation/README.md) · [开发交接](README_1_开发_v3.0.0.txt) · [版本记录](README_2_版本记录_v3.0.0.txt)

## 首次运行

1. 启动 `MotorWorkbench.exe`，先选择虚拟 H723 或「标准试验库」中的离线演练。「试验台」可自由编排组合与段，比较目标、实际下发和反馈。
2. 在顶栏新建装夹，依次完成「装夹选型 → 校准与验证 → 保存方案」。可搜索模组、系列、安装款或减速比，也可选未知产品。核对传动效率、传感器位置、方向和量程。只保存本机时取消曲线同步选项。
3. **安全上限统一在「设备与管理 → 设备与保护」核对。** 先读 RAM，检查保护开关、相电流和 OUT1 上限。顶栏只同步制动曲线。持久化须单独确认整套上电默认值，重启后复核。实机前确认接线、额定值、独立急停和机械防护。
4. **零隐藏限制**要求把协议范围、设备读回值、试验中止条件和 Agent 会话授权分别列明。滑移等可选条件按需开启。授权留空不附加会话上限，协议范围和已启用的板卡保护始终生效。执行前点「检查限值」。
5. **每次运行自动归档**至 `%LocalAppData%\MotorWorkbench\Runs\<UTC时间戳>-<runId>\`。从「记录目录」或 `archivePath` 查看计划快照、事件流、停止结果和导出文件。核对丢帧、停止确认及现场静止状态后再换装。

## 上位机四层架构

以下路径以发布包根目录为基准。在 `Source/` 内阅读时省去该前缀。

| 层次 | 源码 | 职责 |
| --- | --- | --- |
| 交互 | `Source/web-ui/` | React、TypeScript、uPlot，构建为嵌入式 `Source/ui.html` |
| 编译与装夹换算 | `Source/Planning/` | 编译组合、波形和试验包，按传动比、效率、测量位置换算，预检限值 |
| 调度与算法 | `Source/Runtime/`、`Source/Control/` | 编排时序、板卡活动互斥、停止确认、寻压、堵转、标定与稳态验证 |
| 通信、归档与自动化 | `Source/Devices/`、`Source/Recording/`、`Source/Automation/` | H723 通信、虚拟板与 CAN、运行记录、回放和 CLI / MCP。桌面桥接与请求处理见 `Host/`、`Application/` |

## H723 固件与 Flash

`Firmware_H723/src/bench.c` 实现状态机、控制和协议，`src/devices.c` 驱动 ENCOS 与 DYN-200，`h723/` 包含启动、运行时、USB CDC 和链接脚本。当前源码控制周期和遥测发布周期均为 **5 ms（200 Hz）**。USB 合包和传感器刷新会影响到达间隔，分析以设备时间戳和数据年龄为准。实机固件版本以握手为准。

| 扇区 | 起始地址 | 用途 |
| --- | --- | --- |
| 0 | `0x08000000` | 程序区，128 KiB |
| 1 | `0x08038000` | 档案区起点，位于扇区 1 内，至 `0x08040000` 前 |
| 2–3 | `0x08040000` | 配方区，至 `0x08080000` 前 |

**ST-Link 升级只允许擦写扇区 0。** 先核对板型和链接映射，确认镜像完全位于 `0x08000000–0x0801FFFF`。禁止整片擦除或跨扇区写入，以免丢失档案和配方。固件独立编号，历史镜像按其目录版本识别。

## 控制与标定

| 工况 | 方法 |
| --- | --- |
| 纯开环 | `off` 关闭制动，电机按计划播放给定。电机驱动器保留所选模式的内环。 |
| 固定电压稳压 | `direct_v` 直接给定 OUT1，可选 `waitForOut1` 等待回采稳定后播放波形。扭矩随负载变化。 |
| 自动定压 | `lock_nm` 按指定转速和限流寻压，扭矩稳定后锁定平均电压。相同条件可复用，超时退出。 |
| 变负载实时闭环 | `closed_nm` 持续发送目标扭矩，板端结合制动曲线前馈和反馈修正 OUT1。欠滑移时禁止继续增压。 |
| 堵转与正弦堵转 | `current` 用传感器端 `K_eff` 将扭矩前馈与 PI 误差归一到电流，执行斜率限制和抗饱和。`auto` 用 `0.01 A × K_eff` 估计分辨率，默认与峰值的 5% 比较。有效 Kt、抱闸和电流编码范围满足且分辨率合格时走电流路径，否则用位置级联或正弦位置寻峰。 |

**先验证，再按需标定。** 智能稳态验证将判稳与判准分离。默认观察 500 ms 的扭矩波动和转速，再独立采样 1 s，至少 10 个新样本。平均绝对误差限取 0.5 N·m 与目标的 10% 中较大者。稳定但有偏差时报告误差超限。换制动器或验证不通过时，先空载调零，再恒速扫点建立电压与扭矩表，核对来源后载入 RAM 并复验。电机与传动 Kt 采用正反三档电流辨识，动态响应仅用于诊断。

## 文档驱动试验与即插即用试验包

Agent 从实验文档提取波形、采集和中止条件，按[接入步骤](AGENT_START_HERE.md)核对能力、状态、装夹和参数，完成预检与演练后按授权执行，以自动归档数据复算。内置示例在 `Source/Experiments/`，含刚度、背隙、恒速负载扫点和热平衡。

外部包放在 `%LocalAppData%\MotorWorkbench\Experiments\<唯一 id>\`。参照 `load-sweep/manifest.json` 填写 `schema: 1`、`id`、`version`、`name`、`parameters`、`stages`、`operation: plan`、`recipe` 和 `analysis`。参数每项按键、名称、单位、示例值排列。自定义分析用 `script:analyze.py`，接收 `--csv`、`--meta`、`--out`，输出含非空 `summary` 的 `metrics.json` 和所需报告。脚本以本机用户权限运行。点击「刷新试验包目录」，核对新摘要后试跑，避免与内置 ID 重名。

## 构建、验收与打包

在发布包根目录用 PowerShell 执行。首次准备前端依赖时运行 `npm ci`。桌面验收需要交互式 Windows 桌面。

```powershell
Push-Location Source/web-ui
npm ci
npx tsc --noEmit
npm test
npm run build
Pop-Location
powershell -ExecutionPolicy Bypass -File Source/build.ps1
powershell -ExecutionPolicy Bypass -File Source/verify.ps1
powershell -ExecutionPolicy Bypass -File Source/gui-verify.ps1
powershell -ExecutionPolicy Bypass -File Source/check-versions.ps1
$env:PYTHONUTF8 = '1'
python Source/Automation/test_adapter.py Source/MotorWorkbench.exe
powershell -ExecutionPolicy Bypass -File Source/package.ps1
Get-FileHash .\MotorWorkbench-v3.0.0.zip -Algorithm SHA256
```

桌面报告和截图位于 `Source/validation/gui-acceptance/`。打包脚本校验 GUI 证据与源码摘要，重新构建并逐项校验 ZIP。外部校验文件为 `MotorWorkbench-v3.0.0.zip.sha256`，包内清单为 `SHA256SUMS.txt`。
