# MotorWorkbench v2.2.0 开发与排障

## 装夹、标定与读数

1. 顶栏「台架装夹」选动力模组。串联时再选待测模组或填写外箱比、额定值、效率和测量位置。实测 Kt 按型号单独保存，指动力模组输出端。旧 4310、4315 的未知常数留空。模组额定值和峰值请按铭牌与电流定义复核。
2. 在试验包点「按当前台架填入建议参数」。刚度用额定，背隙用额定的 3%，扫点示例取 10%、20%、30%。传感器前置时自动折算目标。只填包已声明的对应参数。手填值、限制和独立草稿可继续调整。改周期或峰值后可重算增益。草稿随窗口关闭而结束。
3. 「设备与安全」连接辅助编码器。轻转轴，核对两路符号、倍率、Hz 和年龄。相对归零仅影响显示。实机优先复用常驻口，其次使用试验填写的临时口，均无才按单端处理。演练使用合成数据。断开运行中的测角会使该试验停止。
4. 标定第 3 步可分别展开扫描、板卡和存档。保存优先使用本次完整扫描的单调表，图保留原始点。0 V 残余超过 0.5 N·m 会提示。载入只改草稿。要自检新表，先明确写入曲线并核对回读。方向、小数位和保护分别显式提交。
5. 查看 manifest.json 的导入快照和 plan 实际值。未导入时模组字段为空。pair_delta_ms 为板卡减辅助的主机接收时差，空白表示缺测。历史文件未注明测角方式时保留未知。控制矩阵与适用范围见 Source/docs/control-audit-v2.2.0.md。


v2.0.0 的清理从 v1.2.0（9b97486）开始。保留历史成品，经典窗口及旧专用通道已退出构建。要回退，先停止并确认台架状态，单独解压旧包。不要同时让两个版本占用设备。

## 七步变更与验证边界

1. 从 WebView2、无窗口入口和回归程序分别检查依赖，独立编译，识别旧窗口专属代码。
2. 清理经典 UI、旧 XML 执行器、旧 USB-CAN、G474、热试验窗口、相关专用测试和两套绘图库。仍保留 WebView2 的 WinForms 宿主及新版使用的 H723 协议和虚拟板。
3. ModernWorkbenchSession 统一连接和任务所有权。ManualDrive 独立解析、发布完整点动指令。SessionEnvelope 管理可撤销的会话范围。ExperimentCommands 选择执行能力。历史复算交给 AnalysisHost。
4. TrialRun 为普通编排、扫点和刚度共用读回、归档与分析流程。RunSupervisor 负责先停机、释放资源、封存、发布结果，再解除占用。TrialScheduler.Ticks 提供可取消节拍。标定和手动调试仍各有操作语义。
5. 峰值搜索按方向统一计算。PeakSearch 处理角度、扭矩、寻峰速度与饱和判断，SineStallCalibration 计算跟踪位置，AutoLoadController 判断稳定窗口，SignedTorqueController 算有符号电流。Control 不操作串口、界面或日志。SineStallRun 只在运行层安排准备、保持、回中和跟踪。
6. 试验库按清单显示分组。sections.keys 归入折叠设置，未分组的参数留在主表。summary、previewText、runText 用 {参数名} 引用值，serial 指定实机第二串口，save 指定可复用组。未声明分组的旧包仍可显示全部输入。每个清单摘要一份本机设置，明确载入后才应用。修改清单会得到新摘要。
7. 以下行数为 v2.0.0 历史对比。以 sources.ps1 参与编译的 C# 文件物理行计，含空行和注释，排除测试、固件和生成页面。基线 81 文件 18,512 行，移除旧功能后 40 文件 8,286 行，最终 44 文件 8,033 行。净减 10,479 行，其中现用后端再减 253 行。前端源码净增 44 行。会话从三个 partial 文件共 937 行降至单文件 617 行。正弦相关实现从 798 行降至 544 行。行数用于跟踪规模，验收另看实际执行和测试。

回归会在临时目录创建具有新 ID 的三点反序扫点包并运行、检查报告。已有动作内换流程无需添加页面或编译分支。新增硬件或反馈律仍需开发。桌面验收报告见 [report.html](../validation/gui-acceptance/report.html)。虚拟测试与历史复算不能替代台架验收。

## 从哪里开始读

默认桌面从 UiKit.cs 进入 Host/ModernWorkbenchForm。web-ui/src 的 React 页面通过 Host/ModernBridge 调用 Application/ModernWorkbenchSession。后者管理连接和活动，执行状态按任务保存。

