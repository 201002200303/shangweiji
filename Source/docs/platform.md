# MotorWorkbench 重构与交接

基线为 175fef9，正式版 v1.1.2。七阶段合并交付 v1.2.0。主分支与历史发行包用于回退。切换版本前先结束试验并核对设备状态。不要用旧版覆盖新记录。

## 计划与验收

0. 已备份 Git 历史、源码和发布包。独立解压重建后现代 GUI 通过 11/11。旧窗口回归按工程师要求停止。
1. 已拆分生产目录并共用 sources.ps1。默认 verify.ps1 运行协议、虚拟板、控制及计划测试，gui-verify.ps1 验收现代窗口。旧窗口仅在显式使用 -IncludeClassicWindows 时运行。移动后离线回归通过，成品解压重建随发版复核。
2. Runtime/RunSupervisor 由工作线程先确认停止、清理、发布结果，再唤醒等待者。未确认时界面持续显示原因，连接时重新查询 Idle。离线回归（含取消与清理异常交错）及前端类型检查通过。窗口证据见 validation/gui-acceptance/report.html。
3. 多通道采集、原始记录与回放。核对缺口、时间、落盘失败和离线复算。
4. 分离计划、阶段调度和模式控制。检查时间、轮次、旧配方和每项实际限制。
5. 试验库与双向刚度包。分别记录仿真、历史数据复算和实机证据。
6. 用恒速带载扫点验证第二个包无需专用窗口或独立执行器。
7. 在同一运行宿主上提供本地自动化接口、MCP 和 Skill。

## 从哪里开始读

默认桌面从 UiKit.cs 进入 Host/ModernWorkbenchForm。web-ui/src 的 React 页面通过 Host/ModernBridge 调用 Application/ModernWorkbenchSession。后者仍负责连接、活动、设置和调试，后续逐项迁移。

|问题|起点|相邻模块|
|---|---|---|
|配方或预览不符|Planning/TrialPlanCompiler|tests/TrialPlanChecks|
|试验执行或停止|Runtime/ModernTrialExecutor、BoardActivityCoordinator|tests/BoardActivityChecks|
|标定与定载|Control/BrakeCalibrationRunner|Devices/H723/H723Connection|
|握手、数据、板卡拒绝|Devices/H723/BoardSession、BoardMessages、BoardProtocol|board/ 协议与向量，Firmware_H723/src/bench.c|
|实时图和导出|Recording/ModernRunJournal|Host/ModernBridge、web-ui/src|

目录表示代码归属，当前仍在同一 .NET Framework 程序集中。新增生产模块要登记 sources.ps1。测试只进入回归程序。旧窗口相关文件暂留原位。修改协议须同时核对固件和测试向量。

工程师应能看到实际限制值、单位、来源、适用条件和处理位置。硬件能力、板卡读回、配置、算法条件和建议值分开说明。未知项标为未读取，禁止把未确认显示为已停机。

## 采集与回放

现代试验在 %LOCALAPPDATA%\MotorWorkbench\Runs 下逐次建目录。manifest.json 固定输入、板卡代次和时钟频率。events.jsonl 的 ticks 是相对主机单调时钟，rx 与 tx-setpoint 保留完整协议帧（Base64），时间分别表示解码收到和主机写入返回。设备采样时刻与反馈年龄仍需从帧中提取。settings、step 是配置和阶段事件。原始帧只能恢复已经到达主机的数据。result.json 仅在正常封存后出现，须另查 error 和 stop。中断时保留可读前缀，回放遇到损坏行会指出行号。写入队列 8192 条，积压或磁盘失败会中止并报告记录不完整。

阶段 3 已验证虚拟收帧回放、损坏尾行、VESC 分包、CRC 和跨圈。设置 MWB_STIFFNESS_FIXTURES 为历史 CSV 所在目录可附加复算。2026-12-06 复算历史文件 A4310 共 23196 行，正负刚度 3.8927 / 1.0996，A4315 共 23106 行，1.1044 / 1.3676 N·m/角分，后者极差相对均值 12.45% / 11.40%。历史输入不随软件分发。5% 为研发建议。实机第二路接入与时间偏差需单独验证。

## 调度、控制与限制

阶段 4 将循环交给 Runtime/TrialScheduler，显式时限由 StageBudget 计算。Control/SineStallController 和 AutoLoadController 分别负责正弦辨识与定载。取消失效的寻峰超时校验，保留工程师指定的总时限。CSV 旧 round 仍为组内轮次，末尾追加 global_round 与 group_round。

Planning/LimitReview 是自由编排预检和执行共同使用的板卡约束检查。界面“限制与预检”可检查勾选或全部段。主机记录 limits 事件。设备实际能力、样品与工装仍需现场复核。手动调试不再将大于 100 A 的请求默默改成 100 A，按实际模式、板卡读回和协议校验。注意核对历史参数再启动。阶段内已编译并验证电流、电压冲突和旧超时输入。整体验收以最终发布记录为准。

