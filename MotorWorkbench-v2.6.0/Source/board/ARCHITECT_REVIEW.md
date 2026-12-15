# MotorWorkbench 联合台架开发审阅

开发标识沿用 v1.6.4。执行顺序为 Task D → Task E → Task C。前两个阶段分别通过该阶段构建与回归后转入下一阶段。基线 ENCOS 文件 `Protocol.cs` 与 Task B 的帧格式、编解码、头文件和共用向量沿用原契约。

## 变更清单

| 阶段 | 路径 | 职责 |
|---|---|---|
| D | [BoardStreamLink.cs](D:/上位机/MotorWorkbench/BoardStreamLink.cs) | `IBoardStreamLink`、921600/8N1 串口和内存虚拟板卡桥。 |
| D | [BoardSession.cs](D:/上位机/MotorWorkbench/BoardSession.cs) | 后台读写、断包清理、GET_CAPS、单在途指令与重传、200 ms 心跳、遥测与 BOOT_ID 校验、手动清锁。 |
| D | [BoardTrialCoordinator.cs](D:/上位机/MotorWorkbench/BoardTrialCoordinator.cs)、[TelemetrySink.cs](D:/上位机/MotorWorkbench/TelemetrySink.cs)、[RuntimeSettings.cs](D:/上位机/MotorWorkbench/RuntimeSettings.cs)、[CoupledLoadPlan.cs](D:/上位机/MotorWorkbench/CoupledLoadPlan.cs) | 恒定转速段预检和转换、按 MCU COMPLETE 推进、过期反馈处理、进度与追加式 CSV。旧 CSV 44 列原样保留。新 CSV 追加要求的 6 列及计划扭矩 `external_torque_target_nm`，让仅持有 CSV 的读者也能计算历史幅值偏差。 |
| E | [Dashboard.cs](D:/上位机/MotorWorkbench/Dashboard.cs)、[TrialComposer.cs](D:/上位机/MotorWorkbench/TrialComposer.cs)、[TrialEditor.cs](D:/上位机/MotorWorkbench/TrialEditor.cs)、[CoupledEditor.cs](D:/上位机/MotorWorkbench/CoupledEditor.cs) | 互斥通道、连接与遥测状态、故障清除、实机启动确认、配方限值和空载／恒扭矩编辑。 |
| E | [WaveCanvas.cs](D:/上位机/MotorWorkbench/WaveCanvas.cs)、[TrialRunView.cs](D:/上位机/MotorWorkbench/TrialRunView.cs)、[TrialTimeline.cs](D:/上位机/MotorWorkbench/TrialTimeline.cs)、[BoardChart.cs](D:/上位机/MotorWorkbench/BoardChart.cs)、[TrialReport.cs](D:/上位机/MotorWorkbench/TrialReport.cs) | 带扭矩轨迹的计划图、转速和外部扭矩分栏、曲线极值、板卡阶段及卸载偏差报告。PC 时间轴显示实耗时间与板卡阶段。 |
| D/E | [tests/BoardIntegrationChecks.cs](D:/上位机/MotorWorkbench/tests/BoardIntegrationChecks.cs)、[tests/BoardUiChecks.cs](D:/上位机/MotorWorkbench/tests/BoardUiChecks.cs)、[tests/Regression.cs](D:/上位机/MotorWorkbench/tests/Regression.cs)、[verify.ps1](D:/上位机/MotorWorkbench/verify.ps1) | 虚拟板卡端到端、UI 和报告验证。UI 渲染通过独立的 WinForms 进程运行。 |
| C | [include/bench.h](D:/上位机/BoardFirmware_H723/include/bench.h)、[src/bench.c](D:/上位机/BoardFirmware_H723/src/bench.c) | 共享协议、九态机、斜坡/PID、安全与告警。 |
| C | [include/devices.h](D:/上位机/BoardFirmware_H723/include/devices.h)、[src/devices.c](D:/上位机/BoardFirmware_H723/src/devices.c) | ENCOS、DYN-200、MCP3204、NTC。 |
| C | [h723/h723_init.c](D:/上位机/BoardFirmware_H723/h723/h723_init.c)、[h723/h723_runtime.c](D:/上位机/BoardFirmware_H723/h723/h723_runtime.c)、[h723/main.c](D:/上位机/BoardFirmware_H723/h723/main.c)、[h723/h723.h](D:/上位机/BoardFirmware_H723/h723/h723.h) | STM32 外设初始化、200 Hz 驱动与保护执行、USART2 方向管理和非阻塞采样。 |
| C | [include/board_profile.h](D:/上位机/BoardFirmware_H723/include/board_profile.h)、[src/board_profile.c](D:/上位机/BoardFirmware_H723/src/board_profile.c)、[tools/pack_profile.py](D:/上位机/BoardFirmware_H723/tools/pack_profile.py) | 板端参数 CRC、硬上限和离线 EEPROM 数据制作。 |
| C | [CMakeLists.txt](D:/上位机/BoardFirmware_H723/CMakeLists.txt)、[h723/arm-gcc.cmake](D:/上位机/BoardFirmware_H723/h723/arm-gcc.cmake)、[h723/stm32h7xx_hal_conf.h](D:/上位机/BoardFirmware_H723/h723/stm32h7xx_hal_conf.h)、[h723/STM32H723ZE_FLASH.ld](D:/上位机/BoardFirmware_H723/h723/STM32H723ZE_FLASH.ld)、[tests/bench_tests.c](D:/上位机/BoardFirmware_H723/tests/bench_tests.c)、[固件 README](D:/上位机/BoardFirmware_H723/README.md) | 主机构建、自测、目标交叉编译和使用说明。 |

