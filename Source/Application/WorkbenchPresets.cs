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
                UpdatedAt = UpdatedAt
            };
        }
    }

    internal static class WorkbenchPresets
    {
        static readonly object Gate = new object();
        static readonly string StorePath = Path.Combine(
            JointModuleProfile.Root, "bench_presets.xml");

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

        public static List<BenchPreset> LoadAll()
        {
            lock (Gate)
            {
                try
                {
                    if (!File.Exists(StorePath))
                    {
                        var defaults = BuiltIns();
                        SaveAllLocked(defaults);
                        return defaults;
                    }
                    var doc = XDocument.Load(StorePath);
                    var inv = CultureInfo.InvariantCulture;
                    var list = new List<BenchPreset>();
                    foreach (var el in doc.Root.Elements("preset"))
                    {
                        var pts = new List<FeedforwardPoint>();
                        foreach (var pt in el.Elements("pt"))
                        {
                            pts.Add(new FeedforwardPoint(
                                uint.Parse((string)pt.Attribute("t") ?? "0", inv),
                                ushort.Parse((string)pt.Attribute("mv") ?? "0", inv)));
                        }
                        list.Add(new BenchPreset
                        {
                            CalibratedAt=(string)el.Attribute("CalibratedAt") ?? "", CalibrationSource=(string)el.Attribute("CalibrationSource") ?? "历史存档",
                            Name = (string)el.Attribute("name") ?? "未命名台架",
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
                    return list.Count > 0 ? list : BuiltIns();
                }
                catch
                {
                    return BuiltIns();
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
                if (idx >= 0) list[idx] = preset.Clone();
                else list.Insert(0, preset.Clone());
                SaveAllLocked(list);
                return list;
            }
        }

        public static List<BenchPreset> Delete(string name)
        {
            lock (Gate)
            {
                var list = LoadAll();
                list.RemoveAll(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
                if (list.Count == 0) list = BuiltIns();
                SaveAllLocked(list);
                return list;
            }
        }

        static void SaveAllLocked(List<BenchPreset> list)
        {
            var dir = Path.GetDirectoryName(StorePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var inv = CultureInfo.InvariantCulture;
            var root = new XElement("presets",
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
                    (p.Feedforward ?? new FeedforwardPoint[0]).Select(pt =>
                        new XElement("pt",
                            new XAttribute("t", pt.TorqueMilliNm.ToString(inv)),
                            new XAttribute("mv", pt.MilliV.ToString(inv)))))));
            new XDocument(root).Save(StorePath);
        }
    }
}
