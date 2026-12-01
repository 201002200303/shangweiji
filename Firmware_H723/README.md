# STM32H723ZET6 联合台架固件

固件使用同级 MotorWorkbench 的 `Source/board/mwb_board_protocol.h`。V1 v2.3.0 通过板上 USB1 原生 CDC 与上位机通信，V2 通过 USB2 的 USART1 / CH9102F 通信。当前驱动通过 CN1 控制一台 ENCOS 电机，通过 CN5 读取一台 DYN-200，并在 U11 输出制动器电压。

## V1 v2.3.0 离线交付

成品和校验文件分别位于 `validation/V1-v2.3.0` 和 `validation/V2-v2.3.0`。V1 公布 5 ms / 200 Hz，V2 交付兼容性编译结果。TIM6 时钟为 64 MHz，预分频 6400、计数周期 50。每个周期采样 K2，处理 USB 命令和控制核，投递 CAN 后再发起有界的 INA238 软 I²C 事务。USB 一次可消费 64 字节，完整 0x26 帧为 46 字节。FDCAN 以单邮箱提交，过期且尚未发送的运动指令可撤换，零电流帧优先于后续重启指令。实际 CAN 仲裁时间与 Windows 发送抖动留待实机测量。

离线主机 CTest 使用包内的 `../Source/board` 和 `tests/v220-params-slot.bin`。该 512 字节参数槽来自历史 `after-v2.2.0-full.bin` 的偏移 0x40400，原镜像 SHA-256 为 C9A0F659501067B4BD6820E9F83C6E2CF2C35906B01DB302C4811E71524A0FB5。回归通过生产用 Flash 日志扫描及参数加载函数验证该槽。下文列出 CMake、Arm GNU、ST HAL、CMSIS 和 V1 原厂 USB 中间件的依赖与配置参数；交叉重建需要本地备齐这些依赖。

## V1 v1.2.0 联合台架候选

- V1 实板使用 PA11、PA12 原生 USB1。STM32H723 的 `USB_OTG_HS` 使用内置全速 PHY，USB 时钟为 HSI48，由 USB1 SOF 校准。复用原厂 `5f44a3f` 的设备配置、CDC 描述符与 ST USB Device Library。Windows 仍选择虚拟 COM 口，接受 921600/8N1 的线路编码。DTR 和 RTS 均可保持为低电平。
- USB OUT 回调只复制一个不超过 64 字节的分包至接收环。主循环解析原二进制协议，按剩余空间让 USB 继续接收。IN 发送复用优先应答和最新遥测队列，USB 忙时下轮再试，未完成的分包继续占用原发送缓冲。识别到 USB 复位、断开或挂起时丢弃旧会话收发队列和在线控制计划，在线运行立即归零并锁存。无事件的在线掉线由板端 600 ms 心跳保护。实体键发起的脱机运行独立于 USB 会话。
- V1 采用原厂提交 `5f44a3f` 中的 INA238 软件 I²C 引脚和寄存器设置，PD12 为 SDA，PD13 为 SCL。每次轮询至多执行一个有时限的事务，主循环先服务当拍控制。核对芯片 ID、配置和转换就绪后才提交新的母线电压及有符号电流样本。读取出错即作废采样，传感器连续无有效数据时按原母线新鲜度保护处理。SCL/SDA 电平、总线时序、母线定标和实际控制周期仍需现场测量。
- V1 在原协议之上增加板卡能力查询、整帧连续曲线计划和曲线遥测。双达标后采用板端时钟执行，段间保留 PID 状态，正常结束沿用卸载与停稳流程。曲线中持续失速达到计划的到标超时时间时锁存并归零。V1 保留原单段闭环，供上位机编排 30 rpm、16.5 N·m 的 30 秒带载和停稳后的 30 秒零输出耐久循环。
- V1 优先使用内部 Flash 的本机档案，且只有档案区完整可读并全空时才尝试旧 V1 EEPROM。未授权仍可握手、显示测量和报警，运行请求会被拒绝。外置 U33 未贴装的实板需要经校准和签核的内部档案才能授权。

## V1 内部 Flash 本机档案

