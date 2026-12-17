当前版本 v3.0.0
发布日期 2026-12-17

MotorWorkbench 版本记录

版本历史

v3.0.0  2026-12-17  正式发布，架构与操作流程升级
按负责人要求原版号定稿。公开版本 v3.0.0，产品 3.0.0，程序集和文件 3.0.0.0。
1. 工作区与装夹向导重构：试验台、标准试验库、设备与管理三入口；新增独立磁粉制动器库（默认 400 N·m 制动器，单数据源贯穿选型、抽检与保存）；已有制动器 + 已知模组两步直达确认保存，新建制动器/未知产品按需进入对应标定页；动态响应辨识收进高级折叠项；向导全程草稿缓存，中途退出支持暂存或原子放弃并完整回滚原装夹；右上角方案弹窗合并为一体，切换方案自动同步制动曲线至台架 RAM；顶栏急停旁新增一键「清除故障」按钮。
2. 跨减速比自适应控制与传动换算：串联减速箱未填效率时按 100% 估算有效 Kt 并标注来源；串联减速箱或总速比 ≥ 60 在自动路径下默认走位置级联（自动寻峰，避免高减速比静摩擦粘滑台阶），单模组直连默认走 K_eff 电流主导，均支持手动切换。支持 5 ms 控制和遥测、固定电压稳压、自动寻压保持、变负载闭环、判稳与判准分离。
3. 原始数据存储与导出升级：默认归档改为软件同级 logs\ 目录（只读目录回退至文档目录，测试环境保留临时目录隔离），文件夹改用可读命名（日期_时间_方案_试验名），支持自选默认根目录并永久记忆；试验结束弹出非打断式归档轻提示条，支持一键打开文件夹、另存到指定目录（记住路径）、改名和丢弃废数据。
4. Agent 自动化 SDK 与文档统一：Automation/mwb.py 提供 10 个核心 Bench 方法与 1 页 SKILL.md（要求先分析意图、≤3 行确认再跑实机），修正装夹与有效 Kt 嵌套解析，新增无抽稀全量采样接口（/api/samples?full=1 与 b.data() 全量 CSV 读取），补齐回调异常/中断自动停机与急停兜底、托管会话令牌校验，移除本机绝对路径并保持 Automation/ 与 Source/Automation/ 字节一致。
涉及 Source/web-ui、ui.html、Application、Host、Planning、Control、Runtime、Devices、Recording、Automation、Experiments、tests、gui-tests/GuiRunner.cs、package.ps1、Firmware_H723、根目录和 Source/ 的说明与版本文档。
验证（2026-12-17 最终全量验收）：
- 前端 npx tsc --noEmit、npm test 45/45、npm run build 全部通过。
- Agent 适配器 python Automation/test_adapter.py 通过（15 项 info 字段、6596/6596 全量无抽稀 CSV/HTTP 一致、回调异常与 Ctrl+C 自动停机、MCP 兼容）。
- 完整离线回归 Source/verify.ps1 全部通过（含 80 组标定至双向控制序列、41 档历史增益双向闭环、热平衡/刚度/背隙/负载扫描全套件）。
- 完整桌面 GUI 验收 Source/gui-verify.ps1 30/30 全部通过（真实 WebView2 窗口、虚拟 H723 与 CAN、磁粉制动器库、两步直达与新建空表、方案自动同步、清除故障、保护拒写与读回、七种宽度全屏急停、四个试验包和 CSV/HTML 导出；报告与截图见 Source/validation/gui-acceptance/report.html）。
- check-versions.ps1 与 package.ps1 打包校验全部通过。交付物按 ZIP 内 SHA256SUMS.txt 与外部 .zip.sha256 核对；使用前请在台架安全停机后重启新版上位机。本次打包不刷写板卡固件。

v2.8.0  2026-12-16  功能，ENCOS 产品库扩充和资料核对
按官网和两代原厂手册收录 40 个基础型号、28 个安装款。区分额定堵转与转动，相电流与母线电流。可筛选系列、切换款型、核对手册页码和数据差异。修正 EC-A4315-P2-36 额定堵转扭矩为 15 N·m，兼容旧测量和本机登记。
涉及 Source/Profiles、Planning、Application、web-ui、Recording、tests、gui-tests、发布脚本、版本和操作文档。
验证通过。双解析器核对 40 × 12 个字段，32 个基础型号对照官网数值，另外 8 个官网核对型号，3 份单品手册复核一致。JSON 与 CSV 二次生成一致。类型检查、前端 33/33、离线回归、自动化适配器与桌面 GUI 29/29 通过。未连接实机。需重打包并重启上位机。

v2.7.0  2026-12-16  功能，产品库、台架修订和板卡运行参数
新增离线产品登记与批量导入、台架方案历史恢复、选择与参数记忆、帮助。运行值支持临时应用及撤销，保存上电默认值单独核对完整配置。保留 v2.6.1 原发布物。
涉及 Source/Application、Planning、Host、Recording、web-ui、tests、gui-tests、版本与发布脚本、交接文档。
验证通过版本检查、前端类型检查与 31 项单测、离线回归、无窗口虚拟接口及桌面 GUI 28/28。80 组控制、20 组标定和 7 组传感器数据与上版一致，保留 8 组小扭矩误差超过 10% 的记录。详见 docs/验收报告-v2.7.0.md。需重打包并重启上位机，实机验收待现场验证。

