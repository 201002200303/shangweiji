# MotorWorkbench v3.0.0 · Agent 从这里开始（拿起来就用）

- **看这一页就够**：[台架极简 Skill](Automation/encos-bench/SKILL.md)
- **发给外部 Agent 的提示词**：[通用启动提示词](Automation/AGENT_PROMPT.md)
- **一行命令工具**：[Automation/mwb.py](Automation/mwb.py)（自动发现端口、自动带设备标识，无需传 `--port`）

## 最快上手（2 步直跑实机，不要绕去跑虚拟演练）

```powershell
# 第 1 步：看一眼台架状态（自动找端口）
python Automation/mwb.py info

# 第 2 步：直接干活（按需选一条）
python Automation/mwb.py zero
python Automation/mwb.py verify 5 --current 10 --speed 20
python Automation/mwb.py calibrate 8 --current 10 --speed 20
python Automation/mwb.py openloop current 5 0.5 6 --brake-v 0.9
python Automation/mwb.py stall 6 7 14 --shape sine --lock-v 2.5 --current-limit 10
```

- 每次运行自动保存日志至 `%LocalAppData%\MotorWorkbench\Runs\`（命令输出中的 `archivePath`）。
- 需要 MCP 时命令为 `python Automation/mwb.py mcp`（同样自动找端口，也可加 `--port <端口>`）。
- 需要把新实验固化为即插即用标准包时，放入 `%LocalAppData%\MotorWorkbench\Experiments\<id>\` 后点「刷新试验包目录」。
