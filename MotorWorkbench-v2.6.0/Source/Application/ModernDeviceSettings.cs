using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MotorWorkbench
{
    internal sealed class ModernDeviceSettings
    {
        // The activity lease serializes reads and writes for the connection.
        long readConnection;
        long undoConnection;
        BoardV2Params undo;
        string appliedDigest;

        static string Digest(BoardV2Params settings)
        {
            // The encoded settings omit boot and status flags. Compare all configuration bytes,
            // including board-only fields not editable by the desktop.
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(settings.Encode(0,0,false).Payload));
        }

        bool CanUndo(BoardV2Params settings,long id)
        {
            return undo!=null && undoConnection==id && undo.BootId==settings.BootId && appliedDigest==Digest(settings);
        }

        static bool Matches(Dictionary<string, object> req, string name, long expected)
        {
            object value;
            long parsed;
            return req.TryGetValue(name, out value) &&
                long.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.None,
                    CultureInfo.InvariantCulture, out parsed) && parsed == expected;
        }

        public object Read(H723Connection b, long connectionId)
        {
            var settings = b.ReadParams();
            readConnection = connectionId;
            return Envelope(settings, connectionId);
        }

        object Envelope(BoardV2Params settings, long connectionId)
        {
            var data=SerializeParams(settings);
            data["digest"]=Digest(settings);
            data["undo"]=CanUndo(settings,connectionId)?SerializeParams(undo):null;
            return new { ok = true, bootId = settings.BootId, connectionId, @params = data };
        }

        public object Write(H723Connection b, long connectionId, Dictionary<string, object> req, Action beforeWrite=null)
        {
            if (readConnection != connectionId)
                throw new InvalidOperationException("写入参数前请读取当前板卡的参数。");
            if (!Matches(req, "bootId", b.Features.BootId) || !Matches(req, "connectionId", connectionId))
                throw new InvalidOperationException("板卡连接已变化，请重新读取参数后再写入。");
            var current = b.ReadParams();
            if (!Matches(req,"bootId",current.BootId))
                throw new InvalidOperationException("板卡连接已变化，请重新读取参数后再写入。");
            bool persist = ModernRequest.Bool(req, "persist", false);
            bool restore = ModernRequest.Bool(req, "restore", false);
            string expected = ModernRequest.Str(req,"expectedDigest","");
            if (req.ContainsKey("expectedDigest") && expected!=Digest(current))
                throw new InvalidOperationException("板卡运行参数已变化，本次未写入，请刷新后重新核对。");
            if (restore && (persist || !CanUndo(current,connectionId)))
                throw new InvalidOperationException("当前运行值与上次应用不符，未写入。请刷新板卡。");
            var p = restore ? undo.Clone() : current.Clone();
            if (req.ContainsKey("dynDecimals")) p.DynDecimals = (byte)ModernRequest.Encoded(req,"dynDecimals",0,6);
            if (req.ContainsKey("motorLimitMa")) p.MotorLimitMilliA = (uint)ModernRequest.Encoded(req,"motorLimitMa",100,int.MaxValue);
            if (req.ContainsKey("dacRangeMv")) p.DacRangeMilliV = (ushort)ModernRequest.Encoded(req,"dacRangeMv",5000,10000);
            if (req.ContainsKey("dacLimitMv")) p.DacLimitMilliV = (ushort)ModernRequest.Encoded(req,"dacLimitMv",0,10000);
            if (req.ContainsKey("dacMismatchMv")) p.DacMismatchMilliV = (ushort)ModernRequest.Encoded(req,"dacMismatchMv",0,10000);
            if (req.ContainsKey("kpX100")) p.KpX100 = (uint)ModernRequest.Encoded(req,"kpX100",0,int.MaxValue);
            if (req.ContainsKey("kiX100")) p.KiX100 = (uint)ModernRequest.Encoded(req,"kiX100",0,int.MaxValue);
            if (req.ContainsKey("kdX100")) p.KdX100 = (uint)ModernRequest.Encoded(req,"kdX100",0,int.MaxValue);
            if (req.ContainsKey("protectMask")) p.ProtectMask = (BoardProtectionMask)ModernRequest.Encoded(req,"protectMask",0,ushort.MaxValue);
            if (req.ContainsKey("tripNm")) p.TripMilliNm = (uint)ModernRequest.Encoded(req,"tripNm",0,uint.MaxValue,1000);
            if (req.ContainsKey("motorTripC")) p.MotorTripCentiC = (short)ModernRequest.Encoded(req,"motorTripC",short.MinValue,short.MaxValue,100);
            if (req.ContainsKey("ntcTripC")) p.NtcTripCentiC = (short)ModernRequest.Encoded(req,"ntcTripC",short.MinValue,short.MaxValue,100);
            if (req.ContainsKey("busMinV")) p.BusMinMilliV = (uint)ModernRequest.Encoded(req,"busMinV",0,uint.MaxValue,1000);
            if (req.ContainsKey("busMaxV")) p.BusMaxMilliV = (uint)ModernRequest.Encoded(req,"busMaxV",0,uint.MaxValue,1000);
            if (req.ContainsKey("busMaxA")) p.BusMaxMilliA = (uint)ModernRequest.Encoded(req,"busMaxA",0,uint.MaxValue,1000);
            if (req.ContainsKey("dynSign"))
            {
                p.DynSign=(sbyte)ModernRequest.Encoded(req,"dynSign",-1,1);
                if (p.DynSign==0) throw new ArgumentException("扭矩方向只能为 +1 或 -1");
            }
            if (req.ContainsKey("feedforward"))
            {
                var pts = ModernRequest.ParseFeedforward(req["feedforward"]);
                if (pts != null) p.Feedforward = pts;
            }
            p.Validate();
            if (restore && Digest(p)!=Digest(undo))
                throw new ArgumentException("撤销时不能同时编辑其他参数。");
            if (persist != ModernRequest.Bool(req,"saveDefaults",false)) throw new ArgumentException("写入 Flash 必须从设备与安全核对整套参数。");
            if (persist &&
                (!persist || expected!=Digest(current) || Digest(p)!=expected))
                throw new ArgumentException("请先确认完整运行参数，再保存上电默认值。");
            if (beforeWrite != null) beforeWrite();
            var saved = b.ApplyParams(p, persist);
            if (restore || persist) undo=null;
            else if (Digest(current)!=Digest(saved))
            {
                undo=current.Clone();
                undoConnection=connectionId;
                appliedDigest=Digest(saved);
            }
            return Envelope(saved, connectionId);
        }

        internal static Dictionary<string, object> SerializeParams(BoardV2Params p)
        {
            return new Dictionary<string, object>
            {
                { "loadedFromFlash", p.LoadedFromFlash },
                { "k2StopPressed", p.K2StopPressed },
                { "dynAddress", (int)p.DynAddress },
                { "dynBaud", p.DynBaud }, { "dynStopBits", p.DynStopBits }, { "dynPollMs", p.DynPollMs },
                { "canId", p.CanId }, { "canReplyType", p.CanReplyType },
                { "type1SpeedRangeMradS", p.Type1SpeedRangeMradS }, { "type1PhaseRangeMilliA", p.Type1PhaseRangeMilliA },
                { "dacSlewMvPerS", p.DacSlewMilliVPerS }, { "dacBiasMv", p.DacBiasMilliV },
                { "motorMaxAgeMs", p.MotorMaxAgeMs }, { "torqueMaxAgeMs", p.TorqueMaxAgeMs },
                { "dynDecimals", (int)p.DynDecimals },
                { "dynSign", (int)p.DynSign },
                { "dynZeroMilliNm", p.DynZeroMilliNm },
                { "motorLimitMa", (int)p.MotorLimitMilliA },
                { "dacRangeMv", (int)p.DacRangeMilliV },
                { "dacLimitMv", (int)p.DacLimitMilliV },
                { "dacMismatchMv", (int)p.DacMismatchMilliV },
                { "kpX100", (int)p.KpX100 },
                { "kiX100", (int)p.KiX100 },
                { "kdX100", (int)p.KdX100 },
                { "protectMask", (int)p.ProtectMask },
                { "tripNm", Math.Round(p.TripMilliNm / 1000.0, 3) },
                { "motorTripC", p.MotorTripCentiC / 100.0 },
                { "ntcTripC", p.NtcTripCentiC / 100.0 },
                { "busMinV", p.BusMinMilliV / 1000.0 },
                { "busMaxV", p.BusMaxMilliV / 1000.0 },
                { "busMaxA", p.BusMaxMilliA / 1000.0 },
                { "feedforward", (p.Feedforward ?? new FeedforwardPoint[0]).Select(pt => new Dictionary<string, object> {
                    { "torqueMnm", pt.TorqueMilliNm }, { "mv", (int)pt.MilliV }
                }).ToArray() }
            };
        }

    }

    internal static class ModernRequest
    {
        // Reject invalid settings before any write. Only round to the board's documented resolution.
        internal static long Encoded(Dictionary<string,object> d,string key,long min,long max,int scale=1)
        {
            double value;
            string text=Str(d,key,"");
            if (!double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out value) ||
                !(value>=min/(double)scale && value<=max/(double)scale) || (scale==1 && value!=Math.Truncate(value)))
                throw new ArgumentException(string.Format("设备参数 {0} 请求 {1}，允许 {2} 至 {3}，步长 {4}。未写入。",key,text,min/(double)scale,max/(double)scale,1.0/scale));
            return (long)Math.Round(value*scale);
        }

        public static FeedforwardPoint[] ParseFeedforward(object raw)
        {
            var arr = raw as System.Collections.IEnumerable;
            if (arr == null || raw is string) return null;
            var list = new List<FeedforwardPoint>();
            foreach (var item in arr)
            {
                var d = item as Dictionary<string, object>;
                if (d == null) throw new ArgumentException("标定点格式错误");
                list.Add(new FeedforwardPoint((uint)Encoded(d,"torqueMnm",0,uint.MaxValue),(ushort)Encoded(d,"mv",0,10000)));
            }
            if (list.Count>BoardV2Params.MaxFeedforwardPoints) throw new ArgumentException("标定表请求 "+list.Count+" 点，板卡最多支持 "+BoardV2Params.MaxFeedforwardPoints+" 点。未写入。");
            return list.ToArray();
        }

        public static string Str(Dictionary<string, object> d, string k, string def)
        {
            object v; return d != null && d.TryGetValue(k, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : def;
        }
        public static int Int(Dictionary<string, object> d, string k, int def)
        {
            object v; if (d != null && d.TryGetValue(k, out v) && v != null) try { return Convert.ToInt32(v, CultureInfo.InvariantCulture); } catch { }
            return def;
        }
        public static double Dbl(Dictionary<string, object> d, string k, double def)
        {
            object v; if (d != null && d.TryGetValue(k, out v) && v != null) try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); } catch { }
            return def;
        }
        public static bool Bool(Dictionary<string, object> d, string k, bool def)
        {
            object v; if (d != null && d.TryGetValue(k, out v) && v != null) try { return Convert.ToBoolean(v, CultureInfo.InvariantCulture); } catch { }
            return def;
        }

    }
}