v2.6.1  2026-12-15  修订，台架操作和报告一致性
点动按下编号隔离换向与松开。连接失效清理旧自检，传感器草稿与板卡读值分开核对，标定页提供三位小数快捷设置。修复无效方案被覆盖、装夹残留、试验编号串用、运行表误标 Flash、热曲线跨缺测及平温外推、仿真与实机测角混淆。打包核对本版桌面验收结果。
涉及 Source/Application、Devices/H723、Runtime、Recording、AnalysisHost、Host、Experiments、web-ui、tests、gui-tests、版本与发布脚本、操作及交接文档。
验证完成离线回归、80 组虚拟全流程、7 组传感器、前端类型检查和 29 项单测。桌面 GUI 验收 25/25 和无窗口虚拟接口测试通过。8 组高扭矩电流比、弱制动工况的三角波误差超过 10%，详情见验收报告。实机待现场验证。需重打包并重启上位机。


v2.6.0  2026-12-13  新功能与修复，台架方案、实测辨识和多工况控制
整合装夹、标定和主页选择，未收录型号和减速比可留空。按稳速反馈拟合带空载截距的传感器端系数，保留双向数据与扫描条件。修正自检、曲线归属、Flash 提交、控制段复用、正弦相位、热平衡停机、缺测及报告追溯。虚拟板带入当前台架特性，普通堵转模拟对照随包固件源码的位置控制。未改动固件。
涉及 Source/Application、Control、Devices/H723、Host、Planning、Recording、Runtime、web-ui、tests、gui-tests、构建、版本和文档。
验证完成离线回归、80 组虚拟全流程、7 组传感器设置、前端类型检查、29 项单测和桌面 WebView2 25 项验收。测试明细和现场待验项目详见 Source/docs/验收报告-v2.6.0.md。需要重新打包并重启新版上位机，实机精度未验证。

v2.5.0  2026-12-11  跨工况自适应寻峰与制动器标定
正弦堵转换向按实测响应调速，区分加载和卸载路径；标定自动细分目标附近的电压区间，仅在有效稳速与电流范围内生成前馈表。兼容旧编排的速度参数，保留现有保护。
涉及 Source/Control、Runtime、Planning、web-ui、tests、版本、构建与验收脚本及三份发布文档。
验证：离线回归通过。桌面 GUI 验收已通过虚拟板卡扫描与保存；后续示波器截图时 WebView2 操作取消，完整验收待继续。串联减速箱、制动器更换与单模组实机试验待现场验收。需重启新版上位机并重新打包。

v2.2.2  2026-12-08  修订优化，精简主界面导航、顶栏 Flash 切换胶囊与工程文案通俗化
精简顶部导航栏为 4 个主标签（试验示波台 / 试验库 / 标定向导 / 设备与安全），移除冗余的「限制与预检」顶栏页签，将「检查限值」与可折叠限值报告卡片合入 TrialWorkspace.tsx 示波台内。
顶栏新增「Flash」状态与切换胶囊弹窗：无需切回标定向导即可查看板卡当前 Flash 相电流上限/前馈点数/扭矩上限，并可显式选择本机标定方案写入板卡 Flash。
合并 DeviceSafetyPanel.tsx 中重复的测量通道表格与 6 卡片遥测条为统一的 6 卡片「测量通道」面板；ExperimentLibrary.tsx 新增运行中实时遥测条，并将低频工具（本机自动化授权、历史 CSV 复算、目录端口）收纳为默认折叠的「高级与自动化工具」抽屉，全面改写研发黑话为通俗工程用语。
涉及文件：App.tsx、TrialWorkspace.tsx、DeviceSafetyPanel.tsx、ExperimentLibrary.tsx、GuiRunner.cs、ModernWorkbenchSession.cs、ModernRunJournal.cs、AssemblyInfo.cs、build.ps1、package.ps1、gui-verify.ps1、web-ui/{package.json,index.html} 及三份 v2.2.2 README。
验证：前端类型检查与构建、离线回归、桌面 GUI 验收（16/16）、Python 适配检查与版本清单校验通过。未连接实机，未修改固件。需重打包并重启上位机。

v2.2.1  2026-12-08  修订修复，标定全量程压缩与曲线状态绑定
修复 BrakeCalibrationRunner 细步长截断 11 点导致高扭矩段丢失的问题，改为全量程采样后按扭矩均匀压缩为 11 点并保留首尾端点；新增稳态与 OUT1 到位判据、传感器采样时刻去重及早停原因（达目标扭矩 / 限流 95% / 达电压上限）提示。
自检结果绑定板卡 BootId 与前馈表哈希，换表或重连后旧 PASS 自动标为历史；CalibrationWizard.tsx 新增三源曲线页签切换（本次扫描 / 板卡 Flash / 本机存档），确保右侧图表、写板与保存严格对应同一数据源，并明确与顶栏先验模组库的职责边界（互不覆盖）。
涉及文件：BrakeCalibrationRunner.cs、ModernWorkbenchSession.cs、CalibrationWizard.tsx、types.ts、TransmissionChecks.cs、AssemblyInfo.cs、build.ps1、package.ps1、gui-verify.ps1、web-ui/{package.json,index.html} 及三份 v2.2.1 README。
验证：前端构建、离线回归（含 31 点 0..6 V 压缩至 11 点保留端点单测）、桌面 GUI 验收与版本打包校验通过。未连接实机，未修改固件。需重打包并重启上位机。