## 一次运行如何穿过系统

1. 试验库通过 Host/ModernBridge 调用 Application/ExperimentCommands。Planning/ExperimentCatalog 按 id 和摘要重读定义，防止界面看到的包已经过期。检查参数不会启动运动。启动时再次读板。
2. BoardActivityCoordinator 在会话内分配独占活动。连接代次标识重连，BOOT_ID 标识板卡启动，板卡 RUN_ID 关联帧，上位机 runId 用于停止指定任务。RunSupervisor 管理收尾。已发停止、板卡确认 Idle 和机械静止是三件事。
3. H723Connection 管理连接及命令所有权，BoardSession 处理收发、确认、重试和遥测。BoardMessages 决定字段与单位，BoardProtocol 决定帧编码。协议定义及向量在 board。查传输错误先看握手、CRC、超时和启动代次。
4. 配套 Firmware_H723 的 V1 经 USB CDC，V2 经串口桥。src/bench.c 处理模式、联锁和遥测，h723 目录负责硬件收发。CN1 的 CAN 与电机通信，CN5 接 DYN-200，OUT1 给制动器。核对实物板型和固件版本。配套代码常规遥测约每 20 ms 发布，5 ms 给定周期不意味着每秒有 200 个独立扭矩点。
5. 刚度使用 Devices/Vesc/FlangeEncoder 的独立串口。Runtime/TorqueCycleRun 管理稳压、基准、周期、反馈年龄和中止，Control/SignedTorqueController 只算下一次电流。Recording/RunArchive 保存证据，ModernRunJournal 供界面和普通导出使用。AnalysisHost/StiffnessAnalysis 算指标，StiffnessReport 生成 HTML 内嵌 SVG。详见[试验说明](../Experiments/stiffness/method.md)。
6. 先读 result.json 的停止和异常，再看分析目录。已封存的采集仍可能分析失败。缺失报告时查 analysis-error.txt。缺失停止证据按未确认处理。磁盘空间和长试验内存需自行监控，当前没有自动轮转。离线回放和本机接口见 [Automation](../Automation/README.md)。

## 阶段 5 至 7 如何复用

|想改什么|先改哪里|怎样验证|
|---|---|---|
|扫点列表或重复步骤|复制 Experiments/load-sweep/manifest.json，换唯一 id 和版本。forEach 展开列表，$item 取当前值，$参数名取数值|放入 %LOCALAPPDATA%/MotorWorkbench/Experiments/自定义目录，重新加载，核对展开结果、末段窗口和缺样点|
|刚度默认参数|复制 stiffness 清单并保留所需键，改示例值和标识|核对低载和完整计划，先演练|
|设备或新闭环|编解码放 Devices，算法放 Control，节拍与停止放 Runtime，预检放 Planning|协议向量、断连、超时和虚拟模型测试，另做台架验收|
|拟合或判据|AnalysisHost 中独立版本化方法，保留旧结果|复算相同 CSV，逐圈比对方向、加载区间、点数和单位|
|页面或 Agent|页面在 web-ui/src，自动化适配在 Automation，调用同一会话|类型检查并生成 ui.html，运行新版 GUI 和 test_adapter.py|

目前支持 plan + segments 和 signed-triangle + torsion-ols-v1。扫点由 RecipeExpansion 展开并复用普通编排，SegmentAnalysis 检查稳定窗口。已有能力内的配方不用编译。新的操作或算法仍要在宿主注册、校验、测试并构建。外部清单只解释数据。刚度仍有专用循环，部分旧控制器仍引用执行进度和日志类型。

## 工程师怎样定位限制

- 自由编排到“限制与预检”读当前板卡和段参数。试验库在所选包中核对，演练显示虚拟板值。修改后重新检查。运行目录的 limits 事件用于复核实际读回。
- 电流达不到先分清相电流、母线电流与目标扭矩。核对模式、工程限流、板卡读回、协议量化和驱动器。为避免旧点动参数突然放大，超过旧 100 A 的手动请求需要在当前连接显式确认。该数值不代表额定值。
- OUT1 核对量程、限制、变化率、稳压时间和回采。指令到位无法证明夹紧。未知固件、驱动器内部和外部电源限制无法由页面穷举。
- 刚度低载预检与连接、样品和参数绑定。单圈无法评价重复性。换实物或重新装夹后重新预检。示例不能充当产品标准。
- 待现场确认测角来源、比例、极性、对时、载荷路径、控制稳定性、断连停止及卸载。Windows 调度不提供硬实时保证。本次未刷写板卡或运行实机。
- 交接时附版本、包与参数、连接信息、故障前后事件、停止结果和对应模块测试。无需加载整仓、生成的 ui.html 或全部历史波形。
