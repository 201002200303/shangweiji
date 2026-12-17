# MotorWorkbench 外部 Agent 启动提示词

将下文和本次试验要求一起交给 Agent。

> 先读 `Automation/encos-bench/SKILL.md`，从项目根目录导入 `from Automation.mwb import Bench`。使用 `Automation/mwb.py` 访问本机上位机。
>
> 先分析意图，用 `b.info()` 核对装夹、串口、Kt、故障和限流。用 ≤3 行向我确认模式、波形、峰值、周期或时长、保护条件，等我明确确认后再跑实机。只有我明确要求时才仿真或创建试验包。
>
> 硬保护按 H723 设置核对。结束后核对 `stopResult` 和 `lastError`，用 `b.data()` 分析全量记录，给出指标、结论和归档路径。

**本次试验要求**　填写目的、样品、装夹、关键参数和判定条件。
