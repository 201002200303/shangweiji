import React from 'react';

import {RuleReference} from './RuleReference';
const notes={
  plans:['方案管理','顶栏切换当前方案。新建装夹后可跳过校准，保存空白方案。覆盖和删除的方案可从历史版本恢复。'],
  trial:['试验台','检查电机模式和制动模式。自动定载先跟踪扭矩，再保持寻得的电压。动态制动会持续根据扭矩反馈调整电压。'],
  calibration:['校准与验证','先核对传感器倍率、方向和零点。扫点建立制动曲线，稳态验证使用板卡 RAM 运行表。扫描、验证和双向辨识分别记忆高级参数。'],
  device:['板卡参数','相电流反馈来自电机驱动器。相电流上限约束请求值，扫描按反馈相电流辨识。母线电流是电源侧读数。'],
  products:['产品资料','原厂额定扭矩取 0 rpm 堵转值。转动额定值按手册转速单列。A/B/C 安装款共用性能表，质量与尺寸按各款登记。带入装夹前请核对铭牌。受控规格按独立编号登记。新修订请使用新编号，旧方案仍能引用旧产品。型号实测值仅描述动力端，外接箱由软件按位置折算。'],
  experiments:['试验库','导入建议前先核对装夹。选择台架只修改本机选择。已导入的参数仍保留在原试验草稿。背隙、恒速扫点和热平衡的已完成试验可按同一方案、工况和设备类型准备复测。准备只填入参数和刷新板卡，样品号需重填。']
};
export function HelpPanel({topic,close}:{topic:keyof typeof notes;close:()=>void}){
  const [heading,body]=notes[topic];
  return <aside className="work-panel space-y-4" aria-label="帮助" role="dialog">
    <header className="flex items-center justify-between"><strong className="text-sm">{heading} · 帮助</strong><button className="studio-btn px-2" onClick={close}>关闭</button></header>
    <p>{body}</p><RuleReference/>
    <details><summary>中止条件和采样窗口</summary>
      <p>滑移转速、滑移角度、过矩和电流早停比例留空或填 0 即关闭。比例按相电流上限的倍数填写，例如 0.8 表示 80%。扫点达到比例时结束该方向采样。滑移按实测速度和累计角位移判断，转动工况也会触发。</p>
      <p>判稳、采样和超时留空使用各自默认值。稳态验证取绝对容差与目标扭矩乘相对容差中的较大值，判稳后独立采样，按平均绝对误差判定。两个容差都填 0 可关闭误差判据，超时填 0 不计时。</p>
      <p>双向辨识依次扫过正反向各三档电流。每档斜坡结束后等待判稳，再取新样本。采样时间填 0 时按样本数取点。t50 包含给定斜坡，整链刚度包含工装柔度。</p>
    </details>
    <details><summary>堵转控制路径</summary>
      <p>自动模式根据有效 Kt、抱闸电压、限流与扭矩分辨率选路。电流主导以 Kt 和摩擦电流计算前馈，再按扭矩反馈修正。灵敏度只影响电流主导，电流斜率留空自动选择，手填须为正。运行前核对正电流对应正扭矩。</p>
      <p>正弦位置级联在预抱闸后双向寻峰，按保持确认时间采集峰值，再跟踪正弦扭矩。仅改周期可复用寻峰结果。</p>
    </details>
    <details><summary>自动定压和 OUT1 回采</summary>
      <p>自动定压先恒速寻压，扭矩按绝对与相对容差的较大值判稳，锁定均值窗口内的电压。固定电压可勾选等待回采，判稳前不播波。回采超时留空按板卡斜率和判稳时间计算，填 0 关闭独立超时。</p>
    </details>
    <details><summary>手动调试和板卡保护</summary>
      <p>点动心跳超时为 450 ms。速度和位置限流分别最高 6553.5 A 和 409.5 A，按 0.1 A 向下量化。直接电流输入范围为 −327.684 至 +327.674 A，分辨率 0.01 A。实际输出仍受板卡读回限制。</p>
      <p>板卡保护、试验中止条件和驱动器保护独立生效。PID 表是按配置和曲线推算的结果，定压期间不执行扭矩闭环。</p>
    </details>
    <details><summary>外接 Agent</summary>
      <p>授权上限仅作用于本次连接。留空或 0 不增加会话限制，板卡保护仍然有效。断开、急停、撤销或到期后授权失效。可用 CLI 的 capabilities 查看板卡和授权状态，MCP 客户端使用 stdio 和脚本绝对路径。</p>
    </details>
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