v2.2.0  2026-12-07  功能升级，装夹、测量与控制审查
基于 435ebf8。Application、Devices、Host、web-ui 分离扫描、读回与存档，移除隐式 Flash，增加常驻辅助测角、五通道监视。Profiles、Planning 提供模组和传动换算，各包显式导入。Recording、AnalysisHost、Experiments 和 Automation 增加快照、配对统计和查询。Control、Runtime 修正积分、寻峰与锁压窗口。控制审查见 docs/control-audit-v2.2.0.md。
前端类型检查和构建、verify.ps1、桌面 GUI 16/16、Automation/test_adapter.py、版本检查及打包校验通过。见 validation/gui-acceptance/report.html 与 docs/control-audit-v2.2.0.md。未连接实机，未修改固件。需重打包并重启上位机。

v2.1.0  2026-12-06  功能升级，开放脚本分析与会话托管
以 b29a037 为基准。Application、Host、Runtime、Planning、Devices、Recording 和 web-ui 删除预检资格、逐次确认、100 A 旧确认与一次性凭据。保留板卡保护、显式过矩、独占、卸载和 Idle 确认。新增可选辅助测角、扣零、周期抖动容忍、稳压容差与归档丢弃统计。
AnalysisHost、Experiments/backlash、Automation 支持本机 Python 报告、按包络连续执行和显式无头接入。外部脚本需要可信来源和 Python 3.9+。旧托管工具请改用 connect/start。示例与边界见 docs/platform.md 和 Automation/README.md。
验证：前端类型检查与构建、离线回归、WebView2 虚拟板 16/16、CLI/MCP 虚拟托管、版本清单与打包校验。未连接实机，未修改固件。需重新打包并重启。旧同名测试包已另存。

v2.0.0  2026-12-06  不兼容变更，移除经典桌面并精简试验执行
按项目负责人确认，本次正式编号为 v2.0.0，原临时编号 v4.0.0 作废，不计入正式版本。2026-11-20 的同名测试版归档为 v2.0.0-beta。保留 v1.2.0 回退包。经典 USB-CAN、G474、热试验和旧 XML 编排不再随新版提供。
删除旧窗口、执行器、专用测试及 AntdUI、ScottPlot 构建依赖。更新 Application、Runtime、Control、Planning、Host、Experiments、web-ui、测试和打包脚本。共享运行生命周期及试验节拍，独立手动调试、正弦计算和定载判断。寻峰期间的超矩阈值延续至峰值保持，界面可查。
刚度日常表单缩至三项，台架设置按包在本机保存和载入，演练无需串口。新增独立控制计算、外部三点扫点包和新版窗口验收。
设备参数越界、标定表超过 11 点时明确拒绝，预设可能提高板卡限流的行为在操作前提示。验证通过。前端类型与构建、默认离线回归、两份历史刚度复算、临时外部三点扫点包、新版桌面 GUI 15/15（含拒绝写入后读回、设置复用、报告与双向寻峰），版本清单校验通过。未驱动实机，未改固件。实际接线、测角同步、控制稳定性、卸载和断连仍待现场验证。
需重新打包并重启上位机。交付 MotorWorkbench-v2.0.0.exe 与同名 ZIP。

v1.2.0  2026-12-06  新增原子化试验平台与限制预检
重组 Host、Application、Planning、Runtime、Devices、Control、Recording、AnalysisHost，补充采集、试验库、刚度和扫点报告、Automation、现代界面、测试与构建脚本。
验证通过。前端类型检查和构建、默认离线回归、A4310 与 A4315 历史复算、新版 WebView2 虚拟板验收 13/13（含限制读回、刚度演练和报告）、841 条合成遥测回放、无窗口 CLI 与 MCP 冒烟、Skill 格式及版本清单。经典窗口未纳入本次验收。实机极性、对时、负载控制、停机与第三方 Agent 联调待验证。未操作实机或修改固件。
重新打包并重启上位机，交付 MotorWorkbench-v1.2.0.exe 和同名 ZIP。

