using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using Microsoft.VisualBasic.FileIO;

namespace MotorWorkbench
{
    internal static class TrialReport
    {
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        public static void Export(string log, string destination)
        {
            string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                WriteReport(log, temporary);
                if (File.Exists(destination)) File.Replace(temporary, destination, null);
                else File.Move(temporary, destination);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        private static void WriteReport(string log, string destination)
        {
            using (var csv = new TextFieldParser(log, Encoding.UTF8))
            using (var output = new StreamWriter(destination, false, new UTF8Encoding(false)))
            {
                csv.SetDelimiters(",");
                csv.TrimWhiteSpace = false;
                var columns = csv.ReadFields();
                if (columns == null) throw new InvalidDataException("运行记录为空。");
                var index = columns.Select((name, i) => new { name, i }).ToDictionary(item => item.name, item => item.i);
                output.WriteLine("<!doctype html><html lang='zh-CN'><meta charset='utf-8'><title>MotorWorkbench 试验报告</title>" +
                    "<style>body{font:16px system-ui,sans-serif;color:#172238;max-width:1040px;margin:2rem auto;padding:0 1rem}section{border-top:1px solid #ccd5df;padding:1rem 0;break-inside:avoid}svg{width:100%;height:auto}p{line-height:1.55}</style>" +
                    "<h1>MotorWorkbench 试验报告</h1><p>" + Html(Path.GetFileName(log)) + "</p>" +
                    "<p>蓝线为下发给定，离线时为计划给定。绿线为反馈。误差 = 反馈 − 下发给定。横轴为运行实际时间（秒）。缺测点不计入误差。</p>");
                var segments = new Dictionary<string, SegmentReport>();
                var ordered = new List<SegmentReport>();
                var run = new SampleCounts();
                string outcome = null, execution = null, tracking = null, stop = null, previousSection = null;
                bool live = false, hasDispatch = index.ContainsKey("dispatch_elapsed_s");
                bool boardRun = index.ContainsKey("board_stage"), simulated = false;
                var instruments = new List<InstrumentSample>();
                long sampleIndex = 0, stride = 1;
                while (!csv.EndOfData)
                {
                    var row = csv.ReadFields();
                    Func<string, string> read = name =>
                    {
                        int column;
                        return row != null && index.TryGetValue(name, out column) && column < row.Length ? row[column] : "";
                    };
                    string entry = read("event");
                    simulated |= read("run_type") == "virtual";
                    live |= simulated || read("run_type") == "live";
                    if (entry == "end") outcome = read("message");
                    if (entry == "execution_result") execution = read("message");
                    if (entry == "tracking_result") tracking = read("message");
                    if (entry == "stop_result") stop = read("message");
                    if (entry != "sample" && entry != "terminal" && entry != "position_checkpoint" &&
                        entry != "reply_timeout" && entry != "position_timeout" &&
                        entry != "current_feedback_timeout" && entry != "current_feedback_invalid" && entry != "skipped_late") continue;
                    if (boardRun && sampleIndex++ % stride == 0)
                    {
                        var values = InstrumentSample.Columns.Select(name => Number(read(name))).ToArray();
                        values[5] /= 1000.0;
                        instruments.Add(new InstrumentSample { Seconds = Number(read("dispatch_elapsed_s")) ?? Number(read("elapsed_s")) ?? 0, Values = values });
                        if (instruments.Count >= 20000)
                        {
                            instruments = instruments.Where((point, i) => i % 2 == 0).ToList();
                            stride *= 2;
                        }
                    }
                    string key = read("segment") + "/" + read("control");
                    string section = key + "/" + read("group_iteration") + "/" + read("round");
                    SegmentReport segment;
                    if (!segments.TryGetValue(key, out segment))
                    {
                        segment = new SegmentReport(read, index.ContainsKey("query_phase_current_a"), boardRun);
                        segments.Add(key, segment);
                        ordered.Add(segment);
                    }
                    if (section != previousSection) segment.StartOccurrence();
                    previousSection = section;
                    bool sent = (simulated || read("run_type") == "live") &&
                        (hasDispatch && !boardRun ? Number(read("dispatch_elapsed_s")).HasValue : Number(read("sent_target")).HasValue);
                    bool hasTracking = read("control") != "Torque";
                    bool measured = hasTracking && Number(read("measured_value")).HasValue;
                    run.Add(entry, sent, measured, hasTracking);
                    segment.Add(read, entry, sent, measured, !index.ContainsKey("sent_target"));
                }
                output.WriteLine("<h2>运行结果</h2>");
                if (execution != null) output.WriteLine("<p>执行：" + Html(execution) + "</p>");
                if (tracking != null) output.WriteLine("<p>跟踪：" + Html(tracking) + "</p>");
                if (stop != null) output.WriteLine("<p>收尾：" + Html(stop) + "</p>");
                if (outcome == null || execution == null || tracking == null || stop == null)
                    output.WriteLine("<p>" + Html(outcome ?? "记录缺少结束事件") + "</p>");
                if (boardRun) output.WriteLine("<p>主控板遥测 · " + run.Total + " 点</p>");
                else if (live) run.Write(output);
                else output.WriteLine("<p>离线演练 · 记录 " + run.Total + " 个计划点</p>");
                if (simulated) output.WriteLine("<p>虚拟板卡 · 模拟反馈</p>");
                InstrumentPlot.WriteHtml(output, instruments);
                foreach (var item in ordered) item.Write(output);
                if (ordered.Count == 0) output.WriteLine("<p>没有可绘制的运行样本。</p>");
                output.WriteLine("</html>");
            }
        }

        private static double? Number(string value)
        {
            double result;
            return double.TryParse(value, NumberStyles.Float, Invariant, out result) &&
                !double.IsNaN(result) && !double.IsInfinity(result) ? (double?)result : null;
        }

        private static string Format(double value) { return value.ToString("0.###", Invariant); }
        private static string Html(string value) { return WebUtility.HtmlEncode(value); }

        private sealed class SampleCounts
        {
            public long Total, Sent, Eligible, Valid, Late, Replies, Angles, Current;

            public void Add(string entry, bool sent, bool measured, bool hasTracking)
            {
                Total++;
                if (sent)
                {
                    Sent++;
                    if (hasTracking) Eligible++;
                    if (measured) Valid++;
                }
                if (entry == "skipped_late") Late++;
                if (entry == "reply_timeout") Replies++;
                if (entry == "position_timeout") Angles++;
                if (entry == "current_feedback_timeout") Current++;
            }

            public void Write(TextWriter output)
            {
                output.WriteLine("<p>已下发 " + Sent + " / 记录 " + Total + " 点 · 未下发 " + (Total-Sent) +
                    " · 迟到跳点 " + Late + " · 控制回包超时 " + Replies + " · 累计角度超时 " + Angles +
                    (Current > 0 ? " · 电流反馈超时 " + Current : "") + "</p>");
                if (Eligible > 0)
                    output.WriteLine("<p>有效反馈 " + Valid + " / " + Eligible + "（" + Format(100.0 * Valid / Eligible) + "%）</p>");
            }
        }

        private sealed class DispatchIntervals
        {
            private const int LastBin = 1000;
            private readonly long[] counts = new long[LastBin+1];
            private double? previous;
            private long count;
            private double max;

            public void StartOccurrence() { previous = null; }

            public void Add(double time)
            {
                if (previous.HasValue && time >= previous.Value)
                {
                    double ms = (time - previous.Value) * 1000;
                    counts[(int)Math.Min(LastBin, Math.Round(ms * 10))]++;
                    count++;
                    max = Math.Max(max, ms);
                }
                previous = time;
            }

            private string Percentile(double fraction)
            {
                long rank = (long)Math.Ceiling(count * fraction), seen = 0;
                for (int i = 0; i < LastBin; i++)
                    if ((seen += counts[i]) >= rank) return Format(i / 10.0) + " ms";
                return "≥100 ms";
            }

            public void Write(TextWriter output)
            {
                if (count > 0)
                    output.WriteLine("<p>实际发送间隔 · 中位数 " + Percentile(.5) + " · P95 " +
                        Percentile(.95) + " · 最大 " + Format(max) + " ms（段内 " + count +
                        " 个间隔，分位数按 0.1 ms 计）</p>");
            }
        }

        private sealed class SegmentReport
        {
            private readonly string title, mode, unit, positionMode;
            private readonly string mixedParameters, commandPeriod;
            private double? peakPhaseCurrent;
            private bool type1Current, type3Current, queriedCurrent;
            private long queryCount;
            private double queryLow = double.PositiveInfinity, queryHigh = double.NegativeInfinity;
            private long pairedCurrentCount;
            private double pairedCurrentDifference, pairedCurrentMax, pairedReceiveDelay;
            private readonly bool live;
            private readonly SampleCounts counts = new SampleCounts();
            private readonly DispatchIntervals intervals = new DispatchIntervals();
            private readonly List<Point> points = new List<Point>();
            private readonly CurrentTrend currentTrend;
            private long occurrences, chartSamples, errorCount, stride = 1;
            private double sum, max, maxTime, low = double.PositiveInfinity, high = double.NegativeInfinity;
            private double chartMinV = double.PositiveInfinity, chartMaxV = double.NegativeInfinity, chartMinT, chartMaxT;
            private double? speedAtMaxError;
            private double firstTime, lastTime;
            private Point lastPoint;
            private bool targetGap, measuredGap;
            private readonly bool boardRun, torqueTrack;
            private readonly SegmentReport external;
            private string finalBoardStage, finalBoardFault;
            private bool unloadingSeen;

            public SegmentReport(Func<string, string> read, bool queriedCurrent, bool boardRun, bool torqueTrack = false)
            {
                this.queriedCurrent = queriedCurrent;
                title = read("group") + " · 段 " + read("segment") + " · " + read("name");
                this.torqueTrack = torqueTrack;
                this.boardRun = boardRun;
                mode = torqueTrack ? "ExternalTorque" : read("control");
                unit = torqueTrack ? "N·m" : read("unit");
                positionMode = read("position_mode");
                commandPeriod = read("command_period_ms");
                if (positionMode == "mixed")
                    mixedParameters = "KP " + read("mixed_kp") + " · KD " + read("mixed_kd") +
                        " · 前馈扭矩 " + read("mixed_feedforward_nm") + " N·m";
                live = read("run_type") == "live" || read("run_type") == "virtual";
                if (live && !boardRun && (mode == "Current" || mode == "Velocity")) currentTrend = new CurrentTrend();
                if (boardRun && !torqueTrack) external = new SegmentReport(read, false, true, true);
            }

            public void StartOccurrence()
            {
                occurrences++;
                intervals.StartOccurrence();
                if (external != null) external.StartOccurrence();
            }

            public void Add(Func<string, string> read, string entry, bool sent, bool hasMeasured, bool legacy)
            {
                string boardStage = read("board_stage");
                if (external != null)
                {
                    finalBoardStage = boardStage;
                    finalBoardFault = read("board_fault");
                    unloadingSeen |= boardStage == "Unloading";
                    external.Add(read, entry, true, Number(read("external_torque_nm")).HasValue, false);
                }
                double? dispatch = Number(read("dispatch_elapsed_s"));
                double time = dispatch ?? Number(read("elapsed_s")) ?? 0;
                double? target = live ? (sent ? Number(read("sent_target")) : null) : Number(read("target"));
                // Earlier CSVs used the planned value for dispatched samples.
                if (legacy && live && sent)
                    target = Number(read("target"));
                double? measured = live && sent && hasMeasured ? Number(read("measured_value")) : null;
                double? error = measured.HasValue && target.HasValue ? Number(read("tracking_error")) ?? (measured - target) : null;
                if (torqueTrack)
                {
                    target = boardStage == "LiveTrack" || boardStage == "Loading" || boardStage == "Holding" ? Number(read("external_torque_target_nm")) : 0;
                    measured = Number(read("external_torque_nm"));
                    error = (boardStage == "Holding" || boardStage == "LiveTrack") && measured.HasValue && target.HasValue
                        ? (double?)(Math.Abs(measured.Value) - target.Value) : null;
                }
                else if (boardRun && (boardStage == "Stopping" || boardStage == "Complete" || boardStage == "FaultLatched"))
                {
                    target = 0;
                    error = null;
                }
                counts.Add(entry, sent, hasMeasured, mode != "Torque");
                if (sent && dispatch.HasValue) intervals.Add(dispatch.Value);
                double? current = Number(read("feedback_phase_current_a"));
                if (current.HasValue)
                    peakPhaseCurrent = Math.Max(peakPhaseCurrent ?? 0, Math.Abs(current.Value));
                type1Current |= read("current_feedback_source") == "type1";
                type3Current |= read("current_feedback_source") == "type3";
                double? queryCurrent = Number(read("query_phase_current_a"));
                if (queryCurrent.HasValue)
                {
                    queryCount++;
                    queryLow = Math.Min(queryLow, queryCurrent.Value);
                    queryHigh = Math.Max(queryHigh, queryCurrent.Value);
                    double? replyTime = Number(read("control_reply_elapsed_s"));
                    double? queryTime = Number(read("current_query_elapsed_s"));
                    if (mode == "Current" && current.HasValue && replyTime.HasValue && queryTime >= replyTime)
                    {
                        double difference = Math.Abs(current.Value - queryCurrent.Value);
                        pairedCurrentCount++;
                        pairedCurrentDifference += difference;
                        pairedCurrentMax = Math.Max(pairedCurrentMax, difference);
                        pairedReceiveDelay += (queryTime.Value - replyTime.Value) * 1000;
                    }
                }
                if (error.HasValue)
                {
                    double absolute = Math.Abs(error.Value);
                    sum += absolute;
                    if (errorCount++ == 0 || absolute > max)
                    {
                        max = absolute;
                        maxTime = Number(read("measurement_elapsed_s")) ?? time;
                        speedAtMaxError = Number(read("feedback_rpm"));
                    }
                }
                if (occurrences > 1) return;
                double offset = Number(read("plot_offset")) ?? 0;
                target += offset;
                measured += offset;
                if (chartSamples++ == 0) firstTime = time;
                double sampleTime = torqueTrack ? time : Number(read("measurement_elapsed_s")) ?? time;
                lastTime = Math.Max(lastTime, sampleTime);
                Include(target);
                Include(measured);
                double? extremumValue = live && mode != "Torque" ? measured : target;
                if (extremumValue.HasValue)
                {
                    double extremumTime = live && mode != "Torque" ? sampleTime : time;
                    if (extremumValue.Value < chartMinV) { chartMinV = extremumValue.Value; chartMinT = extremumTime; }
                    if (extremumValue.Value > chartMaxV) { chartMaxV = extremumValue.Value; chartMaxT = extremumTime; }
                }
                if (currentTrend != null)
                    currentTrend.Add(Number(read("measurement_elapsed_s")) ?? time, measured);
                targetGap |= !target.HasValue || entry == "skipped_late";
                measuredGap |= !measured.HasValue;
                lastPoint = new Point { Time = time, MeasuredTime = sampleTime,
                    Target = target, Measured = measured, TargetGap = targetGap, MeasuredGap = measuredGap };
                if ((chartSamples - 1) % stride != 0) return;
                points.Add(lastPoint);
                targetGap = measuredGap = false;
                if (points.Count < 1600) return;
                for (int i = 1; i < points.Count / 2; i++)
                {
                    Point point = points[i * 2], removed = points[i * 2 - 1];
                    point.TargetGap |= removed.TargetGap;
                    point.MeasuredGap |= removed.MeasuredGap;
                    points[i] = point;
                }
                var tail = points[points.Count - 1];
                targetGap = tail.TargetGap;
                measuredGap = tail.MeasuredGap;
                points.RemoveRange(points.Count / 2, points.Count / 2);
                stride *= 2;
            }

            private void Include(double? value)
            {
                if (!value.HasValue) return;
                low = Math.Min(low, value.Value);
                high = Math.Max(high, value.Value);
            }

            public void Write(TextWriter output)
            {
                output.WriteLine("<section><h2>" + Html(title) + "</h2>");
                double? period = Number(commandPeriod);
                if (period > 0) output.WriteLine("<p>计划给定间隔 " + Format(period.Value) + " ms</p>");
                if (live) intervals.Write(output);
                if (positionMode == "servo") output.WriteLine("<p>伺服位置</p>");
                if (positionMode == "mixed")
                    output.WriteLine("<p>力位混控 · " + Html(mixedParameters) + "</p>");
                string currentReply = type3Current ? (type1Current ? "类型 1 / 3" : "类型 3") : "类型 1";
                if (peakPhaseCurrent.HasValue)
                    output.WriteLine("<p>" + (boardRun ? "主控板遥测" : currentReply + " 回包") + " · 上报相电流绝对峰值 " + Format(peakPhaseCurrent.Value) + " A</p>");
                if (mode == "Current" && (type1Current || type3Current))
                    output.WriteLine("<p>相电流曲线与跟踪误差使用" + currentReply + "控制回包。</p>");
                else if (mode == "Current" && boardRun) output.WriteLine("<p>相电流与误差使用板卡遥测。</p>");
                else if (mode == "Current" && live)
                    output.WriteLine(queriedCurrent ? "<p>类型 1 相电流未采集。</p>" : "<p>旧记录的相电流来源以原始 CSV 为准。</p>");
                if (mode == "Velocity" && live)
                    output.WriteLine(boardRun ? "<p>转速曲线使用主控板遥测。</p>" : "<p>转速曲线与误差使用" + currentReply + "控制回包。</p>");
                if (queryCount > 0)
                    output.WriteLine("<p>E0/03 独立查询 · " + queryCount + " 点 · " + Format(queryLow) + " 至 " +
                        Format(queryHigh) + " A · 逐点数值和时间见 CSV。</p>");
                else if (mode == "Current" && live && !boardRun && queriedCurrent)
                    output.WriteLine("<p>E0/03 独立查询 · 0 点 · 本段无查询样本。</p>");
                if (pairedCurrentCount > 0)
                    output.WriteLine("<p>同拍回包与查询 · " + pairedCurrentCount + " 对 · 平均绝对差 " +
                        Format(pairedCurrentDifference / pairedCurrentCount) + " A · 最大绝对差 " +
                        Format(pairedCurrentMax) + " A · 平均接收间隔 " + Format(pairedReceiveDelay / pairedCurrentCount) + " ms</p>");
                if (errorCount > 0)
                    output.WriteLine("<p>平均绝对误差 " + Format(sum / errorCount) + " " + Html(unit) +
                        " · 最大绝对误差 " + Format(max) + " " + Html(unit) + "（运行 " + Format(maxTime) + " s" +
                        (mode == "Current" && speedAtMaxError.HasValue ? "，回包转速 " + Format(speedAtMaxError.Value) + " rpm" : "") +
                        "）</p>");
                if (!live) output.WriteLine("<p>离线演练 · 无实测</p>");
                else
                {
                    counts.Write(output);
                    if (mode == "Torque") output.WriteLine(boardRun ? "<p>电机侧力矩为下发给定。制动端 DYN-200 测量见下图。</p>" : "<p>轴端扭矩未采集</p>");
                    else if (errorCount == 0) output.WriteLine("<p>无可计算误差。</p>");
                }
                if (occurrences > 1)
                    output.WriteLine("<p>统计包含本段全部 " + occurrences + " 次执行，曲线展示第一次，全部逐点数据见 CSV。</p>");
                if (stride > 1) output.WriteLine("<p>图表按时间抽样显示，误差统计使用全部有效点。</p>");
                if (!double.IsInfinity(low))
                {
                    if ((chartSamples - 1) % stride != 0) points.Add(lastPoint);
                    if (currentTrend != null && currentTrend.Buckets.Count > 0)
                    {
                        output.WriteLine("<p>绿线为" + (currentTrend.Combined ? "分窗均值（长时合并）" : "每 50 ms 均值") +
                            "，淡线为各窗原始最小至最大。上面的误差统计使用原始反馈。</p>");
                        WriteChart(output, true);
                        output.WriteLine("<details><summary>查看原始反馈曲线" + (stride > 1 ? "（抽样显示）" : "") + "</summary>");
                        WriteChart(output, false);
                        output.WriteLine("</details>");
                    }
                    else WriteChart(output, false);
                }
                if (external != null)
                {
                    BoardStage final;
                    string stage = Enum.TryParse(finalBoardStage, out final) ? BoardStageText.Name(final) : finalBoardStage;
                    output.WriteLine("<h3>外部实测扭矩 (N·m)</h3><p>卸载状态 " +
                        Html(final == BoardStage.Complete ? "已卸载并停稳" : (unloadingSeen ? "已进入卸载 · " : "") + stage) +
                        (finalBoardFault == "None" ? "" : " · " + Html(finalBoardFault)) + "</p>");
                    external.WriteTorque(output);
                }
                output.WriteLine("</section>");
            }

            private void WriteTorque(TextWriter output)
            {
                output.WriteLine("<p>蓝线为计划负载幅值，绿线为带符号实测扭矩。幅值偏差统计使用保持或流式跟踪阶段的有效反馈。</p>");
                if (errorCount > 0) output.WriteLine("<p>平均绝对幅值偏差 " + Format(sum / errorCount) + " N·m · 最大 " + Format(max) + " N·m</p>");
                else output.WriteLine("<p>保持阶段无有效扭矩样本。</p>");
                if (chartSamples > 0 && !double.IsInfinity(low))
                {
                    if ((chartSamples - 1) % stride != 0) points.Add(lastPoint);
                    WriteChart(output, false);
                }
            }

            private void WriteChart(TextWriter output, bool trend)
            {
                string yLabel = (torqueTrack ? "外部扭矩" : mode == "Torque" ? "电机扭矩" : mode == "Current" ? "相电流" : mode == "Position" ? "位置" : "转速") + " (" + unit + ")";
                string extremaColor = live && mode != "Torque" ? "#187346" : "#1d60c0";
                bool hasExtrema = !double.IsInfinity(chartMinV);
                bool flatExtrema = hasExtrema && Math.Abs(chartMaxV - chartMinV) < 1e-9;
                double maxPy = hasExtrema ? Y(chartMaxV) : -999, minPy = hasExtrema ? Y(chartMinV) : -999;

                double[] yTicks = high == low ? new[] { low } : ChartScale.NiceTicks(low, high, 5);
                int maxChars = hasExtrema ? Math.Max(Format(chartMaxV).Length, flatExtrema ? 1 : Format(chartMinV).Length) : 1;
                foreach (double v in yTicks)
                {
                    double py = Y(v);
                    if (py < 21 || py > 185) continue;
                    bool nearBadge = hasExtrema && (Math.Abs(py - maxPy) < 14 || (!flatExtrema && Math.Abs(py - minPy) < 14));
                    if (!nearBadge) maxChars = Math.Max(maxChars, Format(v).Length);
                }
                double titleX = Math.Max(12, 80 - maxChars * 6.5 - 20);
                output.WriteLine("<svg viewBox='0 0 820 228' role='img' aria-label='给定与反馈曲线'>" +
                    "<text x='" + Format(titleX) + "' y='103.5' text-anchor='middle' font-size='11' fill='#4b5c74' transform='rotate(-90 " + Format(titleX) + " 103.5)'>" + Html(yLabel) + "</text>");
                if (hasExtrema)
                {
                    string summary = flatExtrema
                        ? "极值 " + Format(chartMaxV) + " " + unit
                        : "最大 " + Format(chartMaxV) + " " + unit + " (" + Format(chartMaxT) + "s) · 最小 " + Format(chartMinV) + " " + unit + " (" + Format(chartMinT) + "s)";
                    output.WriteLine("<text x='805' y='14' text-anchor='end' font-size='11' fill='#5f6e82'>" + Html(summary) + "</text>");
                }
                foreach (double v in yTicks)
                {
                    double py = Y(v);
                    if (py < 21 || py > 185) continue;
                    output.WriteLine("<line x1='80' y1='" + Format(py) + "' x2='805' y2='" + Format(py) + "' stroke='#eef2f7'/>");
                    bool nearBadge = hasExtrema && (Math.Abs(py - maxPy) < 14 || (!flatExtrema && Math.Abs(py - minPy) < 14));
                    if (!nearBadge)
                        output.WriteLine("<text x='74' y='" + Format(py + 4) + "' text-anchor='end' font-size='11' fill='#5f6e82'>" + Format(v) + "</text>");
                }
                if (lastTime > firstTime + 1e-9)
                    output.WriteLine("<line x1='442.5' y1='24' x2='442.5' y2='183' stroke='#eef2f7'/>" +
                        "<text x='442.5' y='200' text-anchor='middle' font-size='11' fill='#5f6e82'>" + Format((firstTime + lastTime) / 2) + "</text>");
                output.WriteLine("<path d='M80 24V183H805' fill='none' stroke='#8391a4'/>" +
                    "<text x='80' y='200' font-size='11' fill='#5f6e82'>" + Format(firstTime) + "</text>" +
                    "<text x='805' y='200' text-anchor='end' font-size='11' fill='#5f6e82'>" + Format(lastTime) + "</text>" +
                    "<text x='442.5' y='219' text-anchor='middle' font-size='11' fill='#4b5c74'>时间 (s)</text>");
                if (trend) DrawTrend(output);
                Draw(output, false, "#1d60c0");
                if (!trend) Draw(output, true, "#187346");
                if (hasExtrema) WriteExtrema(output, extremaColor, flatExtrema);
                output.WriteLine("</svg>");
            }

            private void WriteExtrema(TextWriter output, string color, bool flat)
            {
                double[][] pts = flat
                    ? new[] { new[] { chartMaxT, chartMaxV } }
                    : new[] { new[] { chartMaxT, chartMaxV }, new[] { chartMinT, chartMinV } }.OrderBy(p => Y(p[1])).ToArray();
                double lastBy = -999;
                foreach (var pt in pts)
                {
                    double px = X(pt[0]), py = Y(pt[1]);
                    double by = Math.Max(16, Math.Min(170, py - 8));
                    if (by < lastBy + 18) by = lastBy + 18;
                    lastBy = by;
                    output.WriteLine(
                        "<line x1='80' y1='" + Format(py) + "' x2='" + Format(px) + "' y2='" + Format(py) +
                        "' stroke='" + color + "' stroke-opacity='.55' stroke-dasharray='4 3'/>" +
                        "<circle cx='" + Format(px) + "' cy='" + Format(py) + "' r='3.5' fill='#fff' stroke='" + color + "' stroke-width='1.8'/>" +
                        "<rect x='23' y='" + Format(by) + "' width='50' height='16' rx='2' fill='#f0f6ff' stroke='" + color + "' stroke-opacity='.6'/>" +
                        "<text x='70' y='" + Format(by + 12) + "' text-anchor='end' font-size='11' fill='" + color + "'>" + Format(pt[1]) + "</text>");
                }
            }

            private double X(double time) { return 80 + 725 * (time - firstTime) / Math.Max(.001, lastTime - firstTime); }
            private double Y(double value) { return high == low ? 100 : 183 - 159 * (value - low) / (high - low); }

            private void DrawTrend(TextWriter output)
            {
                var range = new StringBuilder();
                var average = new StringBuilder();
                bool connected = false;
                foreach (var bucket in currentTrend.Buckets)
                {
                    string x = Format(X(bucket.Time));
                    range.Append('M').Append(x).Append(' ').Append(Format(Y(bucket.Low))).Append('V').Append(Format(Y(bucket.High)));
                    bool join = connected && !bucket.GapBefore && !bucket.ContainsGap;
                    average.Append(join ? 'L' : 'M').Append(x).Append(' ').Append(Format(Y(bucket.Average)));
                    if (!join) average.Append("l0.01 0");
                    connected = !bucket.ContainsGap;
                }
                output.WriteLine("<path fill='none' stroke='#187346' stroke-opacity='.28' d='" + range + "'/>");
                output.WriteLine("<path fill='none' stroke='#187346' stroke-width='2' stroke-linecap='round' d='" + average + "'/>");
            }

            private void Draw(TextWriter output, bool measured, string color)
            {
                var path = new StringBuilder();
                bool connected = false;
                foreach (var point in points)
                {
                    double? value = measured ? point.Measured : point.Target;
                    if (!value.HasValue) { connected = false; continue; }
                    double time = measured ? point.MeasuredTime : point.Time;
                    double x = X(time);
                    double y = Y(value.Value);
                    bool gap = measured ? point.MeasuredGap : point.TargetGap;
                    path.Append(connected && !gap ? 'L' : 'M').Append(Format(x)).Append(' ').Append(Format(y));
                    if (!connected || gap) path.Append("l0.01 0");
                    connected = true;
                }
                if (path.Length > 0) output.WriteLine("<path fill='none' stroke='" + color +
                    "' stroke-width='2.2' stroke-linecap='round' d='" + path + "'/>");
            }
        }

        private struct Point
        {
            public double Time, MeasuredTime;
            public double? Target, Measured;
            public bool TargetGap, MeasuredGap;
        }
    }
}
