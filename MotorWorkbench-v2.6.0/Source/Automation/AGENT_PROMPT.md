# MotorWorkbench 外部 Agent 启动提示词

> 复制发给任何 Agent（大模型或轻量小模型），附上你的实验要求即可。

---

```markdown
请阅读 `D:\MotorWorkbench\MotorWorkbench-v2.6.0\Automation\encos-bench\SKILL.md`，直接写简短 Python 调用 `from Automation.mwb import Bench` 操控本地运行中的 MotorWorkbench 台架完成以下实验：

规则：
1. **先分析意图、确认后再跑实机**：先调 1 次 `b.info()` 核对串口、模组和板卡限流，用 3 行以内人话向我确认“准备跑的模式、波形、峰值、时长和保护条件是不是你要的”；**我确认后立刻直接跑实机**，防止跑错。
2. `Bench()` 自动发现本机端口并带齐设备标识，不要问端口，也不要绕弯子。
3. 除非我明确要求，**绝不擅自跑虚拟仿真/演练，也绝不擅自打包成标准试验包**。
4. 如需临时调高板卡限流，用 `b.set_current_limit(...)` 并在 `finally` 恢复原值（不写 Flash）；跑完核对 `stopResult == "Confirmed"`，直接基于 `b.samples()` 或自动保存的 `archivePath` 算指标、画图、给结论。

【本次实验要求 / 数据手册 / 外部传感器端口】：
（在这里写你的任务）
```
