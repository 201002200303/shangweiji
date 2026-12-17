using System;
using System.Collections.Generic;
using System.Linq;
using Request = MotorWorkbench.ModernRequest;

namespace MotorWorkbench
{
    // Access from the session gate. A local selection never issues a board command.
    internal sealed class BenchPlans
    {
        internal string Name { get; private set; }
        internal Transmission Current { get; private set; }
        internal BenchPlans()
        {
            Name="";
            try {
                Current=Transmission.Load();
                string name=WorkbenchPresets.Selected();
                if (!string.IsNullOrEmpty(name)) Activate(Find(name));
            } catch (Exception e) {
                Current=Current??new Transmission();
                LoadError="台架方案加载失败，原文件已保留 · "+e.Message;
            }
        }
        internal string LoadError;
        static BenchPreset Find(string name)
        {
            var p=WorkbenchPresets.LoadAll().FirstOrDefault(x=>string.Equals(x.Name,name,StringComparison.OrdinalIgnoreCase));
            if (p==null) throw new ArgumentException("未找到台架方案 · "+name);
            return p;
        }
        internal void Edit(Transmission t,bool newFixture=false)
        {
            if(!newFixture && Current.SameFixture(t)) return;
            t.SetCalibration(null);
            t.Save();
            WorkbenchPresets.Select("");
            Current=t;
            Name="";
        }
        void Activate(BenchPreset p)
        {
            // An older preset is a curve only. Do not claim to know its mechanical setup.
            Current=p.setup.context??Current;
            Current.SetCalibration(p.setup.calFit);
            Name=p.Name;
        }
        internal BenchPreset Select(string name)
        {
            var p=Find(name);
            if (p.setup.context!=null) p.setup.context.Resolve(120,1,null);
            else Current.Save();
            WorkbenchPresets.Select(p.Name);
            Activate(p);
            return p;
        }
        internal List<BenchPreset> Delete(string name)
        {
            name=Find(name).Name;
            bool selected=string.Equals(name,Name,StringComparison.OrdinalIgnoreCase);
            if (selected) Current.Save();
            var all=WorkbenchPresets.Delete(name);
            if (selected) { Name="";Current.SetCalibration(null); }
            return all;
        }

        internal List<BenchPreset> Save(Dictionary<string,object> req,BrakeCalibrationRunner runner, BoardV2Params running)
        {
            string source=Request.Str(req,"source","legacy");
            string name=Request.Str(req,"name","").Trim();
            if (name=="") throw new ArgumentException("请填写台架方案名称");
            var preset=new BenchPreset {Name=name,Note=Request.Str(req,"note",""),
                MaxTorqueNm=Request.Dbl(req,"maxTorqueNm",2.8), MaxCurrentA=Request.Dbl(req,"maxCurrentA",1),
                CalibrationSource=Request.Str(req,"calibrationSource","本机导入"),
                CalibratedAt=Request.Str(req,"calibratedAt","")};
            var setup=preset.setup;
            setup.context=Current;
            BoardV2Params basis=running;
            BenchPreset local=null;
            switch (source)
            {
                case "scan":
                    var scan=runner.Snapshot();
                    if (scan.ScanId==null || scan.ScanId!=Request.Str(req,"scanId","") || !Current.SameFixture(runner.Fixture))
                        throw new ArgumentException("扫描或装夹已变化，请选择当前装夹的结果。");
                    preset.Feedforward=runner.Table;
                    setup.calFit=scan.Fit;
                    setup.measuredPoints=scan.Points;
                    preset.CalibratedAt=scan.ScannedAt;
                    preset.CalibrationSource=scan.Fit.@virtual?"虚拟扫描":"本次扫描";
                    basis=runner.ScanSettings;
                    break;
                case "local":
                    local=Find(Request.Str(req,"sourceName",""));
                    if (local.Name!=Name || (local.setup.context!=null && !Current.SameFixture(local.setup.context)))
                        throw new ArgumentException("本机方案已切换，请刷新后保存。");
                    preset.Feedforward=local.Feedforward;
                    setup.calFit=local.setup.calFit;
                    setup.measuredPoints=local.setup.measuredPoints;
                    preset.CalibratedAt=local.CalibratedAt;
                    preset.CalibrationSource=local.CalibrationSource;
                    break;
                case "empty":
                    preset.CalibrationSource="未标定";preset.CalibratedAt="";
                    break;
                case "board":
                    if (running==null || running.Feedforward.Length==0) throw new ArgumentException("板卡当前运行表为空。");
                    preset.Feedforward=running.Feedforward;
                    preset.CalibrationSource="板卡运行表";
                    break;
                case "library":
                    preset.Feedforward=Request.ParseFeedforward(req.ContainsKey("feedforward")?req["feedforward"]:null)??new FeedforwardPoint[0];
                    preset.CalibrationSource=preset.Feedforward.Length>0?"制动器库":"未标定";
                    break;
                case "legacy":
                    preset.Feedforward=Request.ParseFeedforward(req.ContainsKey("feedforward")?req["feedforward"]:null)??new FeedforwardPoint[0];
                    break;
                default: throw new ArgumentException("未知的标定来源");
            }
            if (source!="legacy" && req.ContainsKey("feedforward") &&
                BrakeCalibrationRunner.FeedforwardKey(Request.ParseFeedforward(req["feedforward"]))!=BrakeCalibrationRunner.FeedforwardKey(preset.Feedforward))
                throw new ArgumentException("标定表与所选来源不符，请刷新后保存。");
            preset.DynDecimals=basis!=null ? basis.DynDecimals :
                req.ContainsKey("dynDecimals")?(byte)Request.Encoded(req,"dynDecimals",0,6):local!=null?local.DynDecimals:(byte)3;
            setup.dynSign=basis!=null?basis.DynSign:Request.Int(req,"dynSign",local==null?1:local.setup.dynSign);
            setup.maxMv=Request.Int(req,"maxMv",6000);
            setup.stepMv=Request.Int(req,"stepMv",500);
            setup.speedRpm=Request.Dbl(req,"speedRpm",20);
            setup.bidirectional=Request.Bool(req,"bidirectional",false);
            setup.verifyTargetNm=Request.Dbl(req,"verifyTargetNm",1.5);
            preset.DacLimitMilliV=basis!=null?basis.DacLimitMilliV:local!=null?local.DacLimitMilliV:
                req.ContainsKey("dacLimitMv")?(ushort)Request.Encoded(req,"dacLimitMv",0,10000):(ushort)0;
            preset.KpX100=basis!=null?basis.KpX100:local!=null?local.KpX100:req.ContainsKey("kpX100")?(uint)Request.Encoded(req,"kpX100",0,int.MaxValue):preset.KpX100;
            preset.KiX100=basis!=null?basis.KiX100:local!=null?local.KiX100:req.ContainsKey("kiX100")?(uint)Request.Encoded(req,"kiX100",0,int.MaxValue):preset.KiX100;
            preset.KdX100=basis!=null?basis.KdX100:local!=null?local.KdX100:req.ContainsKey("kdX100")?(uint)Request.Encoded(req,"kdX100",0,int.MaxValue):preset.KdX100;
            if (source=="local" && (preset.DynDecimals!=local.DynDecimals || setup.dynSign!=local.setup.dynSign))
            {
                // Do not relabel an existing measurement with different sensor units.
                preset.DynDecimals=local.DynDecimals;
                setup.dynSign=local.setup.dynSign;
            }
            var all=WorkbenchPresets.SaveOrUpdate(preset);
            Activate(preset);
            return all;
        }
    }
}
