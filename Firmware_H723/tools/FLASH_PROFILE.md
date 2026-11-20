# V1 本机 Flash 档案生成与复核

适用于包含 V1 Flash 档案读取逻辑的程序。工具离线读取 JSON 和备份，生成 Intel HEX、审核文件及可选的上位机 XML。底层 Flash 编程由现场按已批准的作业安排执行。

## 输入材料

- 同一块板完整的 512 KiB Flash 预写备份，从 `0x08000000` 起。取当前状态的备份，并在评审清单记录 SHA-256。
- 同一块 MCU 的三个 32 位 UID 十六进制字，按 `0x1FF1E800`、`0x1FF1E804`、`0x1FF1E808` 的顺序填写。每字八位，可带 `0x` 前缀。使用 SWD 核对到的 MCU UID。
- 经评审的板端硬件和保护参数。所有整数均需显式填写。应有实物依据的资料包括 DYN-200 站号、格式、方向和零偏，ENCOS 节点、回包类型及类型 1 半量程，实测 OUT1 档位、上限和变化率，台架扭矩、转速、电流、温度、母线限值及 PID 增益。

从 [reviewed-profile.template.json](reviewed-profile.template.json) 另存实际 UTF-8 JSON 清单。把 `null` 填成实测、签核值。顶层字段包括整数 `schema`（当前为 1）、三个字符串组成的 `board_uid`、备份的 64 位十六进制 `dump_sha256`、文本 `review_id` 和 `reviewed_by`、含全部 25 个整数的 `hardware_profile`，以及可选的 `pc_profile`。

板端 `hardware_profile` 字段及单位见 [原 EEPROM 档案说明](../README.md#at24c02c-配置)。

- DYN-200 使用 `dyn_address`、`dyn_decimals`、`dyn_sign`（±1）、`dyn_stop_bits`、`dyn_zero_mnm`。
- ENCOS 使用 `can_id`、`can_reply_type`（1 或 3）、`type1_speed_range_mrad_s`、`type1_phase_range_ma`。
- OUT1 使用 `dac_range_mv`（5000 或 10000）、`dac_limit_mv`、`dac_slew_mv_s`。
- 扭矩和机械限制使用 `sensor_range_mnm`、`coupled_max_mnm`、`trip_mnm`、`motor_max_mrpm`、`motor_limit_ma`。
- 温度和母线使用 `motor_trip_cc`、`ntc_trip_cc`、`bus_min_v`、`bus_max_v`、`bus_limit_ma`。
- PID 增益使用 `kp_x10`、`ki_x10`、`kd_x10`。

配套生成 JointBench XML 时，填齐 `pc_profile` 中的审核编号 `approval` 和全部整数属性。字段含义见 [JointBench 开发交接](../../JointBench/README_1_开发.txt) 的审核档案说明。其传感器量程须等于板端量程，其转速、电流、工作扭矩及跳闸限值须在板端评审范围内。XML 仅供上位机使用。无需配套 XML 时，删除整个 `pc_profile` 项。

## 生成与验收

未授权候选使用以下命令。输出目录必须尚不存在，父目录应已存在。

```powershell
python tools/provision_flash_profile.py build reviewed-profile.json prewrite-512KiB.bin profile-candidate
python tools/provision_flash_profile.py verify reviewed-profile.json prewrite-512KiB.bin profile-candidate
```

现场满足正式授权条件后，使用 `build` 的 `--arm --operator <操作者> --board-uid <UID字0> <UID字1> <UID字2>`。显式核对的三个字必须与审核清单一致。为已签核的授权候选选择一个新的输出目录。

输出 `profile-body.hex` 仅含目标槽的 96 字节主体，`profile-commit.hex` 仅含随后的 32 字节提交字。工具将 `0x08038000–0x0803FFFF` 内最后一个存在非 `FF` 字节的 128 字节槽视为已用，从下一槽追加。遇到坏槽或未完成的槽也跳过，达到末槽即停止。审核清单 `profile-audit.json` 记录 UID、输入及成品 SHA-256、目标地址、序号、授权位和内外 CRC。

现场应核对当前完整预写备份及物理目标 UID。按受控 SWD 作业逐 Flash word 追加主体后，获取一份完整读回，再运行以下命令。校验覆盖目标槽和槽外所有 512 KiB 数据，主体阶段还要求提交区仍为空。

```powershell
python tools/provision_flash_profile.py verify reviewed-profile.json prewrite-512KiB.bin profile-candidate --readback after-body-512KiB.bin --phase body
```

主体读回一致后才进入独立提交步骤。提交后再读取完整 Flash 并校验。

```powershell
python tools/provision_flash_profile.py verify reviewed-profile.json prewrite-512KiB.bin profile-candidate --readback after-commit-512KiB.bin --phase committed
```

该范围可能与历史保留内容同属一扇区。现场作业必须使用无擦除的精确 Flash word 追加，并保留程序、配方和历史数据。读出的全 `FF` 候选槽仍受实际 Flash/ECC 状态约束。任何写入、地址、身份或读回异常均应先停下复核。

## 离线测试

```powershell
python tools/test_provision_flash_profile.py -v
```

测试使用虚构 UID 和参数，检查结构、范围、未授权默认、显式授权复核、损坏检出及两个完整读回阶段。
