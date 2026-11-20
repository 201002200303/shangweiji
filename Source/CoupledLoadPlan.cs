using System;
using System.Xml.Linq;

namespace MotorWorkbench
{
    internal sealed class CoupledSafetyLimits
    {
        public readonly double SensorRangeNm, CoupledMaxTorqueNm, OverloadTripNm;

        public CoupledSafetyLimits(double sensorRangeNm, double coupledMaxTorqueNm, double overloadTripNm)
        {
            if (!TrialDocument.Finite(sensorRangeNm) || !TrialDocument.Finite(coupledMaxTorqueNm) ||
                !TrialDocument.Finite(overloadTripNm) || coupledMaxTorqueNm <= 0 ||
                coupledMaxTorqueNm >= overloadTripNm || overloadTripNm > sensorRangeNm)
                throw new ArgumentException("协同安全限值必须满足 0 < 目标上限 < 过载阈值 ≤ 传感器量程。");
            SensorRangeNm = sensorRangeNm;
            CoupledMaxTorqueNm = coupledMaxTorqueNm;
            OverloadTripNm = overloadTripNm;
        }

        internal XElement ToXml()
        {
            return new XElement("coupledSafety", new XAttribute("sensorRangeNm", SensorRangeNm),
                new XAttribute("coupledMaxTorqueNm", CoupledMaxTorqueNm), new XAttribute("overloadTripNm", OverloadTripNm));
        }

        internal static CoupledSafetyLimits FromXml(XElement element)
        {
            double? range = (double?)element.Attribute("sensorRangeNm");
            double? maximum = (double?)element.Attribute("coupledMaxTorqueNm");
            double? trip = (double?)element.Attribute("overloadTripNm");
            if (!range.HasValue || !maximum.HasValue || !trip.HasValue)
                throw new FormatException("协同安全限值缺少量程、目标上限或过载阈值。");
            return new CoupledSafetyLimits(range.Value, maximum.Value, trip.Value);
        }
    }

    internal sealed class CoupledLoadPlan
    {
        internal const string BoardModeRequired = "含协同负载的试验需要主控板模式。";
        private const string HoldStart = "BothStable";
        public readonly double TargetTorqueNm, RampNmPerSecond;

        public CoupledLoadPlan(double targetTorqueNm, double rampNmPerSecond)
        {
            if (!TrialDocument.Finite(targetTorqueNm) || targetTorqueNm <= 0 ||
                !TrialDocument.Finite(rampNmPerSecond) || rampNmPerSecond <= 0)
                throw new ArgumentException("协同负载的目标扭矩与加载斜率必须为有限正数。");
            TargetTorqueNm = targetTorqueNm;
            RampNmPerSecond = rampNmPerSecond;
        }

        public void Validate(Segment segment, CoupledSafetyLimits limits)
        {
            if (limits == null) throw new ArgumentException("协同负载需要独立的量程、目标上限和过载保护配置。");
            if (TargetTorqueNm > limits.CoupledMaxTorqueNm)
                throw new ArgumentException(segment.Name + " 的外部目标扭矩超过协同配置上限。");
            if (segment.Mode != ControlMode.Velocity || segment.Shape != "恒值" || segment.Offset == 0 || segment.JoinPrevious)
                throw new ArgumentException(segment.Name + " 的协同负载需要独立、非零的恒定转速目标。");
        }

        internal XElement ToXml()
        {
            return new XElement("coupledLoad", new XAttribute("targetTorqueNm", TargetTorqueNm),
                new XAttribute("rampNmPerSecond", RampNmPerSecond), new XAttribute("holdStart", HoldStart));
        }

        internal static CoupledLoadPlan FromXml(XElement element)
        {
            if ((string)element.Attribute("holdStart") != HoldStart)
                throw new FormatException("协同保持必须在转速和外部扭矩同时稳定达标后计时。");
            double? target = (double?)element.Attribute("targetTorqueNm");
            double? ramp = (double?)element.Attribute("rampNmPerSecond");
            if (!target.HasValue || !ramp.HasValue) throw new FormatException("协同负载缺少目标扭矩或加载斜率。");
            return new CoupledLoadPlan(target.Value, ramp.Value);
        }
    }
}
