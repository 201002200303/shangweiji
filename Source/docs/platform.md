# MotorWorkbench 重构与交接

基线为 175fef9，正式版 v1.1.2。重构分支的中间提交用于验证，全批次完成后再统一编号发版。主分支与历史发行包用于回退。切换版本前先结束试验并核对设备状态。不要用旧版覆盖新记录。

## 计划与验收

0. 已备份 Git 历史、源码和发布包。独立解压重建后现代 GUI 通过 11/11。旧窗口回归按工程师要求停止。
1. 已拆分生产目录并共用 sources.ps1。默认 verify.ps1 运行协议、虚拟板、控制及计划测试，gui-verify.ps1 验收现代窗口。旧窗口仅在显式使用 -IncludeClassicWindows 时运行。移动后离线回归通过，成品解压重建随发版复核。
2. Runtime/RunSupervisor 由工作线程先确认停止、清理、发布结果，再唤醒等待者。未确认时界面持续显示原因，连接时重新查询 Idle。离线回归（含取消与清理异常交错）及前端类型检查通过。最终窗口验收待发版。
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

阶段 3 已验证虚拟收帧回放、损坏尾行、VESC 分包、CRC 和跨圈。设置 MWB_STIFFNESS_FIXTURES 为历史 CSV 所在目录可附加复算。2026-12-06 实测文件 A4310 共 23196 行，正负刚度 3.8927 / 1.0996，A4315 共 23106 行，1.1044 / 1.3676 N·m/角分，后者极差相对均值 12.45% / 11.40%。历史输入不随软件分发。5% 为研发建议。实机第二路接入与时间偏差需单独验证。

## 调度、控制与限制

阶段 4 将循环交给 Runtime/TrialScheduler，显式时限由 StageBudget 计算。Control/SineStallController 和 AutoLoadController 分别负责正弦辨识与定载。取消失效的寻峰超时校验，保留工程师指定的总时限。CSV 旧 round 仍为组内轮次，末尾追加 global_round 与 group_round。

Planning/LimitReview 是自由编排预检和执行共同使用的板卡约束检查。界面“限制与预检”可检查勾选或全部段。主机记录 limits 事件。设备实际能力、样品与工装仍需现场复核。手动调试不再将大于 100 A 的请求默默改成 100 A，按实际模式、板卡读回和协议校验。注意核对历史参数再启动。阶段内已编译并验证电流、电压冲突和旧超时输入。整体验收以最终发布记录为准。
