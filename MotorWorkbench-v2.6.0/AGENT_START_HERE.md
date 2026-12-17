# MotorWorkbench v3.0.0 · Agent 入口

先读 [Bench 工具卡与三个模板](Automation/encos-bench/SKILL.md)。在项目根目录运行只读检查。

```python
from Automation.mwb import Bench
b = Bench()
print(b.info())
```

先分析意图，用 ≤3 行确认试验方式、关键参数和保护条件。得到明确确认后再跑实机。仅在明确要求时仿真或创建试验包。

[启动提示词](Automation/AGENT_PROMPT.md) · [接入、归档与 MCP](Automation/README.md) · [Python SDK](Automation/mwb.py)