v1.1.2  2026-12-03  移除正弦堵转寻峰打滑限制
按现场要求移除「正弦堵转」正/负双向寻峰阶段的制动器打滑角度中止限制（ModernTrialExecutor.cs），保留手动停止/急停、超矩保护、传感器反接检测与相电流上限饱和保护，便于大扭矩台架直接观测实测扭矩平台与排查制动器励磁特性。
涉及文件：Source/ModernTrialExecutor.cs、Source/ModernWorkbenchSession.cs、Source/ModernRunJournal.cs、Source/AssemblyInfo.cs、Source/build.ps1、Source/package.ps1、Source/gui-verify.ps1、Source/gui-tests/GuiRunner.cs、Source/web-ui/{package.json,index.html}、Source/web-ui/src/App.tsx、Source/ui.html 及三份 v1.1.2 README。
验证：前端类型检查与构建通过；核心离线回归通过；桌面 GUI 自动化验收 Source/gui-verify.ps1 11/11 全过（报告见 Source/validation/gui-acceptance/report.html）；版本校验 Source/check-versions.ps1 与发布打包 Source/package.ps1 全过。
交付：MotorWorkbench-v1.1.2.exe、MotorWorkbench.exe 与 MotorWorkbench-v1.1.2.zip（配套 Firmware_H723 v2.4.3），重启上位机生效。
v1.1.1  2026-12-03  大扭矩大行程正弦堵转寻峰与大电流上限修复
针对现场 280 N·m / 30 A 大扭矩弹性台架实测暴露的两大问题完成专项修复：
1）修复「正弦堵转」负向寻峰无法到峰问题（ModernTrialExecutor.cs）：
   - 按现场要求彻底取消正/负双向寻峰的时间超时限制（原 `15 s` 超时在大行程 `±56°` 台架上直接掐断负寻峰），保留手动急停、超矩、传感器反接、真打滑停滞（>60° 无扭矩增长或单边 >360°）与电流饱和保护；
   - 移除寻峰低速硬限死（原未到 55% 扭矩前卡死 `3.5 °/s` 且超前限幅仅 `±1.6°`），改为按在线滑动局部刚度 `dτ/dθ`（负寻峰直接继承 `kPos` 初值）与用户「寻峰斜率」倍率自适应控速（卸载与爬坡最高放宽至 `90 °/s`、超前限幅随速放大至 `15°`、速度上限放宽至 `60 rpm`）；
   - 寻峰全程自动记录正/负实测单调非线性 `θ(τ)` 查找表，正弦执行阶段按实测曲线查表插值（精准适配先软后硬的大台架非线性扭转刚度），并按实际峰值行程自适应放宽回中时间、运行转速上限（`80/90 rpm`）与峰顶微调范围（`±25%` 行程）。
2）修复大电流标定自检与试验报 `UnsafePlan` 及界面上限偏小问题（BrakeCalibrationRunner.cs、TrialPlanCompiler.cs、ModernWorkbenchSession.cs、WorkbenchPresets.cs、CalibrationWizard.tsx、TrialWorkspace.tsx、DeviceSafetyPanel.tsx）：
   - 标定自检前预校验设定电流与板卡 Flash `motor_limit_ma`，超限时给出明确中文指引；在「标定向导」第 2/3 步直接显示当前板卡 Flash 相电流上限并在超限时提供「一键提高板卡上限并写入 Flash」按钮；
   - 切换台架预设写入 Flash 时，若预设 `MaxCurrentA` 高于板卡当前 `motor_limit_ma` 则自动同步提高（内置「标准大电机台架」默认提升至 `100 N·m / 35 A`）；
   - 全站标定、自检、堵转、正弦堵转、自动定载与工程调试台上限统一放宽至 `500 N·m / 400 A`。
涉及文件：Source/ModernTrialExecutor.cs、Source/BrakeCalibrationRunner.cs、Source/TrialPlanCompiler.cs、Source/ModernWorkbenchSession.cs、Source/WorkbenchPresets.cs、Source/ModernRunJournal.cs、Source/AssemblyInfo.cs、Source/build.ps1、Source/package.ps1、Source/gui-verify.ps1、Source/gui-tests/GuiRunner.cs、Source/web-ui/{package.json,index.html}、Source/web-ui/src/App.tsx、Source/web-ui/src/components/{CalibrationWizard,TrialWorkspace,DeviceSafetyPanel}.tsx、Source/ui.html 及三份 v1.1.1 README。
验证：TypeScript 零报错与 Vite 单文件构建通过；核心离线回归 `H723Checks`、`BoardActivityChecks`、`H723TrialChecks`、`TrialPlanChecks` 全部通过；桌面 GUI 自动化验收 `Source/gui-verify.ps1` 11/11 全过（报告与截图见 `Source/validation/gui-acceptance/report.html`）；版本校验 `Source/check-versions.ps1` 与发布打包 `Source/package.ps1` 全部通过。±280 N·m 现场大台架负寻峰与全周期正弦堵转待用户连实机复测验收。
交付：MotorWorkbench-v1.1.1.exe、MotorWorkbench.exe 与 MotorWorkbench-v1.1.1.zip（配套 Firmware_H723 v2.4.3），无需重新烧录固件，直接替换重启上位机生效。

