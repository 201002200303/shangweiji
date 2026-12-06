MotorWorkbench 开发交接
最后更新 2026-12-06

1 项目概览

MotorWorkbench 是 ENCOS 单轴关节模组与磁粉制动器测功台架的 Windows 上位机，用于双通道试验编排、自动化磁粉制动器标定、实时波形监测、工程调试与实验报告导出。

当前正式发布版本为 v1.2.0（发布日期 2026-12-06），程序集与文件版本 1.2.0.0，产品版本 1.2.0。此前全部研发测试迭代（v0.2.0-beta 至 v2.4.0-beta）均已统一标注 `-beta` 并归档至 `README_2_版本记录_v1.2.0.txt` 的「旧发布标识附录」。运行环境为 Windows 10/11 + .NET Framework 4.8（系统内置 WebView2 运行时），单文件便携 EXE 内嵌现代 React + uPlot 前端与 C# 通信安全核，同时保留 `--classic` 启动传统 WinForms 界面与旧 USB-CAN/G474 通道。配套固件为 `Firmware_H723 v2.4.3`（本次未刷写，现场版本以握手为准）。

2 功能清单

新版入口包括限制与预检、试验库、双向刚度和恒速扫点。操作与架构以 Source/docs/platform.md 为准。

2.1 试验编排与三模式双通道控制
- 「组合 + 段」树形编排：支持新建、折叠、复制、上移/下移、删除、勾选参与运行（运行勾选 / 运行全部）及撤销栈。新建段自动继承当前选中段/末段的模式、抱死电压、相电流上限及电机/制动参数；斜坡段自动顺延上一段终点值。
- 首页 Flash 策略直达：首页左侧栏顶部常驻当前 Flash 策略与回读状态条，并新增「Flash 策略」标签页，无需跳转标定向导即可查看板卡当前标定/小数量程与一键切换烧录台架预设（切至大台架预设时同步提高板卡 `motor_limit_ma` 下限，避免大电流拒收）。
- 全局与组合执行策略：顶部「全局执行」支持按各组顺序运行 1 遍、整体重复指定轮数、整体循环指定时长或无限循环；单组支持运行一次、重复指定次数、循环指定时长、无限循环。当组合时长小于勾选段总和时提供琥珀色软提示与一键「改为运行一次 / 同步组时长」按钮。
- 转动带载与自动定压：电机支持转速、电流、位置（多圈相对零点锚定）、MIT 混控、纯力矩与 Rest，提供恒值、线性斜坡、四分之一正弦弧、正弦、三角、脉冲 6 种波形；制动器支持关闭、固定电压、动态扭矩闭环（低斜率大台架归一化 PID）及「目标扭矩自动定压」（恒速寻压收敛后锁定 OUT1 电压，欠速防死锁且超调立即卸荷，同目标相邻段与连续轮次复用锁压；目标扭矩与限流范围已放宽至 500 N·m / 400 A）。
- 堵转模式（固件级联伺服）：输入抱死电压与相电流上限（上限放宽至 400 A），固件以 200 Hz 扭矩外环驱动 20 kHz ENCOS 位置内环，结合双精度角度积分、实时局部刚度、Smith 预测在途阻尼与安全超前限幅跟踪任意目标堵转波形。
- 正弦堵转模式（无超时不限死速度双向非线性刚度映射）：面向大扭矩大转角往复交变堵转实验的专用栏目；正/负双向寻峰不再设置时间超时，也不再硬限制低速爬坡，按在线滑动局部刚度 `dτ/dθ` 自适应控速快速卸载与平滑到峰（保留过矩、反接、电流饱和保护（已按现场要求移除打滑角度中止限制））；寻峰全程记录正/负实测单调非线性 `θ(τ)` 查找表，正弦运行阶段查表插值并叠加 0.16 s 位置伺服相位超前与按峰值行程自适应限幅的峰顶（≥70%）慢闭环微调。
- 统一数值输入：编排、标定与设备参数统一使用 `NumericInput`，支持删空最后一位无回弹、负数与小数中间态，失焦或按 Enter 落定并应用边界。

