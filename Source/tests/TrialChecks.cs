using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace MotorWorkbench
{
    internal static class TrialChecks
    {
        static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
        static bool Near(double a,double b){return Math.Abs(a-b)<1e-7;}
        static void Invoke(object o,string method){o.GetType().GetMethod(method,BindingFlags.Instance|BindingFlags.NonPublic).Invoke(o,null);}
        static void Picture(Form window,string path){Application.DoEvents();using(var b=new Bitmap(window.Width,window.Height)){window.DrawToBitmap(b,new Rectangle(Point.Empty,b.Size));b.Save(path);}}
        static void MenuClick(TrialComposer window,string text) {
            var item=window.BuildRowMenu().OfType<AntdUI.ContextMenuStripItem>().Single(i=>i.Text==text);
            Check(item.Enabled,"menu enabled: "+text);((Action)item.Tag)();Application.DoEvents();
        }
        public static void Run(string dir) {
            CheckUndo();
            CheckTemperatureFeedback();
            using(var window=new TrialComposer(null,0)) {
                window.Show();Application.DoEvents();
                var firstGroup=window.document.Blocks[0];
                var firstStep=firstGroup.Steps[0];var lastStep=firstGroup.Steps.Last();
                window.table.SelectedIndex=2;Application.DoEvents();
                MenuClick(window,"置底（本组合内）");
                Check(firstGroup.Steps.Last()==firstStep&&window.selected.Wave==firstStep,"move to bottom retains selection and group");
                MenuClick(window,"置顶（本组合内）");
                Check(firstGroup.Steps[0]==firstStep&&firstGroup.Steps.Last()==lastStep,"move to top preserves neighbors");
                MenuClick(window,"复制此段");var copy=window.selected.Wave;
                Check(copy!=firstStep&&firstGroup.Steps[1]==copy,"copy selects independent new step");
                MenuClick(window,"删除此段");Check(!firstGroup.Steps.Contains(copy),"delete only targeted step");
                Invoke(window,"Undo");Check(window.document.Blocks[0].Steps.Count==6,"undo restores deleted step");
                window.table.SelectedIndex=1;Application.DoEvents();MenuClick(window,"复制整个组合");
                Check(window.document.Blocks.Count==2&&window.selected.Block==window.document.Blocks[1]&&window.selected.Wave==null,"group duplicate selects complete new group");
                MenuClick(window,"置顶（组合列表）");
                Check(window.document.Blocks[0].Name.EndsWith("副本")&&window.document.Blocks[0].Steps.Count==6,"group reordering preserves children");
                MenuClick(window,"取消勾选整个组合");
                Check(window.document.Blocks[0].Steps.All(w=>!w.Included)&&window.document.Blocks[1].Steps.All(w=>w.Included),"group check affects only its children");
                MenuClick(window,"删除整个组合");Check(window.document.Blocks.Count==1,"group removal includes its children");
                // Right-click another row must target that row without changing its run checkbox.
                window.table.SelectedIndex=1;Application.DoEvents();
                var mouse=new MouseEventArgs(MouseButtons.Right,1,120,117,0);
                var flags=BindingFlags.Instance|BindingFlags.NonPublic;
                foreach(var method in new[]{"OnMouseDown","OnMouseUp","OnMouseClick"})window.table.GetType().GetMethod(method,flags).Invoke(window.table,new object[]{mouse});
                Application.DoEvents();
                var menu=(Form)typeof(TrialComposer).GetField("rowMenu",flags).GetValue(window);
                Check(menu.Visible&&window.selected.Wave==window.document.Blocks[0].Steps[0],"right click targets pointed row and opens menu");
                Check(window.selected.Wave.Included,"right click does not toggle run selection");menu.Close();
                Picture(window,Path.Combine(dir,"composer-menu-layout.png"));
                TestRowMoveButtons(window);
                // Dispose directly: this test intentionally edits an unsaved recipe.
            }
            var d=TrialDocument.Example();var p=d.Compile(false);var points=p.Plan().ToArray();
            Check(Near(p.Duration,8)&&Near(points.First().Target,1)&&Near(points.First(s=>s.Segment==1).PlannedTime,1)&&Near(points.First(s=>s.Segment==1).Target,2),"example platforms and boundaries");
            Check(Near(points.First(s=>s.Segment==3).Target,3)&&Near(points.Last().Target,0)&&points.Last().Event=="terminal","nonzero arc and terminal ramp endpoint");
            var arc=d.Blocks[0].Steps[3];Check(Near(arc.At(.5),3+Math.Sqrt(.5))&&Near(arc.At(1),4),"quarter sine analytic midpoint");
            var sine=new Segment{Name="phase",Shape="正弦",Mode=ControlMode.Current,Duration=.5,Frequency=.5,Offset=2,Amplitude=3,PhaseDegrees=90};
            double low,high;sine.GetRange(out low,out high);Check(Near(sine.At(0),5)&&Near(low,2)&&Near(high,5),"phase and partial sine extrema");
            d.Blocks[0].Steps[4].JoinPrevious=true;p=d.Compile(false);Check(Near(p.Waves[4].At(0),4)&&Near(p.Waves[4].At(2),0),"join preserves explicit ramp end");
            string path=Path.Combine(dir,"trial-roundtrip.xml");d.Save(path);var restored=TrialDocument.Load(path);Check(restored.Blocks[0].Steps[4].JoinPrevious&&Near(restored.Compile(false).Waves[4].At(0),4),"trial XML join roundtrip");
            QueueProgram.Save(Path.Combine(dir,"phase-v4.xml"),new[]{sine},false);bool repeat;Check(Near(QueueProgram.Load(Path.Combine(dir,"phase-v4.xml"),out repeat)[0].At(0),5),"v4 phase roundtrip");
            var csv=new Segment{Name="csv",Mode=ControlMode.Current,Shape="CSV",Duration=2,Times=new[]{0.0,1,2},Values=new[]{3.0,4,0},StepPoints=true};Check(Near(csv.At(.9),3)&&Near(csv.At(1),4),"step interpolation");
            var copied=csv.Copy();copied.Values[0]=9;Check(csv.Values[0]==3,"deep copy points");
            var repeated=new TrialDocument();var group=new TrialBlock{Name="repeat",Repeat=TrialRepeat.Count,Count=3};group.Steps.Add(new Segment{Name="hold",Mode=ControlMode.Current,Shape="恒值",Duration=.1,Offset=.2});repeated.Blocks.Add(group);
            var plan=repeated.Compile(false);Check(Near(plan.Duration,.3)&&plan.Plan().Count()==61&&plan.Plan().Last().Iteration==3,"5 ms count loops and finite endpoint");
            group.Repeat=TrialRepeat.Duration;group.Seconds=.25;Check(Near(repeated.Compile(false).Plan().Last().PlannedTime,.25),"exact timed loop cutoff");group.FinishRound=true;Check(Near(repeated.Compile(false).Duration,.3),"finish-round policy");
            group.Repeat=TrialRepeat.Forever;Check(repeated.Compile(false).Plan().Take(10000).Count()==10000,"infinite generator stays lazy");
            using(var stop=new CancellationTokenSource()){stop.CancelAfter(180);plan=repeated.Compile(false);var log=new StringWriter();string result=QueueProgram.Execute(plan.Waves,plan.Plan(),false,null,1,stop.Token,Stopwatch.StartNew(),log,s=>{},null,plan);Check(result.Contains("手动停止")&&log.ToString().Contains(",end,"),"infinite trial cancellation log");}
            repeated.Blocks.Add(new TrialBlock());bool rejected=false;try{repeated.Compile(false);}catch(ArgumentException){rejected=true;}Check(rejected,"reject unreachable groups");
            // Existing hardware encoder and stop path, with a simulated independent acknowledgement.
            var hardware=new TrialDocument();var pos=new TrialBlock{Name="angle loop",Repeat=TrialRepeat.Count,Count=2};pos.Steps.Add(new Segment{Name="angle",Mode=ControlMode.Position,Shape="恒值",Offset=.2,Duration=.1});hardware.Blocks.Add(pos);
            var link=new TrialLink();plan=hardware.Compile(true);var output=new StringWriter();var settings=SettingsStore.Current;SettingsStore.Current=settings.Copy();SettingsStore.Current.EntryAction=MonitorAction.关闭;SettingsStore.Current.PositionEntryAction=MonitorAction.关闭;
            Check(plan.Plan().Count()==41 && plan.Plan().All(s=>Near(s.PeriodSeconds,.005)),
                "servo position wave and terminal point use 5 ms across group repeats");
            try{string outcome=QueueProgram.Execute(plan.Waves,plan.Plan(),false,link,1,CancellationToken.None,Stopwatch.StartNew(),output,s=>{},null,plan);Check(outcome.StartsWith("完成")&&link.Reads==link.Positions+2&&link.Positions>2&&link.Zero,"group loops share origin and check cumulative angle before and during movement: "+outcome);}
            finally{SettingsStore.Current=settings;}
            using(var window=new TrialComposer(null,0)) {
                window.Show();Application.DoEvents();Picture(window,Path.Combine(dir,"composer-wide.png"));
                Check(window.table.GetType()==typeof(AntdUI.Table),"real AntdUI table");window.live.Checked=true;Check(!window.start.Enabled&&window.Requirement().Contains("串口"),"composer live gate");window.live.Checked=false;
                // Apply an editable waveform using actual AntdUI inputs.
                var selectedRows=(TrialRow[])window.table.DataSource;
                window.table.SelectedIndex=5;Application.DoEvents();Check(window.selected.Wave!=null&&window.selected.Wave.Shape=="正弦弧","table selection loads editor");
                Picture(window,Path.Combine(dir,"composer-arc.png"));
                window.table.SelectedIndex=1;Application.DoEvents();
                window.editor.LoadWave(sine);window.editor.phase.Value=270;Check(Near(window.editor.Build().At(0),-1),"AntdUI phase edit");
                window.editor.mode.SelectedIndex=(int)ControlMode.Position;Check(window.editor.first.Value==360&&window.editor.second.Value==-360,"position gets explicit signed defaults, not current values");
                // Restore selection without a pending draft so automated close stays noninteractive.
                window.editor.LoadWave(window.document.Blocks[0].Steps[0]);
                Invoke(window,"PreviewSelected");
                window.Size=new Size(1120,760);Picture(window,Path.Combine(dir,"composer-narrow.png"));
                window.start.PerformClick();Application.DoEvents();Check(window.stop.Enabled&&!window.start.Enabled,"composer offline starts");
                var runView = (TrialRunView)typeof(TrialComposer).GetField("runView", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                Check(runView.TemperatureText == "温度 · 离线演练", "offline run distinguishes unavailable temperature");
                Check(window.closeButton.Visible && window.closeButton.Enabled, "close remains available during a run");
                var previewClock=Stopwatch.StartNew();
                while(previewClock.ElapsedMilliseconds<430){Application.DoEvents();Thread.Sleep(5);}
                Picture(window,Path.Combine(dir,"composer-running.png"));
                window.closeButton.PerformClick();
                var wait = Stopwatch.StartNew();
                while (window.Visible && wait.ElapsedMilliseconds < 3000) { Application.DoEvents(); Thread.Sleep(5); }
                Check(!window.Visible && File.ReadAllText(window.logPath).Contains("手动停止"), "close waits for offline stop and end event");
            }
            using (var window = new TrialComposer(null, 0))
            {
                bool closedFromHeader = false;
                window.Shown += delegate
                {
                    Rectangle area = Screen.FromControl(window).WorkingArea;
                    Rectangle buttonBounds = window.closeButton.RectangleToScreen(window.closeButton.ClientRectangle);
                    closedFromHeader = window.closeButton.Visible && window.closeButton.Enabled && area.Contains(buttonBounds);
                    if (closedFromHeader) window.closeButton.PerformClick();
                    else window.Close();
                };
                window.ShowDialog();
                Check(closedFromHeader && !window.Visible, "header close is on screen and exits the modal editor");
            }
            string uiCache=Path.Combine(dir,"composer-ui-cache.xml");
            if(File.Exists(uiCache))File.Delete(uiCache);
            using(var window=new TrialComposer(null,0,true,uiCache)) {
                window.Show();Application.DoEvents();
                var mouse=new MouseEventArgs(MouseButtons.Left,1,17,117,0);
                var flags=BindingFlags.Instance|BindingFlags.NonPublic;
                window.table.GetType().GetMethod("OnMouseDown",flags).Invoke(window.table,new object[]{mouse});
                window.table.GetType().GetMethod("OnMouseUp",flags).Invoke(window.table,new object[]{mouse});
                window.table.GetType().GetMethod("OnMouseClick",flags).Invoke(window.table,new object[]{mouse});
                Application.DoEvents();
                Check(!window.document.Blocks[0].Steps[0].Included,"clicking a row checkbox changes run selection");
                window.editor.mode.SelectedIndex=(int)ControlMode.Position;
                window.editor.first.Value=720;window.editor.second.Value=-360;
                Check(window.ApplyDraft(),"position form accepts signed turns");
                Check(window.editor.angleCycles.Visible,"position parameter list exposes cycle count");
                window.editor.angleCycles.Value=3;
                Check(window.ApplyDraft(),"apply repeats from the position parameter list");
                var block = window.document.Blocks.Single();
                Check(block.Steps.Count==5&&block.Repeat==TrialRepeat.Once&&block.Count==1
                    &&block.Steps[0].PositionCycles==3,
                    "angle cycles preserve the containing group and neighbors");
                block.Repeat=TrialRepeat.Count; block.Count=2;
                window.editor.angleCycles.Value=4;
                Check(window.ApplyDraft()&&window.document.Blocks.Count==1
                    &&block.Repeat==TrialRepeat.Count&&block.Count==2&&block.Steps[0].PositionCycles==4,
                    "segment cycle editing does not change a repeated group");
                var scheduled=window.document.Compile(false).Plan(true).ToArray();
                foreach (var iteration in scheduled.GroupBy(point=>point.Iteration))
                {
                    Check(iteration.Where(point=>point.Segment==0).Select(point=>point.PositionCycle).Distinct().Count()==4,
                        "each group iteration runs four cycles of the angle segment");
                    Check(iteration.Count(point=>point.Segment==1&&point.LocalTime==0)==1,
                        "the following segment starts once per group iteration");
                }
                Check(scheduled.Select(point=>point.Iteration).Distinct().Count()==2,
                    "group iteration count stays independent from segment cycles");
                var preview = TrialComposer.RepeatPreview(window.selected.Wave,4);
                Check(preview.Length==8&&Near(preview[2].At(0),1080)&&Near(preview[7].At(preview[7].Duration),1440),
                    "repeated preview displays accumulated relative angles");
                window.editor.ScrollControlIntoView(window.editor.angleCycles);
                Picture(window,Path.Combine(dir,"composer-position.png"));
                window.Close();Application.DoEvents();
            }
            using(var window=new TrialComposer(null,0,true,uiCache)) {
                var step=window.document.Blocks[0].Steps[0];
                Check(step.Action==StepAction.PositionArrival&&step.Amplitude==-360&&!step.Included&&!window.live.Checked
                    &&window.document.Blocks[0].Repeat==TrialRepeat.Count&&window.document.Blocks[0].Count==2
                    &&step.PositionCycles==4&&window.editor.angleCycles.Value==4,
                    "reopen restores applied step and selection without live authorization");
            }
            using(var pointEditor=new TrialPointsEditor(csv)){pointEditor.Show();Picture(pointEditor,Path.Combine(dir,"composer-points.png"));pointEditor.Dispose();}
            NextReleaseChecks.Run(dir);
            Console.WriteLine("PASS: trial composition, phase/arc, joins, XML migration, count/timed/infinite loops, terminal value, shared angle origin, AntdUI controls and offline stop");
        }
        private static void CheckTemperatureFeedback()
        {
            var previous = SettingsStore.Current;
            SettingsStore.Current = new WorkbenchSettings();
            try
            {
                var document = new TrialDocument();
                var block = new TrialBlock();
                block.Steps.Add(new Segment { Name = "类型 1", Mode = ControlMode.Current, Shape = "恒值", Offset = 1, Duration = .15 });
                block.Steps.Add(new Segment { Name = "类型 3", Mode = ControlMode.Velocity, Shape = "恒值", Offset = 5, Duration = .15 });
                document.Blocks.Add(block);
                var schedule = document.Compile(true);
                var points = new List<RunProgress>();
                var link = new TrialLink();
                using (var output = new StringWriter())
                {
                    string outcome = QueueProgram.Execute(schedule.Waves, schedule.Plan(), false, link, 1,
                        CancellationToken.None, Stopwatch.StartNew(), output, s => { }, points.Add, schedule);
                    Check(outcome.StartsWith("完成"), "simulated temperature feedback trial completes: " + outcome);
                }
                var type1 = points.First(p => p.Segment == 1 && p.Feedback != null);
                var type3 = points.First(p => p.Segment == 2 && p.Feedback != null);
                Check(type1.Feedback.MotorTemperature == 25 && type1.Feedback.DriverTemperature == 30,
                    "type 1 exposes both temperatures in live progress");
                Check(type3.Feedback.MotorTemperature == 36 && type3.Feedback.DriverTemperature == null,
                    "type 3 exposes only a motor temperature in live progress");
                using (var window = new TrialComposer(link, 1))
                {
                    var capture = typeof(TrialComposer).GetMethod("CaptureProgress", BindingFlags.Instance | BindingFlags.NonPublic);
                    Check(window.LastTemperatureText == "温度 · 暂无实测", "temperature starts without a reading");
                    capture.Invoke(window, new object[] { type1 });
                    Check(window.LastTemperatureText.StartsWith("最近读数") && window.LastTemperatureText.Contains("驱动 30"),
                        "temperature uses the last type 1 control reply");
                    capture.Invoke(window, new object[] { type3 });
                    capture.Invoke(window, new object[] { new RunProgress { Event = "reply_timeout" } });
                    Check(window.LastTemperatureText.Contains("电机 36") && window.LastTemperatureText.Contains("驱动 —"),
                        "type 3 clears the previous driver reading and timeouts preserve the last valid reading");
                    window.SetConnection(link, 2, false, false);
                    Check(window.LastTemperatureText == "温度 · 暂无实测", "changing the node clears cached temperature");
                }
            }
            finally { SettingsStore.Current = previous; }
            Console.WriteLine("PASS: live temperature progress from type 1 and type 3, and source reset");
        }

        internal static void CheckUndo()
        {
            using (var window = new TrialComposer(null, 0))
            {
                window.Show();
                Application.DoEvents();
                var toolbar = (FlowLayoutPanel)typeof(TrialComposer).GetField("tools", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                var undo = toolbar.Controls.OfType<WorkbenchButton>().Single(button => button.Text == "撤销");
                var down = (WorkbenchButton)typeof(TrialComposer).GetField("moveDownButton", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                Check(!undo.Enabled && !toolbar.Controls.OfType<WorkbenchButton>().Any(button => button.Text == "重做"),
                    "empty history disables undo and the toolbar has no redo button");

                window.table.SelectedIndex = 2;
                string first = window.selected.Wave.Name;
                down.PerformClick();
                undo.PerformClick();
                Check(window.document.Blocks[0].Steps[0].Name == first && !undo.Enabled,
                    "toolbar undo reverses a move and consumes its history entry");

                var mouse = new MouseEventArgs(MouseButtons.Left, 1, 17, 117, 0);
                foreach (var method in new[] { "OnMouseDown", "OnMouseUp", "OnMouseClick" })
                    window.table.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window.table, new object[] { mouse });
                Application.DoEvents();
                Check(!window.document.Blocks[0].Steps[0].Included && undo.Enabled,
                    "row checkbox records an undoable edit");
                undo.PerformClick();
                Check(window.document.Blocks[0].Steps[0].Included, "undo must restore the row checkbox");

                window.table.SelectedIndex = 2;
                window.editor.name.Text = "撤销名称检查";
                Check(window.ApplyDraft(), "apply an edit in the step inspector");
                undo.PerformClick();
                Check(window.editor.name.Text == first, "undo refreshes the current step inspector");
            }
        }
        static void TestRowMoveButtons(TrialComposer window)
        {
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var up = (WorkbenchButton)typeof(TrialComposer).GetField("moveUpButton", flags).GetValue(window);
            var down = (WorkbenchButton)typeof(TrialComposer).GetField("moveDownButton", flags).GetValue(window);
            var group = window.selected.Block;
            var wave = window.selected.Wave;
            Check(!window.table.AllowDrop && !up.Enabled && down.Enabled, "first step exposes only downward movement");
            down.PerformClick();
            Check(group.Steps[1] == wave && window.selected.Wave == wave && up.Enabled,
                "moving a step down keeps it selected");
            up.PerformClick();
            Check(group.Steps[0] == wave && !up.Enabled, "moving a step back up disables the upper boundary");
            Invoke(window, "Undo");
            group = window.document.Blocks[0];
            Check(group.Steps[1].Name == wave.Name, "undo restores order before the latest move");

            Invoke(window, "AddBlock");
            var addedGroup = window.selected.Block;
            var child = addedGroup.Steps[0];
            Check(up.Enabled && !down.Enabled, "last group exposes only upward movement");
            up.PerformClick();
            Check(window.document.Blocks[0] == addedGroup && addedGroup.Steps[0] == child &&
                window.selected.Block == addedGroup && window.selected.Wave == null && !up.Enabled && down.Enabled,
                "moving a group keeps its children and selection");
        }
        sealed class TrialLink:ICanLink {
            public int Reads,Positions;public bool Zero;
            public CanFrame Query(CanFrame request,Func<CanFrame,bool> matches,Action<string> trace,int timeout){trace("TX simulated");CanFrame reply;
                if(request.Data[0]==0xe0&&request.Data[1]==28)reply=new CanFrame(1,0xa0,28,0xfe,0xd4,1,0x2c);
                else if(request.Data[0]==0xe0&&(request.Data[1]==2||request.Data[1]==3))reply=new CanFrame(1,0xa0,request.Data[1],0,0,0,0);
                else if(request.Data[0]==0xe0){if(!Zero)Reads++;reply=new CanFrame(1,0xa0,1,0x41,0xf0,0,0);}
                else if(request.Data[0]==0x43)reply=new CanFrame(1,0x60,0,0,0,0,0,0,122);
                else{if(request.Data.Length==8){Positions++;ulong bits=0;foreach(byte b in request.Data)bits=(bits<<8)|b;float target=BitConverter.ToSingle(BitConverter.GetBytes((uint)(bits>>29)),0);Check(Math.Abs(target-30.2)<.001,"relative origin preserved");}Zero=request.Data.SequenceEqual(new byte[]{0x61,0,0});reply=new CanFrame(1,0x20,0,0,0x80,0,0,100,110);}Check(matches(reply),"trial fake reply filter");return reply;}
        }
    }
}
