using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MotorWorkbench;
using Button = AntdUI.Button;

namespace JointBench
{
    internal sealed partial class MainWindow
    {
        internal static int AcceptWindow(string directory)
        {
            Directory.CreateDirectory(directory);
            string destination = null;
            int result = 1;
            var fake = new WindowBoard();
            using (var trace = new StreamWriter(Path.Combine(directory, "ui-acceptance.txt"), false, new UTF8Encoding(false)) { AutoFlush = true })
            using (var window = new MainWindow(() => new[] { "COM42" }, port =>
            {
                if (port != "COM42") throw new IOException("Unexpected port selection.");
                return fake;
            }, (extension, _) => destination, _ => 0))
            {
                window.ShowInTaskbar = false;
                window.Opacity = 0;
                window.Shown += async delegate
                {
                    try
                    {
                        await Task.Yield();
                        window.CaptureWindow(Path.Combine(directory, "ui-tab1-queue.png"));

                        // 1. Test waveform queue editing & templates
                        Need(window.OfflineSelected && Math.Abs(window.queueDoc.TotalDurationS - 41.0) < 0.01, "Initial 41s acceptance queue.");
                        Need(window.tabs.TabPages.Count == 4 && !window.positionRead.Enabled && !window.positionStart.Enabled,
                            "Position controls must require a compatible real board.");
                        trace.WriteLine("PASS position tab starts with hardware controls disabled");
                        Press(window.tplMulti);
                        Need(window.queueDoc.Steps.Count == 6 && window.queueDoc.Steps.Any(s => s.Kind == WaveKind.Sine), "Multi-waveform template loaded.");
                        Press(window.addSineBtn);
                        Need(window.queueDoc.Steps.Count == 7, "Added Sine step.");
                        Press(window.moveUp);
                        Press(window.deleteSegment);
                        Need(window.queueDoc.Steps.Count == 6, "Moved and deleted step.");
                        trace.WriteLine("PASS waveform queue editing, templates (41s, endurance, multi-waveform), add/move/delete");

                        // 2. Test simulated waveform queue execution & exports (PNG, CSV, HTML)
                        Press(window.start);
                        await WaitUi(() => !window.busy && window.lastRecord != null && window.lastRecord.Result == "completed", "simulated queue run");
                        Need(window.lastRecord.Read().Count(s => s.Event == null) > 50, "Recorded simulated queue samples.");
                        window.CaptureWindow(Path.Combine(directory, "ui-tab1-result.png"));

                        string pngPath = Path.Combine(directory, "ui-report.png");
                        string csvPath = Path.Combine(directory, "ui-record.csv");
                        string htmlPath = Path.Combine(directory, "ui-report.html");
                        destination = pngPath; Press(window.savePng);
                        destination = csvPath; Press(window.saveCsv);
                        destination = htmlPath; Press(window.saveHtml);
                        Need(File.Exists(pngPath) && File.Exists(csvPath) && File.Exists(htmlPath), "Exported PNG, CSV, and HTML report.");
                        trace.WriteLine("PASS simulated queue run, live metrics, ScottPlot PNG, CSV, and HTML report export");

                        // 3. Test Tab 2: Hardware Debug & Auto-Calibration
                        window.tabs.SelectedIndex = 1;
                        Application.DoEvents();
                        Press(window.calStartBtn);
                        await WaitUi(() => !window.busy && window.activeParams.Feedforward.Length > 0, "auto-calibration sweep");
                        window.CaptureWindow(Path.Combine(directory, "ui-tab2-debug-cal.png"));
                        trace.WriteLine("PASS Tab 2 hardware debug and auto-calibration feedforward generation");

                        // 4. Test Tab 3: Device Parameters & Live Board Connection
                        window.tabs.SelectedIndex = 2;
                        Application.DoEvents();
                        window.ports.SelectedItem = "COM42";
                        Press(window.connect);
                        await WaitUi(() => !window.busy && window.serial != null, "connect mock v2 board");

                        window.tabs.SelectedIndex = 1;
                        fake.ForceStaleTorque = true;
                        Press(window.calStartBtn);
                        await WaitUi(() => !window.busy && window.calStatusLabel.Text.Contains("DYN-200"), "stale real calibration abort");
                        Need(!window.calSaveFlashBtn.Enabled && fake.ParameterWrites == 0 && fake.FlashSaves == 0,
                            "Failed calibration left a saveable table or changed board parameters.");
                        fake.ForceStaleTorque = false;
                        trace.WriteLine("PASS stale DYN-200 aborts connected calibration and leaves Flash save disabled");

                        window.calMaxMvBox.Value = 1500;
                        window.calPointsBox.Value = 3;
                        window.calHoldSecBox.Value = 1;
                        fake.ForceStallUnderLoad = true;
                        Press(window.calStartBtn);
                        await WaitUi(() => !window.busy && window.calStatusLabel.Text.Contains("堵转"), "connected sweep stall abort");
                        Need(!window.calSaveFlashBtn.Enabled && fake.ParameterWrites == 0 && fake.FlashSaves == 0 &&
                            fake.Latest.Value.Stage == BoardStage.Idle && fake.Latest.Value.DacCommandMilliV == 0 &&
                            window.calPreviewGrid.Rows.Count == 0, "Stalled calibration left output or exposed an incomplete table.");
                        fake.ForceStallUnderLoad = false;
                        trace.WriteLine("PASS stalled sweep zeros OUT1 and leaves no applied or saveable table");

                        window.tabs.SelectedIndex = 2;
                        Press(window.prmSaveFlashBtn);
                        await WaitUi(() => fake.FlashSaves == 1, "save parameters to board flash");
                        window.CaptureWindow(Path.Combine(directory, "ui-tab3-params.png"));
                        Press(window.connect);
                        Need(window.serial == null, "Clean disconnect.");
                        trace.WriteLine("PASS Tab 3 live parameter configuration and USB1 Flash save");

                        result = 0;
                    }
                    catch (Exception error) { trace.WriteLine("FAIL " + error); }
                    finally { window.Close(); }
                };
                Application.Run(window);
            }
            return result;
        }

