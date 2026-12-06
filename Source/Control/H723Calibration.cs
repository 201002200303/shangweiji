using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace MotorWorkbench
{
    internal sealed class H723Calibration
    {
        public double SpeedRpm = 30, CurrentA = 2, MaxTorqueNm = 20;
        public ushort MaxMv = 5000, StepMv = 500;
        public int SettleMs = 500, SampleMs = 300;

        public FeedforwardPoint[] Measure(H723Connection board, Action<string> progress, CancellationToken cancel)
        {
            var prm = board.ReadParams();
            ushort limit = prm.DacLimitMilliV == 0 ? prm.DacRangeMilliV : prm.DacLimitMilliV;
            if (!(SpeedRpm > 0 && CurrentA > 0 && CurrentA*1000 <= prm.MotorLimitMilliA && MaxTorqueNm > 0) ||
                MaxMv == 0 || MaxMv > limit || StepMv == 0 || StepMv > MaxMv || SettleMs < 0 || SampleMs < prm.DynPollMs)
                throw new ArgumentException("检查扫描转速、电流、扭矩/电压上限、步长及采样时间。");
            var curves = new List<FeedforwardPoint>[2];
            cancel.ThrowIfCancellationRequested();
            uint owner=board.BeginRun();
            try
            {
                for (int direction=0; direction<2; direction++)
                {
                    var curve = curves[direction] = new List<FeedforwardPoint>();
                    double rpm = direction==0 ? SpeedRpm : -SpeedRpm;
                    for (int mv=0; ; mv=Math.Min(mv+StepMv,MaxMv))
                    {
                        cancel.ThrowIfCancellationRequested();
                        progress(string.Format("{0} rpm · {1} mV",rpm,mv));
                        uint measured = MeasurePoint(board,owner,prm,rpm,(ushort)mv,cancel);
                        if (mv == 0) curve.Add(new FeedforwardPoint(0,0));
                        else if (measured > curve[curve.Count-1].TorqueMilliNm)
                            curve.Add(new FeedforwardPoint(measured,(ushort)mv));
                        if (mv == MaxMv || measured >= MaxTorqueNm*1000) break;
                    }
                    if (curve.Count < 2) throw new IOException("扫点未得到递增扭矩，无法拟合。");
                }
            }
            finally { board.StopIfOwned(owner); }
            board.ConfirmIdle();
            uint top = (uint)Math.Min(MaxTorqueNm*1000, Math.Min(curves[0][curves[0].Count-1].TorqueMilliNm,
                curves[1][curves[1].Count-1].TorqueMilliNm));
            if (top < 10) throw new IOException("双向有效扭矩范围不足 11 个 mN·m 刻度。");
            var result = new FeedforwardPoint[11];
            for (int i=0;i<result.Length;i++)
            {
                uint target=(uint)Math.Round(top*i/10.0);
                result[i]=new FeedforwardPoint(target,(ushort)Math.Round((Interpolate(curves[0],target)+Interpolate(curves[1],target))*.5));
            }
            return result;
        }

        static double Interpolate(List<FeedforwardPoint> curve,uint target)
        {
            int i=1;
            while (i+1<curve.Count && target>curve[i].TorqueMilliNm) i++;
            var a=curve[i-1]; var b=curve[i];
            return a.MilliV+(target-a.TorqueMilliNm)*(double)(b.MilliV-a.MilliV)/(b.TorqueMilliNm-a.TorqueMilliNm);
        }

        uint MeasurePoint(H723Connection board,uint owner,BoardV2Params prm,double rpm,ushort mv,CancellationToken cancel)
        {
            uint? settled=null, first=null, last=null;
            double sum=0;
            int count=0;
            var clock=Stopwatch.StartNew();
            int iterations=0;
            double timeout=SettleMs + SampleMs + 12000 +
                (prm.DacSlewMilliVPerS == 0 ? 0 : MaxMv * 1000.0 / prm.DacSlewMilliVPerS);
            while ((board.FastForward ? iterations*(double)board.PeriodMs : clock.Elapsed.TotalMilliseconds)<timeout)
            {
                cancel.ThrowIfCancellationRequested();
                board.SendDebug(owner,rpm,CurrentA,mv);
                iterations++;
                var latest=board.Latest;
                if (latest.HasValue)
                {
                    var s=latest.Value;
                    if (s.Stage == BoardStage.Complete || s.Fault != BoardFault.None) throw new IOException("板卡已停止扫点。");
                    bool ready=s.Stage==BoardStage.DebugOpen && s.DacCommandMilliV==mv && s.MotorAgeMs<=prm.MotorMaxAgeMs &&
                        Math.Sign(s.SpeedMilliRpm)==Math.Sign(rpm) && Math.Abs(s.SpeedMilliRpm-rpm*1000)<=Math.Max(1000,Math.Abs(rpm)*200);
                    if (!ready) { settled=first=last=null; count=0; sum=0; }
                    else
                    {
                        if (!settled.HasValue) settled=s.TickMs;
                        uint tick=unchecked(s.TickMs-s.TorqueAgeMs);
                        uint age=unchecked(tick-settled.Value);
                        if (s.TorqueAgeMs<=prm.TorqueMaxAgeMs && age<int.MaxValue && age>=SettleMs &&
                            (!last.HasValue || (int)unchecked(tick-last.Value)>0))
                        {
                            if (!first.HasValue) first=tick;
                            last=tick; count++;
                            sum+=Math.Abs((double)s.TorqueMilliNm);
                            if (unchecked(tick-first.Value)>=SampleMs && count>=2) return checked((uint)Math.Round(sum/count));
                        }
                    }
                }
                if (!board.FastForward && cancel.WaitHandle.WaitOne(board.PeriodMs)) cancel.ThrowIfCancellationRequested();
            }
            throw new TimeoutException("未在本档采集到足够的同向稳态扭矩样本。");
        }
    }
}