## 验收记录

上位机阶段命令为 `.\build.ps1 -OutputDirectory <临时目录>` 和 `powershell -NoProfile -ExecutionPolicy Bypass -File .\verify.ps1`。Task D 构建和 16 组回归通过，Task E 构建和 17 组回归通过，Task C 完成期间再次执行上位机两项验证，17 组回归通过。

上位机 PASS 组（以输出开头或关键名标识）

1. profile persistence, configurable limits, monitor policies
2. position commands and feedback using simulated CAN link
3. mode switch, native wheel routing, both axes, live gating
4. manual vectors, diagnostic decoders, UUID aggregation
5. four timed motion modes, cancellation, command failure and zero-ack failure
6. G474 text replies, UTF-8/GBK, split telemetry
7. selected execution, workspace and recipe roundtrip
8. trial composition, phase/arc, joins, XML migration
9. manual protocol fixtures, captured fault, shape controls
10. ENCOS mixed frame, position mode editor, recipe and report
11. 40s paging boundaries, partial pages, colored repeated timeline
12. coupled XML v6, independent limits, legacy execution guard
13. board protocol C/C# vectors, payload fields, split/joined streams
14. virtual board dual-stable timing, unload, sequence deduplication
15. board session handshake, ACK retry, empty and loaded steps, disconnect, BOOT_ID restart, CLEAR_FAULT and append-only CSV
16. infinite-tail execution, cancellation, XML, unreachable segment, unit conversion, UI render
17. coupled editor, planned torque, dashboard and dual-track render, board CSV/HTML torque and unload

UI 使用生成的 `board-dashboard.png`、`board-editor.png`、`board-preview.png` 和 `board-run.png` 做目检。在测试窗口尺寸下，主控板状态、协同负载编辑按钮、旋转轴单位、极值徽章及摘要可读。运行时间轴显示板卡阶段。样例 `board-integration.csv` 与 `board-report.html` 来自虚拟板卡。

[连接状态](C:/Users/Administrator/AppData/Local/Temp/motorworkbench-v070-check/board-dashboard.png) · [协同编辑器](C:/Users/Administrator/AppData/Local/Temp/motorworkbench-v070-check/board-editor.png) · [计划曲线](C:/Users/Administrator/AppData/Local/Temp/motorworkbench-v070-check/board-preview.png) · [双曲线](C:/Users/Administrator/AppData/Local/Temp/motorworkbench-v070-check/board-run.png) · [HTML 报告](C:/Users/Administrator/AppData/Local/Temp/motorworkbench-v070-check/board-report.html) · [CSV](C:/Users/Administrator/AppData/Local/Temp/motorworkbench-v070-check/board-integration.csv)

