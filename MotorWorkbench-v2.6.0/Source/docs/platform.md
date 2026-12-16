# MotorWorkbench v2.8.0 开发与排障

## 原厂目录与本机产品

- [原厂资料核对与复算](验收报告-v2.8.0.md)记录本版数据来源、取值规则和已知差异。[逐项清单](v2.8.0/ENCOS-catalog.csv)使用 UTF-8 BOM，便于用 Excel 打开。
- `Profiles/build_encos.py` 只在维护目录时运行。输入是两本指定版本 PDF 和官网数字快照。运行时从程序内嵌的 `Profiles/joint-modules.json` 读数据，不访问网站，无需 Python。基础性能字段仍在 `JointModuleProfile`，`catalog` 存放原厂参考数据和核对标记。前端通过 `utils/catalog.ts` 和 `ManufacturerDetails` 负责筛选与展示。
- `ProductCatalog.List` 依次合并内置表、旧版外部文件、数据库登记资料和独立实测系数。旧版标定自动复制的原厂条目更新规格并继承实测。自建产品与新增原厂 ID 冲突时，既有装夹保留原 ID，原厂项改用 `encos:` 前缀。登记 API 拒绝自带原厂核对信息。装夹、试验建议及实测值沿用既有优先级。

## 产品与台架

- 从产品库筛选或收藏模组、独立齿轮箱，带入装夹草稿后再保存。样机可跳过型号。资料导入使用 UTF-8 JSON 数组，字段及示例见 [版本验收与交接](验收报告-v2.7.0.md)。先核对候选条目，确认后才写本机数据库。
- 台架管理保留三步操作。填写扫描参数后自动记忆当前装夹的草稿。点击恢复方案设置可重新载入保存值。覆盖或删除前的版本保存在历史中，可恢复到新名称。
- 顶栏显示运行曲线与所选方案的对照。板卡运行值保存在 RAM，按需临时应用，重启后重新核对。上电默认值只能在设备页核对整套运行值后由工程师明确提交。按 F1 查看帮助。

## 装夹、标定与读数

1. 在主页选择「台架方案」。一个方案包含装夹、向导参数和所选标定结果。A 为模组直连扭矩传感器、磁粉制动器，B 在模组和传感器之间增加减速箱。换新组合时，先在「台架装夹」选传动方式与实际测量位置。型号、减速比、效率、额定值、传感器量程和制动器规格均可留空。不清楚的数字请清空，勿用 0 或 1 代替。保存变更会建立未标定草稿，原方案保留。两套设备资料都为空时，请用不同方案名区分，例如「一号架直连」「二号架串联」。软件无法自动识别换件。
2. 在「台架管理」先核对当前板卡的小数位、方向和空载零点。量程文字不改变输入比例。第 2 步填写本次实际要用的转速、电流、目标扭矩和扫点设置。优先使用双向扫描。保护值仍由「设备与安全」和板卡决定。单方向实测电流达到设定上限的 95% 时沿用原有扫点结束条件，界面会说明原因。未覆盖目标时只使用已经测得的范围。
3. 查看正反向斜率、电流跨度、拟合点数和 R²。N·m/A 表示当前传感器轴端扭矩随反馈相电流的变化率，串联箱已包含在实测结果中。转速、温度和传动损失会改变结果。跨度接近反馈分辨率或仅有两个点时，不能单凭 R² 判断精度。电流没有上升趋势时保留可用的制动器曲线，显示系数未辨识。虚拟台架的数值仅供演练。
4. 在第 3 步核对来源，再点「保存到本机」。新建保留当前装夹和向导设置，清空标定结果。另存为复制所选来源。删除当前方案会保留装夹草稿。旧版存档只有曲线时保留当前装夹，请核对后另存。相同型号的不同实物可分别命名。选择、保存、删除方案都不会写板，也不覆盖已编辑的试验参数。
5. 自检读取板卡当前运行表。刷新板卡读值保留保存来源。选择「本次扫描」或「本机方案」，点「临时应用曲线」并核对读值后再自检。顶栏可选同时应用两项上限。RAM 只在本次通电期间使用，撤销可恢复同一连接的上一次应用。设备页核对「上电默认值」时请特别注意零偏、倍率、曲线和保护参数都会整套保存。收到保存应答后还需重启复核。
6. 在试验库按需显式导入台架建议，核对各试验参数及限值。资料不足时相关理论换算显示未知。试验包内保存的接线、参数和测角设置属于该试验。设备页可核对辅助编码器符号、倍率、频率和数据年龄。相对归零只影响显示。实机优先使用常驻口，其次为试验临时口。运行中断开正在使用的测角会使该试验停止。
7. 使用 manifest.json 核对导入快照及计划，pair_delta_ms 为板卡与辅助的主机接收时差，空白表示缺测。查看 HTML 中的运行表快照和有效帧数。历史文件缺少测角信息时保留未知。回归记录与现场复核清单见 Source/docs/验收报告-v2.7.0.md。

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
|堵转与恒速带载热平衡|用 `thermal-equilibrium` 动作，参考 Experiments/thermal-equilibrium/manifest.json。模式 A 恒流或恒载测温，模式 B 按双温限寻流或寻扭矩再开环复核|演练堵转、正反转、空载和闭环带载，核对线圈与 MOS 温度、实测相电流、转速、扭矩和报告|
|设备或新闭环|编解码放 Devices，算法放 Control，节拍与停止放 Runtime，预检放 Planning|协议向量、断连、超时和虚拟模型测试，另做台架验收|
|拟合或判据|AnalysisHost 中独立版本化方法，保留旧结果|复算相同 CSV，逐圈比对方向、加载区间、点数和单位|
|页面或 Agent|页面在 web-ui/src，自动化适配在 Automation，调用同一会话|类型检查并生成 ui.html，运行新版 GUI 和 test_adapter.py|