|问题|起点|相邻模块|
|---|---|---|
|配方或预览不符|Planning/TrialPlanCompiler|tests/TrialPlanChecks|
|试验执行或停止|Runtime/ModernTrialExecutor、BoardActivityCoordinator|tests/BoardActivityChecks|
|标定与定载|Runtime/BrakeCalibrationRunner|Devices/H723/H723Connection|
|握手、数据、板卡拒绝|Devices/H723/BoardSession、BoardMessages、BoardProtocol|board/ 协议与向量，Firmware_H723/src/bench.c|
|实时图和导出|Recording/ModernRunJournal|Host/ModernBridge、web-ui/src|

目录表示代码归属，当前仍在同一 .NET Framework 程序集中。新增生产模块要登记 sources.ps1。测试只进入回归程序。历史开发记录可能仍引用旧路径。修改协议须同时核对固件和测试向量。

工程师应能看到实际限制值、单位、来源、适用条件和处理位置。硬件能力、板卡读回、配置、算法条件和建议值分开说明。未知项标为未读取，禁止把未确认显示为已停机。

## 采集与回放

现代试验在 %LOCALAPPDATA%\MotorWorkbench\Runs 下逐次建目录。manifest.json 固定输入、板卡代次和时钟频率。events.jsonl 的 ticks 是相对主机单调时钟，rx 与 tx-setpoint 保留完整协议帧（Base64），时间分别表示解码收到和主机写入返回。设备采样时刻与反馈年龄仍需从帧中提取。settings、step 是配置和阶段事件。原始帧只能恢复已经到达主机的数据。result.json 仅在正常封存后出现，须另查 error 和 stop。中断时保留可读前缀，回放遇到损坏行会指出行号。积压达到 8192 条后丢弃新增原始帧和调试项。配对测量和事件继续排队，长期写入不足可能增加内存。result.json 的 droppedArchiveEvents、jitterCount 记录丢弃数和抖动数。磁盘写入失败单独报错。

阶段 3 已验证虚拟收帧回放、损坏尾行、VESC 分包、CRC 和跨圈。设置 MWB_STIFFNESS_FIXTURES 为历史 CSV 所在目录可附加复算。2026-12-06 复算历史文件 A4310 共 23196 行，正负刚度 3.8927 / 1.0996，A4315 共 23106 行，1.1044 / 1.3676 N·m/角分，后者极差相对均值 12.45% / 11.40%。历史输入不随软件分发。5% 为研发建议。实机第二路接入与时间偏差需单独验证。

## 调度、控制与限制

流式试验共用 Runtime/TrialScheduler，显式时限由 StageBudget 计算。Runtime/SineStallRun 和 Control/AutoLoadController 分别负责正弦辨识与定载。取消失效的寻峰超时校验，保留工程师指定的总时限。CSV 旧 round 保留原有语义，末尾追加 global_round 与 group_round。

Planning/LimitReview 是自由编排预检和执行共同使用的板卡约束检查。界面“限制与预检”可检查勾选或全部段。主机记录 limits 事件。设备实际能力、样品与工装仍需现场复核。手动调试不再将大于 100 A 的请求默默改成 100 A，按实际模式、板卡读回和协议校验。注意核对历史参数再启动。阶段内已编译并验证电流、电压冲突和旧超时输入。整体验收以最终发布记录为准。

## 一次运行如何穿过系统

1. 试验库通过 Host/ModernBridge 调用 Application/ExperimentCommands。Planning/ExperimentCatalog 按 id 和摘要重读定义，防止界面看到的包已经过期。检查参数不会启动运动。启动时再次读板。
2. BoardActivityCoordinator 在会话内分配独占活动。连接代次标识重连，BOOT_ID 标识板卡启动，板卡 RUN_ID 关联帧，上位机 runId 用于停止指定任务。RunSupervisor 管理收尾。已发停止、板卡确认 Idle 和机械静止是三件事。
3. H723Connection 管理连接及命令所有权，BoardSession 处理收发、确认、重试和遥测。BoardMessages 决定字段与单位，BoardProtocol 决定帧编码。协议定义及向量在 board。查传输错误先看握手、CRC、超时和启动代次。
4. 配套 Firmware_H723 的 V1 经 USB CDC，V2 经串口桥。src/bench.c 处理模式、联锁和遥测，h723 目录负责硬件收发。CN1 的 CAN 与电机通信，CN5 接 DYN-200，OUT1 给制动器。核对实物板型和固件版本。配套代码常规遥测约每 20 ms 发布，5 ms 给定周期不意味着每秒有 200 个独立扭矩点。
5. 刚度可选 Devices/Vesc/FlangeEncoder 的独立串口。Runtime/TorqueCycleRun 管理稳压、基准、周期、反馈年龄和中止，Control/SignedTorqueController 只算下一次电流。Recording/RunArchive 保存证据，ModernRunJournal 供界面和普通导出使用。AnalysisHost/StiffnessAnalysis 算指标，StiffnessReport 生成 HTML 内嵌 SVG。详见[试验说明](../Experiments/stiffness/method.md)。
6. 先读 result.json 的停止和异常，再看分析目录。已封存的采集仍可能分析失败。缺失报告时查 analysis-error.txt。缺失停止证据按未确认处理。磁盘空间和长试验内存需自行监控，当前没有自动轮转。离线回放和本机接口见 [Automation](../Automation/README.md)。

