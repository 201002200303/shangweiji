当前版本 v2.3.0
发布日期 2026-11-20

STM32H723 V1 联合台架固件版本记录

版本历史

v2.3.0  2026-11-20  功能
加入按需扩展握手、六种电机/制动流式给定与流式角度遥测。MIT 编解码使用驱动器回读的量程，默认 DYN-200 一位小数、回采容差 1500 mV 和零软保护掩码。旧空载荷握手、位置单步、在线调试与 Flash 参数格式继续兼容。
涉及文件为 include/bench.h、include/devices.h、src/bench.c、src/devices.c、motor_mailbox 头文件/实现、h723/h723_init.c、h723/h723_runtime.c、h723/h723_recipe.c、CMakeLists.txt、tests/bench_tests.c、tests/recipe_journal_tests.c、v2.2.0 参数槽测试夹具、Source/board 共享协议与开发文档。
验证结果为主机 CTest 4/4，V1 四键版和 V2 UART 兼容版 ARM 交叉链接成功。虚拟时钟验证 5/2 ms 握手、12000 帧正反转切换、721 帧位置往返、MIT 量程、纯电流/力矩编码、K2/急停和 600 ms 断链归零。V1 四个成品 SHA-256 已回读核对。真实驱动、带载及烧录待统一实机验收。
V1 镜像已重新构建并存入 validation/V1-v2.3.0，安装到台架需后续烧录及复位。配套上位机为 MotorWorkbench v2.0.0。

v2.2.0  2026-11-19  功能
增加 V1 待机只读查询 ENCOS 相电流量程。通过 CAN1 的 E0 1C 查询当前节点，USB1 响应带时戳和数据龄，供比对驱动报告量程与板端 1 型回包解码配置。
涉及文件为 h723/h723_runtime.c、include/bench.h、include/devices.h、src/bench.c、src/devices.c、tests/bench_tests.c、共享协议、CMakeLists.txt 及三份 README。
主机 CTest 3/3、V1 ARM 交叉编译和 V2 兼容性编译通过。模拟 CAN 验证待机查询、超时和零电流命令优先。USB 只读诊断工具通过回包、数据龄和重启测试。V1 实板已烧录并逐字节校验，COM12 实测节点 1 回包 ±30 A，与主板解码配置一致。空载以 10 rpm、1 A 设定起步，最大正向位移 0.122°，随后板端锁存 AcquireTimeout，停机及 OUT1 归零已复核。完整往返计时待验，带载标定未启动。
交付 validation/V1-v2.2.0 目录下的 HEX、ELF、BIN、map 和校验值。需烧录并复位后启用诊断，可继续使用 JointBench v2.1.0。

v2.1.0  2026-11-19  功能
新增 V1 原生 ENCOS 位置给定与累计角度遥测，使用 E0 01 查询轴角度。位置命令具有显式速度和相电流限值，依赖新鲜的电机、角度和扭矩反馈。带载时检查前馈覆盖与保护设置，停机流程继续响应 K2、故障和断链。
涉及文件为 include/bench.h、include/devices.h、src/bench.c、src/devices.c、h723/h723.h、h723/h723_runtime.c、tests/bench_tests.c、共享二进制协议、CMakeLists.txt 及三份 README。
主机 CTest 3/3、V1 ARM 交叉编译和 V2 兼容性编译通过。V1 成品已计算 SHA-256，烧录和真实台架的轴角度及带载周期待验。
交付 validation/V1-v2.1.0 目录下的 HEX、ELF、BIN、map 和校验值。需烧录复位才启用新位置功能，配套 JointBench v2.1.0。

v2.0.0  2026-11-19  不兼容与重大功能升级
新增 V1 实时流式控制协议（LIVE_COMMAND 0x24）、在线设备与闭环参数读写及内部 Flash 持久化（GET_PARAMS 0x05 / SET_PARAMS 0x11 / PARAMS 0x86）、一键扭矩调零（ZERO_TORQUE 0x12）。
控制核升级为 200 Hz 11 点分段线性扭矩-电压前馈 + 抗饱和测量微分 PID + 可选斜率平滑；支持动态重配 USART2（DYN-200 波特率/停止位/轮询周期）与 FDCAN1（ENCOS 节点 ID）；解除无 U33 实板的启动授权锁死与人为扭矩/转速硬上限，改为按 protect_mask 可选启用安全联锁；保留 600 ms USB 断链看门狗归零与 K2（PG7）实体停止键随时停机。实测 V1 空跳帽 OUT1 为 0-10 V 量程并设为默认基线。
涉及文件：Source/board/mwb_board_protocol.h、include/bench.h、src/bench.c、h723/h723.h、h723/h723_init.c、h723/h723_runtime.c、h723/h723_recipe.c、CMakeLists.txt 及三份 README。
验证：主机 CTest 3/3 与 V1 ARM 交叉编译通过；实板 ST-Link 烧录、校验、COM12 握手、OUT1 0-10 V（0/250/500/1000/2000 mV）指令与 MCP3204 回采 1:1 核验、900 ms 断链保护与 CLEAR_FAULT 恢复、USB1 参数写入内部 Flash 并读回校验通过。外设带载待现场接线测试。
交付：validation/V1-v2.0.0/ 下的 HEX、ELF、BIN、map，配套 JointBench v2.0.0。

