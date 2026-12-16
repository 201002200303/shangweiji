using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace MotorWorkbench
{
    internal sealed class BenchPreset
    {
        public string CalibratedAt="", CalibrationSource="历史存档";
        public string Name = "";
        public string Note = "";
        public byte DynDecimals = 3;
        public double MaxTorqueNm = 2.8;
        public double MaxCurrentA = 1.0;
        public ushort DacLimitMilliV = 0;
        public uint KpX100 = 4000;
        public uint KiX100 = 20000;
        public uint KdX100 = 50;
        public FeedforwardPoint[] Feedforward = new FeedforwardPoint[0];
        public string UpdatedAt = "";
        public sealed class Setup
        {
            public Transmission context=null;
            public CalibrationFit calFit=null;
            public int dynSign=1, maxMv=6000, stepMv=500;
            public double speedRpm=20, verifyTargetNm=1.5;
            public bool bidirectional=false;
            public Dictionary<string,object>[] measuredPoints=null;
        }
        public Setup setup = new Setup();

        public BenchPreset Clone()
        {
            return new BenchPreset
            {
                CalibratedAt=CalibratedAt, CalibrationSource=CalibrationSource, Name = Name,
                Note = Note,
                DynDecimals = DynDecimals,
                MaxTorqueNm = MaxTorqueNm,
                MaxCurrentA = MaxCurrentA,
                DacLimitMilliV = DacLimitMilliV,
                KpX100 = KpX100,
                KiX100 = KiX100,
                KdX100 = KdX100,
                Feedforward = Feedforward == null ? new FeedforwardPoint[0] : (FeedforwardPoint[])Feedforward.Clone(),
                setup = setup, UpdatedAt = UpdatedAt
            };
        }
    }

    internal static class WorkbenchPresets
    {
        static readonly object Gate = new object();
        static string StorePath { get { return Path.Combine(JointModuleProfile.Root, "bench_presets.xml"); } }

        public static List<BenchPreset> BuiltIns()
        {
            return new List<BenchPreset>
            {
                new BenchPreset
                {
                    Name = "小电机+小磁粉制动器",
                    Note = "ENCOS 20 + 30:1 减速箱 + 小磁粉制动器（0→5V 实测曲线）",
                    DynDecimals = 3,
                    MaxTorqueNm = 2.8,
                    MaxCurrentA = 1.0,
                    DacLimitMilliV = 0,
                    KpX100 = 4000,
                    KiX100 = 20000,
                    KdX100 = 50,
                    Feedforward = new[]
                    {
                        new FeedforwardPoint(0, 0),
                        new FeedforwardPoint(28, 1000),
                        new FeedforwardPoint(317, 2000),
                        new FeedforwardPoint(1071, 3000),
                        new FeedforwardPoint(1983, 4000),
                        new FeedforwardPoint(2778, 5000)
                    },
                    UpdatedAt = "2026-11-30"
                },
                new BenchPreset
                {
                    Name = "标准大电机台架",
                    Note = "EC-A4315-P2-36 等中大扭矩台架模板（使用前请执行标定向导）",
                    DynDecimals = 1,
                    MaxTorqueNm = 100.0,
                    MaxCurrentA = 35.0,
                    DacLimitMilliV = 0,
                    KpX100 = 4000,
                    KiX100 = 20000,
                    KdX100 = 50,
                    Feedforward = new FeedforwardPoint[0],
                    UpdatedAt = "2026-11-30"
                }
            };
        }

        internal static string Selected()
        {
            lock(Gate) {
                if (!File.Exists(StorePath)) return "";
                try { return (string)XDocument.Load(StorePath).Root.Attribute("active") ?? ""; }
                catch (System.Xml.XmlException) { return ""; }
            }
        }

        internal static void Select(string name)
        {
            lock(Gate) SaveAllLocked(LoadAll(),name);
        }

        static void Validate(List<BenchPreset> list,string selected)
        {
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var p in list)
            {
                if (string.IsNullOrWhiteSpace(p.Name) || !names.Add(p.Name.Trim()) || p.setup==null)
                    throw new InvalidDataException("方案名称缺失、重复或设置格式错误");
                var cfg=p.setup;
                if (p.DynDecimals>6 || Math.Abs((long)cfg.dynSign)!=1 || p.DacLimitMilliV>10000 ||
                    !(p.MaxTorqueNm>0 && p.MaxTorqueNm<=double.MaxValue) ||
                    !(p.MaxCurrentA>0 && p.MaxCurrentA<=double.MaxValue) ||
                    !(cfg.speedRpm>0 && cfg.speedRpm<=double.MaxValue) ||
                    !(cfg.verifyTargetNm>0 && cfg.verifyTargetNm<=double.MaxValue) ||
                    cfg.stepMv<=0 || cfg.maxMv<=0 || cfg.maxMv>10000)
                    throw new InvalidDataException(p.Name+" 的传感器或标定参数无效");
                if (p.Feedforward==null || p.Feedforward.Length>BoardV2Params.MaxFeedforwardPoints)
                    throw new InvalidDataException(p.Name+" 的标定表长度无效");
                for(int i=0;i<p.Feedforward.Length;i++)
                {
                    var pt=p.Feedforward[i];
                    if (pt.MilliV>10000 || (i>0 && (pt.TorqueMilliNm<=p.Feedforward[i-1].TorqueMilliNm ||
                        pt.MilliV<p.Feedforward[i-1].MilliV)))
                        throw new InvalidDataException(p.Name+" 的标定点顺序或电压无效");
                }
                if (cfg.calFit!=null && cfg.calFit.ktNmPerA.HasValue &&
                    !(cfg.calFit.ktNmPerA>0 && cfg.calFit.ktNmPerA<=double.MaxValue))
                    throw new InvalidDataException(p.Name+" 的辨识系数无效");
                if (cfg.measuredPoints!=null && cfg.measuredPoints.Any(row=>row==null ||
                    !row.ContainsKey("torqueNm") || !row.ContainsKey("phaseA") || !row.ContainsKey("mv")))
                    throw new InvalidDataException(p.Name+" 的原始测点不完整");
            }
            if (!string.IsNullOrEmpty(selected) && !names.Contains(selected))
                throw new InvalidDataException("当前方案不存在 · "+selected);
        }

        static void CheckShape(XElement element,string attributes,string children)
        {
            var allowed=attributes.Split(' ');
            var nested=children.Split(' ');
            if(element.Attributes().Any(a=>!allowed.Contains(a.Name.ToString())) ||
               element.Elements().Any(e=>!nested.Contains(e.Name.ToString())) ||
               (element.Name!="setup" && element.Nodes().OfType<XText>().Any(t=>!string.IsNullOrWhiteSpace(t.Value))))
                throw new InvalidDataException("无法识别的方案结构 · "+element.Name);
        }

        public static List<BenchPreset> LoadAll()
        {
            lock (Gate)
            {
                try
                {
                    if (!File.Exists(StorePath))
                    {
                        var defaults = BuiltIns();
                        return defaults;
                    }
                    var doc = XDocument.Load(StorePath);
                    if (doc.Root==null || doc.Root.Name!="presets") throw new InvalidDataException("无法识别台架方案文件");
                    CheckShape(doc.Root,"active","preset");
                    var inv = CultureInfo.InvariantCulture;
                    var list = new List<BenchPreset>();
                    foreach (var el in doc.Root.Elements("preset"))
                    {
                        CheckShape(el,"name note dynDecimals maxTorqueNm maxCurrentA dacLimitMv kpX100 kiX100 kdX100 updatedAt CalibratedAt CalibrationSource","pt setup");
                        if (el.Elements("setup").Count()>1) throw new InvalidDataException("重复的方案设置");
                        if (el.Element("setup")!=null)
                        {
                            CheckShape(el.Element("setup"),"","");
                            var setup=JointModuleProfile.Json.Deserialize<Dictionary<string,object>>(el.Element("setup").Value);
                            if (setup==null || setup.Count==0 || setup.Keys.Any(k=>typeof(BenchPreset.Setup).GetField(k)==null))
                                throw new InvalidDataException("无法识别的方案设置");
                        }
                        var pts = new List<FeedforwardPoint>();
                        foreach (var pt in el.Elements("pt"))
                        {
                            CheckShape(pt,"t mv","");
                            if (pt.Attribute("t")==null || pt.Attribute("mv")==null)
                                throw new InvalidDataException("标定点缺少扭矩 t 或电压 mv");
                            pts.Add(new FeedforwardPoint(
                                uint.Parse((string)pt.Attribute("t"), inv),
                                ushort.Parse((string)pt.Attribute("mv"), inv)));
                        }
                        list.Add(new BenchPreset
                        {
                            setup = el.Element("setup")==null ? new BenchPreset.Setup() :
                                JointModuleProfile.Json.Deserialize<BenchPreset.Setup>(el.Element("setup").Value),
                            CalibratedAt=(string)el.Attribute("CalibratedAt") ?? "", CalibrationSource=(string)el.Attribute("CalibrationSource") ?? "历史存档",
                            Name = (string)el.Attribute("name"),
                            Note = (string)el.Attribute("note") ?? "",
                            DynDecimals = byte.Parse((string)el.Attribute("dynDecimals") ?? "3", inv),
                            MaxTorqueNm = double.Parse((string)el.Attribute("maxTorqueNm") ?? "3", inv),
                            MaxCurrentA = double.Parse((string)el.Attribute("maxCurrentA") ?? "1", inv),
                            DacLimitMilliV = ushort.Parse((string)el.Attribute("dacLimitMv") ?? "0", inv),
                            KpX100 = uint.Parse((string)el.Attribute("kpX100") ?? "4000", inv),
                            KiX100 = uint.Parse((string)el.Attribute("kiX100") ?? "20000", inv),
                            KdX100 = uint.Parse((string)el.Attribute("kdX100") ?? "50", inv),
                            UpdatedAt = (string)el.Attribute("updatedAt") ?? "",
                            Feedforward = pts.ToArray()
                        });
                    }
                    Validate(list,(string)doc.Root.Attribute("active"));
                    return list;
                }
                catch (Exception ex)
                {
                    throw new IOException("台架方案读取失败，原文件已保留 · "+StorePath+" · "+ex.Message,ex);
                }
            }
        }

        public static List<BenchPreset> SaveOrUpdate(BenchPreset preset)
        {
            if (preset == null || string.IsNullOrWhiteSpace(preset.Name))
                throw new ArgumentException("预设名称不能为空。");
            lock (Gate)
            {
                var list = LoadAll();
                preset.Name = preset.Name.Trim();
                preset.UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                int idx = list.FindIndex(p => string.Equals(p.Name, preset.Name, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0) {
                    var previous=list[idx];
                    list[idx]=preset.Clone();
                    Validate(list,preset.Name);
                    PlanRevisions.Archive(previous);
                }
                else list.Insert(0, preset.Clone());
                SaveAllLocked(list,preset.Name);
                return list;
            }
        }

        public static List<BenchPreset> Delete(string name)
        {
            lock (Gate)
            {
                var list = LoadAll();
                var previous=list.SingleOrDefault(p=>string.Equals(p.Name,name,StringComparison.OrdinalIgnoreCase));
                if(previous!=null) { PlanRevisions.Archive(previous); list.Remove(previous); }
                string selected=Selected();
                SaveAllLocked(list,string.Equals(name,selected,StringComparison.OrdinalIgnoreCase)?"":selected);
                return list;
            }
        }

        static void SaveAllLocked(List<BenchPreset> list,string selected)
        {
            Validate(list,selected);
            var dir = Path.GetDirectoryName(StorePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var inv = CultureInfo.InvariantCulture;
            var root = new XElement("presets", new XAttribute("active",selected??""),
                list.Select(p => new XElement("preset",
                    new XAttribute("CalibratedAt",p.CalibratedAt),new XAttribute("CalibrationSource",p.CalibrationSource),
                    new XAttribute("name", p.Name ?? ""),
                    new XAttribute("note", p.Note ?? ""),
                    new XAttribute("dynDecimals", p.DynDecimals.ToString(inv)),
                    new XAttribute("maxTorqueNm", p.MaxTorqueNm.ToString("0.###", inv)),
                    new XAttribute("maxCurrentA", p.MaxCurrentA.ToString("0.###", inv)),
                    new XAttribute("dacLimitMv", p.DacLimitMilliV.ToString(inv)),
                    new XAttribute("kpX100", p.KpX100.ToString(inv)),
                    new XAttribute("kiX100", p.KiX100.ToString(inv)),
                    new XAttribute("kdX100", p.KdX100.ToString(inv)),
                    new XAttribute("updatedAt", p.UpdatedAt ?? ""),
                    new XElement("setup", JointModuleProfile.Json.Serialize(p.setup)),
                    (p.Feedforward ?? new FeedforwardPoint[0]).Select(pt =>
                        new XElement("pt",
                            new XAttribute("t", pt.TorqueMilliNm.ToString(inv)),
                            new XAttribute("mv", pt.MilliV.ToString(inv)))))));
            string temp=StorePath+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                new XDocument(root).Save(temp);
                if (File.Exists(StorePath)) File.Replace(temp,StorePath,StorePath+".bak");
                else File.Move(temp,StorePath);
            } finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
