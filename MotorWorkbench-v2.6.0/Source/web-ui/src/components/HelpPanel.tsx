import React from 'react';

const notes={
  trial:['自由编排','检查电机模式和制动模式。自动定载先跟踪扭矩，再保持寻得的电压。动态制动会持续根据扭矩反馈调整电压。'],
  calibration:['台架标定','先核对传感器倍率、方向和空载零点。扫点同时生成制动曲线和电流系数。自检使用板卡运行曲线。刷新读值保留保存来源。自检持续 2.5 s，跳过前 1 s，要求至少 10 帧独立样本，平均绝对误差不超过 0.05 N·m 或目标的 4% 中较大值。'],
  device:['板卡参数','相电流反馈来自电机驱动器。相电流上限约束请求值，扫描按反馈相电流辨识。母线电流是电源侧读数。'],
  products:['产品资料','原厂额定扭矩取 0 rpm 堵转值。转动额定值按手册转速单列。A/B/C 安装款共用性能表，质量与尺寸按各款登记。带入装夹前请核对铭牌。受控规格按独立编号登记。新修订请使用新编号，旧方案仍能引用旧产品。型号实测值仅描述动力端，外接箱由软件按位置折算。'],
  experiments:['试验库','导入建议前先核对装夹。选择台架只修改本机选择。已导入的参数仍保留在原试验草稿。背隙、恒速扫点和热平衡的已完成试验可按同一方案、工况和设备类型准备复测。准备只填入参数和刷新板卡，样品号需重填。']
};
export function HelpPanel({topic,close}:{topic:keyof typeof notes;close:()=>void}){
  const [heading,body]=notes[topic];
  return <aside className="work-panel space-y-4" aria-label="帮助" role="dialog">
    <header className="flex items-center justify-between"><strong className="text-sm">{heading} · 帮助</strong><button className="studio-btn px-2" onClick={close}>关闭</button></header>
    <p>{body}</p>
    <h3 className="font-semibold">哪个值在起作用？</h3>
    <dl className="grid grid-cols-[auto_1fr] gap-3">
      <dt>本机</dt><dd>存方案、标定证据和偏好。选中方案不会下发。</dd>
      <dt>RAM</dt><dd>板卡通电时正在使用的值。顶栏可对照、临时应用和撤销最近一次应用。</dd>
      <dt>Flash</dt><dd>断电保留的整套参数。设备页单独保存，包括零偏和保护值。当前协议只能读 RAM，重启后需复核。</dd>
    </dl>
    <details><summary className="cursor-pointer font-semibold">标定和前馈怎样换算</summary>
      <p className="mt-2">稳速各方向分别拟合 I = I₀ + T / K。优先采用当前装夹的实测 K。没有时，用模组输出系数乘到传感器轴的倍率。电流前馈 F = 1 / K。制动器另用扭矩与电压表。</p></details>
    <details><summary className="cursor-pointer font-semibold">记忆与恢复</summary>
      <p className="mt-2">记忆最近工作区、端口和各方案的扫描输入。恢复只填界面。活动、调零、连接、授权和自检不会自动恢复。覆盖或删除方案后，可在台架管理中把旧版恢复成新方案。</p></details>
  </aside>
}
