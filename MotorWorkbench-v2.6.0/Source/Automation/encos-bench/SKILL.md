---
name: encos-bench
description: 连接并操控本地 MotorWorkbench v3.0.0 联合测功台架（H723 + ENCOS 关节模组 + 磁粉制动器 + DYN-200）。用于初始化核对、读取能力与装夹、编排开环/闭环/堵转试验、运行标准试验包、采集外部传感器并分析自动归档日志，以及将验证通过的新实验固化为即插即用标准试验包。
---

# ENCOS 测功台架 Agent 操作规范（MotorWorkbench v3.0.0）

## 1. 初始化与连接（启动必做）

1. **获取本机服务端口**：在已打开的 MotorWorkbench 桌面端「标准试验库 → Agent 自动化 → 授权与接入」查看本机地址 `http://127.0.0.1:<PORT>`（重启软件后端口会变，勿启动第二个占串口的实例）。
2. **接入方式二选一**：
   - **MCP（推荐）**：stdio 模式，命令 `python`，参数 `<路径>/Automation/mwb.py --port <PORT> mcp`。
   - **CLI / 原生 HTTP**：`python Automation/mwb.py --port <PORT> <cmd>`，或直接调用 `http://127.0.0.1:<PORT>/api/*`（JSON）。
3. **初始化四步核对（顺序执行）**：
   - `capabilities`（`GET /api/capabilities`）：读取软件全部支持的模式、协议范围、可选参数字段与能力清单。
   - `status`（`GET /api/state`）：确认 `connected`、`port`、`firmware`、`periodMs`（5 ms）、`connectionId`、`bootId`、`latest` 遥测及 `envelope` 授权状态。
   - `bench`（`GET /api/bench`）与 `modules`（`GET /api/modules`）：读取当前装夹（模组、串联减速箱、传感器位置、有效 `Kt`、历史标定）。
   - `GET /api/params`：读取当前板卡 RAM 实测保护上限（`motorLimitMa`、`dacLimitMv`、`tripNm`、`protectMask`）。

> **安全边界原则**：设备安全保护统一以「设备与管理」中的板卡配置为准。外部 Agent 授权支持**不设额外写死软件上限**（留空即按板卡保护运行）；所有启动请求必须原样携带当前 `connectionId` 与 `bootId`，换板或断连后须重新核对。

---

## 2. 四类常用操作接口

### A. 标准试验库（即插即用试验包）
- 列出试验包：`packages`（`GET /api/experiments`），返回每个包的 `id`、`digest`、`parameters`（键、名、单位、样例值）。
- 执行顺序：按 `parameters` 构造 `values` → `review` 预检 → 需要离线演练用 `simulate` → 实机运行用 `start`（携带 `connectionId`、`bootId`）→ 轮询 `status` 等待 `running=false` → 核对 `stopResult`、`archivePath` 与报告（`GET /api/experiments/report?runId=<runId>`）。
- 刚度试验（`stiffness`）、低扭矩背隙（`backlash`）、热平衡（`thermal-equilibrium`，`workMode`: `stall`/`rotary`）、恒速扫点（`load-sweep`）均走此统一入口。

