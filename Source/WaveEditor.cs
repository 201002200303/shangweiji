using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Button = MotorWorkbench.WorkbenchButton;
namespace MotorWorkbench {
internal sealed class WaveEditor : Form {
    public Segment Result;
    readonly TextBox name=new TextBox();
    readonly ComboBox mode=Choice(QueueProgram.ModeNames), shape=Choice(new[]{"正弦","三角","恒值","线性斜坡","CSV"}), timing=Choice(new[]{"给定时长","无限运行","按周期数"}), timeUnit=Choice(new[]{"毫秒","秒","分钟","小时"}), periodUnit=Choice(new[]{"毫秒","秒","分钟"});
    readonly NumericUpDown duration=Number(.000001m,1000000000000m,6), period=Number(.000001m,1000000000000m,6), upper=Number(-1000000000,1000000000,3), lower=Number(-1000000000,1000000000,3);
    readonly NumericUpDown cycles=Number(1,1000000000,0), servo=Number(.1m,409.5m,1);
    TableLayoutPanel fields;
    readonly NumericUpDown frequency=Number(.000000001m,10m,9);
    readonly ComboBox rampEnd=Choice(new[]{"到终点保持","重复斜坡"});
    readonly Label aLabel=new Label(), bLabel=new Label(), hint=new Label();
    readonly WaveCanvas preview=new WaveCanvas();
    readonly Segment source;
    bool loading=true, controlChanged;
    static ComboBox Choice(string[] values) { var c=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Fill};c.Items.AddRange(values);c.SelectedIndex=0;return c; }
    static NumericUpDown Number(decimal min,decimal max,int digits) {return new NumericUpDown{Minimum=min,Maximum=max,DecimalPlaces=digits,Increment=.01m,Dock=DockStyle.Fill};}
    public WaveEditor(Segment wave) {
        source=wave; Text="编辑波形"; Size=new Size(1050,850); MinimumSize=new Size(820,610); StartPosition=FormStartPosition.CenterParent;
        Font=new Font("Microsoft YaHei UI",10); BackColor=Color.FromArgb(242,246,251);
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(24),ColumnCount=2,RowCount=3};root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,380));root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));root.RowStyles.Add(new RowStyle(SizeType.Absolute,42));root.RowStyles.Add(new RowStyle(SizeType.Percent,100));root.RowStyles.Add(new RowStyle(SizeType.Absolute,58));Controls.Add(root);
        var title=new Label{Text="波形参数",Dock=DockStyle.Fill,Font=new Font(Font.FontFamily,17,FontStyle.Bold)};root.Controls.Add(title);root.SetColumnSpan(title,2);
        fields=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,Padding=new Padding(0,8,20,0),AutoScroll=true};fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,112));fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));root.Controls.Add(fields,0,1);
        Add(fields,"名称",name);Add(fields,"控制量",mode);Add(fields,"波形形状",shape);Add(fields,aLabel,upper);Add(fields,bLabel,lower);Add(fields,"周期",Pair(period,periodUnit));Add(fields,"频率 Hz",frequency);Add(fields,"运行方式",timing);Add(fields,"持续时间",Pair(duration,timeUnit));Add(fields,"周期数",cycles);Add(fields,"斜坡结束后",rampEnd);        Add(fields,"伺服电流 A",servo);
        cycles.Value=Math.Max(1,wave.Cycles);servo.Value=(decimal)wave.ServoCurrent;
        hint.Dock=DockStyle.Fill;hint.ForeColor=Color.FromArgb(85,100,125);hint.Text="";fields.RowStyles.Add(new RowStyle(SizeType.Absolute,112));fields.Controls.Add(hint,0,fields.RowCount);fields.SetColumnSpan(hint,2);fields.RowCount++;
        preview.Dock=DockStyle.Fill;root.Controls.Add(preview,1,1);
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft,Padding=new Padding(0,12,0,0)};root.Controls.Add(buttons,0,2);root.SetColumnSpan(buttons,2);
        var ok=UiKit.Button("保存波形", delegate { }, true);
        var cancel=new Button{Text="取消",DialogResult=DialogResult.Cancel};buttons.Controls.Add(ok);buttons.Controls.Add(cancel);CancelButton=cancel;
        ok.Click+=delegate { try { Result=Build(); DialogResult=DialogResult.OK; } catch(Exception ex){MessageBox.Show(this,ex.Message,"参数检查");} };
        name.Text=wave.Name;mode.SelectedIndex=(int)wave.Mode;shape.SelectedItem=wave.Shape;timing.SelectedIndex=wave.Infinite?1:wave.TimingMode=="按周期数"?2:0;
        timeUnit.SelectedItem=wave.DurationUnit; if(timeUnit.SelectedIndex<0)timeUnit.SelectedItem="秒";
        periodUnit.SelectedItem=wave.PeriodUnit;if(periodUnit.SelectedIndex<0)periodUnit.SelectedItem="秒";
        duration.Value=(decimal)(wave.Duration/Factor(timeUnit));period.Value=(decimal)((wave.Frequency>0?1/wave.Frequency:2)/Factor(periodUnit));
        upper.Value=(decimal)(wave.Shape=="恒值"?wave.Offset:wave.Offset+wave.Amplitude);lower.Value=(decimal)(wave.Shape=="线性斜坡"?wave.Offset:wave.Offset-wave.Amplitude);
        double oldTimeFactor=Factor(timeUnit), oldPeriodFactor=Factor(periodUnit);
        timeUnit.SelectedIndexChanged+=delegate { double next=Factor(timeUnit);loading=true;duration.Value=Math.Min(duration.Maximum,Math.Max(duration.Minimum,duration.Value*(decimal)(oldTimeFactor/next)));oldTimeFactor=next;loading=false;RefreshPreview(); };
        periodUnit.SelectedIndexChanged+=delegate { double next=Factor(periodUnit);loading=true;period.Value=Math.Min(period.Maximum,Math.Max(period.Minimum,period.Value*(decimal)(oldPeriodFactor/next)));oldPeriodFactor=next;loading=false;RefreshPreview(); };
        mode.SelectedIndexChanged += delegate
        {
            if (loading) return;
            loading = true;
            upper.Value = lower.Value = 0;
            controlChanged = true;
            loading = false;
            RefreshPreview();
        };
        mode.Enabled = wave.Times == null;
        foreach(var c in new[]{shape,timing}) c.SelectedIndexChanged+=delegate { RefreshPreview(); };
        foreach(var n in new[]{duration,period,upper,lower,cycles,servo}) n.ValueChanged+=delegate {RefreshPreview();};
        frequency.Value=(decimal)(wave.Frequency>0?wave.Frequency:.5);
        frequency.ValueChanged+=delegate{if(loading)return;loading=true;period.Value=(decimal)(1/(double)frequency.Value/Factor(periodUnit));loading=false;RefreshPreview();};
        rampEnd.SelectedIndex=wave.HoldAfterRamp?0:1;rampEnd.SelectedIndexChanged+=delegate{RefreshPreview();};
        loading=false;RefreshPreview();
    }
    static double Factor(ComboBox unit) {switch(Convert.ToString(unit.SelectedItem)){case "毫秒":return .001;case "分钟":return 60;case "小时":return 3600;default:return 1;}}
    static Control Pair(Control value,Control unit){var p=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,Margin=new Padding(0)};p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,60));p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,40));p.Controls.Add(value);p.Controls.Add(unit);return p;}
    static void Add(TableLayoutPanel p,string label,Control c){Add(p,new Label{Text=label},c);}
    static void Add(TableLayoutPanel p,Label label,Control c){int row=p.RowCount++;p.RowStyles.Add(new RowStyle(SizeType.Absolute,40));label.Dock=DockStyle.Fill;label.TextAlign=ContentAlignment.MiddleLeft;c.Dock=DockStyle.Fill;p.Controls.Add(label,0,row);p.Controls.Add(c,1,row);}
    Segment Build(){
        string type=Convert.ToString(shape.SelectedItem); bool periodic=type=="正弦"||type=="三角";double seconds=(double)duration.Value*Factor(timeUnit), cycle=(double)period.Value*Factor(periodUnit);
        bool position = (ControlMode)mode.SelectedIndex == ControlMode.Position;
        int maxPeriod = QueueProgram.MaxPositionPeriod;
        if (periodic && (cycle <= .1 || cycle > maxPeriod))
            throw new Exception("周期范围为 0.1–" + maxPeriod + " 秒。");
        if(timing.SelectedIndex==1) { seconds=periodic?cycle:(type=="CSV"?source.Duration:type=="线性斜坡"?seconds:1); }
        if(timing.SelectedIndex==2){if(!periodic)throw new Exception("按周期数仅用于正弦/三角。");seconds=cycle*(double)cycles.Value;}
        if(seconds<.05||seconds>QueueProgram.MaxDuration)throw new Exception("时长至少50ms，须在数值输入范围内。");
        if(periodic&&upper.Value<lower.Value)throw new Exception("上峰值不能小于下峰值。");
        if(type=="CSV"&&source.Times==null)throw new Exception("自定义波形请从队列的 CSV 导入或控制点编辑进入。");
        var result = new Segment{Name=string.IsNullOrWhiteSpace(name.Text) ? "未命名波形" : name.Text.Trim(),Mode=(ControlMode)mode.SelectedIndex,Shape=type,Duration=seconds,Infinite=timing.SelectedIndex==1,DurationUnit=Convert.ToString(timeUnit.SelectedItem),PeriodUnit=Convert.ToString(periodUnit.SelectedItem),
            Offset=type=="恒值"?(double)upper.Value:type=="线性斜坡"?(double)lower.Value:(double)(upper.Value+lower.Value)/2,
            Amplitude=type=="恒值"?0:type=="线性斜坡"?(double)(upper.Value-lower.Value):(double)(upper.Value-lower.Value)/2,Frequency=periodic?1/cycle:0,Times=type=="CSV"?source.Times:null,Values=type=="CSV"?source.Values:null};
        result.ServoCurrent=(double)servo.Value;result.Cycles=(int)cycles.Value;result.TimingMode=Convert.ToString(timing.SelectedItem);result.HoldAfterRamp=rampEnd.SelectedIndex==0;
        if(result.Peak()>QueueProgram.EncodingPeak(result.Mode))throw new Exception("给定超过报文/数值输入范围。");
        return result;
    }
    void ShowRow(Control control,bool visible){Control rowControl=control;while(rowControl.Parent!=fields&&rowControl.Parent!=null)rowControl=rowControl.Parent;int row=fields.GetRow(rowControl);if(row<0)return;fields.RowStyles[row].Height=visible?40:0;foreach(Control c in fields.Controls)if(fields.GetRow(c)==row)c.Visible=visible;}
    void RefreshPreview(){if(loading)return;string type=Convert.ToString(shape.SelectedItem),unit=QueueProgram.Unit((ControlMode)mode.SelectedIndex);bool periodic=type=="正弦"||type=="三角";
        aLabel.Text=(type=="恒值"?"给定值":type=="线性斜坡"?"终点值":"上峰值")+" ("+unit+")";bLabel.Text=(type=="线性斜坡"?"起点值":"下峰值")+" ("+unit+")";
        upper.Enabled=type!="CSV";lower.Enabled=periodic||type=="线性斜坡";period.Enabled=periodUnit.Enabled=periodic;duration.DecimalPlaces=Convert.ToString(timeUnit.SelectedItem)=="小时"?6:3;period.DecimalPlaces=3;duration.Enabled=timeUnit.Enabled=timing.SelectedIndex==0;cycles.Enabled=periodic&&timing.SelectedIndex==2;servo.Enabled=mode.SelectedIndex==2||mode.SelectedIndex==3;
        ShowRow(lower,periodic||type=="线性斜坡");ShowRow(period,periodic);ShowRow(frequency,periodic);ShowRow(cycles,periodic&&timing.SelectedIndex==2);ShowRow(duration,timing.SelectedIndex==0||type=="线性斜坡");ShowRow(rampEnd,type=="线性斜坡"&&timing.SelectedIndex==1);ShowRow(servo,mode.SelectedIndex==2||mode.SelectedIndex==3);
        duration.Enabled=timeUnit.Enabled=timing.SelectedIndex==0||type=="线性斜坡";
        try{var w=Build();loading=true;if(periodic)frequency.Value=(decimal)w.Frequency;loading=false;preview.SetWaves(new[]{w}, true, preserveView: true);
            hint.Text = (controlChanged ? "切换控制量已将给定值重置为零。\n" : "")
                + (w.Mode == ControlMode.Position ? QueueProgram.PositionReferenceHelp + "\n" : "")
                + (w.Infinite ? "无限段需放在队尾。\n" : "")
                + (periodic ? "频率 "+w.Frequency.ToString("0.####")+" Hz · 周期 "+(1/w.Frequency).ToString("0.###")+"s · "+(w.Duration*w.Frequency).ToString("0.##")+" 周期\n" : "")
                + "滚轮缩放时间，纵轴上滚轮缩放幅值，拖动平移，双击复位。";}catch(Exception ex){loading=false;preview.SetWaves(new Segment[0], false);hint.Text=ex.Message;}preview.Invalidate();
    }
}
}
