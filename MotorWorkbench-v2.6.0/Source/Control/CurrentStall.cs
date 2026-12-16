using System;

namespace MotorWorkbench
{
    // Opt-in alternative to H723 position tracking. The plan contains all tunable boundaries.
    internal sealed class CurrentStallPlan
    {
        public readonly double kt, maxA, slewAps, slipRpm, tripNm;
        public readonly ushort lockMv;

        internal CurrentStallPlan(double k,double amps,double slew,double slip,double trip,ushort mv)
        {
            if(!(k>0 && amps>0 && amps<=327.67 && slew>0 && slip>0 && trip>0 && mv>0))
                throw new ArgumentException("电流堵转需要正 Kt、抱闸电压、扭矩中止值、滑移转速、电流斜率与 0–327.67 A 内的正限流。");
            kt=k;maxA=amps;slewAps=slew;slipRpm=slip;tripNm=trip;lockMv=mv;
        }

        internal SignedTorqueController Controller()
        {
            return new SignedTorqueController(kt,maxA,slewAps);
        }
        internal void Check(BoardSample s,long delay, BoardV2Params p)
        {
            if(!BrakeCalibrationRunner.Fresh(s,delay,p))
                throw new InvalidOperationException("电流堵转需要新鲜的扭矩、转速反馈且无故障。");
            if(Math.Abs(s.SpeedMilliRpm*.001)>=slipRpm)
                throw new InvalidOperationException("达到本段滑移中止转速 "+slipRpm+" rpm");
            if(Math.Abs(s.TorqueMilliNm*.001)>=tripNm)
                throw new InvalidOperationException("达到本段双向扭矩中止值 "+tripNm+" N·m");
        }
    }

    internal sealed class CurrentStallLoop
    {
        readonly CurrentStallPlan plan;
        readonly SignedTorqueController controller;
        readonly BoardV2Params settings;
        uint? stamp;
        double command;
        internal CurrentStallLoop(CurrentStallPlan model,BoardV2Params p)
        {
            plan=model;settings=p;controller=model.Controller();
        }
        internal H723Setpoint Demand(double target,BoardSample s,long delay)
        {
            plan.Check(s,delay,settings);
            if(s.Stage!=BoardStage.LiveTrack || s.DacCommandMilliV!=plan.lockMv || s.DacAgeMs+delay>100 ||
                Math.Abs(s.DacMeasuredMilliV-plan.lockMv)>(settings.DacMismatchMilliV==0?1500:settings.DacMismatchMilliV))
                throw new InvalidOperationException("抱闸状态或指令电压已改变。");
            uint tick=unchecked(s.TickMs-s.TorqueAgeMs);
            if(stamp.HasValue)
            {
                int dt=unchecked((int)(tick-stamp.Value));
                if(dt>0)
                {
                    command=controller.Next(target,s.TorqueMilliNm*.001,.001*dt);
                    stamp=tick;
                }
            }
            else stamp=tick;
            return new H723Setpoint{Mode=H723Mode.Current,CurrentA=command,BrakeDirect=true,BrakeDirectMv=plan.lockMv};
        }
    }
}