2.2 计划预览与实时示波器
- 单周期双视角抗混叠计划预览：预览与执行共用 `TrialPlanCompiler`，按波形最高周期频率自动以 ≥24 点/周期加密采样（单段最高 6000 点），彻底消除高频长时波形（如 1 Hz × 100 s）的欠采样混叠失真；支持「全部组合 (各 1 周期)」与「当前组合 (1 周期)」、「双图分轨 / 单图叠加」、独立参数勾选与峰谷水平虚线「峰值标线」。
- 同步 uPlot 实时示波器：支持三联/双联/单图视图与 13 路通道（默认全时窗「全部」），视图、通道、时窗与深浅主题自动持久化至 `%LocalAppData%\MotorWorkbench\ui-prefs.json`；内置「全局 Y / 局部 Y」切换与「实时标线」游标。
- 鼠标交互：预览图与实时示波器统一支持滚轮以光标为中心缩放、左键框选放大、右键拖拽平移与双击复位，实时来数不破坏手动缩放状态。

2.3 标定向导、设备安全调试与实验报告
- 3 步标定向导与台架预设：空载调零 -> 自动扫点（双向稳态平均，扭矩/电流放宽至 500 N·m / 400 A） -> 2 秒闭环自检（目标放宽至 500 N·m）并保存命名台架预设，支持一键写回板卡 Flash 与 E0 1C 小数位切换；当设定电流超过板卡 Flash `相电流上限` 时，向导直接告警并提供一键提高写入 Flash 按钮，彻底杜绝无提示 `UnsafePlan`。
- 设备安全与工程调试台：保留保护参数回读门控、差量提交与 `bootId`/`connectionId` 校验；顶部新增 6 卡片实时遥测条；调试台支持 4 种模式——「长按点动」（鼠标按下正转/反转持续输出、150 ms 心跳保活、松开即停且后端 450 ms 死人开关看门狗兜底）、「微步定位」（±相对角度）、「恒流/抱闸」与「持续输出」（调试电流上限放宽至 400 A），并集成 DYN-200 一键清零与安全急停确认。
- CSV 与矢量 HTML 实验报告：一键导出带时间戳防缓存的 CSV（完整逐点数据）与独立 HTML 报告（内嵌扭矩/转速电流/OUT1温升三张自适应双轴矢量 SVG 波形图、6 项 KPI 总览与分段统计表；剔除 AutoLoad 寻压阶段误差干扰并准确区分锁压正反转）。

2.4 兼容传统通道（`--classic`）
- 保留经典 USB-CAN 电机试验、热平衡/堵转队列、三合一诊断 USB1 只读监控与独立 G474 正弦电流入口。

3 实现原理

桌面和本机工具共用会话，编排先编译，执行占用板卡，采集异步写盘，停止确认与分析结论分别记录。

- 现代界面宿主与通信：`ModernWorkbenchForm` 承载 WebView2 窗体，嵌入单文件 `ui.html`；`ModernBridge` 负责本地 HTTP/SSE 路由（含点动保活 `/api/jog/hold` 与防缓存报告导出）；`ModernWorkbenchSession` 管理连接状态、板卡身份、死人开关看门狗与遥测轮询。
- 独占租约与安全停机：`BoardActivityCoordinator` 统一管理试验、标定、点动与参数操作的独占租约，急停、停止或点动心跳超时均通过 `H723Connection.ConfirmIdle()` 核实停机，断链时如实报告「停机未确认」。
- 计划编译与执行：`TrialPlanCompiler` 负责参数校验、波形求值与抗混叠单周期预览采样；`ModernTrialExecutor` 负责流式下发、多圈相对位置锚点、自动定压状态机与正弦堵转双向实测非线性查找表前馈闭环；`BrakeCalibrationRunner` 负责扫点、自检前电流上限预校验与闭环自检；`ModernDeviceSettings` 负责 `bootId`/`connectionId` 校验与差量合并；`ModernRunJournal` 在锁内复制快照、锁外格式化 CSV/SVG-HTML 报告。
- H723 流式协议与固件闭环：`H723Connection` 使用 0x26 二进制流式帧与 `Firmware_H723` 通信；固件 `bench.c` 运行 200 Hz 扭矩/位置级联堵转闭环及斜率归一化制动器闭环（超调立即卸荷、充磁期抗饱和）；`H723VirtualBoard` 与 `VirtualBoard` 在离线与 GUI 验收中提供高保真仿真。

