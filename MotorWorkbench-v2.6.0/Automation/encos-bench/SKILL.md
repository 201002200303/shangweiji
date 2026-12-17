---
name: encos-bench
description: 一行命令直接操控本地 MotorWorkbench 测功台架（自动找端口、自动带设备标识、零废话直跑实机标定/验证/开环/堵转/标准试验包）。
---

# ENCOS 测功台架极简操作指南（拿起来就用）

## 四条铁律（必看）
1. **直接干活，别绕弯**：`python Automation/mwb.py <命令>` 会**自动发现本机端口并自动填好 `connectionId / bootId / fixtureKey`**，不用问端口、不用手动拼 JSON！
2. **绝不擅自跑虚拟演练**：用户让你测实机、标定或验证时，**直接跑下面的一行命令**；只有用户明确说“离线演练/仿真”时才用 `simulate`。
3. **绝不擅自打包成试验包**：平时做实验就是**直接按顺序串联几条一行命令**跑完看数据即可；**只有用户明确说“把这个固化/做成标准试验包”时**，才去建 `Experiments/<id>/`！
4. **不乱加限制**：安全限流以台架当前配置为准，不要自己多加隐藏限制或写死滑移中止；每次运行日志均已自动保存到返回的 `archivePath`。

## 典型实验流程怎么组合（照着串起来跑就行）
- **常规标定 + 测正弦堵转**：`info` → `zero` → `verify 5`（不准才跑 `calibrate 8`）→ `stall 6 7 14 --shape sine --lock-v 2.5`
- **开环正弦测试**：`info` → `openloop current 5 0.5 6 --brake-v 0.9`（或 `openloop position 90 0.5 6 --speed-limit 120`）
- **跑现成标准试验**（刚度 / 背隙 / 热平衡 / 扫点）：`packages` 找到对应 `id` → 直接 `start plan.json`

---

## 常用一行命令（复制即跑）

```powershell
# 1. 一眼看状态（端口、连接串口、有效 Kt、板卡限流、温度）
python Automation/mwb.py info

# 2. 如果未连接，直连串口（例如 COM13）
python Automation/mwb.py connect COM13

# 3. 空载归零
python Automation/mwb.py zero

# 4. 稳态验证（例如验证 5 N·m，默认 10 A / 20 rpm）
python Automation/mwb.py verify 5 --current 10 --speed 20

# 5. 自动扫点标定制动器并自动载入台架（例如扫到 8 N·m）
python Automation/mwb.py calibrate 8 --current 10 --speed 20

# 6. 双向辨识电机 Kt 或动态刚度（自动采纳）
python Automation/mwb.py identify motor --max-a 6 --lock-v 2.5
python Automation/mwb.py identify dynamic --max-a 6 --lock-v 2.5

# 7. 开环波形（支持 current / position / speed；--brake-v 固定电压，--brake-nm 自动定压，都不传即关制动）
python Automation/mwb.py openloop current 5 0.5 6 --brake-v 0.9
python Automation/mwb.py openloop position 90 0.5 6 --speed-limit 120

# 8. 堵转 / 正弦堵转（电流主导自适应，默认 auto）
python Automation/mwb.py stall 6 7 14 --shape sine --lock-v 2.5 --current-limit 10
python Automation/mwb.py stall 6 10 12 --shape triangle --lock-v 2.5 --current-limit 10

# 9. 急停与清故障
python Automation/mwb.py estop
python Automation/mwb.py clear
```

---

## 标准试验包与扩展（按需使用）
- 查看已装试验包：`python Automation/mwb.py packages`
- 运行标准试验包：按包内 `parameters` 写好 `plan.json` 后 `python Automation/mwb.py start plan.json`（仅在用户要求仿真时才用 `simulate`）。
- 自动归档日志位置：命令返回的 `archivePath`（位于 `%LocalAppData%\MotorWorkbench\Runs\`，内含 `manifest.json`、`events.jsonl`、`result.json` 与 CSV）。
- 固化新实验为即插即用包：在 `%LocalAppData%\MotorWorkbench\Experiments\<唯一id>\` 下放置 `manifest.json`（`schema: 1`）与 `analyze.py`，在软件「标准试验库」点「刷新试验包目录」即刻上架。