v1.1.0  2026-12-02  功能升级与全模式控制重构
面向大扭矩磁粉制动器台架完成三模式核心控制重构、首页 Flash 策略直达、工程级设备调试台上线与计划预览抗混叠修复，全部控制链路已于 COM13 实机台架通过高覆盖烤机验收：
1）新增「正弦堵转」独立试验模式（ModernTrialExecutor.cs、TrialPlanCompiler.cs、TrialWorkspace.tsx）：自动标定正/反双侧齿隙接触点与物理角刚度（`K+ / K-`），基于物理角映射叠加 0.16 s ENCOS 位置伺服相位超前前馈与峰顶（≥70%）慢闭环微调，经 20 kHz 位置内环输出平滑无阶梯、无齿隙冲击的正弦交变堵转扭矩。
2）升级「堵转」模式固件级联伺服（Firmware_H723/src/bench.c、include/bench.h）：将 `MWB_STREAM_STALL_TORQUE` 升级为 200 Hz 扭矩外环 -> 20 kHz ENCOS 位置内环级联架构，引入双精度角度积分、实时局部刚度估算、Smith 预测在途阻尼与安全超前限幅（1.5°/1.8°），兼顾恒值零静差与斜坡/三角/脉冲/高频正弦跟随。
3）修复「转动带载」位置相对锚点与大台架制动器闭环/自动定载防死锁（ModernTrialExecutor.cs、Firmware_H723/src/bench.c）：位置角度段进入时以当前多圈角度为相对 0° 锚点，避免累计多圈轴直接反转回零；固件 `regulate_v2` 将前馈斜率下限由 50 降至 5 mV/N·m 并改为真斜率归一化 PID；修复 `AutoLoad` 低速欠滑移死锁（转速 < 1.5 rpm 仅抑制加压，实测超目标时立即卸载 OUT1）并在磁粉线圈快速充磁爬升期暂停正向积分。
4）首页新增 Flash 策略选择（App.tsx、TrialWorkspace.tsx）：首页左侧栏顶部常驻当前板卡 Flash 策略、小数位与极性状态条，新增「Flash 策略」标签页支持实时回读 Flash 并一键切换烧录台架预设，无需跳转标定向导。
5）「设备与安全」升级 4 模式工程调试台（DeviceSafetyPanel.tsx、api.ts、ModernBridge.cs、ModernWorkbenchSession.cs）：顶部新增 6 卡片实时遥测条；支持鼠标「长按点动」（正/反转按下运行、松开即停，150 ms 心跳保活 + 后端 450 ms 死人开关看门狗兜底）、「微步定位」（相对 ±角度）、「恒流/抱闸」、「持续输出」及 DYN-200 一键清零。
6）修复高频长时计划预览混叠 Bug（TrialPlanCompiler.cs、tests/TrialPlanChecks.cs）：移除预览采样硬上限 160 点的约束，按电机/制动/正弦堵转最高周期频率自动加密至 ≥24 点/周期（单段上限 6000 点），彻底消除 `1 Hz × 100 s` 等多周期正弦预览出现欠采样锯齿与假频失真。
涉及文件：Source/ModernTrialExecutor.cs、Source/TrialPlanCompiler.cs、Source/ModernWorkbenchSession.cs、Source/ModernBridge.cs、Source/ModernRunJournal.cs、Source/AssemblyInfo.cs、Source/build.ps1、Source/package.ps1、Source/gui-verify.ps1、Source/gui-tests/GuiRunner.cs、Source/tests/TrialPlanChecks.cs、Source/web-ui/{package.json,index.html}、Source/web-ui/src/{App.tsx,api.ts,types.ts}、Source/web-ui/src/components/{TrialWorkspace,DeviceSafetyPanel}.tsx、Source/ui.html、Firmware_H723/{src/bench.c,include/bench.h} 及三份 v1.1.0 README。
验证：
- 实机台架验收（COM13，STM32H723 已烧录并校验最新 `bench.c`）：T1 正弦堵转 ±20 N·m / 0.1 Hz（稳态 RMS 1.42 N·m、第 3 周期 0.97 N·m，零台阶/振荡）、T2 正弦堵转 ±20 N·m / 0.5 Hz（连续 5 周期满幅 +20.40/-19.70 N·m，零撞齿）、T3 正弦堵转 ±15 N·m / 0.25 Hz（RMS 1.25 N·m）、T4 堵转全波形（恒值 12 N·m 静差 0.00，斜坡/三角/脉冲/高频正弦全过）、T5/T5B 转动带载全模式全波形（0.00–0.01 N·m 跟踪，相对多圈定位平滑）、AutoLoad 20 N·m @ 1.5 A（零堵转最低 19.89 rpm，锁定 1.397 V，均值 20.88 N·m）、T6 调试台长按正反转（+14.97/-15.02 rpm，450 ms 看门狗自动停机至 Idle，+5° 微步精准）、T7 60 s 连续 18 周期 ±15 N·m 烤机（RMS 1.88 N·m，零故障，末温 NTC 32.6°C / 电机 23.5°C）。
- 自动化与构建校验：TypeScript 零报错与 Vite 单文件构建通过；核心离线测试 `TrialPlanChecks`（含 1 Hz × 100 s 2401 点 100 峰 100 谷抗混叠断言）、`H723Checks`、`BoardActivityChecks`、`H723TrialChecks` 全部通过；桌面 GUI 自动化验收 `Source/gui-verify.ps1` 11/11 全过（报告与截图见 `Source/validation/gui-acceptance/report.html`）；版本校验 `Source/check-versions.ps1` 与打包校验 `Source/package.ps1` 全过。
交付：MotorWorkbench-v1.1.0.exe、MotorWorkbench.exe 与 MotorWorkbench-v1.1.0.zip（含配套 Firmware_H723 源码），重启上位机生效。

