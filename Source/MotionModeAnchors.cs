using System;
using System.Diagnostics;
using System.Text;
using System.Threading;

namespace MotorWorkbench
{
    internal sealed class MotionModeAnchors
    {
        private ControlMode? previousMode;
        private double? positionOrigin, wavePositionOrigin, lastSentPosition;
        private bool lastSentPositionWasPair;
        private double? mixedSegmentStart;
        private int mixedSegmentIndex = -1, mixedCycle;
        private double? pairAnchor, activePairStart, positionSegmentAnchor, activePositionSegmentStart;

        public double? PositionOrigin { get { return positionOrigin; } }

        public double? OriginFor(Segment segment)
        {
            if (segment.Mode != ControlMode.Position) return null;
            return segment.IsPositionPair ? pairAnchor : wavePositionOrigin;
        }

        public void PositionSent(Segment segment, double position)
        {
            lastSentPosition = position;
            lastSentPositionWasPair = segment.IsPositionPair;
        }

        public void BeginExchange(ControlMode mode)
        {
            previousMode = mode;
        }

        public double? Prepare(Segment segment, RunSample sample, long cycle, IMotionRunChannel channel,
            WorkbenchSettings settings, LegacyMotionSafety safety, CancellationToken token, Stopwatch clock,
            Action<string> trace, StringBuilder frames, TelemetrySink sink, out bool isNewPair)
        {
            ControlMode mode = segment.Mode;
            isNewPair = false;
            double prepStart=clock.Elapsed.TotalSeconds;
            double? entryAngle=null;
            if (previousMode != mode)
            {
                token.ThrowIfCancellationRequested();
                if (previousMode.HasValue) {
                    double transitionRpm=channel.SendZeroCurrent(trace);
                    sink.Record("mode_transition", cycle, null, segment, frames.ToString(),
                        "控制量切换 "+previousMode+" → "+mode+"；零电流回包转速 "+transitionRpm.ToString("0.###")+" rpm；零电流不代表停稳");
                    frames.Clear();
                }
                if(settings.EntryAction!=MonitorAction.关闭) {
                    double rpm=channel.ReadParameter(2, trace);
                    safety.CheckEntrySpeed(rpm, trace);
                }
                if (mode == ControlMode.Position)
                {
                    channel.ReadPosition(trace, settings.ReadTimeout);
                    double angle = channel.ReadPosition(trace, settings.ReadTimeout);
                    entryAngle=angle;
                    if (!positionOrigin.HasValue)
                    {
                        positionOrigin = angle;
                        sink.Record("position_reference", cycle, null, segment, "",
                            "已读取角度基准", null, positionOrigin);
                    }
                    wavePositionOrigin = positionOrigin;
                    double firstTarget = positionOrigin.Value + sample.Target;
                    if (!segment.IsPositionPair) safety.CheckPositionEntry(angle, firstTarget, trace);

                }
            }

            if (mode == ControlMode.Position && !segment.IsPositionPair &&
                previousMode == ControlMode.Position && lastSentPositionWasPair)
            {
                // Translate the wave so its first scheduled point joins the encoded end of the pair.
                wavePositionOrigin = lastSentPosition.Value - segment.At(0);
            }
            if(segment.IsPositionPair && activePairStart!=sample.PairStart) {
                double segmentStart = sample.PlannedTime - sample.LocalTime;
                bool newSegment = !activePositionSegmentStart.HasValue ||
                    Math.Abs(activePositionSegmentStart.Value - segmentStart) > 1e-7;
                bool continuous = !newSegment && sample.PositionCycle > 1 &&
                    segment.Action == StepAction.PositionTimed && !segment.MixedPosition;
                pairAnchor = continuous
                    ? positionSegmentAnchor.Value + (sample.PositionCycle - 1) * (segment.Offset + segment.Amplitude)
                    : entryAngle ?? channel.ReadPosition(trace, settings.ControlTimeout);
                activePairStart=sample.PairStart;
                if (newSegment)
                {
                    positionSegmentAnchor = pairAnchor;
                    activePositionSegmentStart = segmentStart;
                }
                isNewPair = true;
                safety.CheckTravel(segment, pairAnchor.Value + segment.Offset - positionOrigin.Value);
                safety.CheckTravel(segment, pairAnchor.Value + segment.Offset + segment.Amplitude - positionOrigin.Value);
                sample.PreparationSeconds=clock.Elapsed.TotalSeconds-prepStart;
            }
            if (segment.IsPositionPair) sample.PlotOffset = pairAnchor.Value - positionSegmentAnchor.Value;
            if(previousMode!=mode) sample.PreparationSeconds=clock.Elapsed.TotalSeconds-prepStart;
            token.ThrowIfCancellationRequested();
            double? samplePositionOrigin = mode == ControlMode.Position
                ? (segment.IsPositionPair ? pairAnchor : wavePositionOrigin) : null;
            if (segment.MixedPosition)
            {
                double segmentStart = sample.PlannedTime - sample.LocalTime;
                bool newWindow = mixedSegmentIndex != sample.Segment || !mixedSegmentStart.HasValue ||
                    Math.Abs(mixedSegmentStart.Value - segmentStart) > 1e-7;
                if (newWindow || mixedCycle != sample.PositionCycle)
                {
                    double angle = segment.IsPositionPair ? pairAnchor.Value :
                        (entryAngle ?? channel.ReadPosition(trace, settings.ControlTimeout));
                    channel.ValidateMixedPosition(angle, segment, samplePositionOrigin.Value, sample.PositionCycle);
                    mixedSegmentStart = segmentStart;
                    mixedSegmentIndex = sample.Segment;
                    mixedCycle = sample.PositionCycle;
                    sample.PreparationSeconds = clock.Elapsed.TotalSeconds - prepStart;
                }
            }
            else mixedSegmentIndex = -1;

            return samplePositionOrigin;
        }
    }
}
