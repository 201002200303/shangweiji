using System;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using System.Xml.Serialization;

namespace MotorWorkbench {
public enum MonitorAction { 关闭, 告警, 停止 }
public sealed class WorkbenchSettings {
    [Category("设备与试验范围"), DisplayName("档案名称")] public string Name {get;set;}
    [Category("设备与试验范围"), DisplayName("最大电流 A（0=仅编码边界）")] public double MaxCurrent {get;set;}
    [Category("设备与试验范围"), DisplayName("最大扭矩 N·m（0=仅编码边界）")] public double MaxTorque {get;set;}
    [Category("设备与试验范围"), DisplayName("设备额定扭矩 N·m（0=未填写）"),
        Description("填写对应型号的厂家额定值，用于档案记录。试验限值由最大扭矩单独设置。")]
    public double RatedTorque {get;set;}
    [Category("设备与试验范围"), DisplayName("最大转速 rpm（0=不额外限制）")] public double MaxSpeed {get;set;}
    [Category("设备与试验范围"), DisplayName("最大相对行程 °（0=不额外限制）")] public double MaxTravel {get;set;}
    [Category("伺服默认参数"), DisplayName("默认伺服电流阈值 A")] public double ServoCurrent {get;set;}
    [Category("到位与到速"), DisplayName("到位角度误差 °")] public double ArrivalDegrees {get;set;}
    [Category("到位与到速"), DisplayName("到位最大实际转速 rpm")] public double ArrivalRpm {get;set;}
    [Category("到位与到速"), DisplayName("转速误差及峰值容差 rpm")] public double SpeedTolerance {get;set;}
    [Category("到位与到速"), DisplayName("协同扭矩容差 N·m")] public double CoupledTorqueTolerance {get;set;}
    [Category("到位与到速"), DisplayName("连续达标时间 s")] public double StableSeconds {get;set;}
    [Category("启动与反馈监控"), DisplayName("启动转速检查")] public MonitorAction EntryAction {get;set;}
    [Category("启动与反馈监控"), DisplayName("启动转速阈值 rpm")] public double EntrySpeed {get;set;}
    [Category("启动与反馈监控"), DisplayName("角度起点误差检查")] public MonitorAction PositionEntryAction {get;set;}
    [Category("启动与反馈监控"), DisplayName("角度起点误差阈值 °")] public double PositionEntryError {get;set;}
    [Category("启动与反馈监控"), DisplayName("运行转速监控")] public MonitorAction SpeedAction {get;set;}
    [Category("启动与反馈监控"), DisplayName("运行转速阈值 rpm")] public double FeedbackSpeed {get;set;}
    [Category("启动与反馈监控"), DisplayName("温度监控")] public MonitorAction TemperatureAction {get;set;}
    [Category("启动与反馈监控"), DisplayName("温度阈值 °C")] public double Temperature {get;set;}
    [Category("波形变化率监控"), DisplayName("变化率处理")] public MonitorAction RateAction {get;set;}
    [Category("波形变化率监控"), DisplayName("电流变化率 A/s")] public double CurrentRate {get;set;}
    [Category("波形变化率监控"), DisplayName("扭矩变化率 N·m/s")] public double TorqueRate {get;set;}
    [Category("波形变化率监控"), DisplayName("角度变化率 °/s")] public double PositionRate {get;set;}
    [Category("波形变化率监控"), DisplayName("转速变化率 rpm/s")] public double SpeedRate {get;set;}
    [Category("通信与时间"), DisplayName("控制回包超时 ms")] public int ControlTimeout {get;set;}
    [Category("通信与时间"), DisplayName("参数回包超时 ms")] public int ReadTimeout {get;set;}
    [Category("通信与时间"), DisplayName("串口写超时 ms")] public int WriteTimeout {get;set;}
    [Category("通信与时间"), DisplayName("连续超时停止次数")] public int LostReplyCount {get;set;}
    [Category("通信与时间"), DisplayName("给定迟到处理")] public MonitorAction LateAction {get;set;}
    [Category("通信与时间"), DisplayName("严重迟到停机阈值 ms"),
        Description("单拍迟到超过此阈值且连续达到指定次数时触发处理；5 ms 模式下超过 10 ms 的旧控制点仍会跳过不补发，但不会立即停机。")]
    public int LateMilliseconds {get;set;}
    [Category("通信与时间"), DisplayName("连续迟到停止次数")] public int LateCount {get;set;}
    [Category("反馈适配（按固件确认）"), DisplayName("位置反馈半量程 rad")] public double PositionFeedbackRange {get;set;}
    [Category("反馈适配（按固件确认）"), DisplayName("速度反馈半量程 rad/s")] public double SpeedFeedbackRange {get;set;}
    [Category("反馈适配（按固件确认）"), DisplayName("试验编排转速段使用类型 3 回包"),
        Description("默认开启，获取高精度浮点转速（rpm）。温度监控开启时自动使用含驱动温度的类型 1。")]
    public bool UseType3VelocityFeedback {get;set;}
    [Category("反馈适配（按固件确认）"), DisplayName("试验编排电流段使用类型 3 回包"),
        Description("默认关闭（类型 1 与 E0/03 保留正反转矩符号；部分固件类型 3 电流在反转时按驱动/制动反号）。温度监控开启时使用含驱动温度的类型 1。")]
    public bool UseType3CurrentFeedback {get;set;}
    [Category("文件"), DisplayName("日志目录（空=程序旁Logs）")] public string LogDirectory {get;set;}
    public WorkbenchSettings(){Name = "自定义试验";ServoCurrent = 2;ArrivalDegrees=1;ArrivalRpm=.5;SpeedTolerance=1;CoupledTorqueTolerance=.5;StableSeconds=.15;EntrySpeed = .5;PositionEntryError = 1;FeedbackSpeed = 30;Temperature = 80;CurrentRate = 6.4;TorqueRate = 2;PositionRate = 180;SpeedRate = 10;ControlTimeout = 100;ReadTimeout = 800;WriteTimeout = 500;LostReplyCount = 3;LateAction = MonitorAction.停止;LateMilliseconds = 250;LateCount = 3;PositionFeedbackRange = 12.5;SpeedFeedbackRange = 18;UseType3VelocityFeedback = true;LogDirectory = "";}
    public WorkbenchSettings Copy() {return (WorkbenchSettings)MemberwiseClone();}
    public void Validate() {
        foreach(var property in GetType().GetProperties()) {
            if(property.PropertyType==typeof(double)) {double n=(double)property.GetValue(this,null);if(double.IsNaN(n)||double.IsInfinity(n)||n<0)throw new ArgumentException(property.Name+" 必须是非负有限数值。");}
            if(property.PropertyType==typeof(MonitorAction)&&!Enum.IsDefined(typeof(MonitorAction),property.GetValue(this,null)))throw new ArgumentException("监控策略无效。");
        }
        if(MaxCurrent>327.67||MaxTorque>327.67||ServoCurrent<.1||ServoCurrent>409.5)throw new ArgumentException("参数超过现有报文编码范围：电流/扭矩327.67，伺服电流0.1–409.5 A。");
        if(ControlTimeout<1||ReadTimeout<1||WriteTimeout<1||ControlTimeout>60000||ReadTimeout>60000||WriteTimeout>60000||LostReplyCount<1||LostReplyCount>100||LateCount<1||LateCount>100||LateMilliseconds<1||LateMilliseconds>60000)throw new ArgumentException("超时/迟到阈值应为1–60000ms，连续次数1–100。");
        if(PositionFeedbackRange<=0||SpeedFeedbackRange<=0)throw new ArgumentException("反馈量程必须大于零。");
        if(ArrivalDegrees<=0||ArrivalRpm<=0||SpeedTolerance<=0||CoupledTorqueTolerance<=0||StableSeconds<.05||StableSeconds>60)throw new ArgumentException("到位、到速与协同扭矩容差必须大于零，连续达标时间应在 0.05–60 秒之间。");
    }
}
internal static class SettingsStore {
    public static WorkbenchSettings Current = new WorkbenchSettings();
    public static string FilePath {get{return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"workbench.settings.xml");}}
    public static void Load() {if(File.Exists(FilePath)) Current=Read(FilePath);}
    public static WorkbenchSettings Read(string path) { using(var reader=System.Xml.XmlReader.Create(path,new System.Xml.XmlReaderSettings{DtdProcessing=System.Xml.DtdProcessing.Prohibit})) {var s=(WorkbenchSettings)new XmlSerializer(typeof(WorkbenchSettings)).Deserialize(reader);s.Validate();return s;} }
    public static void Save(string path,WorkbenchSettings settings) {settings.Validate();string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";try{using(var writer=new StreamWriter(temp))new XmlSerializer(typeof(WorkbenchSettings)).Serialize(writer,settings);if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);}finally{if(File.Exists(temp))File.Delete(temp);}}
    public static string Logs {get{return string.IsNullOrWhiteSpace(Current.LogDirectory)?Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Logs"):Path.GetFullPath(Path.IsPathRooted(Current.LogDirectory)?Current.LogDirectory:Path.Combine(AppDomain.CurrentDomain.BaseDirectory,Current.LogDirectory));}}
    public static string NewLog(string category) {Directory.CreateDirectory(Logs);return Path.Combine(Logs,DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+category+"-"+Guid.NewGuid().ToString("N").Substring(0,8)+".csv");}
    public static void Check(MonitorAction action,bool exceeded,string message,Action<string> log) {if(!exceeded||action==MonitorAction.关闭)return;if(action==MonitorAction.停止)throw new InvalidOperationException(message);log("WARN "+message);}
    public static string Time(double seconds) {if(double.IsInfinity(seconds))return "持续运行";seconds=Math.Max(0,seconds);long hours=(long)(seconds/3600);return string.Format("{0:00}:{1:00}:{2:00.0}",hours,(int)(seconds/60)%60,seconds%60);}
    public static void Edit(IWin32Window owner) {using(var window=new SettingsWindow())window.ShowDialog(owner);}
}
internal sealed class SettingsWindow:Form {
    public SettingsWindow() {
        Text="设备档案与监控策略";Size=new Size(900,760);MinimumSize=new Size(720,560);StartPosition=FormStartPosition.CenterParent;AutoScaleMode=AutoScaleMode.Dpi;Font=new Font("Microsoft YaHei UI",10);Padding=new Padding(20);BackColor=UiKit.Background;
        var grid=new PropertyGrid{Dock=DockStyle.Fill,SelectedObject=SettingsStore.Current.Copy(),ToolbarVisible=false,HelpVisible=true};
        var note=new Label{Text="范围为0表示不附加试验限制，仍检查报文编码。数值不是设备额定能力。\n按台架填写并保存；监控可关闭/告警/停止。运行使用配置快照，修改仅影响下一次试验。",Dock=DockStyle.Top,Height=70};
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true};
        buttons.Controls.Add(UiKit.Button("保存配置",()=>{try{var s=(WorkbenchSettings)grid.SelectedObject;s.Validate();SettingsStore.Save(SettingsStore.FilePath,s);SettingsStore.Current=s.Copy();DialogResult=DialogResult.OK;}catch(Exception e){MessageBox.Show(this,e.Message);}},true));
        buttons.Controls.Add(UiKit.Button("导入档案",()=>{using(var d=new OpenFileDialog{Filter="设备档案|*.xml"})if(d.ShowDialog(this)==DialogResult.OK)try{grid.SelectedObject=SettingsStore.Read(d.FileName);}catch(Exception e){MessageBox.Show(this,e.Message);}}));
        buttons.Controls.Add(UiKit.Button("导出档案",()=>{using(var d=new SaveFileDialog{Filter="设备档案|*.xml"})if(d.ShowDialog(this)==DialogResult.OK)try{SettingsStore.Save(d.FileName,(WorkbenchSettings)grid.SelectedObject);}catch(Exception e){MessageBox.Show(this,e.Message);}}));
        Controls.Add(grid);Controls.Add(note);Controls.Add(buttons);
    }
}
internal sealed class RunProgress {
    public long Round; public int Segment; public double Planned,SegmentTime,SegmentDuration; public long Samples,Skipped,Timeouts;
    public double Target, Elapsed;
    public double? Measured, TrackingError, DispatchTime, MeasurementTime;
    public bool HasSentTarget;
    public string Notice, Event, MotionState;
    public int CurrentReplyType;
    public int Leg;
    public BoardReading Board;
    public MotorFeedback Feedback;
}
internal sealed class ReplyMonitor {
    readonly WorkbenchSettings settings; int consecutive; public long Timeouts;
    public ReplyMonitor(WorkbenchSettings settings){this.settings=settings;}
    public MotorFeedback Send(ICanLink link,CanFrame command,Action<string> trace, EncosMixedPosition mixed = null,
        EncosMixedPosition.Range currentRange = null, int replyType = 1) {
        try {var f=Encos.Feedback(link.Query(command,r=>r.Id==command.Id&&r.Data.Length==8&&r.Data[0]>>5==replyType,trace,settings.ControlTimeout),mixed,currentRange,replyType);consecutive=0;return f;}
        catch(TimeoutException error){Timeouts++;consecutive++;trace("WARN 控制回包超时，连续 "+consecutive+"/"+settings.LostReplyCount+"；不重发旧指令。");if(consecutive>=settings.LostReplyCount){if(replyType==3)throw new TimeoutException("未收到类型 3 控制回包，请核对固件支持或在设备档案切回类型 1。",error);throw;}return null;}
    }
    public void Inspect(MotorFeedback f,Action<string> trace) {if(f==null)return;SettingsStore.Check(settings.SpeedAction,Math.Abs(f.Speed)>settings.FeedbackSpeed,"反馈转速 "+f.Speed.ToString("0.###")+" rpm 超过配置阈值 "+settings.FeedbackSpeed,trace);SettingsStore.Check(settings.TemperatureAction,Math.Max(f.MotorTemperature,f.DriverTemperature??f.MotorTemperature)>settings.Temperature,"电机/驱动温度超过配置阈值 "+settings.Temperature,trace);}
}
}