v1.0.0  2026-12-01  正式版发布
MotorWorkbench 首个面向台架长期投入使用的正式版（此前全部研发与测试迭代已统一追加 -beta 标识并归档至下方「旧发布标识附录」）。本版集成了现代 WebView2 + React + uPlot 双通道示波器、H723 USB 流式闭环与自动定压工作流、单周期双视角计划预览、设备安全门控及高审美矢量 HTML 实验报告：
1）专业鼠标缩放交互（plotInteractions.ts）：计划预览与实时示波器全面支持滚轮以光标为中心缩放、左键框选放大、右键拖拽平移与双击复位，实时来数不破坏手动缩放状态。
2）计划预览全面升级（DualPreviewChart.tsx）：支持「双图分轨 / 单图叠加」一键切换；放大坐标轴刻度与左侧 Y 轴单位字号便于工程截图；新增「电机给定 / 目标扭矩 / 固定与抱死电压」独立参数勾选（空轨道自动隐藏）；新增「峰值标线」开关，自动在正弦等波动曲线的峰谷处绘制水平虚线横跨至对应 Y 轴并附圆角峰值标签。
3）实时示波器稳定性与读数体验（UPlotOscilloscope.tsx）：新增「全局 Y / 局部 Y」切换（默认全局 Y），按整次运行极值配合舒适最小跨度定标，消除从爬坡切入稳态恒扭矩时的尺度跳动错觉；新增「实时标线」开关（默认开启），在最新采样值处绘制水平虚线横跨至 Y 轴并贴附实时读数游标块；修复工具栏重复按钮与画布胶囊文字对齐问题。
4）高审美矢量 HTML 实验报告与防缓存（ModernRunJournal.cs、ModernBridge.cs、TrialWorkspace.tsx）：导出报告内嵌三张自适应双轴矢量 SVG 波形图（扭矩给定/实测、转速/相电流、OUT1/温升）、6 项实验总览 KPI 卡与分段统计表；导出响应增加时间戳文件名、Cache-Control: no-store 与前端防缓存参数；修正 TrackingError 剔除 AutoLoad 寻压阶段并准确标注「锁压正反转」与带符号扭矩范围。
涉及文件：Source/ModernBridge.cs、Source/ModernRunJournal.cs、Source/ModernWorkbenchSession.cs、Source/AssemblyInfo.cs、Source/build.ps1、Source/package.ps1、Source/check-versions.ps1、Source/gui-verify.ps1、Source/gui-tests/GuiRunner.cs、Source/tests/TrialPlanChecks.cs、Source/web-ui/package.json、Source/web-ui/index.html、Source/web-ui/src/App.tsx、Source/web-ui/src/utils/plotInteractions.ts、Source/web-ui/src/components/{DualPreviewChart,UPlotOscilloscope,TrialWorkspace}.tsx、Source/ui.html、AGENTS.md 及三份带版本号 README。
验证：TypeScript 检查与 Vite 单文件构建通过；桌面 GUI 自动化验收 `Source/gui-verify.ps1` 11/11 全过（报告与截图见 `Source/validation/gui-acceptance/report.html`，已目视确认计划预览、参数勾选、实时示波器全局 Y 与最新值水平虚线游标渲染）；核心离线测试 `H723Checks`、`BoardActivityChecks`、`H723TrialChecks`、`TrialPlanChecks` 与 `--board-ui` 全部通过（整套旧 WinForms `verify.ps1` 因历史窗体等待按用户要求中止）；版本校验 `Source/check-versions.ps1` 与发布打包 `Source/package.ps1` 通过。实机带载长时烤机待连台架执行。
交付：MotorWorkbench-v1.0.0.exe、MotorWorkbench.exe 与 MotorWorkbench-v1.0.0.zip（配套 Firmware_H723 v2.4.3），重启上位机生效。

旧发布标识附录

以下为正式版 v1.0.0 之前的全部研发测试迭代（统一追加 -beta 标识，按版本号倒序整理，不参与正式版清单计数）：

v2.4.0-beta  2026-12-01  功能与体验升级
新增全局执行策略（单遍/指定轮数/指定时长/无限）、单周期双视角高清预览（全部组合各 1 周期 / 当前组合 1 周期）、组合限时截断琥珀色软提示（不锁死）、新建段参数智能继承（模式/抱死电压/限流/斜坡顺延）与示波器默认全时窗（全部）。
验证：桌面 GUI 11/11 通过；Firmware_H723 v2.4.3 已通过 ST-Link 烧录至实机 COM13，完成 DYN-200 调零（28 mN·m）、2 秒自检（实测 1.517 N·m，误差 ±0.019 N·m）、14 秒跨 10 秒阈值多组合运行（AutoLoad 锁定 2.899 V，正弦峰值 -1.645~+1.525 N·m）及实机急停确认（stopConfirmed=True）。

