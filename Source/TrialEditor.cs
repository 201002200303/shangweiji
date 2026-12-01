using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace MotorWorkbench
{
    internal static class TrialUi
    {
        public static AntdUI.Select Choice(params string[] values) {
            var c=new AntdUI.Select{Dock=DockStyle.Fill,List=true,WheelModifyEnabled=false,Margin=new Padding(0,2,0,2)};
            foreach(var v in values)c.Items.Add(v);c.SelectedIndex=0;return c;
        }
        public static AntdUI.InputNumber Number(decimal min,decimal max,int digits=3) {
            return new AntdUI.InputNumber{Minimum=min,Maximum=max,DecimalPlaces=digits,Increment=.1m,WheelModifyEnabled=false,Dock=DockStyle.Fill,Margin=new Padding(0,2,0,2)};
        }
        public static AntdUI.Label Label(string text,int size=10) {
            return new AntdUI.Label{Text=text,Font=new Font("Microsoft YaHei UI",size),ForeColor=UiKit.Ink,Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft};
        }
        public static TableLayoutPanel Form() {
            var t=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=2,Padding=new Padding(12)};
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,104));t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));return t;
        }
        public static int Row(TableLayoutPanel t,string label,Control c) {
            int row=t.RowCount++;t.RowStyles.Add(new RowStyle(SizeType.Absolute,46));t.Controls.Add(Label(label),0,row);t.Controls.Add(c,1,row);return row;
        }
        public static void VisibleRow(TableLayoutPanel t,int row,bool visible) {
            t.RowStyles[row].Height=visible?46:0;foreach(Control c in t.Controls)if(t.GetRow(c)==row)c.Visible=visible;
        }
        public static Control Pair(Control left,Control right) {
            var t=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,Margin=Padding.Empty};t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,65));t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,35));t.Controls.Add(left);t.Controls.Add(right);return t;
        }
        public static double Factor(int i) {return new[]{.001,1.0,60,3600}[Math.Max(0,i)];}
        public static string[] Units={"毫秒","秒","分钟","小时"};
    }

    internal sealed class TrialSegmentEditor : Panel
    {
        // 表单下拉显示名称独立于配方 XML 中保存的 MotionCurve 值（"平滑正弦" / "线性斜坡" / "直接给定"）。
        static readonly string[] PositionCurves = { "平滑正弦", "线性斜坡", "直接给定" };
        const int DirectTrajectory = 2, CustomTrajectory = 3;
        internal readonly AntdUI.Input name = new AntdUI.Input { Dock = DockStyle.Fill };
        internal readonly AntdUI.Select mode = TrialUi.Choice("电机纯力矩", "电机纯电流", "位置轨迹", "转速 + 制动扭矩", "Rest 零输出");
        internal readonly AntdUI.Select shape = TrialUi.Choice("恒值", "线性斜坡", "正弦弧", "正弦", "三角", "脉冲");
        internal readonly AntdUI.InputNumber first = TrialUi.Number(-1000000000, 1000000000), second = TrialUi.Number(-1000000000, 1000000000);
        internal readonly AntdUI.InputNumber duration = TrialUi.Number(.005m, 1000000000, 6), period = TrialUi.Number(.005m, 1000000000, 6),
            cycles = TrialUi.Number(.000001m, 1000000000, 6), phase = TrialUi.Number(-360000, 360000), duty = TrialUi.Number(.001m, 99.999m);
        internal readonly AntdUI.Select timeUnit = TrialUi.Choice(TrialUi.Units), periodUnit = TrialUi.Choice(TrialUi.Units),
            timing = TrialUi.Choice("按时长", "按周期数"), arc = TrialUi.Choice("终点平缓（缓出）", "起点平缓（缓入）"), points = TrialUi.Choice("线性插值", "阶梯保持");
        internal readonly AntdUI.Checkbox join = new AntdUI.Checkbox { Text = "起点接续上一段", Dock = DockStyle.Fill };
        internal readonly AntdUI.InputNumber current = TrialUi.Number(.1m, 409.5m, 1);
        internal readonly AntdUI.Select positionMode = TrialUi.Choice("伺服位置", "力位混控 (MIT)");
        internal readonly AntdUI.InputNumber mixedKp = TrialUi.Number(0, 65535), mixedKd = TrialUi.Number(0, 65535),
            mixedTorque = TrialUi.Number(-3276.8m, 3276.7m);
        internal readonly AntdUI.Select trajectory = TrialUi.Choice("正弦往返", "线性往返", "直接给定往返", "单段波形");
        internal readonly AntdUI.Select positionAction = TrialUi.Choice("到位后换向", "到时换向");
        internal readonly AntdUI.Checkbox noCurrent = new AntdUI.Checkbox { Text = "自定义本段电机上限（替代档案默认）", Dock = DockStyle.Fill };
        internal readonly AntdUI.InputNumber motorCurrent = TrialUi.Number(0, 409.5m, 1);
        internal readonly AntdUI.Select speedAction = TrialUi.Choice("按时间运行", "到速后保持");
        internal readonly AntdUI.Checkbox advanced = new AntdUI.Checkbox { Text = "显示高级参数", Dock = DockStyle.Fill };
        internal readonly AntdUI.InputNumber firstLeg = TrialUi.Number(.1m, 100000000, 6), secondLeg = TrialUi.Number(.1m, 100000000, 6);
        readonly AntdUI.InputNumber timeout = TrialUi.Number(.1m, 100000000, 2);
        internal readonly AntdUI.InputNumber holdSpeed = TrialUi.Number(-1000000000, 1000000000), holdSeconds = TrialUi.Number(.005m, 1000000000, 6);
        internal readonly AntdUI.InputNumber angleCycles = TrialUi.Number(1, 1000000000, 0);

        readonly TableLayoutPanel form = TrialUi.Form();
        readonly AntdUI.Label hint = TrialUi.Label("");
        internal bool H723;
        readonly AntdUI.InputNumber brake = TrialUi.Number(0, 2147483, 3), speedLimit = TrialUi.Number(.001m, 2147483, 3);
        readonly int rBrake, rLimit;
        bool IsRest { get { return mode.SelectedIndex == 4; } }
        ControlMode SelectedMode { get { return IsRest ? ControlMode.Current : (ControlMode)mode.SelectedIndex; } }
        readonly int rFirst, rSecond, rPeriod, rCycles, rPhase, rDuty, rArc, rPoints, rJoin, rCurrent, rTiming, rShape, rDuration,
            rPositionAction, rSpeedAction, rTimeout, rFirstLeg, rTrajectory, rMotorCurrent, rAngleCycles,
            rPositionMode, rMixedKp, rMixedKd, rMixedTorque, rNoCurrent, rAdvanced, rCurveTools, rSecondLeg, rHoldSpeed, rHoldSeconds;
        readonly WorkbenchButton editPointsButton;
        bool loading, wasPositionPair;
        double oldTime = 1, oldPeriod = 1;
        Segment original;
        decimal customFirst, customSecond, pairFirst, pairSecond;
        public event Action<Segment, string> DraftChanged;
        public event Action EditPointsRequested;
        public bool Dirty { get; private set; }

        public TrialSegmentEditor()
        {
            Dock = DockStyle.Fill; AutoScroll = true; BackColor = Color.White; Controls.Add(form);
            name.Name = "edStepName"; mode.Name = "edControlMode"; brake.Name = "edBrakeNm";
            first.Name = "edFirstVal"; second.Name = "edSecondVal"; duration.Name = "edDuration";
            TrialUi.Row(form, "名称", name); TrialUi.Row(form, "控制量", mode);
            rPositionMode = TrialUi.Row(form, "位置模式", positionMode);
            rBrake = TrialUi.Row(form, "制动扭矩 N·m", brake);
            rLimit = TrialUi.Row(form, "速度上限 rpm", speedLimit);
            rTrajectory = TrialUi.Row(form, "执行方式", trajectory);
            rPositionAction = TrialUi.Row(form, "换向方式", positionAction);
            rSpeedAction = TrialUi.Row(form, "转速方式", speedAction);
            rNoCurrent = TrialUi.Row(form, "限流方式", noCurrent);
            rCurrent = TrialUi.Row(form, "伺服电流阈值 A", current);
            rMotorCurrent = TrialUi.Row(form, "本段上限 A", motorCurrent);
            rMixedKp = TrialUi.Row(form, "刚度 KP", mixedKp);
            rMixedKd = TrialUi.Row(form, "阻尼 KD", mixedKd);
            rMixedTorque = TrialUi.Row(form, "前馈扭矩 N·m", mixedTorque);
            rShape = TrialUi.Row(form, "波形形状", shape);
            rFirst = TrialUi.Row(form, "起点 / 给定", first); rSecond = TrialUi.Row(form, "终点", second);
            rJoin = TrialUi.Row(form, "衔接", join); rArc = TrialUi.Row(form, "弧线方向", arc);
            rPeriod = TrialUi.Row(form, "完整周期", TrialUi.Pair(period, periodUnit));
            rDuty = TrialUi.Row(form, "高电平 %", duty);
            rTiming = TrialUi.Row(form, "时长依据", timing);
            rDuration = TrialUi.Row(form, "总时长", TrialUi.Pair(duration, timeUnit));
            rCycles = TrialUi.Row(form, "波形周期数", cycles);
            rFirstLeg = TrialUi.Row(form, "首段时长 s", firstLeg);
            rSecondLeg = TrialUi.Row(form, "次段时长 s", secondLeg);
            rHoldSpeed = TrialUi.Row(form, "目标转速 rpm", holdSpeed);
            rHoldSeconds = TrialUi.Row(form, "保持时长 s", holdSeconds);
            rTimeout = TrialUi.Row(form, "超时 s", timeout);
            rPoints = TrialUi.Row(form, "点间连接", points);

            var curveTools = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            editPointsButton = UiKit.Button("编辑控制点", () => { if (EditPointsRequested != null) EditPointsRequested(); });
            curveTools.Controls.Add(editPointsButton);
            curveTools.Controls.Add(TrialUi.Label("（转为离散点表编辑）", 9));
            rCurveTools = form.RowCount++; form.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            form.Controls.Add(curveTools, 0, rCurveTools); form.SetColumnSpan(curveTools, 2);

            rAdvanced = TrialUi.Row(form, "更多", advanced);
            rPhase = TrialUi.Row(form, "起始相位 °", phase);
            angleCycles.Increment = 1;
            rAngleCycles = TrialUi.Row(form, "往返轮数", angleCycles);
            angleCycles.ValueChanged += delegate { Changed(); };
            advanced.CheckedChanged += delegate { if (!loading && original != null) RefreshDraft(); };

            int row = form.RowCount++; form.RowStyles.Add(new RowStyle(SizeType.Absolute, 220));
            form.Controls.Add(hint, 0, row); form.SetColumnSpan(hint, 2); hint.TextAlign = ContentAlignment.TopLeft;

            foreach (var n in new[] { first, second, duration, period, cycles, phase, duty, current, motorCurrent, firstLeg, secondLeg, holdSpeed, holdSeconds, timeout, mixedKp, mixedKd, mixedTorque, brake, speedLimit })
                n.ValueChanged += delegate { Changed(); };
            foreach (var c in new[] { timing, arc, points, positionMode }) c.SelectedIndexChanged += delegate { Changed(); };
            positionAction.SelectedIndexChanged += delegate { Changed(); };
            noCurrent.CheckedChanged += delegate { Changed(); };
            trajectory.SelectedIndexChanged += OnTrajectoryChanged;
            shape.SelectedIndexChanged += delegate { Changed(); };
            speedAction.SelectedIndexChanged += delegate { Changed(); };
            name.TextChanged += delegate { Changed(); };
            join.CheckedChanged += delegate { Changed(); };
            mode.SelectedIndexChanged += OnModeChanged;
            timeUnit.SelectedIndexChanged += delegate { if (loading) return; loading = true; double f = TrialUi.Factor(timeUnit.SelectedIndex); duration.Value = duration.Value * (decimal)(oldTime / f); oldTime = f; loading = false; Changed(); };
            periodUnit.SelectedIndexChanged += delegate { if (loading) return; loading = true; double f = TrialUi.Factor(periodUnit.SelectedIndex); period.Value = period.Value * (decimal)(oldPeriod / f); oldPeriod = f; loading = false; Changed(); };
        }

        void OnTrajectoryChanged(object sender, EventArgs e)
        {
            if (loading) return;
            loading = true;
            bool pair = IsPositionPairSelected;
            if (pair != wasPositionPair)
            {
                if (pair)
                {
                    customFirst = first.Value; customSecond = second.Value;
                    first.Value = pairFirst; second.Value = pairSecond;
                }
                else
                {
                    pairFirst = first.Value; pairSecond = second.Value;
                    first.Value = customFirst; second.Value = customSecond;
                }
            }
            wasPositionPair = pair;
            loading = false;
            Changed();
        }

        void OnModeChanged(object sender, EventArgs e)
        {
            if (loading) return;
            loading = true;
            bool isCsv = !IsRest && original != null && original.Shape == "CSV";
            var selectedMode = SelectedMode;
            brake.Value = 0;
            ResetSharedFields(isCsv);
            if (isCsv)
            {
                trajectory.SelectedIndex = CustomTrajectory;
                wasPositionPair = false;
            }
            else if (selectedMode == ControlMode.Position)
            {
                trajectory.SelectedIndex = H723 ? 0 : DirectTrajectory;
                wasPositionPair = true;
                first.Value = pairFirst;
                second.Value = pairSecond;
                shape.SelectedValue = "正弦";
            }
            else if (selectedMode == ControlMode.Velocity)
            {
                trajectory.SelectedIndex = CustomTrajectory;
                wasPositionPair = false;
                shape.SelectedValue = "正弦";
                first.Value = 10;
                second.Value = -10;
            }
            else
            {
                trajectory.SelectedIndex = CustomTrajectory;
                wasPositionPair = false;
                shape.SelectedValue = "恒值";
                first.Value = 0;
                second.Value = 0;
            }
            loading = false;
            Changed();
        }

        void ResetSharedFields(bool keepCsv)
        {
            if (!keepCsv && shape.Items.Count == 7) shape.Items.RemoveAt(6);
            if (IsRest) shape.SelectedValue="恒值";
            join.Checked = false;
            noCurrent.Checked = false;
            motorCurrent.Value = 0;
            current.Value = (decimal)SettingsStore.Current.ServoCurrent;
            positionMode.SelectedIndex = 0;
            positionAction.SelectedIndex = 0;
            speedAction.SelectedIndex = 0;
            advanced.Checked = false;
            angleCycles.Value = 1;
            timeout.Value = 30;
            if (!keepCsv)
            {
                timing.SelectedIndex = 0;
                timeUnit.SelectedValue = "秒";
                periodUnit.SelectedValue = "秒";
                oldTime = 1;
                oldPeriod = 1;
                duration.Value = 2;
                period.Value = 2;
                cycles.Value = 1;
                phase.Value = 0;
                duty.Value = 50;
                arc.SelectedIndex = 0;
                points.SelectedIndex = 0;
            }
            ResetAlternateInputs();
        }

        public void LoadWave(Segment s)
        {
            loading = true;
            angleCycles.Value = s.PositionCycles;
            original = s.Copy();
            name.Text = s.Name;
            mode.SelectedIndex = s.Rest ? 4 : (int)s.Mode;
            brake.Value = (decimal)s.BrakeTargetNm;
            speedLimit.Value = (decimal)s.SpeedLimitRpm;
            if (shape.Items.Count == 7 && s.Shape != "CSV") shape.Items.RemoveAt(6);
            if (shape.Items.Count == 6 && s.Shape == "CSV") shape.Items.Add("CSV");
            shape.SelectedValue = s.Shape;
            timeUnit.SelectedValue = s.DurationUnit;
            periodUnit.SelectedValue = s.PeriodUnit;
            oldTime = TrialUi.Factor(timeUnit.SelectedIndex);
            oldPeriod = TrialUi.Factor(periodUnit.SelectedIndex);
            wasPositionPair = s.IsPositionPair;
            int curveIndex = Array.IndexOf(PositionCurves, s.MotionCurve);
            trajectory.SelectedIndex = s.IsPositionPair ? (curveIndex >= 0 ? curveIndex : DirectTrajectory) : CustomTrajectory;
            positionAction.SelectedIndex = s.Action == StepAction.PositionTimed ? 1 : 0;
            positionMode.SelectedIndex = s.MixedPosition ? 1 : 0;
            mixedKp.Value = (decimal)s.MixedKp; mixedKd.Value = (decimal)s.MixedKd; mixedTorque.Value = (decimal)s.MixedTorque;
            noCurrent.Checked = s.UseMotorCurrentLimit;
            motorCurrent.Value = (decimal)s.MotorCurrentLimit;
            speedAction.SelectedIndex = s.Action == StepAction.SpeedHold ? 1 : 0;
            timeout.Minimum = s.Action == StepAction.SpeedHold ? 0 : .1m;
            timeout.Value = (decimal)s.ArrivalTimeout;
            ResetAlternateInputs();
            if (s.IsPositionPair)
            {
                firstLeg.Value = (decimal)s.FirstLegSeconds;
                secondLeg.Value = s.Action == StepAction.PositionArrival && s.MotionCurve == "直接给定"
                    ? firstLeg.Value : (decimal)Math.Max(.1, s.Duration - s.FirstLegSeconds);
            }
            if (s.Action == StepAction.SpeedHold)
            {
                holdSpeed.Value = (decimal)s.Offset;
                holdSeconds.Value = (decimal)s.Duration;
                shape.SelectedValue = "恒值";
                duration.Value = 2;
                first.Value = 0;
                second.Value = 0;
            }
            else
            {
                duration.Value = (decimal)((s.IsPositionPair ? 2 : s.Duration) / oldTime);
                bool periodic = s.Shape == "正弦" || s.Shape == "三角" || s.Shape == "脉冲";
                first.Value = (decimal)(periodic ? s.Offset + s.Amplitude : s.Offset);
                second.Value = (decimal)(s.IsPositionPair ? s.Amplitude : periodic ? s.Shape == "脉冲" ? s.Offset : s.Offset - s.Amplitude : s.Offset + s.Amplitude);
                if (s.IsPositionPair) shape.SelectedValue = "正弦";
            }
            period.Value = (decimal)((s.Frequency > 0 ? 1 / s.Frequency : 2) / oldPeriod);
            phase.Value = (decimal)s.PhaseDegrees;
            cycles.Value = (decimal)(s.TimingMode == "按周期数" ? s.Cycles : s.CycleFraction);
            duty.Value = (decimal)(s.Duty * 100);
            advanced.Checked = s.PhaseDegrees != 0 || (!s.IsPositionPair && s.Mode == ControlMode.Position && s.PositionCycles > 1);
            timing.SelectedIndex = s.TimingMode == "按周期数" || s.TimingMode == "按周期片段" ? 1 : 0;
            arc.SelectedIndex = s.ArcEaseIn ? 1 : 0;
            points.SelectedIndex = s.StepPoints ? 1 : 0;
            join.Checked = s.JoinPrevious;
            current.Value = (decimal)s.ServoCurrent;
            loading = false; Dirty = false;
            RefreshDraft();
        }

        void Changed() { if (loading || original == null) return; Dirty = true; RefreshDraft(); }

        void ResetAlternateInputs()
        {
            pairFirst = 360; pairSecond = -360;
            customFirst = 360; customSecond = -360;
            firstLeg.Value = secondLeg.Value = 2;
            holdSpeed.Value = 10; holdSeconds.Value = 1;
        }

        bool IsPositionPairSelected
        {
            get
            {
                return mode.SelectedIndex == (int)ControlMode.Position &&
                    trajectory.SelectedIndex >= 0 && trajectory.SelectedIndex < PositionCurves.Length;
            }
        }
        string SelectedPositionCurve { get { return PositionCurves[trajectory.SelectedIndex]; } }
        void LabelRow(int row, string value) { ((AntdUI.Label)form.GetControlFromPosition(0, row)).Text = value; }

        StepAction SelectedAction
        {
            get
            {
                if (IsPositionPairSelected)
                    return positionAction.SelectedIndex == 0 ? StepAction.PositionArrival : StepAction.PositionTimed;
                return mode.SelectedIndex == (int)ControlMode.Velocity && speedAction.SelectedIndex == 1
                    ? StepAction.SpeedHold : StepAction.Wave;
            }
        }

        void RefreshDraft()
        {
            var action = SelectedAction;
            bool pair = action == StepAction.PositionArrival || action == StepAction.PositionTimed;
            bool legacyCsv = action == StepAction.Wave && Convert.ToString(shape.SelectedValue) == "CSV";
            string type = action == StepAction.Wave ? Convert.ToString(shape.SelectedValue) : "恒值";
            bool periodic = type == "正弦" || type == "三角" || type == "脉冲";
            bool ramp = type == "线性斜坡" || type == "正弦弧";
            bool isAngle = mode.SelectedIndex == (int)ControlMode.Position;
            bool isSpeed = mode.SelectedIndex == (int)ControlMode.Velocity;
            bool mixed = isAngle && positionMode.SelectedIndex == 1;
            bool speedHold = action == StepAction.SpeedHold;
            bool usesLegTimes = pair && (action == StepAction.PositionTimed || SelectedPositionCurve != "直接给定");
            bool showAdvancedToggle = periodic || (isAngle && !pair);
            bool showAdvanced = showAdvancedToggle && advanced.Checked;
            bool usesServoCurrent = !mixed && (isAngle || isSpeed);

            LabelRow(rFirst, pair ? (first.Value < 0 ? "首段反转 −°" : "首段正转 +°")
                : (periodic ? "上峰值" : type == "恒值" ? "给定值" : "起点") + " " + QueueProgram.Unit(SelectedMode));
            LabelRow(rSecond, pair ? (second.Value < 0 ? "次段反转 −°" : "次段正转 +°") : (periodic ? "下峰值" : "终点"));
            LabelRow(rDuration, isAngle ? "单次时长" : "总时长");
            LabelRow(rTimeout, action == StepAction.PositionArrival ? "单程超时 s" : "到速超时 s（0=不限）");
            timeout.Minimum = speedHold ? 0 : .1m;
            if (!speedHold && timeout.Value < .1m) timeout.Value = 30;
            LabelRow(rAngleCycles, pair ? "往返轮数" : "本段重复次数");
            LabelRow(rCycles, isAngle ? "波形周期数" : "周期数");

            TrialUi.VisibleRow(form, rBrake, H723 && (isAngle || isSpeed));
            TrialUi.VisibleRow(form, rLimit, H723 && isAngle && !mixed);
            TrialUi.VisibleRow(form, rPositionMode, isAngle);
            TrialUi.VisibleRow(form, rMixedKp, mixed);
            TrialUi.VisibleRow(form, rMixedKd, mixed);
            TrialUi.VisibleRow(form, rMixedTorque, mixed);
            TrialUi.VisibleRow(form, rTrajectory, isAngle);
            TrialUi.VisibleRow(form, rPositionAction, pair);
            TrialUi.VisibleRow(form, rSpeedAction, isSpeed && !legacyCsv);
            TrialUi.VisibleRow(form, rNoCurrent, usesServoCurrent);
            TrialUi.VisibleRow(form, rCurrent, usesServoCurrent && !noCurrent.Checked);
            TrialUi.VisibleRow(form, rMotorCurrent, usesServoCurrent && noCurrent.Checked);
            TrialUi.VisibleRow(form, rShape, !IsRest && action == StepAction.Wave);
            TrialUi.VisibleRow(form, rCurveTools, !IsRest && action == StepAction.Wave);
            TrialUi.VisibleRow(form, rFirst, !IsRest && !speedHold && !legacyCsv);
            TrialUi.VisibleRow(form, rSecond, pair || periodic || ramp);
            TrialUi.VisibleRow(form, rJoin, !IsRest && action == StepAction.Wave && (ramp || type == "恒值"));
            TrialUi.VisibleRow(form, rArc, type == "正弦弧");
            TrialUi.VisibleRow(form, rPoints, type == "CSV");
            TrialUi.VisibleRow(form, rPeriod, periodic);
            TrialUi.VisibleRow(form, rTiming, periodic);
            TrialUi.VisibleRow(form, rDuration, action == StepAction.Wave && (!periodic || timing.SelectedIndex == 0));
            TrialUi.VisibleRow(form, rCycles, periodic && timing.SelectedIndex == 1);
            TrialUi.VisibleRow(form, rDuty, type == "脉冲");
            TrialUi.VisibleRow(form, rFirstLeg, usesLegTimes);
            TrialUi.VisibleRow(form, rSecondLeg, usesLegTimes);
            TrialUi.VisibleRow(form, rHoldSpeed, speedHold);
            TrialUi.VisibleRow(form, rHoldSeconds, speedHold);
            TrialUi.VisibleRow(form, rTimeout, action == StepAction.PositionArrival || speedHold);
            TrialUi.VisibleRow(form, rAdvanced, showAdvancedToggle);
            TrialUi.VisibleRow(form, rPhase, periodic && showAdvanced);
            TrialUi.VisibleRow(form, rAngleCycles, isAngle && (pair || showAdvanced));

            editPointsButton.Enabled = original != null && action == StepAction.Wave;
            first.Enabled = type != "CSV" && !(action == StepAction.Wave && join.Checked && (ramp || type == "恒值"));
            mode.Enabled = true;
            current.Enabled = !noCurrent.Checked;

            try
            {
                Segment s = Build();
                hint.Text = FormatHint(s, periodic, type, mixed, usesServoCurrent);
                if (DraftChanged != null) DraftChanged(s, null);
            }
            catch (Exception e)
            {
                hint.Text = e.Message;
                if (DraftChanged != null) DraftChanged(null, e.Message);
            }
        }

        string FormatHint(Segment s, bool periodic, string type, bool mixed, bool usesServoCurrent)
        {
            string text;
            if (s.IsPositionPair)
            {
                text = TurnText(s.Offset) + " → " + TurnText(s.Amplitude)
                    + "\n终点相对本轮起点 " + (s.Offset + s.Amplitude).ToString("+0.##;-0.##;0") + "°\n"
                    + (s.Action == StepAction.PositionArrival ? "反馈确认到位才继续。单程超时包含走曲线和等待。" : "按时换向，未到位会提示。");
            }
            else if (s.Action == StepAction.SpeedHold)
            {
                text = "目标转速 " + s.Offset.ToString("0.##") + " rpm，到速后保持 " + SettingsStore.Time(s.Duration)
                    + "。\n" + (s.ArrivalTimeout == 0
                        ? "到速超时设为 0：未达标前持续等待，不触发超时中止。"
                        : "先在容差内稳定达标再计保持时间；若只需按时间运行，请改选「按时间运行 → 恒值」。");
            }
            else
            {
                text = "起点 " + s.At(0).ToString("0.###") + " → 终点 " + s.At(s.Duration).ToString("0.###") + " " + QueueProgram.Unit(s.Mode)
                    + "\n总时长 " + SettingsStore.Time(s.Duration)
                    + (periodic ? " · " + (s.Duration * s.Frequency).ToString("0.###") + " 周期" : "")
                    + (type == "正弦弧" ? "\n本段为 ¼ 正弦弧，对应完整周期 " + (s.Duration * 4).ToString("0.###") + " 秒" : "")
                    + (s.Mode == ControlMode.Position ? "\n角度相对本次试验基准；循环不重新置零。" : "")
                    + (s.JoinPrevious ? "\n起点在应用后按前段终点解析（当前起点框数值不生效）。" : "")
                    + "\n修改后点击「应用参数」，再启动。";
            }

            if (mixed)
                text += "\n混控按曲线发送位置和速度，累计目标须在驱动器量程内。混控报文没有电流阈值。";
            else if (usesServoCurrent)
            {
                if (noCurrent.Checked && motorCurrent.Value < .1m)
                    text += "\n⚠ 当前本段电机上限为 0 A（待填写）：可离线演练，实机运行前请填写 ≥ 0.1 A。";
                else
                    text += "\n生效电流阈值 " + s.EffectiveCurrent.ToString("0.0") + " A（协议步进 0.1 A）";
            }
            if (H723 && s.IsPositionPair && s.MotionCurve == "直接给定") text += "\nH723 会从当前轴角平滑起步。";
            if (H723) text += "\n下发间隔使用板卡握手节拍。";
            else if (!mixed)
            {
                text += "\n给定间隔 " + WaveRunner.TrialPeriodMs + " ms。";
                if (s.Mode == ControlMode.Current || s.Mode == ControlMode.Velocity)
                {
                    bool type3Setting = s.Mode == ControlMode.Velocity
                        ? SettingsStore.Current.UseType3VelocityFeedback
                        : SettingsStore.Current.UseType3CurrentFeedback;
                    bool type3Active = type3Setting && SettingsStore.Current.TemperatureAction == MonitorAction.关闭;
                    text += type3Active ? " 回包：类型 3（高精度）" : " 回包：类型 1（可在「设备与监控」切换类型 3）";
                }
            }

            if (s.IsPositionPair)
                text += "\n本段 " + s.PositionCycles + " 轮 · " + (s.WaitsForFeedback ? "实际时长按到位反馈" : SettingsStore.Time(s.ScheduledDuration));
            else if (s.PositionCycles > 1)
                text += "\n本段重复后总时长 " + SettingsStore.Time(s.ScheduledDuration);

            return text;
        }

        static string TurnText(double angle) { return (angle < 0 ? "反转 " : "正转 ") + Math.Abs(angle).ToString("0.##") + "°（" + (Math.Abs(angle) / 360).ToString("0.##") + " 圈）"; }

        public Segment Build()
        {
            if (original == null) throw new InvalidOperationException("请选择波形段。");
            var s = original.Copy();
            s.Name = string.IsNullOrWhiteSpace(name.Text) ? "波形" : name.Text.Trim();
            s.Mode = SelectedMode;
            s.Rest = IsRest;
            s.SpeedLimitRpm = (double)speedLimit.Value;
            if (s.CoupledLoad != null && (s.Mode != ControlMode.Velocity || (double)brake.Value != s.CoupledLoad.TargetTorqueNm)) s.CoupledLoad = null;
            s.BrakeTorque = s.CoupledLoad == null && (s.Mode == ControlMode.Position || s.Mode == ControlMode.Velocity) ? (double)brake.Value : 0;
            s.Action = SelectedAction;
            s.Infinite = false;
            s.PositionCycles = s.Mode == ControlMode.Position ? (int)angleCycles.Value : 1;
            s.MixedPosition = s.Mode == ControlMode.Position && positionMode.SelectedIndex == 1;
            s.MixedKp = (double)mixedKp.Value;
            s.MixedKd = (double)mixedKd.Value;
            s.MixedTorque = (double)mixedTorque.Value;
            s.UseMotorCurrentLimit = (s.Mode == ControlMode.Position || s.Mode == ControlMode.Velocity) && !s.MixedPosition && noCurrent.Checked;
            s.MotorCurrentLimit = s.UseMotorCurrentLimit ? (double)motorCurrent.Value : 0;
            s.ServoCurrent = (double)current.Value;
            s.DurationUnit = Convert.ToString(timeUnit.SelectedValue);
            s.PeriodUnit = Convert.ToString(periodUnit.SelectedValue);

            if (s.Rest) {
                s.Shape = "恒值"; s.Action = StepAction.Wave; s.JoinPrevious = false;
                s.Times = s.Values = null; s.Offset = s.Amplitude = s.Frequency = 0;
                s.Duration = (double)duration.Value * TrialUi.Factor(timeUnit.SelectedIndex);
            }
            else if (s.IsPositionPair) BuildPositionPair(s);
            else if (s.Action == StepAction.SpeedHold) BuildSpeedHold(s);
            else BuildWave(s);

            QueueProgram.ValidateQueue(new[] { s }, false, trial: true);
            return s;
        }

        void BuildPositionPair(Segment s)
        {
            s.Shape = "恒值";
            s.JoinPrevious = false;
            s.Times = s.Values = null;
            s.Frequency = 0;
            s.TimingMode = "给定时长";
            s.MotionCurve = SelectedPositionCurve;
            s.ArrivalTimeout = (double)timeout.Value;
            s.Offset = (double)first.Value;
            s.Amplitude = (double)second.Value;
            bool directArrival = s.Action == StepAction.PositionArrival && s.MotionCurve == "直接给定";
            s.FirstLegSeconds = directArrival ? s.ArrivalTimeout : (double)firstLeg.Value;
            s.Duration = directArrival ? 2 * s.ArrivalTimeout : (double)(firstLeg.Value + secondLeg.Value);
        }

        void BuildSpeedHold(Segment s)
        {
            s.Shape = "恒值";
            s.JoinPrevious = false;
            s.Times = s.Values = null;
            s.Frequency = 0;
            s.TimingMode = "给定时长";
            s.MotionCurve = "直接给定";
            s.ArrivalTimeout = (double)timeout.Value;
            s.Offset = (double)holdSpeed.Value;
            s.Amplitude = 0;
            s.Duration = (double)holdSeconds.Value;
        }

        void BuildWave(Segment s)
        {
            s.Shape = Convert.ToString(shape.SelectedValue);
            s.MotionCurve = "直接给定";
            bool periodic = s.Shape == "正弦" || s.Shape == "三角" || s.Shape == "脉冲";
            double a = (double)first.Value, b = (double)second.Value;
            if (periodic && a < b) throw new ArgumentException("上峰值不能小于下峰值。");
            s.Duration = (double)duration.Value * oldTime;
            s.Frequency = periodic ? 1 / ((double)period.Value * oldPeriod) : 0;
            s.TimingMode = periodic && timing.SelectedIndex == 1 ? "按周期片段" : "给定时长";
            s.CycleFraction = (double)cycles.Value;
            if (s.TimingMode == "按周期片段") s.Duration = s.CycleFraction / s.Frequency;
            s.Offset = periodic ? (s.Shape == "脉冲" ? b : (a + b) / 2) : a;
            s.Amplitude = periodic ? (s.Shape == "脉冲" ? a - b : (a - b) / 2) : (s.Shape == "恒值" ? 0 : b - a);
            s.PhaseDegrees = (double)phase.Value;
            s.Duty = (double)duty.Value / 100;
            s.ArcEaseIn = arc.SelectedIndex == 1;
            s.JoinPrevious = join.Checked && (s.Shape == "恒值" || s.Shape == "线性斜坡" || s.Shape == "正弦弧");
            s.StepPoints = points.SelectedIndex == 1;
            if (s.Shape != "CSV") s.Times = s.Values = null;
            else if (s.Times == null) throw new ArgumentException("请先导入 CSV 控制点，再选择自定义曲线。");
        }
    }

    internal sealed class TrialBlockEditor : Panel
    {
        readonly AntdUI.Input name=new AntdUI.Input{Dock=DockStyle.Fill};
        readonly AntdUI.Select policy=TrialUi.Choice("运行一次","重复指定次数","循环指定时长","无限循环");
        readonly AntdUI.InputNumber count=TrialUi.Number(1,1000000000,0),duration=TrialUi.Number(.000001m,1000000000,6);
        readonly AntdUI.Select unit=TrialUi.Choice(TrialUi.Units);
        readonly AntdUI.Checkbox finish=new AntdUI.Checkbox{Text="到时完成当前轮再结束",Dock=DockStyle.Fill};
        readonly AntdUI.Label hint=TrialUi.Label("组合内的段按顺序执行。\n可将准备、循环和收尾分成不同组合。\n无限循环只允许放在最后。\n停止按钮会退出运行并执行停机收尾。\n修改后点击「应用参数」。");
        readonly TableLayoutPanel form=TrialUi.Form();readonly int rCount,rDuration,rFinish;
        bool loading;double oldUnit=1;
        public event Action DraftChanged;
        public bool Dirty {get;private set;}
        public TrialBlockEditor(){Dock=DockStyle.Fill;AutoScroll=true;BackColor=Color.White;Controls.Add(form);
            TrialUi.Row(form,"组合名称",name);TrialUi.Row(form,"执行方式",policy);rCount=TrialUi.Row(form,"重复次数",count);rDuration=TrialUi.Row(form,"组合总时长",TrialUi.Pair(duration,unit));rFinish=TrialUi.Row(form,"到时行为",finish);
            int row=form.RowCount++;form.RowStyles.Add(new RowStyle(SizeType.Absolute,160));form.Controls.Add(hint,0,row);form.SetColumnSpan(hint,2);hint.TextAlign=ContentAlignment.TopLeft;
            name.TextChanged+=delegate{Changed();};count.ValueChanged+=delegate{Changed();};duration.ValueChanged+=delegate{Changed();};finish.CheckedChanged+=delegate{Changed();};policy.SelectedIndexChanged+=delegate{Changed();};
            unit.SelectedIndexChanged+=delegate{if(loading)return;loading=true;double f=TrialUi.Factor(unit.SelectedIndex);duration.Value=duration.Value*(decimal)(oldUnit/f);oldUnit=f;loading=false;Changed();};
        }
        void Changed(){if(loading)return;Dirty=true;UpdateFields();if(DraftChanged!=null)DraftChanged();}
        void UpdateFields(){TrialUi.VisibleRow(form,rCount,policy.SelectedIndex==1);TrialUi.VisibleRow(form,rDuration,policy.SelectedIndex==2);TrialUi.VisibleRow(form,rFinish,policy.SelectedIndex==2);}
        public void LoadBlock(TrialBlock b){loading=true;name.Text=b.Name;policy.SelectedIndex=(int)b.Repeat;count.Value=b.Count;unit.SelectedIndex=b.Seconds>=3600?3:b.Seconds>=60?2:1;oldUnit=TrialUi.Factor(unit.SelectedIndex);duration.Value=(decimal)(b.Seconds/oldUnit);finish.Checked=b.FinishRound;loading=false;Dirty=false;UpdateFields();}
        public void Apply(TrialBlock b){b.Name=string.IsNullOrWhiteSpace(name.Text)?"组合":name.Text.Trim();b.Repeat=(TrialRepeat)policy.SelectedIndex;b.Count=(long)count.Value;b.Seconds=(double)duration.Value*oldUnit;b.FinishRound=finish.Checked;}
    }
}
