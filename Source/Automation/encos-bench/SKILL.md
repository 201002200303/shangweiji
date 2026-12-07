---
name: encos-bench
description: 使用本地 MotorWorkbench 试验库核对因克斯关节模组台架、预检配方、演练、复算双向刚度和读取扫点结果。仅在使用该台架或其记录时调用。
---

# 因克斯台架

先读取 status 与 packages。以当前连接、包版本和 digest 为准。试验库页面底部显示本机地址。没有 MCP 时用同目录上一级 mwb.py 的 CLI。不要打开第二个设备控制进程。

从包的 parameters 逐项构造 values，四列依次为键、名称、单位、样例值。计划包含 id、digest、values、simulate、checkOnly。先 review。样例值不能充当实机设置。simulate 工具强制离线。拒绝时向工程师列出请求、有效范围、来源与可调整位置。

connect 指定已获工程师许可的设备，virtual 用于虚拟板。status 检查 envelope 和到期时间。start 在当前连接执行，忽略 simulate 字段。包络内可复测和调参。checkOnly 为真时只跑低载。不得自行扩大授权。超时先查状态，stop 使用本次 runId，核对 stopResult 和现场停机状态。

背隙包输入 rated，正式峰值为 3%，默认十圈。单端测量假设输出锁死。原始扭矩用于过矩中止。读取 analysisStatus、archivePath 和 result.json，核对丢帧、抖动及停机。analyze 复算历史刚度 CSV。脚本包自动出图，失败查看 analysis-error.txt。演练数据不能用于验收。

Read-only tools `modules` and `bench` return module specifications and the current fixture, sensor-side recommendations and auxiliary channel. Import explicitly. Check units and effective limits before running.
