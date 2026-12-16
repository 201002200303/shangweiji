---
name: encos-bench
description: 使用本地 MotorWorkbench 试验库核对因克斯关节模组台架、预检配方、演练、测堵转或恒速带载热平衡、复算双向刚度和读取扫点结果。也用于扩展 MotorWorkbench 试验包。
---

# 因克斯台架

先读取 status 与 packages。以当前连接、包版本和 digest 为准。在试验库的「高级工具（历史复算 · 自动化授权 · 目录）」中查看本机地址。没有 MCP 时用同目录上一级 mwb.py 的 CLI。不要打开第二个设备控制进程。

从包的 parameters 逐项构造 values，四列依次为键、名称、单位、样例值。计划包含 id、digest、values、simulate、checkOnly。先 review。样例值不能充当实机设置。simulate 工具强制离线。拒绝时向工程师列出请求、有效范围、来源与可调整位置。

connect 指定已获工程师许可的设备，virtual 用于虚拟板。status 检查 envelope 和到期时间。start 的 plan 必须原样携带本次预检的 connectionId 和 bootId，换板后重新核对和授权。start 在当前连接执行，忽略 simulate 字段。包络内可复测和调参。checkOnly 为真时只跑低载。不得自行扩大授权。超时先查状态，stop 使用本次 runId，核对 stopResult 和现场停机状态。

背隙包输入 rated，正式峰值为 3%，默认十圈。单端测量假设输出锁死。原始扭矩用于过矩中止。读取 analysisStatus、archivePath 和 result.json，核对丢帧、抖动及停机。analyze 复算历史刚度 CSV。脚本包自动出图，失败查看 analysis-error.txt。演练数据不能用于验收。

`thermal-equilibrium` 通过 `workMode` 选择堵转（`stall`，默认）或恒速转动带载（`rotary`）。堵转按 `volts` 抱死后控相电流。转动按带符号的非零 `speedRpm` 控速，`rotaryCurrentLimitA` 限制相电流，制动器按扭矩闭环加载。模式 A（`fixed-current`）在堵转使用 `currentA`，在转动使用 `loadTorqueNm`，0 N·m 为空载。模式 B（`target-temp`）在转动使用 `startTorqueNm` 与 `maxTorqueNm`，在堵转使用 `startCurrentA` 与 `maxCurrentA`。预检核对板卡速度模式、相电流与扭矩阈值。转动自动停用堵转打滑判断，示波器自动增加电机转速。

模式 B 共用快速预热、预测刹车与控温寻优、开环恒流或恒载复核。线圈或 MOS 任一路距目标不超过「提前切入控温温差」`approachMarginC`（默认 12 °C）时立即进入寻优。以额定给定为切换起点，按未来 15 s 的双温预测值取最紧约束，温差死区 ±0.5 °C，减流或减载时比例作用为 2 倍，积分更快回退。主导温度稳定在目标 ±0.5 °C 内、双温斜率达标且输出波动不超过 1.5% 时，锁定稳定给定并做恒流或恒载复核。报告标明主导温度。转动模式 B 报告最大持续转动扭矩及对应实测相电流。MOS 控温目标默认 90 °C，保护温度默认 93 °C。旧固件缺少 MOS 读数时按线圈运行。ENCOS CAN 线圈温度在 102.5 °C 饱和，线圈目标最高 100 °C，保护温度最高 101.5 °C。

其余热平衡设置在「热平衡判定」「台架与室温」「安全保护」和「高级整定（一般不用改）」四组中。板载 NTC 默认为「仅记录」，设为「监测外部测点」时才显示保护温度。实时波形的「板载 NTC」通道可按需勾选。

运行中或停机后可点「拟合预测」。模式 B 切入预测刹车与控温寻优时自动开启，随当前拟合段的新样本节流刷新。温度轨分别外推线圈与驱动 MOS，并显示两路预测平衡温度、预计达标时间和目标温度参考线。自动刷新保留手动缩放。本次运行点「取消拟合」后，可用「拟合预测」重新开启。顶部以 °C/h 显示线圈窗口斜率，数值与 K/h 等价。实测达标由控制器判定。

Read-only tools `modules` and `bench` return module specifications and the current fixture, sensor-side recommendations and auxiliary channel. Import explicitly. Check units and effective limits before running.

## 扩展新试验包规范

- 新建试验包时，建议在 `manifest.json` 中提供可选的 `scope`。`layout` 可取 `triple`、`dual` 或 `single`，`windowS` 用秒表示，`0` 是全部。为 `channels` 挑选与试验最相关的几路。14 路标准通道为 `targetTorque`、`torque`、`speed`、`phaseA`、`angle`、`motorCmd`、`outCmdV`、`outMeasV`、`busV`、`busA`、`busW`、`motorC`、`mosC`、`ntcC`。
- 未写 `scope` 的包使用默认波形配置，未知通道会静默忽略。试验人员可以调整波形，再用「恢复包默认通道」还原。
- 参数名称、摘要和帮助提示用工程师平时说的话写清楚。可选的扭矩传感器或外接 NTC 缺失时，允许试验按原流程运行，缺测值留空。仅在动作确实依赖相应反馈时检查它。