- `0x08038000–0x0803FFFF` 保留为本机档案区，包含扇区 1 最后 32 KiB。程序镜像占用扇区 0，配方占用扇区 2、3。升级或追加前先备份板卡并核对地址，保留扇区 1 的历史数据和配方区。固件只在上电读取本机档案，USB 无档案写入命令。更新通过台架审核后的 SWD 流程。
- 档案区从低地址向高地址排列 256 个 128 字节槽。多字节字段均为小端。偏移 0、4、8 依次放 `MWP1`、从 1 起算的槽位序号和按地址顺序读取的三个 MCU UID 字，20–31 保持 `FF`。32–95 为旧式 `MW23` 原始 64 字节。偏移 96、100、104 依次放 `MWPC`、重复槽位序号和覆盖 0–95 的 IEEE CRC32，108–127 保持 `FF`。维护工具先写并核对前三个 32 字节 Flash word，最后提交第四个 Flash word。
- 上电从高槽向低槽检查，跳过可读且全为 `FF` 的槽。首个非空槽须通过 UID、序号、填充、提交标记、外层 CRC32、内层档案 CRC16、V1 板型、授权位和现有安全限值校验。读取异常、最新槽不合格或最新槽撤销授权时，保持未授权。仅当所有槽都可读且为空时回退到旧 EEPROM。V2 继续使用原 EEPROM 路径。
- 内部 Flash 读探针仅允许访问 V1 档案区与配方区。对预期地址和指令上的精确双位 ECC 总线错误返回读取失败，单比特 ECC 也使该次读取失败。其他总线错误进入原有归零故障路径。GPIO 已处于安全初始状态时加载本机档案，随后再配置 PWM、通信与采样外设。[STM32H723 参考手册 RM0468 §4](https://www.st.com/resource/en/reference_manual/dm00603761.pdf)

## 板载配方与实体键

- 扇区 2 和 3 保存最后一份已提交配方，范围 `0x08040000–0x0807FFFF`。V1 程序链接至扇区 0，扇区 1 为历史保留区。每笔保存采用 512 字节槽，先逐块写 32 字节 Flash word 并读回，再独立提交序号和 CRC32。上电扫描跳过未提交、ECC 读取异常或 CRC 不合格的记录，恢复最新有效记录。槽位用完明确报满，应用运行期间无扇区擦除。升级时现场选择按镜像占用扇区处理，历史和配方区须保留并先备份。[STM32H723 参考手册 RM0468 §4](https://www.st.com/resource/en/reference_manual/dm00603761.pdf)
- 保存时验证配方格式、参数及段间约束。实体启动前再次检查 V1 本机档案、限值、采样和台架联锁。曲线由板端继续执行 41 秒验收工况。耐久模式在每轮双达标后带载 30 秒，卸载并确认停稳后零输出 30 秒，按配方轮数结束。在线操作可停止已连接的脱机试验，脱机运行期间拒绝在线配置、写入或启动。
- v1.2.0 沿用实板核对过的映射 **K1（PG8）启动**和 **K2（PG7）停止**。两键均有 3.3 V 外部 10 kΩ 上拉和 100 nF 对地电容，按下接地，固件使用无内部上拉的低电平触发。K3（PG6）未分配，RST 直接复位 MCU。通用 V1 构建缺省关闭实体映射，通过 `MWB_V1_START_GPIO`、`MWB_V1_STOP_GPIO`、`MWB_V1_KEY_POLARITY` 显式选用。`GET_SAVED_RECIPE` 显示已映射和已就绪两个独立状态。启动键必须在上电后先释放 35 ms，再按住 35 ms。停止键优先触发，持续按住启动键不会触发下一次试验。[按键原理图](../SCH_Schematic1_2_2026-11-12.pdf)
- 实体运行要求板内配方和经确认的本机授权档案，并在启动时再次核对台架联锁。只保存配方会保持 `GET_SAVED_RECIPE` 的就绪位未置位，直到本机档案通过校验。
- CTest 使用虚拟时钟和存储替身验证完整 41 秒脱机曲线、耐久双轮 30 秒带载和 30 秒停留、按键时序、USB 竞争、无档案拦截、最新内部档案优先与撤销、配方存满和每个 Flash word 写入中断。V1 v1.2.0 实板编程、上电读档案、受控掉电后的 ECC 异常读和两项低负载实测仍需现场验收。

## 文件

- `src/bench.c` 负责九态控制、协议分发、BOOT_ID 与序号校验、看门狗、双达标计时、受限 PID、正常卸载及故障锁存。检测故障时先调用同一输出接口归零 PWM 并提交零电流 CAN 请求，再发告警。
- `src/devices.c` 负责 ENCOS 类型 1/3、DYN-200 Modbus-RTU 读取、MCP3204 电压换算和 NTC 温度换算。Modbus 03H 读取 `0x0000` 的两个寄存器，解析四字节有符号整数。小数位、方向、零点、站号和停止位按实物配置。HEX6/HEX8 解码回调留作扩展，当前板端运行固定使用 Modbus。
- `h723/h723_init.c` 配置 GPIO、时钟、USART、CAN1、SPI5、ADC、TIM6/TIM23、硬件 RNG 与独立看门狗，并在适用时通过 PE2/PE3 读取 AT24C02C。V1 初始化 `h723/h723_v1_ina238.c` 的软件 I²C，V2 使用硬件 I2C4。
- `h723/h723_runtime.c` 调度 CAN1、RS485、板端回采、PG5/PD11、V1 INA238 或 V2 INA237、七路 NTC、蜂鸣器和 PC 通信。用 TIM6 提供 5 ms 节拍。通信走中断和有界缓冲，采样在主循环收集。在连续两个节拍未消费时计时中断直接清 PWM，控制核心发现漏拍时锁存。
- `h723/h723_usb_cdc.c` 提供 V1 的 ST CDC 类回调、USB 中断和非阻塞收发适配。
- `src/recipe_journal.c` 存取配方提交记录。`h723/h723_recipe.c` 负责 V1 的配方 Flash 写入及经核对的按键输入。`h723/h723_flash.c` 和 `h723/h723_flash_probe.S` 负责档案区和配方区的限定范围安全读取。
- `src/board_profile.c` 选择最新内部档案并校验本机配置及 CRC。台架安全上限由本机配置约束，PC 配方可以进一步收紧。配置缺失或损坏时保留诊断和零电流，拒绝启动。板端档位使用 0～5 V 或 0～10 V，必须与 H9 实物一致。
- `tools/pack_profile.py` 将已核准的台架参数生成离线 EEPROM 数据。该工具只写指定的新输出文件，写入设备由首轮台架调试人员操作。

## 构建和自测

便携包在 `Firmware_H723/` 目录中运行以下命令。`PROTOCOL_DIR` 指向同一解压目录下的 `Source/board/`，提供 C99 协议测试及 `vectors.txt`。

```sh
cmake -S . -B /tmp/mwb-h723-host -DPROTOCOL_DIR="$PWD/../Source/board" -DCMAKE_BUILD_TYPE=Release
cmake --build /tmp/mwb-h723-host
ctest --test-dir /tmp/mwb-h723-host -V
```

ARM 目标需要 PATH 中的 `arm-none-eabi-gcc` 和 `arm-none-eabi-objcopy`。`MWB_H723_BOARD` 选择 `V1` 或 `V2`，缺省为 `V2`。下列命令使用 STM32CubeH7，也可通过 `HAL_DIR`、`DEVICE_DIR`、`CMSIS_CORE_DIR`、`CMSIS_STARTUP_FILE`、`CMSIS_SYSTEM_FILE` 单独指定依赖。链接脚本针对 ZE 的 512 KiB Flash。

```sh
cmake -S . -B /tmp/mwb-h723-v1 \
  -DPROTOCOL_DIR="$PWD/../Source/board" \
  -DMWB_H723_BOARD=V1 \
  -DMWB_V1_START_GPIO=PG8 \
  -DMWB_V1_STOP_GPIO=PG7 \
  -DMWB_V1_KEY_POLARITY=LOW \
  -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_TOOLCHAIN_FILE=h723/arm-gcc.cmake \
  -DV1_USB_ROOT=/path/to/original/h7_board_test \
  -DSTM32CUBEH7_ROOT=/path/to/STM32CubeH7
cmake --build /tmp/mwb-h723-v1 --parallel
```

本次 Windows 构建使用 Arm GNU Toolchain 13.3.Rel1（GCC 13.3.1）、CMake 3.30、Ninja、ST HAL v1.11.3 和 CMSIS Device v1.10.4。`HAL_DIR` 指向完整 ST HAL v1.11.3。`DEVICE_DIR`、`CMSIS_CORE_DIR` 和 `CMSIS_SYSTEM_FILE` 分别指向原厂工程 `h7_board_test/Drivers/CMSIS/Device/ST/STM32H7xx`、`h7_board_test/Drivers/CMSIS` 和 `h7_board_test/Core/Src/system_stm32h7xx.c`。`CMSIS_STARTUP_FILE` 使用 CMSIS Device v1.10.4 的 `Source/Templates/gcc/startup_stm32h723xx.s`，SHA‑256 为 `1B311C18124D5095F90EF307AA24C4F14D49C9DCE4C4B72B6DFAC5EA6329C393`。`V1_USB_ROOT` 指向与原厂提交 `5f44a3f` 的 USB 源码一致的 `h7_board_test`，使用其 `Core/Inc`、`USB_DEVICE` 的初始化与描述符、`Middlewares/ST/STM32_USB_Device_Library` 的 Core 和 CDC。固件采用自己的 CDC 收发适配。[Arm GNU 工具链](https://developer.arm.com/downloads/-/arm-gnu-toolchain-downloads) · [STM32H7 HAL v1.11.3](https://github.com/STMicroelectronics/stm32h7xx-hal-driver/tree/v1.11.3) · [ST 的 GNU 启动文件](https://github.com/STMicroelectronics/cmsis-device-h7/blob/v1.10.4/Source/Templates/gcc/startup_stm32h723xx.s)

V1 成品 `BoardFirmware_H723_V1-v1.2.0` 的 ELF、HEX、BIN、map 与 SHA‑256 清单位于 `validation/V1-v1.2.0/`。历史版本工件保留在各自目录。V2 构建沿用 `BoardFirmware_H723` 文件名。v1.2.0 的离线验收包括 V1/V2 交叉构建、V1 镜像占用区的核对和 CTest 3/3。此前 v1.1.1 已完成 SWD 备份、烧录与复位回读、USB1 COM12 握手、配方冷启动读回和实体键输入测量。操作者确认当前实板 U33 未贴装。[v1.2.0 离线测试](../Review/V1Programming/2026-11-19-v1.2.0/offline/01-firmware-host.txt) · [v1.1.1 单板验收](../Review/V1Programming/2026-11-18-v1.1.1/单板验收.md)

v2.4.3 的 V1 与 V2 ARM 成品和 SHA-256 清单分别在 `validation/V1-v2.4.3/` 与 `validation/V2-v2.4.3/`。V1 成品仍使用 K1（PG8）和 K2（PG7）的低电平映射。主机 CTest 4/4 通过。ARM 镜像已构建校验，实机烧录待连台架后执行。

## 旧 AT24C02C 配置

以 JSON 整数输入现场确认的值。`--board v1` 生成 V1 专用档案，板型字节 11 为 1，并由 CRC 覆盖。旧 V2 档案的板型字节仍为 0。下面生成未授权文件供离线核对。现场完成校准和签核后才使用 `--arm` 生成已授权的 64 字节 EEPROM 镜像，并由现场人员写入偏移 `0x00` 后读回复核。

```sh
python3 tools/pack_profile.py reviewed-profile.json v1-profile-review.bin --board v1
```

| 字段 | 含义 |
|---|---|
| `dyn_address`, `dyn_decimals`, `dyn_sign`, `dyn_stop_bits`, `dyn_zero_mnm` | DYN-200 实物站号、小数位、方向 ±1、停止位 1/2 和零偏 |
| `can_id`, `can_reply_type`, `type1_speed_range_mrad_s`, `type1_phase_range_ma` | ENCOS 节点、类型 1/3、类型 1 的速度半量程和相电流半量程 |
| `dac_range_mv`, `dac_limit_mv`, `dac_slew_mv_s` | 与 H9 一致的 5000/10000 mV 档位、上限、电压变化率 |
| `sensor_range_mnm`, `coupled_max_mnm`, `trip_mnm` | 已标定量程、允许的外部负载上限、过载跳闸 |
| `motor_max_mrpm`, `motor_limit_ma`, `motor_trip_cc`, `ntc_trip_cc` | 转速、电机限流、驱动/电机温度和板载温度上限，温度单位 0.01 °C |
| `bus_min_v`, `bus_max_v`, `bus_limit_ma` | 板端 48 V 母线电压窗口和电流幅值上限 |
| `kp_x10`, `ki_x10`, `kd_x10` | mV 制式 PID 增益乘以 10 后的整数，Ki/Kd 可为 0 |

串口断线主要由 600 ms 心跳看门狗识别。5 ms 指从故障判定到控制请求，线圈电流、实际机械扭矩和轴停稳须独立测量。CAN 本身故障时应验证驱动器通信超时保护和台架硬急停；MCP3204 只回采本板模拟电压。

参考 [STM32H723 数据手册](https://www.st.com/resource/en/datasheet/stm32h723ze.pdf)、[DYN-200 厂商手册](https://jprorwxhlqmmlq5m-static.micyjz.com/DYN-200%2Btorque%2Bsensor%2BEnglish%2BversionV2.0-aidljBpqKnklqSRlknloilpjp.pdf) 和 [INA237 数据手册](https://www.ti.com/lit/ds/symlink/ina237.pdf)。