固件主机端在 Ubuntu 24.04 WSL 执行 `cmake -S . -B /tmp/mwb-h723-host -DCMAKE_BUILD_TYPE=Release`、`cmake --build /tmp/mwb-h723-host`、`ctest --test-dir /tmp/mwb-h723-host -V`。`wire_vectors` 与 `bench_state_and_devices` 两项通过。输出覆盖共用向量、直接分发四种请求、ENCOS 类型 1/3、DYN-200 CRC、ADC/NTC 换算、双达标及重新达标、PID 限幅、机械卸载逻辑、过载、600 ms 心跳失效、反馈过期、ESTOP 和 CLEAR_FAULT。

目标构建使用 Arm GNU 13.2.1、ST HAL 1.11.5、STM32H7 CMSIS Device 1.10.6 和 CMSIS Core 5.9.0。用 `-DCMAKE_TOOLCHAIN_FILE=h723/arm-gcc.cmake` 与三个 SDK 路径配置 `/tmp/mwb-h723-arm-final`，运行 `cmake --build /tmp/mwb-h723-arm-final --parallel 4` 成功。链接器仅报告裸机 newlib 的文件操作桩提示。ELF 的 Flash 与 DTCM 装载段已复核。

[ELF](D:/上位机/BoardFirmware_H723/validation/BoardFirmware_H723.elf) · [BIN](D:/上位机/BoardFirmware_H723/validation/BoardFirmware_H723.bin) · [map](D:/上位机/BoardFirmware_H723/validation/BoardFirmware_H723.map) · [上位机验证构建](C:/Users/Administrator/AppData/Local/Temp/mwb-stage-c-final/MotorWorkbench.exe)

固件 BIN 为 41024 字节，SHA-256 为 `B177AB23F193EE4FB32410DEB30ED7D2ED4FDBEEE6A042E1114F7CBDAA0CB539`。上位机验证构建 SHA-256 为 `05238A519DDD738F26F876123CB6AC846D01C607304A5FFC1CD41AC981F8F9BD`。本次产物用于开发审阅，发布定版由架构师统一处理。

## 首轮台架验收

1. **控制板与电源。** 断开电机动力和制动器驱动，按原理图限流上电。确认 48 V 与 5 V 供电监控、PG5 和 PD11、电源故障上报、复位或看门狗触发时 U11 的输出。用 USB2 做 GET_CAPS、复位 BOOT_ID、串口丢包与重连检查。
2. **DYN-200。** CN5 核实电源极性、RS485 A/B、终端电阻、站号、波特率、停止位和 03H 读数。按实物铭牌记录量程，用已知扭矩核实零点、符号、小数位与实际数据间隔。配置程序使用本机标定值。
3. **模拟输出与电机分别测试。** 给制动器接入前，确认 H9 跳线对应外部控制器的 0～5/10 V 输入档位、公共端和失能行为。用表或示波器检查 PF3 PWM、U11 和 MCP3204 读数。电机空载核对 CN1、1 Mbps、节点 ID、类型 1/3、类型 1 反馈量程、限流和零电流回包。验证 CAN 失联时驱动器本地停机策略及独立急停。
4. **低负载闭环。** 先完成零负载周期，再以短时小扭矩核定制动器方向、死区、电压上限、加载斜率和 PID。逐项测量起转、双达标、保持、撤掉 PWM、扭矩进入零点带和轴停稳。依据测量结果核定容差、滤波、过载保护与正常卸载等待阈值。当前 PC 使用 1 s 卸载和 1.5 s 停稳等待作为开发默认值。
5. **故障演练。** 从低能量工况验证掉 USB、传感器断链、丢 CAN、过载、温度、电源异常和模拟回采故障。同步记录故障判定、PWM 写零、零电流请求发送、真实电压和机械响应。验证故障持续时拒绝 CLEAR_FAULT，恢复安全后人工清锁并重新启动。MCP3204 只作为板端电压证据。

真实台架尚未上电和烧录。DYN-200 的实物档案、GP8101 档位、驱动/台架安全边界、PID 增益以及实际卸载耗时仍需现场确认，编译与仿真结果只覆盖软件行为。