v2.3.1-beta  2026-12-01  架构解耦与安全加固
引入 BoardActivityCoordinator 统一管理试验、标定、点动与参数操作独占租约及 ConfirmIdle 停机确认（断链如实报告停机未确认）；保护参数回读门控、差量提交与 bootId/connectionId 校验；预览与执行共享 TrialPlanCompiler；ModernBridge 从 1,887 行瘦身至 290 行；导出在锁内复制快照、锁外格式化；虚拟板修复低斜率小数累积与模式切换保压。
验证：离线回归与桌面 GUI 11/11 全过，legacy-scan 0 findings。

v2.3.0-beta  2026-12-01  自动定压与数值输入修复
转动带载新增「目标扭矩自动定压」（恒速寻压收敛后锁压执行用户电机波形，同目标相邻段与连续轮次复用锁压，超时安全停机）及 1.5 N·m 正弦电流模板；全站统一 NumericInput 支持清空最后一位无回弹、负数与小数编辑。配套 Firmware_H723 v2.4.3。
验证：离线回归与桌面 GUI 8/8 通过（T7 1.108 s 锁压 0.277 V，DYN-200 峰值 -1.522/+1.523 N·m；T8 WebView2 真实键盘输入通过）。

v2.2.1-beta  2026-11-30  示波器配置持久化与堵转配套
新增 `/api/prefs` 本地持久化，保留通道勾选、视图模式、时间窗口与深浅主题；三联/双联视图严格尊重用户勾选；配套 Firmware_H723 v2.4.2 实机验证版堵转闭环（COM13 0→2→1 N·m 平均误差 0.0856 N·m）。
验证：前端构建、桌面 GUI 6/6 与发布打包校验通过。

v2.2.0-beta  2026-11-30  组合编排回归与示波器防抖
彻底修复示波器画布抖动（useMemo 数据缓存 + React.memo 心跳隔离 + 定高图例）；回归经典「组合 + 段」树形编排、4 种循环策略、6 种波形与撤销栈；界面命名直观化为「转动带载」与「堵转」；配套 Firmware_H723 v2.4.1 自适应 Kt 堵转闭环。

v2.1.0-beta  2026-11-30  现代 WebView2 + React/uPlot 架构升级
上位机架构升级为「C# 核心通信与安全引擎 + WebView2 桌面窗体 + React/uPlot 现代示波器前端」单文件 EXE（保留 `--classic` 传统 WinForms）；上线 6 卡片 KPI、三联 13 通道同步示波器、3 步标定向导与命名台架预设（含实测「小电机+小磁粉制动器」）。
验证：离线回归与桌面 GUI 6/6 通过。

v2.0.0-beta  2026-11-20  H723 流式协议融合
合并 H723 v2.x 与 USB-CAN 工作区，统一 0x26 二进制流式协议（2 ms / 5 ms）与双向稳态平均 11 点标定表。

v1.8.0-beta  2026-11-18  三合一 USB1 只读诊断
新增三合一测试板 USB1 被动诊断通道（母线电压、板载电流与四路模拟量回采），COM10 实收 8 帧通过，18 组离线回归通过。

v1.7.0-beta  2026-11-17  H723 主控板协同协议 v1 冻结
实现 STM32H723ZET6 联合控制全链路：双达标保持、外部扭矩闭环、零输出停留段、双曲线实时图与扩展 CSV/HTML 报告。

v1.2.0-beta – v1.6.4-beta  2026-11-12 至 2026-11-17  经典编排与混控成熟期
陆续交付：相对角度到位/定时换向与平滑往返、到速保持与峰值统计、40 秒分页图与独立进度条、ENCOS 力位混控（MIT）、四控制量交互重构、50 ms 电流分窗均值趋势图、类型 3 浮点回包开关及极值标注。

v0.2.0-beta – v1.1.1-beta  2026-11-10 至 2026-11-12  初期原型与基础通讯
完成 USB-CAN 基础通讯、基础调试、四模式波形队列、设备档案与监控保护、热平衡/堵转队列及便携迁移包（含早期 `v1.0.0-rc1`、`v1.0.0-rc2`、`1.1.0-preview.1`、`1.1.0-preview.2` 标识）。

早期开发记录（已并入后续版本，以下为当时验证结果）

2026-12-09，热平衡试验包加入恒速正反转、空载与闭环带载，自动点亮转速通道。模式 B 在任一路进入界面设置的提前温差时，直接切入 15 s 预测 PI，采用 2 倍减流或减载作用，判稳后进行开环恒流或恒载复核。转动报告增加最大持续转动扭矩与对应实测相电流。
涉及热平衡试验包、温控和运行、虚拟 H723 模型、试验库前端、分析脚本、自动化说明、平台文档及回归。启动重新构建的上位机后使用，当前发布版本与发布日期不变。
前端类型检查、17 项前端单测、前端构建、离线回归和桌面 GUI 验收（22/22）通过。54 °C 热启动用例目标为 80 °C，峰值为 79.97 °C。桌面虚拟装夹以 50 rpm 完成 6.288 N·m 恒载复核，对应实测相电流 4.991 A，全程 MOS 峰值 90.0 °C。正式配置 EXE 以 v2.2.2 构建，程序集版本及副本 SHA-256 一致。桌面报告及截图位于 `Source/validation/gui-acceptance/`。实机验收待现场验证。

