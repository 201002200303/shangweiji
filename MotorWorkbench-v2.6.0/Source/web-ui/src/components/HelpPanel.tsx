import React from 'react';

import {RuleReference} from './RuleReference';
const notes={
  plans:['方案管理','顶栏切换当前方案。新建装夹后可跳过校准，保存空白方案。覆盖和删除的方案可从历史版本恢复。'],
  trial:['试验台','检查电机模式和制动模式。自动定载先跟踪扭矩，再保持寻得的电压。动态制动会持续根据扭矩反馈调整电压。'],
  calibration:['校准与验证','先核对传感器倍率、方向和零点。验证使用板卡运行表。扭矩误差不超过 max(0.05 N·m, 目标的 4%) 且速度偏差不超过 10%，连续 0.5 s 后另取 1 s 新样本，至少 10 点。超时、断流与超差分别显示。新样本平均绝对误差按同一容差判断。'],
  device:['板卡参数','相电流反馈来自电机驱动器。相电流上限约束请求值，扫描按反馈相电流辨识。母线电流是电源侧读数。'],
  products:['产品资料','原厂额定扭矩取 0 rpm 堵转值。转动额定值按手册转速单列。A/B/C 安装款共用性能表，质量与尺寸按各款登记。带入装夹前请核对铭牌。受控规格按独立编号登记。新修订请使用新编号，旧方案仍能引用旧产品。型号实测值仅描述动力端，外接箱由软件按位置折算。'],
  experiments:['试验库','导入建议前先核对装夹。选择台架只修改本机选择。已导入的参数仍保留在原试验草稿。背隙、恒速扫点和热平衡的已完成试验可按同一方案、工况和设备类型准备复测。准备只填入参数和刷新板卡，样品号需重填。']
};
export function HelpPanel({topic,close}:{topic:keyof typeof notes;close:()=>void}){
  const [heading,body]=notes[topic];
  return <aside className="work-panel space-y-4" aria-label="帮助" role="dialog">
    <header className="flex items-center justify-between"><strong className="text-sm">{heading} · 帮助</strong><button className="studio-btn px-2" onClick={close}>关闭</button></header>
    <p>{body}</p><RuleReference/>
    <details><summary>电流堵转与轴端辨识</summary><p>抱闸指令到位且回采新鲜、偏差在板卡设置内保持 0.3 s，等待上限为 2 s 加 OUT1 满幅斜率时间。采样检查电机和扭矩年龄、停止阈值和抱闸状态。电流堵转按新扭矩帧更新，I = T / Kt + 0.35 e / Kt + ∫ 1.5 e / Kt dt，e = 目标 − 有符号实测。按所填斜率与限流抗积分饱和。先确认电流与扭矩同向。正反向辨识的 t50 含斜坡、传感器与通信延迟，整链角度与空程仅供诊断。</p></details>
    <h3 className="font-semibold">哪个值在起作用？</h3>
    <dl className="grid grid-cols-[auto_1fr] gap-3">
      <dt>本机</dt><dd>存方案、标定证据和偏好。选中方案不会下发。</dd>
      <dt>RAM</dt><dd>板卡通电时正在使用的值。顶栏可对照、临时应用和撤销最近一次应用。</dd>
      <dt>Flash</dt><dd>断电保留的整套参数。设备页单独保存，包括零偏和保护值。当前协议只能读 RAM，重启后需复核。</dd>
    </dl>
    <details><summary>给定、下发和反馈</summary><p>位置正弦所需峰速 = 2π × 幅值 × 频率 ÷ 6。位置帧填写期望速度，实轴可能超出。速度为 0 时随包固件改发零电流。对照图的下发指主机成功写入的 H723 数据，不保证 CAN 已执行。零速、制动量化与定压阶段须分别看待。</p></details>
    <details><summary>运行保护与 PID</summary><p>保护开关以读回为准。调度超期亦可能显示为电源故障。前馈局部斜率 S 有效时，固件以 0.45S、3.20S、0.08S 替代非零增益，卸载误差低于 −0.04 时 P、I 乘 1.35。转速低于 1.5 rpm 且误差非负时，流式非普通堵转工况可能暂停正向修正。设备页给出条件推算。</p></details>
    <details><summary className="cursor-pointer font-semibold">标定和前馈怎样换算</summary>
      <p className="mt-2">稳速各方向分别拟合 I = I₀ + T / K。优先采用当前装夹的实测 K。没有时，用模组输出系数乘到传感器轴的倍率。电流前馈 F = 1 / K。制动器另用扭矩与电压表。</p></details>
    <details><summary className="cursor-pointer font-semibold">记忆与恢复</summary>
      <p className="mt-2">启动进入试验台，恢复上次选择的方案、编排草稿、端口和扫描输入。恢复只填界面。活动、调零、连接、授权和自检不会自动恢复。覆盖或删除方案后，可在方案管理中把旧版恢复成新方案。</p></details>
  </aside>
}
