当前版本 v2.1.0
发布日期 2026-11-19

JointBench 联合台架版本记录

版本历史

v2.1.0  2026-11-19  新功能
新增位置往返基准页。使用累计轴角度执行正向 360°、到位停稳、反向返回起点。界面读取实测角度，接受显式速度及相电流限值，并导出含实测图和原始样本的 HTML 报告。带载往返要求前馈覆盖目标，报告标记负载跟踪结果。
涉及文件为 PositionWindow.cs、PositionCycle.cs、PositionBench.cs、MainWindow.cs、BenchDriver.cs、Protocol/、OfflineChecks.cs、WindowChecks.cs、程序集版本、构建与打包脚本及三份 README。
Windows 编译、离线自测和窗口验收通过。虚拟板验证角度到位换向、回零、HTML 波形报告、角度过期、标定范围外负载及取消未确认指令。真实台架位置与带载周期待验。
交付 JointBench-v2.1.0.exe 和 JointBench-v2.1.0.zip。新位置功能需配套 V1 v2.1.0 固件。

v2.0.2  2026-11-19  修复
实机自动扫点先在 OUT1 为 0 mV 时预稳速，转速连续达标 300 ms 后才加载。目标 30 rpm 时容差为 ±1 rpm，预稳速最长 12 s。加载时仅采集转速达标且有效的扭矩样本。持续偏速、堵转或反馈失效时中止并发出停机归零指令，作废本轮前馈表。
涉及文件为 BenchDriver.cs、MainWindow.cs、OfflineChecks.cs、WindowChecks.cs、程序集版本、构建与打包脚本及三份 README。
验证通过 Windows 编译、离线回归及六组窗口验收。虚拟板卡覆盖零输出稳速、短时偏速后重新稳速、持续掉速和堵转归零，以及作废后未写 RAM 或 Flash。已在 COM12 实板完成待机调零，在 RAM 恢复由 Flash 记录核验的原空表和死区偏置，并用发布 EXE 回读 71 个有效扭矩样本。带载扫点待确认实际试验限值后复测。
交付 JointBench-v2.0.2.exe 和 JointBench-v2.0.2.zip。需替换并重启上位机，配套现有 V1 固件 v2.0.0。

v2.0.1  2026-11-19  修复
修复实机自动扫点在遥测累积到 512 批后报「板卡遥测消费积压」。自动扫点持续消费运行遥测，单步调试使用会话的最新读数。
实机前馈表使用有效的 DYN-200 实测样本。反馈缺失、板端故障或停机无法确认时中止标定，采样中止时保留原前馈配置。
涉及文件为 Protocol/BoardSession.cs、BenchDriver.cs、MainWindow.cs、OfflineChecks.cs、WindowChecks.cs、程序集版本、构建与打包脚本及三份 README。
验证通过 Windows 编译、离线回归和五组窗口验收。旧版已复现第 513 批遥测触发积压。新版经虚拟板卡验证自动扫点持续消费超过 512 批遥测、单步调试持续更新、DYN-200 反馈超时中止且界面未写入前馈参数。实板带载扫点待现场复测。
交付 JointBench-v2.0.1.exe 和 JointBench-v2.0.1.zip。需替换并重启上位机，配套现有 V1 固件 v2.0.0。

v2.0.0  2026-11-19  不兼容与重大功能升级
重构为完整波形队列与在线闭环调参工作台，集成 AntdUI 2.4.19 与 ScottPlot 4.1.74 科学绘图库。
新增恒值、线性斜坡、正弦、三角、脉冲、CSV 点表导入与零输出休息段，支持多段分组循环与每段独立转速。
新增前馈（11 点分段线性扭矩-电压前馈表 + 死区偏置）+ PID 在线微调、磁粉制动器自动扫点标定、OUT1 单步电压测试、DYN-200 一键调零、电机单步点动、设备参数经 USB1 一键保存到板端 Flash，以及独立 HTML 拟合误差报告导出。
取消外部强制 XML 审核档案锁死与人为扭矩/转速硬上限，保留可配置保护开关、600 ms 看门狗与板载 K2 实体停止键。
涉及文件：MainWindow.cs、TrialModel.cs、BenchDriver.cs、TrialChart.cs、TrialRecord.cs、WindowChecks.cs、Bootstrap.cs、Protocol/、AssemblyInfo.cs、build.ps1、package.ps1、vendor/ScottPlot*.dll 及三份 README。
验证：Windows 编译、离线自测、四组窗口与导出回归通过；配合 V1 固件 v2.0.0 在实板 COM12 完成握手、OUT1 0-10 V 量程实测、600 ms 断链保护与清故障、USB1 参数写入内部 Flash 并读回校验通过。外设带载待现场接线测试。
交付：重新打包并启动 JointBench-v2.0.0.exe，配套 V1 固件 v2.0.0。

v1.1.0  2026-11-18  新功能
新增 USB1 板端离线配方单槽存取。两种工况均可保存，写后读回核对，
支持读回编辑预览、授权和按键状态、脱机运行状态及有线手动停止。
涉及文件：OfflineRecipe.cs、MainWindow.cs、BenchDriver.cs、Protocol/、
WindowChecks.cs、Bootstrap.cs、程序集及打包脚本、三份 README。
验证：离线自测和真实 WinForms 窗口六组走查通过，按键和串口使用模拟数据。
硬件 USB1、按键、实际掉电持久化和带载待现场验收。
交付：重新打包并启动 JointBench-v1.1.0.exe。离线配方需配套支持该能力的 V1 固件。

v1.0.0  2026-11-18  首版
新增独立 Windows EXE，接入 V1 主控板，支持 41 秒连续扭矩曲线和
30 rpm、16.5 N·m 耐久循环。导出全程 CSV 与当前视窗高清 PNG。
涉及文件：JointBench 的试验、界面、协议、程序集、构建和打包源码及三份 README。
验证：Windows 编译和 EXE 版本核对、模拟两工况、失标重计、停止与断连、
CSV 和 PNG、窗口离线创建及视觉检查通过。实机联调与带载待现场验收。
交付：独立启动 JointBench-v1.0.0.exe，含 ZIP 和校验值。实机需配套 V1 固件。

文档变更

2026-11-18，按现场实板修正 PC 连接方式为 V1 原生 USB1 CDC 虚拟串口。
已核对现有 EXE 的通用 COM 枚举和 V1 能力握手。实机枚举和握手待现场验收。

2026-11-18，V1 固件 v1.0.1 实板已枚举为 COM12，并用 JointBench 同源会话
通过只读握手。实际输出校准、控制和带载待验。

2026-11-18，补记正式 EXE 的连接代码在 COM12 与 V1 v1.0.1 实板握手通过。
生产试验调度和固件核心经离线管道完成 41 秒曲线、两轮耐久及停留中止。

2026-11-18，操作者确认当前 V1 实板 U33 未贴装。以 JointBench v1.1.0 和固件 v1.1.1 复验正式窗体对 COM12 的连接、读回编辑和预览、断开，另复验模拟工况和 CSV、PNG 导出。板端实机启动保持未授权。记录见 Review/V1Programming/2026-11-18-v1.1.1/单板验收.md。