4 文件清单

模块位置以 sources.ps1 和 docs/platform.md 为准。下文旧记录中的同名文件可按文件名查找。

4.1 现代前端与桥接层（`Source/web-ui/` 与 `Source/`）
- `Source/web-ui/src/App.tsx`、`api.ts`、`types.ts`、`utils/plotInteractions.ts`：应用顶层状态、API 客户端（含长按点动与 Flash 策略接口）、通道与波形类型、统一 uPlot 鼠标交互。
- `Source/web-ui/src/components/{TrialWorkspace,DualPreviewChart,UPlotOscilloscope,CalibrationWizard,DeviceSafetyPanel,NumericInput}.tsx`：试验编排台（含正弦堵转与首页 Flash 策略）、计划预览、实时示波器、标定向导、设备安全调试台与统一数值输入组件。
- `Source/Host/ModernWorkbenchForm.cs`、`ModernBridge.cs`、`ModernWorkbenchSession.cs`、`ModernUiPreferences.cs`：WebView2 宿主、HTTP/SSE 桥接、会话与本地偏好持久化。

4.2 H723 核心、编排与安全层（`Source/`）
- `BoardActivityCoordinator.cs`、`ModernDeviceSettings.cs`、`TrialPlanCompiler.cs`、`ModernTrialExecutor.cs`、`BrakeCalibrationRunner.cs`、`ModernRunJournal.cs`、`WorkbenchPresets.cs`：租约与停机确认、保护差量写入、计划编译与抗混叠预览、三模式执行器、标定、预设与矢量报告生成。
- `H723Connection.cs`、`H723TrialRunner.cs`、`H723VirtualBoard.cs`、`H723Calibration.cs`、`H723DeviceForm.cs`、`BoardProtocol.cs`、`BoardMessages.cs`、`VirtualBoard.cs`：0x26 协议、流式执行与虚拟板仿真。

4.3 配套固件与传统兼容模块
- `Firmware_H723/src/bench.c`、`Firmware_H723/include/bench.h`：H723 堵转位置级联闭环与制动器斜率归一化防死锁 PID。
- `Source/` 传统兼容：`Dashboard.cs`、`TrialComposer.cs`、`TrialEditor.cs`、`TrialProgram.cs`、`TrialReport.cs`、`QueueProgram.cs`、`Waveforms.cs`、`WaveCanvas.cs`、`EncosMixedPosition.cs`、`ThreeInOneMonitor.cs`、`Protocol.cs`、`G474Window.cs`。

4.4 构建、验收与文档
- `Source/AssemblyInfo.cs`、`build.ps1`、`package.ps1`、`check-versions.ps1`、`verify.ps1`、`gui-verify.ps1`、`gui-tests/GuiRunner.cs`、`tests/`。
- `AGENTS.md`（根目录与 `Source/` 同步）、三份带版本号后缀的 README 文档（`README_1_开发_v1.2.0.txt`、`README_2_版本记录_v1.2.0.txt`、`README_3_版本清单_v1.2.0.txt`）。

5 开发日志

- 2026-12-06，v1.2.0。七阶段迁移，保留经典入口兼容。新版默认回归不打开经典窗口。验证边界见版本记录。