### B. 自由编排（开环 / 变负载闭环 / 堵转正弦）
通过 `POST /api/run/start` 下发 `{ groups, globalRepeatPolicy, previewOnly: false, connectionId, bootId, fixtureKey }`，核对当前连接授权和板卡保护，显式填写对应模式的必需参数，勿绕过托管授权：
- **纯开环（制动关闭）**：`mode: "dual"`, `brakeMode: "off"`, `motorMode: "current" | "position" | "speed"`, `motorShape: "const" | "ramp" | "sine" | "triangle" | "pulse"`。位置模式显式传 `motorSpeedLimitRpm`（0.1–3276.7）；方波显式传 `motorDuty`（0–1）。
- **固定制动电压 + 开环波形**：`brakeMode: "direct_v"`, `brakeShape: "const"`, `brakeStart: <V>`, 可选 `waitForOut1: true`（等待制动器电压回采稳定后再播波形）。
- **自动定压 + 开环波形**：`brakeMode: "lock_nm"`, `brakeStart: <目标N·m>`, `lockSpeedRpm`, `lockCurrentA`, 可选 `waitForOut1: true`。
- **变负载带载转动实时闭环**：`brakeMode: "closed_nm"`, `brakeShape: "const" | "ramp" | "sine"`, 电机保持转动，制动器连续闭环跟随。
- **堵转 / 正弦堵转**：`mode: "stall" | "sine_stall"`, `stallServo: "auto" | "current" | "position"`（推荐 `auto` 或 `current`，按装夹 `Kt` 物理归一化）, `sensitivity: "smooth" | "balanced" | "fast"`。滑移中止（`slipRpm`、`slipDeg`）与过矩中止（`tripNm`）默认关闭（`0` 或不传即禁用），按需显式开启。

### C. 装夹、调零、标定与验证
- 归零：`POST /api/zero-torque`（空载静止下执行）。
- 智能稳态验证：`POST /api/calibrate/verify`（默认判稳与判准分离，容差 `max(0.5 N·m, 10%)`，均可显式传入覆盖）。
- 自动扫点标定：`POST /api/calibrate/start`（`stopCurrentRatio: 0` 关闭电流早停）。
- 双向 Kt / 动态刚度辨识：`POST /api/calibrate/verify` 传 `identify: "motor" | "dynamic"`、`fixtureKey`、`slip: 0`。

### D. 停机、急停与自动归档日志
- 正常停机：`POST /api/run/stop`；紧急停机：`POST /api/estop`（固件级真实锁存 `FaultLatched`，确认机械安全后 `POST /api/clear-fault` 复位）。
- **日志自动保存**：每次运行自动归档至 `%LocalAppData%\MotorWorkbench\Runs\<UTC时间戳>-<runId>\`（对应 `status.archivePath`），包含：
  - `manifest.json`（装夹、固件、冻结计划快照）
  - `events.jsonl`（全量 5 ms 遥测与原始帧，可用 `Automation/replay.ps1` 解码为 CSV）
  - `result.json`（停机确认、丢帧与抖动统计）
  - 实时历史点也可通过 `GET /api/history` 直接拉取。

---

## 3. 文档驱动新实验与“即插即用”固化标准

当工程师提供一份**新实验文档**（以及可选的**外部传感器串口**）时，按以下 4 步完成：
1. **读懂需求与初始化**：先查 `capabilities` / `status` / `bench` / `GET /api/params`，确认当前装夹、有效 `Kt` 和板卡保护上限。
2. **外部传感器同步采集**：如工程师指定了外部串口传感器，Agent 用独立 Python 线程按统一单调时钟时间戳同步采样，并在开始试验前/后与 MotorWorkbench `archivePath` 内的 5 ms 遥测按时间轴对齐。
3. **试跑与分析**：优先先离线 `simulate` 或小工况验证，再执行正式试验；基于自动归档的 `archivePath` 数据完成计算与出图，向工程师汇报实测指标与停机证据。
4. **固化为标准试验包（即插即用）**：当流程验证成熟后，参照 `Source/Experiments/`，在运行目录 `%LocalAppData%\MotorWorkbench\Experiments\<唯一id>\` 下创建：
   - `manifest.json`（`schema: 1`，定义 `id`、`version`、`name`、`description`、`parameters`、`stages`、`recipe`、`operation: "plan"`、`analysis: "script:analyze.py"` 以及可选 `scope: { layout, windowS, channels }`）；
   - `analyze.py`（接收 `--csv`、`--meta`、`--out`，输出含非空 `summary` 的 `metrics.json` 及分析报告）。
   - 保存后在界面点击「刷新试验包目录」，无需重编上位机即立刻上架供普通工程师一键复用。
