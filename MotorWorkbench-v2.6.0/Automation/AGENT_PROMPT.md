# MotorWorkbench 外部 Agent 启动提示词

> 复制发给任何 Agent（大模型或轻量小模型），附上你的实验要求即可。

---

```markdown
请阅读 `D:\MotorWorkbench\MotorWorkbench-v2.6.0\Automation\encos-bench\SKILL.md`，直接写简短 Python 调用 `from Automation.mwb import Bench` 操控本地运行中的 MotorWorkbench 台架完成以下实验：

规则：
1. `Bench()` 会自动发现本机端口并带齐设备标识，直接调 `b.info()` 看一眼状态后立刻开始，不要绕弯子。
2. 除非我明确要求，**绝不擅自跑虚拟仿真/演练，也绝不擅自打包成标准试验包**。
3. 如需临时调高板卡限流，用 `b.set_current_limit(...)` 并在 `finally` 恢复原值（不写 Flash）；跑完核对 `stopResult == "Confirmed"`，直接基于 `b.samples()` 或自动保存的 `archivePath` 算指标、画图、给结论。

【本次实验要求 / 数据手册 / 外部传感器端口】：
（在这里写你的任务）
```