## 怎样扩展

|想改什么|先改哪里|怎样验证|
|---|---|---|
|扫点列表或重复步骤|复制 Experiments/load-sweep/manifest.json，换唯一 id 和版本。forEach 展开列表，$item 取当前值，$参数名取数值|放入 %LOCALAPPDATA%/MotorWorkbench/Experiments/自定义目录，重新加载，核对展开结果、末段窗口和缺样点|
|刚度默认参数|复制 stiffness 清单并保留所需键，改示例值和标识|核对低载和完整计划，先演练|
|设备或新闭环|编解码放 Devices，算法放 Control，节拍与停止放 Runtime，预检放 Planning|协议向量、断连、超时和虚拟模型测试，另做台架验收|
|拟合或判据|AnalysisHost 中独立版本化方法，保留旧结果|复算相同 CSV，逐圈比对方向、加载区间、点数和单位|
|页面或 Agent|页面在 web-ui/src，自动化适配在 Automation，调用同一会话|类型检查并生成 ui.html，运行新版 GUI 和 test_adapter.py|

### 添加分析包

复制 Experiments/backlash 到 %LOCALAPPDATA%/MotorWorkbench/Experiments 下的新目录，修改 id、名称及脚本，点击重新加载。整个目录按可信本机代码管理。内置背隙脚本随 EXE 嵌入。外部目录按清单相对路径执行，拒绝绝对路径、上跳和链接。新增控制动作仍需实现与验证。

- operation 选择 plan 或 signed-triangle。两者都接受 analysis 为 none 或 script:analyze.py。原生分析分别为 segments 和 torsion-ols-v1。
- TrialRun 在停机确认、封存后写 measurement.csv。脚本与 none 放运行根目录，原生报告沿用 results 下的目录。脚本参数为 --csv 测量路径、--meta 运行 manifest.json、--out analysis 目录。plan 使用日志列，双向加载使用配对列，dyn200_nm 为原值，torque0 为锁紧值，corrected_nm 为控制反馈。扣零模式由 zeroOffsetMode 决定。
- ExternalScriptAnalyzer 调用 python，MWB_PYTHON 可指定解释器。清单 analysisTimeoutSeconds 默认 120 秒。脚本写 UTF-8 metrics.json，至少含非空 summary，可另写自包含 report.html。桌面在隔离框中展示，建议内嵌 SVG 或 PNG。失败查看 analysis-error.txt，原始数据保留。
- SessionEnvelope 只用于托管启动。连接、授权和独占归 ModernWorkbenchSession，计划上限在 Review 中核对，流式给定发送前复核并检查反馈。具体命令见 Automation/README.md。

## 工程师怎样定位限制

- 自由编排到“限制与预检”读当前板卡和段参数。试验库在所选包中核对，演练显示虚拟板值。修改后重新检查。运行目录的 limits 事件用于复核实际读回。
- 电流达不到先分清相电流、母线电流与目标扭矩。核对模式、工程限流、板卡读回、协议量化和驱动器。手动电流按板卡和协议范围校验。
- OUT1 核对量程、限制、变化率、稳压时间和回采。指令到位无法证明夹紧。设备参数越界会在写入前拒绝。标定表最多 11 点。切换或保存本机存档不改板卡限流。试验库保存台架设置只写本机。未知固件、驱动器内部和外部电源限制无法由页面穷举。
- 刚度可直接正式启动或复测。单圈无法评价重复性。换实物或重新装夹后建议预检。示例不能充当产品标准。
- 待现场确认测角来源、比例、极性、对时、载荷路径、控制稳定性、断连停止及卸载。Windows 调度不提供硬实时保证。本次未刷写板卡或运行实机。
- 交接时附版本、包与参数、连接信息、故障前后事件、停止结果和对应模块测试。无需加载整仓、生成的 ui.html 或全部历史波形。