- 2026-12-03，v1.1.2（移除正弦堵转寻峰打滑中止限制）。按现场要求移除「正弦堵转」正/负双向寻峰的角度打滑中止限制，仅保留手动急停、超矩、反接与电流上限饱和保护，便于现场大扭矩台架排查制动器励磁与滑差特性。
- 2026-12-03，v1.1.1（大扭矩/大行程台架正弦堵转寻峰与相电流上限修复）。移除「正弦堵转」双向寻峰超时限制与低速硬顶（原 `3.5 °/s` 与 `15 s` 超时导致 `±280 N·m / ±60°` 负寻峰被截断），升级为在线局部刚度自适应控速 + 实测非线性 `θ(τ)` 双向查找表插值 + 60° 停滞真打滑与电流饱和保护 + 按行程自适应回中与峰顶微调；修复大电流标定自检触发 `UnsafePlan` 问题，标定向导新增板卡 Flash 相电流上限实时提示与一键提高写入 Flash 按钮，全站扭矩/电流上限放宽至 `500 N·m / 400 A`，切换台架预设时自动同步提高 `motor_limit_ma`。
- 2026-12-02，v1.1.0（功能升级与全模式控制重构）。新增「正弦堵转」双侧物理角刚度前馈闭环模式（实机 COM13 ±20 N·m 0.1–0.5 Hz 与 60 s 连续 18 周期烤机全过）；升级「堵转」固件 200 Hz 扭矩->20 kHz 位置级联伺服；修复「转动带载」多圈相对位置锚点及大台架磁粉制动器 PID 归一化与自动定载低速死锁问题；首页新增 Flash 策略状态条与一键切策略标签页；「设备与安全」新增 4 模式工程调试台；修复长时高频计划预览欠采样混叠 Bug（≥24 点/周期）。
- 2026-12-01，v1.0.0（正式版）。正式交付里程碑版本：补齐滚轮缩放/框选/平移交互、计划预览双图/单图切换、参数独立勾选与峰谷水平虚线标线、实时示波器全局 Y/局部 Y 切换与最新值水平虚线读数游标、高审美矢量 SVG HTML 报告及时间戳防缓存。
- 2026-11-10 至 2026-12-01，v0.2.0-beta 至 v2.4.0-beta。历史研发测试迭代（详见 `README_2_版本记录_v1.2.0.txt` 附录）。

6 接手须知

先读 docs/platform.md，按问题选择一条调用链。自动化接口见 Automation/README.md。

- 仓库根目录先读 `AGENTS.md` 与当前版本的三份 README（`README_*_v<主>.<次>.<修订>.txt`）。
- 常用命令（PowerShell）：
  - 前端构建：`cd Source/web-ui && npx tsc --noEmit && npm run build`（自动输出至 `Source/ui.html`）
  - 上位机构建：`powershell -ExecutionPolicy Bypass -File Source/build.ps1 -OutputDirectory D:\MotorWorkbench`
  - 桌面 GUI 验收：`powershell -ExecutionPolicy Bypass -File Source/gui-verify.ps1`（产物在 `Source/validation/gui-acceptance/report.html`）
  - 版本校验与打包：`powershell -ExecutionPolicy Bypass -File Source/package.ps1`
- 硬件联机要点：V1 控制口为 USB1 原生 CDC（本机实测 COM13），握手使用 GET_CAPS / GET_FEATURES；CAN1 接 CN1，扭矩传感器接 CN5，制动器模拟给定用 U11。连接大电机/大制动器台架首次运行时，可在标定向导或「设备与安全」中将板卡 Flash「相电流上限 (A)」设至电机安全工作电流并写入 Flash。

7 已知限制与待办

新增流程待实机对时、反馈极性、卸载和故障验收。回放使用 Automation/replay.ps1。包只能组合已支持的动作与分析。下列历史说明以本次交接为准。

- 当前架构面向单轴测功台架；5 小时连续运行按 200 Hz 约产生 360 万个样本点，导出大文件需保证磁盘空间。
- 极高频率且超长单段（例如 > 10 Hz × 600 s 以上，周期数超 6000 个）计划预览受单段 6000 点上限约束；可在图上滚轮局部放大或缩短单周期预览时长查看细节。
- 后续规划：图上直接拖动控制点、跨组多选、条件触发跳转、扫频试验与多节点协同调度。