2026-12-09，模式 B 改为快速预热、额定采集与拟合、拟合调流与控温、开环恒流复核四阶段。额定段双温拟合计算前馈电流，低通 PI 调流后锁定稳态电流均值。示波器在额定采集和调流时按当前拟合段刷新双温外推、平衡线、预计达标时间和温度目标，保留手动缩放及当次运行的取消选择。分析报告绘制四阶段分界。
涉及热平衡控制器、运行与遥测、试验包与分析脚本、试验库与示波器、前端构建、自动化说明、平台文档及回归。使用新功能需启动本次重新构建的上位机。
前端类型检查、16 项单测、前端构建、离线回归和桌面 GUI 验收（21/21）通过。正式配置 EXE 的程序集、产品版本和副本 SHA-256 校验通过。虚拟 H723 验收报告与截图见 `Source/validation/gui-acceptance/report.html`，实机验收待现场验证。

2026-12-09，精简堵转热平衡参数，按模式和板载 NTC 用途显示对应输入。恒流判稳使用稳定观察窗口。线圈与驱动 MOS 支持后段加权拟合、独立温度外推和共用预计达标时刻。模式 B 双温预热提前切入 PI，恒流复核可由达到目标的任一路主导。
涉及热平衡试验包、`ThermalEquilibriumController.cs`、`ThermalEquilibriumRun.cs`、`H723VirtualBoard.cs`、`thermalFit.ts`、试验库和示波器组件、`ui.html`、回归测试、`encos-bench/SKILL.md` 和 `docs/platform.md`。使用新功能需启动本次重新构建的上位机。
前端类型检查、12 项单测和构建通过。离线回归与桌面 GUI 验收（20/20）通过，正式配置 EXE 的程序集和产品版本校验通过。使用 8 A 历史实机采样验证双路外推。虚拟台架验收报告与截图见 `Source/validation/gui-acceptance/report.html`。

2026-12-09，增加 ENCOS 驱动 MOS 温度透传、线圈和 MOS 双温热平衡、外接 NTC 默认关闭以及示波器拟合预测与取消拟合。实时遥测显示温升斜率，CSV 和分析报告增加驱动 MOS 温度。
涉及 `Devices/H723`、`Control/ThermalEquilibriumController.cs`、`Runtime/ThermalEquilibriumRun.cs`、`Recording/ModernRunJournal.cs`、热平衡试验包、Web UI、验证脚本和平台说明。使用新界面需启动重新构建的上位机。配套固件离线产物见 `Firmware_H723/validation/mos-temp-2026-12-09/`，实机待联调。
前端类型检查、构建和 7 项单测通过。离线回归和桌面 GUI 验收通过。虚拟台架报告与关键截图见 `Source/validation/gui-acceptance/report.html`。

2026-12-09，试验库改为全宽双栏，复用 uPlot 实时示波器。四个内置试验包增加 `manifest.scope` 默认配置，用户可在试验库独立调节并恢复。开始试验自动显示波形，新报告生成后自动显示报告。
涉及试验库前端、`ExperimentCatalog.cs`、四份试验包清单、`PlatformChecks.cs`、`GuiRunner.cs`、`encos-bench/SKILL.md` 和 `docs/platform.md`。使用新界面需启动重新构建的上位机。
前端类型检查与构建、离线回归和桌面 GUI 验收（19/19）通过。虚拟台架验收报告和截图见 `Source/validation/gui-acceptance/report.html`。

文档变更

2026-12-03，发布 v1.1.2，三份 README 同步重命名为 `README_1_开发_v1.1.2.txt`、`README_2_版本记录_v1.1.2.txt`、`README_3_版本清单_v1.1.2.txt` 并清理 `v1.1.1` 同名文档。
2026-12-03，发布 v1.1.1，三份 README 同步重命名为 `README_1_开发_v1.1.1.txt`、`README_2_版本记录_v1.1.1.txt`、`README_3_版本清单_v1.1.1.txt` 并清理 `v1.1.0` 同名文档。
2026-12-02，发布 v1.1.0，三份 README 同步重命名为 `README_1_开发_v1.1.0.txt`、`README_2_版本记录_v1.1.0.txt`、`README_3_版本清单_v1.1.0.txt` 并清理 `v1.0.0` 同名文档。
2026-12-01，正式版 v1.0.0 启用带版本号后缀的三份 README 命名规范（`README_1_开发_v1.0.0.txt`、`README_2_版本记录_v1.0.0.txt`、`README_3_版本清单_v1.0.0.txt`），同步写入 `AGENTS.md` 与 `Source/check-versions.ps1`、`Source/package.ps1`；全面重整精简三份文档，全部历史版本统一标注 `-beta` 归档。
2026-11-20，新增 `Source/TestRecipes/H723-V1-v2.3.0_统一实机验收流程.md`。
2026-11-18，完成原理图核对、便携目录固件路径规范及 `Review/V1烧录与单板闭环实施方案.md`。
2026-12-16，在 Source/docs/ 增加《架构设计与接手指南.md》和《控制逻辑与算例审阅.md》，同步开发交接入口。合订审阅稿放在软件目录的 output/pdf/。仅更新文档，沿用 v2.6.1、原发布日期与发布包。
