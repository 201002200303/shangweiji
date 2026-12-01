using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MotorWorkbench
{
    internal sealed class TrialRow
    {
        public TrialBlock Block;
        public Segment Wave;
        public string Title {get;set;}
        public string Detail {get;set;}
        public bool Included {get;set;}
    }

    internal sealed class TrialComposer : AntdUI.Window
    {
        internal TrialDocument document=TrialDocument.Example();
        internal readonly AntdUI.Table table=new AntdUI.Table();
        internal readonly TrialSegmentEditor editor=new TrialSegmentEditor();
        readonly TrialBlockEditor groupEditor=new TrialBlockEditor();
        internal readonly WaveCanvas plot=new WaveCanvas{Dock=DockStyle.Top,Height=420,RequireControlWheel=true,TrialSampling=true,ShowExtrema=true};
        readonly Panel plotHost=new Panel{Dock=DockStyle.Fill,AutoScroll=true,BackColor=Color.White};
        readonly Panel inspectorHost=new Panel{Dock=DockStyle.Fill,BackColor=Color.White};
        readonly AntdUI.Label inspectorTitle=TrialUi.Label("参数",12),previewTitle=TrialUi.Label("目标曲线",12);
        readonly AntdUI.Label previewTemperature=TrialUi.Label("温度 · 暂无实测");
        internal readonly AntdUI.Label status=TrialUi.Label(""),elapsed=TrialUi.Label("尚未运行"),liveReason=TrialUi.Label("");
        internal readonly AntdUI.Checkbox live=new AntdUI.Checkbox{Text="实机发送",AutoSize=true},motorEnable=new AntdUI.Checkbox{Text="电机使能",AutoSize=true},modeEnable=new AntdUI.Checkbox{Text="模式使能",AutoSize=true};
        readonly AntdUI.Checkbox samples=new AntdUI.Checkbox{Text="发送采样点",AutoSize=true};
        readonly AntdUI.Checkbox extrema=new AntdUI.Checkbox{Text="极值点",Checked=true,AutoSize=true};
        readonly FlowLayoutPanel tools=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=true};
        readonly FlowLayoutPanel listTools=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true};
        Form rowMenu;
        readonly Panel workArea=new Panel{Dock=DockStyle.Fill};
        internal readonly WorkbenchButton start,stop,closeButton;
        readonly WorkbenchButton apply, runAll, backToPreview, deleteButton, moveUpButton, moveDownButton, undoButton;
        readonly TrialRunView runView=new TrialRunView{Visible=false};
        readonly ConcurrentQueue<RunProgress> visualPoints=new ConcurrentQueue<RunProgress>();
        readonly Panel stage=new Panel{Dock=DockStyle.Fill};
        readonly bool restoreWorkspace;
        readonly string workspacePath;
        Control editChart, editInspector;
        TableLayoutPanel workColumns;
        int[] runningRows=new int[0];
        bool workspaceRunning, uncertainDuration;
        readonly Stack<TrialDocument> undo=new Stack<TrialDocument>();
        internal TrialRow selected;
        List<TrialRow> rows=new List<TrialRow>();bool selecting,dirtyDocument,closePending;
        ICanLink adapter;int id;
        H723Connection board;
        bool boardMode;
        readonly AntdUI.PageHeader channelHeader = new AntdUI.PageHeader();
        readonly WorkbenchButton thermalButton;
        CancellationTokenSource cancel;Stopwatch clock;RunProgress progress;double planned;
        volatile RunProgress latestTemperature;
        bool hardwareRun;
        internal string logPath;
        readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer{Interval=100};
        readonly System.Windows.Forms.Timer cacheTimer=new System.Windows.Forms.Timer{Interval=600};
        string recipePath, lastRunFailure;

        public TrialComposer(ICanLink link,int node,bool restoreWorkspace=false,string workspacePath=null) {
            this.restoreWorkspace=restoreWorkspace;
            this.workspacePath=workspacePath??TrialWorkspace.PathForApp;
            adapter=link;id=node;Text="MotorWorkbench · 试验编排";Size=new Size(1440,930);MinimumSize=new Size(1120,740);
            StartPosition=FormStartPosition.CenterParent;Font=new Font("Microsoft YaHei UI",10);BackColor=UiKit.Background;AutoScaleMode=AutoScaleMode.Dpi;
            var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=6,Padding=new Padding(16)};
            root.RowStyles.Add(new RowStyle(SizeType.Absolute,74));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.Absolute,52));root.RowStyles.Add(new RowStyle(SizeType.Absolute,103));Controls.Add(root);
            var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            channelHeader.Dock=DockStyle.Fill;channelHeader.Text="试验编排";channelHeader.SubText="传统 USB-CAN · 纯电机";
            channelHeader.ShowButton=channelHeader.ShowIcon=false;channelHeader.SubFont=new Font(Font.FontFamily,10);channelHeader.Font=new Font(Font.FontFamily,19,FontStyle.Bold);
            header.Controls.Add(channelHeader,0,0);
            closeButton = Btn("关闭", Close);
            closeButton.Anchor = AnchorStyles.Right;
            header.Controls.Add(closeButton, 1, 0);
            root.Controls.Add(header, 0, 0);
            var create=Btn("新建 ▾",()=>{},true);
            create.Click+=(s,e)=>ShowMenu(create,new Point(0,create.Height), new AntdUI.IContextMenuStripItem[] {
                MenuItem("试验段", AddWave), MenuItem("组合", AddBlock), MenuItem("从 CSV 导入新段", ImportCsv), MenuItem("正弦＋休息模板", AddSineRest)
            });
            deleteButton=Btn("删除",Delete,false,true);
            undoButton=Btn("撤销",Undo);
            thermalButton=Btn("堵转热平衡试验", OpenThermalTrial);
            tools.Controls.AddRange(new Control[]{create,Btn("打开",Open),Btn("保存",()=>Save()),undoButton,deleteButton,thermalButton});
            root.Controls.Add(tools,0,1);
            var columns=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=3,RowCount=1,Margin=new Padding(0,8,0,8)};workColumns=columns;
            columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,26));columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,43));columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,31));workArea.Controls.Add(columns);root.Controls.Add(workArea,0,2);
            table.Dock=DockStyle.Fill;table.Back=Color.White;table.Radius=8;table.RowHeight=52;table.RowHeightHeader=40;table.AutoSizeColumnsMode=AntdUI.ColumnsMode.Fill;table.Bordered=false;
            table.Columns=new AntdUI.ColumnCollection{new AntdUI.ColumnCheck("Included"){Width="34",AutoCheck=true},new AntdUI.Column("Title","试验步骤"){Width="52%",Ellipsis=true},new AntdUI.Column("Detail","时长 / 方式"){Ellipsis=true}};
            table.CheckedChanged+=(s,e)=> {
                if(selecting||cancel!=null)return;
                var row=e.Record as TrialRow;
                if(row==null)return;
                if (ChangeRowIncluded(row, e.Value)) BeginInvoke(new Action(RefreshChecks));
            };
            table.SelectIndexChanged+=delegate{int index=table.SelectedIndex-1;if(!selecting&&index>=0&&index<rows.Count)SelectRow(rows[index]);};
            table.CellClick+=(s,e)=>{
                var row=e.Record as TrialRow;if(row==null)return;
                SelectRow(row);
                if(e.Button==MouseButtons.Right&&selected!=null&&selected.Block==row.Block&&selected.Wave==row.Wave)
                    ShowRowMenu(table,e.Location);
            };
            table.KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Apps||(e.Shift&&e.KeyCode==Keys.F10)){ShowRowMenu(table,new Point(20,40));e.Handled=true;}};
            var list=new Panel{Dock=DockStyle.Fill,BackColor=Color.White};
            var actions=Btn("行操作 ▾",()=>{});
            actions.Click+=(s,e)=>ShowRowMenu(actions,new Point(0,actions.Height));
            moveUpButton=Btn("上移",()=>MoveSelected(-1));
            moveDownButton=Btn("下移",()=>MoveSelected(1));
            listTools.Controls.AddRange(new Control[]{actions,moveUpButton,moveDownButton,Btn("全选",()=>CheckAll(true)),Btn("取消全选",()=>CheckAll(false))});
            list.Controls.Add(table);list.Controls.Add(listTools);columns.Controls.Add(list,0,0);
            var chart=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(12),BackColor=Color.White};
            chart.RowStyles.Add(new RowStyle(SizeType.Absolute,38));chart.RowStyles.Add(new RowStyle(SizeType.AutoSize));chart.RowStyles.Add(new RowStyle(SizeType.Percent,100));chart.RowStyles.Add(new RowStyle(SizeType.Absolute,62));
            chart.Controls.Add(previewTitle,0,0);var chartTools=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true};
            chartTools.Controls.AddRange(new Control[]{Btn("选中预览",PreviewSelected),Btn("结构总览",PreviewStructure),Btn("复位",plot.ResetView),samples,extrema});chart.Controls.Add(chartTools,0,1);
            samples.CheckedChanged+=delegate{plot.Samples=samples.Checked;plot.Invalidate();};extrema.CheckedChanged+=delegate{plot.ShowExtrema=extrema.Checked;plot.Invalidate();};plotHost.Controls.Add(plot);plotHost.Resize+=delegate{plot.Height=Math.Max(plotHost.ClientSize.Height-8,plot.LaneCount*190);};chart.Controls.Add(plotHost,0,2);
            var chartFooter = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty
            };
            chartFooter.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            chartFooter.RowStyles.Add(new RowStyle(SizeType.Absolute, 23));
            var chartHelp = TrialUi.Label("Ctrl＋滚轮缩放时间；纵轴 Ctrl＋滚轮缩放幅值\n拖动平移 · 双击复位 · 普通滚轮滚动多图");
            chartHelp.Margin = new Padding(3, 0, 3, 0);
            previewTemperature.Margin = chartHelp.Margin;
            previewTemperature.TextAlign = ContentAlignment.MiddleRight;
            chartFooter.Controls.Add(chartHelp, 0, 0);
            chartFooter.Controls.Add(previewTemperature, 0, 1);
            chart.Controls.Add(chartFooter, 0, 3);
            editChart=chart;stage.Controls.Add(chart);stage.Controls.Add(runView);columns.Controls.Add(stage,1,0);
            var inspector=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,BackColor=Color.White};editInspector=inspector;inspector.RowStyles.Add(new RowStyle(SizeType.Absolute,42));inspector.RowStyles.Add(new RowStyle(SizeType.Percent,100));inspector.RowStyles.Add(new RowStyle(SizeType.Absolute,54));
            inspectorTitle.Padding=new Padding(12,0,0,0);inspector.Controls.Add(inspectorTitle,0,0);inspectorHost.Controls.Add(editor);inspectorHost.Controls.Add(groupEditor);inspector.Controls.Add(inspectorHost,0,1);
            apply=Btn("应用参数",()=>ApplyDraft(),true);apply.Name="btnApplyStep";apply.Dock=DockStyle.Fill;inspector.Controls.Add(apply,0,2);columns.Controls.Add(inspector,2,0);
            editor.DraftChanged+=(wave,error)=>{if(selecting)return;if(wave!=null){ShowEditChart();ShowSegmentPreview(wave, editor.Dirty);ScheduleCache();}else status.Text=error;};
            editor.EditPointsRequested+=EditPoints;
            groupEditor.DraftChanged+=()=>{previewTitle.Text="组合参数 · 未应用";ScheduleCache();};
            var runbar=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,Padding=new Padding(0,10,0,0)};
            start=Btn("演练勾选",async()=>await Run(false),true);start.Name="btnRunSelected";
            runAll=Btn("演练全部",async()=>await Run(true));runAll.Name="btnRunAll";
            backToPreview=Btn("返回预览",PreviewSelected);backToPreview.Name="btnBackToPreview";backToPreview.Visible=false;
            stop=Btn("停止",()=>Stop(),false,true);stop.Name="btnStopRun";stop.Enabled=false;
            live.Name="chkComposerLive";motorEnable.Name="chkComposerMotor";modeEnable.Name="chkComposerMode";
            status.Name="lblComposerStatus";elapsed.Name="lblComposerElapsed";channelHeader.Name="lblComposerHeader";
            var exportBtn=Btn("导出报告 / CSV",Export);exportBtn.Name="btnExportReport";
            var logsBtn=Btn("日志目录",()=>Process.Start("explorer.exe",SettingsStore.Logs));logsBtn.Name="btnOpenLogs";
            runbar.Controls.AddRange(new Control[]{live,motorEnable,modeEnable,start,runAll,stop,backToPreview,exportBtn,logsBtn});root.Controls.Add(runbar,0,3);
            live.CheckedChanged+=delegate{UpdateControls();};motorEnable.CheckedChanged+=delegate{if(!motorEnable.Checked)modeEnable.Checked=false;UpdateControls();};modeEnable.CheckedChanged+=delegate{UpdateControls();};
            liveReason.BackColor=Color.FromArgb(230,244,255);liveReason.Padding=new Padding(10,4,10,4);root.Controls.Add(liveReason,0,4);
            var footer=new TableLayoutPanel{Dock=DockStyle.Fill,RowCount=2,ColumnCount=1};footer.RowStyles.Add(new RowStyle(SizeType.Absolute,25));footer.RowStyles.Add(new RowStyle(SizeType.Percent,100));footer.Controls.Add(elapsed);footer.Controls.Add(status);root.Controls.Add(footer,0,5);
            timer.Tick+=delegate{UpdateElapsed();};cacheTimer.Tick+=delegate{cacheTimer.Stop();TryCache();};KeyPreview=true;KeyDown+=(s,e)=>{if(e.Control&&e.KeyCode==Keys.S){Save();e.Handled=true;}};
            FormClosing+=(s,e)=>{if(cancel!=null){e.Cancel=true;closePending=true;Stop();return;}if(!ResolveDraft()){e.Cancel=true;return;}if(restoreWorkspace){try{SaveWorkspace();}catch(Exception error){status.Text="自动保存失败："+error.Message;e.Cancel=true;}return;}if(dirtyDocument){var answer=MessageBox.Show(this,"试验尚未保存，是否保存后关闭？","保存试验",MessageBoxButtons.YesNoCancel);if(answer==DialogResult.Cancel||(answer==DialogResult.Yes&&!Save()))e.Cancel=true;}};
            int initialRow=0;
            string recovery=null;
            if(restoreWorkspace && File.Exists(this.workspacePath)) {
                try {
                    var saved=TrialWorkspace.Load(this.workspacePath);
                    document=saved.Document;recipePath=saved.RecipePath;logPath=saved.LogPath;
                    workspaceRunning=saved.Running;initialRow=saved.Row;
                    recovery=saved.Running?"已恢复试验。上次运行中断 · "+Path.GetFileName(logPath):"已恢复上次试验和勾选状态。";
                } catch(Exception e){recovery="自动保存读取失败："+e.Message;}
            }
            Rebuild(initialRow);UpdateControls();
            if(recovery!=null)status.Text=recovery;
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            Rectangle area = Screen.FromControl(Owner ?? this).WorkingArea;
            MinimumSize = new Size(Math.Min(MinimumSize.Width, area.Width), Math.Min(MinimumSize.Height, area.Height));
            int width = Math.Min(Width, area.Width);
            int height = Math.Min(Height, area.Height);
            Bounds = new Rectangle(
                Math.Max(area.Left, Math.Min(Left, area.Right - width)),
                Math.Max(area.Top, Math.Min(Top, area.Bottom - height)),
                width, height);
        }

        static WorkbenchButton Btn(string text,Action action,bool primary=false,bool danger=false){var b=UiKit.Button(text,action,primary,danger);b.Height=42;return b;}
        public void SetConnection(ICanLink connection, int node, bool motor, bool mode)
        {
            if (cancel != null) throw new InvalidOperationException("运行期间通道已锁定。");
            boardMode=editor.H723=false;board=null;thermalButton.Visible=true;channelHeader.SubText="传统 USB-CAN · 纯电机";
            if (adapter != connection || id != node) latestTemperature = null;
            adapter = connection;
            id = node;
            live.Checked = false;
            motorEnable.Checked = motor && connection != null && node > 0;
            modeEnable.Checked = mode && motorEnable.Checked;
            UpdateControls();
            UpdateTemperature();
        }

        public void SetBoardConnection(H723Connection connection, bool motor, bool mode)
        {
            if (cancel != null) throw new InvalidOperationException("运行期间通道已锁定。");
            boardMode=editor.H723=true;board=connection;adapter=null;id=0;latestTemperature=null;
            channelHeader.SubText="H723 USB · DYN-200 制动负载 · " + (board == null ? "虚拟板演练" : board.PeriodMs + " ms");
            thermalButton.Visible=false;live.Checked=false;
            motorEnable.Checked=motor && board!=null;modeEnable.Checked=mode && motorEnable.Checked;
            if(selected!=null && selected.Wave!=null)editor.LoadWave(selected.Wave);
            UpdateControls();UpdateTemperature();PreviewSelected();
        }

        internal string LastTemperatureText
        {
            get { return FormatLatestTemperature(latestTemperature); }
        }

        private static string FormatLatestTemperature(RunProgress reading)
        {
            return reading == null ? "温度 · 暂无实测" : "最近读数 · " + FormatTemperature(reading.Feedback);
        }

        private static string FormatTemperature(MotorFeedback feedback)
        {
            string driver = feedback.DriverTemperature.HasValue
                ? feedback.DriverTemperature.Value.ToString("0.0") + " °C" : "—";
            return string.Format("电机 {0:0.0} °C · 驱动 {1}", feedback.MotorTemperature, driver);
        }

        private void UpdateTemperature()
        {
            RunProgress reading = latestTemperature;
            if (!hardwareRun || cancel == null) previewTemperature.Text = LastTemperatureText;
            if (!hardwareRun)
            {
                runView.TemperatureText = "温度 · 离线演练";
                return;
            }
            if (reading == null)
            {
                runView.TemperatureText = cancel != null ? "温度 · 等待实机回包" : "温度 · 暂无实测";
                return;
            }
            bool fresh = cancel != null && clock.Elapsed.TotalSeconds - reading.Elapsed <= 1;
            runView.TemperatureText = fresh
                ? "实时温度 · " + FormatTemperature(reading.Feedback)
                : FormatLatestTemperature(reading);
        }
        internal string Requirement(){if(boardMode&&board==null)return "请在主窗口连接 H723 或选择虚拟板卡。";if(!boardMode&&adapter==null)return "未连接串口：返回主窗口连接 USB-CAN。";if(!boardMode&&id<=0)return "尚未查询到电机 ID。";if(!motorEnable.Checked)return "请启用电机使能（软件运行许可）。";if(!modeEnable.Checked)return "请启用模式使能（软件运行许可）。";return "";}
        void UpdateControls(){bool idle=cancel==null;live.Enabled=idle;motorEnable.Enabled=idle&&live.Checked&&(boardMode?board!=null:adapter!=null&&id>0);modeEnable.Enabled=motorEnable.Enabled&&motorEnable.Checked;
            runAll.Enabled=idle&&(!live.Checked||Requirement()=="");
            start.Enabled=runAll.Enabled&&document.Blocks.Any(b=>b.Steps.Any(w=>w.Included));
            start.Text=live.Checked?"运行勾选":"演练勾选";runAll.Text=live.Checked?"运行全部":"演练全部";
            stop.Enabled=!idle;tools.Enabled=listTools.Enabled=table.Enabled=inspectorHost.Enabled=apply.Enabled=idle;
            undoButton.Enabled=idle&&undo.Count>0;
            UpdateRowActions();
            backToPreview.Enabled=idle;
            liveReason.Text=!idle?(live.Checked?"实机运行中 · 电机 "+id:"离线演练中 · 不发送电机指令"):lastRunFailure??(!live.Checked?"首次使用可点击「演练全部」。离线演练不发电机指令，结束后可导出报告。":Requirement()==""?boardMode?"H723 就绪 · "+board.PeriodMs+" ms":"实机就绪 · 电机 "+id+" · 常规给定 "+WaveRunner.TrialPeriodMs+" ms · 力位混控 "+WaveRunner.PeriodMs+" ms":Requirement());}
        void Snapshot(){undo.Push(document.Copy());dirtyDocument=true;}
        void Rebuild(int selectIndex=0){selecting=true;rows=new List<TrialRow>();foreach(var b in document.Blocks){rows.Add(new TrialRow{Block=b,Included=b.Steps.Count>0&&b.Steps.All(s=>s.Included),Title="▾ "+b.Name,Detail=b.Repeat==TrialRepeat.Forever?"∞ 循环":b.Repeat==TrialRepeat.Count?b.Count+" 轮":b.Repeat==TrialRepeat.Duration?SettingsStore.Time(b.TotalSeconds):"一次"});foreach(var w in b.Steps)rows.Add(new TrialRow{Block=b,Wave=w,Included=w.Included,Title="    "+w.Name,Detail=StepDetail(w)});}
            table.DataSource=rows.ToArray();selecting=false;selected=null;if(rows.Count>0)LoadRow(rows[Math.Max(0,Math.Min(selectIndex,rows.Count-1))]);else{editor.Visible=groupEditor.Visible=false;plot.SetWaves(new Segment[0],false);}Summarize();UpdateControls();if(dirtyDocument)TryCache();}
        void LoadRow(TrialRow row){selecting=true;selected=row;editor.Visible=row.Wave!=null;groupEditor.Visible=row.Wave==null;if(row.Wave!=null){editor.LoadWave(row.Wave);inspectorTitle.Text="波形参数";}else{groupEditor.LoadBlock(row.Block);inspectorTitle.Text="组合与循环";}
            table.SelectedIndex=rows.IndexOf(row)+1;selecting=false;UpdateRowActions();PreviewSelected();}

        void UpdateRowActions()
        {
            bool canEdit = cancel == null && selected != null;
            deleteButton.Enabled = canEdit;
            moveUpButton.Enabled = canEdit && (selected.Wave == null
                ? document.Blocks.IndexOf(selected.Block) > 0 : selected.Block.Steps.IndexOf(selected.Wave) > 0);
            moveDownButton.Enabled = canEdit && (selected.Wave == null
                ? document.Blocks.IndexOf(selected.Block) < document.Blocks.Count - 1
                : selected.Block.Steps.IndexOf(selected.Wave) < selected.Block.Steps.Count - 1);
        }
        void SelectRow(TrialRow row){if(selecting||row==selected)return;if(!ResolveDraft()){selecting=true;table.SelectedIndex=rows.IndexOf(selected)+1;selecting=false;return;} // applying rebuilds row identities
            var match=rows.FirstOrDefault(r=>row.Wave!=null?r.Wave==row.Wave:r.Block==row.Block&&r.Wave==null);if(match!=null)LoadRow(match);}
        bool IsDraftDirty {get{return selected!=null&&(selected.Wave==null?groupEditor.Dirty:editor.Dirty);}}
        bool ResolveDraft(){if(!IsDraftDirty)return true;var result=MessageBox.Show(this,"当前参数尚未应用。是否应用后继续？","波形草稿",MessageBoxButtons.YesNoCancel);if(result==DialogResult.Cancel)return false;if(result==DialogResult.Yes)return ApplyDraft();LoadRow(selected);return true;}
        internal bool ApplyDraft()
        {
            if (selected == null) return false;
            try
            {
                int rowIndex = rows.IndexOf(selected);
                if (selected.Wave != null)
                {
                    var wave = editor.Build();
                    wave.Included = selected.Wave.Included;
                    Snapshot();
                    selected.Block.Steps[selected.Block.Steps.IndexOf(selected.Wave)] = wave;
                }
                else
                {
                    var draft = selected.Block.Copy();
                    groupEditor.Apply(draft);
                    Snapshot();
                    selected.Block.Name = draft.Name;
                    selected.Block.Repeat = draft.Repeat;
                    selected.Block.Count = draft.Count;
                    selected.Block.Seconds = draft.Seconds;
                    selected.Block.FinishRound = draft.FinishRound;
                }
                Rebuild(rowIndex);
                return true;
            }
            catch (Exception error) { status.Text = error.Message; return false; }
        }

        void Summarize(){try{var plan=boardMode?document.CompileStream():document.Compile(false);elapsed.Text=document.Name+" · "+document.Blocks.Count+" 个组合 · "+(plan.WaitsForFeedback?"按反馈完成":"计划 "+SettingsStore.Time(plan.Duration));status.Text=plan.Warnings.Length==0?"参数有效 · 预览与执行使用同一波形模型":plan.Warnings[0]+(plan.Warnings.Length>1?"（共 "+plan.Warnings.Length+" 项，启动前列出）":"");}catch(Exception e){status.Text=e.Message;}}
        void PreviewSelected()
        {
            ShowEditChart();
            if (selected == null) return;
            var block = selected.Block;
            bool valid = true;
            try { block = (boardMode?document.CompileStream():document.Compile(false)).Document.Blocks[document.Blocks.IndexOf(block)]; }
            catch (ArgumentException) { valid = false; }
            catch (InvalidOperationException) { valid = false; }

            if (selected.Wave != null)
            {
                var wave = block.Steps[selected.Block.Steps.IndexOf(selected.Wave)];
                ShowSegmentPreview(wave, false);
            }
            else
            {
                plot.SetWaves(DisplayWaves(block.Steps), false);
                previewTitle.Text = block.Steps.Any(wave => wave.WaitsForFeedback)
                    ? "组合预览 · 一轮轨迹示意" : "组合预览 · 一轮";
                ResizePlot();
            }
            if (!valid) previewTitle.Text += " · 请检查参数";
        }

        private const int PreviewLimit = 24;

        private void ShowSegmentPreview(Segment wave, bool draft)
        {
            if(boardMode) { wave=wave.Copy(); TrialDocument.SmoothLegacyReversal(wave); }
            int count = wave.PositionCycles;
            int shown = Math.Min(count, PreviewLimit);
            plot.SetWaves(RepeatPreview(wave, shown), true, preserveView: draft);
            string title = draft ? "草稿预览 · 未应用" : "选中段";
            if (count > 1) title += shown < count ? " · 前 " + shown + " / " + count + " 周期" : " · " + count + " 周期";
            if (wave.WaitsForFeedback) title += " · 轨迹示意";
            previewTitle.Text = title;
            ResizePlot();
        }

        internal static Segment[] RepeatPreview(Segment wave, int count)
        {
            if (!wave.IsPositionPair) return Enumerable.Repeat(wave, count).ToArray();
            var result = new List<Segment>();
            var cycle = TrialMotion.Preview(wave);
            double netAngle = wave.Offset + wave.Amplitude;
            for (int round = 0; round < count; round++)
            {
                foreach (var leg in cycle)
                {
                    var translated = leg.Copy();
                    double offset = round * netAngle;
                    translated.Offset += offset;
                    for (int i = 0; i < translated.Values.Length; i++) translated.Values[i] += offset;
                    result.Add(translated);
                }
            }
            return result.ToArray();
        }

        void PreviewStructure(){if(!ResolveDraft())return;ShowEditChart();var preview=document.Copy();if(boardMode)foreach(var step in preview.Blocks.SelectMany(b=>b.Steps))TrialDocument.SmoothLegacyReversal(step);plot.SetWaves(DisplayWaves(preview.Blocks.SelectMany(b=>b.Steps)),false);previewTitle.Text="结构总览 · 各组合仅展示一轮";ResizePlot();}
        void ResizePlot(){plot.Height=Math.Max(plotHost.ClientSize.Height-8,plot.LaneCount*190);}
        void ShowRowMenu(Control anchor,Point location) {
            ShowMenu(anchor, location, BuildRowMenu());
        }
        void ShowMenu(Control anchor, Point location, AntdUI.IContextMenuStripItem[] items) {
            if (cancel != null) return;
            if (rowMenu != null && !rowMenu.IsDisposed) rowMenu.Close();
            rowMenu = AntdUI.ContextMenuStrip.open(new AntdUI.ContextMenuStrip.Config(anchor, item => {
                var action = item.Tag as Action;
                if (cancel == null && !IsDisposed && action != null) action();
            }, items, 8).SetLocation(anchor.PointToScreen(location)).SetFont(Font).SetColorScheme(AntdUI.TAMode.Light));
        }
        internal AntdUI.IContextMenuStripItem[] BuildRowMenu() {
            if (selected == null) return new AntdUI.IContextMenuStripItem[] { MenuItem("新建组合", AddBlock) };
            bool group=selected.Wave==null;
            int index=group?document.Blocks.IndexOf(selected.Block):selected.Block.Steps.IndexOf(selected.Wave);
            int count=group?document.Blocks.Count:selected.Block.Steps.Count;
            bool included=group?selected.Block.Steps.All(w=>w.Included):selected.Wave.Included;
            var items = new List<AntdUI.IContextMenuStripItem> {
                MenuItem(group?"在组合内新建段":"在此段后新建段",AddWave),
                MenuItem(group?"复制整个组合":"复制此段",Duplicate),
                new AntdUI.ContextMenuStripItemDivider(),
                MenuItem(group?"置顶（组合列表）":"置顶（本组合内）",()=>MoveToEdge(false),index>0),
                MenuItem(group?"置底（组合列表）":"置底（本组合内）",()=>MoveToEdge(true),index<count-1)
            };
            if(!group) items.Add(MenuItem("从此段拆成新组合",SplitGroup,index>0));
            items.Add(new AntdUI.ContextMenuStripItemDivider());
            items.Add(MenuItem((included?"取消勾选":"勾选")+(group?"整个组合":"此段"),()=>SetRowIncluded(!included)));
            items.Add(new AntdUI.ContextMenuStripItemDivider());
            items.Add(MenuItem(group?"删除整个组合":"删除此段",Delete,danger:true));
            return items.ToArray();
        }
        static AntdUI.ContextMenuStripItem MenuItem(string text,Action action,bool enabled=true,bool danger=false) {
            return new AntdUI.ContextMenuStripItem(text) {
                Enabled = enabled, Tag = action,
                Fore = enabled ? (danger ? Color.FromArgb(207, 19, 34) : UiKit.Ink) : (Color?)null,
                BackHover = danger ? Color.FromArgb(255, 241, 240) : Color.FromArgb(230, 244, 255)
            };
        }
        void SetRowIncluded(bool value)
        {
            if (selected != null && ResolveDraft() && ChangeRowIncluded(selected, value)) RefreshChecks();
        }

        bool ChangeRowIncluded(TrialRow row, bool value)
        {
            if (row.Wave != null ? row.Wave.Included == value : row.Block.Steps.All(wave => wave.Included == value))
                return false;
            Snapshot();
            if (row.Wave != null) row.Wave.Included = value;
            else foreach (var wave in row.Block.Steps) wave.Included = value;
            return true;
        }
        void MoveToEdge(bool bottom) {
            if(selected==null)return;
            int index=selected.Wave==null?document.Blocks.IndexOf(selected.Block):selected.Block.Steps.IndexOf(selected.Wave);
            int count=selected.Wave==null?document.Blocks.Count:selected.Block.Steps.Count;
            MoveSelected((bottom?count-1:0)-index);
        }
        void SplitGroup(){if(selected==null||selected.Wave==null||!ResolveDraft())return;int i=selected.Block.Steps.IndexOf(selected.Wave);if(i==0){status.Text="当前已经是组合的第一段；可直接修改组合循环方式。";return;}Snapshot();var old=selected.Block;var b=new TrialBlock{Name=old.Name+" · 后半段"};b.Steps.AddRange(old.Steps.Skip(i));old.Steps.RemoveRange(i,old.Steps.Count-i);document.Blocks.Insert(document.Blocks.IndexOf(old)+1,b);Rebuild();LoadRow(rows.First(r=>r.Block==b));}
        void AddBlock(){if(!ResolveDraft())return;Snapshot();var b=new TrialBlock{Name="新组合"};b.Steps.Add(new Segment{Name="恒值",Mode=ControlMode.Current,Shape="恒值",Duration=1});document.Blocks.Add(b);Rebuild(rows.Count);}
        void AddWave(){if(!ResolveDraft())return;if(document.Blocks.Count==0){AddBlock();return;}Snapshot();var b=selected==null?document.Blocks.Last():selected.Block;int i=selected!=null&&selected.Wave!=null?b.Steps.IndexOf(selected.Wave)+1:b.Steps.Count;ControlMode m=selected!=null&&selected.Wave!=null?selected.Wave.Mode:ControlMode.Current;var wave=m==ControlMode.Position?new Segment{Name="新波形",Shape="恒值",Mode=m,Offset=360,Amplitude=-360,ArrivalTimeout=30,Duration=boardMode?4:60,FirstLegSeconds=2,MotionCurve=boardMode?"平滑正弦":"直接给定",Action=StepAction.PositionArrival}:new Segment{Name="新波形",Shape="恒值",Mode=m,Duration=1,Action=StepAction.Wave};b.Steps.Insert(i,wave);Rebuild();LoadRow(rows.First(r=>r.Wave==wave));}
        void Duplicate(){if(selected==null||!ResolveDraft())return;Snapshot();if(selected.Wave!=null){int i=selected.Block.Steps.IndexOf(selected.Wave);var copy=selected.Wave.Copy();copy.Name+=" 副本";selected.Block.Steps.Insert(i+1,copy);Rebuild();LoadRow(rows.First(r=>r.Wave==copy));}else{var copy=selected.Block.Copy();copy.Name+=" 副本";document.Blocks.Insert(document.Blocks.IndexOf(selected.Block)+1,copy);Rebuild();LoadRow(rows.First(r=>r.Block==copy&&r.Wave==null));}}
        void MoveSelected(int delta)
        {
            if (cancel != null || selected == null || delta == 0 || !ResolveDraft()) return;

            var block = selected.Block;
            var wave = selected.Wave;
            int newRow;
            if (wave != null)
            {
                int from = block.Steps.IndexOf(wave), to = from + delta;
                if (to < 0 || to >= block.Steps.Count) return;
                Snapshot();
                block.Steps.RemoveAt(from);
                block.Steps.Insert(to, wave);
                newRow = rows.IndexOf(selected) + delta;
            }
            else
            {
                int from = document.Blocks.IndexOf(block), to = from + delta;
                if (to < 0 || to >= document.Blocks.Count) return;
                Snapshot();
                document.Blocks.RemoveAt(from);
                document.Blocks.Insert(to, block);
                newRow = document.Blocks.Take(to).Sum(b => b.Steps.Count + 1);
            }
            Rebuild(newRow);
            table.ScrollLine(selected, false);
        }
        void Delete(){if(selected==null||!ResolveDraft())return;Snapshot();int index=rows.IndexOf(selected);if(selected.Wave==null)document.Blocks.Remove(selected.Block);else selected.Block.Steps.Remove(selected.Wave);Rebuild(index);}
        void Undo()
        {
            if (cancel != null || undo.Count == 0 || !ResolveDraft()) return;
            document = undo.Pop();
            dirtyDocument = true;
            Rebuild(rows.IndexOf(selected));
        }
        void EditPoints(){if(selected==null||selected.Wave==null){status.Text="请选择一个波形段。";return;}if(!ResolveDraft())return;using(var dialog=new TrialPointsEditor(selected.Wave)){if(dialog.ShowDialog(this)!=DialogResult.OK)return;Snapshot();int index=rows.IndexOf(selected);selected.Block.Steps[selected.Block.Steps.IndexOf(selected.Wave)]=dialog.Result;Rebuild(index);}}
        void ImportCsv(){if(!ResolveDraft())return;using(var d=new OpenFileDialog{Filter="CSV 控制点|*.csv"}){if(d.ShowDialog(this)!=DialogResult.OK)return;try{var w=Segment.FromCsv(d.FileName,selected!=null&&selected.Wave!=null?selected.Wave.Mode:ControlMode.Current,trial:true);Snapshot();var b=selected==null?document.Blocks.LastOrDefault():selected.Block;if(b==null){b=new TrialBlock();document.Blocks.Add(b);}b.Steps.Add(w);Rebuild();LoadRow(rows.First(r=>r.Wave==w));}catch(Exception e){status.Text=e.Message;}}}
        private void OpenThermalTrial()
        {
            if (cancel != null) return;
            string reason = live.Checked ? Requirement() : "返回试验编排，选择实机发送并启用电机和模式使能。";
            using (var trial = new ThermalWindowForm(adapter, id, reason))
            {
                trial.ShowDialog(this);
                if (trial.UsedHardware) modeEnable.Checked = false;
            }
        }

        void AddSineRest(){if(!ResolveDraft())return;Snapshot();var b=new TrialBlock{Name="正弦电流＋休息",Repeat=TrialRepeat.Duration,Seconds=3600};b.Steps.Add(new Segment{Name="正弦电流",Mode=ControlMode.Current,Shape="正弦",Amplitude=.2,Frequency=.5,Duration=2});b.Steps.Add(new Segment{Name="零电流休息",Mode=ControlMode.Current,Shape="恒值",Duration=3});document.Blocks.Add(b);Rebuild();LoadRow(rows.First(r=>r.Block==b));}
        void Open(){if(!ResolveDraft())return;using(var d=new OpenFileDialog{Filter="试验 / 旧队列 XML|*.xml"}){if(d.ShowDialog(this)!=DialogResult.OK)return;try{var loaded=TrialDocument.Load(d.FileName);Snapshot();document=loaded;recipePath=d.FileName;dirtyDocument=false;Rebuild();TryCache();}catch(Exception e){status.Text=e.Message;}}}
        internal bool Save(){if(!ResolveDraft())return false;using(var d=new SaveFileDialog{Filter="试验文件 XML|*.xml",FileName=recipePath??"试验.xml"}){if(d.ShowDialog(this)!=DialogResult.OK)return false;try{document.Save(d.FileName);recipePath=d.FileName;dirtyDocument=false;TryCache();status.Text="已保存 "+Path.GetFileName(recipePath);return true;}catch(Exception e){status.Text=e.Message;return false;}}}
        async Task Run(bool all){if(cancel!=null||!ResolveDraft())return;TrialSchedule schedule;try{if(live.Checked&&Requirement()!="")throw new InvalidOperationException(Requirement());schedule=boardMode?document.CompileStream(!all):document.Compile(live.Checked,!all);}catch(Exception e){status.Text=e.Message;return;}
            bool hardware=live.Checked;
            if(hardware&&!(boardMode&&board.IsVirtual)&&!ConfirmRun(schedule))return;
            try{logPath=SettingsStore.NewLog("trial");schedule.Document.Save(logPath+".trial.xml");SettingsStore.Save(logPath+".settings.xml",SettingsStore.Current);}catch(Exception e){status.Text="无法创建运行记录："+e.Message;return;}
            lastRunFailure=null;
            workspaceRunning=true;TryCache();
            hardwareRun = hardware;
            if (hardware) latestTemperature = null;
            RunProgress discarded;while(visualPoints.TryDequeue(out discarded)){}
            runningRows=Enumerable.Range(0,rows.Count).Where(i=>rows[i].Wave!=null&&(all||rows[i].Wave.Included)).Select(i=>i+1).ToArray();
            editChart.Hide();editInspector.Hide();workColumns.SetColumnSpan(stage,2);
            runView.Start(schedule,hardware);runView.Show();runView.BringToFront();backToPreview.Show();
            cancel=new CancellationTokenSource();var token=cancel.Token;clock=Stopwatch.StartNew();
            planned=schedule.Duration;uncertainDuration=schedule.WaitsForFeedback;progress=null;
            timer.Start();UpdateControls();UpdateTemperature();status.Text="正在准备…";
            string outcome;
            try {outcome=await Task.Run(()=>{using(var writer=new StreamWriter(logPath,false,new UTF8Encoding(true),16384)){
                if (!boardMode) return QueueProgram.Execute(schedule.Waves,schedule.Plan(!hardware),false,hardware?adapter:null,id,token,clock,writer,message=>{},CaptureProgress,schedule);
                if (hardware) return H723TrialRunner.Run(board,schedule,token,clock,writer,CaptureProgress);
                using (var simulation=H723Connection.OpenVirtual(board==null?5:board.PeriodMs,false))
                    return H723TrialRunner.Run(simulation,schedule,token,clock,writer,CaptureProgress);
            }});}
            catch(Exception e){outcome="运行失败："+e.Message;}
            finally{clock.Stop();timer.Stop();cancel.Dispose();cancel=null;if(hardware)modeEnable.Checked=false;UpdateControls();UpdateElapsed();}
            if (outcome.StartsWith("中止", StringComparison.Ordinal) || outcome.StartsWith("运行失败", StringComparison.Ordinal) ||
                outcome.Contains("零电流未确认"))
                lastRunFailure=outcome;
            UpdateControls();
            status.Text="执行："+outcome.Replace("｜","\n");
            runView.End(outcome);workspaceRunning=false;TryCache();
            if(closePending){closePending=false;if(!outcome.Contains("零电流未确认"))Close();}
        }
        void Stop(){if(cancel==null)return;cancel.Cancel();if(hardwareRun&&boardMode&&board!=null){try{board.Stop();}catch(Exception error){status.Text="急停发送失败 · "+error.Message;return;}}stop.Enabled=false;status.Text="正在停止并记录收尾…";}
        void UpdateElapsed(){
            if(clock==null)return;
            RunProgress point;while(visualPoints.TryDequeue(out point))runView.Add(point,false);
            runView.UpdateClock(clock.Elapsed.TotalSeconds);
            UpdateTemperature();
            runView.RefreshViewport();
            var p=progress;
            if(p!=null&&p.Segment>0&&p.Segment<=runningRows.Length&&table.SelectedIndex!=runningRows[p.Segment-1]) {
                selecting=true;table.SelectedIndex=runningRows[p.Segment-1];selecting=false;
            }
            elapsed.Text="实际 "+SettingsStore.Time(clock.Elapsed.TotalSeconds)+" / "+(uncertainDuration?"按反馈完成":"计划 "+SettingsStore.Time(planned))+
                (p==null?(cancel!=null?" · 准备中":" · 未下发给定"):" · 第 "+p.Round+" 轮 · 步骤 "+p.Segment+" · "+SettingsStore.Time(p.SegmentTime));
            if(cancel!=null&&p!=null)status.Text=p.Notice??(live.Checked?"发送 "+p.Samples+" · 跳过 "+p.Skipped+" · 回包超时 "+p.Timeouts:"已演练 "+p.Samples+" 个给定点");
        }
        async void Export()
        {
            if (cancel != null) { status.Text = "运行结束后可导出报告或 CSV。"; return; }
            string source = logPath;
            if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
            {
                status.Text = "暂无运行记录，可先点击「演练全部」。";
                return;
            }
            using (var dialog = new SaveFileDialog {
                Filter = "试验报告 HTML|*.html|运行记录 CSV 与快照|*.csv",
                FileName = Path.GetFileNameWithoutExtension(source),
                InitialDirectory = Path.GetDirectoryName(Path.GetFullPath(source))
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                string destination = dialog.FileName;
                try
                {
                    if (dialog.FilterIndex == 1)
                    {
                        if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
                            throw new IOException("报告文件不能覆盖原始运行记录。");
                        status.Text = "正在生成试验报告…";
                        await Task.Run(() => TrialReport.Export(source, destination));
                        if (!IsDisposed) status.Text = "已导出试验报告 · " + Path.GetFileName(destination);
                    }
                    else
                    {
                        if (!string.Equals(Path.GetFullPath(source), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
                        {
                            File.Copy(source, destination, true);
                            foreach (string extension in new[] { ".trial.xml", ".settings.xml" })
                                if (File.Exists(source + extension)) File.Copy(source + extension, destination + extension, true);
                        }
                        status.Text = "已导出 CSV 及试验快照。";
                    }
                }
                catch (Exception error) { if (!IsDisposed) status.Text = "导出失败 · " + error.Message; }
            }
        }
        private void ShowEditChart()
        {
            if(cancel!=null)return;
            runView.Hide();workColumns.SetColumnSpan(stage,1);editChart.Show();editInspector.Show();backToPreview.Hide();
        }

        private static string StepDetail(Segment step)
        {
            if(step.Rest)return "Rest 零输出 · "+step.Duration.ToString("0.###")+" s";
            string mode = step.MixedPosition ? "MIT · " : "";
            if(step.BrakeTargetNm>0)mode+=step.BrakeTargetNm.ToString("0.###")+" N·m · ";
            switch(step.Action) {
                case StepAction.PositionArrival: return mode + "到位 · " + step.PositionCycles + " 周期";
                case StepAction.PositionTimed: return mode + step.PositionCycles + " 周期 · " + step.ScheduledDuration.ToString("0.##") + " s";
                case StepAction.SpeedHold: return "到速后保持";
                default: return mode + step.Shape+" · "+step.ScheduledDuration.ToString("0.###")+" s";
            }
        }

        private static Segment[] DisplayWaves(IEnumerable<Segment> waves)
        {
            var display=new List<Segment>();
            foreach(var step in waves) {
                display.AddRange(RepeatPreview(step, Math.Min(step.PositionCycles, PreviewLimit)));
            }
            return display.ToArray();
        }

        private void CheckAll(bool value)
        {
            if(cancel!=null||!ResolveDraft())return;
            if(!document.Blocks.SelectMany(b=>b.Steps).Any(w=>w.Included!=value))return;
            Snapshot();
            foreach(var step in document.Blocks.SelectMany(b=>b.Steps))step.Included=value;
            dirtyDocument=true;RefreshChecks();
        }

        private void RefreshChecks()
        {
            if(IsDisposed || cancel!=null)return;
            int selectedIndex=table.SelectedIndex;
            selecting=true;
            foreach(var row in rows)row.Included=row.Wave!=null?row.Wave.Included:row.Block.Steps.Count>0&&row.Block.Steps.All(w=>w.Included);
            table.DataSource=rows.ToArray();table.SelectedIndex=selectedIndex;
            selecting=false;
            UpdateControls();
            int count=rows.Count(row=>row.Wave!=null&&row.Included);
            status.Text="已勾选 "+count+" 段 · 「运行全部」包含所有段";
            TryCache();
        }

        private void ScheduleCache()
        {
            if(restoreWorkspace&&!selecting){cacheTimer.Stop();cacheTimer.Start();}
        }

        private void SaveWorkspace()
        {
            if(!restoreWorkspace)return;
            var saved=document.Copy();
            int rowIndex = Math.Max(0, rows.IndexOf(selected));
            if(IsDraftDirty) {
                int blockIndex = document.Blocks.IndexOf(selected.Block);
                var block=saved.Blocks[blockIndex];
                if(selected.Wave==null)groupEditor.Apply(block);
                else {
                    var draft=editor.Build();draft.Included=selected.Wave.Included;
                    block.Steps[selected.Block.Steps.IndexOf(selected.Wave)] = draft;
                }
            }
            new TrialWorkspace{Document=saved,RecipePath=recipePath,LogPath=logPath,Running=workspaceRunning,
                Row=rowIndex}.Save(workspacePath);
        }

        private void TryCache()
        {
            try { SaveWorkspace(); }
            catch(Exception error) { if(cancel==null)status.Text="自动保存未更新："+error.Message; }
        }

        private void CaptureProgress(RunProgress point)
        {
            if (point.Feedback != null) latestTemperature = point;
            progress=point;visualPoints.Enqueue(point);
            RunProgress dropped;
            while(visualPoints.Count>500)visualPoints.TryDequeue(out dropped);
        }

        private bool ConfirmRun(TrialSchedule schedule)
        {
            using(var dialog=new Form{Text="确认本次实机计划",Size=new Size(700,530),StartPosition=FormStartPosition.CenterParent,Font=Font,MinimizeBox=false,MaximizeBox=false})
            {
                var body=new StringBuilder();
                body.AppendLine("电机 "+id+" · "+schedule.Waves.Length+" 个步骤 · "+(schedule.WaitsForFeedback?"按反馈完成":"试验总时长 "+SettingsStore.Time(schedule.Duration)));
                body.AppendLine(QueueProgram.PositionReferenceHelp).AppendLine();
                foreach(var block in schedule.Document.Blocks) {
                    body.AppendLine(block.Name+" · "+(block.Repeat==TrialRepeat.Forever?"无限循环":block.Repeat==TrialRepeat.Count?block.Count+" 轮":block.Repeat==TrialRepeat.Duration?SettingsStore.Time(block.TotalSeconds):"一次"));
                    foreach(var step in block.Steps)
                    {
                        string detail = step.MixedPosition
                            ? string.Format(" · KP {0:0.###} / KD {1:0.###} / 前馈 {2:0.###} N·m", step.MixedKp, step.MixedKd, step.MixedTorque)
                            : step.Mode==ControlMode.Position||step.Mode==ControlMode.Velocity
                                ? " · 电流阈值 "+step.EffectiveCurrent.ToString("0.##")+" A" : "";
                        body.AppendLine("  "+step.Name+" · "+StepDetail(step)+detail);
                    }
                }
                if(schedule.Warnings.Length>0){body.AppendLine().AppendLine("运行提示");foreach(var warning in schedule.Warnings)body.AppendLine(warning);}
                var summary=new TextBox{Dock=DockStyle.Fill,ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,Text=body.ToString(),BackColor=Color.White};
                var actions=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=56,FlowDirection=FlowDirection.RightToLeft,Padding=new Padding(7)};
                var confirm=Btn("确认启动",()=>dialog.DialogResult=DialogResult.OK,true);
                var cancelButton=Btn("返回",()=>dialog.DialogResult=DialogResult.Cancel);
                actions.Controls.Add(confirm);actions.Controls.Add(cancelButton);dialog.Controls.Add(summary);dialog.Controls.Add(actions);
                dialog.CancelButton=cancelButton;dialog.Shown+=delegate{cancelButton.Focus();};
                return dialog.ShowDialog(this)==DialogResult.OK;
            }
        }

        protected override void Dispose(bool disposing){if(disposing){timer.Dispose();cacheTimer.Dispose();if(rowMenu!=null)rowMenu.Dispose();}base.Dispose(disposing);}
    }
}