v1.2.0  2026-11-19  功能
新增适用未贴装 U33 的 V1 内部 Flash 本机档案。保留原台架校准、限值和启动许可校验，档案绑定 MCU UID，支持主体与提交字分开写入和读回核对。异常档案保持未授权。
涉及文件：h723 的 Flash 读取、初始化、链接脚本，board_profile、固件测试、SWD 档案生成工具和说明、共享协议文档。
验证：V1/V2 交叉构建、CTest 3/3、档案工具 5/5、原版 JointBench USB1 协议模拟联调通过，覆盖自定义波形、八类故障归零、未授权拦截及原配方保留。实板备份、只写第 0 扇区、整片回读、COM12 握手和原配方读回通过。实际台架参数、授权和带载待验。
交付：V1 v1.2.0 HEX、ELF、BIN、map 和校验值。需烧录并复位，配合 JointBench v1.1.0。写入实际台架档案另需已核验的参数。

v1.1.1  2026-11-18  修复
四键实板候选按原理图将 K1（PG8）设为启动、K2（PG7）设为正常停止，均为低电平有效。K3（PG6）保留，RST 保持硬件复位。
涉及文件：CMakeLists.txt、bench.c、固件主机测试、构建说明与共享协议说明。
验证：V1 映射候选与 V2 UART 交叉构建、主机 CTest 3/3 通过。复核最终 ELF 的 GPIOG 端口、两路掩码和低电平判断。实物按键、EEPROM 档案、掉电存取和带载待验。
交付：V1 四键候选 HEX、ELF、BIN、map 和校验值。更新实板需烧录并复位，沿用 JointBench v1.1.0。

v1.1.0  2026-11-18  功能
新增 USB1 板内配方保存与读回、实体启动和停止输入、板端离线耐久轮次与 30 秒零输出停留。在线运行保留 USB 断接和心跳保护。
涉及文件：CMakeLists.txt、h723 板级及链接脚本、bench.c、recipe_journal.c、固件主机测试、共享协议及构建说明。
验证：V1 USB1 和 V2 UART 交叉构建、主机 CTest 3/3、C/C# 配方联调及旧客户端两种在线工况回归通过。主机覆盖 41 秒离线曲线、两轮耐久、停止优先、坏槽回退和存储写满。实板按键、档案、掉电与带载待验。
交付：配套 JointBench v1.1.0，V1 候选发布含 HEX、ELF、BIN、map 和校验值。首次换用需烧录并复位，经 USB1 修改配方无需重复烧录。

v1.0.1  2026-11-18  修复
修正现场 V1 实板的电脑连接。USB1 原生 CDC 承载原联合台架协议，支持通用 COM 与 921600/8N1 线路编码。连接重置时废止旧计划，保留板端心跳保护。
涉及文件：CMakeLists.txt、h723 的 USB 与调度实现、bench.c、固件测试及构建说明。
验证：V1 USB1 及 V2 UART 交叉构建通过，固件主机测试 2/2。USB 适配层模拟和生产 C/C# 分片管道验证通过，覆盖 41 秒连续曲线、耐久保持和断接清理。实板烧录、复位回读、COM12 枚举及 USB1 只读握手通过。输出测量和带载待验。
交付：V1 v1.0.1 HEX、ELF、BIN、map 与校验值。换用修复需烧录并复位，上位机沿用 JointBench v1.0.0。

v1.0.0  2026-11-18  首版
新增 V1 板级移植、一次运行内的连续扭矩曲线、遥测和故障保护。电脑通道使用 USART1。
涉及文件：Firmware_H723 的 V1 板级、控制核心、测试、构建脚本及配套协议。
验证：固件离线和 C/C# 联调通过。当前板完成内部 Flash 备份、烧录、复位回读及 SWD 启动检查。
交付：V1 v1.0.0 候选镜像及校验值，配套 JointBench v1.0.0 首版。

文档变更

2026-11-18，V1 实板已更新为 v1.1.1。双份 512 KiB 备份、复位整片回读、USB1 握手和 41 秒配方断电读回通过。EEPROM 0x50 两次无应答，K1/K2 已核验空闲电平，动态按压待验。证据位于 Review/V1Programming/2026-11-18-v1.1.1/单板验收.md。

2026-11-18，操作者确认当前 V1 实板 U33 未贴装。以 JointBench v1.1.0 和固件 v1.1.1 复验正式窗体对 COM12 的连接、读回编辑和预览、断开，另复验模拟工况和 CSV、PNG 导出。板端实机启动保持未授权。记录见 Review/V1Programming/2026-11-18-v1.1.1/单板验收.md。