### 配置实时波形

在试验包的 `manifest.json` 中可选填 `scope`。`layout` 设为 `triple`、`dual` 或 `single`，`windowS` 用秒表示，`0` 显示全部。`channels` 在 14 路标准通道中选填 `targetTorque`、`torque`、`speed`、`phaseA`、`angle`、`motorCmd`、`outCmdV`、`outMeasV`、`busV`、`busA`、`busW`、`motorC`、`mosC`、`ntcC`。

缺省字段采用默认配置，未知通道静默忽略。切换试验包时应用包默认值。现场可在「实时波形」工具栏调整，再点「恢复包默认通道」还原。试验库和试验示波台各自使用自己的设置。

热平衡包默认显示线圈、驱动 MOS、相电流、主控给定和扭矩。「板载 NTC」通道可按需勾选。运行中或停机后点击「拟合预测」，示波器分别按两路有效温度拟合。候选为双指数、去前 15% 单指数和后 55% 尾部单指数，按时间加权的后段误差和末端斜率择优，外推曲线从实测末点接续。紫色线圈与琥珀色 MOS 虚线各带预计平衡温度，竖线标记两路中较晚的斜率达标时刻。模式 B 切入预测刹车与控温寻优时自动启用拟合和双温目标参考线。刷新以新增样本为触发，按试验时间节流。自动刷新保留手动框选和滚轮缩放。点「取消拟合」后，当次运行由操作者点击「拟合预测」重新开启。顶部以 °C/h 显示线圈温升斜率，其数值与 K/h 等价。

选择「恒速转动带载」时默认增加电机转速通道，切回堵转时恢复原包默认通道。两种工况下均可手动调整通道。

### 添加分析包

复制 Experiments/backlash 到 %LOCALAPPDATA%/MotorWorkbench/Experiments 下的新目录，修改 id、名称及脚本，在试验库点「刷新」。整个目录按可信本机代码管理。内置背隙脚本随 EXE 嵌入。外部目录按清单相对路径执行，拒绝绝对路径、上跳和链接。新增控制动作仍需实现与验证。

- 编排流程用 `plan`，双向扭矩循环用 `signed-triangle`。两者都接受 `analysis` 为 `none` 或 `script:analyze.py`，也可分别使用内置分析 `segments` 和 `torsion-ols-v1`。

- `thermal-equilibrium` 默认堵转，以 OUT1 固定电压抱死后按相电流运行。打滑转速、角度限值各自设 0 时停用对应判断。恒速工况使用带符号的非零转速，按「转动相电流上限」控速，跳过制动器抱死并停用堵转打滑判断。模式 A 固定负载扭矩，0 N·m 为空载，正值由板卡闭环加载。模式 B 用额定转动扭矩和最大允许负载扭矩替换对应堵转电流。预检使用板卡支持的速度模式、读回相电流上限和启用阈值的上限扭矩值。模式 A 的最短判稳时间由 `windowS` 决定。板载 NTC 默认仅记录，选「监测外部测点」时显示保护温度。
- 现有上位机协议可读 ENCOS 类型 1 转速反馈半量程，用作该类型的有效可测转速范围。类型 3 按有符号毫转每分钟编码范围检查。固件内部的 `max_speed_mrpm` 没有回读字段，实机试验速度还需按模组与台架的物理上限选择。转动实机需要同时读取线圈和 MOS 温度时，板卡需使用支持独立 MOS 遥测的类型 1 应答。
- 模式 B 起步后的快速预热（`PreHeat`）使用额定值乘预热倍率，受最大允许给定限制。预热在观察窗口判稳且温度仍较低时，给定会在预热阶段逐步上调。线圈或 MOS 任一路距其目标温度不超过「提前切入控温温差」`approachMarginC`（默认 12 °C）时，立即进入预测刹车与控温寻优（`SeekCurrent`）。预测 PI 以额定给定为切换起点，输出按工况的变化率逐步调节。已达到提前温差的热态起步直接控温。
- 预测 PI 使用滤波双温的 15 s 升温预测，取更紧的约束与 ±0.5 °C 死区。减流和减载的比例、积分作用为加流和加载时的 2 倍。观察窗口内主导温度保持在目标 ±0.5 °C、给定波动不超过 1.5% 且双温斜率达标，持续达到 `holdStableS` 后锁定当前给定。开环复核（`VerifyHold`）保持相电流或负载扭矩跑满 `verifyS`，检查两路可用温度斜率和温限。停止确认后生成报告，标明主导温度。
- MOS 控温目标默认 90 °C，两种模式的 MOS 保护温度默认 93 °C、最高 94 °C。缺少独立 MOS 读数时按线圈控温和判稳。ENCOS CAN 线圈温度在 102.5 °C 饱和，线圈目标最高 100 °C，保护温度最高 101.5 °C。分析脚本绘制阶段分界和双温曲线，摘要和标题注明工况与目标转速。转动模式追加 `cmd_load_nm` 到测量 CSV，模式 B 报告最大持续转动扭矩和复核窗口对应的实测相电流。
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