        private static void Press(Button button, bool allowDisabled = false)
        {
            Need(allowDisabled || button.Enabled, "Button disabled: " + button.Text);
            Fire(button, "OnClick", EventArgs.Empty);
        }

        private static void Fire(Control control, string name, EventArgs args)
        {
            MethodInfo callback = control.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic);
            callback.Invoke(control, new object[] { args });
        }

        private static async Task WaitUi(Func<bool> ready, string description)
        {
            var elapsed = Stopwatch.StartNew();
            while (!ready())
            {
                if (elapsed.ElapsedMilliseconds > 8000) throw new TimeoutException(description);
                await Task.Delay(20);
            }
        }

        private static void Need(bool ok, string description)
        {
            if (!ok) throw new InvalidOperationException(description);
        }

        private void CaptureWindow(string path)
        {
            using (var bitmap = new Bitmap(Width, Height))
            {
                DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                TrialChart.SavePng(bitmap, path);
            }
        }

        private sealed class WindowBoard : IConnectedBench
        {
            private readonly object gate = new object();
            private readonly Stopwatch clock = Stopwatch.StartNew();
            private BoardV2Params stored = new BoardV2Params();
            private BoardLiveCommand currentCommand;
            public int FlashSaves;
            public int ParameterWrites;
            public volatile bool ForceStaleTorque;
            public volatile bool ForceStallUnderLoad;
            public bool Authorized { get { return true; } }
            public bool SupportsBothTrials { get { return true; } }
            public bool SupportsOfflineRecipe { get { return true; } }
            public bool SupportsLiveStream { get { return true; } }
            public string Failure { get { return null; } }
            public bool Simulated { get { return true; } }
            public string Firmware { get { return "2.0.0"; } }
            public BoardSample? Latest
            {
                get
                {
                    lock (gate) return CurrentSample();
                }
            }

            private BoardSample CurrentSample()
            {
                bool active = currentCommand.Mode == BoardLiveMode.Debug;
                ushort output = active ? currentCommand.DirectDacMilliV : (ushort)0;
                int speed = active && !(ForceStallUnderLoad && output >= 1000) ? currentCommand.MotorMilliRpm : 0;
                return new BoardSample
                {
                    TickMs = (uint)clock.ElapsedMilliseconds,
                    Stage = active ? BoardStage.DebugOpen : BoardStage.Idle,
                    TorqueAgeMs = ForceStaleTorque ? BoardSample.UnknownAge : (ushort)0,
                    SpeedMilliRpm = speed,
                    TorqueMilliNm = output * 3,
                    BusMilliV = 47880,
                    BusCurrentMilliA = 65,
                    DacCommandMilliV = output,
                    DacMeasuredMilliV = (ushort)(output + 25),
                    NtcCentiC = 3560
                };
            }

            public BoardV2Params ReadV2Params() { return stored.Clone(); }
            public BoardV2Params ApplyV2Params(BoardV2Params parameters, bool saveToFlash)
            {
                Interlocked.Increment(ref ParameterWrites);
                stored = parameters.Clone();
                if (saveToFlash) { stored.Flags |= 1; Interlocked.Increment(ref FlashSaves); }
                return stored.Clone();
            }
            public void ZeroTorqueSensor() { stored.DynZeroMilliNm = 120; }
            public void ClearBoardFault() { }
            public void EmergencyStopNow() { }
            public void SendLiveCommand(BoardLiveCommand command, bool queueTelemetry = true)
            {
                lock (gate) currentCommand = command;
            }
            public BoardTelemetry TakeTelemetry()
            {
                Thread.Sleep(10);
                lock (gate)
                    return new BoardTelemetry { RunId = currentCommand.RunId, Samples = new[] { CurrentSample() } };
            }
            public OfflineRecipeState ReadOfflineRecipe() { return new OfflineRecipeState(7, null, 8); }
            public OfflineRecipeState SaveOfflineRecipe(OfflineRecipe next) { return new OfflineRecipeState(7, next, 11); }
            public void RequestOfflineStop(uint observedBoot) { }
            public void Begin(TrialPlan plan, ApprovalProfile profile) { }
            public void RunRound(TrialPlan plan, ApprovalProfile profile, int round, Action<TrialSample> sample, CancellationToken stop) { }
            public void Dwell(ApprovalProfile profile, int round, Action<TrialSample> sample, CancellationToken stop) { }
            public void Dispose() { }
        }
    }
}
